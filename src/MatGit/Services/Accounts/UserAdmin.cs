using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

public sealed record UserRow(long Id, string UserName, string DisplayName, string Email, UserRole Role, bool IsActive, bool Locked, DateTime? LastLogin, DateTime Created, int Tokens);

/// <summary>What the list of accounts shows and in which order (as it comes from the toolbar).</summary>
public sealed record UserCriteria(string? Search, string? Role, string? State, string Sort, bool Descending, int Page, int PageSize);

public sealed record UserList(List<UserRow> Items, int Total, int Matching);

public sealed record UserDetail(long Id, string UserName, string DisplayName, string Email, UserRole Role, bool IsActive);

/// <summary>What the edit page of a user sends.</summary>
public sealed record UserInput(string UserName, string DisplayName, string Email, UserRole Role, bool IsActive, string Password);

/// <summary>The outcome of saving an account: the errors by field, or what the page has to do afterwards.</summary>
public sealed record UserSaved(List<FieldError> Errors, bool Found = true, bool Denied = false, bool EndSessions = false);

public enum UserDeleted
{
    Done,
    NotFound,
    Denied,
    CannotDelete,
}

/// <summary>
/// The accounts of the installation, for administrators. Every function checks in the first line that the actor is an active administrator,
/// whatever the page did before. The last active administrator cannot lose the role, be locked or be deleted. An administrator sees how many
/// access tokens a person has, never their secrets (only their hashes are kept).
/// </summary>
public static class UserAdmin
{
    public static async Task<bool> IsAdminAsync(AppDbContext db, long actorId, CancellationToken ct = default)
        => await db.Users.AnyAsync(u => u.Id == actorId && u.Role == UserRole.Admin && u.IsActive, ct);

    /// <summary><c>null</c> = the actor is no administrator.</summary>
    public static async Task<UserList?> ListAsync(AppDbContext db, long actorId, UserCriteria criteria, CancellationToken ct = default)
    {
        if (!await IsAdminAsync(db, actorId, ct))
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var query = db.Users.AsNoTracking();
        if (criteria.Search is not null)
        {
            var s = criteria.Search.ToLower();
            query = query.Where(u => u.DisplayName.ToLower().Contains(s) || u.Email.Contains(s) || u.Owner!.LowerName.Contains(s));
        }

        if (criteria.Role == "admin")
        {
            query = query.Where(u => u.Role == UserRole.Admin);
        }
        else if (criteria.Role == "user")
        {
            query = query.Where(u => u.Role == UserRole.User);
        }

        if (criteria.State == "active")
        {
            query = query.Where(u => u.IsActive);
        }
        else if (criteria.State == "disabled")
        {
            query = query.Where(u => !u.IsActive);
        }

        query = (criteria.Sort, criteria.Descending) switch
        {
            ("email", false) => query.OrderBy(u => u.Email),
            ("email", true) => query.OrderByDescending(u => u.Email),
            ("login", false) => query.OrderBy(u => u.LastLoginDate),
            ("login", true) => query.OrderByDescending(u => u.LastLoginDate),
            ("created", false) => query.OrderBy(u => u.CreateDate),
            ("created", true) => query.OrderByDescending(u => u.CreateDate),
            (_, true) => query.OrderByDescending(u => u.DisplayName),
            _ => query.OrderBy(u => u.DisplayName),
        };

        var total = await db.Users.CountAsync(ct);
        var matching = await query.CountAsync(ct);
        var rows = await query.Skip((criteria.Page - 1) * criteria.PageSize).Take(criteria.PageSize)
            .Select(u => new
            {
                u.Id, UserName = u.Owner!.Name, u.DisplayName, u.Email, u.Role, u.IsActive, u.LockoutUntil, u.LastLoginDate, u.CreateDate,
                Tokens = db.AccessTokens.Count(t => t.UserId == u.Id),
            })
            .ToListAsync(ct);
        var items = rows.Select(u => new UserRow(u.Id, u.UserName, u.DisplayName, u.Email, u.Role, u.IsActive, u.LockoutUntil > now, u.LastLoginDate, u.CreateDate, u.Tokens)).ToList();
        return new UserList(items, total, matching);
    }

