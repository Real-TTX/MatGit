using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The form of an organization.</summary>
public sealed record OrganizationInput(string Name, string FullName, string Description, string Website, string Location, OwnerVisibility Visibility);

/// <summary>A member of an organization or a collaborator of a repository, with the level they have.</summary>
public sealed record MemberRow(long UserId, string UserName, string DisplayName, AccessLevel Access, DateTime Since);

/// <summary>
/// Organizations: owners of repositories that several people share. A member has a level (<see cref="AccessLevel"/>) that holds in every repository of the
/// organization; <see cref="AccessLevel.Admin"/> also manages the organization, its members and its repositories. The person who creates one is its first
/// administrator; the last administrator stays (an administrator of the installation can always step in).
/// </summary>
public static class Organizations
{
    /// <summary>The organizations of the actor (all for an administrator of the installation, with <paramref name="all"/>), with the level they have.</summary>
    public static async Task<List<(OwnerRow Row, AccessLevel Access, int Members)>> MineAsync(AppDbContext db, Actor actor, string? search, bool all, CancellationToken ct = default)
    {
        if (actor.UserId is not { } userId)
        {
            return [];
        }

        var query = db.Owners.AsNoTracking().Where(o => o.Kind == OwnerKind.Organization);
        if (!(all && actor.IsAdmin))
        {
            query = query.Where(o => db.OrganizationMembers.Any(m => m.OrganizationId == o.Id && m.UserId == userId));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = Owners.Like(search);
            query = query.Where(o => EF.Functions.ILike(o.Name, pattern) || EF.Functions.ILike(o.FullName ?? string.Empty, pattern));
        }

        var rows = await query.OrderBy(o => o.LowerName).Select(o => new
        {
            o.Id, o.Name, o.Kind, o.FullName, o.Description, o.CreateDate,
            Repositories = db.Repositories.Count(r => r.OwnerId == o.Id),
            Members = db.OrganizationMembers.Count(m => m.OrganizationId == o.Id),
            Access = db.OrganizationMembers.Where(m => m.OrganizationId == o.Id && m.UserId == userId).Select(m => (AccessLevel?)m.Access).FirstOrDefault(),
        }).ToListAsync(ct);
        return rows.Select(o => (new OwnerRow(o.Id, o.Name, o.Kind, o.FullName, o.Description, o.Repositories, o.CreateDate),
            actor.IsAdmin ? AccessLevel.Admin : o.Access ?? AccessLevel.None, o.Members)).ToList();
    }

    /// <summary>The organization for its edit page (its administrators); null otherwise.</summary>
    public static async Task<OwnerView?> GetForAdminAsync(AppDbContext db, Actor actor, long id, CancellationToken ct = default)
    {
        var org = await db.Owners.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id && o.Kind == OwnerKind.Organization, ct);
        if (org is null)
        {
            return null;
        }

