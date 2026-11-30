using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace MatGit.Services.Git;

/// <summary>The settings of git over SSH (section <c>Ssh</c> of the configuration). The image needs none of them.</summary>
public sealed class SshOptions
{
    /// <summary>Off: no SSH server (the development settings turn it off, so <c>dotnet run</c> and the tests start none unless they ask).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The port sshd listens on (7022 in the image; the compose files publish it).</summary>
    public int Port { get; set; } = 7022;

    public string Daemon { get; set; } = "/usr/sbin/sshd";

    public string Keygen { get; set; } = "ssh-keygen";

    /// <summary>The user of the addresses (<c>ssh://git@host:7022/…</c>): an account of the system with the id the app runs as (the image makes it).</summary>
    public string User { get; set; } = "git";

    /// <summary>The command sshd runs for a key and for git (<c>keys …</c> or <c>serve …</c> follow); empty = this app itself, <c>dotnet MatGit.dll --ssh</c>.</summary>
    public string? Helper { get; set; }

    /// <summary>
    /// The port of the clone addresses, set by a broker such as MatOS (<c>Ssh__PublicPort</c>) that publishes the container's 7022 at another port of the host:
    /// while it is set, it wins over the setting of System, which is fixed then. Empty: the setting, else <see cref="Port"/>. Kept as text, so a value that is no
    /// port is ignored with a warning (<see cref="PublicPortIsInvalid"/>) instead of stopping the start.
    /// </summary>
    public string? PublicPort { get; set; }

    /// <summary>The port of <see cref="PublicPort"/> (1 to 65535), or null when it is empty or no port.</summary>
    public int? FixedPublicPort => PortOf(PublicPort);

    /// <summary>Is <see cref="PublicPort"/> set to something that is no port (logged at the start, then ignored)?</summary>
    public bool PublicPortIsInvalid => !string.IsNullOrWhiteSpace(PublicPort) && FixedPublicPort is null;

    /// <summary>A port from 1 to 65535 written as digits (spaces around it are fine), else null.</summary>
    public static int? PortOf(string? text)
        => int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535
            ? port
            : null;
}

public enum SshState
{
    /// <summary>Not configured, or no sshd on this machine (Windows, <c>dotnet run</c>).</summary>
    Off,
    Starting,
    Running,

    /// <summary>sshd could not start or ended; it is started again.</summary>
    Failed,
}

/// <summary>A key of the server: what a person compares the first time ssh asks whether to trust it.</summary>
public sealed record SshHostKey(string Kind, string Fingerprint);

/// <summary>
/// Git over SSH, with OpenSSH: MatGit starts <c>sshd</c> as a child process under its own user (no root: port 7022, its own host keys in the volume,
/// <c>/data/ssh</c>) and restarts it when it ends. sshd knows no key of its own: for every key a client offers it runs the helper (<c>AuthorizedKeysCommand</c>,
/// <see cref="SshHelper"/>), which asks the app (<see cref="SshEndpoints"/>) and answers the line of <c>authorized_keys</c> with a forced command; that command runs
/// git for the key, and only git (<c>restrict</c>: no shell, no forwarding, no terminal). Passwords are off. The helper finds the app through
/// <c>helper.json</c> (the address of the app and a secret new at every start, readable only by the app's user).
/// </summary>
public sealed partial class SshServer(string sshDir, SshOptions options, IServer server, IHostApplicationLifetime lifetime, ILogger<SshServer> logger) : BackgroundService
{
    public const string HelperFile = "helper.json";

    /// <summary>The folder of the hooks of a push over SSH, in the folder of SSH: the helper's receive-pack takes it as <c>core.hooksPath</c>.</summary>
    public const string HooksFolder = "hooks";

    /// <summary>The variable that names the file <see cref="PostReceive"/> writes to (a file of one push, made by the helper).</summary>
    public const string PushedVariable = "MATGIT_PUSHED";

    /// <summary>
    /// git's <c>post-receive</c> for a push over SSH: the refs this push updated, <c>&lt;old&gt; &lt;new&gt; &lt;ref&gt;</c> per line as git gives them, into the file of
    /// <see cref="PushedVariable"/>; nothing else. git runs it only when it updated a ref.
    /// </summary>
    public const string PostReceive = "#!/bin/sh\n# MatGit (git over SSH): the refs this push updated, for the helper\n"
        + "if [ -n \"$" + PushedVariable + "\" ]; then exec cat > \"$" + PushedVariable + "\"; fi\nexec cat > /dev/null\n";

