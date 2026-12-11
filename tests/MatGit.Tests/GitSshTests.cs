using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatGit.Tests;

/// <summary>
/// A test of git over SSH: it needs PostgreSQL (<c>MATGIT_TEST_DB</c>) and OpenSSH's server (<c>/usr/sbin/sshd</c>, Linux; the build installs it), and runs as a user
/// that is not root (sshd then runs as that user, like in the image).
/// </summary>
public sealed class SshFactAttribute : FactAttribute
{
    public SshFactAttribute()
    {
        if (TestDatabase.Admin is null)
        {
            Skip = "MATGIT_TEST_DB is not set (a PostgreSQL connection string with the right to create databases).";
        }
        else if (OperatingSystem.IsWindows() || !File.Exists(GitSshTests.Daemon))
        {
            Skip = $"No {GitSshTests.Daemon} (OpenSSH server) on this machine.";
        }
        else if (Environment.UserName == "root")
        {
            Skip = "sshd as root works otherwise (privilege separation): run the tests as another user, like the image runs MatGit.";
        }
    }
}

/// <summary>
/// The tests that start MatGit on a real port (Kestrel) run one after the other: in a container of the .NET images <c>ASPNETCORE_HTTP_PORTS</c> (8080) would make
/// both bind the same port.
/// </summary>
[CollectionDefinition(Name)]
public sealed class KestrelCollection
{
    public const string Name = "Kestrel";
}

/// <summary>
/// Git over SSH end to end: MatGit on a real port with its sshd on another, a key made with ssh-keygen and the real git client: clone and push with a key, a key that
/// only reads, a private repository for nobody else, an unknown key, the greeting instead of a shell, what a push changes in the app.
/// </summary>
[Collection(KestrelCollection.Name)]
public sealed class GitSshTests : IAsyncLifetime
{
    public const string Daemon = "/usr/sbin/sshd";

    private TestDatabase? _database;
    private WebApplicationFactory<Program>? _factory;
    private int _port;
    private readonly string _work = Path.Combine(Path.GetTempPath(), "matgit-ssh-" + Guid.NewGuid().ToString("N")[..12]);

    public async Task InitializeAsync()
    {
        if (new SshFactAttribute().Skip is not null)
        {
            return;
        }

        _database = await TestDatabase.CreateAsync();
        Directory.CreateDirectory(_work);

        // sshd runs the helper as "/bin/sh <script>" (a program of root, as sshd wants it), the script this build of the app
        var script = Path.Combine(_work, "matgit-ssh");
        var dotnet = Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host : "dotnet";
        await File.WriteAllTextAsync(script, $"#!/bin/sh\nexec \"{dotnet}\" \"{AppDll()}\" --ssh \"$@\"\n");

        _port = FreePort();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.UseSetting("ConnectionStrings:Default", _database.ConnectionString);
            web.UseSetting("DataDirectory", _database.Data);
            web.UseSetting("Logging:LogLevel:Default", "Warning");
            web.UseSetting("Ssh:Enabled", "true");
            web.UseSetting("Ssh:Port", _port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            web.UseSetting("Ssh:User", Environment.UserName);
            web.UseSetting("Ssh:Helper", "/bin/sh " + script);
        });
        _factory.UseKestrel(FreePort());
        _factory.StartServer();

        // sshd is up once it says it listens (the host keys are made first)
        var ssh = _factory.Services.GetRequiredService<SshServer>();
        for (var i = 0; i < 300 && !ssh.IsRunning; i++)
        {
            await Task.Delay(100);
        }

