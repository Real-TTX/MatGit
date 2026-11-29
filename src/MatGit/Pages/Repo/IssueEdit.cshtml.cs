using MatGit.Controls;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The edit page of an issue or a pull request (<c>…/issues/5/edit</c>, <c>…/pulls/5/edit</c>): title and text for the author and people who may write, labels and
/// the assignee for people who may write; Delete (an issue, administrators of the repository) is the last button.
/// </summary>
public sealed class IssueEditModel : RepoPageModel
{
    [FromRoute(Name = "number")] public int Number { get; set; }

    [BindProperty] public string Title { get; set; } = string.Empty;

    [BindProperty] public string Body { get; set; } = string.Empty;

    [BindProperty] public string Assignee { get; set; } = string.Empty;

    [BindProperty] public string LabelIds { get; set; } = string.Empty;

    public IssueView Issue { get; private set; } = null!;

    public List<Choice> LabelChoices { get; private set; } = [];

    public override string Tab => Issue?.IsPull == true ? "pulls" : "issues";

    public string ViewUrl => $"{Repo.Url}/{(Issue.IsPull ? "pulls" : "issues")}/{Number}";

    protected override async Task<IActionResult?> LoadAsync()
    {
        var got = await Issues.GetAsync(Git, Actor, Repo, Number, HttpContext.RequestAborted);
        if (got is null || !got.Value.Issue.CanEdit)
        {
            return NotFound();
        }

        Issue = got.Value.Issue;
        LabelChoices = (await Labels.AllAsync(Db, Repo.Id, HttpContext.RequestAborted))
            .Select(l => new Choice(l.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Name, l.Description, l.Colour)).ToList();
        return null;
    }

    public void OnGet()
    {
        Title = Issue.Title;
        Body = Issue.Body;
        Assignee = Issue.AssigneeName ?? string.Empty;
        LabelIds = string.Join(',', Issue.Labels.Select(l => l.Id));
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var (errors, denied) = await Issues.UpdateAsync(Git, Actor, Repo, Number, new IssueInput(Title, Body, Assignee, Ids(LabelIds)), HttpContext.RequestAborted);
        if (denied)
        {
            return NotFound();
        }

        if (errors.Count > 0)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T("Common.Saved"));
        return LocalRedirect(ViewUrl);
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await Issues.DeleteAsync(Git, Actor, Repo, Number, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Issues.Deleted", Number));
        return LocalRedirect($"{Repo.Url}/issues");
    }
}
