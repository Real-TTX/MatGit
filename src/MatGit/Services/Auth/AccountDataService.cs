using System.Text.Json;
using System.Text.Json.Serialization;
using MatGit.Data;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>
/// The data of a person under the GDPR: the export of everything that is about them (Art. 15 and 20, a JSON file), and the erasure of the account (Art. 17).
/// <para>
/// The export holds the account and its settings, the memberships, collaborations and stars, the issues and comments the person wrote, the access tokens (name,
/// scope, dates: never a secret), the public SSH keys, the activity of the person and the sessions. No password hash, no token. The code of the repositories is
/// cloned with git.
/// </para>
/// <para>
/// The erasure deletes for good: the account, its name, its own repositories (with their files), its memberships, collaborations, stars, tokens, SSH keys, sessions
/// and activity. What the person wrote in the repositories of others (issues, comments, commits) stays there, without the account ("a deleted account").
/// </para>
/// </summary>
public static class AccountData
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The export as JSON (UTF-8).</summary>
    public static async Task<byte[]> ExportAsync(AppDbContext db, long userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.Owner).FirstAsync(u => u.Id == userId, ct);
        var export = new
        {
            Format = "MatGit export 1",
            ExportedAt = DateTime.UtcNow,
            Account = new
            {
                UserName = user.Owner!.Name,
                user.Email,
                user.DisplayName,
                user.Role,
                user.TimeZone,
                user.Language,
                user.Theme,
                user.Scheme,
                user.EmailNotifications,
                user.Owner.Description,
                user.Owner.Website,
                user.Owner.Location,
                user.CreateDate,
                user.LastLoginDate,
                LinkedWithMatIdentity = user.ExternalSubject != null,
            },
            Repositories = await db.Repositories.AsNoTracking().Where(r => r.OwnerId == user.OwnerId)
                .Select(r => new { r.Name, r.Description, r.IsPrivate, r.CreateDate, r.LastPushDate }).ToListAsync(ct),
            Organizations = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == userId)
                .Select(m => new { Organization = m.Organization!.Name, m.Access, Since = m.CreateDate }).ToListAsync(ct),
            Collaborations = await db.Collaborators.AsNoTracking().Where(x => x.UserId == userId)
                .Select(x => new { Repository = x.Repository!.Owner!.Name + "/" + x.Repository.Name, x.Access, Since = x.CreateDate }).ToListAsync(ct),
            Stars = await db.Stars.AsNoTracking().Where(s => s.UserId == userId)
                .Select(s => new { Repository = s.Repository!.Owner!.Name + "/" + s.Repository.Name, s.CreateDate }).ToListAsync(ct),
            Issues = await db.Issues.AsNoTracking().Where(i => i.AuthorId == userId)
                .Select(i => new { Repository = i.Repository!.Owner!.Name + "/" + i.Repository.Name, i.Number, i.IsPull, i.Title, i.Body, i.CreateDate }).ToListAsync(ct),
            Comments = await db.IssueComments.AsNoTracking().Where(x => x.AuthorId == userId && x.Kind == CommentKind.Comment)
                .Select(x => new { Repository = x.Issue!.Repository!.Owner!.Name + "/" + x.Issue.Repository.Name, x.Issue.Number, x.Body, x.CreateDate }).ToListAsync(ct),
            AccessTokens = await db.AccessTokens.AsNoTracking().Where(t => t.UserId == userId)
                .Select(t => new { t.Name, t.SecretPrefix, t.Scope, t.CreateDate, t.ExpiresDate, t.LastUsedDate }).ToListAsync(ct),
            SshKeys = await db.SshKeys.AsNoTracking().Where(k => k.UserId == userId)
                .Select(k => new { k.Name, k.KeyType, k.PublicKey, k.Fingerprint, k.Scope, k.CreateDate, k.LastUsedDate }).ToListAsync(ct),
            Activity = await db.Activities.AsNoTracking().Where(a => a.UserId == userId).OrderByDescending(a => a.OccurredDate).Take(5000)
                .Select(a => new { a.OccurredDate, a.Action, a.Target, a.Detail }).ToListAsync(ct),
            Sessions = await db.Sessions.AsNoTracking().Where(s => s.UserId == userId)
                .Select(s => new { s.CreateDate, s.LastSeenDate, s.ExpiresDate, s.IsRevoked, s.UserAgent, s.IpAddress }).ToListAsync(ct),
        };

        return JsonSerializer.SerializeToUtf8Bytes(export, Json);
    }

    /// <summary>Erases the account for good (see the class). The caller checks the password and that it is not the last administrator.</summary>
    public static async Task EraseAsync(GitContext c, long userId, CancellationToken ct = default)
    {
        var db = c.Db;
        var ownerId = await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.OwnerId).FirstOrDefaultAsync(ct);
        foreach (var repoId in await db.Repositories.Where(r => r.OwnerId == ownerId).Select(r => r.Id).ToListAsync(ct))
        {
            await Repositories.RemoveAsync(c, repoId, ct);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Activities.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);
        await db.AccessTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.SshKeys.Where(k => k.UserId == userId).ExecuteDeleteAsync(ct);
        await db.OrganizationMembers.Where(m => m.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Collaborators.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Stars.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Issues.IgnoreQueryFilters().Where(i => i.AssigneeId == userId).ExecuteUpdateAsync(s => s.SetProperty(i => i.AssigneeId, (long?)null), ct);
        await db.Issues.IgnoreQueryFilters().Where(i => i.AuthorId == userId).ExecuteUpdateAsync(s => s.SetProperty(i => i.AuthorId, (long?)null), ct);
        await db.IssueComments.IgnoreQueryFilters().Where(x => x.AuthorId == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.AuthorId, (long?)null), ct);
        await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).ExecuteDeleteAsync(ct);

        // the name stays as a deleted row without anything personal in it (the deleted repositories still point to it), and is free for somebody else
        var placeholder = $"deleted-{ownerId}";
        await db.Owners.IgnoreQueryFilters().Where(o => o.Id == ownerId).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.Name, placeholder).SetProperty(o => o.LowerName, placeholder).SetProperty(o => o.FullName, (string?)null)
            .SetProperty(o => o.Description, (string?)null).SetProperty(o => o.Website, (string?)null).SetProperty(o => o.Location, (string?)null)
            .SetProperty(o => o.UpdateState, SoftEntity.Deleted).SetProperty(o => o.UpdateDate, DateTime.UtcNow), ct);
        await tx.CommitAsync(ct);
        foreach (var star in await db.Repositories.Select(r => r.Id).ToListAsync(ct))
        {
            var count = await db.Stars.CountAsync(s => s.RepositoryId == star, ct);
            await db.Repositories.Where(r => r.Id == star && r.StarCount != count).ExecuteUpdateAsync(s => s.SetProperty(r => r.StarCount, count), ct);
        }
    }

    /// <summary>Is the person the last active administrator (who must not go, or nobody can run the installation)?</summary>
    public static async Task<bool> IsLastAdminAsync(AppDbContext db, long userId, CancellationToken ct = default)
        => await db.Users.AnyAsync(u => u.Id == userId && u.Role == UserRole.Admin && u.IsActive, ct)
           && !await db.Users.AnyAsync(u => u.Id != userId && u.Role == UserRole.Admin && u.IsActive, ct);
}
