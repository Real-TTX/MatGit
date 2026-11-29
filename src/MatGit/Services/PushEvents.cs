using MatGit.Data;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>
/// What follows a change of refs, whoever made it (a push, a commit in the browser, a merge, a deleted branch): the repository learns its state (empty or not, its
/// default branch, its size, the time of its last push), the feed gets an entry per branch and tag, open pull requests whose head moved fetch it again and say so in
/// their timeline, and an open pull request whose head is now part of its base counts as merged (somebody merged it on their machine and pushed).
/// </summary>
public static class PushEvents
{
    /// <summary>What a push changed: the refs of two snapshots (<see cref="GitReader.RefSnapshotAsync"/>) that differ, created and deleted ones too.</summary>
    public static List<RefChange> Between(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
        => [.. before.Keys.Union(after.Keys).Select(r => new RefChange(r, before.GetValueOrDefault(r), after.GetValueOrDefault(r))).Where(x => x.Before != x.After)];

    /// <summary>
    /// What a push changed as git's <c>post-receive</c> says it (<c>&lt;old&gt; &lt;new&gt; &lt;ref&gt;</c> per line, the zero id for a ref created or deleted): exactly the
    /// refs of this push, whatever else changed meanwhile. Branches and tags only, as <see cref="GitReader.RefSnapshotAsync"/> sees them; a line not like that is left out.
    /// </summary>
    public static List<RefChange> FromPostReceive(string lines)
    {
        var changes = new List<RefChange>();
        foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ');
            if (parts.Length != 3 || !IsObjectId(parts[0]) || !IsObjectId(parts[1]) || !IsBranchOrTag(parts[2]) || changes.Any(x => x.Ref == parts[2]))
            {
                continue;
            }

            var change = new RefChange(parts[2], IsZero(parts[0]) ? null : parts[0], IsZero(parts[1]) ? null : parts[1]);
            if (change.Before != change.After)
            {
                changes.Add(change);
            }
        }

        return changes;
    }

    private static bool IsObjectId(string id) => id.Length is 40 or 64 && id.All(char.IsAsciiHexDigitLower);

    private static bool IsZero(string id) => id.All(x => x == '0');

    private static bool IsBranchOrTag(string name)
        => (name.StartsWith("refs/heads/", StringComparison.Ordinal) && GitNames.IsRefName(name["refs/heads/".Length..]))
            || (name.StartsWith("refs/tags/", StringComparison.Ordinal) && GitNames.IsRefName(name["refs/tags/".Length..]));

    public static async Task AfterChangeAsync(GitContext c, Actor actor, long repoId, IReadOnlyList<RefChange> changes, CancellationToken ct, bool fromMerge = false)
    {
        if (changes.Count == 0)
        {
            return;
        }

        var repo = await c.Db.Repositories.Include(r => r.Owner).FirstOrDefaultAsync(r => r.Id == repoId, ct);
        if (repo is null)
        {
            return;
        }

        var dir = c.PathOf(repo.Id);
        var (branches, _) = await GitReader.RefNamesAsync(dir, ct);
        repo.IsEmpty = branches.Count == 0;
        if (!repo.IsEmpty && !branches.Contains(repo.DefaultBranch, StringComparer.Ordinal))
        {
            // the first push of a repository decides its default branch (main, master or the first one pushed)
            var pushed = changes.Where(x => x.IsBranch && x.After is not null).Select(x => x.ShortName).ToList();
            repo.DefaultBranch = new[] { "main", "master" }.FirstOrDefault(b => branches.Contains(b)) ?? pushed.FirstOrDefault() ?? branches[0];
            await GitWriter.SetHeadAsync(dir, repo.DefaultBranch, ct);
        }

        repo.LastPushDate = DateTime.UtcNow;
        repo.Size = GitReader.SizeOnDisk(dir);
        await c.Db.SaveChangesAsync(ct);

        var full = $"{repo.Owner!.Name}/{repo.Name}";
        var url = $"/{repo.Owner.Name}/{repo.Name}";
        if (!fromMerge)
        {
            foreach (var change in changes)
            {
                string detail;
                if (change.Deleted)
                {
                    detail = change.IsTag ? "tag.deleted" : "branch.deleted";
                }
                else if (change.Created)
                {
                    detail = change.IsTag ? "tag.created" : "branch.created";
                }
                else
                {
                    var count = await GitReader.CountAsync(dir, $"{change.Before}..{change.After}", null, ct);
                    detail = "commits:" + count;
                }

                await ActivityLog.AddAsync(c.Db, actor, "push", repo.Id, full, $"{change.ShortName}|{detail}",
                    change.Deleted ? url : change.IsTag ? $"{url}/src/{GitNames.UrlPath(change.ShortName)}" : $"{url}/commits/{GitNames.UrlPath(change.ShortName)}", ct);
            }
        }

        await UpdatePullsAsync(c, actor, repo, changes, ct);

        // the webhooks hear of every change of a branch or a tag (a merge in the browser too: CI builds the base)
        await Webhooks.PushAsync(c, actor, repo.Id, changes, ct);
    }

