using MatGit.Controls;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>A new issue: title and text (Markdown); labels and the assignee for people who may write.</summary>
public sealed class IssueNewModel : RepoPageModel
{
    [BindProperty] public string Title { get; set; } = string.Empty;

    [BindProperty] public string Body { get; set; } = string.Empty;

    [BindProperty] public string Assignee { get; set; } = string.Empty;

    /// <summary>The labels as the picker posts them: ids joined by a comma.</summary>
    [BindProperty] public string LabelIds { get; set; } = string.Empty;

    public override string Tab => "issues";

    public List<Choice> LabelChoices { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!SignedIn)
        {
            return SignInFirst();
        }

        if (!Issues.CanOpen(Repo, Actor) || !Repo.HasIssues)
        {
            return NotFound();
        }

        LabelChoices = (await Labels.AllAsync(Db, Repo.Id, HttpContext.RequestAborted))
            .Select(l => new Choice(l.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Name, l.Description, l.Colour)).ToList();
        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var (number, errors) = await Issues.CreateAsync(Git, Actor, Repo, new IssueInput(Title, Body, Assignee, Ids(LabelIds)), HttpContext.RequestAborted);
        if (number is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T("Issues.Created", number));
        return LocalRedirect($"{Repo.Url}/issues/{number}");
    }
}
