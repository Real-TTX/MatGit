using MatGit.Controls;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Orgs;

/// <summary>An organization, new or changed (its administrators): name, full name, description, website, location, visibility; Delete at the end of the row.</summary>
public sealed class EditModel : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string FullName { get; set; } = string.Empty;

    [BindProperty] public string Description { get; set; } = string.Empty;

    [BindProperty] public string Website { get; set; } = string.Empty;

    [BindProperty] public string Location { get; set; } = string.Empty;

    [BindProperty] public OwnerVisibility Visibility { get; set; } = OwnerVisibility.Public;

    public bool IsNew => Id is null;

    public string StoredName { get; private set; } = string.Empty;

    public List<Choice> Visibilities { get; } =
    [
        new(nameof(OwnerVisibility.Public), Text.T("Orgs.Public"), Text.T("Orgs.Public.Hint")),
        new(nameof(OwnerVisibility.Private), Text.T("Orgs.Private"), Text.T("Orgs.Private.Hint")),
    ];

    protected override async Task<IActionResult?> BeforeAsync()
    {
        if (Id is { } id)
        {
            var org = await Services.Organizations.GetForAdminAsync(Db, Actor, id, HttpContext.RequestAborted);
            if (org is null)
            {
                return NotFound();
            }

            StoredName = org.Name;
            if (HttpMethods.IsGet(Request.Method))
            {
                Name = org.Name;
                FullName = org.FullName ?? string.Empty;
                Description = org.Description ?? string.Empty;
                Website = org.Website ?? string.Empty;
                Location = org.Location ?? string.Empty;
                Visibility = org.Visibility;
            }
        }
        else if (!await Services.Organizations.CanCreateAsync(Db, Actor, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var (saved, errors, denied) = await Services.Organizations.SaveAsync(Db, Actor, Id, new OrganizationInput(Name, FullName, Description, Website, Location, Visibility),
            HttpContext.RequestAborted);
        if (denied)
        {
            return NotFound();
        }

        if (saved is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T(IsNew ? "Common.CreatedNamed" : "Common.SavedNamed", Name.Trim()));
        return LocalRedirect(IsNew ? "/" + Name.Trim() : $"/Organizations/Edit?id={saved}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || !await Services.Organizations.DeleteAsync(Git, Actor, id, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Common.DeletedNamed", StoredName));
        return LocalRedirect("/Organizations");
    }
}
