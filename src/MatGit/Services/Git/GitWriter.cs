using System.Text;

namespace MatGit.Services.Git;

/// <summary>
/// Changes a bare repository without a work tree: creates it, commits files (through a temporary index), merges, moves and deletes refs, copies a repository (a
/// fork, an import). A ref is always moved with its old value as a condition (<c>git update-ref</c>), so two changes at the same moment never lose one.
/// </summary>
public static class GitWriter
{
    private const string Zero = "0000000000000000000000000000000000000000";

    /// <summary>Creates an empty bare repository whose HEAD names <paramref name="branch"/>.</summary>
    public static async Task InitAsync(string dir, string branch, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
        await Require(GitCli.RunAsync(null, ["init", "--bare", "--quiet", "--initial-branch=" + branch, dir], ct), "init");
        await ConfigureAsync(dir, ct);
    }

    /// <summary>The settings every repository of MatGit has: partial clones may be served, nothing is logged for refs (the activity log is MatGit's).</summary>
    public static async Task ConfigureAsync(string dir, CancellationToken ct)
    {
        await GitCli.RunAsync(dir, ["config", "uploadpack.allowFilter", "true"], ct);
        await GitCli.RunAsync(dir, ["config", "receive.advertisePushOptions", "true"], ct);
        await GitCli.RunAsync(dir, ["config", "core.logAllRefUpdates", "false"], ct);
        await GitCli.RunAsync(dir, ["config", "gc.autoDetach", "false"], ct);

        // the refs MatGit keeps for itself are not offered to clients, and nobody pushes to the heads of pull requests
        await GitCli.RunAsync(dir, ["config", "transfer.hideRefs", "refs/matgit"], ct);
        await GitCli.RunAsync(dir, ["config", "receive.hideRefs", "refs/pull"], ct);
    }

    /// <summary>Points HEAD at a branch (the default branch of the repository).</summary>
    public static Task SetHeadAsync(string dir, string branch, CancellationToken ct)
        => Require(GitCli.RunAsync(dir, ["symbolic-ref", "HEAD", "refs/heads/" + branch], ct), "symbolic-ref");

