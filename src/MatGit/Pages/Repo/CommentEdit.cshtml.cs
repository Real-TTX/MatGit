using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>The edit page of a comment (its author, administrators of the repository): the text, Save, Back, and Delete at the end.</summary>
public sealed class CommentEditModel : RepoPageModel
{
    [FromRoute(Name = "number")] public int Number { get; set; }

    [FromRoute(Name = "id")] public long CommentId { get; set; }

    [BindProperty] public string Body { get; set; } = string.Empty;

    public IssueView Issue { get; private set; } = null!;

    public override string Tab => Issue?.IsPull == true ? "pulls" : "issues";

    public string ViewUrl => $"{Repo.Url}/{(Issue.IsPull ? "pulls" : "issues")}/{Number}";

    private CommentView? _comment;

    protected override async Task<IActionResult?> LoadAsync()
    {
        var got = await Issues.GetAsync(Git, Actor, Repo, Number, HttpContext.RequestAborted);
        _comment = got?.Timeline.FirstOrDefault(c => c.Id == CommentId && c.Kind == CommentKind.Comment && c.CanEdit);
        if (got is null || _comment is null)
        {
            return NotFound();
        }

        Issue = got.Value.Issue;
        return null;
    }

    public void OnGet() => Body = _comment!.Body;

    public async Task<IActionResult> OnPostAsync()
    {
        if (string.IsNullOrWhiteSpace(Body))
        {
            ModelState.AddModelError(nameof(Body), Text.T("Issues.Comment.Required"));
            return Page();
        }

        if (!await Issues.EditCommentAsync(Git, Actor, Repo, CommentId, Body, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Common.Saved"));
        return LocalRedirect($"{ViewUrl}#comment-{CommentId}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await Issues.DeleteCommentAsync(Git, Actor, Repo, CommentId, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Issues.CommentDeleted"));
        return LocalRedirect(ViewUrl);
    }
}
