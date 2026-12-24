using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Services;

/// <summary>What a list of repositories shows of the code of one: its languages, the last commit of the default branch and what the checks of that commit say.</summary>
public sealed record RepoGlance(IReadOnlyList<LanguageShare> Languages, GitCommit? LastCommit, CommitState? State)
{
    public static readonly RepoGlance Empty = new([], null, null);

    public LanguageShare? Language => Languages.Count > 0 ? Languages[0] : null;
}

/// <summary>
/// Reads the glances of the repositories of a page. The rows come from <see cref="Repositories.ListAsync"/>, so the actor may read them. What git says is kept until the
/// next push (the key has the moment of the last one); the checks are asked every time.
/// </summary>
public static class RepoGlances
{
    public static async Task<IReadOnlyDictionary<long, RepoGlance>> LoadAsync(GitContext c, IMemoryCache cache, IEnumerable<RepoRow> rows, CancellationToken ct = default)
    {
        var result = new Dictionary<long, RepoGlance>();
        var list = rows.Where(r => !r.IsEmpty).DistinctBy(r => r.Id).ToList();
        foreach (var part in list.Chunk(4))
        {
            var read = await Task.WhenAll(part.Select(r => ReadAsync(c.PathOf(r.Id), cache, r, ct)));
            for (var i = 0; i < part.Length; i++)
            {
                result[part[i].Id] = read[i];
            }
        }

        foreach (var r in list)
        {
            if (result[r.Id].LastCommit is { } last && (await CommitStatuses.StatesAsync(c.Db, r.Id, [last.Id], ct)).TryGetValue(last.Id, out var state))
            {
                result[r.Id] = result[r.Id] with { State = state };
            }
        }

        return result;
    }

    /// <summary>The languages of a commit (kept: a commit never changes).</summary>
    public static async Task<IReadOnlyList<LanguageShare>> LanguagesAsync(string dir, IMemoryCache cache, long repoId, string commit, CancellationToken ct = default)
    {
        var key = $"languages:{repoId}:{commit}:{Languages.Current}";
        if (!cache.TryGetValue(key, out IReadOnlyList<LanguageShare>? languages) || languages is null)
        {
            languages = LanguageStats.Of(await GitReader.FileSizesAsync(dir, commit, ct), other: Text.T("Languages.Other"));
            cache.Set(key, languages, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(6), Size = 1 });
        }

        return languages;
    }

    private static async Task<RepoGlance> ReadAsync(string dir, IMemoryCache cache, RepoRow row, CancellationToken ct)
    {
        var key = $"glance:{row.Id}:{row.DefaultBranch}:{row.LastPush?.Ticks ?? 0}";
        if (!cache.TryGetValue(key, out GitCommit? commit))
        {
            commit = (await GitReader.LogAsync(dir, "refs/heads/" + row.DefaultBranch, null, 0, 1, ct)).FirstOrDefault();
            cache.Set(key, commit, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(6), Size = 1 });
        }

        return commit is null ? RepoGlance.Empty : new RepoGlance(await LanguagesAsync(dir, cache, row.Id, commit.Id, ct), commit, null);
    }
}
