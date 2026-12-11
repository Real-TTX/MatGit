using System.Text;
using System.Text.RegularExpressions;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The form of a branch rule: the branches it is for, what it forbids, the checks a pull request needs (one per line).</summary>
public sealed record BranchRuleInput(string Pattern, bool BlockForcePush, bool BlockDeletion, bool RequirePullRequest, string? RequiredChecks);

/// <summary>A branch rule of a repository.</summary>
public sealed record BranchRuleView(long Id, string Pattern, bool BlockForcePush, bool BlockDeletion, bool RequirePullRequest, IReadOnlyList<string> RequiredChecks,
    DateTime Updated);

/// <summary>What the rules of a repository add up to for one branch.</summary>
public sealed record BranchProtection(bool BlockForcePush, bool BlockDeletion, bool RequirePullRequest, IReadOnlyList<string> RequiredChecks)
{
    public static readonly BranchProtection None = new(false, false, false, []);

    public bool Any => BlockForcePush || BlockDeletion || RequirePullRequest || RequiredChecks.Count > 0;
}

/// <summary>
/// The checks a merge into a branch needs and how they stand at the head of the pull request: <see cref="Missing"/> are the required ones that are not
/// <see cref="CommitState.Success"/> (not reported, pending, failed).
/// </summary>
public sealed record CheckGate(IReadOnlyList<string> Required, IReadOnlyList<string> Missing)
{
    public static readonly CheckGate Open = new([], []);

    public bool Passed => Missing.Count == 0;
}

/// <summary>
/// Branch rules (Settings → Branches, the administrators of a repository): for the branches whose name matches a pattern, no force push, no deletion, changes only
/// through a pull request, and the checks (<see cref="CommitStatuses"/>) a pull request needs before it is merged. Several rules that match a branch add up.
/// git over HTTP and SSH enforce the rules of a push in a <c>pre-receive</c> hook, which gets them from the app in a variable (<see cref="HookRulesAsync"/>,
/// <see cref="GitHooks"/>), so a push that breaks one is refused as a whole before any ref moves; the browser (<see cref="FileEditor"/>, <see cref="CodeBrowser"/>)
/// and the merge of a pull request (<see cref="PullRequests"/>) ask <see cref="ForBranchAsync"/> and <see cref="CheckAsync"/>. Nobody is exempt, administrators
/// neither: they change the rule instead.
/// </summary>
public static partial class BranchRules
{
    public const int MaxPerRepository = 50;

    public const int MaxChecks = 30;

    [GeneratedRegex(@"\r\n|\r|\n")]
    private static partial Regex ListSeparator();

    // ---- managed by the administrators of the repository ----

    /// <summary>The rules of a repository, by pattern; null when the actor may not manage them.</summary>
    public static async Task<List<BranchRuleView>?> ListAsync(GitContext c, RepoView repo, CancellationToken ct = default)
        => !repo.CanAdmin ? null : await AllAsync(c.Db, repo.Id, ct);

    public static async Task<BranchRuleView?> GetAsync(GitContext c, RepoView repo, long id, CancellationToken ct = default)
        => !repo.CanAdmin ? null : (await AllAsync(c.Db, repo.Id, ct)).FirstOrDefault(r => r.Id == id);

