using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using MatPlatform;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services;

/// <summary>The numbers of the installation (the platform tiles, the admin page System). Only how many and how large, never what is in a repository.</summary>
public sealed record InstanceSnapshot(int Users, int Admins, int Organizations, int Repositories, int PrivateRepositories, int OpenIssues, int OpenPulls, long StoredBytes,
    int Tokens, DateTime? LastPushUtc, DateTime? LastActivityUtc);

/// <summary>
/// The settings of the system (admin page System and the platform contract). <see cref="PublicUrl"/> is the address in force: the value of <c>MAT_PUBLIC_URL</c>
/// while it is set (then <see cref="PublicUrlFixed"/>), else the stored one. <see cref="SshPort"/> likewise: the value of <c>Ssh:PublicPort</c> while it is set (then
/// <see cref="SshPortFixed"/>), else the stored one; null = the port sshd listens on.
/// </summary>
public sealed record SystemSettings(bool RegistrationOpen, string? PublicUrl, bool PublicUrlFixed, bool RequireSignIn, bool UsersCreateOrganizations, string DefaultBranch,
    bool ImportFromLocalNetwork, DateTime? LastMaintenance, int? SshPort = null, bool SshPortFixed = false, string? WebhookHosts = null);

/// <summary>What the housekeeping did.</summary>
public sealed record CleanUpResult(int Sessions, int Repositories, int Deliveries = 0);

/// <summary>A change of the settings of the system: <c>null</c> leaves a value as it is; <see cref="SshPort"/> 0 clears it (the port sshd listens on again).</summary>
public sealed record SettingsChange(bool? RegistrationOpen = null, string? PublicUrl = null, bool? RequireSignIn = null, bool? UsersCreateOrganizations = null,
    string? DefaultBranch = null, bool? ImportFromLocalNetwork = null, int? SshPort = null, string? WebhookHosts = null);

/// <summary>
/// The installation as a whole: its numbers, the settings of the system, the state of the database and of the volume, and the housekeeping (ended sessions,
/// <c>git gc --auto</c> of every repository, their sizes). The admin page System, the platform contract and the background housekeeping go through it.
/// A broker such as Mattiverse may set the public address (<c>MAT_PUBLIC_URL</c>) and the SSH port of the clone addresses (<c>Ssh:PublicPort</c>,
/// <see cref="Git.SshServer.FixedPublicPort"/>): then they win and the stored values stay as they are.
/// </summary>
public static class Instance
{
    /// <summary>The public address in force: <c>MAT_PUBLIC_URL</c>, else the stored one; null = the address of the request.</summary>
    public static string? PublicUrlOf(SystemSetting s, MatPlatformSettings platform) => platform.AppPublicUrl ?? NormalizePublicUrl(s.PublicUrl);

    /// <summary>The address of the installation for clone addresses and mails: the public address, else the one of the request.</summary>
    public static async Task<string> BaseUrlAsync(AppDbContext db, HttpContext http)
    {
        var platform = http.RequestServices.GetRequiredService<MatPlatformSettings>();
        var stored = await SettingsStore.LoadAsync(db, http.RequestAborted);
        return PublicUrlOf(stored, platform) ?? RequestUrl(http);
    }

    /// <summary>
    /// The address for work that has no request of a browser (a push over SSH: the helper calls on the loopback address): the public address, else the one an
    /// administrator last opened MatGit at (<see cref="RememberUrlAsync"/>), else the one of the request. Never empty, so the links of webhooks and mails are absolute.
    /// </summary>
    public static async Task<string> BackgroundBaseUrlAsync(AppDbContext db, HttpContext http)
    {
        var platform = http.RequestServices.GetRequiredService<MatPlatformSettings>();
        var stored = await SettingsStore.LoadAsync(db, http.RequestAborted);
        return PublicUrlOf(stored, platform) ?? NormalizePublicUrl(stored.SeenUrl) ?? RequestUrl(http);
    }

