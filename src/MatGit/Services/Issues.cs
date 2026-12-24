using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Api;
using MatGit.Services.Hooks;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

public sealed record LabelView(long Id, string Name, string Colour, string? Description);

/// <summary>A row of a list of issues or pull requests.</summary>
public sealed record IssueRow(long Id, int Number, string Title, bool IsPull, bool IsClosed, bool IsMerged, string? AuthorName, string? AssigneeName, DateTime Created,
    DateTime Updated, int Comments, IReadOnlyList<LabelView> Labels, string RepoUrl, string RepoFullName, string? AuthorDisplay = null, string? AssigneeDisplay = null,
    DateTime? Closed = null, string? HeadBranch = null, CommitState? Checks = null)
{
    public string Url => $"{RepoUrl}/{(IsPull ? "pulls" : "issues")}/{Number}";
}

/// <summary>What a list of issues shows (as it comes from the toolbar); <see cref="Pulls"/> null lists issues and pull requests together (the API).</summary>
public sealed record IssueCriteria(string? Search, string State, long? LabelId, string? Assignee, string? Author, string Sort, bool Descending, int Page, int PageSize, bool? Pulls);

public sealed record IssueList(List<IssueRow> Items, int Total, int Matching, int Open, int Closed);

/// <summary>
/// What waits for a person (AttentionAsync): the entries with why they wait (<c>failed</c>, <c>review</c>, <c>assigned</c>), and how many there are of
/// each kind, for the links to the rest.
/// </summary>
public sealed record AttentionList(IReadOnlyList<(IssueRow Issue, string Reason)> Items, int AssignedIssues, int AssignedPulls, int Reviews, int Failed)
{
    public static readonly AttentionList Empty = new([], 0, 0, 0, 0);
}

/// <summary>An issue or a pull request with what the actor may do with it.</summary>
public sealed record IssueView(long Id, int Number, string Title, string Body, string BodyHtml, bool IsPull, bool IsClosed, DateTime? ClosedDate, long? AuthorId,
    string? AuthorName, string? AuthorDisplay, long? AssigneeId, string? AssigneeName, DateTime Created, DateTime Updated, IReadOnlyList<LabelView> Labels,
    bool CanEdit, bool CanManage, bool CanComment, bool CanChangeState, string? AssigneeDisplay = null);

/// <summary>An entry of the timeline: a comment or an event (closed, reopened, merged, renamed, assigned, labels, pushed); <see cref="AssigneeDisplay"/> names who it was assigned to.</summary>
public sealed record CommentView(long Id, CommentKind Kind, string Body, string BodyHtml, string? Detail, long? AuthorId, string? AuthorName, string? AuthorDisplay,
    DateTime Created, DateTime Updated, bool CanEdit, string? AssigneeDisplay = null);

/// <summary>The form of an issue (and of the head of a pull request): title and text; labels and the assignee only count for people who may write.</summary>
public sealed record IssueInput(string Title, string Body, string Assignee, IReadOnlyList<long> LabelIds);

/// <summary>An issue or a pull request as data (the API and the payloads of the webhooks): everything it has, the pull request beside it.</summary>
public sealed record IssueRecord(long Id, long RepositoryId, int Number, string Title, string Body, bool IsPull, bool IsClosed, DateTime? ClosedDate, long? AuthorId,
    long? AssigneeId, int Comments, DateTime Created, DateTime Updated, IReadOnlyList<LabelView> Labels, PullRecord? Pull);

/// <summary>The branches and the state of a pull request, as data.</summary>
public sealed record PullRecord(long Id, long HeadRepositoryId, string HeadBranch, string BaseBranch, string? HeadCommit, bool IsMerged, DateTime? MergedDate,
    long? MergedById, string? MergeCommit, string? MergeBase);

/// <summary>A comment (not an event of the timeline) as data.</summary>
public sealed record CommentRecord(long Id, long IssueId, long? AuthorId, string Body, DateTime Created, DateTime Updated);

/// <summary>
/// Issues and the conversation of pull requests (they share the numbers and the timeline). Who may do what:
/// read: everybody who reads the repository; open, comment: signed-in readers (not in an archived repository); title and text: the author and people who may write;
/// labels, the assignee: people who may write; close and reopen: the author and people who may write; edit or delete a comment: its author and administrators.
/// </summary>
public static class Issues
{
    /// <summary>May the actor open issues and comment (a signed-in reader; never a token that only reads, never in an archived repository)?</summary>
    public static bool CanOpen(RepoView repo, Actor actor) => actor.IsSignedIn && !actor.ReadOnly && repo.CanRead && !repo.IsArchived;

