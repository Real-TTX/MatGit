using MatGit.Data;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The counts a repository keeps for its lists and tabs (open issues, open pull requests), counted again after every change of them.</summary>
public static class IssueCounters
{
    public static async Task RefreshAsync(AppDbContext db, long repositoryId, CancellationToken ct)
    {
        var issues = await db.Issues.CountAsync(i => i.RepositoryId == repositoryId && !i.IsPull && !i.IsClosed, ct);
        var pulls = await db.Issues.CountAsync(i => i.RepositoryId == repositoryId && i.IsPull && !i.IsClosed, ct);
        await db.Repositories.Where(r => r.Id == repositoryId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.OpenIssueCount, issues).SetProperty(r => r.OpenPullCount, pulls), ct);
    }

    /// <summary>Takes the next number of a repository for an issue or a pull request (one statement, so two at the same moment never get the same).</summary>
    public static async Task<int> NextNumberAsync(AppDbContext db, long repositoryId, CancellationToken ct)
    {
        var numbers = await db.Database.SqlQuery<int>($"UPDATE \"Repository\" SET \"NextNumber\" = \"NextNumber\" + 1 WHERE \"Id\" = {repositoryId} RETURNING \"NextNumber\" - 1 AS \"Value\"")
            .ToListAsync(ct);
        return numbers.Single();
    }
}
