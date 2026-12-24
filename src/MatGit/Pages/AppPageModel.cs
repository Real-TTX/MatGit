using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using MatGit.Services.Mail;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Pages;

/// <summary>A page that is always open, even when the installation asks everybody to sign in (the start page, the sign-in, the errors, About).</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class AlwaysOpenAttribute : Attribute;

/// <summary>
/// What every page needs: the person (<see cref="Me"/>, as the business layer knows them: <see cref="Actor"/>), the context of the business layer (<see cref="Git"/>),
/// the messages after a redirect. A page that a visitor may read (the folders Explore, Owner and Repo) is closed to visitors here when the installation asks everybody
/// to sign in (System → "Visible only after sign-in").
/// </summary>
public abstract class AppPageModel : PageModel
{
    private GitContext? _git;

    protected CurrentUser Me => HttpContext.RequestServices.GetRequiredService<CurrentUser>();

    /// <summary>The person as the business layer knows them (a visitor is <see cref="Actor.Anonymous"/>).</summary>
    protected Actor Actor => Me.Actor;

    protected AppDbContext Db => HttpContext.RequestServices.GetRequiredService<AppDbContext>();

    /// <summary>The context of the business layer: the database, the repositories, the mail and the public address.</summary>
    protected GitContext Git => _git ?? throw new InvalidOperationException("The page has not started yet.");

    protected long UserId => Me.RequiredId;

    public bool SignedIn => Me.IsAuthenticated;

    /// <summary>The time zone dates are shown in (of the person, else Europe/Berlin).</summary>
    public string Zone => Me.TimeZone;

    public DateOnly Today => Me.Today;

    /// <summary>The public address of the installation (clone addresses).</summary>
    public string BaseUrl => Git.BaseUrl;

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var services = HttpContext.RequestServices;
        _git = new GitContext(Db, services.GetRequiredService<RepositoryStore>(), services.GetRequiredService<MailService>(), await Instance.BaseUrlAsync(Db, HttpContext),
            services.GetRequiredService<WebhookQueue>(), await services.GetRequiredService<SshServer>().AddressAsync(Db, HttpContext.RequestAborted));
        await Instance.RememberUrlAsync(Db, HttpContext, Me.IsAdmin);
        if (!Me.IsAuthenticated && GetType().GetCustomAttributes(typeof(AlwaysOpenAttribute), true).Length == 0
            && context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()
            && (await SettingsStore.LoadAsync(Db, HttpContext.RequestAborted)).RequireSignIn)
        {
            context.Result = LocalRedirect("/Account/Login?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));
            return;
        }

        if (await BeforeAsync() is { } result)
        {
            context.Result = result;
            return;
        }

        await next();
    }

    /// <summary>A list of repositories with what their code shows at a glance (partial <c>_RepoTable</c>).</summary>
    protected async Task<RepoTableModel> RepoTableAsync(IReadOnlyList<RepoRow> rows, bool admin = false)
        => new(rows, await RepoGlances.LoadAsync(Git, HttpContext.RequestServices.GetRequiredService<IMemoryCache>(), rows, HttpContext.RequestAborted), Zone, admin);

    /// <summary>Runs before every handler of the page (after the person and the context are known); a result stops the handler (a 404, a redirect).</summary>
    protected virtual Task<IActionResult?> BeforeAsync() => Task.FromResult<IActionResult?>(null);

    protected void Flash(string message) => TempData["Flash"] = message;

    protected void FlashError(string message) => TempData["FlashError"] = message;

    /// <summary>Back to where the person came from, only to an address of this app.</summary>
    protected IActionResult Back(string? returnUrl, string fallback)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : LocalRedirect(fallback);

    /// <summary>The sign-in, coming back to this page afterwards (an action that needs an account).</summary>
    protected IActionResult SignInFirst() => LocalRedirect("/Account/Login?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));

    /// <summary>The address of this page with its query (the return address of the forms on it).</summary>
    public string Here => Request.Path + Request.QueryString;

    /// <summary>The ids of a picker with several choices (<c>3,7,12</c>).</summary>
    protected static List<long> Ids(string? joined)
        => (joined ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();

    protected void AddErrors(IEnumerable<FieldError> errors)
    {
        foreach (var e in errors)
        {
            ModelState.AddModelError(e.Field, e.Message);
        }
    }
}

/// <summary>
/// The base of every page of a repository (<c>/{owner}/{repo}/…</c>): it finds the repository of the address when the actor may read it (<see cref="Repositories.FindAsync"/>,
/// else 404, exactly like a repository that is not there), sends <c>/owner/repo.git</c> on to <c>/owner/repo</c>, and gives the tabs what they need.
/// </summary>
public abstract class RepoPageModel : AppPageModel
{
    [FromRoute(Name = "owner")] public string OwnerName { get; set; } = string.Empty;

    [FromRoute(Name = "repo")] public string RepoName { get; set; } = string.Empty;

    public RepoView Repo { get; private set; } = null!;

    /// <summary>The tab of the repository the page belongs to (code, issues, pulls, commits, branches, tags, settings).</summary>
    public virtual string Tab => "code";

    /// <summary>The head of the repository: has the person given it a star? Known for every request: a form that comes back with an error shows the head too.</summary>
    public bool Starred { get; private set; }

    public string CloneUrl => $"{BaseUrl.TrimEnd('/')}{Repo.Url}.git";

    /// <summary>The clone address over SSH (<c>ssh://git@host:7022/owner/repo.git</c>), or null while git over SSH does not run.</summary>
    public string? SshCloneUrl => Git.Ssh is null ? null : Git.SshUrlOf(Repo.FullName);

    /// <summary>The clone addresses to copy: HTTPS, and SSH when it runs.</summary>
    public List<(string Label, string Command)> CloneCommands
    {
        get
        {
            var list = new List<(string, string)> { (Localization.Text.T("Code.CloneHttps"), CloneUrl) };
            if (SshCloneUrl is not null)
            {
                list.Add((Localization.Text.T("Code.CloneSsh"), SshCloneUrl));
            }

            return list;
        }
    }

    protected override async Task<IActionResult?> BeforeAsync()
    {
        var found = await Repositories.FindAsync(Git, Actor, OwnerName, RepoName, HttpContext.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        if (RepoName.EndsWith(".git", StringComparison.OrdinalIgnoreCase) || found.OwnerName != OwnerName || found.Name != RepoName)
        {
            var rest = Request.Path.Value!.Split('/', 4) is { Length: 4 } parts ? "/" + parts[3] : string.Empty;
            return LocalRedirect(found.Url + rest + Request.QueryString);
        }

        Repo = found;
        Starred = SignedIn && await Repositories.IsStarredAsync(Git, Actor, found.Id, HttpContext.RequestAborted);
        return await LoadAsync();
    }

    /// <summary>Runs after the repository is known; a result stops the handler.</summary>
    protected virtual Task<IActionResult?> LoadAsync() => Task.FromResult<IActionResult?>(null);
}