    public static async Task<IssueList> ListAsync(GitContext c, Actor actor, RepoView repo, IssueCriteria criteria, CancellationToken ct = default)
    {
        var all = c.Db.Issues.AsNoTracking().Where(i => i.RepositoryId == repo.Id);
        if (criteria.Pulls is { } pulls)
        {
            all = all.Where(i => i.IsPull == pulls);
        }

        return await QueryAsync(c, actor, all, criteria, ct);
    }

    /// <summary>The issues or pull requests of every repository the actor may read that they wrote or are assigned to, or that wait for their review (the page Issues of the menu).</summary>
    public static async Task<IssueList> MineAsync(GitContext c, Actor actor, IssueCriteria criteria, string relation, CancellationToken ct = default)
    {
        if (actor.UserId is not { } me)
        {
            return new IssueList([], 0, 0, 0, 0);
        }

        var readable = Permissions.Readable(c.Db, actor).Select(r => r.Id);
        var all = c.Db.Issues.AsNoTracking().Where(i => readable.Contains(i.RepositoryId));
        if (criteria.Pulls is { } pulls)
        {
            all = all.Where(i => i.IsPull == pulls);
        }

        all = relation switch
        {
            "assigned" => all.Where(i => i.AssigneeId == me),
            "created" => all.Where(i => i.AuthorId == me),
            "review" => ForReview(c.Db, actor, all, me),
            _ => all.Where(i => i.AssigneeId == me || i.AuthorId == me),
        };
        return await QueryAsync(c, actor, all, criteria with { Assignee = null, Author = null }, ct);
    }

    /// <summary>
    /// What waits for the person: open issues and pull requests assigned to them, open pull requests of others in repositories they may merge into, and their own pull
    /// requests whose checks failed. Each once: first the failed ones, then the reviews, then the assigned ones, each the last changed first. No kind pushes the others
    /// out: a third of the places is kept for each, the rest goes to who needs it.
    /// </summary>
    public static async Task<AttentionList> AttentionAsync(GitContext c, Actor actor, int take, CancellationToken ct = default)
    {
        if (actor.UserId is not { } me)
        {
            return AttentionList.Empty;
        }

        var readable = Permissions.Readable(c.Db, actor).Select(r => r.Id);
        var all = c.Db.Issues.AsNoTracking().Where(i => !i.IsClosed && readable.Contains(i.RepositoryId));
        var open = all.Where(i => !i.Repository!.IsArchived).OrderByDescending(i => i.UpdateDate);
        var mine = open.Where(i => i.AssigneeId == me);
        var review = ForReview(c.Db, actor, open, me);
        var assignedIds = await mine.Select(i => i.Id).Take(take).ToListAsync(ct);
        var reviewIds = await review.Select(i => i.Id).Take(take).ToListAsync(ct);
        var ownIds = await open.Where(i => i.IsPull && i.AuthorId == me && i.AssigneeId != me).Select(i => i.Id).Take(20).ToListAsync(ct);
        List<long> ids = [.. assignedIds, .. reviewIds, .. ownIds];
        if (ids.Count == 0)
        {
            return AttentionList.Empty;
        }

        var rows = (await RowsAsync(c, c.Db.Issues.AsNoTracking().Where(i => ids.Contains(i.Id)), ct)).ToDictionary(r => r.Id);
        List<IssueRow> Of(List<long> wanted) => [.. wanted.Where(rows.ContainsKey).Select(id => rows[id])];
        List<IssueRow> failed = [.. Of(ownIds).Where(i => i.Checks is CommitState.Failure or CommitState.Error)], reviews = Of(reviewIds), assigned = Of(assignedIds);
        var seats = Seats(take, failed.Count, reviews.Count, assigned.Count);

        // the numbers of the lists the links lead to (My issues shows archived repositories too)
        var assignedIssues = await all.CountAsync(i => i.AssigneeId == me && !i.IsPull, ct);
        var assignedPulls = await all.CountAsync(i => i.AssigneeId == me && i.IsPull, ct);
        return new AttentionList([.. failed.Take(seats[0]).Select(i => (i, "failed")), .. reviews.Take(seats[1]).Select(i => (i, "review")), .. assigned.Take(seats[2]).Select(i => (i, "assigned"))],
            assignedIssues, assignedPulls, reviews.Count < take ? reviews.Count : await review.CountAsync(ct), failed.Count);
    }

