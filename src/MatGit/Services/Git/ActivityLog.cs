using MatGit.Data;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

public sealed record ActivityRow(long Id, DateTime Date, string Action, string? Target, string? Detail, string? Who, string? WhoName, long? RepositoryId, string? Url);

/// <summary>
/// What happened: pushed, created, opened, merged, changed. The feed of the overview shows the entries of the repositories the actor may read; the log of the
/// administration shows all. Never a secret.
/// </summary>
public static class ActivityLog
{
    public static async Task AddAsync(AppDbContext db, Actor actor, string action, long? repositoryId, string? target, string? detail, string? url, CancellationToken ct)
    {
        db.Activities.Add(new Activity
        {
            UserId = actor.UserId,
            Consumer = actor.UserId is null ? Cut(actor.Name, 64) : null,
            Action = action,
            Target = Cut(target, 255),
            Detail = Cut(detail, 1000),
            RepositoryId = repositoryId,
            Url = Cut(url, 500),
            OccurredDate = DateTime.UtcNow,
            CreateUserId = actor.UserId,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The newest entries the actor may see: of the repositories they may read (and their own entries without a repository).</summary>
    public static async Task<List<ActivityRow>> FeedAsync(AppDbContext db, Actor actor, long? onlyUserId, int take, CancellationToken ct = default)
    {
        var readable = Permissions.Readable(db, actor).Select(r => r.Id);
        var query = db.Activities.AsNoTracking().Where(a => a.RepositoryId != null && readable.Contains(a.RepositoryId.Value)
                                                           || (a.RepositoryId == null && actor.UserId != null && a.UserId == actor.UserId));
        if (onlyUserId is { } userId)
        {
            query = query.Where(a => a.UserId == userId);
        }

        return await Rows(db, query.OrderByDescending(a => a.OccurredDate).ThenByDescending(a => a.Id).Take(take), ct);
    }

    /// <summary>The log for administrators (null for anybody else), newest first.</summary>
    public static async Task<(IReadOnlyList<ActivityRow> Rows, int Total)?> AllAsync(AppDbContext db, Actor actor, string? search, string? action, int page, int pageSize,
        CancellationToken ct = default)
    {
        if (!actor.IsAdmin || actor.UserId is not { } adminId || !await db.Users.AnyAsync(u => u.Id == adminId && u.Role == UserRole.Admin && u.IsActive, ct))
        {
            return null;
        }

        var query = db.Activities.AsQueryable();
        if (!string.IsNullOrWhiteSpace(action))
        {
            query = query.Where(a => a.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = Owners.Like(search);
            query = query.Where(a => EF.Functions.ILike(a.Target ?? string.Empty, pattern) || EF.Functions.ILike(a.Detail ?? string.Empty, pattern)
                || EF.Functions.ILike(a.Consumer ?? string.Empty, pattern)
                || db.Users.IgnoreQueryFilters().Any(u => u.Id == a.UserId && EF.Functions.ILike(u.DisplayName, pattern)));
        }

        var total = await query.CountAsync(ct);
        var rows = await Rows(db, query.OrderByDescending(a => a.OccurredDate).ThenByDescending(a => a.Id).Skip(Math.Max(0, page - 1) * pageSize).Take(pageSize), ct);
        return (rows, total);
    }

    /// <summary>The actions in the log (for the filter).</summary>
    public static readonly IReadOnlyList<string> Actions =
        ["push", "create", "import", "fork", "rename", "settings", "delete", "issue.open", "issue.close", "issue.reopen", "pull.open", "pull.merge", "pull.close",
         "comment", "branch.delete", "file.edit", "collaborator", "webhook", "org.create", "org.update", "org.delete", "org.member", "token", "sshkey", "settings.system"];

    private static async Task<List<ActivityRow>> Rows(AppDbContext db, IQueryable<Activity> query, CancellationToken ct)
        => await query.Select(a => new ActivityRow(a.Id, a.OccurredDate, a.Action, a.Target, a.Detail,
                db.Users.IgnoreQueryFilters().Where(u => u.Id == a.UserId).Select(u => u.DisplayName).FirstOrDefault() ?? a.Consumer,
                db.Users.IgnoreQueryFilters().Where(u => u.Id == a.UserId).Select(u => u.Owner!.Name).FirstOrDefault(),
                a.RepositoryId, a.Url))
            .ToListAsync(ct);

    private static string? Cut(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];
}
