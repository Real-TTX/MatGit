using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The check sources of a repository (its administrators): the CI runners and apps with a token of their own, the checks each owns, when it reported last; a search
/// above, New check source below. Each row opens its edit page.
/// </summary>
public sealed class SourcesModel : RepoPageModel
{
    public override string Tab => "settings";

    public List<CheckSourceView> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public bool CanAdd { get; private set; }

    protected override async Task<IActionResult?> LoadAsync()
    {
        var all = await CheckSources.ListAsync(Git, Repo, HttpContext.RequestAborted);
        if (all is null)
        {
            return NotFound();
        }

        var search = ListQuery.Text(Request, "q");
        Items = search is null ? all
            : all.Where(x => x.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Contexts.Any(n => n.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();
        CanAdd = all.Count < CheckSources.MaxPerRepository;
        Toolbar = new ToolbarModel
        {
            Id = "sources",
            Action = $"{Repo.Url}/settings/checks",
            Label = Text.T("Sources.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Sources.Search"),
            Total = all.Count,
            Matching = Items.Count,
            Noun = Text.T("Sources.Many"),
            NounOne = Text.T("Sources.One"),
        };
        return null;
    }

    public void OnGet()
    {
    }
}
