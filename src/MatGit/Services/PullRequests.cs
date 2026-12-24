using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>Where the changes of a pull request come from: a branch of the repository itself or of one of its forks.</summary>
public sealed record HeadOption(long RepositoryId, string OwnerName, string RepoName, string Branch, bool SameRepository)
{
    /// <summary>How the head is written in an address: <c>branch</c> for the repository itself, <c>owner:branch</c> for a fork.</summary>
    public string Spec => SameRepository ? Branch : $"{OwnerName}:{Branch}";

    public string Label => SameRepository ? Branch : $"{OwnerName}/{RepoName}:{Branch}";
}

/// <summary>Two branches compared (the page of a new pull request): the commits and the diff of the head since it left the base.</summary>
public sealed record CompareView(string BaseBranch, HeadOption Head, string BaseCommit, string HeadCommit, string? MergeBase, IReadOnlyList<GitCommit> Commits, GitDiff Diff,
    int? ExistingNumber, MergeCheck? Merge);

/// <summary>A pull request with its branches and its state.</summary>
public sealed record PullView(IssueView Issue, long HeadRepositoryId, string HeadOwner, string HeadRepo, string HeadBranch, string BaseBranch, string? HeadCommit,
    bool IsMerged, DateTime? MergedDate, string? MergedBy, string? MergeCommit, MergeStyle? Style, bool HeadGone, bool SameRepository)
{
    public string HeadLabel => SameRepository ? HeadBranch : $"{HeadOwner}/{HeadRepo}:{HeadBranch}";
}

/// <summary>
/// Whether a pull request can be merged now, and how: <see cref="CanMerge"/> is about the code (no conflicts), <see cref="Gate"/> about the checks the base branch
/// requires (<see cref="BranchRules"/>).
/// </summary>
public sealed record Mergeability(bool CanMerge, bool UpToDate, bool FastForward, IReadOnlyList<string> Conflicts, string? Problem, CheckGate? Gate = null)
{
    public bool ChecksPassed => Gate?.Passed ?? true;
}

/// <summary>
/// Pull requests: the changes of a branch (of the repository or of a fork) proposed for a branch of the repository. Their conversation is an issue
/// (<see cref="Issues"/>); here are the branches: the head is fetched into the base repository as <c>refs/pull/&lt;number&gt;/head</c>, so its commits and its diff can
/// be shown and merged without a work tree (<see cref="GitWriter.MergeTreeAsync"/>). Opening needs a signed-in reader of the base (and a reader of the head);
/// merging needs <see cref="AccessLevel.Write"/> on the base.
/// </summary>
public static class PullRequests
{
    public const int MaxCommits = 250;

    /// <summary>The heads a pull request into this repository can have: its own branches and those of its forks the actor may read.</summary>
    public static async Task<List<HeadOption>> HeadOptionsAsync(GitContext c, Actor actor, RepoView repo, CancellationToken ct = default)
    {
        var options = new List<HeadOption>();
        if (!repo.IsEmpty)
        {
            options.AddRange((await GitReader.BranchesAsync(c.PathOf(repo.Id), ct)).Select(b => new HeadOption(repo.Id, repo.OwnerName, repo.Name, b.Name, true)));
        }

        var forks = await Permissions.Readable(c.Db, actor).Where(r => r.ForkOfId == repo.Id && !r.IsEmpty)
            .Select(r => new { r.Id, Owner = r.Owner!.Name, r.Name }).OrderBy(r => r.Owner).Take(30).ToListAsync(ct);
        foreach (var fork in forks)
        {
            options.AddRange((await GitReader.BranchesAsync(c.PathOf(fork.Id), ct)).Select(b => new HeadOption(fork.Id, fork.Owner, fork.Name, b.Name, false)));
        }

        return options;
    }

    /// <summary>The head of an address (<c>branch</c> or <c>owner:branch</c>) among the options; null when it is none of them.</summary>
    public static HeadOption? FindHead(IReadOnlyList<HeadOption> options, string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            return null;
        }

