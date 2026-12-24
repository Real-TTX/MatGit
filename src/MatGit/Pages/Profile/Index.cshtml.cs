using MatGit.Data;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Profile;

/// <summary>
/// The page of a person or an organization (<c>/{owner}</c>): who it is, its repositories (search, filter, sort), for an organization also its members
/// (<c>?tab=members</c>); its own page leads to the settings of the account or of the organization.
/// </summary>
public sealed class IndexModel : AppPageModel
{
    [FromRoute(Name = "owner")] public string Name { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true, Name = "tab")] public string View { get; set; } = "repositories";

    public OwnerView Owner { get; private set; } = null!;

    public RepoList List { get; private set; } = null!;

    public RepoTableModel Table { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public List<MemberRow> Members { get; private set; } = [];

    public bool CanCreate { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        var owner = await Services.Owners.FindAsync(Db, Actor, Name, ct);
        if (owner is null)
        {
            return NotFound();
        }

        if (owner.Name != Name)
        {
            return LocalRedirect("/" + owner.Name + Request.QueryString);
        }

        Owner = owner;
        View = owner.IsOrganization && View == "members" ? "members" : "repositories";
        CanCreate = (await Permissions.RepositoryOwnersAsync(Db, Actor, ct)).Any(o => o.Id == owner.Id);
        if (View == "members")
        {
            Members = await Services.Organizations.MembersAsync(Db, Actor, owner.Id, ct) ?? [];
            return Page();
        }

        var criteria = RepoListing.Criteria(Request, owner.Id);
        List = await Services.Repositories.ListAsync(Git, Actor, criteria, ct);
        Table = await RepoTableAsync(List.Items);
        Toolbar = RepoListing.Toolbar("owner-repos", "/" + owner.Name, criteria, List);
        Pager = new PagerModel { Page = criteria.Page, PageSize = criteria.PageSize, Total = List.Matching, Url = Toolbar.UrlWithPage };
        return Page();
    }

    public bool IsMe => Owner.Kind == OwnerKind.User && Owner.Id == Actor.OwnerId;
}
