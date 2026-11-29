using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The numbers of the overview of a person.</summary>
public sealed record DashboardNumbers(int Repositories, int AssignedOpen, int MyOpenPulls, int Starred, int Organizations);

/// <summary>The overview of a signed-in person: their numbers, their repositories, what happened in the repositories they may read.</summary>
public static class Dashboard
{
    public static async Task<DashboardNumbers> NumbersAsync(GitContext c, Actor actor, CancellationToken ct = default)
    {
        if (actor.UserId is not { } me)
        {
            return new DashboardNumbers(0, 0, 0, 0, 0);
        }

        var mine = await Repositories.ListAsync(c, actor, new RepoCriteria(null, null, null, "updated", true, 1, 1, OnlyMine: true), ct);
        var readable = Permissions.Readable(c.Db, actor).Select(r => r.Id);
        return new DashboardNumbers(
            mine.Total,
            await c.Db.Issues.CountAsync(i => i.AssigneeId == me && !i.IsClosed && readable.Contains(i.RepositoryId), ct),
            await c.Db.Issues.CountAsync(i => i.AuthorId == me && i.IsPull && !i.IsClosed && readable.Contains(i.RepositoryId), ct),
            await c.Db.Stars.CountAsync(s => s.UserId == me && readable.Contains(s.RepositoryId), ct),
            await c.Db.OrganizationMembers.CountAsync(m => m.UserId == me, ct));
    }

    /// <summary>Open issues and pull requests assigned to the person (the badge of the menu).</summary>
    public static async Task<int> AssignedOpenAsync(GitContext c, Actor actor, CancellationToken ct = default)
        => actor.UserId is { } me ? await c.Db.Issues.CountAsync(i => i.AssigneeId == me && !i.IsClosed, ct) : 0;
}
