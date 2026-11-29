using MatGit.Data;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>
/// THE check of what an actor may do (every page, git over HTTP and the business layer ask here). The levels of a repository (<see cref="AccessLevel"/>):
/// <list type="bullet">
/// <item>an administrator of the installation and the person who owns the repository: <see cref="AccessLevel.Admin"/>;</item>
/// <item>a member of the organization that owns it: the level of the membership; a collaborator: the level given to them (the higher of the two counts);</item>
/// <item>everybody else: <see cref="AccessLevel.Read"/> for a public repository of a public owner, else nothing;</item>
/// <item>a token that only reads never gets more than <see cref="AccessLevel.Read"/>.</item>
/// </list>
/// Whether something can be changed at all (an archived repository is read only) is the business layer's question beside it (<see cref="RepoView.CanWrite"/>).
/// What an actor may not see answers 404, exactly like what is not there.
/// </summary>
public static class Permissions
{
    public static async Task<AccessLevel> RepositoryAsync(AppDbContext db, Actor actor, Repository repo, Owner owner, CancellationToken ct = default)
    {
        var level = AccessLevel.None;
        if (actor.IsAdmin)
        {
            level = AccessLevel.Admin;
        }
        else if (actor.UserId is { } userId)
        {
            if (owner.Kind == OwnerKind.User && actor.OwnerId == owner.Id)
            {
                level = AccessLevel.Admin;
            }
            else
            {
                var member = owner.Kind == OwnerKind.Organization
                    ? await db.OrganizationMembers.Where(m => m.OrganizationId == owner.Id && m.UserId == userId).Select(m => (AccessLevel?)m.Access).FirstOrDefaultAsync(ct)
                    : null;
                var collaborator = await db.Collaborators.Where(c => c.RepositoryId == repo.Id && c.UserId == userId).Select(c => (AccessLevel?)c.Access).FirstOrDefaultAsync(ct);
                level = Max(member ?? AccessLevel.None, collaborator ?? AccessLevel.None);
            }
        }

        if (level == AccessLevel.None && !repo.IsPrivate && owner.Visibility == OwnerVisibility.Public)
        {
            level = AccessLevel.Read;
        }

        return actor.ReadOnly && level > AccessLevel.Read ? AccessLevel.Read : level;
    }

    /// <summary>The level of a person in an organization (an administrator of the installation counts as its administrator); <see cref="AccessLevel.None"/> for others.</summary>
    public static async Task<AccessLevel> OrganizationAsync(AppDbContext db, Actor actor, long organizationId, CancellationToken ct = default)
    {
        if (actor.IsAdmin)
        {
            return AccessLevel.Admin;
        }

        if (actor.UserId is not { } userId)
        {
            return AccessLevel.None;
        }

        return await db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && m.UserId == userId).Select(m => m.Access).FirstOrDefaultAsync(ct);
    }

    /// <summary>May the actor see the owner at all (a person, a public organization, or one they are a member of)?</summary>
    public static async Task<bool> CanSeeOwnerAsync(AppDbContext db, Actor actor, Owner owner, CancellationToken ct = default)
        => owner.Kind == OwnerKind.User || owner.Visibility == OwnerVisibility.Public || actor.IsAdmin
           || await OrganizationAsync(db, actor, owner.Id, ct) > AccessLevel.None;

    /// <summary>
    /// The repositories the actor may read, as a query (for every list): public ones of public owners, the own ones, those of the organizations they are a member of,
    /// those they collaborate on; everything for an administrator.
    /// </summary>
    public static IQueryable<Repository> Readable(AppDbContext db, Actor actor)
    {
        var all = db.Repositories.AsNoTracking();
        if (actor.IsAdmin)
        {
            return all;
        }

        if (actor.UserId is not { } userId)
        {
            return all.Where(r => !r.IsPrivate && r.Owner!.Visibility == OwnerVisibility.Public);
        }

        var ownerId = actor.OwnerId ?? 0;
        return all.Where(r => (!r.IsPrivate && r.Owner!.Visibility == OwnerVisibility.Public)
                              || r.OwnerId == ownerId
                              || db.OrganizationMembers.Any(m => m.OrganizationId == r.OwnerId && m.UserId == userId)
                              || db.Collaborators.Any(c => c.RepositoryId == r.Id && c.UserId == userId));
    }

    /// <summary>The owners the actor may see (people, public organizations, the own organizations; all for an administrator).</summary>
    public static IQueryable<Owner> VisibleOwners(AppDbContext db, Actor actor)
    {
        var all = db.Owners.AsNoTracking();
        if (actor.IsAdmin)
        {
            return all;
        }

        var userId = actor.UserId ?? -1;
        return all.Where(o => o.Kind == OwnerKind.User || o.Visibility == OwnerVisibility.Public
                              || db.OrganizationMembers.Any(m => m.OrganizationId == o.Id && m.UserId == userId));
    }

    /// <summary>The owners the actor may create repositories for: themselves and the organizations where they may write (none for a token that only reads).</summary>
    public static async Task<List<Owner>> RepositoryOwnersAsync(AppDbContext db, Actor actor, CancellationToken ct = default)
    {
        if (actor.UserId is not { } userId || actor.ReadOnly)
        {
            return [];
        }

        var orgs = actor.IsAdmin
            ? db.Owners.AsNoTracking().Where(o => o.Kind == OwnerKind.Organization)
            : db.Owners.AsNoTracking().Where(o => o.Kind == OwnerKind.Organization
                                                  && db.OrganizationMembers.Any(m => m.OrganizationId == o.Id && m.UserId == userId && m.Access >= AccessLevel.Write));
        var list = await db.Owners.AsNoTracking().Where(o => o.Id == actor.OwnerId).ToListAsync(ct);
        list.AddRange(await orgs.OrderBy(o => o.LowerName).ToListAsync(ct));
        return list;
    }

    public static AccessLevel Max(AccessLevel a, AccessLevel b) => a > b ? a : b;
}
