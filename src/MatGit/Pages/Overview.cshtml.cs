using MatGit.Services;

namespace MatGit.Pages;

/// <summary>The overview of a person: their numbers, the repositories they worked on last, what happened in the repositories they may read.</summary>
public sealed class OverviewModel : AppPageModel
{
    public DashboardNumbers Numbers { get; private set; } = null!;

    public List<RepoRow> Recent { get; private set; } = [];

    public List<ActivityRow> Feed { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Numbers = await Dashboard.NumbersAsync(Git, Actor, ct);
        Recent = (await Repositories.ListAsync(Git, Actor, new RepoCriteria(null, null, null, "updated", true, 1, 8, OnlyMine: true), ct)).Items;
        Feed = await ActivityLog.FeedAsync(Db, Actor, null, 30, ct);
    }
}
