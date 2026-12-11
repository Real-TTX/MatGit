using MatGit.Data;
using MatGit.Services.Api;
using MatGit.Services.Git;

namespace MatGit.Services.Hooks;

/// <summary>
/// The payloads of the webhooks, in the shapes of Gitea (which follow GitHub): <c>push</c>, <c>issues</c>, <c>pull_request</c>, <c>issue_comment</c> and <c>ping</c>.
/// They are made for nobody in particular (<see cref="Actor.Anonymous"/> as the viewer): no address of a person, no repository the public may not see as the parent
/// of a fork; the addresses in the commits are those of the repository itself.
/// </summary>
public static class WebhookPayloads
{
    /// <summary>The most commits a push payload lists (the newest; <c>total_commits</c> counts all).</summary>
    public const int MaxCommits = 20;

    private static readonly Actor Viewer = Actor.Anonymous;

    /// <summary>A push of one ref: the commits it got (oldest first), the newest one, whether it was created, deleted or forced.</summary>
    public static async Task<ApiPushPayload> PushAsync(GitContext c, Actor actor, RepoView repo, RefChange change, CancellationToken ct)
    {
        var dir = c.PathOf(repo.Id);
        IReadOnlyList<GitCommit> range = [];
        var total = 0;
        if (change.After is { } after && change.IsBranch)
        {
            if (change.Before is { } before)
            {
                range = await GitReader.RangeAsync(dir, before, after, MaxCommits, ct);
                total = await GitReader.CountAsync(dir, $"{before}..{after}", null, ct);
            }
            else
            {
                // a new branch brings what the default branch does not have (all of it, when it is the first branch)
                var main = change.ShortName == repo.DefaultBranch ? null : await GitReader.ResolveAsync(dir, "refs/heads/" + repo.DefaultBranch, ct);
                if (main is not null)
                {
                    range = await GitReader.RangeAsync(dir, main, after, MaxCommits, ct);
                    total = await GitReader.CountAsync(dir, $"{main}..{after}", null, ct);
                }
                else
                {
                    range = [.. (await GitReader.LogAsync(dir, after, null, 0, MaxCommits, ct)).Reverse()];
                    total = await GitReader.CountAsync(dir, after, null, ct);
                }
            }
        }

        // the log has the subjects only: the payload takes the whole message
        var full = new List<GitCommit>();
        foreach (var commit in range)
        {
            full.Add(await GitReader.CommitAsync(dir, commit.Id, ct) ?? commit);
        }

        var commits = await ApiShapes.CommitsAsync(c, repo, full, withFiles: true, ct);
        ApiPayloadCommit? head = null;
        if (change.After is { } last)
        {
            var id = await GitReader.ResolveAsync(dir, last, ct);
            head = commits.LastOrDefault(x => x.Id == id);
            if (head is null && id is not null && await GitReader.CommitAsync(dir, id, ct) is { } tip)
            {
                head = (await ApiShapes.CommitsAsync(c, repo, [tip], withFiles: true, ct))[0];
            }
        }

        var forced = change is { Before: { } b, After: { } a, IsBranch: true } && !await GitReader.IsAncestorAsync(dir, b, a, ct);
        var sender = await ApiShapes.ActorAsync(c, Viewer, actor, ct);
        var root = ApiShapes.Root(c);
        var compare = change.Deleted ? string.Empty
            : commits.Count == 1 ? commits[0].Url
            : change.IsBranch ? $"{root}{repo.Url}/commits/{GitNames.UrlPath(change.ShortName)}"
            : $"{root}{repo.Url}/src/{GitNames.UrlPath(change.ShortName)}";
        return new ApiPushPayload
        {
            Ref = change.Ref,
            Before = change.Before ?? ApiShapes.ZeroCommit,
            After = change.After ?? ApiShapes.ZeroCommit,
            CompareUrl = compare,
            Commits = commits,
            TotalCommits = Math.Max(total, commits.Count),
            HeadCommit = head,
            Repository = await ApiShapes.RepositoryAsync(c, Viewer, repo, ct),
            Pusher = sender,
            Sender = sender,
            Created = change.Created,
            Deleted = change.Deleted,
            Forced = forced,
        };
    }

