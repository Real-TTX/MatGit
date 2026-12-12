using System.Text.Json;
using MatGit.Data;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services.Api;

/// <summary>
/// What the business layer knows, in the shapes of the Gitea API (<see cref="ApiUser"/>, <see cref="ApiRepository"/>, <see cref="ApiIssue"/> …): the REST API answers
/// with them, the webhooks send them. It only shapes what a caller may see already (a <see cref="RepoView"/> is proof that the viewer reads the repository); the
/// address of a person is shown to themselves and to administrators only, everybody else (and every webhook) gets one that never receives mail.
/// </summary>
public static class ApiShapes
{
    /// <summary>The id of no commit (the <c>before</c> of a new ref, the <c>after</c> of a deleted one).</summary>
    public const string ZeroCommit = "0000000000000000000000000000000000000000";

    /// <summary>
    /// JSON as Gitea writes it: snake_case, text as it is (UTF-8, no <c>+</c> for a <c>+</c>: the answers are <c>application/json</c> with <c>nosniff</c>, never
    /// part of a page).
    /// </summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The author of what an erased account wrote (Gitea's "Ghost").</summary>
    public static readonly ApiUser Ghost = new() { Id = -1, Login = "Ghost", Username = "Ghost", FullName = "Ghost", Email = NoReply("ghost"), Active = false };

    /// <summary>The public address of the installation, without the last slash.</summary>
    public static string Root(GitContext c) => c.BaseUrl.TrimEnd('/');

    public static string ApiRoot(GitContext c) => Root(c) + "/api/v1";

    public static DateTimeOffset Utc(DateTime date) => new(DateTime.SpecifyKind(date, DateTimeKind.Utc));

    public static DateTimeOffset? Utc(DateTime? date) => date is { } d ? Utc(d) : null;

    /// <summary>An address that never receives mail, for a person whose address is not shown.</summary>
    public static string NoReply(string login) => $"{login.ToLowerInvariant()}@users.noreply.matgit";

    // ---- people ----

