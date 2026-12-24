using MatGit.Services;

namespace MatGit.Pages.MyRepos;

/// <summary>The repositories of the person: their own, those of their organizations and those they collaborate on.</summary>
public sealed class IndexModel : AppPageModel
{
    public RepoList List { get; private set; } = null!;

    public RepoTableModel Table { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var criteria = RepoListing.Criteria(Request, onlyMine: true);
        List = await Services.Repositories.ListAsync(Git, Actor, criteria, HttpContext.RequestAborted);
        Table = await RepoTableAsync(List.Items);
        Toolbar = RepoListing.Toolbar("repos", "/Repositories", criteria, List);
        Pager = new PagerModel { Page = criteria.Page, PageSize = criteria.PageSize, Total = List.Matching, Url = Toolbar.UrlWithPage };
    }
}
