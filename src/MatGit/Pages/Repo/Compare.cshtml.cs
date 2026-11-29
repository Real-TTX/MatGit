using MatGit.Controls;
using MatGit.Localization;
using MatGit.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Repo;

/// <summary>
/// A new pull request (<c>/owner/repo/compare?base=main&amp;head=feature</c>, a fork as <c>owner:branch</c>): choose the two branches, see what the head brings (its
/// commits, its diff, whether it merges cleanly), then give it a title and a text and open it.
/// </summary>
public sealed class CompareModel : RepoPageModel
{
    [BindProperty(SupportsGet = true, Name = "base")] public string BaseBranch { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true, Name = "head")] public string Head { get; set; } = string.Empty;

    [BindProperty] public string Title { get; set; } = string.Empty;

    [BindProperty] public string Body { get; set; } = string.Empty;

    public override string Tab => "pulls";

    public List<Choice> BaseChoices { get; private set; } = [];

    public List<Choice> HeadChoices { get; private set; } = [];

    public CompareView? Result { get; private set; }

    public bool Chosen => BaseBranch.Length > 0 && Head.Length > 0;

    public bool CanOpen => Issues.CanOpen(Repo, Actor) && Repo.HasPullRequests;

    protected override async Task<IActionResult?> LoadAsync()
    {
        if (!Repo.HasPullRequests || Repo.IsEmpty)
        {
            return NotFound();
        }

        var options = await PullRequests.HeadOptionsAsync(Git, Actor, Repo, HttpContext.RequestAborted);
        BaseChoices = options.Where(o => o.SameRepository).Select(o => new Choice(o.Branch, o.Branch, o.Branch == Repo.DefaultBranch ? Text.T("Branches.Default") : null)).ToList();
        HeadChoices = options.Select(o => new Choice(o.Spec, o.Label, o.SameRepository ? null : Text.T("Pulls.FromFork"))).ToList();
        if (BaseBranch.Length == 0)
        {
            BaseBranch = Repo.DefaultBranch;
        }

        if (Head.Length > 0 && PullRequests.FindHead(options, Head) is { } head)
        {
            Result = await PullRequests.CompareAsync(Git, Actor, Repo, BaseBranch, head, HttpContext.RequestAborted);
        }

        return null;
    }

    public void OnGet()
    {
        if (Result is { Commits.Count: > 0 } r)
        {
            Title = r.Commits.Count == 1 ? r.Commits[0].Subject : Humanize(r.Head.Branch);
            Body = r.Commits.Count == 1 ? r.Commits[0].Body : string.Empty;
        }
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!SignedIn)
        {
            return SignInFirst();
        }

        var (number, errors) = await PullRequests.CreateAsync(Git, Actor, Repo, BaseBranch, Head, new IssueInput(Title, Body, string.Empty, []), HttpContext.RequestAborted);
        if (number is null)
        {
            AddErrors(errors);
            return Page();
        }

        Flash(Text.T("Pulls.Created", number));
        return LocalRedirect($"{Repo.Url}/pulls/{number}");
    }

    /// <summary>A title made from a branch name: <c>fix/login-timeout</c> → <c>Fix/login timeout</c>.</summary>
    private static string Humanize(string branch)
    {
        var text = branch.Replace('-', ' ').Replace('_', ' ');
        return text.Length == 0 ? branch : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
