using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>A report of a check: its state by the names of Gitea (<c>pending</c>, <c>success</c>, <c>error</c>, <c>failure</c>, <c>warning</c>), where to see it, what it says.</summary>
public sealed record StatusInput(string? State, string? TargetUrl, string? Description, string? Context);

/// <summary>One report of a check of a commit: by a person (<see cref="CreatorId"/>) or by a check source (<see cref="SourceId"/>, <see cref="CheckSources"/>).</summary>
public sealed record StatusView(long Id, string CommitId, string Context, CommitState State, string? TargetUrl, string? Description, long? CreatorId, string? CreatorName,
    DateTime Created, DateTime Updated, long? SourceId = null, string? SourceName = null);

/// <summary>
/// The checks of a commit: the newest report of every check (<see cref="Statuses"/>, by name) and what they add up to (<see cref="State"/>: the worst of them; null when
/// nothing reported anything).
/// </summary>
public sealed record CombinedStatus(string CommitId, CommitState? State, IReadOnlyList<StatusView> Statuses);

/// <summary>
/// The states of commits that CI systems and tools report (<c>POST /api/v1/repos/{owner}/{repo}/statuses/{sha}</c>, as in Gitea and GitHub): people who may write
/// report them (a token that only reads never does), everybody who reads the repository sees them. Every report is kept; the newest one of a check counts. They show
/// at the commits, the branches and the pull requests, and a branch rule can require some of them before a pull request is merged (<see cref="BranchRules"/>).
/// </summary>
public static class CommitStatuses
{
    /// <summary>The most reports a commit takes (a runaway reporter stops there).</summary>
    public const int MaxPerCommit = 1000;

    public const string DefaultContext = "default";

    /// <summary>The name of a state in the API and the payloads.</summary>
    public static string Name(CommitState state) => state switch
    {
        CommitState.Error => "error",
        CommitState.Failure => "failure",
        CommitState.Warning => "warning",
        CommitState.Pending => "pending",
        _ => "success",
    };

    /// <summary>A state by its name (any case); null for anything else.</summary>
    public static CommitState? Parse(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "error" => CommitState.Error,
        "failure" => CommitState.Failure,
        "warning" => CommitState.Warning,
        "pending" => CommitState.Pending,
        "success" => CommitState.Success,
        _ => null,
    };

    /// <summary>What several states add up to: the worst of them (an error before a failure before a warning before pending before success); null for none.</summary>
    public static CommitState? Worst(IEnumerable<CommitState> states)
    {
        CommitState? worst = null;
        foreach (var state in states)
        {
            if (worst is null || state < worst)
            {
                worst = state;
            }
        }

        return worst;
    }

    /// <summary>The commit of a revision the API names (a commit id, a branch, a tag); null when the repository has none such.</summary>
    public static async Task<string?> ResolveAsync(GitContext c, RepoView repo, string? revision, CancellationToken ct = default)
    {
        var text = (revision ?? string.Empty).Trim();
        if (repo.IsEmpty || !(GitNames.IsCommitId(text) || GitNames.IsRefName(text)))
        {
            return null;
        }

        var dir = c.PathOf(repo.Id);
        return GitNames.IsCommitId(text) ? await GitReader.ResolveAsync(dir, text, ct) ?? await GitReader.ResolveAsync(dir, "refs/heads/" + text, ct)
            : await GitReader.ResolveAsync(dir, "refs/heads/" + text, ct) ?? await GitReader.ResolveAsync(dir, "refs/tags/" + text, ct);
    }

    /// <summary>
    /// Reports the state of a check of a commit (people who may write), unless a check source owns the check (then only it reports it). Answers the report, or the
    /// errors by field (an empty field: not allowed).
    /// </summary>
    public static async Task<(StatusView? Status, List<FieldError> Errors)> CreateAsync(GitContext c, Actor actor, RepoView repo, string revision, StatusInput input,
        CancellationToken ct = default)
    {
        if (!repo.CanWrite || actor.ReadOnly || !actor.IsSignedIn)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        return await ReportAsync(c, actor, null, repo, revision, input, ct);
    }