    /// <summary>
    /// Makes a commit on <paramref name="branch"/> with the changes of files: the tree of <paramref name="parent"/> (or nothing) with the files changed, written through a
    /// temporary index. The branch moves only when it still is at <paramref name="parent"/>; answers the new commit, or null when the branch moved meanwhile.
    /// </summary>
    public static async Task<string?> CommitFilesAsync(string dir, string branch, string? parent, IReadOnlyList<FileChange> changes, string message, GitSignature author,
        CancellationToken ct)
    {
        var index = Path.Combine(Path.GetTempPath(), "matgit-index-" + Guid.NewGuid().ToString("n"));
        var env = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = index };
        try
        {
            await Require(GitCli.RunAsync(dir, parent is null ? ["read-tree", "--empty"] : ["read-tree", "--end-of-options", parent], ct, env: env), "read-tree");
            var info = new StringBuilder();
            foreach (var change in changes)
            {
                if (change.Content is null)
                {
                    info.Append("0 ").Append(Zero).Append('\t').Append(change.Path).Append('\0');
                    continue;
                }

                var blob = await HashObjectAsync(dir, change.Content, ct);
                info.Append(change.Executable ? "100755 " : "100644 ").Append(blob).Append('\t').Append(change.Path).Append('\0');
            }

            await Require(GitCli.RunAsync(dir, ["update-index", "-z", "--index-info"], ct, info.ToString(), env), "update-index");
            var tree = (await Require(GitCli.RunAsync(dir, ["write-tree"], ct, env: env), "write-tree")).Output.Trim();
            var commit = await CommitTreeAsync(dir, tree, parent is null ? [] : [parent], message, author, author, ct);
            return await UpdateRefAsync(dir, "refs/heads/" + branch, commit, parent, ct) ? commit : null;
        }
        finally
        {
            try
            {
                File.Delete(index);
                File.Delete(index + ".lock");
            }
            catch (IOException)
            {
                // a temporary file; the system cleans it up
            }
        }
    }

    /// <summary>Writes the bytes as a blob and answers its id.</summary>
    public static async Task<string> HashObjectAsync(string dir, byte[] content, CancellationToken ct)
    {
        using var input = new MemoryStream(content);
        using var output = new MemoryStream();
        var (code, error) = await GitCli.StreamAsync(dir, ["hash-object", "-w", "--stdin"], input, output, ct);
        if (code != 0)
        {
            throw new GitException("hash-object: " + error);
        }

        return Encoding.ASCII.GetString(output.ToArray()).Trim();
    }

    /// <summary>A commit of a tree with its parents (author and committer as given, the message as it is).</summary>
    public static async Task<string> CommitTreeAsync(string dir, string tree, IReadOnlyList<string> parents, string message, GitSignature author, GitSignature committer,
        CancellationToken ct)
    {
        var args = new List<string> { "commit-tree", tree };
        foreach (var p in parents)
        {
            args.Add("-p");
            args.Add(p);
        }

        args.Add("-F");
        args.Add("-");
        var env = new Dictionary<string, string?>
        {
            ["GIT_AUTHOR_NAME"] = author.Name,
            ["GIT_AUTHOR_EMAIL"] = author.Email,
            ["GIT_AUTHOR_DATE"] = author.When.ToUnixTimeSeconds() + " +0000",
            ["GIT_COMMITTER_NAME"] = committer.Name,
            ["GIT_COMMITTER_EMAIL"] = committer.Email,
            ["GIT_COMMITTER_DATE"] = committer.When.ToUnixTimeSeconds() + " +0000",
        };
        var text = message.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";
        return (await Require(GitCli.RunAsync(dir, args, ct, text, env), "commit-tree")).Output.Trim();
    }

    /// <summary>Moves a ref to <paramref name="value"/> when it still is at <paramref name="old"/> (null: when it does not exist yet). False when it moved meanwhile.</summary>
    public static async Task<bool> UpdateRefAsync(string dir, string name, string value, string? old, CancellationToken ct)
        => (await GitCli.RunAsync(dir, ["update-ref", name, value, old ?? Zero], ct)).Ok;

    /// <summary>Deletes a ref (when it still is at <paramref name="old"/>, if given).</summary>
    public static async Task<bool> DeleteRefAsync(string dir, string name, string? old, CancellationToken ct)
        => (await GitCli.RunAsync(dir, old is null ? ["update-ref", "-d", name] : ["update-ref", "-d", name, old], ct)).Ok;

    /// <summary>
    /// Merges two commits without a work tree (<c>git merge-tree --write-tree</c>, git 2.38 and later): the tree of the merge, or the files in conflict.
    /// </summary>
    public static async Task<MergeCheck> MergeTreeAsync(string dir, string ours, string theirs, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(dir, ["merge-tree", "--write-tree", "--name-only", "--no-messages", "--end-of-options", ours, theirs], ct);
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return result.ExitCode switch
        {
            0 when lines.Length > 0 => new MergeCheck(lines[0].Trim(), []),
            1 when lines.Length > 0 => new MergeCheck(null, lines.Skip(1).Distinct(StringComparer.Ordinal).ToList()),
            _ => throw new GitException("merge-tree: " + result.Error.Trim()),
        };
    }

    /// <summary>The tree of a commit.</summary>
    public static async Task<string> TreeOfAsync(string dir, string commit, CancellationToken ct)
        => (await Require(GitCli.RunAsync(dir, ["rev-parse", "--verify", "--end-of-options", commit + "^{tree}"], ct), "rev-parse")).Output.Trim();

    /// <summary>Copies a repository of this installation (a fork): a bare clone that shares nothing it does not have to, without the remote.</summary>
    public static async Task CloneLocalAsync(string source, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await Require(GitCli.RunAsync(null, ["clone", "--bare", "--quiet", "--no-hardlinks", "--", source, target], ct, timeout: TimeSpan.FromMinutes(30)), "clone");
        await GitCli.RunAsync(target, ["remote", "remove", "origin"], ct);
        await ConfigureAsync(target, ct);
    }

    /// <summary>
    /// Imports a repository from an address on the web (http or https only: <c>protocol.allow=never</c> for every other transport, so no <c>file://</c> or <c>ext::</c>):
    /// a bare clone of its branches and tags, without the remote afterwards. A password goes as a header of this one call, never into the configuration.
    /// </summary>
    public static async Task<GitResult> ImportAsync(string url, string target, string? username, string? password, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var args = new List<string> { "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "-c", "protocol.http.allow=always", "-c", "http.followRedirects=initial" };
        if (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password))
        {
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            args.Add("-c");
            args.Add("http.extraHeader=Authorization: Basic " + basic);
        }

        args.AddRange(["clone", "--bare", "--quiet", "--", url, target]);
        var result = await GitCli.RunAsync(null, args, ct, timeout: TimeSpan.FromHours(1));
        if (result.Ok)
        {
            await GitCli.RunAsync(target, ["remote", "remove", "origin"], ct);
            await ConfigureAsync(target, ct);
        }

        return result;
    }

    /// <summary>Fetches a branch of another repository of this installation into a ref of this one (the head of a pull request from a fork).</summary>
    public static Task<GitResult> FetchAsync(string dir, string source, string branch, string into, CancellationToken ct)
        => GitCli.RunAsync(dir, ["fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--", source, $"+refs/heads/{branch}:{into}"], ct, timeout: TimeSpan.FromMinutes(30));

    /// <summary>Packs loose objects when git thinks it is time.</summary>
    public static Task<GitResult> MaintainAsync(string dir, CancellationToken ct)
        => GitCli.RunAsync(dir, ["gc", "--auto", "--quiet"], ct, timeout: TimeSpan.FromMinutes(30));

    /// <summary>Removes the folder of a repository (it was deleted).</summary>
    public static void Remove(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(dir, recursive: true);
    }

    private static async Task<GitResult> Require(Task<GitResult> call, string what)
    {
        var result = await call;
        return result.Ok ? result : throw new GitException($"{what}: {result.Error.Trim()}");
    }
}
