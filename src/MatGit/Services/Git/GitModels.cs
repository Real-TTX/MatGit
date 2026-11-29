namespace MatGit.Services.Git;

/// <summary>A person as git writes them into a commit.</summary>
public sealed record GitSignature(string Name, string Email, DateTimeOffset When);

/// <summary>One commit: its id, parents, author, committer and message.</summary>
public sealed record GitCommit(string Id, IReadOnlyList<string> Parents, GitSignature Author, GitSignature Committer, string Subject, string Body)
{
    public string ShortId => Id.Length > 10 ? Id[..10] : Id;

    public bool IsMerge => Parents.Count > 1;
}

/// <summary>A branch with the commit it points to.</summary>
public sealed record GitBranch(string Name, string CommitId, DateTimeOffset Date, string Subject, string AuthorName);

/// <summary>A tag with the commit it points to (annotated or not).</summary>
public sealed record GitTag(string Name, string CommitId, DateTimeOffset Date, string Subject, bool Annotated);

/// <summary>What an entry of a tree is.</summary>
public enum GitEntryKind
{
    File,
    Folder,
    Link,

    /// <summary>A submodule (a commit of another repository).</summary>
    Submodule,
}

/// <summary>One entry of a tree (a folder of a commit).</summary>
public sealed record GitTreeEntry(string Name, string Path, GitEntryKind Kind, string Mode, string ObjectId, long Size)
{
    public bool IsExecutable => Mode == "100755";
}

/// <summary>The last commit that changed an entry of a folder.</summary>
public sealed record GitLastCommit(string Id, DateTimeOffset Date, string Subject);

/// <summary>A line of a diff: context, added or removed, with its numbers in the old and the new file.</summary>
public enum DiffLineKind
{
    Context,
    Added,
    Removed,
}

public sealed record DiffLine(DiffLineKind Kind, int? OldNumber, int? NewNumber, string Text);

/// <summary>A hunk: the head (<c>@@ -1,4 +1,5 @@ the function</c>) and its lines.</summary>
public sealed record DiffHunk(string Header, IReadOnlyList<DiffLine> Lines);

/// <summary>What happened to a file in a diff.</summary>
public enum DiffStatus
{
    Modified,
    Added,
    Deleted,
    Renamed,
    Copied,
}

/// <summary>The changes of one file.</summary>
public sealed record DiffFile(string OldPath, string NewPath, DiffStatus Status, bool IsBinary, int Additions, int Deletions, IReadOnlyList<DiffHunk> Hunks, bool TooLarge)
{
    public string Path => Status == DiffStatus.Deleted ? OldPath : NewPath;
}

/// <summary>A diff: its files, how many lines were added and removed, and whether it was cut off (too many files or lines).</summary>
public sealed record GitDiff(IReadOnlyList<DiffFile> Files, int Additions, int Deletions, bool Truncated)
{
    public static readonly GitDiff Empty = new([], 0, 0, false);
}

/// <summary>A change of a ref by a push: the branch or tag, before and after (null = created or deleted).</summary>
public sealed record RefChange(string Ref, string? Before, string? After)
{
    public bool IsBranch => Ref.StartsWith("refs/heads/", StringComparison.Ordinal);

    public bool IsTag => Ref.StartsWith("refs/tags/", StringComparison.Ordinal);

    public string ShortName => IsBranch ? Ref["refs/heads/".Length..] : IsTag ? Ref["refs/tags/".Length..] : Ref;

    public bool Created => Before is null && After is not null;

    public bool Deleted => After is null && Before is not null;
}

/// <summary>A change of a file for a commit made in the browser: new content, or the file removed (<see cref="Content"/> null).</summary>
public sealed record FileChange(string Path, byte[]? Content, bool Executable = false);

/// <summary>The outcome of trying to merge two commits without a work tree: the tree, or the files in conflict.</summary>
public sealed record MergeCheck(string? Tree, IReadOnlyList<string> Conflicts)
{
    public bool Clean => Tree is not null && Conflicts.Count == 0;
}