    /// <summary>Shares places among several kinds: each gets an equal part first, what one does not need goes to the others, in their order.</summary>
    public static int[] Seats(int places, params int[] wanted)
    {
        var seats = wanted.Select(w => Math.Min(w, places / wanted.Length)).ToArray();
        for (var i = 0; i < seats.Length; i++)
        {
            seats[i] += Math.Min(wanted[i] - seats[i], places - seats.Sum());
        }

        return seats;
    }

    /// <summary>Pull requests that wait for a review of the person: open, of others, assigned to nobody, in a repository they may merge into.</summary>
    private static IQueryable<Issue> ForReview(AppDbContext db, Actor actor, IQueryable<Issue> issues, long me)
    {
        var owner = actor.OwnerId ?? 0;
        return issues.Where(i => i.IsPull && i.AuthorId != me && i.AssigneeId == null && !i.Repository!.IsArchived && (i.Repository.OwnerId == owner
            || db.OrganizationMembers.Any(m => m.OrganizationId == i.Repository.OwnerId && m.UserId == me && m.Access >= AccessLevel.Write)
            || db.Collaborators.Any(x => x.RepositoryId == i.RepositoryId && x.UserId == me && x.Access >= AccessLevel.Write)));
    }

    private static async Task<IssueList> QueryAsync(GitContext c, Actor actor, IQueryable<Issue> all, IssueCriteria criteria, CancellationToken ct)
    {
        var query = all;
        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            var text = criteria.Search.Trim().TrimStart('#');
            var pattern = Owners.Like(text);
            query = int.TryParse(text, out var number)
                ? query.Where(i => i.Number == number || EF.Functions.ILike(i.Title, pattern))
                : query.Where(i => EF.Functions.ILike(i.Title, pattern) || EF.Functions.ILike(i.Body, pattern));
        }

        if (criteria.LabelId is { } labelId)
        {
            query = query.Where(i => i.Labels.Any(l => l.LabelId == labelId));
        }

        if (criteria.Assignee == "none")
        {
            query = query.Where(i => i.AssigneeId == null);
        }
        else if (criteria.Assignee == "me" && actor.UserId is { } me)
        {
            query = query.Where(i => i.AssigneeId == me);
        }

        if (criteria.Author == "me" && actor.UserId is { } author)
        {
            query = query.Where(i => i.AuthorId == author);
        }

        var open = await query.CountAsync(i => !i.IsClosed, ct);
        var closed = await query.CountAsync(i => i.IsClosed, ct);
        query = criteria.State switch
        {
            "closed" => query.Where(i => i.IsClosed),
            "all" => query,
            _ => query.Where(i => !i.IsClosed),
        };

        query = (criteria.Sort, criteria.Descending) switch
        {
            ("updated", false) => query.OrderBy(i => i.UpdateDate),
            ("updated", true) => query.OrderByDescending(i => i.UpdateDate),
            ("comments", false) => query.OrderBy(i => i.CommentCount).ThenByDescending(i => i.CreateDate),
            ("comments", true) => query.OrderByDescending(i => i.CommentCount).ThenByDescending(i => i.CreateDate),
            ("created", false) => query.OrderBy(i => i.CreateDate),
            _ => query.OrderByDescending(i => i.CreateDate),
        };

