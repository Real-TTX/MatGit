using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Pages.Repo;

/// <summary>The history of a ref (and of a path in it): <c>/owner/repo/commits/&lt;ref&gt;/&lt;path&gt;</c>, newest first, 30 a page.</summary>
public sealed class CommitsModel(IMemoryCache cache) : RepoPageModel
{
    private const int PageSize = 30;

    [FromRoute(Name = "path")] public string? Address { get; set; }

    public override string Tab => "commits";

    public RefPath At { get; private set; } = null!;

    public IReadOnlyList<GitCommit> Commits { get; private set; } = [];

    /// <summary>What the checks of each commit on the page add up to.</summary>
    public IReadOnlyDictionary<string, CommitState> States { get; private set; } = new Dictionary<string, CommitState>();

    public PagerModel Pager { get; private set; } = null!;

    public RefDialogModel Refs { get; private set; } = null!;

    public int Total { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (await CodeBrowser.ResolveAsync(Git, Repo, Address, ct) is not { } at)
        {
            return NotFound();
        }

        At = at;
        var page = ListQuery.Page(Request);
        (Commits, Total) = await CodeBrowser.HistoryAsync(Git, cache, Repo, at, page, PageSize, ct);
        States = await CommitStatuses.StatesAsync(Git.Db, Repo.Id, Commits.Select(x => x.Id), ct);
        var url = $"{Repo.Url}/commits/{at.RefUrl}" + (at.Path.Length > 0 ? "/" + at.PathUrl : string.Empty);
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = Total, Url = p => p <= 1 ? url : $"{url}?page={p}" };
        var (branches, tags) = await CodeBrowser.RefNamesAsync(Git, Repo, ct);
        Refs = new RefDialogModel("ref-commits", at, branches, tags, Repo.DefaultBranch,
            r => $"{Repo.Url}/commits/{GitNames.UrlPath(r)}" + (at.Path.Length > 0 ? "/" + at.PathUrl : string.Empty));
        return Page();
    }
}