        Assert.True(ssh.IsRunning, "sshd did not start: " + ssh.State);
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        GitTestRepo.DeleteFolder(_work);
    }

    [SshFact]
    public async Task Clone_push_with_keys_and_a_private_repository()
    {
        using var scope = _factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = new GitContext(db, scope.ServiceProvider.GetRequiredService<RepositoryStore>());
        var passwords = scope.ServiceProvider.GetRequiredService<PasswordService>();
        var (ada, _) = await Accounts.RegisterAsync(db, passwords, "ada@example.com", "ada", "Ada", "Analytical-Engine-1");
        var (bob, _) = await Accounts.RegisterAsync(db, passwords, "bob@example.com", "bob", "Bob", "Difference-Engine-2");
        var actor = Actor.Of(ada!, "ada");
        var (repo, _) = await Repositories.CreateAsync(c, actor, new RepoInput(ada!.OwnerId, "engine", string.Empty, true, false, string.Empty, "main"));
        var (writeKey, _) = await SshKeys.AddAsync(db, actor, "laptop", await KeyAsync("ada"), TokenScope.Write, CancellationToken.None);
        await SshKeys.AddAsync(db, actor, "ci", await KeyAsync("ada-ci"), TokenScope.Read, CancellationToken.None);
        await SshKeys.AddAsync(db, Actor.Of(bob!, "bob"), "bob", await KeyAsync("bob"), TokenScope.Write, CancellationToken.None);
        await KeyAsync("stranger");
        var url = $"ssh://{Environment.UserName}@127.0.0.1:{_port}/ada/engine.git";

        // a webhook for pushes (nobody listens at its address: what counts is the delivery MatGit writes)
        var settings = await SettingsStore.LoadAsync(db);
        settings.ImportFromLocalNetwork = true;
        await db.SaveChangesAsync();
        var (hook, hookErrors) = await Webhooks.SaveAsync(c, actor, repo!, null, new WebhookInput("http://127.0.0.1:9/hook", string.Empty, false, WebhookEvents.Push, true));
        Assert.True(hook is not null, string.Join(", ", hookErrors.Select(e => e.Message)));

        // the key signs in, but there is no shell: a greeting
        var hello = await RunAsync("ssh", _work, null, [.. SshArgs("ada"), "-T", $"{Environment.UserName}@127.0.0.1"]);
        Assert.Contains("Hi ada!", hello.Error, StringComparison.Ordinal);
        Assert.NotEqual(0, hello.Code);

        // the owner pushes a first commit
        var local = Path.Combine(_work, "local");
        Assert.Equal(0, (await GitAsync(_work, "ada", "init", "-b", "main", local)).Code);
        await File.WriteAllTextAsync(Path.Combine(local, "README.md"), "# Engine\n");
        Assert.Equal(0, (await GitAsync(local, "ada", "add", ".")).Code);
        Assert.Equal(0, (await GitAsync(local, "ada", "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "-m", "First")).Code);
        var push = await GitAsync(local, "ada", "push", url, "main");
        Assert.True(push.Code == 0, push.Error);

        db.ChangeTracker.Clear();
        var row = await db.Repositories.AsNoTracking().FirstAsync(r => r.Id == repo!.Id);
        Assert.False(row.IsEmpty);
        Assert.NotNull(row.LastPushDate);
        Assert.Contains(await db.Activities.AsNoTracking().Where(a => a.RepositoryId == repo!.Id).Select(a => a.Action).ToListAsync(), a => a == "push");
        Assert.NotNull((await SshKeys.GetAsync(db, ada.Id, writeKey!.Id, CancellationToken.None))!.LastUsed);

        // the push fired its webhook once, with absolute links although no public address is set (the address of the helper's call) and the SSH address
        var delivery = Assert.Single(await db.WebhookDeliveries.AsNoTracking().Where(d => d.WebhookId == hook && d.Event == "push").ToListAsync());
        using (var payload = JsonDocument.Parse(delivery.RequestBody))
        {
            Assert.Equal("refs/heads/main", payload.RootElement.GetProperty("ref").GetString());
            var repository = payload.RootElement.GetProperty("repository");
            Assert.Matches(@"^http://127\.0\.0\.1:\d+/ada/engine\.git$", repository.GetProperty("clone_url").GetString());
            Assert.Matches(@"^http://127\.0\.0\.1:\d+/ada/engine$", repository.GetProperty("html_url").GetString());
            Assert.Equal($"ssh://{Environment.UserName}@127.0.0.1:{_port}/ada/engine.git", repository.GetProperty("ssh_url").GetString());
        }

        // while a push is open (here: the client's pre-push hook) somebody else creates a branch; the push reports only what it updated itself
        if (!OperatingSystem.IsWindows())
        {
            var prePush = Path.Combine(local, ".git", "hooks", "pre-push");
            await File.WriteAllTextAsync(prePush, $"#!/bin/sh\nexec git --git-dir='{c.PathOf(repo!.Id)}' update-ref refs/heads/sneaky \"$(git rev-parse HEAD~1)\"\n");
            File.SetUnixFileMode(prePush, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await File.WriteAllTextAsync(Path.Combine(local, "NOTES.md"), "Notes\n");
            Assert.Equal(0, (await GitAsync(local, "ada", "add", ".")).Code);
            Assert.Equal(0, (await GitAsync(local, "ada", "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "-m", "Second")).Code);
            var second = await GitAsync(local, "ada", "push", url, "main");
            Assert.True(second.Code == 0, second.Error);
            File.Delete(prePush);

            Assert.Contains("refs/heads/sneaky", (await GitReader.RefSnapshotAsync(c.PathOf(repo.Id), CancellationToken.None)).Keys);
            var pushes = await db.WebhookDeliveries.AsNoTracking().Where(d => d.WebhookId == hook && d.Event == "push").OrderBy(d => d.Id).ToListAsync();
            Assert.Equal(2, pushes.Count);
            using var payload = JsonDocument.Parse(pushes[1].RequestBody);
            Assert.Equal("refs/heads/main", payload.RootElement.GetProperty("ref").GetString());
        }

        // branch rules hold over SSH as over HTTP: git's pre-receive of the folder of SSH gets them from the app
        Assert.Empty((await BranchRules.SaveAsync(c, actor, (await Repositories.GetAsync(c, actor, repo!.Id))!, null, new BranchRuleInput("main", true, true, false, null))).Errors);
        Assert.Empty((await BranchRules.SaveAsync(c, actor, (await Repositories.GetAsync(c, actor, repo.Id))!, null, new BranchRuleInput("release/*", false, false, true, null))).Errors);
        Assert.Equal(0, (await GitAsync(local, "ada", "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "--allow-empty", "--amend", "-m", "Rewritten")).Code);
        var forced = await GitAsync(local, "ada", "push", "--force", url, "main");
        Assert.NotEqual(0, forced.Code);
        Assert.Contains("main is protected: a force push is not allowed", forced.Error, StringComparison.Ordinal);
        Assert.Equal(0, (await GitAsync(local, "ada", "push", url, "main:release/1")).Code);
        Assert.Equal(0, (await GitAsync(local, "ada", "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "--allow-empty", "-m", "More")).Code);
        var direct = await GitAsync(local, "ada", "push", url, "main:release/1");
        Assert.Contains("release/1 takes changes only through a pull request", direct.Error, StringComparison.Ordinal);
        Assert.Equal(0, (await GitAsync(local, "ada", "push", url, "main:topic")).Code);

        // the key that only reads clones (protocol version 2) and cannot push
        var clone = await GitAsync(_work, "ada-ci", "-c", "protocol.version=2", "clone", url, "copy");
        Assert.True(clone.Code == 0, clone.Error);
        Assert.True(File.Exists(Path.Combine(_work, "copy", "README.md")));
        var denied = await GitAsync(local, "ada-ci", "push", url, "main:other");
        Assert.NotEqual(0, denied.Code);
        Assert.Contains("only reads", denied.Error, StringComparison.Ordinal);

        // somebody else does not find the private repository; a key nobody added does not sign in
        var other = await GitAsync(_work, "bob", "clone", url, "clone-bob");
        Assert.NotEqual(0, other.Code);
        Assert.Contains("Repository not found", other.Error, StringComparison.Ordinal);
        var stranger = await GitAsync(_work, "stranger", "clone", url, "clone-stranger");
        Assert.NotEqual(0, stranger.Code);
        Assert.Contains("Permission denied", stranger.Error, StringComparison.Ordinal);

        // a deleted key stops at once (sshd asks the app at every sign-in)
        Assert.True(await SshKeys.DeleteAsync(db, ada.Id, writeKey.Id, CancellationToken.None));
        var gone = await GitAsync(_work, "ada", "clone", url, "clone-gone");
        Assert.NotEqual(0, gone.Code);
    }

    /// <summary>The app as this build has it: MatGit.dll beside its runtimeconfig.json (here, or in the output of the app's project).</summary>
    private static string AppDll()
    {
        var here = typeof(Program).Assembly.Location;
        if (File.Exists(Path.ChangeExtension(here, ".runtimeconfig.json")))
        {
            return here;
        }

        // tests/MatGit.Tests/bin/<configuration>/<framework>/ → src/MatGit/bin/<configuration>/<framework>/
        var framework = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var configuration = framework.Parent!;
        var root = configuration.Parent!.Parent!.Parent!.Parent!.FullName;
        var built = Path.Combine(root, "src", "MatGit", "bin", configuration.Name, framework.Name, "MatGit.dll");
        return File.Exists(built) ? built : here;
    }

    /// <summary>A key pair made with ssh-keygen; answers the public key.</summary>
    private async Task<string> KeyAsync(string name)
    {
        var path = Path.Combine(_work, name);
        var made = await RunAsync("ssh-keygen", _work, null, ["-q", "-t", "ed25519", "-N", string.Empty, "-C", name, "-f", path]);
        Assert.True(made.Code == 0, made.Error);
        return await File.ReadAllTextAsync(path + ".pub");
    }

    private string[] SshArgs(string key)
        => ["-F", "/dev/null", "-i", Path.Combine(_work, key), "-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=no",
            "-o", "UserKnownHostsFile=/dev/null", "-o", "LogLevel=ERROR", "-p", _port.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    private Task<(int Code, string Error)> GitAsync(string cwd, string key, params string[] args)
        => RunAsync("git", cwd, new Dictionary<string, string> { ["GIT_SSH_COMMAND"] = "ssh " + string.Join(' ', SshArgs(key)) }, args);

    private static async Task<(int Code, string Error)> RunAsync(string program, string cwd, Dictionary<string, string>? env, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(program) { WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = GitCli.GlobalConfig ?? string.Empty;
        foreach (var (k, v) in env ?? [])
        {
            info.Environment[k] = v;
        }

        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await error);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
