using MatGit.Services;

namespace MatGit.Pages.Explore;

/// <summary>Every repository the actor may read (a visitor: the public ones), with search, filter and sort; <c>?starred=1</c> the starred ones.</summary>
public sealed class IndexModel : AppPageModel
{
    public RepoList List { get; private set; } = null!;

    public RepoTableModel Table { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var criteria = RepoListing.Criteria(Request);
        List = await Services.Repositories.ListAsync(Git, Actor, criteria, HttpContext.RequestAborted);
        Table = await RepoTableAsync(List.Items);
        Toolbar = RepoListing.Toolbar("explore", "/Explore", criteria, List);
        Pager = new PagerModel { Page = criteria.Page, PageSize = criteria.PageSize, Total = List.Matching, Url = Toolbar.UrlWithPage };
    }
}
