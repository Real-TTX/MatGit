using MatGit.Localization;
using MatGit.Services.Git;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Services;

/// <summary>What the first part of an address is: a branch, a tag or a commit.</summary>
public enum RefKind
{
    Branch,
    Tag,
    Commit,
}

/// <summary>An address of the code read: the ref (<c>main</c>, <c>feature/x</c>, <c>v1.0</c>, a commit), the commit it is at, and the path after it.</summary>
public sealed record RefPath(string Ref, RefKind Kind, string Commit, string Path)
{
    public string RefUrl => GitNames.UrlPath(Ref);

    public string PathUrl => GitNames.UrlPath(Path);
}

/// <summary>An entry of a folder with the last commit that changed it (when it was found).</summary>
public sealed record FolderEntry(GitTreeEntry Entry, GitLastCommit? LastCommit);

/// <summary>A folder of a commit: its entries, the last commit of the folder and its README.</summary>
public sealed record FolderView(RefPath At, IReadOnlyList<FolderEntry> Entries, GitCommit? LastCommit, int CommitCount, string? ReadmeName, string? ReadmeHtml, string? ReadmeText);

/// <summary>A file of a commit, ready to be shown: text lines (highlighted), Markdown as HTML, a picture, or only its size.</summary>
public sealed record FileView(RefPath At, GitTreeEntry Entry, GitCommit? LastCommit, bool IsBinary, bool IsImage, bool TooLarge, IReadOnlyList<string> Lines,
    string? MarkdownHtml, string? Language, int LineCount);

/// <summary>A branch with how far it is ahead of and behind the default branch.</summary>
public sealed record BranchRow(GitBranch Branch, bool IsDefault, int Ahead, int Behind, int? OpenPull);

/// <summary>
/// Reading the code of a repository for the pages: an address into ref and path, folders with their last commits and README, files, history, a commit with its
/// diff, branches, tags, files by name. The repository comes in as a <see cref="RepoView"/>, so the actor was checked already (<see cref="Repositories.FindAsync"/>);
/// changing anything (deleting a branch) checks again.
/// </summary>
public static class CodeBrowser
{
    /// <summary>A text file is shown up to this size; a larger one is offered as a download.</summary>
    public const int MaxShown = 1024 * 1024;

