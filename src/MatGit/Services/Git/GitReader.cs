using System.Globalization;
using System.Text;

namespace MatGit.Services.Git;

/// <summary>
/// Reads a bare repository: refs, trees, files, history, diffs. Every method takes the folder of the repository (<see cref="RepositoryStore.PathOf"/>) and checks
/// what a person typed (<see cref="GitNames"/>) before it reaches git; a revision is always passed after <c>--end-of-options</c>, so it is never read as an option.
/// No permission is checked here: that is the business layer's (<see cref="Permissions"/>).
/// </summary>
public static class GitReader
{
    private const char Unit = '\u001f';
    private const char Record = '\u001e';
    private const string CommitFormat = "%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%cn%x1f%ce%x1f%ct%x1f%s";

    /// <summary>The branches, newest commit first.</summary>
    public static async Task<IReadOnlyList<GitBranch>> BranchesAsync(string dir, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["for-each-ref", "--sort=-committerdate", "--format=%(refname:strip=2)%1f%(objectname)%1f%(committerdate:unix)%1f%(contents:subject)%1f%(authorname)", "refs/heads"], ct);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(Unit)).Where(p => p.Length >= 5)
            .Select(p => new GitBranch(p[0], p[1], Unix(p[2]), p[3], p[4])).ToList();
    }

    /// <summary>The tags, newest first; an annotated tag names the commit it points to.</summary>
    public static async Task<IReadOnlyList<GitTag>> TagsAsync(string dir, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["for-each-ref", "--sort=-creatordate", "--format=%(refname:strip=2)%1f%(objectname)%1f%(*objectname)%1f%(creatordate:unix)%1f%(contents:subject)%1f%(objecttype)", "refs/tags"], ct);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(Unit)).Where(p => p.Length >= 6)
            .Select(p => new GitTag(p[0], p[2].Length > 0 ? p[2] : p[1], Unix(p[3]), p[4], p[5] == "tag")).ToList();
    }

    /// <summary>The names of every branch and tag (for reading an address: which part of it is the ref).</summary>
    public static async Task<(IReadOnlyList<string> Branches, IReadOnlyList<string> Tags)> RefNamesAsync(string dir, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["for-each-ref", "--format=%(refname)", "refs/heads", "refs/tags"], ct);
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return ([.. lines.Where(l => l.StartsWith("refs/heads/", StringComparison.Ordinal)).Select(l => l["refs/heads/".Length..])],
                [.. lines.Where(l => l.StartsWith("refs/tags/", StringComparison.Ordinal)).Select(l => l["refs/tags/".Length..])]);
    }

    /// <summary>Every ref with its object (for the comparison before and after a push).</summary>
    public static async Task<Dictionary<string, string>> RefSnapshotAsync(string dir, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/tags"], ct);
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var space = line.LastIndexOf(' ');
            if (space > 0)
            {
                refs[line[..space]] = line[(space + 1)..];
            }
        }

        return refs;
    }

    /// <summary>The commit of a branch, a tag or a commit id; null when there is none.</summary>
    public static async Task<string?> ResolveAsync(string dir, string revision, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(revision) || revision.StartsWith('-'))
        {
            return null;
        }

        var result = await GitCli.RunAsync(dir, ["rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{commit}"], ct);
        var id = result.Output.Trim();
        return result.Ok && GitNames.IsCommitId(id) ? id : null;
    }

    /// <summary>Is there any commit at all (an empty repository has none)?</summary>
    public static async Task<bool> HasCommitsAsync(string dir, CancellationToken ct)
        => (await GitCli.RunAsync(dir, ["for-each-ref", "--count=1", "--format=%(refname)", "refs/heads"], ct)).Output.Trim().Length > 0;

    /// <summary>The branch HEAD points to.</summary>
    public static async Task<string?> HeadBranchAsync(string dir, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["symbolic-ref", "--quiet", "HEAD"], ct);
        var name = result.Output.Trim();
        return result.Ok && name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name["refs/heads/".Length..] : null;
    }

    /// <summary>The entries of a folder of a commit, folders first, then by name; null when the path is no folder.</summary>
    public static async Task<IReadOnlyList<GitTreeEntry>?> TreeAsync(string dir, string commit, string path, CancellationToken ct)
    {
        var treeish = path.Length == 0 ? commit : $"{commit}:{path}";
        var result = await GitCli.RunAsync(dir, ["ls-tree", "-z", "-l", "--end-of-options", treeish], ct);
        if (!result.Ok)
        {
            return null;
        }

        var entries = new List<GitTreeEntry>();
        foreach (var record in result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (ParseTreeLine(record, path) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries.OrderBy(e => e.Kind == GitEntryKind.Folder ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The entry of one path of a commit (a file, a folder, a link or a submodule); null when the path is not there.</summary>
    public static async Task<GitTreeEntry?> EntryAsync(string dir, string commit, string path, CancellationToken ct)
    {
        if (path.Length == 0)
        {
            return new GitTreeEntry(string.Empty, string.Empty, GitEntryKind.Folder, "040000", commit, 0);
        }

        var result = await GitCli.RunAsync(dir, ["ls-tree", "-z", "-l", "--end-of-options", commit, "--", path], ct);
        if (!result.Ok)
        {
            return null;
        }

        var record = result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return record is null ? null : ParseTreeLine(record, GitNames.Parent(path)) is { } e && e.Path == path ? e : null;
    }

    private static GitTreeEntry? ParseTreeLine(string record, string folder)
    {
        // <mode> SP <type> SP <object> SP <size> TAB <name>
        var tab = record.IndexOf('\t');
        if (tab < 0)
        {
            return null;
        }

        var meta = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (meta.Length < 4)
        {
            return null;
        }

        var name = GitNames.FileName(record[(tab + 1)..]);
        var kind = meta[1] switch
        {
            "tree" => GitEntryKind.Folder,
            "commit" => GitEntryKind.Submodule,
            _ when meta[0] == "120000" => GitEntryKind.Link,
            _ => GitEntryKind.File,
        };
        var size = long.TryParse(meta[3], NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0;
        return new GitTreeEntry(name, GitNames.Join(folder, name), kind, meta[0], meta[2], size);
    }

    /// <summary>The content of a blob, at most <paramref name="max"/> bytes.</summary>
    public static Task<(byte[] Bytes, bool Truncated, int ExitCode)> BlobAsync(string dir, string objectId, int max, CancellationToken ct)
        => GitCli.BytesAsync(dir, ["cat-file", "blob", objectId], max, ct);

    /// <summary>Copies a blob into a stream (raw files, downloads).</summary>
    public static Task<(int ExitCode, string Error)> CopyBlobAsync(string dir, string objectId, Stream output, CancellationToken ct)
        => GitCli.StreamAsync(dir, ["cat-file", "blob", objectId], null, output, ct);

    /// <summary>The path and the size of every file of a commit (what the languages of a repository are counted from), at most <paramref name="max"/> of them.</summary>
    public static async Task<List<(string Path, long Size)>> FileSizesAsync(string dir, string commit, CancellationToken ct, int max = 50_000)
    {
        var files = new List<(string, long)>();
        await foreach (var record in GitCli.RecordsAsync(dir, ["ls-tree", "-r", "-l", "-z", "--end-of-options", commit], '\0', ct))
        {
            if (ParseTreeLine(record, string.Empty) is { Kind: GitEntryKind.File } entry)
            {
                files.Add((entry.Path, entry.Size));
                if (files.Count >= max)
                {
                    break;
                }
            }
        }

        return files;
    }

    /// <summary>The commits of a revision (and a path), newest first: <paramref name="take"/> after skipping <paramref name="skip"/>.</summary>
    public static async Task<IReadOnlyList<GitCommit>> LogAsync(string dir, string revision, string? path, int skip, int take, CancellationToken ct, bool firstParent = false)
    {
        var args = new List<string> { "log", $"--format={Record}{CommitFormat}", $"--skip={skip}", $"--max-count={take}" };
        if (firstParent)
        {
            args.Add("--first-parent");
        }

        args.Add("--end-of-options");
        args.Add(revision);
        args.Add("--");
        if (!string.IsNullOrEmpty(path))
        {
            args.Add(path);
        }

        var result = await GitCli.RunAsync(dir, args, ct);
        return result.Output.Split(Record, StringSplitOptions.RemoveEmptyEntries).Select(r => ParseCommit(r.TrimEnd('\n'), string.Empty)).OfType<GitCommit>().ToList();
    }

    /// <summary>How many commits a revision (and a path) has.</summary>
    public static async Task<int> CountAsync(string dir, string revision, string? path, CancellationToken ct)
    {
        var args = new List<string> { "rev-list", "--count", "--end-of-options", revision, "--" };
        if (!string.IsNullOrEmpty(path))
        {
            args.Add(path);
        }

        var result = await GitCli.RunAsync(dir, args, ct);
        return int.TryParse(result.Output.Trim(), CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    /// <summary>The commits of <paramref name="head"/> that <paramref name="base"/> does not have (a pull request), oldest first, at most <paramref name="max"/>.</summary>
    public static async Task<IReadOnlyList<GitCommit>> RangeAsync(string dir, string @base, string head, int max, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["log", "--reverse", $"--format={Record}{CommitFormat}", $"--max-count={max}", "--end-of-options", $"{@base}..{head}", "--"], ct);
        return result.Output.Split(Record, StringSplitOptions.RemoveEmptyEntries).Select(r => ParseCommit(r.TrimEnd('\n'), string.Empty)).OfType<GitCommit>().ToList();
    }

    /// <summary>One commit with its whole message; null when there is none.</summary>
    public static async Task<GitCommit?> CommitAsync(string dir, string revision, CancellationToken ct)
    {
        var id = await ResolveAsync(dir, revision, ct);
        if (id is null)
        {
            return null;
        }

        var result = await GitCli.RunAsync(dir, ["show", "-s", $"--format={CommitFormat}%x1f%B", id], ct);
        if (!result.Ok)
        {
            return null;
        }

        var parts = result.Output.Split(Unit);
        var body = parts.Length > 9 ? string.Join(Unit, parts[9..]).TrimEnd('\n') : string.Empty;
        var nl = body.IndexOf('\n');
        body = nl < 0 ? string.Empty : body[(nl + 1)..].Trim('\n');
        return ParseCommit(string.Join(Unit, parts.Take(9)), body);
    }

    private static GitCommit? ParseCommit(string record, string body)
    {
        var p = record.Split(Unit);
        if (p.Length < 9)
        {
            return null;
        }

        var parents = p[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new GitCommit(p[0], parents, new GitSignature(p[2], p[3], Unix(p[4])), new GitSignature(p[5], p[6], Unix(p[7])), p[8], body);
    }

    /// <summary>
    /// The diff between two commits (<paramref name="from"/> null: against the empty tree, the first commit), renames found, at most <paramref name="maxBytes"/> of patch
    /// read (the rest is counted as cut off).
    /// </summary>
    public static async Task<GitDiff> DiffAsync(string dir, string? from, string to, CancellationToken ct, string? path = null, int maxBytes = 12 * 1024 * 1024)
    {
        var args = new List<string> { "diff", "--no-color", "--no-ext-diff", "-M", "--patch", "--end-of-options", from ?? GitNames.EmptyTree, to, "--" };
        if (!string.IsNullOrEmpty(path))
        {
            args.Add(path);
        }

        var result = await GitCli.RunAsync(dir, args, ct, maxOutput: maxBytes);
        var diff = DiffParser.Parse(result.Output);
        return result.Output.Length >= maxBytes ? diff with { Truncated = true } : diff;
    }

    /// <summary>The best common ancestor of two commits; null when they have none.</summary>
    public static async Task<string?> MergeBaseAsync(string dir, string a, string b, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["merge-base", "--end-of-options", a, b], ct);
        var id = result.Output.Trim();
        return result.Ok && GitNames.IsCommitId(id) ? id : null;
    }

    /// <summary>Is <paramref name="ancestor"/> an ancestor of (or equal to) <paramref name="commit"/>?</summary>
    public static async Task<bool> IsAncestorAsync(string dir, string ancestor, string commit, CancellationToken ct)
        => (await GitCli.RunAsync(dir, ["merge-base", "--is-ancestor", "--end-of-options", ancestor, commit], ct)).ExitCode == 0;

    /// <summary>
    /// The paths a commit added, removed and changed, against its first parent (the first commit against nothing; renames count as removed and added), as a push
    /// payload lists them.
    /// </summary>
    public static async Task<(List<string> Added, List<string> Removed, List<string> Modified)> ChangedPathsAsync(string dir, GitCommit commit, CancellationToken ct)
    {
        var args = new List<string> { "diff-tree", "-r", "-z", "--no-commit-id", "--name-status", "--no-renames" };
        if (commit.Parents.Count == 0)
        {
            args.AddRange(["--root", "--end-of-options", commit.Id]);
        }
        else
        {
            args.AddRange(["--end-of-options", commit.Parents[0], commit.Id]);
        }

        var result = await GitCli.RunAsync(dir, args, ct);
        var (added, removed, modified) = (new List<string>(), new List<string>(), new List<string>());
        var parts = result.Ok ? result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var list = parts[i].Trim() switch
            {
                "A" => added,
                "D" => removed,
                _ => modified,
            };
            list.Add(parts[i + 1]);
        }

        return (added, removed, modified);
    }

    /// <summary>
    /// The last commit that changed each entry of a folder: one walk through the history of the folder (newest first) that stops when every entry is found, or after
    /// <paramref name="maxCommits"/> commits (the rest stays unknown).
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, GitLastCommit>> LastCommitsAsync(string dir, string commit, string folder, IReadOnlyCollection<string> names,
        CancellationToken ct, int maxCommits = 3000)
    {
        var found = new Dictionary<string, GitLastCommit>(StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return found;
        }

        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        var prefix = folder.Length == 0 ? string.Empty : folder + "/";
        var args = new List<string> { "log", $"--format={Record}%H%x1f%ct%x1f%s", "--name-only", "-z", "--no-renames", $"--max-count={maxCommits}", "--end-of-options", commit, "--" };
        if (folder.Length > 0)
        {
            args.Add(folder);
        }

        GitLastCommit? current = null;
        await foreach (var item in GitCli.RecordsAsync(dir, args, '\0', ct))
        {
            var text = item;
            var start = text.IndexOf(Record);
            if (start >= 0)
            {
                // "\x1e<id>\x1f<time>\x1f<subject>\n<first path>" or "\x1e<id>…" alone (a commit without files)
                var header = text[(start + 1)..];
                var nl = header.IndexOf('\n');
                var meta = (nl < 0 ? header : header[..nl]).Split(Unit);
                if (meta.Length >= 3)
                {
                    current = new GitLastCommit(meta[0], Unix(meta[1]), meta[2]);
                }

                text = nl < 0 ? string.Empty : header[(nl + 1)..];
            }

            text = text.Trim('\n');
            if (current is null || text.Length == 0 || !text.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = text[prefix.Length..];
            var slash = rest.IndexOf('/');
            var name = slash < 0 ? rest : rest[..slash];
            if (wanted.Remove(name))
            {
                found[name] = current;
                if (wanted.Count == 0)
                {
                    break;
                }
            }
        }

        return found;
    }

    /// <summary>The paths of the files of a commit whose path contains <paramref name="query"/> (any case), at most <paramref name="max"/>.</summary>
    public static async Task<IReadOnlyList<string>> FindFilesAsync(string dir, string commit, string query, int max, CancellationToken ct)
    {
        var list = new List<string>();
        var parts = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        await foreach (var path in GitCli.RecordsAsync(dir, ["ls-tree", "-r", "-z", "--name-only", "--end-of-options", commit], '\0', ct))
        {
            if (parts.All(p => path.Contains(p, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(path);
                if (list.Count >= max)
                {
                    break;
                }
            }
        }

        return list;
    }

    /// <summary>The bytes of the files of a repository on disk.</summary>
    public static long SizeOnDisk(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Is this text (the start of a file) binary? A NUL byte in the first 8000 bytes, like git decides.</summary>
    public static bool IsBinary(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, 8000)].IndexOf((byte)0) >= 0;

    /// <summary>The text of a file (UTF-8, a byte order mark dropped).</summary>
    public static string Text(byte[] bytes)
    {
        var text = new UTF8Encoding(false, false).GetString(bytes);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private static DateTimeOffset Unix(string seconds)
        => long.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : DateTimeOffset.UnixEpoch;
}