        var total = await all.CountAsync(ct);
        var matching = await query.CountAsync(ct);
        var items = await RowsAsync(c, query.Skip((criteria.Page - 1) * criteria.PageSize).Take(criteria.PageSize), ct);
        return new IssueList(items, total, matching, open, closed);
    }

    /// <summary>The rows of a list; an open pull request comes with what the checks of its head say.</summary>
    private static async Task<List<IssueRow>> RowsAsync(GitContext c, IQueryable<Issue> query, CancellationToken ct)
    {
        var rows = await query
            .Select(i => new
            {
                i.Id, i.Number, i.Title, i.IsPull, i.IsClosed, IsMerged = i.Pull != null && i.Pull.IsMerged,
                Author = i.Author == null ? null : i.Author.Owner!.Name,
                Assignee = i.Assignee == null ? null : i.Assignee.Owner!.Name,
                AuthorDisplay = i.Author == null ? null : i.Author.DisplayName, AssigneeDisplay = i.Assignee == null ? null : i.Assignee.DisplayName,
                i.RepositoryId, i.ClosedDate, Head = i.Pull == null ? null : i.Pull.HeadCommit, HeadBranch = i.Pull == null ? null : i.Pull.HeadBranch,
                i.CreateDate, i.UpdateDate, i.CommentCount,
                Labels = i.Labels.Select(l => new LabelView(l.Label!.Id, l.Label.Name, l.Label.Colour, l.Label.Description)).ToList(),
                Owner = i.Repository!.Owner!.Name, Repo = i.Repository.Name,
            })
            .ToListAsync(ct);
        var states = await CommitStatuses.StatesAsync(c.Db, rows.Where(r => r.Head is not null && !r.IsClosed).Select(r => (r.RepositoryId, r.Head!)), ct);
        return rows.Select(r => new IssueRow(r.Id, r.Number, r.Title, r.IsPull, r.IsClosed, r.IsMerged, r.Author, r.Assignee, r.CreateDate, r.UpdateDate,
            r.CommentCount, r.Labels, $"/{r.Owner}/{r.Repo}", $"{r.Owner}/{r.Repo}", r.AuthorDisplay, r.AssigneeDisplay, r.ClosedDate, r.HeadBranch,
            r.Head is not null && states.TryGetValue((r.RepositoryId, r.Head), out var state) ? state : null)).ToList();
    }

    /// <summary>One issue (or the conversation of a pull request) with its timeline; null when it is not there.</summary>
    public static async Task<(IssueView Issue, List<CommentView> Timeline)?> GetAsync(GitContext c, Actor actor, RepoView repo, int number, CancellationToken ct = default)
    {
        var issue = await c.Db.Issues.AsNoTracking().Where(i => i.RepositoryId == repo.Id && i.Number == number)
            .Select(i => new
            {
                Issue = i,
                Author = i.Author == null ? null : i.Author.Owner!.Name,
                AuthorDisplay = i.Author == null ? null : i.Author.DisplayName,
                Assignee = i.Assignee == null ? null : i.Assignee.Owner!.Name,
                AssigneeDisplay = i.Assignee == null ? null : i.Assignee.DisplayName,
                Labels = i.Labels.Select(l => new LabelView(l.Label!.Id, l.Label.Name, l.Label.Colour, l.Label.Description)).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (issue is null)
        {
            return null;
        }

        var i = issue.Issue;
        var isAuthor = actor.UserId is { } me && i.AuthorId == me;
        var view = new IssueView(i.Id, i.Number, i.Title, i.Body, MarkdownRenderer.ToHtml(i.Body), i.IsPull, i.IsClosed, i.ClosedDate, i.AuthorId, issue.Author,
            issue.AuthorDisplay, i.AssigneeId, issue.Assignee, i.CreateDate, i.UpdateDate, issue.Labels.OrderBy(l => l.Name).ToList(),
            CanEdit: !repo.IsArchived && (isAuthor || repo.CanWrite), CanManage: repo.CanWrite, CanComment: CanOpen(repo, actor),
            CanChangeState: !repo.IsArchived && (isAuthor || repo.CanWrite), AssigneeDisplay: issue.AssigneeDisplay);
        var comments = await c.Db.IssueComments.AsNoTracking().Where(x => x.IssueId == i.Id).OrderBy(x => x.CreateDate).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Kind, x.Body, x.Detail, x.AuthorId, Author = x.Author == null ? null : x.Author.Owner!.Name, Display = x.Author == null ? null : x.Author.DisplayName, x.CreateDate, x.UpdateDate })
            .ToListAsync(ct);
        var names = comments.Where(x => x.Kind == CommentKind.Assigned && x.Detail != null).Select(x => x.Detail!).Distinct().ToList();
        var people = names.Count == 0 ? [] : await c.Db.Users.AsNoTracking().Where(u => names.Contains(u.Owner!.Name))
            .Select(u => new { u.Owner!.Name, u.DisplayName }).ToDictionaryAsync(u => u.Name, u => u.DisplayName, ct);
        var timeline = comments.Select(x => new CommentView(x.Id, x.Kind, x.Body, x.Kind == CommentKind.Comment ? MarkdownRenderer.ToHtml(x.Body) : string.Empty, x.Detail,
            x.AuthorId, x.Author, x.Display, x.CreateDate, x.UpdateDate,
            CanEdit: x.Kind == CommentKind.Comment && !repo.IsArchived && actor.UserId is { } u && (u == x.AuthorId || repo.CanAdmin),
            AssigneeDisplay: x.Kind == CommentKind.Assigned && x.Detail is { } name ? people.GetValueOrDefault(name, name) : null)).ToList();
        return (view, timeline);
    }

    /// <summary>
    /// Issues and pull requests of a repository the actor reads (the caller found it with <see cref="Repositories.FindAsync"/>) with everything they have, in the
    /// order of <paramref name="numbers"/>; a number that is not there is left out.
    /// </summary>
    public static async Task<List<IssueRecord>> RecordsAsync(GitContext c, RepoView repo, IReadOnlyCollection<int> numbers, CancellationToken ct = default)
    {
        if (numbers.Count == 0 || !repo.CanRead)
        {
            return [];
        }

        var wanted = numbers.Distinct().ToList();
        var rows = await c.Db.Issues.AsNoTracking().Where(i => i.RepositoryId == repo.Id && wanted.Contains(i.Number))
            .Select(i => new IssueRecord(i.Id, i.RepositoryId, i.Number, i.Title, i.Body, i.IsPull, i.IsClosed, i.ClosedDate, i.AuthorId, i.AssigneeId, i.CommentCount,
                i.CreateDate, i.UpdateDate,
                i.Labels.OrderBy(l => l.Label!.Name).Select(l => new LabelView(l.Label!.Id, l.Label.Name, l.Label.Colour, l.Label.Description)).ToList(),
                i.Pull == null ? null : new PullRecord(i.Pull.Id, i.Pull.HeadRepositoryId, i.Pull.HeadBranch, i.Pull.BaseBranch, i.Pull.HeadCommit, i.Pull.IsMerged,
                    i.Pull.MergedDate, i.Pull.MergedById, i.Pull.MergeCommit, i.Pull.MergeBase)))
            .ToListAsync(ct);
        var order = wanted.Select((n, index) => (n, index)).ToDictionary(x => x.n, x => x.index);
        return [.. rows.OrderBy(r => order[r.Number])];
    }

    /// <summary>The comments of an issue (not its events), oldest first; or the one comment of <paramref name="commentId"/>.</summary>
    public static async Task<List<CommentRecord>> CommentRecordsAsync(GitContext c, RepoView repo, long issueId, long? commentId = null, CancellationToken ct = default)
    {
        if (!repo.CanRead)
        {
            return [];
        }

        var query = c.Db.IssueComments.AsNoTracking().Where(x => x.IssueId == issueId && x.Issue!.RepositoryId == repo.Id && x.Kind == CommentKind.Comment);
        if (commentId is { } id)
        {
            query = query.Where(x => x.Id == id);
        }

        return await query.OrderBy(x => x.CreateDate).ThenBy(x => x.Id)
            .Select(x => new CommentRecord(x.Id, x.IssueId, x.AuthorId, x.Body, x.CreateDate, x.UpdateDate)).ToListAsync(ct);
    }

    /// <summary>Opens an issue. Answers its number, or the errors by field.</summary>
    public static async Task<(int? Number, List<FieldError> Errors)> CreateAsync(GitContext c, Actor actor, RepoView repo, IssueInput input, CancellationToken ct = default)
    {
        if (!CanOpen(repo, actor) || !repo.HasIssues)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        var (issue, errors) = await NewAsync(c, actor, repo, input, isPull: false, ct);
        if (issue is null)
        {
            return (null, errors);
        }

        await ActivityLog.AddAsync(c.Db, actor, "issue.open", repo.Id, $"{repo.FullName}#{issue.Number}", issue.Title, $"{repo.Url}/issues/{issue.Number}", ct);
        await Notifications.IssueEventAsync(c, actor, repo, issue.Id, Text.T("Mail.Opened"), issue.Body, ct);
        await Webhooks.IssueAsync(c, actor, repo, issue.Number, "opened", null, ct);
        return (issue.Number, []);
    }

    /// <summary>The issue of a new issue or pull request (checked, numbered, with its labels and assignee when the actor may set them).</summary>
    internal static async Task<(Issue? Issue, List<FieldError> Errors)> NewAsync(GitContext c, Actor actor, RepoView repo, IssueInput input, bool isPull, CancellationToken ct)
    {
        var errors = Check(input);
        long? assignee = null;
        if (repo.CanWrite && !string.IsNullOrWhiteSpace(input.Assignee))
        {
            assignee = await AssigneeAsync(c, repo, input.Assignee, ct);
            if (assignee is null)
            {
                errors.Add(new FieldError(nameof(IssueInput.Assignee), Text.T("Issues.Assignee.Unknown")));
            }
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var issue = new Issue
        {
            RepositoryId = repo.Id,
            Number = await IssueCounters.NextNumberAsync(c.Db, repo.Id, ct),
            Title = input.Title.Trim(),
            Body = (input.Body ?? string.Empty).Trim(),
            AuthorId = actor.UserId,
            IsPull = isPull,
            AssigneeId = assignee,
        };
        if (repo.CanWrite)
        {
            var labels = await ValidLabelsAsync(c.Db, repo.Id, input.LabelIds, ct);
            issue.Labels = labels.Select(id => new IssueLabel { LabelId = id }).ToList();
        }

        c.Db.Issues.Add(issue);
        await c.Db.SaveChangesAsync(ct);
        await IssueCounters.RefreshAsync(c.Db, repo.Id, ct);
        return (issue, []);
    }

    /// <summary>Changes title and text (author, writers) and labels and assignee (writers). False when the actor may not.</summary>
    public static async Task<(List<FieldError> Errors, bool Denied)> UpdateAsync(GitContext c, Actor actor, RepoView repo, int number, IssueInput input, CancellationToken ct = default)
    {
        var issue = await c.Db.Issues.Include(i => i.Labels).FirstOrDefaultAsync(i => i.RepositoryId == repo.Id && i.Number == number, ct);
        if (issue is null || repo.IsArchived || !(repo.CanWrite || (actor.UserId is { } me && issue.AuthorId == me)))
        {
            return ([], true);
        }

        var errors = Check(input);
        long? assignee = issue.AssigneeId;
        if (repo.CanWrite)
        {
            assignee = string.IsNullOrWhiteSpace(input.Assignee) ? null : await AssigneeAsync(c, repo, input.Assignee, ct);
            if (!string.IsNullOrWhiteSpace(input.Assignee) && assignee is null)
            {
                errors.Add(new FieldError(nameof(IssueInput.Assignee), Text.T("Issues.Assignee.Unknown")));
            }
        }

        if (errors.Count > 0)
        {
            return (errors, false);
        }

        var title = input.Title.Trim();
        var body = (input.Body ?? string.Empty).Trim();
        var changes = new ApiChanges
        {
            Title = title != issue.Title ? new ApiChangeFrom(issue.Title) : null,
            Body = body != issue.Body ? new ApiChangeFrom(issue.Body) : null,
        };
        if (title != issue.Title)
        {
            c.Db.IssueComments.Add(new IssueComment { IssueId = issue.Id, AuthorId = actor.UserId, Kind = CommentKind.Renamed, Detail = Cut(issue.Title, 500) });
            issue.Title = title;
        }

        issue.Body = body;
        var assigneeChanged = false;
        var labelsChanged = false;
        if (repo.CanWrite)
        {
            if (assignee != issue.AssigneeId)
            {
                assigneeChanged = true;
                var name = assignee is { } a ? await Accounts.UserNameAsync(c.Db, a, ct) : null;
                c.Db.IssueComments.Add(new IssueComment { IssueId = issue.Id, AuthorId = actor.UserId, Kind = assignee is null ? CommentKind.Unassigned : CommentKind.Assigned, Detail = name });
                issue.AssigneeId = assignee;
            }

            var wanted = await ValidLabelsAsync(c.Db, repo.Id, input.LabelIds, ct);
            var current = issue.Labels.Select(l => l.LabelId).ToHashSet();
            if (!current.SetEquals(wanted))
            {
                issue.Labels.RemoveAll(l => !wanted.Contains(l.LabelId));
                foreach (var id in wanted.Where(id => !current.Contains(id)))
                {
                    issue.Labels.Add(new IssueLabel { IssueId = issue.Id, LabelId = id });
                }

                var names = await c.Db.Labels.Where(l => wanted.Contains(l.Id)).OrderBy(l => l.Name).Select(l => l.Name).ToListAsync(ct);
                c.Db.IssueComments.Add(new IssueComment { IssueId = issue.Id, AuthorId = actor.UserId, Kind = CommentKind.Labeled, Detail = Cut(string.Join(", ", names), 500) });
                labelsChanged = true;
            }
        }

        await c.Db.SaveChangesAsync(ct);
        if (assigneeChanged && issue.AssigneeId is { } assigned && assigned != actor.UserId)
        {
            await Notifications.IssueEventAsync(c, actor, repo, issue.Id, Text.T("Mail.Assigned"), null, ct);
        }

        if (changes.Title is not null || changes.Body is not null)
        {
            await Webhooks.IssueAsync(c, actor, repo, number, "edited", changes, ct);
        }

        if (assigneeChanged)
        {
            await Webhooks.IssueAsync(c, actor, repo, number, issue.AssigneeId is null ? "unassigned" : "assigned", null, ct);
        }

        if (labelsChanged)
        {
            await Webhooks.IssueAsync(c, actor, repo, number, "label_updated", null, ct);
        }

        return ([], false);
    }

    /// <summary>
    /// Adds a comment (and closes or reopens the issue with it, when asked and allowed). False when the actor may not comment; else the id of the new comment (none
    /// when only the state changed).
    /// </summary>
    public static async Task<(bool Ok, FieldError? Error, long? CommentId)> CommentAsync(GitContext c, Actor actor, RepoView repo, int number, string body, bool? close,
        CancellationToken ct = default)
    {
        var issue = await c.Db.Issues.FirstOrDefaultAsync(i => i.RepositoryId == repo.Id && i.Number == number, ct);
        if (issue is null || !CanOpen(repo, actor))
        {
            return (false, null, null);
        }

        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0 && close is null)
        {
            return (false, new FieldError("Body", Text.T("Issues.Comment.Required")), null);
        }

        if (text.Length > 65000)
        {
            return (false, new FieldError("Body", Text.T("Common.TooLong", 65000)), null);
        }

        long? commentId = null;
        if (text.Length > 0)
        {
            var comment = new IssueComment { IssueId = issue.Id, AuthorId = actor.UserId, Body = text };
            c.Db.IssueComments.Add(comment);
            issue.CommentCount++;
            await c.Db.SaveChangesAsync(ct);
            commentId = comment.Id;
            await ActivityLog.AddAsync(c.Db, actor, "comment", repo.Id, $"{repo.FullName}#{number}", Cut(text, 200), $"{repo.Url}/{(issue.IsPull ? "pulls" : "issues")}/{number}", ct);
            await Notifications.IssueEventAsync(c, actor, repo, issue.Id, Text.T("Mail.Commented"), text, ct);
            await Webhooks.CommentAsync(c, actor, repo, number, comment.Id, "created", null, ct);
        }
        else
        {
            await c.Db.SaveChangesAsync(ct);
        }

        if (close is { } wanted)
        {
            await SetStateAsync(c, actor, repo, number, wanted, ct);
        }

        return (true, null, commentId);
    }

    /// <summary>Closes or reopens an issue or a pull request (author, writers). A merged pull request stays closed.</summary>
    public static async Task<string?> SetStateAsync(GitContext c, Actor actor, RepoView repo, int number, bool closed, CancellationToken ct = default)
    {
        var issue = await c.Db.Issues.Include(i => i.Pull).FirstOrDefaultAsync(i => i.RepositoryId == repo.Id && i.Number == number, ct);
        if (issue is null || repo.IsArchived || !(repo.CanWrite || (actor.UserId is { } me && issue.AuthorId == me)))
        {
            return Text.T("Common.NotAllowed");
        }

        if (issue.IsClosed == closed)
        {
            return null;
        }

        if (!closed && issue.Pull is { IsMerged: true })
        {
            return Text.T("Pulls.MergedStays");
        }

        issue.IsClosed = closed;
        issue.ClosedDate = closed ? DateTime.UtcNow : null;
        c.Db.IssueComments.Add(new IssueComment { IssueId = issue.Id, AuthorId = actor.UserId, Kind = closed ? CommentKind.Closed : CommentKind.Reopened });
        await c.Db.SaveChangesAsync(ct);
        await IssueCounters.RefreshAsync(c.Db, repo.Id, ct);
        var kind = issue.IsPull ? "pull" : "issue";
        await ActivityLog.AddAsync(c.Db, actor, closed ? $"{kind}.close" : "issue.reopen", repo.Id, $"{repo.FullName}#{number}", issue.Title,
            $"{repo.Url}/{(issue.IsPull ? "pulls" : "issues")}/{number}", ct);
        await Notifications.IssueEventAsync(c, actor, repo, issue.Id, Text.T(closed ? "Mail.Closed" : "Mail.Reopened"), null, ct);
        await Webhooks.IssueAsync(c, actor, repo, number, closed ? "closed" : "reopened", null, ct);
        return null;
    }

    /// <summary>Changes the text of a comment (its author, administrators of the repository).</summary>
    public static async Task<bool> EditCommentAsync(GitContext c, Actor actor, RepoView repo, long commentId, string body, CancellationToken ct = default)
    {
        var comment = await CommentForChangeAsync(c, actor, repo, commentId, ct);
        var text = (body ?? string.Empty).Trim();
        if (comment is null || text.Length is 0 or > 65000)
        {
            return false;
        }

        var old = comment.Body;
        comment.Body = text;
        await c.Db.SaveChangesAsync(ct);
        if (old != text)
        {
            var number = await c.Db.Issues.Where(i => i.Id == comment.IssueId).Select(i => i.Number).FirstAsync(ct);
            await Webhooks.CommentAsync(c, actor, repo, number, comment.Id, "edited", old, ct);
        }

        return true;
    }

    public static async Task<bool> DeleteCommentAsync(GitContext c, Actor actor, RepoView repo, long commentId, CancellationToken ct = default)
    {
        var comment = await CommentForChangeAsync(c, actor, repo, commentId, ct);
        if (comment is null)
        {
            return false;
        }

        // the payload is made while the comment is still there
        var number = await c.Db.Issues.Where(i => i.Id == comment.IssueId).Select(i => i.Number).FirstAsync(ct);
        await Webhooks.CommentAsync(c, actor, repo, number, comment.Id, "deleted", null, ct);
        c.Db.IssueComments.Remove(comment);
        await c.Db.Issues.Where(i => i.Id == comment.IssueId && i.CommentCount > 0).ExecuteUpdateAsync(s => s.SetProperty(i => i.CommentCount, i => i.CommentCount - 1), ct);
        await c.Db.SaveChangesAsync(ct);
        return true;
    }

    private static async Task<IssueComment?> CommentForChangeAsync(GitContext c, Actor actor, RepoView repo, long commentId, CancellationToken ct)
    {
        var comment = await c.Db.IssueComments.FirstOrDefaultAsync(x => x.Id == commentId && x.Kind == CommentKind.Comment && x.Issue!.RepositoryId == repo.Id, ct);
        return comment is not null && !repo.IsArchived && actor.UserId is { } me && (comment.AuthorId == me || repo.CanAdmin) ? comment : null;
    }

    /// <summary>Deletes an issue for good (administrators of the repository; not a pull request).</summary>
    public static async Task<bool> DeleteAsync(GitContext c, Actor actor, RepoView repo, int number, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return false;
        }

        var issue = await c.Db.Issues.FirstOrDefaultAsync(i => i.RepositoryId == repo.Id && i.Number == number && !i.IsPull, ct);
        if (issue is null)
        {
            return false;
        }

        c.Db.Issues.Remove(issue);
        await c.Db.SaveChangesAsync(ct);
        await IssueCounters.RefreshAsync(c.Db, repo.Id, ct);
        return true;
    }

    /// <summary>The people who may be assigned: everybody who reads the repository; null when the name is nobody of them.</summary>
    private static async Task<long?> AssigneeAsync(GitContext c, RepoView repo, string who, CancellationToken ct)
    {
        var person = await People.FindAsync(c.Db, who, ct);
        if (person is null)
        {
            return null;
        }

        var user = await c.Db.Users.AsNoTracking().Include(u => u.Owner).FirstAsync(u => u.Id == person.Value.Id, ct);
        var row = await c.Db.Repositories.AsNoTracking().Include(r => r.Owner).FirstAsync(r => r.Id == repo.Id, ct);
        var level = await Permissions.RepositoryAsync(c.Db, Actor.Of(user, user.Owner!.Name), row, row.Owner!, ct);
        return level >= AccessLevel.Read ? user.Id : null;
    }

    private static async Task<HashSet<long>> ValidLabelsAsync(AppDbContext db, long repoId, IReadOnlyList<long>? ids, CancellationToken ct)
    {
        var wanted = (ids ?? []).Distinct().ToList();
        return wanted.Count == 0 ? [] : (await db.Labels.Where(l => l.RepositoryId == repoId && wanted.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
    }

    private static List<FieldError> Check(IssueInput input)
    {
        var errors = new List<FieldError>();
        var title = (input.Title ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            errors.Add(new FieldError(nameof(IssueInput.Title), Text.T("Issues.Title.Required")));
        }
        else if (title.Length > 255)
        {
            errors.Add(new FieldError(nameof(IssueInput.Title), Text.T("Common.TooLong", 255)));
        }

        if ((input.Body ?? string.Empty).Length > 65000)
        {
            errors.Add(new FieldError(nameof(IssueInput.Body), Text.T("Common.TooLong", 65000)));
        }

        return errors;
    }

    internal static string? Cut(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];
}
