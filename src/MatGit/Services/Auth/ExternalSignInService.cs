using System.Security.Cryptography;
using System.Text;
using MatGit.Data;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>A person as MatIdentity names it: the subject (<c>sub</c>), the address, the names and the role claim of this app (or null).</summary>
public sealed record ExternalIdentity(string Subject, string? Email, string? Name, string? PreferredUserName, string? Role);

/// <summary>
/// The outcome of <see cref="ExternalSignIn.SignInAsync"/>: the account to sign in, or the id of the account that has the address and has to prove itself with its
/// password before it is linked (<see cref="LinkUserId"/>), or the reason for a refusal.
/// </summary>
public sealed record ExternalSignInResult(User? User, long? LinkUserId, string? Error)
{
    public static ExternalSignInResult SignedIn(User user) => new(user, null, null);

    public static ExternalSignInResult LinkRequired(long userId) => new(null, userId, null);

    public static ExternalSignInResult Refused(string error) => new(null, null, error);
}

/// <summary>
/// How a person signed in by MatIdentity becomes an account of MatGit (MatDesign docs/PLATFORM.md, "Sign-in with MatIdentity"): found by
/// <see cref="User.ExternalSubject"/>; else, when an account has the same address, that account is <b>not</b> entered: it is linked only after its own sign-in
/// with its password (<see cref="LinkAsync"/>), because the address of an account proves nothing; else a new account is made, without a password, with a free name
/// in the addresses made from the preferred user name of MatIdentity (or the address). The claim <c>role</c> (<c>admin</c> or <c>user</c>) sets the role at every
/// sign-in, except that the last active administrator is never demoted; without the claim MatGit keeps its own roles (the first account of all is the administrator).
/// </summary>
public static class ExternalSignIn
{
    /// <summary>The domain of the address of an account whose person has no address MatGit may use (none, or one another account has).</summary>
    public const string PlaceholderDomain = "matidentity.invalid";

    public static async Task<ExternalSignInResult> SignInAsync(AppDbContext db, ExternalIdentity identity, ILogger logger, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(identity.Subject))
        {
            return ExternalSignInResult.Refused("MatIdentity did not send a subject (sub).");
        }

        var subject = identity.Subject.Trim();
        var user = await db.Users.FirstOrDefaultAsync(u => u.ExternalSubject == subject, ct);
        if (user is not null)
        {
            if (!user.IsActive)
            {
                return ExternalSignInResult.Refused("The account is disabled in MatGit.");
            }

            await ApplyRoleAsync(db, user, identity.Role, created: false, logger, ct);
            user.LastLoginDate = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return ExternalSignInResult.SignedIn(user);
        }

        var email = Accounts.Normalize(identity.Email);
        if (Accounts.IsEmail(email))
        {
            var match = await db.Users.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(u => u.Email == email, ct);
            if (match is not null)
            {
                if (match.ExternalSubject is not null)
                {
                    logger.LogWarning("MatIdentity subject {Subject} matches user {UserId}, which is linked with another subject; refused", subject, match.Id);
                    return ExternalSignInResult.Refused("The account with this address is linked with another person of MatIdentity.");
                }

                if (!match.IsActive || match.UpdateState == SoftEntity.Deleted)
                {
                    return ExternalSignInResult.Refused("The account is disabled in MatGit.");
                }

                if (!string.IsNullOrEmpty(match.PasswordHash))
                {
                    logger.LogInformation("MatIdentity subject {Subject} matches user {UserId} by address; the link waits for its password", subject, match.Id);
                    return ExternalSignInResult.LinkRequired(match.Id);
                }

                email = null;
            }
        }
        else
        {
            email = null;
        }

        var first = !await Accounts.AnyUserAsync(db, ct);
        var display = FirstNonEmpty(identity.Name, identity.PreferredUserName, email?.Split('@')[0]) ?? "MatIdentity";
        var userName = await Owners.FreeNameAsync(db, FirstNonEmpty(identity.PreferredUserName, email?.Split('@')[0], identity.Name), ct);
        var created = await Accounts.CreateAsync(db, email ?? PlaceholderEmail(subject), userName, display.Length > 120 ? display[..120] : display, string.Empty,
            first ? UserRole.Admin : UserRole.User, subject, ct);
        await ApplyRoleAsync(db, created, identity.Role, created: true, logger, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("User {UserId} ({UserName}) created at the first sign-in through MatIdentity (subject {Subject})", created.Id, userName, subject);
        return ExternalSignInResult.SignedIn(created);
    }

    /// <summary>Links the account with the person of MatIdentity after the account proved itself with its password (the pending link of <see cref="SignInAsync"/>).</summary>
    public static async Task<ExternalSignInResult> LinkAsync(AppDbContext db, long userId, ExternalIdentity identity, ILogger logger, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(identity.Subject))
        {
            return ExternalSignInResult.Refused("MatIdentity did not send a subject (sub).");
        }

        var subject = identity.Subject.Trim();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !user.IsActive)
        {
            return ExternalSignInResult.Refused("The account is disabled in MatGit.");
        }

        if (user.ExternalSubject is not null || await db.Users.IgnoreQueryFilters().AnyAsync(u => u.ExternalSubject == subject, ct))
        {
            logger.LogWarning("User {UserId} was not linked with MatIdentity subject {Subject}: one of them is linked already", userId, subject);
            return ExternalSignInResult.Refused("The account is linked with MatIdentity already.");
        }

        user.ExternalSubject = subject;
        await ApplyRoleAsync(db, user, identity.Role, created: false, logger, ct);
        await db.SaveChangesAsync(ct);
        SessionService.Invalidate();
        logger.LogInformation("User {UserId} linked with MatIdentity subject {Subject} after its password", user.Id, subject);
        return ExternalSignInResult.SignedIn(user);
    }

    /// <summary>The address of an account made for a person without a usable address: unique, and no mail could ever go there.</summary>
    public static string PlaceholderEmail(string subject)
        => "id-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)))[..24].ToLowerInvariant() + "@" + PlaceholderDomain;

    /// <summary>The claim <c>role</c>: <c>admin</c> or <c>user</c> sets the role (never demoting the last active administrator); anything else, or none, leaves it.</summary>
    private static async Task ApplyRoleAsync(AppDbContext db, User user, string? claim, bool created, ILogger logger, CancellationToken ct)
    {
        UserRole? wanted = claim?.Trim().ToLowerInvariant() switch
        {
            "admin" => UserRole.Admin,
            "user" => UserRole.User,
            _ => null,
        };
        if (wanted is not { } role || user.Role == role)
        {
            return;
        }

        if (!created && role != UserRole.Admin && user.Role == UserRole.Admin && user.IsActive
            && !await db.Users.AnyAsync(u => u.Id != user.Id && u.Role == UserRole.Admin && u.IsActive, ct))
        {
            logger.LogWarning("MatIdentity asks for role {Role} for user {UserId}, the last active administrator; the role stays", role, user.Id);
            return;
        }

        user.Role = role;
        SessionService.Invalidate();
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
