using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>The tags, newest first, each with its commit and its archives.</summary>
public sealed class TagsModel : RepoPageModel
{
    private const int PageSize = 30;

    public override string Tab => "tags";

    public List<GitTag> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var sort = ListQuery.Text(Request, "sort") is "name" ? "name" : "date";
        var desc = ListQuery.Descending(Request, true);
        var page = ListQuery.Page(Request);
        var all = await CodeBrowser.TagsAsync(Git, Repo, HttpContext.RequestAborted);
        IEnumerable<GitTag> rows = all;
        if (search is not null)
        {
            rows = rows.Where(t => t.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || t.Subject.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        rows = (sort, desc) switch
        {
            ("name", false) => rows.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase),
            ("name", true) => rows.OrderByDescending(t => t.Name, StringComparer.OrdinalIgnoreCase),
            (_, false) => rows.OrderBy(t => t.Date),
            _ => rows.OrderByDescending(t => t.Date),
        };
        var matching = rows.ToList();
        Items = ListQuery.Slice(matching, page, PageSize).ToList();
        Toolbar = new ToolbarModel
        {
            Id = "tags",
            Action = $"{Repo.Url}/tags",
            Label = Text.T("Tags.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Tags.Search"),
            SortOptions = [new("date", Text.T("Commits.Col.Date")), new("name", Text.T("Common.Name"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "date",
            DefaultDescending = true,
            Total = all.Count,
            Matching = matching.Count,
            Noun = Text.T("Tags.Many"),
            NounOne = Text.T("Tags.One"),
        };
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = matching.Count, Url = Toolbar.UrlWithPage };
        return Page();
    }
}
