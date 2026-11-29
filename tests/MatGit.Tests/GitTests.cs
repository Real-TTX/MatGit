using System.Net;
using MatGit.Services;
using MatGit.Services.Git;

namespace MatGit.Tests;

/// <summary>The git layer against real git: commits without a work tree, trees, files, history, the last commits of a folder, diffs, merges, names.</summary>
public sealed class GitTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_commit_without_a_work_tree_has_its_files_and_moves_the_branch()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        Assert.False(await GitReader.HasCommitsAsync(repo.Dir, None));

        var first = await repo.CommitAsync("main", "First", ("README.md", "# Hello\n"), ("src/app.cs", "class App {}\n"));
        Assert.True(await GitReader.HasCommitsAsync(repo.Dir, None));
        Assert.Equal(first, await GitReader.ResolveAsync(repo.Dir, "main", None));

        var root = await GitReader.TreeAsync(repo.Dir, first, string.Empty, None);
        Assert.NotNull(root);
        Assert.Equal(["src", "README.md"], root.Select(e => e.Name));
        Assert.Equal(GitEntryKind.Folder, root[0].Kind);

        var entry = await GitReader.EntryAsync(repo.Dir, first, "src/app.cs", None);
        Assert.NotNull(entry);
        Assert.Equal(GitEntryKind.File, entry.Kind);
        var (bytes, truncated, _) = await GitReader.BlobAsync(repo.Dir, entry.ObjectId, 1024, None);
        Assert.False(truncated);
        Assert.Equal("class App {}\n", GitReader.Text(bytes));

        Assert.Null(await GitReader.EntryAsync(repo.Dir, first, "nothing.txt", None));
        Assert.Null(await GitReader.TreeAsync(repo.Dir, first, "README.md", None));
    }

    [Fact]
    public async Task A_commit_on_a_moved_branch_is_refused()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        var first = await repo.CommitAsync("main", "First", ("a.txt", "1"));
        await repo.CommitAsync("main", "Second", ("a.txt", "2"));

        // a change based on the first commit finds the branch elsewhere: nothing is lost
        var late = await GitWriter.CommitFilesAsync(repo.Dir, "main", first, [new FileChange("b.txt", "x"u8.ToArray())], "Late", GitTestRepo.Ada, None);
        Assert.Null(late);
    }

    [Fact]
    public async Task The_history_counts_and_pages_and_follows_a_path()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitAsync("main", "One", ("a.txt", "1"));
        await repo.CommitAsync("main", "Two", ("b.txt", "2"));
        await repo.CommitAsync("main", "Three", ("a.txt", "3"));

        Assert.Equal(3, await GitReader.CountAsync(repo.Dir, "main", null, None));
        Assert.Equal(2, await GitReader.CountAsync(repo.Dir, "main", "a.txt", None));
        var page = await GitReader.LogAsync(repo.Dir, "main", null, 1, 1, None);
        Assert.Equal("Two", Assert.Single(page).Subject);
        var log = await GitReader.LogAsync(repo.Dir, "main", "a.txt", 0, 10, None);
        Assert.Equal(["Three", "One"], log.Select(c => c.Subject));
        Assert.Equal("Ada Lovelace", log[0].Author.Name);

        var commit = await GitReader.CommitAsync(repo.Dir, log[0].Id, None);
        Assert.NotNull(commit);
        Assert.Single(commit.Parents);
    }

    [Fact]
    public async Task The_last_commit_of_each_entry_is_found_in_one_walk()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitAsync("main", "Add docs", ("docs/a.md", "a"), ("docs/b.md", "b"));
        await repo.CommitAsync("main", "Add code", ("src/x.cs", "x"));
        var head = await repo.CommitAsync("main", "Change a", ("docs/a.md", "a2"));

        var root = await GitReader.LastCommitsAsync(repo.Dir, head, string.Empty, ["docs", "src"], None);
        Assert.Equal("Change a", root["docs"].Subject);
        Assert.Equal("Add code", root["src"].Subject);

        var docs = await GitReader.LastCommitsAsync(repo.Dir, head, "docs", ["a.md", "b.md"], None);
        Assert.Equal("Change a", docs["a.md"].Subject);
        Assert.Equal("Add docs", docs["b.md"].Subject);
    }

    [Fact]
    public async Task Files_are_found_by_their_path()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        var head = await repo.CommitAsync("main", "Files", ("src/Services/Git.cs", "1"), ("src/Pages/Index.cshtml", "2"), ("README.md", "3"));
        Assert.Equal(["src/Services/Git.cs"], await GitReader.FindFilesAsync(repo.Dir, head, "services git", 10, None));
        Assert.Equal(2, (await GitReader.FindFilesAsync(repo.Dir, head, "src", 10, None)).Count);
    }

    [Fact]
    public async Task A_diff_of_a_commit_has_its_files_and_lines()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        var first = await repo.CommitAsync("main", "One", ("a.txt", "line 1\nline 2\nline 3\n"), ("gone.txt", "bye\n"));
        var second = await repo.CommitAsync("main", "Two", ("a.txt", "line 1\nline two\nline 3\n"), ("gone.txt", null), ("new folder/n.txt", "new\n"));

        var diff = await GitReader.DiffAsync(repo.Dir, first, second, None);
        Assert.Equal(3, diff.Files.Count);
        var a = diff.Files.Single(f => f.Path == "a.txt");
        Assert.Equal(DiffStatus.Modified, a.Status);
        Assert.Equal((1, 1), (a.Additions, a.Deletions));
        var lines = a.Hunks.SelectMany(h => h.Lines).ToList();
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Removed && l.Text == "line 2" && l.OldNumber == 2);
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Added && l.Text == "line two" && l.NewNumber == 2);
        Assert.Equal(DiffStatus.Deleted, diff.Files.Single(f => f.Path == "gone.txt").Status);
        Assert.Equal(DiffStatus.Added, diff.Files.Single(f => f.Path == "new folder/n.txt").Status);

        // the first commit against the empty tree
        var root = await GitReader.DiffAsync(repo.Dir, null, first, None);
        Assert.All(root.Files, f => Assert.Equal(DiffStatus.Added, f.Status));
    }

    [Fact]
    public async Task Merging_without_a_work_tree_finds_conflicts()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        var start = await repo.CommitAsync("main", "Start", ("a.txt", "one\n"), ("b.txt", "two\n"));
        Assert.True(await GitWriter.UpdateRefAsync(repo.Dir, "refs/heads/feature", start, null, None));
        Assert.True(await GitWriter.UpdateRefAsync(repo.Dir, "refs/heads/clash", start, null, None));
        var main = await repo.CommitAsync("main", "Main", ("a.txt", "one on main\n"));
        var feature = await repo.CommitAsync("feature", "Feature", ("b.txt", "two on feature\n"));
        var clash = await repo.CommitAsync("clash", "Clash", ("a.txt", "one on clash\n"));

        var clean = await GitWriter.MergeTreeAsync(repo.Dir, main, feature, None);
        Assert.True(clean.Clean);
        var merge = await GitWriter.CommitTreeAsync(repo.Dir, clean.Tree!, [main, feature], "Merge", GitTestRepo.Ada, GitTestRepo.Ada, None);
        Assert.True(await GitReader.IsAncestorAsync(repo.Dir, feature, merge, None));
        Assert.Equal(start, await GitReader.MergeBaseAsync(repo.Dir, main, feature, None));

        var conflict = await GitWriter.MergeTreeAsync(repo.Dir, main, clash, None);
        Assert.False(conflict.Clean);
        Assert.Equal(["a.txt"], conflict.Conflicts);
    }

    [Fact]
    public async Task A_ref_is_read_from_an_address_by_its_longest_name()
    {
        await using var repo = await GitTestRepo.CreateAsync();
        var start = await repo.CommitAsync("main", "Start", ("docs/a.md", "a"));
        await GitWriter.UpdateRefAsync(repo.Dir, "refs/heads/feature/login", start, null, None);
        var (branches, tags) = await GitReader.RefNamesAsync(repo.Dir, None);
        Assert.Contains("feature/login", branches);
        Assert.Empty(tags);
        var snapshot = await GitReader.RefSnapshotAsync(repo.Dir, None);
        Assert.Equal(start, snapshot["refs/heads/feature/login"]);
    }

    [Theory]
    [InlineData("matthias", true)]
    [InlineData("Team-42", true)]
    [InlineData("a.b_c", true)]
    [InlineData("-bad", false)]
    [InlineData("bad-", false)]
    [InlineData("a..b", false)]
    [InlineData("admin", false)]
    [InlineData("Explore", false)]
    [InlineData("x.git", false)]
    [InlineData("", false)]
    public void Owner_names(string name, bool valid) => Assert.Equal(valid, GitNames.IsOwnerName(name));

    [Theory]
    [InlineData("MatGit", true)]
    [InlineData("my.project_2", true)]
    [InlineData("repo.git", false)]
    [InlineData(".hidden", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("info", false)]
    public void Repository_names(string name, bool valid) => Assert.Equal(valid, GitNames.IsRepositoryName(name));

    [Theory]
    [InlineData("main", true)]
    [InlineData("feature/login-2", true)]
    [InlineData("v1.0", true)]
    [InlineData("-x", false)]
    [InlineData("a..b", false)]
    [InlineData("a b", false)]
    [InlineData("x.lock", false)]
    [InlineData("a//b", false)]
    [InlineData("HEAD", false)]
    [InlineData("a@{1}", false)]
    [InlineData("a~1", false)]
    public void Ref_names(string name, bool valid) => Assert.Equal(valid, GitNames.IsRefName(name));

    [Theory]
    [InlineData("src/app.cs", "src/app.cs")]
    [InlineData("/src//", "src")]
    [InlineData("a//b", null)]
    [InlineData("src/../etc", null)]
    [InlineData(".git/config", null)]
    [InlineData("docs\\a.md", "docs/a.md")]
    [InlineData("", "")]
    public void Paths(string path, string? clean) => Assert.Equal(clean, GitNames.CleanPath(path));

    [Fact]
    public void A_packet_line_has_its_length_in_hex()
        => Assert.Equal("001e# service=git-upload-pack\n", System.Text.Encoding.ASCII.GetString(GitProtocol.PacketLine("# service=git-upload-pack\n")));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.20.0.5", true)]
    [InlineData("192.168.178.1", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("140.82.121.4", false)]
    [InlineData("2a00:1450:4001::200e", false)]
    public void Local_addresses_are_recognised(string address, bool local) => Assert.Equal(local, Repositories.IsLocal(IPAddress.Parse(address)));
}

/// <summary>What the pages show of a repository: the patch read, Markdown made safe, code highlighted.</summary>
public sealed class RenderingTests
{
    [Fact]
    public void A_patch_with_a_rename_a_binary_and_a_quoted_path_is_read()
    {
        const string patch = "diff --git a/old.txt b/new.txt\nsimilarity index 90%\nrename from old.txt\nrename to new.txt\nindex 1..2 100644\n--- a/old.txt\n+++ b/new.txt\n@@ -1,2 +1,2 @@\n same\n-old\n+new\n"
                             + "diff --git a/img.png b/img.png\nnew file mode 100644\nindex 0..3\nBinary files /dev/null and b/img.png differ\n"
                             + "diff --git \"a/caf\\303\\251 x.txt\" \"b/caf\\303\\251 x.txt\"\nnew file mode 100644\n--- /dev/null\n+++ \"b/caf\\303\\251 x.txt\"\n@@ -0,0 +1 @@\n+hi\n\\ No newline at end of file\n";
        var diff = DiffParser.Parse(patch);
        Assert.Equal(3, diff.Files.Count);
        Assert.Equal((DiffStatus.Renamed, "old.txt", "new.txt"), (diff.Files[0].Status, diff.Files[0].OldPath, diff.Files[0].NewPath));
        Assert.Equal((1, 1), (diff.Files[0].Additions, diff.Files[0].Deletions));
        Assert.True(diff.Files[1].IsBinary);
        Assert.Equal("img.png", diff.Files[1].Path);
        Assert.Equal("café x.txt", diff.Files[2].Path);
        Assert.Equal(DiffStatus.Added, diff.Files[2].Status);
        Assert.Equal(2, diff.Additions);
    }

    [Fact]
    public void Markdown_never_carries_html_or_scripts()
    {
        var html = MarkdownRenderer.ToHtml("<script>alert(1)</script>\n\n[x](javascript:alert(1)) [y](https://example.com) ![p](data:image/svg+xml,x)\n\n<img src=x onerror=alert(1)>");
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:image", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"https://example.com\"", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_relative_links_of_a_readme_lead_into_the_repository()
    {
        var links = new MarkdownBase("/ada/engine", "main", "docs");
        var html = MarkdownRenderer.ToHtml("[setup](setup.md) [up](../README.md#start) ![logo](img/logo.png) [home](/explore) [mail](mailto:a@b.c)", links);
        Assert.Contains("href=\"/ada/engine/src/main/docs/setup.md\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/ada/engine/src/main/README.md#start\"", html, StringComparison.Ordinal);
        Assert.Contains("src=\"/ada/engine/raw/main/docs/img/logo.png\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/explore\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"mailto:a@b.c\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Code_is_highlighted_line_by_line_and_encoded()
    {
        var lines = Highlighter.Lines("public class A // a <b>\n{\n    /* one\n       two */ var s = \"x\";\n}\n", "A.cs");
        Assert.Equal(5, lines.Count);
        Assert.Contains("<span class=\"mg-tk-k\">public</span>", lines[0], StringComparison.Ordinal);
        Assert.Contains("<span class=\"mg-tk-c\">// a &lt;b&gt;</span>", lines[0], StringComparison.Ordinal);

        // a comment over two lines is closed at the end of the first and opened again on the second
        Assert.EndsWith("</span>", lines[2], StringComparison.Ordinal);
        Assert.StartsWith("<span class=\"mg-tk-c\">", lines[3], StringComparison.Ordinal);
        Assert.Contains("<span class=\"mg-tk-s\">&quot;x&quot;</span>", lines[3], StringComparison.Ordinal);

        // a file the highlighter does not know is only encoded
        Assert.Equal(["&lt;x&gt;"], Highlighter.Lines("<x>\n", "notes.unknown"));
    }
}
