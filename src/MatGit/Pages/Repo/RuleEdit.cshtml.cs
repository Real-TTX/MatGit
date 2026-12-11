using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// A branch rule, new or changed (administrators of the repository): the pattern of the branches, what a push may not do, the checks a pull request needs; Save, Back,
/// Delete at the end. The names of the checks reported lately stand under the field, so they can be copied exactly.
/// </summary>
public sealed class RuleEditModel : RepoPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Pattern { get; set; } = string.Empty;

    [BindProperty] public bool BlockForcePush { get; set; } = true;

    [BindProperty] public bool BlockDeletion { get; set; } = true;

    [BindProperty] public bool RequirePullRequest { get; set; }

    [BindProperty] public string RequiredChecks { get; set; } = string.Empty;

    public override string Tab => "settings";

    public bool IsNew => Id is null;

    public BranchRuleView? Existing { get; private set; }

    public List<string> RecentChecks { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.CanAdmin)
        {
            return NotFound();
        }

        if (Id is { } id)
        {
            Existing = await BranchRules.GetAsync(Git, Repo, id, HttpContext.RequestAborted);
            if (Existing is null)
            {
                return NotFound();
            }

            if (HttpMethods.IsGet(Request.Method))
            {
                Pattern = Existing.Pattern;
                BlockForcePush = Existing.BlockForcePush;
                BlockDeletion = Existing.BlockDeletion;
                RequirePullRequest = Existing.RequirePullRequest;
                RequiredChecks = string.Join('\n', Existing.RequiredChecks);
            }
        }
        else if (HttpMethods.IsGet(Request.Method))
        {
            // a first rule is usually for the default branch
            Pattern = Repo.DefaultBranch;
        }

        RecentChecks = await CommitStatuses.RecentContextsAsync(Git.Db, Repo.Id, 12, HttpContext.RequestAborted);
        return null;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var input = new BranchRuleInput(Pattern, BlockForcePush, BlockDeletion, RequirePullRequest, RequiredChecks);
        var (saved, errors) = await BranchRules.SaveAsync(Git, Actor, Repo, Id, input, HttpContext.RequestAborted);
        if (saved is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T(IsNew ? "Common.CreatedNamed" : "Common.SavedNamed", Pattern.Trim()));
        return LocalRedirect($"{Repo.Url}/settings/branches");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is not { } id || !await BranchRules.DeleteAsync(Git, Actor, Repo, id, HttpContext.RequestAborted))
        {
            return NotFound();
        }

        Flash(Text.T("Common.DeletedNamed", Existing?.Pattern ?? string.Empty));
        return LocalRedirect($"{Repo.Url}/settings/branches");
    }
}
