using System.Security.Cryptography;
using System.Text;
using MatGit.Data;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Services.Git;

/// <summary>
/// Who calls git over HTTP: the person of HTTP Basic (user name or address, and a personal access token or, for a local account, the password), else nobody.
/// A token is recognised by its start (<c>mgt_</c>) whatever user name comes with it. A successful answer is kept for a minute (git asks several times in one clone,
/// and a password hash is slow on purpose); a wrong one is counted like a wrong sign-in.
/// </summary>
public static class GitAuth
{
    public static async Task<(Actor Actor, bool Tried)> AuthenticateAsync(HttpContext http, AppDbContext db, PasswordService passwords, IMemoryCache cache, CancellationToken ct)
    {
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return (Actor.Anonymous, false);
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
        }
        catch (FormatException)
        {
            return (Actor.Anonymous, true);
        }

        var colon = decoded.IndexOf(':');
        if (colon < 0)
        {
            return (Actor.Anonymous, true);
        }

        var user = decoded[..colon];
        var secret = decoded[(colon + 1)..];
        var key = "gitauth:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(decoded)));
        if (cache.TryGetValue(key, out Actor? known) && known is not null)
        {
            return (known, true);
        }

        Actor? actor = null;
        if (secret.StartsWith(AccessTokens.Prefix, StringComparison.Ordinal))
        {
            actor = await AccessTokens.AuthenticateAsync(db, secret, ct);
        }
        else if (user.Length > 0 && secret.Length > 0)
        {
            var result = await Accounts.SignInAsync(db, passwords, user, secret, ct);
            if (result.User is { } u)
            {
                actor = Actor.Of(u, await Accounts.UserNameAsync(db, u.Id, ct));
            }
        }

        if (actor is null)
        {
            return (Actor.Anonymous, true);
        }

        cache.Set(key, actor, TimeSpan.FromMinutes(1));
        return (actor, true);
    }

    /// <summary>The answer that makes git ask for a user name and a password.</summary>
    public static IResult Challenge(HttpContext http)
    {
        http.Response.Headers.WWWAuthenticate = "Basic realm=\"MatGit\", charset=\"UTF-8\"";
        return Results.Text("Authentication required\n", "text/plain", statusCode: StatusCodes.Status401Unauthorized);
    }
}
