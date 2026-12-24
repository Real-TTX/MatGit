using System.Net;
using System.Net.Sockets;
using System.Text;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>A repository as the pages show it, with the level of the actor in it.</summary>
public sealed record RepoView(long Id, long OwnerId, string OwnerName, OwnerKind OwnerKind, string Name, string? Description, string? Website, bool IsPrivate,
    bool IsArchived, string DefaultBranch, bool IsEmpty, bool HasIssues, bool HasPullRequests, long? ForkOfId, string? ForkOfName, int Stars, int Forks, int OpenIssues,
    int OpenPulls, long Size, DateTime Created, DateTime Updated, DateTime? LastPush, AccessLevel Access)
{
    public string FullName => $"{OwnerName}/{Name}";

    public string Url => $"/{OwnerName}/{Name}";

    /// <summary>The actor may change the code, issues and pull requests (an archived repository is read only).</summary>
    public bool CanWrite => Access >= AccessLevel.Write && !IsArchived;

    public bool CanAdmin => Access >= AccessLevel.Admin;

    public bool CanRead => Access >= AccessLevel.Read;
}

/// <summary>A row of a list of repositories.</summary>
public sealed record RepoRow(long Id, string OwnerName, string Name, string? Description, bool IsPrivate, bool IsArchived, bool IsFork, int Stars, int Forks, int OpenIssues,
    long Size, DateTime Updated, DateTime? LastPush, int OpenPulls, bool IsEmpty, string DefaultBranch)
{
    public string FullName => $"{OwnerName}/{Name}";

    public string Url => $"/{OwnerName}/{Name}";

    public DateTime Changed => LastPush is { } p && p > Updated ? p : Updated;
}

public sealed record RepoCriteria(string? Search, long? OwnerId, string? Kind, string Sort, bool Descending, int Page, int PageSize, bool OnlyMine = false, bool Starred = false);

public sealed record RepoList(List<RepoRow> Items, int Total, int Matching);

/// <summary>A new repository: empty, with a first commit (README, .gitignore), or imported from an address.</summary>
public sealed record RepoInput(long OwnerId, string Name, string Description, bool IsPrivate, bool InitReadme, string Gitignore, string DefaultBranch,
    string ImportUrl = "", string ImportUsername = "", string ImportPassword = "");

/// <summary>The settings of a repository (its page General).</summary>
public sealed record RepoSettingsInput(string Name, string Description, string Website, bool IsPrivate, bool IsArchived, string DefaultBranch, bool HasIssues, bool HasPullRequests);