        var colon = spec.IndexOf(':');
        return colon < 0
            ? options.FirstOrDefault(o => o.SameRepository && o.Branch == spec)
            : options.FirstOrDefault(o => !o.SameRepository && o.OwnerName.Equals(spec[..colon], StringComparison.OrdinalIgnoreCase) && o.Branch == spec[(colon + 1)..]);
    }

    /// <summary>Compares a head with a base branch of the repository: what a pull request would bring. Null when a branch is not there.</summary>
    public static async Task<CompareView?> CompareAsync(GitContext c, Actor actor, RepoView repo, string baseBranch, HeadOption head, CancellationToken ct = default)
    {
        var dir = c.PathOf(repo.Id);
        var baseCommit = GitNames.IsRefName(baseBranch) ? await GitReader.ResolveAsync(dir, "refs/heads/" + baseBranch, ct) : null;
        if (baseCommit is null)
        {
            return null;
        }

        string? headCommit;
        if (head.SameRepository)
        {
            headCommit = await GitReader.ResolveAsync(dir, "refs/heads/" + head.Branch, ct);
        }
        else
        {
            // the commits of the fork are fetched into a ref of their own of the base, so the base can compare them
            var scratch = "refs/matgit/compare/" + head.RepositoryId;
            var fetched = await GitWriter.FetchAsync(dir, c.PathOf(head.RepositoryId), head.Branch, scratch, ct);
            headCommit = fetched.Ok ? await GitReader.ResolveAsync(dir, scratch, ct) : null;
        }

        if (headCommit is null)
        {
            return null;
        }

        var mergeBase = await GitReader.MergeBaseAsync(dir, baseCommit, headCommit, ct);
        var commits = await GitReader.RangeAsync(dir, baseCommit, headCommit, MaxCommits, ct);
        var diff = commits.Count == 0 ? GitDiff.Empty : await GitReader.DiffAsync(dir, mergeBase, headCommit, ct);
        var existing = await c.Db.PullRequests.AsNoTracking()
            .Where(p => p.Issue!.RepositoryId == repo.Id && !p.Issue.IsClosed && p.BaseBranch == baseBranch && p.HeadRepositoryId == head.RepositoryId && p.HeadBranch == head.Branch)
            .Select(p => (int?)p.Issue!.Number).FirstOrDefaultAsync(ct);
        MergeCheck? merge = commits.Count == 0 || mergeBase is null ? null : await GitWriter.MergeTreeAsync(dir, baseCommit, headCommit, ct);
        return new CompareView(baseBranch, head, baseCommit, headCommit, mergeBase, commits, diff, existing, merge);
    }

    /// <summary>Opens a pull request. Answers its number, or the errors by field.</summary>
    public static async Task<(int? Number, List<FieldError> Errors)> CreateAsync(GitContext c, Actor actor, RepoView repo, string baseBranch, string headSpec, IssueInput input,
        CancellationToken ct = default)
    {
        if (!Issues.CanOpen(repo, actor) || !repo.HasPullRequests)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        var head = FindHead(await HeadOptionsAsync(c, actor, repo, ct), headSpec);
        var compare = head is null ? null : await CompareAsync(c, actor, repo, baseBranch, head, ct);
        if (head is null || compare is null)
        {
            return (null, [new FieldError("Head", Text.T("Pulls.Branch.Unknown"))]);
        }

        if (compare.ExistingNumber is { } open)
        {
            return (null, [new FieldError("Head", Text.T("Pulls.Exists", open))]);
        }

        if (compare.Commits.Count == 0)
        {
            return (null, [new FieldError("Head", Text.T("Pulls.Nothing"))]);
        }

        if (head.SameRepository && head.Branch == baseBranch)
        {
            return (null, [new FieldError("Head", Text.T("Pulls.Same"))]);
        }

        var (issue, errors) = await Issues.NewAsync(c, actor, repo, input, isPull: true, ct);
        if (issue is null)
        {
            return (null, errors);
        }

        var pull = new PullRequest
        {
            IssueId = issue.Id,
            HeadRepositoryId = head.RepositoryId,
            HeadBranch = head.Branch,
            BaseBranch = baseBranch,
            HeadCommit = compare.HeadCommit,
        };
        c.Db.PullRequests.Add(pull);
        await c.Db.SaveChangesAsync(ct);
        await GitWriter.UpdateRefAsync(c.PathOf(repo.Id), $"refs/pull/{issue.Number}/head", compare.HeadCommit, null, ct);
        await ActivityLog.AddAsync(c.Db, actor, "pull.open", repo.Id, $"{repo.FullName}#{issue.Number}", issue.Title, $"{repo.Url}/pulls/{issue.Number}", ct);
        await Notifications.IssueEventAsync(c, actor, repo, issue.Id, Text.T("Mail.PullOpened"), issue.Body, ct);
        await Webhooks.IssueAsync(c, actor, repo, issue.Number, "opened", null, ct);
        return (issue.Number, []);
    }

    /// <summary>The pull request of a number, its head fetched again when it is open; null when there is none.</summary>
    public static async Task<PullView?> GetAsync(GitContext c, Actor actor, RepoView repo, int number, CancellationToken ct = default)
    {
        var got = await Issues.GetAsync(c, actor, repo, number, ct);
        if (got is null || !got.Value.Issue.IsPull)
        {
            return null;
        }

        var pull = await c.Db.PullRequests.FirstOrDefaultAsync(p => p.IssueId == got.Value.Issue.Id, ct);
        if (pull is null)
        {
            return null;
        }

        var head = await c.Db.Repositories.AsNoTracking().IgnoreQueryFilters().Where(r => r.Id == pull.HeadRepositoryId)
            .Select(r => new { r.Name, Owner = r.Owner!.Name, Gone = r.UpdateState == SoftEntity.Deleted }).FirstOrDefaultAsync(ct);
        var headGone = head is null || head.Gone;
        if (!pull.IsMerged && !got.Value.Issue.IsClosed && !headGone)
        {
            headGone = !await SyncHeadAsync(c, repo, number, pull, ct);
        }

        var mergedBy = pull.MergedById is { } by ? await c.Db.Users.Where(u => u.Id == by).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) : null;
        return new PullView(got.Value.Issue, pull.HeadRepositoryId, head?.Owner ?? "?", head?.Name ?? "?", pull.HeadBranch, pull.BaseBranch, pull.HeadCommit, pull.IsMerged,
            pull.MergedDate, mergedBy, pull.MergeCommit, pull.Style, headGone, pull.HeadRepositoryId == repo.Id);
    }

    /// <summary>The timeline of a pull request (its issue).</summary>
    public static async Task<List<CommentView>> TimelineAsync(GitContext c, Actor actor, RepoView repo, int number, CancellationToken ct = default)
        => (await Issues.GetAsync(c, actor, repo, number, ct))?.Timeline ?? [];

    /// <summary>Fetches the head branch into <c>refs/pull/N/head</c> of the base; false when the branch is gone (the last fetched head stays).</summary>
    private static async Task<bool> SyncHeadAsync(GitContext c, RepoView repo, int number, PullRequest pull, CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        var source = c.PathOf(pull.HeadRepositoryId);
        var current = await GitReader.ResolveAsync(source, "refs/heads/" + pull.HeadBranch, ct);
        if (current is null)
        {
            return false;
        }

        if (current != pull.HeadCommit || await GitReader.ResolveAsync(dir, $"refs/pull/{number}/head", ct) != current)
        {
            var fetched = await GitWriter.FetchAsync(dir, source, pull.HeadBranch, $"refs/pull/{number}/head", ct);
            if (!fetched.Ok)
            {
                return false;
            }

            pull.HeadCommit = current;
            await c.Db.SaveChangesAsync(ct);
        }

        return true;
    }

    /// <summary>The range of a pull request: from where its head left the base (or, once merged, the base of the merge) to its head.</summary>
    private static async Task<(string? From, string? To)> RangeOfAsync(GitContext c, RepoView repo, PullView pull, CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        var to = await GitReader.ResolveAsync(dir, $"refs/pull/{pull.Issue.Number}/head", ct) ?? pull.HeadCommit;
        if (to is null)
        {
            return (null, null);
        }

        if (pull.IsMerged)
        {
            var stored = await c.Db.PullRequests.AsNoTracking().Where(p => p.IssueId == pull.Issue.Id).Select(p => p.MergeBase).FirstOrDefaultAsync(ct);
            return (stored, to);
        }

        var baseCommit = await GitReader.ResolveAsync(dir, "refs/heads/" + pull.BaseBranch, ct);
        return (baseCommit is null ? null : await GitReader.MergeBaseAsync(dir, baseCommit, to, ct), to);
    }

    public static async Task<IReadOnlyList<GitCommit>> CommitsAsync(GitContext c, RepoView repo, PullView pull, CancellationToken ct = default)
    {
        var (from, to) = await RangeOfAsync(c, repo, pull, ct);
        return to is null ? [] : from is null ? await GitReader.LogAsync(c.PathOf(repo.Id), to, null, 0, MaxCommits, ct) : await GitReader.RangeAsync(c.PathOf(repo.Id), from, to, MaxCommits, ct);
    }

    public static async Task<GitDiff> DiffAsync(GitContext c, RepoView repo, PullView pull, CancellationToken ct = default)
    {
        var (from, to) = await RangeOfAsync(c, repo, pull, ct);
        return to is null ? GitDiff.Empty : await GitReader.DiffAsync(c.PathOf(repo.Id), from, to, ct);
    }

    /// <summary>Can the pull request be merged now: no conflicts, something to merge, the base branch there.</summary>
    public static async Task<Mergeability> MergeabilityAsync(GitContext c, RepoView repo, PullView pull, CancellationToken ct = default)
    {
        if (pull.IsMerged || pull.Issue.IsClosed)
        {
            return new Mergeability(false, false, false, [], null);
        }

        var dir = c.PathOf(repo.Id);
        var baseCommit = await GitReader.ResolveAsync(dir, "refs/heads/" + pull.BaseBranch, ct);
        var head = await GitReader.ResolveAsync(dir, $"refs/pull/{pull.Issue.Number}/head", ct);
        if (baseCommit is null || head is null)
        {
            return new Mergeability(false, false, false, [], Text.T("Pulls.Branch.Unknown"));
        }

        if (await GitReader.IsAncestorAsync(dir, head, baseCommit, ct))
        {
            return new Mergeability(false, true, false, [], null);
        }

        var fastForward = await GitReader.IsAncestorAsync(dir, baseCommit, head, ct);
        var check = await GitWriter.MergeTreeAsync(dir, baseCommit, head, ct);
        var gate = await BranchRules.CheckAsync(c, repo, pull.BaseBranch, head, ct);
        return new Mergeability(check.Clean, false, fastForward, check.Conflicts, null, gate);
    }

    /// <summary>Merges a pull request (people who may write the base): a merge commit, one squashed commit or a fast-forward. The message of a refusal, or null.</summary>
    public static async Task<string?> MergeAsync(GitContext c, Actor actor, RepoView repo, int number, MergeStyle style, string message, bool deleteBranch, CancellationToken ct = default)
    {
        if (!repo.CanWrite)
        {
            return Text.T("Common.NotAllowed");
        }

        var pull = await GetAsync(c, actor, repo, number, ct);
        if (pull is null || pull.IsMerged || pull.Issue.IsClosed)
        {
            return Text.T("Pulls.NotOpen");
        }

        var dir = c.PathOf(repo.Id);
        var baseCommit = await GitReader.ResolveAsync(dir, "refs/heads/" + pull.BaseBranch, ct);
        var head = await GitReader.ResolveAsync(dir, $"refs/pull/{number}/head", ct);
        if (baseCommit is null || head is null)
        {
            return Text.T("Pulls.Branch.Unknown");
        }

        if (await GitReader.IsAncestorAsync(dir, head, baseCommit, ct))
        {
            return Text.T("Pulls.UpToDate");
        }

        // the checks the base branch requires, at the head that is merged now
        var gate = await BranchRules.CheckAsync(c, repo, pull.BaseBranch, head, ct);
        if (!gate.Passed)
        {
            return Text.T("Pulls.ChecksMissing", string.Join(", ", gate.Missing));
        }

        var mergeBase = await GitReader.MergeBaseAsync(dir, baseCommit, head, ct);
        var signature = Repositories.Signature(actor);
        var title = $"{pull.Issue.Title} (#{number})";
        var text = string.IsNullOrWhiteSpace(message) ? string.Empty : "\n\n" + message.Trim();
        string result;
        switch (style)
        {
            case MergeStyle.FastForward:
                if (!await GitReader.IsAncestorAsync(dir, baseCommit, head, ct))
                {
                    return Text.T("Pulls.NoFastForward");
                }

                result = head;
                break;
            case MergeStyle.Squash:
            case MergeStyle.Merge:
                var check = await GitWriter.MergeTreeAsync(dir, baseCommit, head, ct);
                if (!check.Clean)
                {
                    return Text.T("Pulls.Conflicts", string.Join(", ", check.Conflicts.Take(10)));
                }

                if (style == MergeStyle.Squash)
                {
                    var commits = await GitReader.RangeAsync(dir, baseCommit, head, MaxCommits, ct);
                    var list = string.Join('\n', commits.Select(x => "* " + x.Subject));
                    result = await GitWriter.CommitTreeAsync(dir, check.Tree!, [baseCommit], title + (text.Length > 0 ? text : "\n\n" + list), signature, signature, ct);
                }
                else
                {
                    var merge = $"Merge pull request #{number} from {pull.HeadLabel}\n\n{pull.Issue.Title}{text}";
                    result = await GitWriter.CommitTreeAsync(dir, check.Tree!, [baseCommit, head], merge, signature, signature, ct);
                }

                break;
            default:
                return Text.T("Pulls.Style.Invalid");
        }

        if (!await GitWriter.UpdateRefAsync(dir, "refs/heads/" + pull.BaseBranch, result, baseCommit, ct))
        {
            return Text.T("Pulls.BaseMoved");
        }

        var row = await c.Db.PullRequests.Include(p => p.Issue).FirstAsync(p => p.IssueId == pull.Issue.Id, ct);
        row.IsMerged = true;
        row.MergedDate = DateTime.UtcNow;
        row.MergedById = actor.UserId;
        row.MergeCommit = result;
        row.MergeBase = mergeBase;
        row.HeadCommit = head;
        row.Style = style;
        row.Issue!.IsClosed = true;
        row.Issue.ClosedDate = DateTime.UtcNow;
        c.Db.IssueComments.Add(new IssueComment { IssueId = row.IssueId, AuthorId = actor.UserId, Kind = CommentKind.Merged, Detail = result });
        await c.Db.SaveChangesAsync(ct);
        await IssueCounters.RefreshAsync(c.Db, repo.Id, ct);
        await ActivityLog.AddAsync(c.Db, actor, "pull.merge", repo.Id, $"{repo.FullName}#{number}", pull.Issue.Title, $"{repo.Url}/pulls/{number}", ct);
        await PushEvents.AfterChangeAsync(c, actor, repo.Id, [new RefChange("refs/heads/" + pull.BaseBranch, baseCommit, result)], ct, fromMerge: true);
        await Notifications.IssueEventAsync(c, actor, repo, pull.Issue.Id, Text.T("Mail.Merged"), null, ct);

        // a merge is "closed" with merged = true, as in Gitea and GitHub
        await Webhooks.IssueAsync(c, actor, repo, number, "closed", null, ct);

        if (deleteBranch)
        {
            var headRepo = await Repositories.GetAsync(c, actor, pull.HeadRepositoryId, ct);
            if (headRepo is { CanWrite: true } && pull.HeadBranch != headRepo.DefaultBranch)
            {
                await CodeBrowser.DeleteBranchAsync(c, actor, headRepo.Id, pull.HeadBranch, ct);
            }
        }

        return null;
    }

    /// <summary>The open pull requests whose head is a branch of this repository, by branch (the page Branches).</summary>
    public static async Task<Dictionary<string, int>> OpenByHeadAsync(AppDbContext db, long repoId, CancellationToken ct)
    {
        var rows = await db.PullRequests.AsNoTracking().Where(p => p.HeadRepositoryId == repoId && p.Issue!.RepositoryId == repoId && !p.Issue.IsClosed)
            .Select(p => new { p.HeadBranch, p.Issue!.Number }).ToListAsync(ct);
        return rows.GroupBy(r => r.HeadBranch).ToDictionary(g => g.Key, g => g.Max(r => r.Number), StringComparer.Ordinal);
    }
}
