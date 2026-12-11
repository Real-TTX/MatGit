using MatGit.Controls;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// One pull request, in three tabs (<c>?tab=</c>): the conversation (with the merge for people who may write), its commits and its files (the diff). The head is fetched
/// again on every visit while it is open (<see cref="PullRequests.GetAsync"/>).
/// </summary>
public sealed class PullModel : RepoPageModel
{
    [FromRoute(Name = "number")] public int Number { get; set; }

    [BindProperty(SupportsGet = true, Name = "tab")] public string View { get; set; } = "conversation";

    [BindProperty] public string Body { get; set; } = string.Empty;

    [BindProperty] public MergeStyle Style { get; set; } = MergeStyle.Merge;

    [BindProperty] public string Message { get; set; } = string.Empty;

    [BindProperty] public bool DeleteBranch { get; set; }

    public override string Tab => "pulls";

    public PullView Pull { get; private set; } = null!;

    public List<CommentView> Timeline { get; private set; } = [];

    public IReadOnlyList<GitCommit> Commits { get; private set; } = [];

    /// <summary>What the checks of each commit of the tab Commits add up to.</summary>
    public IReadOnlyDictionary<string, CommitState> States { get; private set; } = new Dictionary<string, CommitState>();

    public GitDiff Diff { get; private set; } = GitDiff.Empty;

    public Mergeability? Merge { get; private set; }

    /// <summary>The checks of the head of the pull request (the newest report of each), or null when it has no head.</summary>
    public CombinedStatus? Checks { get; private set; }

    /// <summary>The checks the base branch requires before a merge (its branch rules).</summary>
    public IReadOnlyList<string> Required { get; private set; } = [];

    /// <summary>Does a rule keep the head branch (no deletion)? Then the merge does not offer to delete it.</summary>
    public bool HeadKept { get; private set; }

    public List<Choice> Styles { get; private set; } = [];

    protected override async Task<IActionResult?> LoadAsync()
    {
        var pull = await PullRequests.GetAsync(Git, Actor, Repo, Number, HttpContext.RequestAborted);
        if (pull is null)
        {
            var issue = await Issues.GetAsync(Git, Actor, Repo, Number, HttpContext.RequestAborted);
            return issue is { Issue.IsPull: false } ? LocalRedirect($"{Repo.Url}/issues/{Number}") : NotFound();
        }

        Pull = pull;
        View = View is "commits" or "files" ? View : "conversation";
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Commits = await PullRequests.CommitsAsync(Git, Repo, Pull, ct);
        States = await CommitStatuses.StatesAsync(Git.Db, Repo.Id, Commits.Select(x => x.Id), ct);
        if (View == "files")
        {
            Diff = await PullRequests.DiffAsync(Git, Repo, Pull, ct);
        }
        else if (View == "conversation")
        {
            Timeline = await PullRequests.TimelineAsync(Git, Actor, Repo, Number, ct);
            Checks = Pull.HeadCommit is { } head ? await CommitStatuses.CombinedAsync(Git, Repo, head, ct) : null;
            Required = Pull.IsMerged || Pull.Issue.IsClosed ? [] : (await BranchRules.ForBranchAsync(Git.Db, Repo.Id, Pull.BaseBranch, ct)).RequiredChecks;
            if (Repo.CanWrite && !Pull.IsMerged && !Pull.Issue.IsClosed)
            {
                Merge = await PullRequests.MergeabilityAsync(Git, Repo, Pull, ct);
                HeadKept = (await BranchRules.ForBranchAsync(Git.Db, Pull.HeadRepositoryId, Pull.HeadBranch, ct)).BlockDeletion;
                Styles =
                [
                    new(nameof(MergeStyle.Merge), Text.T("Pulls.Style.Merge"), Text.T("Pulls.Style.Merge.Hint")),
                    new(nameof(MergeStyle.Squash), Text.T("Pulls.Style.Squash"), Text.T("Pulls.Style.Squash.Hint")),
                ];
                if (Merge.FastForward)
                {
                    Styles.Add(new(nameof(MergeStyle.FastForward), Text.T("Pulls.Style.FastForward"), Text.T("Pulls.Style.FastForward.Hint")));
                }
            }
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(bool? close)
    {
        if (!SignedIn)
        {
            return SignInFirst();
        }

        var (ok, error, _) = await Issues.CommentAsync(Git, Actor, Repo, Number, Body, close, HttpContext.RequestAborted);
        if (!ok)
        {
            FlashError(error?.Message ?? Text.T("Common.NotAllowed"));
        }
        else if (close is { } c)
        {
            Flash(Text.T(c ? "Pulls.ClosedDone" : "Issues.Reopened"));
        }

        return LocalRedirect($"{Repo.Url}/pulls/{Number}#comment-body");
    }

    public async Task<IActionResult> OnPostMergeAsync()
    {
        var error = await PullRequests.MergeAsync(Git, Actor, Repo, Number, Style, Message, DeleteBranch, HttpContext.RequestAborted);
        if (error is not null)
        {
            FlashError(error);
        }
        else
        {
            Flash(Text.T("Pulls.MergedDone", Number));
        }

        return LocalRedirect($"{Repo.Url}/pulls/{Number}");
    }

    public string TabUrl(string tab) => tab == "conversation" ? $"{Repo.Url}/pulls/{Number}" : $"{Repo.Url}/pulls/{Number}?tab={tab}";
}
