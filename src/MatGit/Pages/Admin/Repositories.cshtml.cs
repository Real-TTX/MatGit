using MatGit.Services;

namespace MatGit.Pages.Admin;

/// <summary>Every repository of the installation for the administrators (the settings of each are its own page).</summary>
public sealed class RepositoriesModel : AppPageModel
{
    public RepoList List { get; private set; } = null!;

    public RepoTableModel Table { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var criteria = RepoListing.Criteria(Request);
        List = await Services.Repositories.ListAsync(Git, Actor, criteria, HttpContext.RequestAborted);
        Table = await RepoTableAsync(List.Items, admin: true);
        Toolbar = RepoListing.Toolbar("admin-repos", "/Admin/Repositories", criteria, List);
        Pager = new PagerModel { Page = criteria.Page, PageSize = criteria.PageSize, Total = List.Matching, Url = Toolbar.UrlWithPage };
    }
}