    /// <summary>Creates or changes a rule (administrators of the repository). Answers its id, or the errors by field.</summary>
    public static async Task<(long? Id, List<FieldError> Errors)> SaveAsync(GitContext c, Actor actor, RepoView repo, long? id, BranchRuleInput input, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        BranchRule? rule = null;
        if (id is { } existing)
        {
            rule = await c.Db.BranchRules.FirstOrDefaultAsync(r => r.Id == existing && r.RepositoryId == repo.Id, ct);
            if (rule is null)
            {
                return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
            }
        }

        var errors = new List<FieldError>();
        var pattern = (input.Pattern ?? string.Empty).Trim();
        if (!IsPattern(pattern))
        {
            errors.Add(new FieldError(nameof(BranchRuleInput.Pattern), Text.T("Rules.Pattern.Invalid")));
        }
        else if (await c.Db.BranchRules.AnyAsync(r => r.RepositoryId == repo.Id && r.Pattern == pattern && r.Id != (id ?? 0), ct))
        {
            errors.Add(new FieldError(nameof(BranchRuleInput.Pattern), Text.T("Rules.Pattern.Taken")));
        }

        var checks = ParseChecks(input.RequiredChecks);
        if (checks.Count > MaxChecks || checks.Any(x => x.Length > 255 || x.Any(char.IsControl)))
        {
            errors.Add(new FieldError(nameof(BranchRuleInput.RequiredChecks), Text.T("Rules.Checks.Invalid", MaxChecks)));
        }

        if (!input.BlockForcePush && !input.BlockDeletion && !input.RequirePullRequest && checks.Count == 0)
        {
            errors.Add(new FieldError(nameof(BranchRuleInput.BlockForcePush), Text.T("Rules.Nothing")));
        }

        if (rule is null && await c.Db.BranchRules.CountAsync(r => r.RepositoryId == repo.Id, ct) >= MaxPerRepository)
        {
            errors.Add(new FieldError(nameof(BranchRuleInput.Pattern), Text.T("Rules.TooMany", MaxPerRepository)));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        if (rule is null)
        {
            rule = new BranchRule { RepositoryId = repo.Id };
            c.Db.BranchRules.Add(rule);
        }

        rule.Pattern = pattern;
        rule.BlockForcePush = input.BlockForcePush;
        rule.BlockDeletion = input.BlockDeletion;
        rule.RequirePullRequest = input.RequirePullRequest;
        rule.RequiredChecks = checks.Count == 0 ? null : string.Join('\n', checks);
        try
        {
            await c.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // the same pattern saved by somebody else at the same moment
            c.Db.Entry(rule).State = EntityState.Detached;
            return (null, [new FieldError(nameof(BranchRuleInput.Pattern), Text.T("Rules.Pattern.Taken"))]);
        }

        await ActivityLog.AddAsync(c.Db, actor, "branch.rule", repo.Id, repo.FullName, pattern, $"{repo.Url}/settings/branches/edit?id={rule.Id}", ct);
        return (rule.Id, []);
    }

    /// <summary>Deletes a rule (administrators of the repository).</summary>
    public static async Task<bool> DeleteAsync(GitContext c, Actor actor, RepoView repo, long id, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return false;
        }

        var pattern = await c.Db.BranchRules.Where(r => r.Id == id && r.RepositoryId == repo.Id).Select(r => r.Pattern).FirstOrDefaultAsync(ct);
        if (pattern is null || await c.Db.BranchRules.Where(r => r.Id == id).ExecuteDeleteAsync(ct) == 0)
        {
            return false;
        }

        await ActivityLog.AddAsync(c.Db, actor, "branch.rule", repo.Id, repo.FullName, pattern, $"{repo.Url}/settings/branches", ct);
        return true;
    }

    // ---- what the rules mean ----

    /// <summary>All rules of a repository, by pattern (no check of the actor: what applies to everybody).</summary>
    public static async Task<List<BranchRuleView>> AllAsync(AppDbContext db, long repoId, CancellationToken ct = default)
        => (await db.BranchRules.AsNoTracking().Where(r => r.RepositoryId == repoId).OrderBy(r => r.Pattern).ToListAsync(ct))
            .Select(r => new BranchRuleView(r.Id, r.Pattern, r.BlockForcePush, r.BlockDeletion, r.RequirePullRequest, ParseChecks(r.RequiredChecks), r.UpdateDate))
            .ToList();

    /// <summary>
    /// Is this a pattern of branches: the name of a branch as git allows it, where <c>*</c> may stand for any text (<c>release/*</c>). Nothing else is special, so the
    /// <c>case</c> of the hook and <see cref="Matches"/> agree.
    /// </summary>
    public static bool IsPattern(string? pattern)
        => pattern is { Length: > 0 and <= 200 } && !pattern.Contains("**", StringComparison.Ordinal) && GitNames.IsRefName(pattern.Replace('*', 'x'));

