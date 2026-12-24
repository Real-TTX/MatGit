using MatGit.Data;
using MatGit.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The form of a check source: its name and the checks it owns (one per line, <c>*</c> for any text).</summary>
public sealed record CheckSourceInput(string Name, string? Contexts);

/// <summary>A check source of a repository, as its administrators see it (never its secret).</summary>
public sealed record CheckSourceView(long Id, string Name, IReadOnlyList<string> Contexts, string SecretPrefix, DateTime Created, DateTime? LastUsed);

/// <summary>A check source that was just made: its secret is shown once and never again.</summary>
public sealed record NewCheckSource(long Id, string Name, string Secret);

/// <summary>Who calls with a token <c>mgc_…</c>: a check source of one repository, which only reports the checks it owns there.</summary>
public sealed record CheckSourceCaller(long Id, long RepositoryId, string Name);

/// <summary>Which source owns which checks in a repository (no secret): what <see cref="CommitStatuses"/> and <see cref="BranchRules"/> ask.</summary>
public sealed record CheckClaim(long Id, string Name, IReadOnlyList<string> Patterns)
{
    public bool Owns(string context) => Patterns.Any(p => CheckSources.Matches(p, context));
}

/// <summary>
/// Check sources (Settings → Checks, the administrators of a repository): a CI runner or an app registered with a token of its own (<c>mgc_…</c>) and the names of
/// the checks it owns. A name a source owns is bound to it: only that source reports it (a person who may write is refused, 403), and a branch rule that requires it
/// counts only the reports of a source that owns it, so nobody with write access can set a required check to green by hand. A name no source owns is reported by
/// whoever may write, as before. Deleting a source (or no longer owning a name) takes its reports out of the count: the next run reports again.
/// </summary>
public static class CheckSources
{
    /// <summary>The start of every token of a check source: <c>mgc_</c> (MatGit check), so it is never taken for a person's token or a password.</summary>
    public const string Prefix = "mgc_";

    public const int MaxPerRepository = 20;

    public const int MaxContexts = 30;

    // ---- managed by the administrators of the repository ----

    /// <summary>The sources of a repository, by name; null when the actor may not manage them.</summary>
    public static async Task<List<CheckSourceView>?> ListAsync(GitContext c, RepoView repo, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return null;
        }

