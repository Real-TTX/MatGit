using MatGit.Localization;
using MatGit.Services;

namespace MatGit.Pages.MyIssues;

/// <summary>The issues or pull requests (<c>?type=pulls</c>) of every repository the person may read that they wrote or are assigned to, or that wait for their review.</summary>
public sealed class IndexModel : AppPageModel
{
    private const int PageSize = 25;

    public bool IsPulls { get; private set; }

    public IssueList List { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        IsPulls = ListQuery.Text(Request, "type") == "pulls";
        var search = ListQuery.Text(Request, "q");
        var state = ListQuery.Text(Request, "state") is "closed" or "all" ? ListQuery.Text(Request, "state")! : "open";
        var relation = ListQuery.Text(Request, "relation") is "assigned" or "created" || (IsPulls && ListQuery.Text(Request, "relation") == "review") ? ListQuery.Text(Request, "relation")! : "any";
        var sort = ListQuery.Text(Request, "sort") is "updated" or "comments" or "created" ? ListQuery.Text(Request, "sort")! : "updated";
        var desc = ListQuery.Descending(Request, true);
        var page = ListQuery.Page(Request);
        List = await Issues.MineAsync(Git, Actor, new IssueCriteria(search, state, null, null, null, sort, desc, page, PageSize, IsPulls), relation, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "mine",
            Action = "/Issues",
            Label = Text.T(IsPulls ? "Pulls.Title" : "Issues.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T(IsPulls ? "Pulls.Search" : "Issues.Search"),
            Filters =
            [
                new FilterField("state", Text.T("Issues.State"), [new("open", Text.T("Issues.OpenCount", List.Open)), new("closed", Text.T("Issues.ClosedCount", List.Closed)), new("all", Text.T("Lists.All"))],
                    state == "open" ? null : state),
                new FilterField("relation", Text.T("Issues.Relation"), [new("assigned", Text.T("Issues.AssignedToMe")), new("created", Text.T("Issues.CreatedByMe")), .. IsPulls ? [new FilterOption("review", Text.T("Attention.Review"))] : Array.Empty<FilterOption>()], relation == "any" ? null : relation),
            ],
            SortOptions = [new("updated", Text.T("Issues.Col.Updated")), new("created", Text.T("Issues.Sort.Created")), new("comments", Text.T("Issues.Col.Comments"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "updated",
            DefaultDescending = true,
            Total = List.Total,
            Matching = List.Matching,
            Noun = Text.T(IsPulls ? "Pulls.Many" : "Issues.Many"),
            NounOne = Text.T(IsPulls ? "Pulls.One" : "Issues.One"),
            Keep = IsPulls ? new Dictionary<string, string?> { ["type"] = "pulls" } : new Dictionary<string, string?>(),
        };
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = List.Matching, Url = Toolbar.UrlWithPage };
    }
}