    /// <summary>An issue (<c>issues</c>) or a pull request (<c>pull_request</c>, by what the number is); null when it is not there.</summary>
    public static async Task<object?> IssueAsync(GitContext c, Actor actor, RepoView repo, int number, string action, ApiChanges? changes, CancellationToken ct)
    {
        var record = (await Issues.RecordsAsync(c, repo, [number], ct)).FirstOrDefault();
        if (record is null)
        {
            return null;
        }

        var sender = await ApiShapes.ActorAsync(c, Viewer, actor, ct);
        var repository = await ApiShapes.RepositoryAsync(c, Viewer, repo, ct);
        if (record.IsPull)
        {
            var pull = (await ApiShapes.PullsAsync(c, Viewer, repo, [record], ct)).FirstOrDefault();
            return pull is null ? null : new ApiPullRequestPayload
            {
                Action = action,
                Number = number,
                Changes = changes,
                PullRequest = pull,
                Repository = repository,
                Sender = sender,
                CommitId = action == "synchronized" ? pull.Head.Sha : string.Empty,
            };
        }

        return new ApiIssuePayload
        {
            Action = action,
            Number = number,
            Changes = changes,
            Issue = (await ApiShapes.IssuesAsync(c, Viewer, repo, [record], ct))[0],
            Repository = repository,
            Sender = sender,
        };
    }

    /// <summary>A comment of an issue or a pull request (<paramref name="oldBody"/>: the text before an edit); null when it is not there.</summary>
    public static async Task<ApiIssueCommentPayload?> CommentAsync(GitContext c, Actor actor, RepoView repo, int number, long commentId, string action, string? oldBody,
        CancellationToken ct)
    {
        var record = (await Issues.RecordsAsync(c, repo, [number], ct)).FirstOrDefault();
        var comment = record is null ? null : (await Issues.CommentRecordsAsync(c, repo, record.Id, commentId, ct)).FirstOrDefault();
        if (record is null || comment is null)
        {
            return null;
        }

        return new ApiIssueCommentPayload
        {
            Action = action,
            Issue = (await ApiShapes.IssuesAsync(c, Viewer, repo, [record], ct))[0],
            PullRequest = record.IsPull ? (await ApiShapes.PullsAsync(c, Viewer, repo, [record], ct)).FirstOrDefault() : null,
            Comment = (await ApiShapes.CommentsAsync(c, Viewer, repo, record, [comment], ct))[0],
            Changes = oldBody is null ? null : new ApiChanges { Body = new ApiChangeFrom(oldBody) },
            Repository = await ApiShapes.RepositoryAsync(c, Viewer, repo, ct),
            Sender = await ApiShapes.ActorAsync(c, Viewer, actor, ct),
            IsPull = record.IsPull,
        };
    }

    /// <summary>A report of a check (<c>status</c>): its state, and the commit it is about (with its whole message).</summary>
    public static async Task<ApiStatusPayload> StatusAsync(GitContext c, Actor actor, RepoView repo, StatusView status, CancellationToken ct)
    {
        var commit = await GitReader.CommitAsync(c.PathOf(repo.Id), status.CommitId, ct);
        return new ApiStatusPayload
        {
            Id = status.Id,
            Sha = status.CommitId,
            State = CommitStatuses.Name(status.State),
            Context = status.Context,
            Description = status.Description ?? string.Empty,
            TargetUrl = status.TargetUrl ?? string.Empty,
            Commit = commit is null ? null : (await ApiShapes.CommitsAsync(c, repo, [commit], withFiles: false, ct))[0],
            CreatedAt = ApiShapes.Utc(status.Created),
            UpdatedAt = ApiShapes.Utc(status.Updated),
            Repository = await ApiShapes.RepositoryAsync(c, Viewer, repo, ct),
            Sender = await ApiShapes.ActorAsync(c, Viewer, actor, ct),
        };
    }

    /// <summary>The test of a webhook of an empty repository: the webhook itself.</summary>
    public static async Task<ApiPingPayload> PingAsync(GitContext c, Actor actor, RepoView repo, Webhook hook, CancellationToken ct) => new()
    {
        Zen = "Small commits, clear messages.",
        HookId = hook.Id,
        Hook = new ApiHookInfo(hook.Id, "matgit", hook.IsActive, Webhooks.EventNames(hook.Events), new ApiHookConfig(hook.Url, "json")),
        Repository = await ApiShapes.RepositoryAsync(c, Viewer, repo, ct),
        Sender = await ApiShapes.ActorAsync(c, Viewer, actor, ct),
    };
}
