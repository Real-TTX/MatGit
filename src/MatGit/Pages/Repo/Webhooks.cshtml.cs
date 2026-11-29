using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Hooks;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// The webhooks of a repository (its administrators): the list with the address, the events, whether it is active and how its last delivery went; a search above,
/// New webhook below. Each row opens its edit page with the recent deliveries.
/// </summary>
public sealed class WebhooksModel : RepoPageModel
{
    public override string Tab => "settings";

    public List<WebhookRow> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public bool CanAdd { get; private set; }

    protected override async Task<IActionResult?> LoadAsync()
    {
        var all = await Webhooks.ListAsync(Git, Repo, HttpContext.RequestAborted);
        if (all is null)
        {
            return NotFound();
        }

        var search = ListQuery.Text(Request, "q");
        Items = search is null ? all : all.Where(h => h.Url.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        CanAdd = all.Count < Webhooks.MaxPerRepository;
        Toolbar = new ToolbarModel
        {
            Id = "hooks",
            Action = $"{Repo.Url}/settings/hooks",
            Label = Text.T("Webhooks.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Webhooks.Search"),
            Total = all.Count,
            Matching = Items.Count,
            Noun = Text.T("Webhooks.Many"),
            NounOne = Text.T("Webhooks.One"),
        };
        return null;
    }

    public void OnGet()
    {
    }
}
