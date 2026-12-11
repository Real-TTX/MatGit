using System.Text;
using MatGit.Localization;
using MatGit.Services.Git;

namespace MatGit.Services;

/// <summary>A file written in the browser: where (branch and path, the old path when it moves), what, and the message of the commit.</summary>
public sealed record FileEdit(string Branch, string? OldPath, string Path, string Content, string Message, string NewBranch);

/// <summary>
/// Commits made in the browser: a new file, a changed file (also renamed), a deleted file, on a branch or on a new branch made from it (to propose the change in a
/// pull request). People who may write; the branch only moves when nobody pushed meanwhile (else the page says so and nothing is lost: the text stays in the form).
/// </summary>
public static class FileEditor
{
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Saves a file. Answers the branch and path it is at now, or the errors by field.</summary>
    public static async Task<(string? Branch, string? Path, List<FieldError> Errors)> SaveAsync(GitContext c, Actor actor, RepoView repo, FileEdit edit, CancellationToken ct = default)
    {
        if (!repo.CanWrite)
        {
            return (null, null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        var errors = new List<FieldError>();
        var path = GitNames.CleanPath(edit.Path);
        if (string.IsNullOrEmpty(path))
        {
            errors.Add(new FieldError(nameof(FileEdit.Path), Text.T("Files.Path.Invalid")));
        }

        var oldPath = string.IsNullOrEmpty(edit.OldPath) ? null : GitNames.CleanPath(edit.OldPath);
        var content = Encoding.UTF8.GetBytes((edit.Content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal));
        if (content.Length > MaxBytes)
        {
            errors.Add(new FieldError(nameof(FileEdit.Content), Text.T("Files.TooLarge", Ui.Bytes(MaxBytes))));
        }

        var dir = c.PathOf(repo.Id);
        var (branch, parent, error) = await TargetAsync(c, dir, repo, edit.Branch, edit.NewBranch, ct);
        if (error is not null)
        {
            errors.Add(error);
        }

        if (errors.Count > 0)
        {
            return (null, null, errors);
        }

        if (parent is not null)
        {
            var existing = await GitReader.EntryAsync(dir, parent, path!, ct);
            if (existing is not null && path != oldPath)
            {
                return (null, null, [new FieldError(nameof(FileEdit.Path), Text.T("Files.Path.Taken"))]);
            }

            if (existing is { Kind: GitEntryKind.Folder })
            {
                return (null, null, [new FieldError(nameof(FileEdit.Path), Text.T("Files.Path.Folder"))]);
            }
        }

        var changes = new List<FileChange>();
        var executable = false;
        if (oldPath is not null && parent is not null && await GitReader.EntryAsync(dir, parent, oldPath, ct) is { } old)
        {
            executable = old.IsExecutable;
            if (oldPath != path)
            {
                changes.Add(new FileChange(oldPath, null));
            }
        }

        changes.Add(new FileChange(path!, content, executable));
        var message = string.IsNullOrWhiteSpace(edit.Message)
            ? Text.T(oldPath is null ? "Files.Message.Add" : "Files.Message.Update", GitNames.FileName(path!))
            : edit.Message.Trim();
        var commit = await GitWriter.CommitFilesAsync(dir, branch, parent, changes, message, Repositories.Signature(actor), ct);
        if (commit is null)
        {
            return (null, null, [new FieldError(string.Empty, Text.T("Files.Moved"))]);
        }

        await ActivityLog.AddAsync(c.Db, actor, "file.edit", repo.Id, repo.FullName, $"{branch}: {path}", $"{repo.Url}/commit/{commit}", ct);
        await PushEvents.AfterChangeAsync(c, actor, repo.Id, [new RefChange("refs/heads/" + branch, parent, commit)], ct);
        return (branch, path, []);
    }

    /// <summary>Deletes a file. Answers the branch it was deleted on, or the message of a refusal.</summary>
    public static async Task<(string? Branch, string? Error)> DeleteAsync(GitContext c, Actor actor, RepoView repo, string branchName, string path, string message, string newBranch,
        CancellationToken ct = default)
    {
        if (!repo.CanWrite)
        {
            return (null, Text.T("Common.NotAllowed"));
        }

        var clean = GitNames.CleanPath(path);
        var dir = c.PathOf(repo.Id);
        var (branch, parent, error) = await TargetAsync(c, dir, repo, branchName, newBranch, ct);
        if (error is not null || parent is null || string.IsNullOrEmpty(clean))
        {
            return (null, error?.Message ?? Text.T("Files.Path.Invalid"));
        }

        if (await GitReader.EntryAsync(dir, parent, clean, ct) is not { Kind: GitEntryKind.File or GitEntryKind.Link })
        {
            return (null, Text.T("Files.Path.Invalid"));
        }

        var text = string.IsNullOrWhiteSpace(message) ? Text.T("Files.Message.Delete", GitNames.FileName(clean)) : message.Trim();
        var commit = await GitWriter.CommitFilesAsync(dir, branch, parent, [new FileChange(clean, null)], text, Repositories.Signature(actor), ct);
        if (commit is null)
        {
            return (null, Text.T("Files.Moved"));
        }

        await ActivityLog.AddAsync(c.Db, actor, "file.edit", repo.Id, repo.FullName, $"{branch}: -{clean}", $"{repo.Url}/commit/{commit}", ct);
        await PushEvents.AfterChangeAsync(c, actor, repo.Id, [new RefChange("refs/heads/" + branch, parent, commit)], ct);
        return (branch, null);
    }

    /// <summary>
    /// The branch the commit goes to and the commit it builds on: the branch itself, or a new branch made from it; an empty repository starts its default branch. A branch
    /// that is there and takes changes only through a pull request (<see cref="BranchRules"/>) takes no commit of the browser; making a branch is always allowed.
    /// </summary>
    private static async Task<(string Branch, string? Parent, FieldError? Error)> TargetAsync(GitContext c, string dir, RepoView repo, string branch, string newBranch,
        CancellationToken ct)
    {
        if (repo.IsEmpty)
        {
            return (repo.DefaultBranch, null, null);
        }

        if (!GitNames.IsRefName(branch))
        {
            return (branch, null, new FieldError("Branch", Text.T("Branches.Unknown")));
        }

        var parent = await GitReader.ResolveAsync(dir, "refs/heads/" + branch, ct);
        if (parent is null)
        {
            return (branch, null, new FieldError("Branch", Text.T("Branches.Unknown")));
        }

        var wanted = (newBranch ?? string.Empty).Trim();
        if (wanted.Length == 0)
        {
            // the message stands at the choice of the target: a new branch is the way out
            return await BranchRules.RefuseAsync(c.Db, repo.Id, branch, delete: false, ct) is { } refused
                ? (branch, null, new FieldError("Target", refused))
                : (branch, parent, null);
        }

        if (!GitNames.IsRefName(wanted))
        {
            return (branch, null, new FieldError("NewBranch", Text.T("Repos.Branch.Invalid")));
        }

        if (await GitReader.ResolveAsync(dir, "refs/heads/" + wanted, ct) is not null)
        {
            return (branch, null, new FieldError("NewBranch", Text.T("Branches.Taken")));
        }

        // the new branch starts where the branch is; the commit then moves it (its old value is the parent, so update-ref creates it with the commit)
        return await GitWriter.UpdateRefAsync(dir, "refs/heads/" + wanted, parent, null, ct)
            ? (wanted, parent, null)
            : (branch, null, new FieldError("NewBranch", Text.T("Branches.Taken")));
    }
}
