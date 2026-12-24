using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Pages.Repo;

/// <summary>
/// The code of a repository: <c>/owner/repo</c> (the default branch) and <c>/owner/repo/src/&lt;ref&gt;/&lt;path&gt;</c>. A folder shows its entries with their last
/// commits and its README; a file shows its lines (numbered, highlighted), Markdown rendered, a picture, or offers a download. An empty repository shows how to push
/// the first commit. Star and unstar are handled here (signed-in readers).
/// </summary>
public sealed class CodeModel(IMemoryCache cache) : RepoPageModel
{
    [FromRoute(Name = "path")] public string? Address { get; set; }

    /// <summary><c>?plain=1</c>: a Markdown file as its text instead of rendered.</summary>
    [BindProperty(SupportsGet = true)] public bool Plain { get; set; }

    public RefPath? At { get; private set; }

    public FolderView? Folder { get; private set; }

    public FileView? Blob { get; private set; }

    /// <summary>What the checks of the last commit of the folder say (null: none reported).</summary>
    public Data.CommitState? State { get; private set; }

    /// <summary>The languages of the whole repository at this commit (the panel About, only at the root).</summary>
    public IReadOnlyList<LanguageShare> Languages { get; private set; } = [];

    public RefDialogModel? Refs { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (Repo.IsEmpty)
        {
            return Page();
        }

        At = await CodeBrowser.ResolveAsync(Git, Repo, Address, ct);
        if (At is null)
        {
            return NotFound();
        }

        var entry = await CodeBrowser.EntryAsync(Git, Repo, At, ct);
        if (entry is null)
        {
            return NotFound();
        }

        var (branches, tags) = await CodeBrowser.RefNamesAsync(Git, Repo, ct);
        var path = At.Path;
        Refs = new RefDialogModel("ref-code", At, branches, tags, Repo.DefaultBranch,
            r => $"{Repo.Url}/src/{GitNames.UrlPath(r)}" + (path.Length > 0 ? "/" + GitNames.UrlPath(path) : string.Empty));
        if (entry.Kind == GitEntryKind.Folder)
        {
            Folder = await CodeBrowser.FolderAsync(Git, cache, Repo, At, ct);
            if (Folder is null)
            {
                return NotFound();
            }

            if (Folder.LastCommit is { } last && (await CommitStatuses.StatesAsync(Db, Repo.Id, [last.Id], ct)).TryGetValue(last.Id, out var state))
            {
                State = state;
            }

            if (At.Path.Length == 0)
            {
                Languages = await RepoGlances.LanguagesAsync(Git.PathOf(Repo.Id), cache, Repo.Id, At.Commit, ct);
            }
        }
        else
        {
            Blob = await CodeBrowser.FileAsync(Git, Repo, At, entry, ct);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostStarAsync(bool on, string? returnUrl)
    {
        if (!SignedIn)
        {
            return SignInFirst();
        }

        await Repositories.StarAsync(Git, Actor, Repo.Id, on, HttpContext.RequestAborted);
        Flash(Text.T(on ? "Repos.Starred" : "Repos.Unstarred", Repo.FullName));
        return Back(returnUrl, Repo.Url);
    }

    /// <summary>The folders of the path, each with its address (the path above the list).</summary>
    public IEnumerable<(string Name, string Url)> PathParts()
    {
        if (At is null || At.Path.Length == 0)
        {
            yield break;
        }

        var parts = At.Path.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            yield return (parts[i], $"{Repo.Url}/src/{At.RefUrl}/{GitNames.UrlPath(string.Join('/', parts.Take(i + 1)))}");
        }
    }

    public string EntryUrl(GitTreeEntry e) => $"{Repo.Url}/src/{At!.RefUrl}/{GitNames.UrlPath(e.Path)}";

    /// <summary>The address of the raw file at the commit (stable, so a picture can be kept).</summary>
    public string RawUrl => $"{Repo.Url}/raw/{At!.RefUrl}/{At.PathUrl}";

    /// <summary>Files are edited on a branch only (a tag or a commit does not move).</summary>
    public bool CanEditHere => Repo.CanWrite && At?.Kind == RefKind.Branch;
}