        var access = await Permissions.OrganizationAsync(db, actor, id, ct);
        return access >= AccessLevel.Admin ? Owners.View(org, null, access) : null;
    }

    /// <summary>May the actor create organizations (the installation allows it, or they are an administrator)?</summary>
    public static async Task<bool> CanCreateAsync(AppDbContext db, Actor actor, CancellationToken ct = default)
        => actor.IsSignedIn && (actor.IsAdmin || (await SettingsStore.LoadAsync(db, ct)).UsersCreateOrganizations);

    /// <summary>Creates (<paramref name="id"/> null) or changes an organization. Answers its id, or the errors; <c>Denied</c> when the actor may not.</summary>
    public static async Task<(long? Id, List<FieldError> Errors, bool Denied)> SaveAsync(AppDbContext db, Actor actor, long? id, OrganizationInput input, CancellationToken ct = default)
    {
        Owner org;
        if (id is null)
        {
            if (!await CanCreateAsync(db, actor, ct))
            {
                return (null, [], true);
            }

            org = new Owner { Kind = OwnerKind.Organization };
        }
        else
        {
            if (await GetForAdminAsync(db, actor, id.Value, ct) is null)
            {
                return (null, [], true);
            }

            org = await db.Owners.FirstAsync(o => o.Id == id, ct);
        }

        var errors = new List<FieldError>();
        var name = (input.Name ?? string.Empty).Trim();
        if (await Owners.CheckNameAsync(db, name, id, ct) is { } nameError)
        {
            errors.Add(new FieldError(nameof(OrganizationInput.Name), nameError));
        }

        var website = (input.Website ?? string.Empty).Trim();
        if (website.Length > 0 && !(Uri.TryCreate(website, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
        {
            errors.Add(new FieldError(nameof(OrganizationInput.Website), Text.T("Common.Url.Invalid")));
        }

        if (errors.Count > 0)
        {
            return (null, errors, false);
        }

        org.Name = name;
        org.LowerName = name.ToLowerInvariant();
        org.FullName = Repositories.Clean(input.FullName, 120);
        org.Description = Repositories.Clean(input.Description, 500);
        org.Website = website.Length == 0 ? null : website;
        org.Location = Repositories.Clean(input.Location, 120);
        org.Visibility = Enum.IsDefined(input.Visibility) ? input.Visibility : OwnerVisibility.Public;
        if (id is null)
        {
            db.Owners.Add(org);
            await db.SaveChangesAsync(ct);
            if (actor.UserId is { } userId)
            {
                db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = org.Id, UserId = userId, Access = AccessLevel.Admin });
            }
        }

        await db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(db, actor, id is null ? "org.create" : "org.update", null, org.Name, null, "/" + org.Name, ct);
        return (org.Id, [], false);
    }

    /// <summary>Deletes an organization with all its repositories (its administrators). False when the actor may not.</summary>
    public static async Task<bool> DeleteAsync(GitContext c, Actor actor, long id, CancellationToken ct = default)
    {
        var org = await GetForAdminAsync(c.Db, actor, id, ct);
        if (org is null)
        {
            return false;
        }

        foreach (var repoId in await c.Db.Repositories.Where(r => r.OwnerId == id).Select(r => r.Id).ToListAsync(ct))
        {
            await Repositories.RemoveAsync(c, repoId, ct);
        }

        await c.Db.OrganizationMembers.Where(m => m.OrganizationId == id).ExecuteDeleteAsync(ct);
        var row = await c.Db.Owners.FirstAsync(o => o.Id == id, ct);
        c.Db.Owners.Remove(row);
        await c.Db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(c.Db, actor, "org.delete", null, org.Name, null, null, ct);
        return true;
    }

    /// <summary>The members of an organization (seen by its members and by everybody for a public one).</summary>
    public static async Task<List<MemberRow>?> MembersAsync(AppDbContext db, Actor actor, long id, CancellationToken ct = default)
    {
        var org = await db.Owners.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id && o.Kind == OwnerKind.Organization, ct);
        if (org is null || !await Permissions.CanSeeOwnerAsync(db, actor, org, ct))
        {
            return null;
        }

        return await db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == id)
            .OrderByDescending(m => m.Access).ThenBy(m => m.User!.Owner!.LowerName)
            .Select(m => new MemberRow(m.UserId, m.User!.Owner!.Name, m.User.DisplayName, m.Access, m.CreateDate)).ToListAsync(ct);
    }

    /// <summary>Adds a person (by their name or address) or changes their level (administrators of the organization).</summary>
    public static async Task<FieldError?> SetMemberAsync(AppDbContext db, Actor actor, long id, string who, AccessLevel access, CancellationToken ct = default)
    {
        var org = await GetForAdminAsync(db, actor, id, ct);
        if (org is null)
        {
            return new FieldError(string.Empty, Text.T("Common.NotAllowed"));
        }

        if (access is not (AccessLevel.Read or AccessLevel.Write or AccessLevel.Admin))
        {
            return new FieldError("Access", Text.T("Members.Access.Invalid"));
        }

        var user = await People.FindAsync(db, who, ct);
        if (user is null)
        {
            return new FieldError("Who", Text.T("Members.Who.Unknown"));
        }

        var member = await db.OrganizationMembers.FirstOrDefaultAsync(m => m.OrganizationId == id && m.UserId == user.Value.Id, ct);
        if (member is null)
        {
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = id, UserId = user.Value.Id, Access = access });
        }
        else
        {
            if (member.Access == AccessLevel.Admin && access != AccessLevel.Admin && await IsLastAdminAsync(db, id, member.UserId, ct))
            {
                return new FieldError("Access", Text.T("Members.LastAdmin"));
            }

            member.Access = access;
        }

        await db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(db, actor, "org.member", null, org.Name, $"{user.Value.Name}: {access}", "/" + org.Name, ct);
        return null;
    }

    /// <summary>Removes a member (an administrator of the organization, or the member themselves); never the last administrator.</summary>
    public static async Task<FieldError?> RemoveMemberAsync(AppDbContext db, Actor actor, long id, long userId, CancellationToken ct = default)
    {
        var self = actor.UserId == userId;
        if (!self && await GetForAdminAsync(db, actor, id, ct) is null)
        {
            return new FieldError(string.Empty, Text.T("Common.NotAllowed"));
        }

        var member = await db.OrganizationMembers.FirstOrDefaultAsync(m => m.OrganizationId == id && m.UserId == userId, ct);
        if (member is null)
        {
            return null;
        }

        if (member.Access == AccessLevel.Admin && await IsLastAdminAsync(db, id, userId, ct))
        {
            return new FieldError(string.Empty, Text.T("Members.LastAdmin"));
        }

        db.OrganizationMembers.Remove(member);
        await db.SaveChangesAsync(ct);
        return null;
    }

    private static async Task<bool> IsLastAdminAsync(AppDbContext db, long orgId, long userId, CancellationToken ct)
        => !await db.OrganizationMembers.AnyAsync(m => m.OrganizationId == orgId && m.UserId != userId && m.Access == AccessLevel.Admin, ct);
}

/// <summary>Finding people by what somebody typed (their name in the addresses, their address or their display name).</summary>
public static class People
{
    public static async Task<(long Id, string Name)?> FindAsync(AppDbContext db, string who, CancellationToken ct = default)
    {
        var key = (who ?? string.Empty).Trim().TrimStart('@').ToLowerInvariant();
        if (key.Length == 0)
        {
            return null;
        }

        var found = await db.Users.AsNoTracking().Where(u => u.IsActive && (u.Owner!.LowerName == key || u.Email == key))
            .Select(u => new { u.Id, u.Owner!.Name }).FirstOrDefaultAsync(ct);
        return found is null ? null : (found.Id, found.Name);
    }

    /// <summary>People whose name or address starts with the text, for the pickers (signed-in people only: an address is never shown, only the name).</summary>
    public static async Task<List<(string Name, string DisplayName)>> SuggestAsync(AppDbContext db, Actor actor, string text, int max, CancellationToken ct = default)
    {
        if (!actor.IsSignedIn || string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var pattern = Owners.Like(text);
        var rows = await db.Users.AsNoTracking().Where(u => u.IsActive && (EF.Functions.ILike(u.Owner!.Name, pattern) || EF.Functions.ILike(u.DisplayName, pattern)))
            .OrderBy(u => u.Owner!.LowerName).Take(max).Select(u => new { u.Owner!.Name, u.DisplayName }).ToListAsync(ct);
        return rows.Select(r => (r.Name, r.DisplayName)).ToList();
    }
}
