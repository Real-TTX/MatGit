using MatGit.Controls;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>The people given access to a repository (its administrators): the list, a form to add a person with a level, remove in the row.</summary>
public sealed class CollaboratorsModel : RepoPageModel
{
    [BindProperty] public string Who { get; set; } = string.Empty;

    [BindProperty] public AccessLevel Access { get; set; } = AccessLevel.Write;

    public override string Tab => "settings";

    public List<MemberRow> Items { get; private set; } = [];

    public static List<Choice> Levels { get; } =
    [
        new(nameof(AccessLevel.Read), Text.T("Access.Read"), Text.T("Access.Read.Hint")),
        new(nameof(AccessLevel.Write), Text.T("Access.Write"), Text.T("Access.Write.Hint")),
        new(nameof(AccessLevel.Admin), Text.T("Access.Admin"), Text.T("Access.Admin.Hint")),
    ];

    protected override async Task<IActionResult?> LoadAsync()
    {
        var list = await Collaborators.ListAsync(Git, Actor, Repo.Id, HttpContext.RequestAborted);
        if (list is null)
        {
            return NotFound();
        }

        Items = list;
        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await Collaborators.SetAsync(Git, Actor, Repo.Id, Who, Access, HttpContext.RequestAborted) is { } error)
        {
            ModelState.AddModelError(error.Field, error.Message);
            return Page();
        }

        Flash(Text.T("Collaborators.Added", Who.Trim()));
        return LocalRedirect($"{Repo.Url}/settings/collaborators");
    }

    public async Task<IActionResult> OnPostRemoveAsync(long userId)
    {
        await Collaborators.RemoveAsync(Git, Actor, Repo.Id, userId, HttpContext.RequestAborted);
        Flash(Text.T("Collaborators.Removed"));
        return LocalRedirect($"{Repo.Url}/settings/collaborators");
    }
}
