using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>Files of a ref by their path (<c>/owner/repo/find/&lt;ref&gt;?q=</c>): every word of the search in the path, at most 200.</summary>
public sealed class FindModel : RepoPageModel
{
    [FromRoute(Name = "path")] public string? Address { get; set; }

    public RefPath At { get; private set; } = null!;

    public IReadOnlyList<string> Items { get; private set; } = [];

    public ToolbarModel Toolbar { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        var at = await CodeBrowser.ResolveAsync(Git, Repo, Address, HttpContext.RequestAborted);
        if (at is null)
        {
            return NotFound();
        }

        At = at;
        var search = ListQuery.Text(Request, "q");
        Items = search is null ? [] : await CodeBrowser.FindFilesAsync(Git, Repo, at, search, HttpContext.RequestAborted);
        Toolbar = new ToolbarModel
        {
            Id = "find",
            Action = $"{Repo.Url}/find/{at.RefUrl}",
            Label = Text.T("Code.Files"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Code.Find"),
            Total = Items.Count,
            Matching = Items.Count,
            Noun = Text.T("Code.FilesMany"),
            NounOne = Text.T("Code.FileOne"),
        };
        return Page();
    }
}
