using System.Security.Cryptography;
using System.Text;
using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

public sealed record AccessTokenRow(Guid Token, string Name, string SecretPrefix, TokenScope Scope, DateTime Created, DateTime? Expires, DateTime? LastUsed)
{
    public bool IsExpired => Expires is { } e && e < DateTime.UtcNow;
}

/// <summary>A token that was just made: its secret is shown once and never again.</summary>
public sealed record NewAccessToken(Guid Token, string Name, string Secret);

/// <summary>
/// Personal access tokens: the password for git over HTTPS (the password of a person who signs in through MatIdentity is not MatGit's, and a token can be taken
/// back without changing the password). A person manages only their own; a token never does more than its person may (<see cref="Permissions"/>), and one with
/// <see cref="TokenScope.Read"/> only clones and pulls.
/// </summary>
public static class AccessTokens
{
    /// <summary>The start of every token: <c>mgt_</c> (MatGit token), so a secret scanner and the sign-in tell it from a password.</summary>
    public const string Prefix = "mgt_";

    public const int MaxPerPerson = 50;

    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public static async Task<List<AccessTokenRow>> ListAsync(AppDbContext db, long userId, CancellationToken ct)
        => await db.AccessTokens.AsNoTracking().Where(t => t.UserId == userId).OrderByDescending(t => t.CreateDate)
            .Select(t => new AccessTokenRow(t.Token, t.Name, t.SecretPrefix, t.Scope, t.CreateDate, t.ExpiresDate, t.LastUsedDate)).ToListAsync(ct);

    /// <summary>Makes a token of the person; answers the secret once, or the message for the field that is wrong.</summary>
    public static async Task<(NewAccessToken? Token, FieldError? Error)> CreateAsync(AppDbContext db, Actor actor, string name, TokenScope scope, int? days, CancellationToken ct)
    {
        if (actor.UserId is not { } userId)
        {
            return (null, new FieldError(string.Empty, Text.T("Common.NotAllowed")));
        }

        name = (name ?? string.Empty).Trim();
        if (name.Length is 0 or > 120)
        {
            return (null, new FieldError("Name", Text.T("Common.NameRequired")));
        }

        if (!Enum.IsDefined(scope))
        {
            return (null, new FieldError("Scope", Text.T("Tokens.Scope.Invalid")));
        }

        if (days is < 1 or > 3650)
        {
            return (null, new FieldError("Days", Text.T("Tokens.Days.Invalid")));
        }

        if (await db.AccessTokens.CountAsync(t => t.UserId == userId, ct) >= MaxPerPerson)
        {
            return (null, new FieldError("Name", Text.T("Tokens.TooMany", MaxPerPerson)));
        }

        var secret = Prefix + Random(36);
        var token = new AccessToken
        {
            UserId = userId,
            Name = name,
            Scope = scope,
            SecretHash = Hash(secret),
            SecretPrefix = secret[..10],
            ExpiresDate = days is { } d ? DateTime.UtcNow.AddDays(d) : null,
        };
        db.AccessTokens.Add(token);
        await db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(db, actor, "token", null, name, scope.ToString(), null, ct);
        return (new NewAccessToken(token.Token, name, secret), null);
    }

    /// <summary>Removes a token of the person; false when it is not theirs or not there.</summary>
    public static async Task<bool> DeleteAsync(AppDbContext db, long userId, Guid token, CancellationToken ct)
        => await db.AccessTokens.Where(t => t.UserId == userId && t.Token == token).ExecuteDeleteAsync(ct) > 0;

    /// <summary>The person of a secret (not expired, the account active); notes when it was used.</summary>
    public static async Task<Actor?> AuthenticateAsync(AppDbContext db, string secret, CancellationToken ct)
    {
        var hash = Hash(secret);
        var now = DateTime.UtcNow;
        var row = await db.AccessTokens.AsNoTracking().Where(t => t.SecretHash == hash && (t.ExpiresDate == null || t.ExpiresDate > now) && t.User!.IsActive)
            .Select(t => new { t.Id, t.Scope, t.User, UserName = t.User!.Owner!.Name, t.LastUsedDate }).FirstOrDefaultAsync(ct);
        if (row?.User is null)
        {
            return null;
        }

        if (row.LastUsedDate is null || row.LastUsedDate < now.AddMinutes(-5))
        {
            await db.AccessTokens.Where(t => t.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedDate, now), ct);
        }

        return Actor.Of(row.User, row.UserName, row.Scope == TokenScope.Read);
    }

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    internal static string Random(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(chars);
    }
}
