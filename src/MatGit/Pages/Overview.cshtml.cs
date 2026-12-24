using MatGit.Services;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Pages;

/// <summary>The overview of a person: their numbers, what waits for them, the repositories they worked on last, what happened in the repositories they may read.</summary>
public sealed class OverviewModel(IMemoryCache cache) : AppPageModel
{
    public DashboardNumbers Numbers { get; private set; } = null!;

    public List<(IssueRow Issue, string Reason)> Attention { get; private set; } = [];

    public List<RepoRow> Recent { get; private set; } = [];

    public IReadOnlyDictionary<long, RepoGlance> Glances { get; private set; } = new Dictionary<long, RepoGlance>();

    public List<ActivityRow> Feed { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Numbers = await Dashboard.NumbersAsync(Git, Actor, ct);
        Attention = await Issues.AttentionAsync(Git, Actor, 6, ct);
        Recent = (await Repositories.ListAsync(Git, Actor, new RepoCriteria(null, null, null, "updated", true, 1, 6, OnlyMine: true), ct)).Items;
        Glances = await RepoGlances.LoadAsync(Git, cache, Recent, ct);
        Feed = await ActivityLog.FeedAsync(Db, Actor, null, 24, ct);
    }
}
