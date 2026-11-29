using MatGit.Controls;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>A fork: a copy of the repository for the person or one of their organizations, linked to the original (pull requests go back to it).</summary>
public sealed class ForkModel : RepoPageModel
{
    [BindProperty] public long OwnerId { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    public List<Choice> Owners { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!SignedIn)
        {
            return SignInFirst();
        }

        var owners = await Permissions.RepositoryOwnersAsync(Db, Actor, HttpContext.RequestAborted);
        Owners = owners.Select(o => new Choice(o.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), o.Name, o.Kind == Data.OwnerKind.User ? Text.T("Owners.You") : o.FullName)).ToList();
        return null;
    }

    public IActionResult OnGet()
    {
        OwnerId = Actor.OwnerId ?? 0;
        Name = Repo.Name;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var (created, errors) = await Repositories.ForkAsync(Git, Actor, Repo.Id, OwnerId, Name, HttpContext.RequestAborted);
        if (created is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T("Repos.Forked", created.FullName));
        return LocalRedirect(created.Url);
    }
}