    /// <summary>People and organizations by the id of their owner (the ids of the API).</summary>
    public static async Task<Dictionary<long, ApiUser>> OwnersAsync(GitContext c, Actor viewer, IEnumerable<long> ownerIds, CancellationToken ct)
    {
        var ids = ownerIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var owners = await c.Db.Owners.AsNoTracking().Where(o => ids.Contains(o.Id)).ToListAsync(ct);
        var users = await c.Db.Users.AsNoTracking().Where(u => ids.Contains(u.OwnerId))
            .Select(u => new { u.Id, u.OwnerId, u.Email, u.DisplayName, u.Role, u.IsActive, u.LastLoginDate, u.Language }).ToListAsync(ct);
        var userIds = users.Select(u => u.Id).ToList();
        var stars = await c.Db.Stars.AsNoTracking().Where(s => userIds.Contains(s.UserId)).GroupBy(s => s.UserId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var byOwner = users.ToDictionary(u => u.OwnerId);
        var result = new Dictionary<long, ApiUser>();
        foreach (var o in owners)
        {
            var u = byOwner.GetValueOrDefault(o.Id);
            var self = u is not null && (viewer.IsAdmin || viewer.UserId == u.Id);
            var real = u is not null && !u.Email.EndsWith("@" + ExternalSignIn.PlaceholderDomain, StringComparison.Ordinal);
            result[o.Id] = new ApiUser
            {
                Id = o.Id,
                Login = o.Name,
                FullName = o.FullName ?? u?.DisplayName ?? string.Empty,
                Email = self && real ? u!.Email : NoReply(o.Name),
                HtmlUrl = $"{Root(c)}/{o.Name}",
                Language = self ? u!.Language : string.Empty,
                IsAdmin = self && u!.Role == UserRole.Admin,
                LastLogin = self ? Utc(u!.LastLoginDate) : null,
                Created = Utc(o.CreateDate),
                Active = u?.IsActive ?? true,
                Location = o.Location ?? string.Empty,
                Website = o.Website ?? string.Empty,
                Description = o.Description ?? string.Empty,
                Visibility = o.Kind == OwnerKind.Organization && o.Visibility == OwnerVisibility.Private ? "private" : "public",
                StarredReposCount = u is null ? 0 : stars.GetValueOrDefault(u.Id),
                Username = o.Name,
            };
        }

        return result;
    }

    /// <summary>People by the id of their account.</summary>
    public static async Task<Dictionary<long, ApiUser>> UsersAsync(GitContext c, Actor viewer, IEnumerable<long> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var owners = await c.Db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.OwnerId }).ToListAsync(ct);
        var shapes = await OwnersAsync(c, viewer, owners.Select(o => o.OwnerId), ct);
        return owners.Where(o => shapes.ContainsKey(o.OwnerId)).ToDictionary(o => o.Id, o => shapes[o.OwnerId]);
    }

    /// <summary>The one who acted (the sender of a payload): their account, or the name of the part of the installation that acted.</summary>
    public static async Task<ApiUser> ActorAsync(GitContext c, Actor viewer, Actor actor, CancellationToken ct)
        => actor.UserId is { } id && (await UsersAsync(c, viewer, [id], ct)).TryGetValue(id, out var user)
            ? user
            : new ApiUser { Id = -1, Login = actor.Name, Username = actor.Name, FullName = actor.DisplayName ?? actor.Name, Email = NoReply(actor.Name) };

    private static ApiUser Person(IReadOnlyDictionary<long, ApiUser> users, long? userId) => userId is { } id && users.TryGetValue(id, out var user) ? user : Ghost;

    // ---- repositories ----

    public static async Task<ApiRepository> RepositoryAsync(GitContext c, Actor viewer, RepoView repo, CancellationToken ct)
        => (await RepositoriesAsync(c, viewer, [repo], ct))[0];

    /// <summary>Repositories; a fork names the repository it came from when the viewer may read it (<c>parent</c>).</summary>
    public static async Task<List<ApiRepository>> RepositoriesAsync(GitContext c, Actor viewer, IReadOnlyList<RepoView> repos, CancellationToken ct, bool parents = true)
    {
        var owners = await OwnersAsync(c, viewer, repos.Select(r => r.OwnerId), ct);
        var parentShapes = new Dictionary<long, ApiRepository?>();
        if (parents)
        {
            foreach (var id in repos.Where(r => r.ForkOfId is not null).Select(r => r.ForkOfId!.Value).Distinct())
            {
                var parent = await Repositories.GetAsync(c, viewer, id, ct);
                parentShapes[id] = parent is null ? null : (await RepositoriesAsync(c, viewer, [parent], ct, parents: false))[0];
            }
        }

        return repos.Select(r => Repository(c, r, owners.GetValueOrDefault(r.OwnerId) ?? new ApiUser { Id = r.OwnerId, Login = r.OwnerName, Username = r.OwnerName },
            r.ForkOfId is { } p ? parentShapes.GetValueOrDefault(p) : null)).ToList();
    }

    private static ApiRepository Repository(GitContext c, RepoView r, ApiUser owner, ApiRepository? parent) => new()
    {
        Id = r.Id,
        Owner = owner,
        Name = r.Name,
        FullName = r.FullName,
        Description = r.Description ?? string.Empty,
        Empty = r.IsEmpty,
        Private = r.IsPrivate,
        Fork = r.ForkOfId is not null,
        Parent = parent,
        Size = r.Size / 1024,
        HtmlUrl = Root(c) + r.Url,
        Url = $"{ApiRoot(c)}/repos/{r.FullName}",
        CloneUrl = $"{Root(c)}{r.Url}.git",
        SshUrl = c.SshUrlOf(r.FullName),
        Website = r.Website ?? string.Empty,
        StarsCount = r.Stars,
        ForksCount = r.Forks,
        OpenIssuesCount = r.OpenIssues,
        OpenPrCounter = r.OpenPulls,
        DefaultBranch = r.DefaultBranch,
        Archived = r.IsArchived,
        CreatedAt = Utc(r.Created),
        UpdatedAt = Utc(r.LastPush is { } push && push > r.Updated ? push : r.Updated),
        Permissions = new ApiPermission(r.CanAdmin, r.CanWrite, r.CanRead),
        HasIssues = r.HasIssues,
        HasPullRequests = r.HasPullRequests,
    };

    // ---- issues, pull requests, comments, labels ----

    public static ApiLabel Label(GitContext c, RepoView repo, LabelView l) => new()
    {
        Id = l.Id,
        Name = l.Name,
        Color = l.Colour.TrimStart('#'),
        Description = l.Description ?? string.Empty,
        Url = $"{ApiRoot(c)}/repos/{repo.FullName}/labels/{l.Id}",
    };

    private static string HtmlUrl(GitContext c, RepoView repo, IssueRecord i) => $"{Root(c)}{repo.Url}/{(i.IsPull ? "pulls" : "issues")}/{i.Number}";

    public static async Task<List<ApiIssue>> IssuesAsync(GitContext c, Actor viewer, RepoView repo, IReadOnlyList<IssueRecord> issues, CancellationToken ct)
    {
        var users = await UsersAsync(c, viewer, issues.SelectMany(i => new[] { i.AuthorId, i.AssigneeId }).OfType<long>(), ct);
        var meta = new ApiRepositoryMeta(repo.Id, repo.Name, repo.OwnerName, repo.FullName);
        return issues.Select(i =>
        {
            var html = HtmlUrl(c, repo, i);
            var assignee = i.AssigneeId is { } a ? users.GetValueOrDefault(a) : null;
            return new ApiIssue
            {
                Id = i.Id,
                Url = $"{ApiRoot(c)}/repos/{repo.FullName}/issues/{i.Number}",
                HtmlUrl = html,
                Number = i.Number,
                User = Person(users, i.AuthorId),
                Title = i.Title,
                Body = i.Body,
                Labels = i.Labels.Select(l => Label(c, repo, l)).ToList(),
                Assignee = assignee,
                Assignees = assignee is null ? null : [assignee],
                State = i.IsClosed ? "closed" : "open",
                Comments = i.Comments,
                CreatedAt = Utc(i.Created),
                UpdatedAt = Utc(i.Updated),
                ClosedAt = Utc(i.ClosedDate),
                PullRequest = i.Pull is { } p ? new ApiPullRequestMeta(p.IsMerged, Utc(p.MergedDate), false, html) : null,
                Repository = meta,
            };
        }).ToList();
    }

    /// <summary>
    /// Pull requests with their branches: the commits of the base and the head, the repository of the head (when the viewer may read it), whether an open one merges
    /// cleanly now (<c>git merge-tree</c>, without a work tree) and the base it left from.
    /// </summary>
    public static async Task<List<ApiPullRequest>> PullsAsync(GitContext c, Actor viewer, RepoView repo, IReadOnlyList<IssueRecord> pulls, CancellationToken ct)
    {
        var list = pulls.Where(p => p.Pull is not null).ToList();
        var users = await UsersAsync(c, viewer, list.SelectMany(i => new[] { i.AuthorId, i.AssigneeId, i.Pull!.MergedById }).OfType<long>(), ct);
        var baseShape = await RepositoryAsync(c, viewer, repo, ct);
        var heads = new Dictionary<long, (RepoView? View, ApiRepository? Shape)> { [repo.Id] = (repo, baseShape) };
        foreach (var id in list.Select(p => p.Pull!.HeadRepositoryId).Distinct().Where(id => id != repo.Id))
        {
            var view = await Repositories.GetAsync(c, viewer, id, ct);
            heads[id] = (view, view is null ? null : await RepositoryAsync(c, viewer, view, ct));
        }

        var issues = await IssuesAsync(c, viewer, repo, list, ct);
        var dir = c.PathOf(repo.Id);
        var baseCommits = new Dictionary<string, string?>(StringComparer.Ordinal);
        var result = new List<ApiPullRequest>();
        for (var n = 0; n < list.Count; n++)
        {
            var i = list[n];
            var issue = issues[n];
            var p = i.Pull!;
            if (!baseCommits.TryGetValue(p.BaseBranch, out var baseCommit))
            {
                baseCommit = GitNames.IsRefName(p.BaseBranch) ? await GitReader.ResolveAsync(dir, "refs/heads/" + p.BaseBranch, ct) : null;
                baseCommits[p.BaseBranch] = baseCommit;
            }

            var headCommit = p.HeadCommit ?? await GitReader.ResolveAsync(dir, $"refs/pull/{i.Number}/head", ct) ?? string.Empty;
            var mergeBase = p.MergeBase;
            var mergeable = false;
            if (!i.IsClosed && baseCommit is not null && headCommit.Length > 0)
            {
                mergeBase = await GitReader.MergeBaseAsync(dir, baseCommit, headCommit, ct);
                mergeable = mergeBase is not null && (await GitWriter.MergeTreeAsync(dir, baseCommit, headCommit, ct)).Clean;
            }

            var (headView, headShape) = heads.GetValueOrDefault(p.HeadRepositoryId);
            var label = p.HeadRepositoryId == repo.Id || headView is null ? p.HeadBranch : $"{headView.OwnerName}:{p.HeadBranch}";
            result.Add(new ApiPullRequest
            {
                Id = p.Id,
                Url = issue.HtmlUrl,
                Number = i.Number,
                User = issue.User,
                Title = i.Title,
                Body = i.Body,
                Labels = issue.Labels,
                Assignee = issue.Assignee,
                Assignees = issue.Assignees,
                State = issue.State,
                Comments = i.Comments,
                HtmlUrl = issue.HtmlUrl,
                Mergeable = mergeable,
                Merged = p.IsMerged,
                MergedAt = Utc(p.MergedDate),
                MergeCommitSha = p.MergeCommit,
                MergedBy = p.MergedById is { } by ? users.GetValueOrDefault(by) : null,
                Base = new ApiPullBranch(p.BaseBranch, p.BaseBranch, baseCommit ?? string.Empty, repo.Id, baseShape),
                Head = new ApiPullBranch(label, p.HeadBranch, headCommit, p.HeadRepositoryId, headShape),
                MergeBase = mergeBase ?? string.Empty,
                CreatedAt = issue.CreatedAt,
                UpdatedAt = issue.UpdatedAt,
                ClosedAt = issue.ClosedAt,
            });
        }

        return result;
    }

    public static async Task<List<ApiComment>> CommentsAsync(GitContext c, Actor viewer, RepoView repo, IssueRecord issue, IReadOnlyList<CommentRecord> comments,
        CancellationToken ct)
    {
        var users = await UsersAsync(c, viewer, comments.Select(x => x.AuthorId).OfType<long>(), ct);
        var html = HtmlUrl(c, repo, issue);
        return comments.Select(x => new ApiComment
        {
            Id = x.Id,
            HtmlUrl = $"{html}#comment-{x.Id}",
            PullRequestUrl = issue.IsPull ? html : string.Empty,
            IssueUrl = issue.IsPull ? string.Empty : html,
            User = Person(users, x.AuthorId),
            Body = x.Body,
            CreatedAt = Utc(x.Created),
            UpdatedAt = Utc(x.Updated),
        }).ToList();
    }

    // ---- commits and branches ----

    /// <summary>
    /// Commits as a push payload and a branch show them: the whole message, the account of each address (<c>username</c>), with <paramref name="withFiles"/> the
    /// paths each one added, removed and changed.
    /// </summary>
    public static async Task<List<ApiPayloadCommit>> CommitsAsync(GitContext c, RepoView repo, IReadOnlyList<GitCommit> commits, bool withFiles, CancellationToken ct)
    {
        var names = await NamesByEmailAsync(c.Db, commits.SelectMany(x => new[] { x.Author.Email, x.Committer.Email }), ct);
        var dir = c.PathOf(repo.Id);
        var list = new List<ApiPayloadCommit>();
        foreach (var x in commits)
        {
            List<string>? added = null, removed = null, modified = null;
            if (withFiles)
            {
                (added, removed, modified) = await GitReader.ChangedPathsAsync(dir, x, ct);
            }

            list.Add(new ApiPayloadCommit
            {
                Id = x.Id,
                Message = x.Body.Length > 0 ? $"{x.Subject}\n\n{x.Body}\n" : x.Subject + "\n",
                Url = $"{Root(c)}{repo.Url}/commit/{x.Id}",
                Author = new ApiCommitUser(x.Author.Name, x.Author.Email, names.GetValueOrDefault(x.Author.Email.ToLowerInvariant()) ?? string.Empty),
                Committer = new ApiCommitUser(x.Committer.Name, x.Committer.Email, names.GetValueOrDefault(x.Committer.Email.ToLowerInvariant()) ?? string.Empty),
                Timestamp = x.Author.When,
                Added = added,
                Removed = removed,
                Modified = modified,
            });
        }

        return list;
    }

    /// <summary>A branch with what its rules say (<see cref="BranchRules"/>): protected when any rule matches it, the checks a merge into it needs.</summary>
    public static ApiBranch Branch(RepoView repo, string name, ApiPayloadCommit commit, IReadOnlyList<BranchRuleView> rules)
    {
        var protection = BranchRules.For(rules, name);
        return new ApiBranch
        {
            Name = name,
            Commit = commit,
            Protected = protection.Any,
            EnableStatusCheck = protection.RequiredChecks.Count > 0,
            StatusCheckContexts = protection.RequiredChecks,
            UserCanPush = repo.CanWrite && !protection.RequirePullRequest,
            UserCanMerge = repo.CanWrite,
            EffectiveBranchProtectionName = rules.FirstOrDefault(r => BranchRules.Matches(r.Pattern, name))?.Pattern ?? string.Empty,
        };
    }

    // ---- statuses ----

    /// <summary>Reports of checks, with the person who reported each (as the viewer may see them).</summary>
    public static async Task<List<ApiCommitStatus>> StatusesAsync(GitContext c, Actor viewer, RepoView repo, IReadOnlyList<StatusView> statuses, CancellationToken ct)
    {
        var users = await UsersAsync(c, viewer, statuses.Where(s => s.CreatorId is not null).Select(s => s.CreatorId!.Value), ct);
        return statuses.Select(s => new ApiCommitStatus
        {
            Id = s.Id,
            State = CommitStatuses.Name(s.State),
            TargetUrl = s.TargetUrl ?? string.Empty,
            Description = s.Description ?? string.Empty,
            Url = $"{ApiRoot(c)}/repos/{repo.FullName}/statuses/{s.CommitId}",
            Context = s.Context,
            Creator = s.SourceName is { } source
                ? new ApiUser { Id = -1, Login = source, Username = source, FullName = source, Email = NoReply(source) }
                : Person(users, s.CreatorId),
            CreatedAt = Utc(s.Created),
            UpdatedAt = Utc(s.Updated),
        }).ToList();
    }

    /// <summary>The checks of a commit together: the newest report of each, and the worst state of them (<c>pending</c> when there is none, as GitHub answers).</summary>
    public static async Task<ApiCombinedStatus> CombinedAsync(GitContext c, Actor viewer, RepoView repo, CombinedStatus combined, CancellationToken ct) => new()
    {
        State = CommitStatuses.Name(combined.State ?? CommitState.Pending),
        Sha = combined.CommitId,
        TotalCount = combined.Statuses.Count,
        Statuses = await StatusesAsync(c, viewer, repo, combined.Statuses, ct),
        Repository = await RepositoryAsync(c, viewer, repo, ct),
        CommitUrl = $"{ApiRoot(c)}/repos/{repo.FullName}/git/commits/{combined.CommitId}",
        Url = $"{ApiRoot(c)}/repos/{repo.FullName}/commits/{combined.CommitId}/status",
    };

    /// <summary>The user names of the accounts of commit addresses (their own address, or the address MatGit gives commits of the browser).</summary>
    private static async Task<Dictionary<string, string>> NamesByEmailAsync(AppDbContext db, IEnumerable<string> emails, CancellationToken ct)
    {
        var wanted = emails.Where(e => e.Length > 0).Select(e => e.ToLowerInvariant()).Distinct().ToList();
        if (wanted.Count == 0)
        {
            return [];
        }

        const string noReply = "@users.noreply.matgit";
        var logins = wanted.Where(e => e.EndsWith(noReply, StringComparison.Ordinal)).Select(e => e[..^noReply.Length]).ToList();
        var rows = await db.Users.AsNoTracking().Where(u => wanted.Contains(u.Email) || logins.Contains(u.Owner!.LowerName))
            .Select(u => new { u.Email, u.Owner!.Name, u.Owner.LowerName }).ToListAsync(ct);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            names.TryAdd(row.Email, row.Name);
            names.TryAdd(row.LowerName + noReply, row.Name);
        }

        return names;
    }
}