    private static readonly HashSet<string> ImageTypes = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".avif", ".svg" };

    /// <summary>
    /// Reads an address after <c>/src/</c>: the longest prefix that is a branch, else a tag, else a commit id, and the rest as the path. Without one, the default
    /// branch and the whole address as the path. Null when the repository is empty or nothing matches.
    /// </summary>
    public static async Task<RefPath?> ResolveAsync(GitContext c, RepoView repo, string? address, CancellationToken ct)
    {
        if (repo.IsEmpty)
        {
            return null;
        }

        var dir = c.PathOf(repo.Id);
        var rest = (address ?? string.Empty).Trim('/');
        if (rest.Length == 0)
        {
            return await AtAsync(dir, repo.DefaultBranch, RefKind.Branch, string.Empty, ct);
        }

        var (branches, tags) = await GitReader.RefNamesAsync(dir, ct);
        var parts = rest.Split('/');
        for (var n = parts.Length; n >= 1; n--)
        {
            var candidate = string.Join('/', parts.Take(n));
            var path = string.Join('/', parts.Skip(n));
            if (branches.Contains(candidate, StringComparer.Ordinal))
            {
                return await AtAsync(dir, candidate, RefKind.Branch, path, ct);
            }

            if (tags.Contains(candidate, StringComparer.Ordinal))
            {
                return await AtAsync(dir, candidate, RefKind.Tag, path, ct);
            }
        }

        if (GitNames.IsCommitId(parts[0]))
        {
            return await AtAsync(dir, parts[0], RefKind.Commit, string.Join('/', parts.Skip(1)), ct);
        }

        return null;
    }

    private static async Task<RefPath?> AtAsync(string dir, string name, RefKind kind, string path, CancellationToken ct)
    {
        var clean = GitNames.CleanPath(path);
        if (clean is null)
        {
            return null;
        }

        var revision = kind switch
        {
            RefKind.Branch => "refs/heads/" + name,
            RefKind.Tag => "refs/tags/" + name,
            _ => name,
        };
        var commit = await GitReader.ResolveAsync(dir, revision, ct);
        return commit is null ? null : new RefPath(kind == RefKind.Commit ? commit[..Math.Min(10, commit.Length)] : name, kind, commit, clean);
    }

    /// <summary>The entry an address points to (a folder or a file); null when there is nothing.</summary>
    public static Task<GitTreeEntry?> EntryAsync(GitContext c, RepoView repo, RefPath at, CancellationToken ct)
        => GitReader.EntryAsync(c.PathOf(repo.Id), at.Commit, at.Path, ct);

    /// <summary>A folder with the last commit of each entry (cached: a commit never changes) and its README.</summary>
    public static async Task<FolderView?> FolderAsync(GitContext c, IMemoryCache cache, RepoView repo, RefPath at, CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        var entries = await GitReader.TreeAsync(dir, at.Commit, at.Path, ct);
        if (entries is null)
        {
            return null;
        }

        var key = $"last:{repo.Id}:{at.Commit}:{at.Path}";
        if (!cache.TryGetValue(key, out IReadOnlyDictionary<string, GitLastCommit>? last) || last is null)
        {
            last = entries.Count <= 500 ? await GitReader.LastCommitsAsync(dir, at.Commit, at.Path, entries.Select(e => e.Name).ToList(), ct) : new Dictionary<string, GitLastCommit>();
            cache.Set(key, last, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(1), Size = Math.Max(1, entries.Count) });
        }

        var lastCommit = (await GitReader.LogAsync(dir, at.Commit, at.Path, 0, 1, ct)).FirstOrDefault();
        var count = await CountCachedAsync(cache, dir, repo.Id, at.Commit, at.Path, ct);
        var readme = entries.Where(e => e.Kind == GitEntryKind.File && e.Name.StartsWith("readme", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => MarkdownRenderer.IsMarkdown(e.Name) ? 0 : 1).ThenBy(e => e.Name.Length).FirstOrDefault();
        string? html = null, text = null;
        if (readme is not null && readme.Size <= MaxShown)
        {
            var (bytes, _, _) = await GitReader.BlobAsync(dir, readme.ObjectId, MaxShown, ct);
            if (!GitReader.IsBinary(bytes))
            {
                var content = GitReader.Text(bytes);
                if (MarkdownRenderer.IsMarkdown(readme.Name))
                {
                    html = MarkdownRenderer.ToHtml(content, new MarkdownBase(repo.Url, at.Ref, at.Path));
                }
                else
                {
                    text = content;
                }
            }
        }

        return new FolderView(at, entries.Select(e => new FolderEntry(e, last.GetValueOrDefault(e.Name))).ToList(), lastCommit, count, readme?.Name, html, text);
    }

    private static async Task<int> CountCachedAsync(IMemoryCache cache, string dir, long repoId, string commit, string path, CancellationToken ct)
    {
        var key = $"count:{repoId}:{commit}:{path}";
        if (cache.TryGetValue(key, out int count))
        {
            return count;
        }

        count = await GitReader.CountAsync(dir, commit, path.Length == 0 ? null : path, ct);
        cache.Set(key, count, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(1), Size = 1 });
        return count;
    }

    /// <summary>A file, ready to be shown (text, Markdown, picture) or offered as a download when it is binary or too large.</summary>
    public static async Task<FileView> FileAsync(GitContext c, RepoView repo, RefPath at, GitTreeEntry entry, CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        var lastCommit = (await GitReader.LogAsync(dir, at.Commit, at.Path, 0, 1, ct)).FirstOrDefault();
        var isImage = ImageTypes.Contains(Path.GetExtension(entry.Name));
        if (entry.Kind is GitEntryKind.Submodule)
        {
            return new FileView(at, entry, lastCommit, true, false, false, [], null, null, 0);
        }

        var tooLarge = entry.Size > MaxShown;
        if (tooLarge || isImage)
        {
            return new FileView(at, entry, lastCommit, true, isImage && entry.Size <= 20 * 1024 * 1024, tooLarge, [], null, null, 0);
        }

        var (bytes, _, _) = await GitReader.BlobAsync(dir, entry.ObjectId, MaxShown, ct);
        if (GitReader.IsBinary(bytes))
        {
            return new FileView(at, entry, lastCommit, true, false, false, [], null, null, 0);
        }

        var text = GitReader.Text(bytes);
        var lines = Highlighter.Lines(text, entry.Name);
        var markdown = MarkdownRenderer.IsMarkdown(entry.Name) ? MarkdownRenderer.ToHtml(text, new MarkdownBase(repo.Url, at.Ref, GitNames.Parent(at.Path))) : null;
        return new FileView(at, entry, lastCommit, false, false, false, lines, markdown, Highlighter.LanguageOf(entry.Name), lines.Count);
    }

    /// <summary>The text of a file (for the editor); null when it is binary or too large.</summary>
    public static async Task<string?> TextAsync(GitContext c, RepoView repo, string commit, string path, CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        var entry = await GitReader.EntryAsync(dir, commit, path, ct);
        if (entry is not { Kind: GitEntryKind.File } || entry.Size > MaxShown)
        {
            return null;
        }

        var (bytes, _, _) = await GitReader.BlobAsync(dir, entry.ObjectId, MaxShown, ct);
        return GitReader.IsBinary(bytes) ? null : GitReader.Text(bytes);
    }

    /// <summary>A page of the history of a ref (and a path), with the number of all its commits.</summary>
    public static async Task<(IReadOnlyList<GitCommit> Commits, int Total)> HistoryAsync(GitContext c, IMemoryCache cache, RepoView repo, RefPath at, int page, int pageSize,
        CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        var total = await CountCachedAsync(cache, dir, repo.Id, at.Commit, at.Path, ct);
        var commits = await GitReader.LogAsync(dir, at.Commit, at.Path.Length == 0 ? null : at.Path, (page - 1) * pageSize, pageSize, ct);
        return (commits, total);
    }

    /// <summary>One commit with its diff against its first parent (the empty tree for the first commit).</summary>
    public static async Task<(GitCommit Commit, GitDiff Diff)?> CommitAsync(GitContext c, RepoView repo, string id, CancellationToken ct)
    {
        if (repo.IsEmpty || !GitNames.IsCommitId(id))
        {
            return null;
        }

        var dir = c.PathOf(repo.Id);
        var commit = await GitReader.CommitAsync(dir, id, ct);
        if (commit is null)
        {
            return null;
        }

        var diff = await GitReader.DiffAsync(dir, commit.Parents.FirstOrDefault(), commit.Id, ct);
        return (commit, diff);
    }

    /// <summary>The branches with how far each is ahead of and behind the default branch, and the open pull request of each.</summary>
    public static async Task<IReadOnlyList<BranchRow>> BranchesAsync(GitContext c, RepoView repo, CancellationToken ct)
    {
        if (repo.IsEmpty)
        {
            return [];
        }

        var dir = c.PathOf(repo.Id);
        var branches = await GitReader.BranchesAsync(dir, ct);
        var main = branches.FirstOrDefault(b => b.Name == repo.DefaultBranch);
        var pulls = await PullRequests.OpenByHeadAsync(c.Db, repo.Id, ct);
        var rows = new List<BranchRow>();
        foreach (var b in branches)
        {
            var (ahead, behind) = main is null || b.Name == main.Name ? (0, 0) : await AheadBehindAsync(dir, main.CommitId, b.CommitId, ct);
            rows.Add(new BranchRow(b, b.Name == repo.DefaultBranch, ahead, behind, pulls.TryGetValue(b.Name, out var n) ? n : null));
        }

        return rows.OrderBy(r => r.IsDefault ? 0 : 1).ToList();
    }

    private static async Task<(int Ahead, int Behind)> AheadBehindAsync(string dir, string main, string branch, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["rev-list", "--left-right", "--count", "--end-of-options", $"{main}...{branch}"], ct);
        var parts = result.Output.Trim().Split('\t', ' ');
        return parts.Length == 2 && int.TryParse(parts[0], out var behind) && int.TryParse(parts[1], out var ahead) ? (ahead, behind) : (0, 0);
    }

    /// <summary>The names of the branches and tags (the choice of a ref).</summary>
    public static async Task<(IReadOnlyList<string> Branches, IReadOnlyList<string> Tags)> RefNamesAsync(GitContext c, RepoView repo, CancellationToken ct)
    {
        if (repo.IsEmpty)
        {
            return ([], []);
        }

        var (branches, tags) = await GitReader.RefNamesAsync(c.PathOf(repo.Id), ct);
        return ([.. branches.OrderBy(b => b == repo.DefaultBranch ? 0 : 1).ThenBy(b => b, StringComparer.OrdinalIgnoreCase)], [.. tags.OrderByDescending(t => t, StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>The commit a branch points to, with its whole message; null when there is no such branch.</summary>
    public static async Task<GitCommit?> BranchCommitAsync(GitContext c, RepoView repo, string branch, CancellationToken ct)
        => repo.IsEmpty || !GitNames.IsRefName(branch) ? null : await GitReader.CommitAsync(c.PathOf(repo.Id), "refs/heads/" + branch, ct);

    public static Task<IReadOnlyList<GitTag>> TagsAsync(GitContext c, RepoView repo, CancellationToken ct)
        => repo.IsEmpty ? Task.FromResult<IReadOnlyList<GitTag>>([]) : GitReader.TagsAsync(c.PathOf(repo.Id), ct);

    public static Task<IReadOnlyList<string>> FindFilesAsync(GitContext c, RepoView repo, RefPath at, string query, CancellationToken ct)
        => GitReader.FindFilesAsync(c.PathOf(repo.Id), at.Commit, query, 200, ct);

    /// <summary>Deletes a branch (people who may write; never the default branch). The message of a refusal, or null.</summary>
    public static async Task<string?> DeleteBranchAsync(GitContext c, Actor actor, long repoId, string branch, CancellationToken ct)
    {
        var repo = await Repositories.GetAsync(c, actor, repoId, ct);
        if (repo is null || !repo.CanWrite)
        {
            return Text.T("Common.NotAllowed");
        }

        if (branch == repo.DefaultBranch)
        {
            return Text.T("Branches.DefaultStays");
        }

        var dir = c.PathOf(repo.Id);
        var before = await GitReader.ResolveAsync(dir, "refs/heads/" + branch, ct);
        if (before is null || !GitNames.IsRefName(branch))
        {
            return Text.T("Branches.Unknown");
        }

        if (await BranchRules.RefuseAsync(c.Db, repo.Id, branch, delete: true, ct) is { } refused)
        {
            return refused;
        }

        if (!await GitWriter.DeleteRefAsync(dir, "refs/heads/" + branch, before, ct))
        {
            return Text.T("Branches.Moved");
        }

        await ActivityLog.AddAsync(c.Db, actor, "branch.delete", repo.Id, repo.FullName, branch, repo.Url + "/branches", ct);
        await PushEvents.AfterChangeAsync(c, actor, repo.Id, [new RefChange("refs/heads/" + branch, before, null)], ct);
        return null;
    }
}
