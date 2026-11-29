using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;

namespace MatGit.Pages.Admin;

/// <summary>Every organization of the installation for the administrators, with New organization below.</summary>
public sealed class OrganizationsModel : AppPageModel
{
    public List<(OwnerRow Row, AccessLevel Access, int Members)> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var all = await Services.Organizations.MineAsync(Db, Actor, null, true, HttpContext.RequestAborted);
        Items = search is null ? all : await Services.Organizations.MineAsync(Db, Actor, search, true, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "admin-orgs",
            Action = "/Admin/Organizations",
            Label = Text.T("Orgs.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Orgs.Search"),
            Total = all.Count,
            Matching = Items.Count,
            Noun = Text.T("Orgs.Many"),
            NounOne = Text.T("Orgs.One"),
        };
    }
}
