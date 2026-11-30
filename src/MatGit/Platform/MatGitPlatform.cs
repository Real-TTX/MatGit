using System.Text.Json;
using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using MatPlatform;

namespace MatGit.Platform;

/// <summary>
/// MatGit as an app of the platform contract (MatDesign docs/PLATFORM.md, contract 2) on the shared package MatPlatform (the folder <c>MatPlatform/</c>, a copy):
/// how a consumer such as Mattiverse shows MatGit (<see cref="Describe"/>: tiles, the few settings, buttons), what it consumes (the sign-in through MatIdentity and the
/// mail through MatSMTP, set by their variables), what it adds to a shell (the launcher Git with its quick actions, two widgets for administrators), its values and
/// what its buttons do. The settings are those of the admin page System, kept in the same place (<see cref="Instance"/>).
/// </summary>
public sealed class MatGitPlatform(IServiceScopeFactory scopes, MatPlatformSettings settings, SshServer ssh, ILogger<MatGitPlatform> log)
    : IMatPlatformState, IMatPlatformConfiguration, IMatPlatformActions, IMatPlatformHealth
{
    /// <summary>The id of MatGit in the platform (and the default client id at MatIdentity).</summary>
    public const string AppId = "matgit";

    public const string Accent = Ui.Accent;

    /// <summary>The MatApiDefinition of MatGit (<c>GET /api</c>) without <c>MAT_PUBLIC_URL</c> and <c>Ssh:PublicPort</c>.</summary>
    public static void Describe(MatPlatformBuilder o) => Describe(o, null);

    /// <summary>
    /// The MatApiDefinition of MatGit (<c>GET /api</c>); <c>auth</c> and <c>endpoints</c> are set by MatPlatform. <paramref name="publicUrl"/> is the value of
    /// <c>MAT_PUBLIC_URL</c>: while it is set, the field <c>publicUrl</c> is fixed; <paramref name="sshPort"/> the port of <c>Ssh:PublicPort</c>
    /// (<see cref="SshServer.FixedPublicPort"/>): while it is set, the field <c>sshPort</c> is fixed.
    /// </summary>
    public static void Describe(MatPlatformBuilder o, string? publicUrl, int? sshPort = null)
    {
        var T = o.T;

        o.App(AppId, "MatGit", T("Git-Server: Repositories, Issues, Pull Requests und Organisationen", "Git server: repositories, issues, pull requests and organizations"),
            AppInfo.Version, "/img/logo/matgit-mark.svg", Accent, "/Overview");

        // what MatGit uses from other apps: the sign-in and the mail, set by their variables (MatGit works without both)
        o.Consumes(MatCapabilities.IdentityOidc, optional: true);
        o.Consumes(MatCapabilities.MailSmtp, optional: true);

        // what MatGit adds to the home screen of a shell (Mattiverse)
        o.Launcher("git", "Git", "/img/logo/matgit-mark.svg", "/Overview");
        o.QuickAction("git", T("Neues Repository", "New repository"), "plus", url: "/Repositories/New");
        o.QuickAction("git", T("Entdecken", "Explore"), "compass", url: "/Explore");
        o.QuickAction("git", T("Meine Issues", "My issues"), "list-checks", url: "/Issues");
        o.QuickAction("git", T("Zugriffstokens", "Access tokens"), "key", url: "/Account/Tokens");
        o.Widget(new MatWidget("code", T("Code", "Code"), MatWidgetKinds.Tiles, "medium")
        {
            Items = ["repositories", "openIssues", "openPulls"],
            Icon = "git",
            Url = "/Admin/Repositories",
            Audience = MatAudience.Admin,
        });
        o.Widget(new MatWidget("users", T("Aktive Benutzer", "Active users"), MatWidgetKinds.Stat)
        {
            Items = ["users"],
            Icon = "users",
            Url = "/Admin/Users",
            Audience = MatAudience.Admin,
        });

        o.Page("overview", T("Übersicht", "Overview"), "dashboard",
            MatSection.Tiles("users", "organizations", "repositories", "private", "openIssues", "openPulls", "size", "lastPush", "registration", "lastActivity"),
            MatSection.Actions("openApp", "openExplore", "openUsers", "openConnections", "openActivity", "openSystem", "cleanUp"));
        o.Page("settings", T("Einstellungen", "Settings"), "settings",
            MatSection.Form(T("Allgemein", "General"), "registrationOpen", "requireSignIn", "usersCreateOrganizations", "publicUrl"),
            MatSection.Form(T("Repositories", "Repositories"), "defaultBranch", "importFromLocalNetwork", "sshPort"));

        o.Tile("users", T("Aktive Benutzer", "Active users"), icon: "users");
        o.Tile("organizations", T("Organisationen", "Organizations"), icon: "users");
        o.Tile("repositories", T("Repositories", "Repositories"), icon: "git");
        o.Tile("private", T("Private Repositories", "Private repositories"), icon: "lock");
        o.Tile("openIssues", T("Offene Issues", "Open issues"), icon: "list-checks");
        o.Tile("openPulls", T("Offene Pull Requests", "Open pull requests"), icon: "code");
        o.Tile("size", T("Belegter Speicher", "Space used"), "text", icon: "hard-drive");
        o.Tile("lastPush", T("Letzter Push", "Last push"), "time", icon: "upload");
        o.Tile("registration", T("Registrierung", "Sign-up"), "status", icon: "user");
        o.Tile("lastActivity", T("Letzte Aktivität", "Last activity"), "time", icon: "activity");

        o.Field(new MatField("registrationOpen", T("Registrierung offen", "Open sign-up"), "bool")
        {
            Hint = T("Aus: nur Administratoren legen Konten an.", "Off: only administrators create accounts."),
        });
        o.Field(new MatField("requireSignIn", T("Nur nach Anmeldung sichtbar", "Visible only after sign-in"), "bool")
        {
            Hint = T("An: auch öffentliche Repositories sieht nur, wer angemeldet ist.", "On: public repositories too are only seen by people who signed in."),
        });
        o.Field(new MatField("usersCreateOrganizations", T("Benutzer legen Organisationen an", "Users create organizations"), "bool"));
        var address = new MatField("publicUrl", T("Öffentliche Adresse", "Public address"), "url")
        {
            Max = 300,
            Placeholder = "https://git.example.com",
            Hint = T("Für die Clone-Adressen und die Links in Mails; leer: die Adresse des Aufrufs.", "For the clone addresses and the links in mails; empty: the address of the request."),
        };
        o.Field(publicUrl is null ? address : address with
        {
            Fixed = true,
            Hint = T("Festgelegt durch MAT_PUBLIC_URL (Mattiverse); hier lässt sie sich nicht ändern.", "Set by MAT_PUBLIC_URL (Mattiverse); it cannot be changed here."),
        });
        o.Field(new MatField("defaultBranch", T("Standard-Branch neuer Repositories", "Default branch of new repositories"), "text") { Max = 100 });
        o.Field(new MatField("importFromLocalNetwork", T("Importe und Webhooks im lokalen Netz", "Imports and webhooks in the local network"), "bool")
        {
            Hint = T("An: ein Import darf auch Adressen im lokalen Netz lesen, ein Webhook an sie senden.",
                "On: an import may also read, and a webhook post to, addresses in the local network."),
        });
        var port = new MatField("sshPort", T("SSH-Port in Clone-Adressen", "SSH port in clone addresses"), "number")
        {
            Min = 1,
            Max = 65535,
            Hint = T("Nur wenn SSH von außen unter einem anderen Port erreichbar ist als 7022 (etwa 22); leer: 7022.",
                "Only when people reach SSH at another port than 7022 (such as 22); empty: 7022."),
        };
        o.Field(sshPort is null ? port : port with
        {
            Fixed = true,
            Hint = T("Festgelegt durch Ssh__PublicPort (MatOS: der Port, unter dem es SSH veröffentlicht); hier lässt er sich nicht ändern.",
                "Set by Ssh__PublicPort (MatOS: the port it publishes SSH at); it cannot be changed here."),
        });

        o.LinkAction("openApp", T("Öffnen", "Open"), "external", "/Overview");
        o.LinkAction("openExplore", T("Entdecken", "Explore"), "compass", "/Explore");
        o.LinkAction("openUsers", T("Benutzer", "Users"), "users", "/Admin/Users");
        o.LinkAction("openConnections", T("Verbindungen", "Connections"), "plug", "/Admin/Connections");
        o.LinkAction("openActivity", T("Aktivität", "Activity"), "activity", "/Admin/Activity");
        o.LinkAction("openSystem", T("System", "System"), "settings", "/Admin/System");
        o.PostAction("cleanUp", T("Aufräumen", "Clean up"), "broom",
            T("Beendete Sitzungen entfernen und alle Repositories packen?", "Remove ended sessions and pack every repository?"));

        o.Role("admin", T("Administrator", "Administrator"));
        o.Role("user", T("Benutzer", "User"));
    }

    public async Task<IReadOnlyList<MatHealthCheck>> CheckHealthAsync(MatPlatformCall call, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<RepositoryStore>();
        if (!await Instance.CanConnectAsync(db, ct))
        {
            return [new MatHealthCheck("database", "down", call.T("Die Datenbank ist nicht erreichbar.", "The database cannot be reached."))];
        }

        var checks = new List<MatHealthCheck> { new("database", "ok") };
        checks.Add(Instance.CanWriteFiles(store)
            ? new MatHealthCheck("files", "ok")
            : new MatHealthCheck("files", "down", call.T("Der Datenordner ist nicht beschreibbar.", "The data folder cannot be written.")));
        checks.Add(await Instance.GitVersionAsync(ct) is null
            ? new MatHealthCheck("git", "down", call.T("Das Programm git fehlt.", "The program git is missing."))
            : new MatHealthCheck("git", "ok"));
        var free = store.FreeSpace();
        if (free is >= 0 and < 1024L * 1024 * 1024)
        {
            checks.Add(new MatHealthCheck("space", "degraded", call.T($"Nur noch {Ui.Bytes(free)} frei.", $"Only {Ui.Bytes(free)} left.")));
        }

        // git over SSH: only when it is meant to run (off without sshd); HTTP still works, so it is degraded at most
        var ssh = scope.ServiceProvider.GetRequiredService<SshServer>();
        if (ssh.State == SshState.Failed)
        {
            checks.Add(new MatHealthCheck("ssh", "degraded", call.T("Git über SSH startet nicht (siehe das Log).", "Git over SSH does not start (see the log).")));
        }
        else if (ssh.State == SshState.Running)
        {
            checks.Add(new MatHealthCheck("ssh", "ok"));
        }

        var snapshot = await Instance.SnapshotAsync(db, ct);
        if (await Accounts.AnyUserAsync(db, ct) && snapshot.Admins == 0)
        {
            checks.Add(new MatHealthCheck("administrators", "degraded", call.T("Kein aktiver Administrator.", "No active administrator.")));
        }

        return checks;
    }

    public async Task<IReadOnlyDictionary<string, MatStateValue>> GetStateAsync(MatPlatformCall call, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var s = await Instance.SnapshotAsync(db, ct);
        var st = await Instance.SettingsAsync(db, settings, ssh.FixedPublicPort, ct);
        static MatStateValue Time(DateTime? utc) => new(utc is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null);
        return new Dictionary<string, MatStateValue>
        {
            ["users"] = new(s.Users),
            ["organizations"] = new(s.Organizations),
            ["repositories"] = new(s.Repositories),
            ["private"] = new(s.PrivateRepositories),
            ["openIssues"] = new(s.OpenIssues),
            ["openPulls"] = s.OpenPulls > 0 ? new MatStateValue(s.OpenPulls, "info") : new MatStateValue(s.OpenPulls),
            ["size"] = new(Ui.Bytes(s.StoredBytes)),
            ["lastPush"] = Time(s.LastPushUtc),
            ["registration"] = st.RegistrationOpen
                ? new MatStateValue("info", Text: call.T("Offen", "Open"))
                : new MatStateValue("ok", Text: call.T("Geschlossen", "Closed")),
            ["lastActivity"] = Time(s.LastActivityUtc),
        };
    }

    public async Task<IReadOnlyDictionary<string, object?>> GetConfigurationAsync(MatPlatformCall call, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var st = await Instance.SettingsAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), settings, ssh.FixedPublicPort, ct);
        return new Dictionary<string, object?>
        {
            ["registrationOpen"] = st.RegistrationOpen,
            ["requireSignIn"] = st.RequireSignIn,
            ["usersCreateOrganizations"] = st.UsersCreateOrganizations,
            ["publicUrl"] = st.PublicUrl ?? string.Empty,
            ["defaultBranch"] = st.DefaultBranch,
            ["importFromLocalNetwork"] = st.ImportFromLocalNetwork,
            ["sshPort"] = st.SshPort,
        };
    }

    /// <summary>The values are checked against the definition already (MatPlatform, <c>CheckValues</c>); they are checked once more like on the admin page.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ConfigureAsync(IReadOnlyDictionary<string, JsonElement> values, MatPlatformCall call, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var change = new SettingsChange();
        foreach (var (key, value) in values)
        {
            var isBool = value.ValueKind is JsonValueKind.True or JsonValueKind.False;
            switch (key)
            {
                case "registrationOpen" when isBool:
                    change = change with { RegistrationOpen = value.GetBoolean() };
                    break;
                case "requireSignIn" when isBool:
                    change = change with { RequireSignIn = value.GetBoolean() };
                    break;
                case "usersCreateOrganizations" when isBool:
                    change = change with { UsersCreateOrganizations = value.GetBoolean() };
                    break;
                case "importFromLocalNetwork" when isBool:
                    change = change with { ImportFromLocalNetwork = value.GetBoolean() };
                    break;
                case "publicUrl" when settings.AppPublicUrl is not null:
                    errors[key] = call.T("Festgelegt durch MAT_PUBLIC_URL.", "Set by MAT_PUBLIC_URL.");
                    break;
                case "publicUrl" when value.ValueKind is JsonValueKind.String:
                    change = change with { PublicUrl = value.GetString()! };
                    break;
                case "publicUrl" when value.ValueKind is JsonValueKind.Null:
                    change = change with { PublicUrl = string.Empty };
                    break;
                case "defaultBranch" when value.ValueKind is JsonValueKind.String:
                    change = change with { DefaultBranch = value.GetString()! };
                    break;
                case "sshPort" when ssh.FixedPublicPort is not null:
                    errors[key] = call.T("Festgelegt durch Ssh__PublicPort.", "Set by Ssh__PublicPort.");
                    break;
                case "sshPort" when value.ValueKind is JsonValueKind.Number && value.TryGetInt32(out var port) && port is >= 1 and <= 65535:
                    change = change with { SshPort = port };
                    break;
                case "sshPort" when value.ValueKind is JsonValueKind.Null:
                    change = change with { SshPort = 0 };
                    break;
                default:
                    errors[key] = call.T("Dieser Wert passt nicht.", "This value does not fit.");
                    break;
            }
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await Instance.SaveSettingsAsync(db, settings, ssh.FixedPublicPort, Actor.System(call.Caller), change, ct) is { } error)
        {
            return new Dictionary<string, string> { [error.Field.Length == 0 ? "settings" : char.ToLowerInvariant(error.Field[0]) + error.Field[1..]] = error.Message };
        }

        log.LogInformation("Settings changed through the platform API by {Caller}: {Keys}", call.Caller, string.Join(", ", values.Keys));
        return errors;
    }

    public async Task<MatActionResult?> RunActionAsync(string id, MatPlatformCall call, CancellationToken ct)
    {
        if (id != "cleanUp")
        {
            return null;
        }

        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var c = new GitContext(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<RepositoryStore>());
        var result = await Instance.CleanUpAsync(c, ct);
        log.LogInformation("Clean-up through the platform API by {Caller}: {Sessions} sessions, {Repositories} repositories", call.Caller, result.Sessions, result.Repositories);
        return new MatActionResult(true, call.T($"Aufgeräumt: {result.Sessions} Sitzungen, {result.Repositories} Repositories gepackt.",
            $"Cleaned up: {result.Sessions} sessions, {result.Repositories} repositories packed."));
    }
}
