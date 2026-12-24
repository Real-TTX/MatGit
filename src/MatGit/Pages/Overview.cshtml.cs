using MatGit.Localization;
using MatGit.Services;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Pages;

/// <summary>The overview of a person: their numbers, what waits for them, the repositories they worked on last, what happened in the repositories they may read.</summary>
public sealed class OverviewModel(IMemoryCache cache) : AppPageModel
{
    public DashboardNumbers Numbers { get; private set; } = null!;

    public AttentionList Attention { get; private set; } = AttentionList.Empty;

    /// <summary>The links to what waits too but has no place in the short list.</summary>
    public IEnumerable<(string Text, string Url)> AttentionMore()
    {
        int Shown(string reason, bool? pulls = null) => Attention.Items.Count(x => x.Reason == reason && (pulls is null || x.Issue.IsPull == pulls));
        if (Attention.Failed > Shown("failed"))
        {
            yield return (Text.T("Attention.All.Mine", Numbers.MyOpenPulls), "/Issues?type=pulls&relation=created");
        }

        if (Attention.Reviews > Shown("review"))
        {
            yield return (Text.T("Attention.All.Reviews", Attention.Reviews), "/Issues?type=pulls&relation=review");
        }

        if (Attention.AssignedIssues > Shown("assigned", false))
        {
            yield return (Text.T("Attention.All.Issues", Attention.AssignedIssues), "/Issues?relation=assigned");
        }

        if (Attention.AssignedPulls > Shown("assigned", true))
        {
            yield return (Text.T("Attention.All.Pulls", Attention.AssignedPulls), "/Issues?type=pulls&relation=assigned");
        }
    }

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
