using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>An owner as the pages show it: a person or an organization, with what the actor may do there.</summary>
public sealed record OwnerView(long Id, string Name, OwnerKind Kind, string? FullName, string? Description, string? Website, string? Location, OwnerVisibility Visibility,
    DateTime Created, long? UserId, AccessLevel Access)
{
    public string DisplayName => string.IsNullOrWhiteSpace(FullName) ? Name : FullName!;

    public bool IsOrganization => Kind == OwnerKind.Organization;

    public string Url => "/" + Name;
}

/// <summary>A row of a list of people or organizations.</summary>
public sealed record OwnerRow(long Id, string Name, OwnerKind Kind, string? FullName, string? Description, int Repositories, DateTime Created)
{
    public string DisplayName => string.IsNullOrWhiteSpace(FullName) ? Name : FullName!;
}

/// <summary>
/// The names of the addresses: people and organizations share them (<see cref="Owner"/>). A name is checked here (<see cref="GitNames.IsOwnerName"/>, free among the
/// owners that exist, case does not matter) and found here.
/// </summary>
public static class Owners
{
    /// <summary>The message for a name that cannot be taken (or that is taken), or null.</summary>
    public static async Task<string?> CheckNameAsync(AppDbContext db, string? name, long? exceptOwnerId, CancellationToken ct = default)
    {
        if (!GitNames.IsOwnerName(name))
        {
            return Text.T("Owners.Name.Invalid");
        }

        var lower = name!.ToLowerInvariant();
        return await db.Owners.AnyAsync(o => o.LowerName == lower && o.Id != exceptOwnerId, ct) ? Text.T("Owners.Name.Taken") : null;
    }

    /// <summary>A free name made from a wish (the part of an address before the @, a name of MatIdentity): cleaned, and with a number when it is taken.</summary>
    public static async Task<string> FreeNameAsync(AppDbContext db, string? wish, CancellationToken ct = default)
    {
        var chars = (wish ?? string.Empty).Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray();
        var cleaned = new string(chars).Trim('-', '.', '_');
        while (cleaned.Contains("--", StringComparison.Ordinal) || cleaned.Contains("..", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("--", "-", StringComparison.Ordinal).Replace("..", ".", StringComparison.Ordinal);
        }

        if (cleaned.Length > 32)
        {
            cleaned = cleaned[..32].Trim('-', '.', '_');
        }

        if (!GitNames.IsOwnerName(cleaned))
        {
            cleaned = "user";
        }

        var name = cleaned;
        for (var i = 2; await CheckNameAsync(db, name, null, ct) is not null; i++)
        {
            name = $"{cleaned}{i}";
        }

        return name;
    }

    /// <summary>The owner of a name, when the actor may see it; null otherwise.</summary>
    public static async Task<OwnerView?> FindAsync(AppDbContext db, Actor actor, string name, CancellationToken ct = default)
    {
        var lower = (name ?? string.Empty).ToLowerInvariant();
        var owner = await db.Owners.AsNoTracking().FirstOrDefaultAsync(o => o.LowerName == lower, ct);
        if (owner is null || !await Permissions.CanSeeOwnerAsync(db, actor, owner, ct))
        {
            return null;
        }

        var userId = owner.Kind == OwnerKind.User ? await db.Users.Where(u => u.OwnerId == owner.Id).Select(u => (long?)u.Id).FirstOrDefaultAsync(ct) : null;
        if (owner.Kind == OwnerKind.User && userId is null)
        {
            return null;
        }

        var access = owner.Kind == OwnerKind.Organization
            ? await Permissions.OrganizationAsync(db, actor, owner.Id, ct)
            : actor.IsAdmin || actor.OwnerId == owner.Id ? AccessLevel.Admin : AccessLevel.None;
        return View(owner, userId, access);
    }

    public static OwnerView View(Owner o, long? userId, AccessLevel access)
        => new(o.Id, o.Name, o.Kind, o.FullName, o.Description, o.Website, o.Location, o.Visibility, o.CreateDate, userId, access);

    /// <summary>People or organizations the actor may see, with a search, for the lists of Explore.</summary>
    public static async Task<(List<OwnerRow> Items, int Total, int Matching)> ListAsync(AppDbContext db, Actor actor, OwnerKind kind, string? search, string sort, bool desc,
        int page, int pageSize, CancellationToken ct = default)
    {
        var all = Permissions.VisibleOwners(db, actor).Where(o => o.Kind == kind);
        if (kind == OwnerKind.User)
        {
            all = all.Where(o => db.Users.Any(u => u.OwnerId == o.Id && u.IsActive));
        }

        var query = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = Like(search);
            query = query.Where(o => EF.Functions.ILike(o.Name, pattern) || EF.Functions.ILike(o.FullName ?? string.Empty, pattern));
        }

        var readable = Permissions.Readable(db, actor);
        query = (sort, desc) switch
        {
            ("created", false) => query.OrderBy(o => o.CreateDate),
            ("created", true) => query.OrderByDescending(o => o.CreateDate),
            ("repositories", false) => query.OrderBy(o => readable.Count(r => r.OwnerId == o.Id)).ThenBy(o => o.LowerName),
            ("repositories", true) => query.OrderByDescending(o => readable.Count(r => r.OwnerId == o.Id)).ThenBy(o => o.LowerName),
            (_, true) => query.OrderByDescending(o => o.LowerName),
            _ => query.OrderBy(o => o.LowerName),
        };

        var total = await all.CountAsync(ct);
        var matching = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new OwnerRow(o.Id, o.Name, o.Kind, o.FullName, o.Description, readable.Count(r => r.OwnerId == o.Id), o.CreateDate))
            .ToListAsync(ct);
        return (items, total, matching);
    }

    /// <summary>A pattern for ILIKE that finds the text anywhere (its own % and _ are taken as they are).</summary>
    public static string Like(string text)
        => "%" + text.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