    /// <summary><c>null</c> = no such account, or the actor is no administrator.</summary>
    public static async Task<UserDetail?> GetAsync(AppDbContext db, long actorId, long id, CancellationToken ct = default)
    {
        if (!await IsAdminAsync(db, actorId, ct))
        {
            return null;
        }

        return await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new UserDetail(u.Id, u.Owner!.Name, u.DisplayName, u.Email, u.Role, u.IsActive))
            .FirstOrDefaultAsync(ct);
    }

    public static async Task<(User? Created, List<FieldError> Errors)> CreateAsync(AppDbContext db, PasswordService passwords, long actorId, UserInput input, string? timeZone, string? language, CancellationToken ct = default)
    {
        if (!await IsAdminAsync(db, actorId, ct))
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        var (created, error) = await Accounts.RegisterAsync(db, passwords, input.Email, input.UserName, input.DisplayName, input.Password, timeZone, input.Role, language, ct);
        if (created is null)
        {
            return (null, [error!]);
        }

        created.IsActive = input.IsActive;
        await db.SaveChangesAsync(ct);
        return (created, []);
    }

    public static async Task<UserSaved> UpdateAsync(AppDbContext db, PasswordService passwords, long actorId, long id, UserInput input, CancellationToken ct = default)
    {
        if (!await IsAdminAsync(db, actorId, ct))
        {
            return new UserSaved([], Denied: true);
        }

        var user = await db.Users.Include(u => u.Owner).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user?.Owner is null)
        {
            return new UserSaved([], Found: false);
        }

        var errors = new List<FieldError>();
        var email = Accounts.Normalize(input.Email);
        var userName = (input.UserName ?? string.Empty).Trim();
        if (userName != user.Owner.Name && await Owners.CheckNameAsync(db, userName, user.OwnerId, ct) is { } nameError)
        {
            errors.Add(new FieldError(nameof(UserInput.UserName), nameError));
        }

        if (!Accounts.IsEmail(email))
        {
            errors.Add(new FieldError(nameof(UserInput.Email), Text.T("Account.Email.Invalid")));
        }
        else if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email && u.Id != user.Id, ct))
        {
            errors.Add(new FieldError(nameof(UserInput.Email), Text.T("Account.Email.Taken")));
        }

        if (string.IsNullOrWhiteSpace(input.DisplayName))
        {
            errors.Add(new FieldError(nameof(UserInput.DisplayName), Text.T("Account.Name.Required")));
        }

        if ((input.Role != UserRole.Admin || !input.IsActive) && user.Role == UserRole.Admin && await IsLastAdminAsync(db, user.Id, ct))
        {
            errors.Add(new FieldError(nameof(UserInput.Role), Text.T("Users.LastAdmin")));
        }

        if (!string.IsNullOrEmpty(input.Password) && PasswordService.Check(input.Password, email) is { } problem)
        {
            errors.Add(new FieldError(nameof(UserInput.Password), problem));
        }

        if (errors.Count > 0)
        {
            return new UserSaved(errors);
        }

        user.DisplayName = input.DisplayName.Trim();
        user.Owner.Name = userName;
        user.Owner.LowerName = userName.ToLowerInvariant();
        user.Owner.FullName = user.DisplayName;
        user.Email = email;
        user.Role = Enum.IsDefined(input.Role) ? input.Role : UserRole.User;
        user.IsActive = input.IsActive;
        var newPassword = !string.IsNullOrEmpty(input.Password);
        if (newPassword)
        {
            user.PasswordHash = passwords.Hash(input.Password);
            user.LockoutUntil = null;
            user.FailedLogins = 0;
        }

        await db.SaveChangesAsync(ct);
        return new UserSaved([], EndSessions: !input.IsActive || newPassword);
    }

    /// <summary>Deletes an account for good (GDPR Art. 17, the same as when the person deletes it): its own repositories go with it, what it wrote elsewhere stays without it.</summary>
    public static async Task<UserDeleted> DeleteAsync(GitContext c, SessionService sessions, long actorId, long id, CancellationToken ct = default)
    {
        var db = c.Db;
        if (!await IsAdminAsync(db, actorId, ct))
        {
            return UserDeleted.Denied;
        }

        var user = await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.Id, u.Role }).FirstOrDefaultAsync(ct);
        if (user is null)
        {
            return UserDeleted.NotFound;
        }

        if (user.Id == actorId || (user.Role == UserRole.Admin && await IsLastAdminAsync(db, user.Id, ct)))
        {
            return UserDeleted.CannotDelete;
        }

        await sessions.RevokeAllAsync(user.Id);
        await AccountData.EraseAsync(c, user.Id, ct);
        return UserDeleted.Done;
    }

    private static async Task<bool> IsLastAdminAsync(AppDbContext db, long id, CancellationToken ct)
        => await db.Users.AnyAsync(u => u.Id == id && u.Role == UserRole.Admin && u.IsActive, ct)
           && !await db.Users.AnyAsync(u => u.Id != id && u.Role == UserRole.Admin && u.IsActive, ct);
}
