using MatGit.Localization;
using MatGit.Services;
using MatGit.Services.Git;
using MatGit.Services.Mail;
using MatPlatform;
using Microsoft.AspNetCore.Mvc;

namespace MatGit.Pages.Admin;

/// <summary>
/// The settings of the installation in two tabs: General (registration, only after sign-in, organizations, public address) and Repositories (the default branch of
/// new ones, imports from the local network, the SSH port of the clone addresses, the housekeeping). Beside it what is in the installation. The same values as the
/// platform API; an address <c>MAT_PUBLIC_URL</c> sets and a port <c>Ssh:PublicPort</c> sets are shown read-only.
/// </summary>
public sealed class SystemModel(MailService mail, MatPlatformSettings platform, RepositoryStore store, SshServer ssh) : AppPageModel
{
    public static readonly string[] Tabs = ["general", "repositories"];

    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = "general";

    [BindProperty] public bool RegistrationOpen { get; set; }

    [BindProperty] public bool RequireSignIn { get; set; }

    [BindProperty] public bool UsersCreateOrganizations { get; set; }

    [BindProperty] public string PublicUrl { get; set; } = string.Empty;

    [BindProperty] public string DefaultBranch { get; set; } = "main";

    [BindProperty] public bool ImportFromLocalNetwork { get; set; }

    /// <summary>The hosts of the local network webhooks may post to, one per line.</summary>
    [BindProperty] public string WebhookHosts { get; set; } = string.Empty;

    /// <summary>The port of SSH in the clone addresses; empty: the one sshd listens on.</summary>
    [BindProperty] public string SshPort { get; set; } = string.Empty;

    /// <summary>The SSH server of the app: whether it runs, and on which port.</summary>
    public SshServer Ssh => ssh;

    public bool PublicUrlFixed { get; private set; }

    /// <summary>Is the SSH port set by the configuration (<c>Ssh:PublicPort</c>)? Then the field is read-only.</summary>
    public bool SshPortFixed { get; private set; }

    public InstanceSnapshot Counts { get; private set; } = null!;

    public SystemSettings Settings { get; private set; } = null!;

    public string Database { get; private set; } = string.Empty;

    public string StorePath => store.Root;

    public long FreeBytes { get; private set; }

    public string? GitVersion { get; private set; }

    /// <summary>Where the mail goes (MatSMTP), or null when the installation sends none.</summary>
    public string? MailText => mail.Describe(Languages.Current);

    public async Task OnGetAsync()
    {
        Tab = Tabs.Contains(Tab) ? Tab : "general";
        await LoadAsync();
        var s = Settings;
        RegistrationOpen = s.RegistrationOpen;
        RequireSignIn = s.RequireSignIn;
        UsersCreateOrganizations = s.UsersCreateOrganizations;
        PublicUrl = s.PublicUrl ?? string.Empty;
        DefaultBranch = s.DefaultBranch;
        ImportFromLocalNetwork = s.ImportFromLocalNetwork;
        WebhookHosts = s.WebhookHosts ?? string.Empty;
        SshPort = s.SshPort?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Tab = Tabs.Contains(Tab) ? Tab : "general";

        // each tab sends its own fields; the others stay as they are
        var change = Tab == "repositories"
            ? new SettingsChange(DefaultBranch: DefaultBranch, ImportFromLocalNetwork: ImportFromLocalNetwork, SshPort: PortOf(SshPort), WebhookHosts: WebhookHosts ?? string.Empty)
            : new SettingsChange(RegistrationOpen: RegistrationOpen, PublicUrl: PublicUrl, RequireSignIn: RequireSignIn, UsersCreateOrganizations: UsersCreateOrganizations);
        if (await Instance.SaveSettingsAsync(Db, platform, ssh.FixedPublicPort, Actor, change, HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError(problem.Field, problem.Message);
            await LoadAsync();
            return Page();
        }

        Flash(Text.T("Common.Saved"));
        return LocalRedirect("/Admin/System?tab=" + Tab);
    }

    public async Task<IActionResult> OnPostCleanUpAsync()
    {
        var result = await Instance.CleanUpAsync(Git, HttpContext.RequestAborted);
        Flash(Text.T("System.CleanedUp", result.Sessions, result.Repositories));
        return LocalRedirect("/Admin/System?tab=repositories");
    }

    /// <summary>Empty is 0 (the port sshd listens on), a number is itself, anything else -1 (refused by the business layer).</summary>
    private static int PortOf(string text)
        => string.IsNullOrWhiteSpace(text) ? 0
            : int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) && port > 0 ? port : -1;

    private async Task LoadAsync()
    {
        Counts = await Instance.SnapshotAsync(Db, HttpContext.RequestAborted);
        Settings = await Instance.SettingsAsync(Db, platform, ssh.FixedPublicPort, HttpContext.RequestAborted);
        Database = Instance.DatabaseName(Db);
        FreeBytes = store.FreeSpace();
        GitVersion = await Instance.GitVersionAsync(HttpContext.RequestAborted);
        PublicUrlFixed = Settings.PublicUrlFixed;
        if (PublicUrlFixed)
        {
            PublicUrl = Settings.PublicUrl ?? string.Empty;
        }

        // a disabled field sends nothing: after a refused save it shows the port in force again
        SshPortFixed = Settings.SshPortFixed;
        if (SshPortFixed)
        {
            SshPort = Settings.SshPort?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }
}