    private static readonly (string Type, int? Bits)[] HostKeyTypes = [("ed25519", null), ("ecdsa", 256), ("rsa", 3072)];

    private readonly string _secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    private volatile bool _published;

    [GeneratedRegex("^[A-Za-z0-9/._+-]+( [A-Za-z0-9/._+-]+)*$")]
    private static partial Regex SafeCommandRegex();

    [GeneratedRegex("^[a-z_][a-z0-9_-]{0,31}$")]
    private static partial Regex SafeUserRegex();

    [GeneratedRegex(@"^http://(?<host>\[[^\]]+\]|[^:/]+)(:(?<port>\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex AddressRegex();

    public SshState State { get; private set; } = SshState.Off;

    public bool IsRunning => State == SshState.Running;

    /// <summary>The port sshd listens on.</summary>
    public int Port => options.Port;

    /// <summary>The user of the addresses (<c>git</c>).</summary>
    public string User => options.User;

    public IReadOnlyList<SshHostKey> HostKeys { get; private set; } = [];

    /// <summary>The command sshd runs for the helper, before <c>keys</c> or <c>serve</c>.</summary>
    public string Helper { get; } = string.IsNullOrWhiteSpace(options.Helper) ? DefaultHelper() : options.Helper.Trim();

    private string ConfigPath => Path.Combine(sshDir, "sshd_config");

    /// <summary>Is this the secret of this start (the helper sends it)? Never before the helper could know it.</summary>
    public bool IsSecret(string? given)
        => _published && given is { Length: 64 } && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given), Encoding.ASCII.GetBytes(_secret));

    /// <summary>The line of <c>authorized_keys</c> for a key: git through the helper for this key, nothing else.</summary>
    public string AuthorizedLine(long keyId, SshPublicKey key) => $"restrict,command=\"{Helper} serve {sshDir} {keyId}\" {key.Type} {key.Base64}";

    /// <summary>
    /// The clone address over SSH: <c>ssh://git@host:7022/owner/repo.git</c>, or the short form <c>git@host:owner/repo.git</c> on port 22. The host is the one of the
    /// public address.
    /// </summary>
    public static string CloneUrl(string baseUrl, string user, int port, string fullName)
    {
        var host = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : "localhost";
        return port == 22 ? $"{user}@{host}:{fullName}.git" : $"ssh://{user}@{host}:{port}/{fullName}.git";
    }

    /// <summary>The command that tests a key: <c>ssh -T -p 7022 git@host</c> (MatGit greets the person and offers no shell).</summary>
    public static string TestCommand(string baseUrl, string user, int port)
    {
        var host = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.DnsSafeHost.Length > 0 ? uri.DnsSafeHost : "localhost";
        return port == 22 ? $"ssh -T {user}@{host}" : $"ssh -T -p {port} {user}@{host}";
    }

    /// <summary>The port of the clone addresses set by the configuration (<c>Ssh:PublicPort</c>); null while it is not set. While it is set, System cannot change it.</summary>
    public int? FixedPublicPort => options.FixedPublicPort;

    /// <summary>
    /// The port of the clone addresses: the one of the configuration (<see cref="FixedPublicPort"/>, a broker knows where it published SSH), else the one of System
    /// (people reach SSH at another port), else the one sshd listens on.
    /// </summary>
    public async Task<int> PublicPortAsync(Data.AppDbContext db, CancellationToken ct)
        => FixedPublicPort ?? (await SettingsStore.LoadAsync(db, ct)).SshPort ?? Port;

    /// <summary>Where people reach git over SSH (for <see cref="GitContext.Ssh"/>), or null while sshd does not run.</summary>
    public async Task<SshAddress?> AddressAsync(Data.AppDbContext db, CancellationToken ct) => IsRunning ? new SshAddress(User, await PublicPortAsync(db, ct)) : null;

