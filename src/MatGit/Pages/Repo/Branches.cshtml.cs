using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The branches: the default first, how far each is ahead of and behind it, the state of the checks of its last commit, whether a rule protects it, its open pull
/// request; people who may write delete a branch (never the default, never one a rule keeps).
/// </summary>
public sealed class BranchesModel : RepoPageModel
{
    private const int PageSize = 30;

    public override string Tab => "branches";

    public List<BranchRow> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    /// <summary>What the checks of the last commit of each branch on the page add up to.</summary>
    public IReadOnlyDictionary<string, CommitState> States { get; private set; } = new Dictionary<string, CommitState>();

    /// <summary>The branch rules of the repository.</summary>
    public IReadOnlyList<BranchRuleView> Rules { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        var search = ListQuery.Text(Request, "q");
        var sort = ListQuery.Text(Request, "sort") is "name" ? "name" : "updated";
        var desc = ListQuery.Descending(Request, sort == "updated");
        var page = ListQuery.Page(Request);
        var all = await CodeBrowser.BranchesAsync(Git, Repo, HttpContext.RequestAborted);
        IEnumerable<BranchRow> rows = all;
        if (search is not null)
        {
            rows = rows.Where(b => b.Branch.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        rows = (sort, desc) switch
        {
            ("name", false) => rows.OrderBy(b => b.IsDefault ? 0 : 1).ThenBy(b => b.Branch.Name, StringComparer.OrdinalIgnoreCase),
            ("name", true) => rows.OrderBy(b => b.IsDefault ? 0 : 1).ThenByDescending(b => b.Branch.Name, StringComparer.OrdinalIgnoreCase),
            (_, false) => rows.OrderBy(b => b.IsDefault ? 0 : 1).ThenBy(b => b.Branch.Date),
            _ => rows.OrderBy(b => b.IsDefault ? 0 : 1).ThenByDescending(b => b.Branch.Date),
        };
        var matching = rows.ToList();
        Items = ListQuery.Slice(matching, page, PageSize).ToList();
        States = await CommitStatuses.StatesAsync(Git.Db, Repo.Id, Items.Select(b => b.Branch.CommitId), HttpContext.RequestAborted);
        Rules = await BranchRules.AllAsync(Git.Db, Repo.Id, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "branches",
            Action = $"{Repo.Url}/branches",
            Label = Text.T("Branches.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Branches.Search"),
            SortOptions = [new("updated", Text.T("Branches.Sort.Updated")), new("name", Text.T("Common.Name"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "updated",
            DefaultDescending = true,
            Total = all.Count,
            Matching = matching.Count,
            Noun = Text.T("Branches.Many"),
            NounOne = Text.T("Branches.One"),
        };
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = matching.Count, Url = Toolbar.UrlWithPage };
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string name)
    {
        if (await CodeBrowser.DeleteBranchAsync(Git, Actor, Repo.Id, name, HttpContext.RequestAborted) is { } error)
        {
            FlashError(error);
        }
        else
        {
            Flash(Text.T("Branches.Deleted", name));
        }

        return LocalRedirect($"{Repo.Url}/branches");
    }
}
