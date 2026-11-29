using System.Text;
using MatGit.Services.Git;

namespace MatGit.Tests;

/// <summary>A bare repository in a folder of its own for one test (made with the code of MatGit itself), removed afterwards.</summary>
public sealed class GitTestRepo : IAsyncDisposable
{
    private static readonly object Gate = new();
    private static bool _configured;

    private GitTestRepo(string root)
    {
        Root = root;
        Dir = Path.Combine(root, "repo.git");
    }

    public string Root { get; }

    public string Dir { get; }

    public static readonly GitSignature Ada = new("Ada Lovelace", "ada@example.com", DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));

    /// <summary>git runs with an empty configuration of its own in the tests too (nothing of the machine's ~/.gitconfig).</summary>
    public static void ConfigureGit()
    {
        lock (Gate)
        {
            if (_configured)
            {
                return;
            }

            var config = Path.Combine(Path.GetTempPath(), "matgit-tests-gitconfig");
            File.WriteAllText(config, string.Empty);
            GitCli.GlobalConfig = config;
            _configured = true;
        }
    }

    public static async Task<GitTestRepo> CreateAsync(string branch = "main")
    {
        ConfigureGit();
        var repo = new GitTestRepo(Path.Combine(Path.GetTempPath(), "matgit-git-" + Guid.NewGuid().ToString("N")[..12]));
        Directory.CreateDirectory(repo.Root);
        await GitWriter.InitAsync(repo.Dir, branch, CancellationToken.None);
        return repo;
    }

    /// <summary>A commit of text files on a branch (on top of where it is, or the first one).</summary>
    public async Task<string> CommitAsync(string branch, string message, params (string Path, string? Text)[] files)
    {
        var parent = await GitReader.ResolveAsync(Dir, "refs/heads/" + branch, CancellationToken.None);
        var changes = files.Select(f => new FileChange(f.Path, f.Text is null ? null : Encoding.UTF8.GetBytes(f.Text))).ToList();
        var commit = await GitWriter.CommitFilesAsync(Dir, branch, parent, changes, message, Ada, CancellationToken.None);
        return commit ?? throw new InvalidOperationException("The branch moved.");
    }

    public static void DeleteFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            GitWriter.Remove(path);
        }
        catch (IOException)
        {
            // a file still open on Windows: the temporary folder is cleaned by the system
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        DeleteFolder(Root);
        return ValueTask.CompletedTask;
    }
}