    /// <summary>Does a branch match a pattern (<c>*</c> is any text, <c>/</c> too; everything else as it is)?</summary>
    public static bool Matches(string pattern, string branch)
        => Regex.IsMatch(branch, "^" + string.Join(".*", pattern.Split('*').Select(Regex.Escape)) + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline,
            TimeSpan.FromSeconds(1));

    /// <summary>What the rules add up to for a branch.</summary>
    public static BranchProtection For(IEnumerable<BranchRuleView> rules, string branch)
    {
        var matching = rules.Where(r => Matches(r.Pattern, branch)).ToList();
        return matching.Count == 0
            ? BranchProtection.None
            : new BranchProtection(matching.Any(r => r.BlockForcePush), matching.Any(r => r.BlockDeletion), matching.Any(r => r.RequirePullRequest),
                matching.SelectMany(r => r.RequiredChecks).Distinct(StringComparer.Ordinal).ToList());
    }

    public static async Task<BranchProtection> ForBranchAsync(AppDbContext db, long repoId, string branch, CancellationToken ct = default)
        => For(await AllAsync(db, repoId, ct), branch);

    /// <summary>
    /// The rules for git's <c>pre-receive</c> (<see cref="GitHooks.RulesVariable"/>): a line per rule that restricts a push, its letters (<c>f</c> no force push,
    /// <c>d</c> no deletion, <c>p</c> only through a pull request) and its pattern; null when no rule restricts a push (then git runs without the hook).
    /// </summary>
    public static string? HookRules(IEnumerable<BranchRuleView> rules)
    {
        var text = new StringBuilder();
        foreach (var rule in rules)
        {
            var flags = (rule.BlockForcePush ? "f" : string.Empty) + (rule.BlockDeletion ? "d" : string.Empty) + (rule.RequirePullRequest ? "p" : string.Empty);
            if (flags.Length > 0 && IsPattern(rule.Pattern))
            {
                text.Append(flags).Append(' ').Append(rule.Pattern).Append('\n');
            }
        }

        return text.Length == 0 ? null : text.ToString();
    }

    public static async Task<string?> HookRulesAsync(AppDbContext db, long repoId, CancellationToken ct = default) => HookRules(await AllAsync(db, repoId, ct));

    /// <summary>The message for a change of a branch in the browser that a rule forbids (a commit to it, or deleting it), or null. Making a branch is never refused.</summary>
    public static async Task<string?> RefuseAsync(AppDbContext db, long repoId, string branch, bool delete, CancellationToken ct = default)
    {
        var protection = await ForBranchAsync(db, repoId, branch, ct);
        if (delete)
        {
            return protection.BlockDeletion ? Text.T("Rules.Refused.Delete", branch) : null;
        }

        return protection.RequirePullRequest ? Text.T("Rules.Refused.Pull", branch) : null;
    }

    /// <summary>The checks a merge into a branch needs, and which of them are not a success at a commit (the head of a pull request).</summary>
    public static async Task<CheckGate> CheckAsync(GitContext c, RepoView repo, string branch, string? head, CancellationToken ct = default)
    {
        var required = (await ForBranchAsync(c.Db, repo.Id, branch, ct)).RequiredChecks;
        if (required.Count == 0)
        {
            return CheckGate.Open;
        }

        var latest = head is null ? [] : (await CommitStatuses.CombinedAsync(c, repo, head, ct)).Statuses;
        var missing = required.Where(name => latest.FirstOrDefault(s => s.Context == name) is not { State: CommitState.Success }).ToList();
        return new CheckGate(required, missing);
    }

    /// <summary>The names of checks of a form or of the database: one per line, trimmed, each once.</summary>
    public static List<string> ParseChecks(string? text)
        => ListSeparator().Split(text ?? string.Empty).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
}