    /// <summary>
    /// Remembers the address of a page an administrator opens while no public address is set, for <see cref="BackgroundBaseUrlAsync"/>; written only when it
    /// changes. Only administrators: the <c>Host</c> of anybody else's request must not decide the links everybody's webhooks carry.
    /// </summary>
    public static async Task RememberUrlAsync(AppDbContext db, HttpContext http, bool isAdmin)
    {
        if (!isAdmin || !HttpMethods.IsGet(http.Request.Method))
        {
            return;
        }

        var platform = http.RequestServices.GetRequiredService<MatPlatformSettings>();
        var stored = await SettingsStore.LoadAsync(db, http.RequestAborted);
        var seen = RequestUrl(http);
        if (PublicUrlOf(stored, platform) is not null || stored.SeenUrl == seen || seen.Length > 300 || !IsPublicUrl(seen))
        {
            return;
        }

        stored.SeenUrl = seen;
        await db.SaveChangesAsync(http.RequestAborted);
    }

    private static string RequestUrl(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host.Value}{http.Request.PathBase}".TrimEnd('/');

    public static async Task<bool> CanConnectAsync(AppDbContext db, CancellationToken ct = default)
    {
        try
        {
            return await db.Database.CanConnectAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Can the folder of the repositories be written?</summary>
    public static bool CanWriteFiles(RepositoryStore store)
    {
        try
        {
            var probe = Path.Combine(store.Root, $".probe-{Guid.NewGuid():n}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The version of git the installation runs (the About and System pages), or null when git cannot be started.</summary>
    public static async Task<string?> GitVersionAsync(CancellationToken ct = default)
    {
        try
        {
            var result = await GitCli.RunAsync(null, ["--version"], ct);
            return result.Ok ? result.Output.Trim().Replace("git version ", string.Empty, StringComparison.Ordinal) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or GitException)
        {
            return null;
        }
    }

    public static async Task<InstanceSnapshot> SnapshotAsync(AppDbContext db, CancellationToken ct = default)
        => new(
            Users: await db.Users.CountAsync(u => u.IsActive, ct),
            Admins: await db.Users.CountAsync(u => u.IsActive && u.Role == UserRole.Admin, ct),
            Organizations: await db.Owners.CountAsync(o => o.Kind == OwnerKind.Organization, ct),
            Repositories: await db.Repositories.CountAsync(ct),
            PrivateRepositories: await db.Repositories.CountAsync(r => r.IsPrivate, ct),
            OpenIssues: await db.Issues.CountAsync(i => !i.IsPull && !i.IsClosed, ct),
            OpenPulls: await db.Issues.CountAsync(i => i.IsPull && !i.IsClosed, ct),
            StoredBytes: await db.Repositories.SumAsync(r => (long?)r.Size, ct) ?? 0,
            Tokens: await db.AccessTokens.CountAsync(ct),
            LastPushUtc: await db.Repositories.MaxAsync(r => r.LastPushDate, ct),
            LastActivityUtc: await db.Activities.MaxAsync(a => (DateTime?)a.OccurredDate, ct));

    /// <summary>Where the data is: <c>PostgreSQL host:port/database</c> (for the admin page; never in the platform API).</summary>
    public static string DatabaseName(AppDbContext db)
    {
        var cs = new Npgsql.NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        return $"PostgreSQL {cs.Host}:{cs.Port}/{cs.Database}";
    }

    /// <summary>The settings in force; <paramref name="fixedSshPort"/> is the port of the configuration (<see cref="Git.SshServer.FixedPublicPort"/>), null while it is not set.</summary>
    public static async Task<SystemSettings> SettingsAsync(AppDbContext db, MatPlatformSettings platform, int? fixedSshPort, CancellationToken ct = default)
    {
        var s = await SettingsStore.LoadAsync(db, ct);
        return new SystemSettings(s.RegistrationOpen, PublicUrlOf(s, platform), platform.AppPublicUrl is not null, s.RequireSignIn, s.UsersCreateOrganizations, s.DefaultBranch,
            s.ImportFromLocalNetwork, s.LastMaintenanceDate, fixedSshPort ?? s.SshPort, fixedSshPort is not null, s.WebhookHosts);
    }

    /// <summary>
    /// Saves the settings of the system (administrators, or the platform API); a <c>null</c> leaves a value as it is, an empty address clears it. An address that
    /// <c>MAT_PUBLIC_URL</c> sets, and an SSH port the configuration sets (<paramref name="fixedSshPort"/>), are left as they are. Answers the field and the message of
    /// the first wrong value (nothing is saved then), else <c>null</c>.
    /// </summary>
    public static async Task<(string Field, string Message)?> SaveSettingsAsync(AppDbContext db, MatPlatformSettings platform, int? fixedSshPort, Actor actor,
        SettingsChange change, CancellationToken ct = default)
    {
        if (!actor.IsAdmin)
        {
            return (string.Empty, Text.T("Common.NotAllowed"));
        }

        var publicUrl = platform.AppPublicUrl is null ? change.PublicUrl : null;
        var sshPort = fixedSshPort is null ? change.SshPort : null;
        string? url = null;
        if (publicUrl is not null)
        {
            url = NormalizePublicUrl(publicUrl);
            if (url is not null && !IsPublicUrl(url))
            {
                return ("PublicUrl", Text.T("System.PublicUrl.Invalid"));
            }
        }

        if (change.DefaultBranch is { } branch && !GitNames.IsRefName(branch.Trim()))
        {
            return ("DefaultBranch", Text.T("Repos.Branch.Invalid"));
        }

        if (sshPort is < 0 or > 65535)
        {
            return ("SshPort", Text.T("System.SshPort.Invalid"));
        }

        var hosts = change.WebhookHosts is null ? null : Hooks.Webhooks.ParseHosts(change.WebhookHosts);
        if (hosts is not null && (hosts.Count > Hooks.Webhooks.MaxHosts || hosts.Any(h => !Hooks.Webhooks.IsHost(h))))
        {
            return ("WebhookHosts", Text.T("System.WebhookHosts.Invalid", Hooks.Webhooks.MaxHosts));
        }

        var s = await SettingsStore.LoadAsync(db, ct);
        if (sshPort is { } port)
        {
            s.SshPort = port == 0 ? null : port;
        }

        s.RegistrationOpen = change.RegistrationOpen ?? s.RegistrationOpen;
        if (publicUrl is not null)
        {
            s.PublicUrl = url;
        }

        s.RequireSignIn = change.RequireSignIn ?? s.RequireSignIn;
        s.UsersCreateOrganizations = change.UsersCreateOrganizations ?? s.UsersCreateOrganizations;
        s.DefaultBranch = change.DefaultBranch?.Trim() ?? s.DefaultBranch;
        s.ImportFromLocalNetwork = change.ImportFromLocalNetwork ?? s.ImportFromLocalNetwork;
        if (hosts is not null)
        {
            s.WebhookHosts = hosts.Count == 0 ? null : string.Join('\n', hosts);
        }

        await db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(db, actor, "settings.system", null, null, null, "/Admin/System", ct);
        return null;
    }

    /// <summary>The address without spaces and the last slash; <c>null</c> when empty.</summary>
    public static string? NormalizePublicUrl(string? url)
    {
        var trimmed = (url ?? string.Empty).Trim().TrimEnd('/');
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static bool IsPublicUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>
    /// The housekeeping: ended sessions go, deliveries of webhooks older than 30 days go, git packs every repository when it is time and its size is measured again,
    /// folders of unfinished work go.
    /// </summary>
    public static async Task<CleanUpResult> CleanUpAsync(GitContext c, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var sessions = await c.Db.Sessions.Where(s => s.IsRevoked || s.ExpiresDate < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        var deliveries = await Hooks.Webhooks.CleanUpAsync(c.Db, now, ct);
        var ids = await c.Db.Repositories.Select(r => r.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            var dir = c.PathOf(id);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            await GitWriter.MaintainAsync(dir, ct);
            var size = GitReader.SizeOnDisk(dir);
            await c.Db.Repositories.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Size, size), ct);
        }

        foreach (var stale in Directory.EnumerateDirectories(c.Store.Incoming).Where(d => Directory.GetCreationTimeUtc(d) < now.AddDays(-1)))
        {
            GitWriter.Remove(stale);
        }

        await c.Db.SystemSettings.Where(s => s.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastMaintenanceDate, now), ct);
        return new CleanUpResult(sessions, ids.Count, deliveries);
    }
}