    /// <summary>
    /// The address the helper reaches the app at, from the addresses Kestrel listens on: a loopback one (<c>http://+:7084</c> → <c>http://127.0.0.1:7084</c>), since
    /// the app answers the helper only there; null when there is none.
    /// </summary>
    public static string? InternalUrl(IEnumerable<string> addresses)
    {
        foreach (var address in addresses)
        {
            var match = AddressRegex().Match(address);
            if (!match.Success)
            {
                continue;
            }

            var host = match.Groups["host"].Value.ToLowerInvariant();
            if (host is "+" or "*" or "0.0.0.0" or "[::]" or "localhost" or "127.0.0.1" or "[::1]")
            {
                var port = match.Groups["port"].Success ? match.Groups["port"].Value : "80";
                return $"http://{(host == "[::1]" ? host : "127.0.0.1")}:{port}";
            }
        }

        return null;
    }

    /// <summary>The configuration of sshd, written at every start: only public keys, only the user of the addresses, only the forced command of the helper.</summary>
    public static string Config(string sshDir, int port, string user, string helper)
    {
        var lines = new List<string>
        {
            "# Written by MatGit at every start (SshServer): changes here are lost.",
            $"Port {port}",
        };
        lines.AddRange(HostKeyTypes.Select(k => $"HostKey {sshDir}/ssh_host_{k.Type}_key"));
        lines.AddRange(
        [
            "PidFile none",
            $"AllowUsers {user}",
            "AuthenticationMethods publickey",
            "PubkeyAuthentication yes",
            "PasswordAuthentication no",
            "KbdInteractiveAuthentication no",
            "HostbasedAuthentication no",
            "UsePAM no",
            "PermitRootLogin no",
            "AuthorizedKeysFile none",
            $"AuthorizedKeysCommand {helper} keys {sshDir} %t %k",
            $"AuthorizedKeysCommandUser {user}",
            "DisableForwarding yes",
            "PermitTunnel no",
            "PermitTTY no",
            "PermitUserEnvironment no",
            "PermitUserRC no",
            "AcceptEnv GIT_PROTOCOL",
            "PrintMotd no",
            "PrintLastLog no",
            "UseDNS no",
            "LoginGraceTime 30",
            "ClientAliveInterval 30",
            "ClientAliveCountMax 4",
            "LogLevel INFO",
        ]);
        return string.Join('\n', lines) + "\n";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.PublicPortIsInvalid)
        {
            logger.LogWarning("Ssh:PublicPort is no port from 1 to 65535 ({Value}): it is ignored, the clone addresses take the port of System.", options.PublicPort);
        }

        if (!options.Enabled || OperatingSystem.IsWindows())
        {
            return;
        }

        if (!File.Exists(options.Daemon))
        {
            logger.LogInformation("Git over SSH is off: there is no {Daemon} on this machine.", options.Daemon);
            return;
        }

        if (!SafeCommandRegex().IsMatch(Helper) || !SafeCommandRegex().IsMatch(sshDir) || sshDir.Contains(' ', StringComparison.Ordinal) || !SafeUserRegex().IsMatch(User))
        {
            logger.LogError("Git over SSH is off: the helper ({Helper}), the folder ({Folder}) or the user ({User}) has characters sshd would read otherwise.", Helper, sshDir, User);
            return;
        }

        // the helper reaches the app on its own port: known once Kestrel listens
        if (!await StartedAsync(stoppingToken))
        {
            return;
        }

        var url = InternalUrl(server.Features.Get<IServerAddressesFeature>()?.Addresses ?? []);
        if (url is null)
        {
            logger.LogWarning("Git over SSH is off: the app listens on no address of this machine (loopback) the helper could reach.");
            return;
        }

