using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;

namespace MatGit.Pages.Explore;

/// <summary>The people or the organizations the actor may see (the tabs Users and Organizations of Explore).</summary>
public abstract class OwnerListModel(OwnerKind kind) : AppPageModel
{
    private const int PageSize = 30;

    public OwnerKind Kind => kind;

    public List<OwnerRow> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var sort = ListQuery.Text(Request, "sort") is "created" or "repositories" ? ListQuery.Text(Request, "sort")! : "name";
        var desc = ListQuery.Descending(Request, sort != "name");
        var page = ListQuery.Page(Request);
        var (items, total, matching) = await Services.Owners.ListAsync(Db, Actor, kind, search, sort, desc, page, PageSize, HttpContext.RequestAborted);
        Items = items;
        var users = kind == OwnerKind.User;
        Toolbar = new ToolbarModel
        {
            Id = users ? "users" : "orgs",
            Action = users ? "/Explore/Users" : "/Explore/Organizations",
            Label = Text.T(users ? "Explore.Users" : "Orgs.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T(users ? "Explore.Users.Search" : "Orgs.Search"),
            SortOptions = [new("name", Text.T("Common.Name")), new("repositories", Text.T("Repos.Title")), new("created", Text.T("Explore.Joined"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "name",
            Total = total,
            Matching = matching,
            Noun = Text.T(users ? "Explore.Users.Many" : "Orgs.Many"),
            NounOne = Text.T(users ? "Explore.Users.One" : "Orgs.One"),
        };
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = matching, Url = Toolbar.UrlWithPage };
    }
}
