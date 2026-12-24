using System.Globalization;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The issues (<c>/owner/repo/issues</c>) or the pull requests (<c>/owner/repo/pulls</c>) of a repository: the toolbar with the search, the filters (state, label,
/// assignee, author) and the sort, the table, the pager, and below it New issue (or New pull request) and Labels.
/// </summary>
public sealed class IssuesModel : RepoPageModel
{
    private const int PageSize = 25;

    public bool IsPulls { get; private set; }

    public override string Tab => IsPulls ? "pulls" : "issues";

    public IssueList List { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    protected override Task<IActionResult?> LoadAsync()
    {
        IsPulls = Request.Path.Value!.Split('/') is { Length: > 3 } parts && parts[3] == "pulls";
        return Task.FromResult<IActionResult?>(IsPulls ? Repo.HasPullRequests ? null : NotFound() : Repo.HasIssues ? null : NotFound());
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var state = ListQuery.Text(Request, "state") is "closed" or "all" ? ListQuery.Text(Request, "state")! : "open";
        State = state;
        long? label = long.TryParse(ListQuery.Text(Request, "label"), NumberStyles.None, CultureInfo.InvariantCulture, out var l) ? l : null;
        var assignee = ListQuery.Text(Request, "assignee") is "me" or "none" ? ListQuery.Text(Request, "assignee") : null;
        var author = ListQuery.Text(Request, "author") is "me" ? "me" : null;
        var sort = ListQuery.Text(Request, "sort") is "updated" or "comments" or "created" ? ListQuery.Text(Request, "sort")! : "created";
        var desc = ListQuery.Descending(Request, true);
        var page = ListQuery.Page(Request);
        List = await Issues.ListAsync(Git, Actor, Repo, new IssueCriteria(search, state, label, assignee, author, sort, desc, page, PageSize, IsPulls), HttpContext.RequestAborted);
        var labels = await Labels.AllAsync(Db, Repo.Id, HttpContext.RequestAborted);
        var filters = new List<FilterField>
        {
            new("state", Text.T("Issues.State"), [new("open", Text.T("Issues.OpenCount", List.Open)), new("closed", Text.T("Issues.ClosedCount", List.Closed)), new("all", Text.T("Lists.All"))],
                state == "open" ? null : state),
        };
        if (labels.Count > 0)
        {
            filters.Add(new FilterField("label", Text.T("Labels.One"), labels.Select(x => new FilterOption(x.Id.ToString(CultureInfo.InvariantCulture), x.Name)).ToList(), label?.ToString(CultureInfo.InvariantCulture)));
        }

        if (SignedIn)
        {
            filters.Add(new FilterField("assignee", Text.T("Issues.Assignee"), [new("me", Text.T("Issues.AssignedToMe")), new("none", Text.T("Issues.Unassigned"))], assignee));
            filters.Add(new FilterField("author", Text.T("Issues.Col.Author"), [new("me", Text.T("Issues.CreatedByMe"))], author));
        }

        Toolbar = new ToolbarModel
        {
            Id = IsPulls ? "pulls" : "issues",
            Action = $"{Repo.Url}/{(IsPulls ? "pulls" : "issues")}",
            Label = Text.T(IsPulls ? "Pulls.Title" : "Issues.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T(IsPulls ? "Pulls.Search" : "Issues.Search"),
            Filters = filters,
            SortOptions = [new("created", Text.T("Issues.Sort.Created")), new("updated", Text.T("Issues.Col.Updated")), new("comments", Text.T("Issues.Col.Comments"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "created",
            DefaultDescending = true,
            Total = List.Total,
            Matching = List.Matching,
            Noun = Text.T(IsPulls ? "Pulls.Many" : "Issues.Many"),
            NounOne = Text.T(IsPulls ? "Pulls.One" : "Issues.One"),
        };
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = List.Matching, Url = Toolbar.UrlWithPage };
        return Page();
    }

    /// <summary>open, closed or all: the state the list shows.</summary>
    public string State { get; private set; } = "open";

    /// <summary>The same list with another state, on its first page.</summary>
    public string StateUrl(string state)
    {
        var url = Toolbar.UrlWithout("state");
        return state == "open" ? url : $"{url}{(url.Contains('?') ? '&' : '?')}state={state}";
    }

    public bool CanOpen => Issues.CanOpen(Repo, Actor);
}
