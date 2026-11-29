using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The people given access to one repository (its administrators manage them).</summary>
public static class Collaborators
{
    public static async Task<List<MemberRow>?> ListAsync(GitContext c, Actor actor, long repoId, CancellationToken ct = default)
    {
        var repo = await Repositories.GetAsync(c, actor, repoId, ct);
        if (repo is null || !repo.CanAdmin)
        {
            return null;
        }

        return await c.Db.Collaborators.AsNoTracking().Where(x => x.RepositoryId == repoId)
            .OrderByDescending(x => x.Access).ThenBy(x => x.User!.Owner!.LowerName)
            .Select(x => new MemberRow(x.UserId, x.User!.Owner!.Name, x.User.DisplayName, x.Access, x.CreateDate)).ToListAsync(ct);
    }

    public static async Task<FieldError?> SetAsync(GitContext c, Actor actor, long repoId, string who, AccessLevel access, CancellationToken ct = default)
    {
        var repo = await Repositories.GetAsync(c, actor, repoId, ct);
        if (repo is null || !repo.CanAdmin)
        {
            return new FieldError(string.Empty, Text.T("Common.NotAllowed"));
        }

        if (access is not (AccessLevel.Read or AccessLevel.Write or AccessLevel.Admin))
        {
            return new FieldError("Access", Text.T("Members.Access.Invalid"));
        }

        var user = await People.FindAsync(c.Db, who, ct);
        if (user is null)
        {
            return new FieldError("Who", Text.T("Members.Who.Unknown"));
        }

        if (repo.OwnerKind == OwnerKind.User && await c.Db.Users.AnyAsync(u => u.Id == user.Value.Id && u.OwnerId == repo.OwnerId, ct))
        {
            return new FieldError("Who", Text.T("Collaborators.Owner"));
        }

        var row = await c.Db.Collaborators.FirstOrDefaultAsync(x => x.RepositoryId == repoId && x.UserId == user.Value.Id, ct);
        if (row is null)
        {
            c.Db.Collaborators.Add(new Collaborator { RepositoryId = repoId, UserId = user.Value.Id, Access = access });
        }
        else
        {
            row.Access = access;
        }

        await c.Db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(c.Db, actor, "collaborator", repoId, repo.FullName, $"{user.Value.Name}: {access}", repo.Url + "/settings/collaborators", ct);
        return null;
    }

    public static async Task<bool> RemoveAsync(GitContext c, Actor actor, long repoId, long userId, CancellationToken ct = default)
    {
        var repo = await Repositories.GetAsync(c, actor, repoId, ct);
        if (repo is null || (!repo.CanAdmin && actor.UserId != userId))
        {
            return false;
        }

        return await c.Db.Collaborators.Where(x => x.RepositoryId == repoId && x.UserId == userId).ExecuteDeleteAsync(ct) > 0;
    }
}
