using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Orgs;

/// <summary>The members of an organization (its administrators): the list with remove in the row, a form to add a person or change their level.</summary>
public sealed class MembersModel : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long Id { get; set; }

    [BindProperty] public string Who { get; set; } = string.Empty;

    [BindProperty] public AccessLevel Access { get; set; } = AccessLevel.Write;

    public OwnerView Org { get; private set; } = null!;

    public List<MemberRow> Items { get; private set; } = [];

    protected override async Task<IActionResult?> BeforeAsync()
    {
        var org = await Services.Organizations.GetForAdminAsync(Db, Actor, Id, HttpContext.RequestAborted);
        if (org is null)
        {
            return NotFound();
        }

        Org = org;
        Items = await Services.Organizations.MembersAsync(Db, Actor, Id, HttpContext.RequestAborted) ?? [];
        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await Services.Organizations.SetMemberAsync(Db, Actor, Id, Who, Access, HttpContext.RequestAborted) is { } error)
        {
            ModelState.AddModelError(error.Field, error.Message);
            return Page();
        }

        Flash(Text.T("Members.Added", Who.Trim()));
        return LocalRedirect($"/Organizations/Members?id={Id}");
    }

    public async Task<IActionResult> OnPostRemoveAsync(long userId)
    {
        if (await Services.Organizations.RemoveMemberAsync(Db, Actor, Id, userId, HttpContext.RequestAborted) is { } error)
        {
            FlashError(error.Message);
        }
        else
        {
            Flash(Text.T("Members.Removed"));
        }

        return LocalRedirect($"/Organizations/Members?id={Id}");
    }
}