    /// <summary>
    /// Reports the state of a check as a check source (its token <c>mgc_…</c>): only in its own repository, and only the checks it owns. Answers the report, or the
    /// errors by field (an empty field: not allowed).
    /// </summary>
    public static async Task<(StatusView? Status, List<FieldError> Errors)> CreateAsSourceAsync(GitContext c, CheckSourceCaller source, RepoView repo, string revision,
        StatusInput input, CancellationToken ct = default)
    {
        if (repo.Id != source.RepositoryId || repo.IsArchived)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        return await ReportAsync(c, Actor.System(source.Name), source, repo, revision, input, ct);
    }

    private static async Task<(StatusView? Status, List<FieldError> Errors)> ReportAsync(GitContext c, Actor actor, CheckSourceCaller? source, RepoView repo,
        string revision, StatusInput input, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var commit = await ResolveAsync(c, repo, revision, ct);
        if (commit is null)
        {
            errors.Add(new FieldError("Sha", Text.T("Statuses.Commit.Unknown")));
        }

        var state = Parse(input.State);
        if (state is null)
        {
            errors.Add(new FieldError(nameof(StatusInput.State), Text.T("Statuses.State.Invalid")));
        }

        var context = string.IsNullOrWhiteSpace(input.Context) ? DefaultContext : input.Context.Trim();
        if (context.Length > 255 || context.Any(char.IsControl))
        {
            errors.Add(new FieldError(nameof(StatusInput.Context), Text.T("Statuses.Context.Invalid")));
        }

        var target = string.IsNullOrWhiteSpace(input.TargetUrl) ? null : input.TargetUrl.Trim();
        if (target is not null && (target.Length > 500 || !Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            errors.Add(new FieldError(nameof(StatusInput.TargetUrl), Text.T("Statuses.Target.Invalid")));
        }

        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description is { Length: > 500 })
        {
            description = description[..500];
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        // a check a source owns is reported by that source only; a source reports only the checks it owns
        var owners = (await CheckSources.ClaimsAsync(c.Db, repo.Id, ct)).Where(s => s.Owns(context)).ToList();
        if (source is null && owners.Count > 0)
        {
            return (null, [new FieldError(string.Empty, Text.T("Statuses.Context.Bound", context, string.Join(", ", owners.Select(s => s.Name))))]);
        }

        if (source is not null && owners.All(s => s.Id != source.Id))
        {
            return (null, [new FieldError(string.Empty, Text.T("Statuses.Context.NotOwned", context))]);
        }

        if (await c.Db.CommitStatuses.CountAsync(s => s.RepositoryId == repo.Id && s.CommitId == commit, ct) >= MaxPerCommit)
        {
            return (null, [new FieldError("Sha", Text.T("Statuses.TooMany", MaxPerCommit))]);
        }

        var row = new CommitStatus
        {
            RepositoryId = repo.Id,
            CommitId = commit!,
            Context = context,
            State = state!.Value,
            TargetUrl = target,
            Description = description,
            CreatorId = source is null ? actor.UserId : null,
            SourceId = source?.Id,
        };
        c.Db.CommitStatuses.Add(row);
        await c.Db.SaveChangesAsync(ct);
        var view = new StatusView(row.Id, row.CommitId, row.Context, row.State, row.TargetUrl, row.Description, row.CreatorId, source is null ? actor.Name : null, row.CreateDate,
            row.UpdateDate, source?.Id, source?.Name);
        await Webhooks.StatusAsync(c, actor, repo, view, ct);
        return (view, []);
    }

    /// <summary>The reports of a commit, newest first, maybe only those of one state; and how many there are.</summary>
    public static async Task<(List<StatusView> Items, int Total)> ListAsync(GitContext c, RepoView repo, string commit, CommitState? state, int page, int limit,
        CancellationToken ct = default)
    {
        var query = c.Db.CommitStatuses.AsNoTracking().Where(s => s.RepositoryId == repo.Id && s.CommitId == commit);
        if (state is { } only)
        {
            query = query.Where(s => s.State == only);
        }

        var total = await query.CountAsync(ct);
        var items = await Views(query.OrderByDescending(s => s.Id).Skip((Math.Max(1, page) - 1) * limit).Take(limit)).ToListAsync(ct);
        return (items, total);
    }

    /// <summary>
    /// The checks of a commit: the newest report of every one (by name) and the worst of them. Of a check a source owns only the reports of its owners count
    /// (<see cref="CheckSources.Counts"/>): an older report of a person, or of a source deleted since, is left out.
    /// </summary>
    public static async Task<CombinedStatus> CombinedAsync(GitContext c, RepoView repo, string commit, CancellationToken ct = default)
    {
        var claims = await CheckSources.ClaimsAsync(c.Db, repo.Id, ct);
        var rows = await Views(c.Db.CommitStatuses.AsNoTracking().Where(s => s.RepositoryId == repo.Id && s.CommitId == commit)).ToListAsync(ct);
        var latest = Latest(rows.Where(s => CheckSources.Counts(claims, s.Context, s.SourceId)));
        return new CombinedStatus(commit, Worst(latest.Select(s => s.State)), latest);
    }

    /// <summary>What the checks of each of these commits add up to (for the lists of commits and branches); a commit without reports is not in the answer.</summary>
    public static async Task<Dictionary<string, CommitState>> StatesAsync(AppDbContext db, long repoId, IEnumerable<string> commits, CancellationToken ct = default)
        => (await StatesAsync(db, commits.Select(commit => (repoId, commit)), ct)).ToDictionary(s => s.Key.Commit, s => s.Value, StringComparer.Ordinal);

    /// <summary>The same for commits of several repositories: two queries, however many there are (the lists of repositories, issues and pull requests).</summary>
    public static async Task<Dictionary<(long RepoId, string Commit), CommitState>> StatesAsync(AppDbContext db, IEnumerable<(long RepoId, string Commit)> commits, CancellationToken ct = default)
    {
        var wanted = commits.Where(x => GitNames.IsCommitId(x.Commit)).ToHashSet();
        if (wanted.Count == 0)
        {
            return [];
        }

        var repoIds = wanted.Select(x => x.RepoId).Distinct().ToList();
        var ids = wanted.Select(x => x.Commit).Distinct().ToList();
        var rows = (await db.CommitStatuses.AsNoTracking().Where(s => repoIds.Contains(s.RepositoryId) && ids.Contains(s.CommitId))
            .Select(s => new { s.Id, s.RepositoryId, s.CommitId, s.Context, s.State, s.SourceId }).ToListAsync(ct)).Where(s => wanted.Contains((s.RepositoryId, s.CommitId))).ToList();
        if (rows.Count == 0)
        {
            return [];
        }

        var claims = await CheckSources.ClaimsAsync(db, repoIds, ct);
        return rows.Where(s => CheckSources.Counts([.. claims[s.RepositoryId]], s.Context, s.SourceId)).GroupBy(s => (s.RepositoryId, s.CommitId)).ToDictionary(
            g => g.Key,
            g => Worst(g.GroupBy(s => s.Context).Select(x => x.MaxBy(s => s.Id)!.State))!.Value);
    }

    /// <summary>The names of the checks reported in a repository lately (newest first): what a branch rule can require.</summary>
    public static async Task<List<string>> RecentContextsAsync(AppDbContext db, long repoId, int take, CancellationToken ct = default)
        => (await db.CommitStatuses.AsNoTracking().Where(s => s.RepositoryId == repoId).OrderByDescending(s => s.Id).Take(500).Select(s => s.Context).ToListAsync(ct))
            .Distinct(StringComparer.Ordinal).Take(take).ToList();

    /// <summary>The newest report of every check, by the name of the check.</summary>
    public static List<StatusView> Latest(IEnumerable<StatusView> rows)
        => [.. rows.GroupBy(s => s.Context, StringComparer.Ordinal).Select(g => g.MaxBy(s => s.Id)!).OrderBy(s => s.Context, StringComparer.OrdinalIgnoreCase)];

    private static IQueryable<StatusView> Views(IQueryable<CommitStatus> query)
        => query.Select(s => new StatusView(s.Id, s.CommitId, s.Context, s.State, s.TargetUrl, s.Description, s.CreatorId,
            s.Creator == null ? null : s.Creator.Owner!.Name, s.CreateDate, s.UpdateDate, s.SourceId, s.Source == null ? null : s.Source.Name));
}
