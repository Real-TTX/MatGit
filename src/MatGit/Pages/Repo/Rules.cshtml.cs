using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The branch rules of a repository (its administrators): the pattern, what it forbids, the checks a pull request needs; a search above, New rule below. Each row
/// opens its edit page.
/// </summary>
public sealed class RulesModel : RepoPageModel
{
    public override string Tab => "settings";

    public List<BranchRuleView> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public bool CanAdd { get; private set; }

    /// <summary>The check sources and the checks they own: a required check no source owns can be reported by everybody who may write.</summary>
    public List<CheckClaim> Claims { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        var all = await BranchRules.ListAsync(Git, Repo, HttpContext.RequestAborted);
        if (all is null)
        {
            return NotFound();
        }

        var search = ListQuery.Text(Request, "q");
        Items = search is null ? all : all.Where(x => x.Pattern.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        CanAdd = all.Count < BranchRules.MaxPerRepository;
        Claims = await CheckSources.ClaimsAsync(Git.Db, Repo.Id, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "rules",
            Action = $"{Repo.Url}/settings/branches",
            Label = Text.T("Rules.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Rules.Search"),
            Total = all.Count,
            Matching = Items.Count,
            Noun = Text.T("Rules.Many"),
            NounOne = Text.T("Rules.One"),
        };
        return null;
    }

    public void OnGet()
    {
    }
}