        var rows = await c.Db.CheckSources.AsNoTracking().Where(s => s.RepositoryId == repo.Id).OrderBy(s => s.Name).ToListAsync(ct);
        return [.. rows.Select(s => new CheckSourceView(s.Id, s.Name, ParseContexts(s.Contexts), s.SecretPrefix, s.CreateDate, s.LastUsedDate))];
    }

    public static async Task<CheckSourceView?> GetAsync(GitContext c, RepoView repo, long id, CancellationToken ct = default)
        => (await ListAsync(c, repo, ct))?.FirstOrDefault(s => s.Id == id);

    /// <summary>Registers a source (administrators of the repository); answers it with its secret once, or the errors by field.</summary>
    public static async Task<(NewCheckSource? Source, List<FieldError> Errors)> CreateAsync(GitContext c, Actor actor, RepoView repo, CheckSourceInput input,
        CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        var errors = new List<FieldError>();
        var name = (input.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 120 || name.Any(char.IsControl))
        {
            errors.Add(new FieldError(nameof(CheckSourceInput.Name), Text.T("Common.NameRequired")));
        }
        else if (await c.Db.CheckSources.AnyAsync(s => s.RepositoryId == repo.Id && s.Name == name, ct))
        {
            errors.Add(new FieldError(nameof(CheckSourceInput.Name), Text.T("Sources.Name.Taken")));
        }

        var contexts = ParseContexts(input.Contexts);
        if (contexts.Count == 0 || contexts.Count > MaxContexts || contexts.Any(x => !IsPattern(x)))
        {
            errors.Add(new FieldError(nameof(CheckSourceInput.Contexts), Text.T("Sources.Contexts.Invalid", MaxContexts)));
        }

        if (await c.Db.CheckSources.CountAsync(s => s.RepositoryId == repo.Id, ct) >= MaxPerRepository)
        {
            errors.Add(new FieldError(nameof(CheckSourceInput.Name), Text.T("Sources.TooMany", MaxPerRepository)));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var secret = Prefix + AccessTokens.Random(36);
        var row = new CheckSource
        {
            RepositoryId = repo.Id,
            Name = name,
            Contexts = string.Join('\n', contexts),
            SecretHash = AccessTokens.Hash(secret),
            SecretPrefix = secret[..10],
        };
        c.Db.CheckSources.Add(row);
        try
        {
            await c.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // the same name saved by somebody else at the same moment
            c.Db.Entry(row).State = EntityState.Detached;
            return (null, [new FieldError(nameof(CheckSourceInput.Name), Text.T("Sources.Name.Taken"))]);
        }

        await ActivityLog.AddAsync(c.Db, actor, "check.source", repo.Id, repo.FullName, name, $"{repo.Url}/settings/checks", ct);
        return (new NewCheckSource(row.Id, name, secret), []);
    }

    /// <summary>Deletes a source (administrators of the repository): its token stops at once, and its reports no longer count for a branch rule.</summary>
    public static async Task<string?> DeleteAsync(GitContext c, Actor actor, RepoView repo, long id, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return null;
        }

        var name = await c.Db.CheckSources.Where(s => s.Id == id && s.RepositoryId == repo.Id).Select(s => s.Name).FirstOrDefaultAsync(ct);
        if (name is null || await c.Db.CheckSources.Where(s => s.Id == id && s.RepositoryId == repo.Id).ExecuteDeleteAsync(ct) == 0)
        {
            return null;
        }

        await ActivityLog.AddAsync(c.Db, actor, "check.source.delete", repo.Id, repo.FullName, name, $"{repo.Url}/settings/checks", ct);
        return name;
    }

    // ---- what the sources mean ----

    /// <summary>The source of a secret <c>mgc_…</c> (its repository not deleted); notes when it was used. Null for anything else.</summary>
    public static async Task<CheckSourceCaller?> AuthenticateAsync(AppDbContext db, string secret, CancellationToken ct = default)
    {
        if (!secret.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var hash = AccessTokens.Hash(secret);
        var row = await db.CheckSources.AsNoTracking().Where(s => s.SecretHash == hash && s.Repository != null)
            .Select(s => new { s.Id, s.RepositoryId, s.Name, s.LastUsedDate }).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        if (row.LastUsedDate is null || row.LastUsedDate < now.AddMinutes(-5))
        {
            await db.CheckSources.Where(s => s.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedDate, now), ct);
        }

        return new CheckSourceCaller(row.Id, row.RepositoryId, row.Name);
    }

    /// <summary>The sources of a repository and the checks each owns (no check of the actor: what applies to everybody).</summary>
    public static async Task<List<CheckClaim>> ClaimsAsync(AppDbContext db, long repoId, CancellationToken ct = default)
        => [.. (await ClaimsAsync(db, [repoId], ct))[repoId]];

    /// <summary>The same for several repositories, in one query.</summary>
    public static async Task<ILookup<long, CheckClaim>> ClaimsAsync(AppDbContext db, IReadOnlyCollection<long> repoIds, CancellationToken ct = default)
        => (await db.CheckSources.AsNoTracking().Where(s => repoIds.Contains(s.RepositoryId)).OrderBy(s => s.Name).Select(s => new { s.RepositoryId, s.Id, s.Name, s.Contexts }).ToListAsync(ct))
            .ToLookup(s => s.RepositoryId, s => new CheckClaim(s.Id, s.Name, ParseContexts(s.Contexts)));

    /// <summary>
    /// Does a report count: a check no source owns counts whoever reported it; a check a source owns only when one of its owners reported it (not a person, not
    /// a source that does not own it, not a source deleted since).
    /// </summary>
    public static bool Counts(IReadOnlyList<CheckClaim> claims, string context, long? sourceId)
    {
        var owners = claims.Where(s => s.Owns(context)).ToList();
        return owners.Count == 0 || (sourceId is { } id && owners.Any(s => s.Id == id));
    }

    /// <summary>A name of a check or a pattern of names: up to 255 characters, no control characters; <c>*</c> stands for any text.</summary>
    public static bool IsPattern(string? pattern) => pattern is { Length: > 0 and <= 255 } && !pattern.Any(char.IsControl);

    /// <summary>Does a check match a pattern (<c>*</c> is any text, everything else as it is, case matters)?</summary>
    public static bool Matches(string pattern, string context)
    {
        if (!pattern.Contains('*', StringComparison.Ordinal))
        {
            return string.Equals(pattern, context, StringComparison.Ordinal);
        }

        var parts = pattern.Split('*');
        if (!context.StartsWith(parts[0], StringComparison.Ordinal) || !context.EndsWith(parts[^1], StringComparison.Ordinal)
            || context.Length < parts[0].Length + parts[^1].Length)
        {
            return false;
        }

        var at = parts[0].Length;
        var end = context.Length - parts[^1].Length;
        for (var i = 1; i < parts.Length - 1; i++)
        {
            var found = context.IndexOf(parts[i], at, end - at, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            at = found + parts[i].Length;
        }

        return true;
    }

    /// <summary>The names of checks of a form or of the database: one per line, trimmed, each once.</summary>
    public static List<string> ParseContexts(string? text) => BranchRules.ParseChecks(text);
}