/// <summary>
/// The repositories: create (empty, with a first commit, imported from an address), fork, change, delete, list and find, star. Every function checks the actor
/// itself (<see cref="Permissions"/>); a repository the actor may not read is not there for them.
/// </summary>
public static class Repositories
{
    /// <summary>The templates of a .gitignore a new repository can start with.</summary>
    public static readonly IReadOnlyDictionary<string, string> Gitignores = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["dotnet"] = "bin/\nobj/\n*.user\n*.suo\n.vs/\nTestResults/\npublish/\n",
        ["node"] = "node_modules/\ndist/\nbuild/\n.env\nnpm-debug.log*\nyarn-error.log\ncoverage/\n",
        ["python"] = "__pycache__/\n*.py[cod]\n.venv/\nvenv/\n.env\ndist/\nbuild/\n*.egg-info/\n.pytest_cache/\n",
        ["java"] = "target/\nbuild/\n.gradle/\n*.class\n.idea/\n*.iml\n",
        ["go"] = "/bin/\n*.exe\n*.test\n*.out\nvendor/\n",
    };

    /// <summary>The repository of an address (<c>/owner/name</c>, with or without <c>.git</c>), when the actor may read it.</summary>
    public static async Task<RepoView?> FindAsync(GitContext c, Actor actor, string ownerName, string repoName, CancellationToken ct = default)
    {
        var ownerLower = (ownerName ?? string.Empty).ToLowerInvariant();
        var lower = (repoName ?? string.Empty).ToLowerInvariant();
        if (lower.EndsWith(".git", StringComparison.Ordinal))
        {
            lower = lower[..^4];
        }

        var found = await c.Db.Repositories.AsNoTracking().Where(r => r.LowerName == lower && r.Owner!.LowerName == ownerLower)
            .Select(r => new { Repo = r, r.Owner, ForkOf = r.ForkOf == null ? null : r.ForkOf.Owner!.Name + "/" + r.ForkOf.Name }).FirstOrDefaultAsync(ct);
        if (found is null)
        {
            return null;
        }

        var access = await Permissions.RepositoryAsync(c.Db, actor, found.Repo, found.Owner!, ct);
        return access >= AccessLevel.Read ? View(found.Repo, found.Owner!, found.ForkOf, access) : null;
    }

    /// <summary>The repository of an id, when the actor may read it.</summary>
    public static async Task<RepoView?> GetAsync(GitContext c, Actor actor, long id, CancellationToken ct = default)
    {
        var found = await c.Db.Repositories.AsNoTracking().Where(r => r.Id == id)
            .Select(r => new { Repo = r, r.Owner, ForkOf = r.ForkOf == null ? null : r.ForkOf.Owner!.Name + "/" + r.ForkOf.Name }).FirstOrDefaultAsync(ct);
        if (found is null)
        {
            return null;
        }

        var access = await Permissions.RepositoryAsync(c.Db, actor, found.Repo, found.Owner!, ct);
        return access >= AccessLevel.Read ? View(found.Repo, found.Owner!, found.ForkOf, access) : null;
    }

    /// <summary>The repositories of the ids that the actor may read, in the order of the ids (the API lists them with everything they have).</summary>
    public static async Task<List<RepoView>> ViewsAsync(GitContext c, Actor actor, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await c.Db.Repositories.AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new { Repo = r, r.Owner, ForkOf = r.ForkOf == null ? null : r.ForkOf.Owner!.Name + "/" + r.ForkOf.Name }).ToListAsync(ct);
        var views = new Dictionary<long, RepoView>();
        foreach (var row in rows)
        {
            var access = await Permissions.RepositoryAsync(c.Db, actor, row.Repo, row.Owner!, ct);
            if (access >= AccessLevel.Read)
            {
                views[row.Repo.Id] = View(row.Repo, row.Owner!, row.ForkOf, access);
            }
        }

        return ids.Where(views.ContainsKey).Select(id => views[id]).ToList();
    }

    private static RepoView View(Repository r, Owner o, string? forkOf, AccessLevel access)
        => new(r.Id, o.Id, o.Name, o.Kind, r.Name, r.Description, r.Website, r.IsPrivate, r.IsArchived, r.DefaultBranch, r.IsEmpty, r.HasIssues, r.HasPullRequests,
            r.ForkOfId, forkOf, r.StarCount, r.ForkCount, r.OpenIssueCount, r.OpenPullCount, r.Size, r.CreateDate, r.UpdateDate, r.LastPushDate, access);

    /// <summary>The repositories the actor may read, with the tools of a list (Explore, the page of an owner, the overview).</summary>
    public static async Task<RepoList> ListAsync(GitContext c, Actor actor, RepoCriteria criteria, CancellationToken ct = default)
    {
        var all = Permissions.Readable(c.Db, actor);
        if (criteria.OwnerId is { } ownerId)
        {
            all = all.Where(r => r.OwnerId == ownerId);
        }

        if (criteria.OnlyMine && actor.UserId is { } me)
        {
            var mine = actor.OwnerId ?? 0;
            all = all.Where(r => r.OwnerId == mine || c.Db.OrganizationMembers.Any(m => m.OrganizationId == r.OwnerId && m.UserId == me)
                                 || c.Db.Collaborators.Any(x => x.RepositoryId == r.Id && x.UserId == me));
        }

        if (criteria.Starred && actor.UserId is { } starrer)
        {
            all = all.Where(r => c.Db.Stars.Any(s => s.RepositoryId == r.Id && s.UserId == starrer));
        }

        var query = all;
        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            var pattern = Owners.Like(criteria.Search);
            query = query.Where(r => EF.Functions.ILike(r.Name, pattern) || EF.Functions.ILike(r.Description ?? string.Empty, pattern)
                                     || EF.Functions.ILike(r.Owner!.Name + "/" + r.Name, pattern));
        }

        query = criteria.Kind switch
        {
            "public" => query.Where(r => !r.IsPrivate),
            "private" => query.Where(r => r.IsPrivate),
            "fork" => query.Where(r => r.ForkOfId != null),
            "source" => query.Where(r => r.ForkOfId == null),
            "archived" => query.Where(r => r.IsArchived),
            _ => query,
        };

        query = (criteria.Sort, criteria.Descending) switch
        {
            ("name", false) => query.OrderBy(r => r.LowerName).ThenBy(r => r.Owner!.LowerName),
            ("name", true) => query.OrderByDescending(r => r.LowerName).ThenBy(r => r.Owner!.LowerName),
            ("stars", false) => query.OrderBy(r => r.StarCount).ThenBy(r => r.LowerName),
            ("stars", true) => query.OrderByDescending(r => r.StarCount).ThenBy(r => r.LowerName),
            ("size", false) => query.OrderBy(r => r.Size),
            ("size", true) => query.OrderByDescending(r => r.Size),
            ("created", false) => query.OrderBy(r => r.CreateDate),
            ("created", true) => query.OrderByDescending(r => r.CreateDate),
            (_, false) => query.OrderBy(r => r.LastPushDate ?? r.UpdateDate),
            _ => query.OrderByDescending(r => r.LastPushDate ?? r.UpdateDate),
        };

        var total = await all.CountAsync(ct);
        var matching = await query.CountAsync(ct);
        var items = await query.Skip((criteria.Page - 1) * criteria.PageSize).Take(criteria.PageSize)
            .Select(r => new RepoRow(r.Id, r.Owner!.Name, r.Name, r.Description, r.IsPrivate, r.IsArchived, r.ForkOfId != null, r.StarCount, r.ForkCount, r.OpenIssueCount,
                r.Size, r.UpdateDate, r.LastPushDate, r.OpenPullCount, r.IsEmpty, r.DefaultBranch))
            .ToListAsync(ct);
        return new RepoList(items, total, matching);
    }

    /// <summary>Repositories for the search of the header bar: the first few whose name has the text.</summary>
    public static async Task<List<RepoRow>> SuggestAsync(GitContext c, Actor actor, string text, int max, CancellationToken ct = default)
    {
        var pattern = Owners.Like(text);
        return await Permissions.Readable(c.Db, actor)
            .Where(r => EF.Functions.ILike(r.Owner!.Name + "/" + r.Name, pattern) || EF.Functions.ILike(r.Description ?? string.Empty, pattern))
            .OrderByDescending(r => r.StarCount).ThenByDescending(r => r.LastPushDate ?? r.UpdateDate).Take(max)
            .Select(r => new RepoRow(r.Id, r.Owner!.Name, r.Name, r.Description, r.IsPrivate, r.IsArchived, r.ForkOfId != null, r.StarCount, r.ForkCount, r.OpenIssueCount,
                r.Size, r.UpdateDate, r.LastPushDate, r.OpenPullCount, r.IsEmpty, r.DefaultBranch))
            .ToListAsync(ct);
    }

    /// <summary>Creates a repository (and its files on disk). Answers it, or the messages by field.</summary>
    public static async Task<(RepoView? Created, List<FieldError> Errors)> CreateAsync(GitContext c, Actor actor, RepoInput input, CancellationToken ct = default)
    {
        var errors = new List<FieldError>();
        var owners = await Permissions.RepositoryOwnersAsync(c.Db, actor, ct);
        var owner = owners.FirstOrDefault(o => o.Id == input.OwnerId);
        if (owner is null)
        {
            errors.Add(new FieldError(nameof(RepoInput.OwnerId), Text.T("Repos.Owner.Invalid")));
            return (null, errors);
        }

        var name = (input.Name ?? string.Empty).Trim();
        if (await CheckNameAsync(c.Db, owner.Id, name, null, ct) is { } nameError)
        {
            errors.Add(new FieldError(nameof(RepoInput.Name), nameError));
        }

        var branch = string.IsNullOrWhiteSpace(input.DefaultBranch) ? "main" : input.DefaultBranch.Trim();
        if (!GitNames.IsRefName(branch))
        {
            errors.Add(new FieldError(nameof(RepoInput.DefaultBranch), Text.T("Repos.Branch.Invalid")));
        }

        var importUrl = (input.ImportUrl ?? string.Empty).Trim();
        var importing = importUrl.Length > 0;
        if (importing && await CheckImportUrlAsync(c.Db, importUrl, ct) is { } urlError)
        {
            errors.Add(new FieldError(nameof(RepoInput.ImportUrl), urlError));
        }

        if (input.Description?.Length > 1000)
        {
            errors.Add(new FieldError(nameof(RepoInput.Description), Text.T("Common.TooLong", 1000)));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var incoming = c.Store.NewIncoming();
        try
        {
            if (importing)
            {
                var result = await GitWriter.ImportAsync(importUrl, incoming, input.ImportUsername, input.ImportPassword, ct);
                if (!result.Ok)
                {
                    errors.Add(new FieldError(nameof(RepoInput.ImportUrl), Text.T("Repos.Import.Failed", ImportMessage(result.Error))));
                    return (null, errors);
                }

                branch = await GitReader.HeadBranchAsync(incoming, ct) is { } head && (await GitReader.RefNamesAsync(incoming, ct)).Branches.Contains(head)
                    ? head
                    : (await GitReader.BranchesAsync(incoming, ct)).FirstOrDefault()?.Name ?? branch;
            }
            else
            {
                await GitWriter.InitAsync(incoming, branch, ct);
                var files = new List<FileChange>();
                if (input.InitReadme)
                {
                    var readme = $"# {name}\n" + (string.IsNullOrWhiteSpace(input.Description) ? string.Empty : $"\n{input.Description.Trim()}\n");
                    files.Add(new FileChange("README.md", Encoding.UTF8.GetBytes(readme)));
                }

                if (Gitignores.TryGetValue(input.Gitignore ?? string.Empty, out var ignore))
                {
                    files.Add(new FileChange(".gitignore", Encoding.UTF8.GetBytes(ignore)));
                }

                if (files.Count > 0)
                {
                    await GitWriter.CommitFilesAsync(incoming, branch, null, files, "Initial commit", Signature(actor), ct);
                }
            }

            await GitWriter.SetHeadAsync(incoming, branch, ct);
            var repo = new Repository
            {
                OwnerId = owner.Id,
                Name = name,
                LowerName = name.ToLowerInvariant(),
                Description = Clean(input.Description, 1000),
                IsPrivate = input.IsPrivate,
                DefaultBranch = branch,
                IsEmpty = !await GitReader.HasCommitsAsync(incoming, ct),
                Size = GitReader.SizeOnDisk(incoming),
                CreateUserId = actor.UserId,
            };
            repo.LastPushDate = repo.IsEmpty ? null : DateTime.UtcNow;
            c.Db.Repositories.Add(repo);
            await c.Db.SaveChangesAsync(ct);
            c.Store.Adopt(incoming, repo.Id);
            await ActivityLog.AddAsync(c.Db, actor, importing ? "import" : "create", repo.Id, $"{owner.Name}/{name}", importing ? RedactUrl(importUrl) : null, $"/{owner.Name}/{name}", ct);
            return (View(repo, owner, null, AccessLevel.Admin), []);
        }
        finally
        {
            if (Directory.Exists(incoming))
            {
                GitWriter.Remove(incoming);
            }
        }
    }

    /// <summary>Forks a repository the actor may read into an owner where they may create repositories (a copy of its branches and tags, linked to the original).</summary>
    public static async Task<(RepoView? Created, List<FieldError> Errors)> ForkAsync(GitContext c, Actor actor, long sourceId, long ownerId, string name, CancellationToken ct = default)
    {
        var source = await GetAsync(c, actor, sourceId, ct);
        if (source is null || source.IsEmpty)
        {
            return (null, [new FieldError(string.Empty, Text.T("Repos.Fork.Empty"))]);
        }

        var owner = (await Permissions.RepositoryOwnersAsync(c.Db, actor, ct)).FirstOrDefault(o => o.Id == ownerId);
        if (owner is null)
        {
            return (null, [new FieldError("OwnerId", Text.T("Repos.Owner.Invalid"))]);
        }

        name = (name ?? string.Empty).Trim();
        if (await CheckNameAsync(c.Db, owner.Id, name, null, ct) is { } error)
        {
            return (null, [new FieldError("Name", error)]);
        }

        var incoming = c.Store.NewIncoming();
        try
        {
            await GitWriter.CloneLocalAsync(c.PathOf(source.Id), incoming, ct);
            await GitWriter.SetHeadAsync(incoming, source.DefaultBranch, ct);
            var repo = new Repository
            {
                OwnerId = owner.Id,
                Name = name,
                LowerName = name.ToLowerInvariant(),
                Description = source.Description,
                Website = source.Website,
                IsPrivate = source.IsPrivate,
                DefaultBranch = source.DefaultBranch,
                IsEmpty = false,
                ForkOfId = source.Id,
                HasIssues = false,
                Size = GitReader.SizeOnDisk(incoming),
                LastPushDate = DateTime.UtcNow,
                CreateUserId = actor.UserId,
            };
            c.Db.Repositories.Add(repo);
            await c.Db.SaveChangesAsync(ct);
            c.Store.Adopt(incoming, repo.Id);
            await c.Db.Repositories.Where(r => r.Id == source.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ForkCount, r => r.ForkCount + 1), ct);
            await ActivityLog.AddAsync(c.Db, actor, "fork", repo.Id, $"{owner.Name}/{name}", source.FullName, $"/{owner.Name}/{name}", ct);
            return (View(repo, owner, source.FullName, AccessLevel.Admin), []);
        }
        finally
        {
            if (Directory.Exists(incoming))
            {
                GitWriter.Remove(incoming);
            }
        }
    }

    /// <summary>The settings of a repository (administrators of it). Answers the errors by field; <c>Denied</c> when the actor may not.</summary>
    public static async Task<(List<FieldError> Errors, bool Denied)> UpdateAsync(GitContext c, Actor actor, long id, RepoSettingsInput input, CancellationToken ct = default)
    {
        var view = await GetAsync(c, actor, id, ct);
        if (view is null || !view.CanAdmin)
        {
            return ([], true);
        }

        var repo = await c.Db.Repositories.FirstAsync(r => r.Id == id, ct);
        var errors = new List<FieldError>();
        var name = (input.Name ?? string.Empty).Trim();
        if (await CheckNameAsync(c.Db, repo.OwnerId, name, repo.Id, ct) is { } nameError)
        {
            errors.Add(new FieldError(nameof(RepoSettingsInput.Name), nameError));
        }

        var branch = (input.DefaultBranch ?? string.Empty).Trim();
        if (!repo.IsEmpty && branch != repo.DefaultBranch)
        {
            var branches = (await GitReader.RefNamesAsync(c.PathOf(repo.Id), ct)).Branches;
            if (!branches.Contains(branch, StringComparer.Ordinal))
            {
                errors.Add(new FieldError(nameof(RepoSettingsInput.DefaultBranch), Text.T("Repos.Branch.Unknown")));
            }
        }
        else if (repo.IsEmpty && !GitNames.IsRefName(branch))
        {
            errors.Add(new FieldError(nameof(RepoSettingsInput.DefaultBranch), Text.T("Repos.Branch.Invalid")));
        }

        var website = (input.Website ?? string.Empty).Trim();
        if (website.Length > 0 && !(Uri.TryCreate(website, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
        {
            errors.Add(new FieldError(nameof(RepoSettingsInput.Website), Text.T("Common.Url.Invalid")));
        }

        if (errors.Count > 0)
        {
            return (errors, false);
        }

        var renamed = repo.Name != name;
        var old = repo.Name;
        repo.Name = name;
        repo.LowerName = name.ToLowerInvariant();
        repo.Description = Clean(input.Description, 1000);
        repo.Website = website.Length == 0 ? null : website;
        repo.IsPrivate = input.IsPrivate;
        repo.IsArchived = input.IsArchived;
        repo.HasIssues = input.HasIssues;
        repo.HasPullRequests = input.HasPullRequests;
        if (branch != repo.DefaultBranch && branch.Length > 0)
        {
            repo.DefaultBranch = branch;
            await GitWriter.SetHeadAsync(c.PathOf(repo.Id), branch, ct);
        }

        await c.Db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(c.Db, actor, renamed ? "rename" : "settings", repo.Id, $"{view.OwnerName}/{name}", renamed ? old : null, $"/{view.OwnerName}/{name}", ct);
        return ([], false);
    }

    /// <summary>Deletes a repository with its files, issues and pull requests (administrators of it). False when the actor may not.</summary>
    public static async Task<bool> DeleteAsync(GitContext c, Actor actor, long id, CancellationToken ct = default)
    {
        var view = await GetAsync(c, actor, id, ct);
        if (view is null || !view.CanAdmin)
        {
            return false;
        }

        await RemoveAsync(c, id, ct);
        await ActivityLog.AddAsync(c.Db, actor, "delete", null, view.FullName, null, null, ct);
        return true;
    }

    /// <summary>Removes a repository for good, without asking (its owner goes, or its administrator deleted it).</summary>
    internal static async Task RemoveAsync(GitContext c, long id, CancellationToken ct)
    {
        var repo = await c.Db.Repositories.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (repo is null)
        {
            return;
        }

        if (repo.ForkOfId is { } parent)
        {
            await c.Db.Repositories.Where(r => r.Id == parent && r.ForkCount > 0).ExecuteUpdateAsync(s => s.SetProperty(r => r.ForkCount, r => r.ForkCount - 1), ct);
        }

        // pull requests of other repositories whose head is here are closed: their head is gone
        var heads = await c.Db.PullRequests.Where(p => p.HeadRepositoryId == id && p.Issue!.RepositoryId != id && !p.Issue.IsClosed)
            .Select(p => new { p.IssueId, p.Issue!.RepositoryId }).ToListAsync(ct);
        foreach (var head in heads)
        {
            await c.Db.Issues.Where(i => i.Id == head.IssueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsClosed, true).SetProperty(i => i.ClosedDate, DateTime.UtcNow), ct);
        }

        foreach (var baseId in heads.Select(h => h.RepositoryId).Distinct())
        {
            await IssueCounters.RefreshAsync(c.Db, baseId, ct);
        }
        await c.Db.Repositories.Where(r => r.ForkOfId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ForkOfId, (long?)null), ct);
        await c.Db.Activities.Where(a => a.RepositoryId == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.RepositoryId, (long?)null).SetProperty(a => a.Url, (string?)null), ct);
        c.Db.Repositories.Remove(repo);
        await c.Db.SaveChangesAsync(ct);
        await c.Db.Issues.IgnoreQueryFilters().Where(i => i.RepositoryId == id).ExecuteDeleteAsync(ct);
        await c.Db.Labels.Where(l => l.RepositoryId == id).ExecuteDeleteAsync(ct);
        await c.Db.Collaborators.Where(x => x.RepositoryId == id).ExecuteDeleteAsync(ct);
        await c.Db.Stars.Where(s => s.RepositoryId == id).ExecuteDeleteAsync(ct);
        await c.Db.Webhooks.Where(h => h.RepositoryId == id).ExecuteDeleteAsync(ct);
        GitWriter.Remove(c.PathOf(id));
    }

    /// <summary>Stars or unstars a repository the actor may read.</summary>
    public static async Task<bool> StarAsync(GitContext c, Actor actor, long id, bool on, CancellationToken ct = default)
    {
        if (actor.UserId is not { } userId || await GetAsync(c, actor, id, ct) is null)
        {
            return false;
        }

        var has = await c.Db.Stars.AnyAsync(s => s.RepositoryId == id && s.UserId == userId, ct);
        if (on && !has)
        {
            c.Db.Stars.Add(new Star { RepositoryId = id, UserId = userId });
            try
            {
                await c.Db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // starred twice at the same moment
            }
        }
        else if (!on && has)
        {
            await c.Db.Stars.Where(s => s.RepositoryId == id && s.UserId == userId).ExecuteDeleteAsync(ct);
        }

        var count = await c.Db.Stars.CountAsync(s => s.RepositoryId == id, ct);
        await c.Db.Repositories.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.StarCount, count), ct);
        return true;
    }

    public static async Task<bool> IsStarredAsync(GitContext c, Actor actor, long id, CancellationToken ct = default)
        => actor.UserId is { } userId && await c.Db.Stars.AnyAsync(s => s.RepositoryId == id && s.UserId == userId, ct);

    /// <summary>The message for a name a repository cannot have in this owner, or null.</summary>
    public static async Task<string?> CheckNameAsync(AppDbContext db, long ownerId, string name, long? exceptId, CancellationToken ct)
    {
        if (!GitNames.IsRepositoryName(name))
        {
            return Text.T("Repos.Name.Invalid");
        }

        var lower = name.ToLowerInvariant();
        return await db.Repositories.AnyAsync(r => r.OwnerId == ownerId && r.LowerName == lower && r.Id != exceptId, ct) ? Text.T("Repos.Name.Taken") : null;
    }

    /// <summary>
    /// The message for an address an import may not read, or null: http or https only, no user in the address (the fields take it), and, unless the installation
    /// allows it, no address of the local network (so nobody makes MatGit read the services next to it).
    /// </summary>
    public static async Task<string?> CheckImportUrlAsync(AppDbContext db, string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            return Text.T("Repos.Import.Url");
        }

        if (uri.UserInfo.Length > 0)
        {
            return Text.T("Repos.Import.UserInfo");
        }

        if ((await SettingsStore.LoadAsync(db, ct)).ImportFromLocalNetwork)
        {
            return null;
        }

        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) ? [ip] : await Dns.GetHostAddressesAsync(uri.DnsSafeHost, ct);
        }
        catch (SocketException)
        {
            return Text.T("Repos.Import.Host");
        }

        return addresses.Length == 0 || addresses.Any(IsLocal) ? Text.T("Repos.Import.Local") : null;
    }

    /// <summary>Is an address one of the own machine or the local network (loopback, private, link-local, unique local)?</summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
                   || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] == 0;
        }

        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
    }

    /// <summary>The author of a commit made in the browser: the person with their address (or one that never receives mail).</summary>
    public static GitSignature Signature(Actor actor)
    {
        var email = string.IsNullOrEmpty(actor.Email) || actor.Email.EndsWith("." + ExternalSignIn.PlaceholderDomain, StringComparison.Ordinal)
                    || actor.Email.EndsWith("@" + ExternalSignIn.PlaceholderDomain, StringComparison.Ordinal)
            ? $"{actor.Name}@users.noreply.matgit"
            : actor.Email;
        return new GitSignature(string.IsNullOrWhiteSpace(actor.DisplayName) ? actor.Name : actor.DisplayName!, email, DateTimeOffset.UtcNow);
    }

    private static string ImportMessage(string error)
    {
        var line = error.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l => l.StartsWith("fatal:", StringComparison.Ordinal))
                   ?? error.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        line = line.Replace("fatal:", string.Empty, StringComparison.Ordinal).Trim();
        return line.Length > 200 ? line[..200] : line;
    }

    private static string RedactUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Path) : url;

    internal static string? Clean(string? text, int max)
    {
        var t = (text ?? string.Empty).Trim();
        return t.Length == 0 ? null : t.Length > max ? t[..max] : t;
    }
}