    private static async Task UpdatePullsAsync(GitContext c, Actor actor, Repository repo, IReadOnlyList<RefChange> changes, CancellationToken ct)
    {
        var moved = changes.Where(x => x.IsBranch && x.After is not null).ToDictionary(x => x.ShortName, x => x, StringComparer.Ordinal);
        if (moved.Count == 0)
        {
            return;
        }

        var names = moved.Keys.ToList();

        // pull requests whose head is a branch that moved: fetch the head into their base, say so in the timeline
        var heads = await c.Db.PullRequests.Include(p => p.Issue).Where(p => p.HeadRepositoryId == repo.Id && names.Contains(p.HeadBranch) && !p.Issue!.IsClosed).ToListAsync(ct);
        var synchronized = new List<(long RepositoryId, int Number)>();
        foreach (var pull in heads)
        {
            var change = moved[pull.HeadBranch];
            var baseDir = c.PathOf(pull.Issue!.RepositoryId);
            var fetched = await GitWriter.FetchAsync(baseDir, c.PathOf(repo.Id), pull.HeadBranch, $"refs/pull/{pull.Issue.Number}/head", ct);
            if (!fetched.Ok)
            {
                continue;
            }

            var count = change.Before is null ? 0 : await GitReader.CountAsync(c.PathOf(repo.Id), $"{change.Before}..{change.After}", null, ct);
            pull.HeadCommit = change.After;
            c.Db.IssueComments.Add(new IssueComment { IssueId = pull.IssueId, AuthorId = actor.UserId, Kind = CommentKind.Pushed, Detail = $"{count}|{change.After}" });
            pull.Issue.UpdateDate = DateTime.UtcNow;
            synchronized.Add((pull.Issue.RepositoryId, pull.Issue.Number));
        }

        await c.Db.SaveChangesAsync(ct);
        foreach (var (baseId, number) in synchronized)
        {
            await Webhooks.IssueAsync(c, actor, baseId, number, "synchronized", ct);
        }

        // pull requests into a branch that moved: merged when their head is part of the base now
        var bases = await c.Db.PullRequests.Include(p => p.Issue).Where(p => p.Issue!.RepositoryId == repo.Id && names.Contains(p.BaseBranch) && !p.Issue.IsClosed && !p.IsMerged)
            .ToListAsync(ct);
        var dir = c.PathOf(repo.Id);
        var merged = new List<int>();
        foreach (var pull in bases)
        {
            var head = await GitReader.ResolveAsync(dir, $"refs/pull/{pull.Issue!.Number}/head", ct);
            var after = moved[pull.BaseBranch].After!;
            if (head is null || head == after && moved[pull.BaseBranch].Before is null || !await GitReader.IsAncestorAsync(dir, head, after, ct))
            {
                continue;
            }

            pull.IsMerged = true;
            pull.MergedDate = DateTime.UtcNow;
            pull.MergedById = actor.UserId;
            pull.MergeCommit = after;
            pull.MergeBase = moved[pull.BaseBranch].Before is { } before ? await GitReader.MergeBaseAsync(dir, before, head, ct) : null;
            pull.Issue.IsClosed = true;
            pull.Issue.ClosedDate = DateTime.UtcNow;
            c.Db.IssueComments.Add(new IssueComment { IssueId = pull.IssueId, AuthorId = actor.UserId, Kind = CommentKind.Merged, Detail = after });
            merged.Add(pull.Issue.Number);
        }

        await c.Db.SaveChangesAsync(ct);
        if (merged.Count > 0)
        {
            await IssueCounters.RefreshAsync(c.Db, repo.Id, ct);
        }

        foreach (var number in merged)
        {
            await Webhooks.IssueAsync(c, actor, repo.Id, number, "closed", ct);
        }
    }
}
