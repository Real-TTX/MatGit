using System.Net.Mail;
using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

public sealed record SignInResult(User? User, string? Error);

/// <summary>A message for one field of a form.</summary>
public sealed record FieldError(string Field, string Message);

/// <summary>
/// Accounts: registering (the first account is the administrator; every account gets its name in the addresses, an <see cref="Owner"/>) and signing in with a lockout
/// after failed attempts. Static like the rest of the business layer: the database and the hashes of the passwords are handed in.
/// </summary>
public static class Accounts
{
    private const int MaxFailures = 8;

    public static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    public static bool IsEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !email.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        return MailAddress.TryCreate(email, out var parsed) && parsed.Address == email.Trim();
    }

    public static async Task<bool> AnyUserAsync(AppDbContext db, CancellationToken ct = default) => await db.Users.IgnoreQueryFilters().AnyAsync(ct);

    /// <summary>Creates an account with its name. The very first account is an administrator.</summary>
    public static async Task<(User? User, FieldError? Error)> RegisterAsync(AppDbContext db, PasswordService passwords, string email, string userName, string displayName,
        string password, string? timeZone = null, UserRole? role = null, string? language = null, CancellationToken ct = default)
    {
        email = Normalize(email);
        if (!IsEmail(email))
        {
            return (null, new FieldError("Email", Text.T("Account.Email.Invalid")));
        }

        userName = (userName ?? string.Empty).Trim();
        if (await Owners.CheckNameAsync(db, userName, null, ct) is { } nameError)
        {
            return (null, new FieldError("UserName", nameError));
        }

        if (PasswordService.Check(password, email) is { } problem)
        {
            return (null, new FieldError("Password", problem));
        }

        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email, ct))
        {
            return (null, new FieldError("Email", Text.T("Account.Email.Taken")));
        }

        var first = !await AnyUserAsync(db, ct);
        var name = string.IsNullOrWhiteSpace(displayName) ? userName : displayName.Trim();
        var user = await CreateAsync(db, email, userName, name.Length > 120 ? name[..120] : name, passwords.Hash(password), role ?? (first ? UserRole.Admin : UserRole.User),
            null, ct);
        user.TimeZone = Dates.IsZone(timeZone) ? timeZone! : "Europe/Berlin";
        user.Language = Languages.Normalize(language);
        await db.SaveChangesAsync(ct);
        return (user, null);
    }

    /// <summary>Makes an account and its owner (the name in the addresses) in one go; the account is its own creator.</summary>
    public static async Task<User> CreateAsync(AppDbContext db, string email, string userName, string displayName, string passwordHash, UserRole role, string? externalSubject,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owner = new Owner { Name = userName, LowerName = userName.ToLowerInvariant(), Kind = OwnerKind.User, FullName = displayName };
        db.Owners.Add(owner);
        await db.SaveChangesAsync(ct);
        var user = new User
        {
            Email = email,
            DisplayName = displayName,
            PasswordHash = passwordHash,
            Role = role,
            OwnerId = owner.Id,
            ExternalSubject = externalSubject,
            LastLoginDate = externalSubject is null ? null : DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        user.CreateUserId ??= user.Id;
        owner.CreateUserId ??= user.Id;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return user;
    }

    /// <summary>Signs in with the address or the user name and the password; counts failures and locks the account for ten minutes after eight.</summary>
    public static async Task<SignInResult> SignInAsync(AppDbContext db, PasswordService passwords, string login, string password, CancellationToken ct = default)
    {
        var key = Normalize(login);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == key || u.Owner!.LowerName == key, ct);
        if (user is null || string.IsNullOrEmpty(user.PasswordHash))
        {
            passwords.SpendTime(password);
            return new SignInResult(null, Text.T("Account.Login.Wrong"));
        }

        var now = DateTime.UtcNow;
        if (user.LockoutUntil is { } until && until > now)
        {
            return new SignInResult(null, Text.T("Account.LockedOut"));
        }

        if (!passwords.Verify(user.PasswordHash, password))
        {
            user.FailedLogins++;
            if (user.FailedLogins >= MaxFailures)
            {
                user.LockoutUntil = now.AddMinutes(10);
                user.FailedLogins = 0;
            }

            await db.SaveChangesAsync(ct);
            return new SignInResult(null, Text.T("Account.Login.Wrong"));
        }

        if (!user.IsActive)
        {
            return new SignInResult(null, Text.T("Account.Login.Inactive"));
        }

        user.FailedLogins = 0;
        user.LockoutUntil = null;
        user.LastLoginDate = now;
        await db.SaveChangesAsync(ct);
        return new SignInResult(user, null);
    }

    /// <summary>The name in the addresses of an account.</summary>
    public static async Task<string> UserNameAsync(AppDbContext db, long userId, CancellationToken ct = default)
        => await db.Users.Where(u => u.Id == userId).Select(u => u.Owner!.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
}
