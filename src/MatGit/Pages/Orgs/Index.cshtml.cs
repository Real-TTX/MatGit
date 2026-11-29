using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;

namespace MatGit.Pages.Orgs;

/// <summary>The organizations of the person, with their level in each; New organization below (when the installation allows it).</summary>
public sealed class IndexModel : AppPageModel
{
    public List<(OwnerRow Row, AccessLevel Access, int Members)> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public bool CanCreate { get; private set; }

    public async Task OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var all = await Services.Organizations.MineAsync(Db, Actor, null, false, HttpContext.RequestAborted);
        Items = search is null ? all : await Services.Organizations.MineAsync(Db, Actor, search, false, HttpContext.RequestAborted);
        CanCreate = await Services.Organizations.CanCreateAsync(Db, Actor, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "orgs",
            Action = "/Organizations",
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
