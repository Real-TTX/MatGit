namespace MatGit.Services.Git;

/// <summary>
/// Where the repositories are: one bare repository per <see cref="MatGit.Data.Repository"/>, named after its id (<c>/data/repositories/42.git</c>). An id never changes,
/// so renaming a repository or giving it to another owner moves nothing on disk.
/// </summary>
public sealed class RepositoryStore
{
    public RepositoryStore(string dataDirectory)
    {
        Root = Path.GetFullPath(Path.Combine(dataDirectory, "repositories"));
        Directory.CreateDirectory(Root);
        Incoming = Path.Combine(Root, ".incoming");
        Directory.CreateDirectory(Incoming);
        Hooks = Path.GetFullPath(Path.Combine(dataDirectory, "hooks"));
        GitHooks.Write(Hooks);
    }

    public string Root { get; }

    /// <summary>The hooks of a push over HTTP (<see cref="GitHooks.PreReceive"/>, written at every start), outside the repositories so nobody pushes a hook of their own.</summary>
    public string Hooks { get; }

    /// <summary>A folder for repositories being made (an import, a fork): they are moved into place only when they are complete.</summary>
    public string Incoming { get; }

    public string PathOf(long repositoryId) => Path.Combine(Root, $"{repositoryId}.git");

    public bool Exists(long repositoryId) => Directory.Exists(PathOf(repositoryId));

    /// <summary>A fresh folder in <see cref="Incoming"/> for a repository that is being made.</summary>
    public string NewIncoming() => Path.Combine(Incoming, Guid.NewGuid().ToString("n") + ".git");

    /// <summary>Moves a repository made in <see cref="Incoming"/> to its place.</summary>
    public void Adopt(string incoming, long repositoryId)
    {
        var target = PathOf(repositoryId);
        if (Directory.Exists(target))
        {
            GitWriter.Remove(target);
        }

        Directory.Move(incoming, target);
    }

    /// <summary>The free space of the volume (bytes), or -1 when it cannot be read.</summary>
    public long FreeSpace()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return -1;
        }
    }
}
