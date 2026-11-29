using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>One commit: its message, author and committer, parents, and its diff against the first parent.</summary>
public sealed class CommitModel : RepoPageModel
{
    [FromRoute(Name = "sha")] public string Sha { get; set; } = string.Empty;

    public override string Tab => "commits";

    public GitCommit Commit { get; private set; } = null!;

    public GitDiff Diff { get; private set; } = GitDiff.Empty;

    public async Task<IActionResult> OnGetAsync()
    {
        if (await CodeBrowser.CommitAsync(Git, Repo, Sha, HttpContext.RequestAborted) is not { } found)
        {
            return NotFound();
        }

        (Commit, Diff) = found;
        return Page();
    }
}
