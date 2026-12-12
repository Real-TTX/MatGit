using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// A check source (administrators of the repository): a new one (its name and the checks it owns; its token is shown once, right in the answer of the form, and kept
/// nowhere but as a hash), or one that exists (what it owns, when it reported last; Delete ends its token at once). Back, space, Delete at the end.
/// </summary>
public sealed class SourceEditModel : RepoPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Contexts { get; set; } = string.Empty;

    public override string Tab => "settings";

    public CheckSourceView? Existing { get; private set; }

    /// <summary>The source that was just registered (its token is shown once).</summary>
    public NewCheckSource? Created { get; private set; }

    public List<string> RecentChecks { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.CanAdmin)
        {
            return NotFound();
        }

        if (Id is { } id)
        {
            Existing = await CheckSources.GetAsync(Git, Repo, id, HttpContext.RequestAborted);
            if (Existing is null)
            {
                return NotFound();
            }
        }

        RecentChecks = await CommitStatuses.RecentContextsAsync(Git.Db, Repo.Id, 12, HttpContext.RequestAborted);
        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Existing is not null)
        {
            return NotFound();
        }

        var (created, errors) = await CheckSources.CreateAsync(Git, Actor, Repo, new CheckSourceInput(Name, Contexts), HttpContext.RequestAborted);
        if (created is null)
        {
            AddErrors(errors);
            return Page();
        }

        Created = created;
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || await CheckSources.DeleteAsync(Git, Actor, Repo, id, HttpContext.RequestAborted) is not { } name)
        {
            return NotFound();
        }

        Flash(Text.T("Common.DeletedNamed", name));
        return LocalRedirect($"{Repo.Url}/settings/checks");
    }
}
