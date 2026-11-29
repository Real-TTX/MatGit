using MatGit.Controls;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The settings of a repository (its administrators): name, description, website, visibility, archived, the default branch, issues and pull requests on or off;
/// Delete is the last button of the row (FORM-09: no danger zone). The tab Collaborators is the other area.
/// </summary>
public sealed class SettingsModel : RepoPageModel
{
    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Description { get; set; } = string.Empty;

    [BindProperty] public string Website { get; set; } = string.Empty;

    [BindProperty] public bool IsPrivate { get; set; }

    [BindProperty] public bool IsArchived { get; set; }

    [BindProperty] public string DefaultBranch { get; set; } = string.Empty;

    [BindProperty] public bool HasIssues { get; set; }

    [BindProperty] public bool HasPullRequests { get; set; }

    public override string Tab => "settings";

    public List<Choice> Branches { get; private set; } = [];

    public List<Choice> Visibilities { get; } =
    [
        new("false", Text.T("Repos.Public"), Text.T("Repos.Public.Hint")),
        new("true", Text.T("Repos.Private"), Text.T("Repos.Private.Hint")),
    ];

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.CanAdmin)
        {
            return NotFound();
        }

        var (branches, _) = await CodeBrowser.RefNamesAsync(Git, Repo, HttpContext.RequestAborted);
        Branches = branches.Select(b => new Choice(b, b)).ToList();
        return null;
    }

    public void OnGet()
    {
        Name = Repo.Name;
        Description = Repo.Description ?? string.Empty;
        Website = Repo.Website ?? string.Empty;
        IsPrivate = Repo.IsPrivate;
        IsArchived = Repo.IsArchived;
        DefaultBranch = Repo.DefaultBranch;
        HasIssues = Repo.HasIssues;
        HasPullRequests = Repo.HasPullRequests;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var input = new RepoSettingsInput(Name, Description, Website, IsPrivate, IsArchived, DefaultBranch, HasIssues, HasPullRequests);
        var (errors, denied) = await Repositories.UpdateAsync(Git, Actor, Repo.Id, input, HttpContext.RequestAborted);
        if (denied)
        {
            return NotFound();
        }

        if (errors.Count > 0)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T("Common.SavedNamed", Name.Trim()));
        return LocalRedirect($"/{Repo.OwnerName}/{Name.Trim()}/settings");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await Repositories.DeleteAsync(Git, Actor, Repo.Id, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Common.DeletedNamed", Repo.FullName));
        return LocalRedirect("/" + Repo.OwnerName);
    }
}