        State = SshState.Starting;
        try
        {
            System.IO.Directory.CreateDirectory(sshDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await EnsureHostKeysAsync(stoppingToken);
            Publish(url);
            WriteHooks();
            await File.WriteAllTextAsync(ConfigPath, Config(sshDir, Port, User, Helper), stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            State = SshState.Failed;
            logger.LogError(ex, "Git over SSH could not be prepared in {Folder}.", sshDir);
            return;
        }

        var delay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            var began = DateTime.UtcNow;
            await RunDaemonAsync(stoppingToken);
            if (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            State = SshState.Failed;
            delay = DateTime.UtcNow - began > TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            logger.LogWarning("sshd ended; it starts again in {Seconds} s.", delay.TotalSeconds);
            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        State = SshState.Off;
    }

    private async Task<bool> StartedAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var onStart = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        using var onStop = stoppingToken.Register(() => started.TrySetCanceled());
        try
        {
            await started.Task;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The keys of the server, made once (ssh-keygen) and kept in the volume: a client that knows the server keeps trusting it after an update.</summary>
    private async Task EnsureHostKeysAsync(CancellationToken ct)
    {
        var keys = new List<SshHostKey>();
        foreach (var (type, bits) in HostKeyTypes)
        {
            var path = Path.Combine(sshDir, $"ssh_host_{type}_key");
            if (!File.Exists(path))
            {
                var info = new ProcessStartInfo(options.Keygen) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (var arg in new[] { "-q", "-t", type }.Concat(bits is { } b ? ["-b", b.ToString(System.Globalization.CultureInfo.InvariantCulture)] : []).Concat(["-N", string.Empty, "-C", "matgit", "-f", path]))
                {
                    info.ArgumentList.Add(arg);
                }

                using var keygen = Process.Start(info) ?? throw new InvalidOperationException("ssh-keygen could not be started.");
                var error = keygen.StandardError.ReadToEndAsync(ct);
                await keygen.StandardOutput.ReadToEndAsync(ct);
                await keygen.WaitForExitAsync(ct);
                if (keygen.ExitCode != 0)
                {
                    throw new InvalidOperationException($"ssh-keygen -t {type}: {(await error).Trim()}");
                }

                logger.LogInformation("Made the {Type} key of the SSH server.", type);
            }

            var (key, _) = SshKeys.Parse(await File.ReadAllTextAsync(path + ".pub", ct));
            if (key is not null)
            {
                keys.Add(new SshHostKey(key.Kind, key.Fingerprint));
            }
        }

        HostKeys = keys;
    }

    /// <summary>Where the helper finds the app, readable only by the app's user (the user sshd runs everything as).</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private void Publish(string url)
    {
        var path = Path.Combine(sshDir, HelperFile);
        var temp = path + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(new HelperAddress(url, _secret)));
        File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
        _published = true;
    }

    /// <summary>The hook of a push over SSH (<see cref="PostReceive"/>), written at every start: only the app's user reads and runs it.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private void WriteHooks()
    {
        var folder = Path.Combine(sshDir, HooksFolder);
        System.IO.Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(folder, "post-receive");
        var temp = path + ".new";
        File.WriteAllText(temp, PostReceive);
        File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Move(temp, path, overwrite: true);
    }

    private async Task RunDaemonAsync(CancellationToken stoppingToken)
    {
        var info = new ProcessStartInfo(options.Daemon)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-D", "-e", "-f", ConfigPath })
        {
            info.ArgumentList.Add(arg);
        }

        Process? process = null;
        try
        {
            process = Process.Start(info);
            if (process is null)
            {
                return;
            }

            process.StandardInput.Close();

            // the sessions of sshd write into the same pipe (their log), so the pumps are not awaited: they end when the last session does
            _ = PumpAsync(process.StandardOutput);
            _ = PumpAsync(process.StandardError);
            await process.WaitForExitAsync(stoppingToken);
            logger.LogWarning("sshd ended with {Code}.", process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            // the app stops: so does sshd, with its sessions
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogError(ex, "sshd could not be started.");
        }
        finally
        {
            if (process is not null)
            {
                Stop(process);
                process.Dispose();
            }
        }
    }

    private async Task PumpAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.Contains("Server listening on", StringComparison.Ordinal))
                {
                    State = SshState.Running;
                }

                if (line.StartsWith("error:", StringComparison.Ordinal) || line.StartsWith("fatal:", StringComparison.Ordinal))
                {
                    logger.LogWarning("sshd: {Line}", line);
                }
                else
                {
                    logger.LogInformation("sshd: {Line}", line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // the pipe closed
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // it ended meanwhile
        }
    }

    /// <summary>This app as the helper: <c>dotnet MatGit.dll --ssh</c> (the image), or the app host itself (<c>MatGit --ssh</c>).</summary>
    private static string DefaultHelper()
    {
        var host = Environment.ProcessPath ?? "dotnet";
        var dll = typeof(SshServer).Assembly.Location;
        return Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? $"{host} {dll} --ssh" : $"{host} --ssh";
    }
}

/// <summary>What <c>helper.json</c> holds: the address of the app and the secret of this start.</summary>
public sealed record HelperAddress(string Url, string Secret);
