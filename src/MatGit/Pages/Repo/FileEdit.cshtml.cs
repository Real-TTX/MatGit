using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// A file in the browser: <c>/owner/repo/edit/&lt;branch&gt;/&lt;path&gt;</c> changes one (and renames it, or deletes it with the button at the end), and
/// <c>/owner/repo/new/&lt;branch&gt;/&lt;folder&gt;</c> makes one. The commit goes to the branch or to a new branch made from it. People who may write.
/// </summary>
public sealed class FileEditModel : RepoPageModel
{
    [FromRoute(Name = "path")] public string? Address { get; set; }

    [BindProperty] public string FilePath { get; set; } = string.Empty;

    [BindProperty] public string FileText { get; set; } = string.Empty;

    [BindProperty] public string Message { get; set; } = string.Empty;

    [BindProperty] public string NewBranch { get; set; } = string.Empty;

    [BindProperty] public string Target { get; set; } = "branch";

    public bool IsNew { get; private set; }

    public string Branch { get; private set; } = string.Empty;

    public string? OldPath { get; private set; }

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.CanWrite)
        {
            return NotFound();
        }

        IsNew = Request.Path.Value!.Split('/') is { Length: > 3 } parts && parts[3] == "new";
        if (Repo.IsEmpty)
        {
            Branch = Repo.DefaultBranch;
            return null;
        }

        var at = await CodeBrowser.ResolveAsync(Git, Repo, Address, HttpContext.RequestAborted);
        if (at is null || at.Kind != RefKind.Branch)
        {
            return NotFound();
        }

        Branch = at.Ref;

        // a branch that takes changes only through pull requests: the commit goes to a new branch from the start
        if (HttpMethods.IsGet(Request.Method) && (await BranchRules.ForBranchAsync(Git.Db, Repo.Id, Branch, HttpContext.RequestAborted)).RequirePullRequest)
        {
            Target = "new";
        }

        if (IsNew)
        {
            FilePath = at.Path.Length > 0 ? at.Path + "/" : string.Empty;
            return null;
        }

        OldPath = at.Path;
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!IsNew && OldPath is { Length: > 0 } path)
        {
            var at = await CodeBrowser.ResolveAsync(Git, Repo, Address, HttpContext.RequestAborted);
            var text = await CodeBrowser.TextAsync(Git, Repo, at!.Commit, path, HttpContext.RequestAborted);
            if (text is null)
            {
                return NotFound();
            }

            FilePath = path;
            FileText = text;
        }
        else if (!IsNew)
        {
            return NotFound();
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var edit = new FileEdit(Branch, IsNew ? null : OldPath, FilePath, FileText, Message, Target == "new" ? NewBranch : string.Empty);
        var (branch, path, errors) = await FileEditor.SaveAsync(Git, Actor, Repo, edit, HttpContext.RequestAborted);
        if (branch is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T("Files.Saved", GitNames.FileName(path!)));
        if (branch != Branch && Repo.HasPullRequests)
        {
            return LocalRedirect($"{Repo.Url}/compare?base={Uri.EscapeDataString(Branch)}&head={Uri.EscapeDataString(branch)}");
        }

        return LocalRedirect($"{Repo.Url}/src/{GitNames.UrlPath(branch)}/{GitNames.UrlPath(path!)}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (IsNew || string.IsNullOrEmpty(OldPath))
        {
            return NotFound();
        }

        var (branch, error) = await FileEditor.DeleteAsync(Git, Actor, Repo, Branch, OldPath, Message, Target == "new" ? NewBranch : string.Empty, HttpContext.RequestAborted);
        if (branch is null)
        {
            FlashError(error ?? Text.T("Common.NotAllowed"));
            return LocalRedirect(Here);
        }

        Flash(Text.T("Files.Deleted", GitNames.FileName(OldPath)));
        var folder = GitNames.Parent(OldPath);
        return LocalRedirect($"{Repo.Url}/src/{GitNames.UrlPath(branch)}" + (folder.Length > 0 ? "/" + GitNames.UrlPath(folder) : string.Empty));
    }
}
