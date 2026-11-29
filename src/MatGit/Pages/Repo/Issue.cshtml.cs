using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>One issue: its text, its timeline, labels and assignee beside it, the comment at the end (with Close or Reopen).</summary>
public sealed class IssueModel : RepoPageModel
{
    [FromRoute(Name = "number")] public int Number { get; set; }

    [BindProperty] public string Body { get; set; } = string.Empty;

    public override string Tab => "issues";

    public IssueView Issue { get; private set; } = null!;

    public List<CommentView> Timeline { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        var got = await Issues.GetAsync(Git, Actor, Repo, Number, HttpContext.RequestAborted);
        if (got is null)
        {
            return NotFound();
        }

        if (got.Value.Issue.IsPull)
        {
            return LocalRedirect($"{Repo.Url}/pulls/{Number}");
        }

        if (!Repo.HasIssues)
        {
            return NotFound();
        }

        (Issue, Timeline) = got.Value;
        return null;
    }

    public void OnGet()
    {
    }

    /// <summary>A comment, and with <c>close</c> closing or reopening at the same time.</summary>
    public async Task<IActionResult> OnPostAsync(bool? close)
    {
        if (!SignedIn)
        {
            return SignInFirst();
        }

        var (ok, error, _) = await Issues.CommentAsync(Git, Actor, Repo, Number, Body, close, HttpContext.RequestAborted);
        if (!ok)
        {
            if (error is not null)
            {
                ModelState.AddModelError(error.Field, error.Message);
                return Page();
            }

            return NotFound();
        }

        if (close is { } c)
        {
            Flash(Text.T(c ? "Issues.ClosedDone" : "Issues.Reopened"));
        }

        return LocalRedirect($"{Repo.Url}/issues/{Number}#comment-body");
    }
}
