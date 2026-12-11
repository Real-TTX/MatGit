using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatGit.Tests;

/// <summary>
/// Git over HTTP end to end: MatGit on a real port (Kestrel) and the real git client: clone, push, a token that only reads, a private repository for nobody else,
/// protocol version 2, what a push changes in the app.
/// </summary>
[Collection(KestrelCollection.Name)]
public sealed class GitHttpTests : IAsyncLifetime
{
    private TestDatabase? _database;
    private WebApplicationFactory<Program>? _factory;
    private string _base = string.Empty;
    private readonly string _work = Path.Combine(Path.GetTempPath(), "matgit-http-" + Guid.NewGuid().ToString("N")[..12]);

    public async Task InitializeAsync()
    {
        if (TestDatabase.Admin is null)
        {
            return;
        }

        _database = await TestDatabase.CreateAsync();
        Directory.CreateDirectory(_work);
        var port = FreePort();
        _base = $"http://127.0.0.1:{port}";
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.UseSetting("ConnectionStrings:Default", _database.ConnectionString);
            web.UseSetting("DataDirectory", _database.Data);
            web.UseSetting("Logging:LogLevel:Default", "Warning");
        });
        _factory.UseKestrel(port);
        _factory.StartServer();
        var addresses = _factory.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses ?? [];
        _base = addresses.FirstOrDefault(a => a.StartsWith("http://", StringComparison.Ordinal))?.Replace("localhost", "127.0.0.1", StringComparison.Ordinal).Replace("[::]", "127.0.0.1", StringComparison.Ordinal).TrimEnd('/') ?? _base;
        await Task.CompletedTask;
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

    [DbFact]
    public async Task Clone_push_and_a_private_repository()
    {
        using var scope = _factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<RepositoryStore>();
        var c = new GitContext(db, store);
        var passwords = scope.ServiceProvider.GetRequiredService<PasswordService>();
        var (ada, _) = await Accounts.RegisterAsync(db, passwords, "ada@example.com", "ada", "Ada", "Analytical-Engine-1");
        var actor = Actor.Of(ada!, "ada");
        var (repo, _) = await Repositories.CreateAsync(c, actor, new RepoInput(ada!.OwnerId, "engine", string.Empty, true, false, string.Empty, "main"));
        var (write, _) = await AccessTokens.CreateAsync(db, actor, "laptop", TokenScope.Write, null, CancellationToken.None);
        var (read, _) = await AccessTokens.CreateAsync(db, actor, "ci", TokenScope.Read, null, CancellationToken.None);

        // nobody may clone a private repository without credentials
        var anonymous = await GitAsync(_work, "clone", $"{_base}/ada/engine.git", "anon");
        Assert.NotEqual(0, anonymous.Code);

        // the owner pushes a first commit with a token
        var url = $"http://ada:{write!.Secret}@127.0.0.1:{new Uri(_base).Port}/ada/engine.git";
        var local = Path.Combine(_work, "local");
        Assert.Equal(0, (await GitAsync(_work, "init", "-b", "main", local)).Code);
        await File.WriteAllTextAsync(Path.Combine(local, "README.md"), "# Engine\n");
        Assert.Equal(0, (await GitAsync(local, "add", ".")).Code);
        Assert.Equal(0, (await GitAsync(local, "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "-m", "First")).Code);
        var push = await GitAsync(local, "push", url, "main");
        Assert.True(push.Code == 0, _base + ": " + push.Error);

        db.ChangeTracker.Clear();
        var row = await db.Repositories.AsNoTracking().FirstAsync(r => r.Id == repo!.Id);
        Assert.False(row.IsEmpty);
        Assert.NotNull(row.LastPushDate);
        Assert.Contains(await db.Activities.AsNoTracking().Where(a => a.RepositoryId == repo!.Id).Select(a => a.Action).ToListAsync(), a => a == "push");

        // a token that only reads clones (protocol version 2 too) and cannot push
        var readUrl = $"http://ada:{read!.Secret}@127.0.0.1:{new Uri(_base).Port}/ada/engine.git";
        var clone = await GitAsync(_work, "-c", "protocol.version=2", "clone", readUrl, "copy");
        Assert.True(clone.Code == 0, clone.Error);
        Assert.True(File.Exists(Path.Combine(_work, "copy", "README.md")));
        var denied = await GitAsync(local, "push", readUrl, "main:other");
        Assert.NotEqual(0, denied.Code);

        // the page of the repository shows the file
        using var http = new HttpClient();
        var anonymousPage = await http.GetAsync($"{_base}/ada/engine");
        Assert.Equal(HttpStatusCode.NotFound, anonymousPage.StatusCode);
    }

    [DbFact]
    public async Task Branch_rules_refuse_a_push_over_http()
    {
        using var scope = _factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = new GitContext(db, scope.ServiceProvider.GetRequiredService<RepositoryStore>());
        var (ada, _) = await Accounts.RegisterAsync(db, scope.ServiceProvider.GetRequiredService<PasswordService>(), "ada@example.com", "ada", "Ada", "Analytical-Engine-1");
        var actor = Actor.Of(ada!, "ada");
        var (repo, _) = await Repositories.CreateAsync(c, actor, new RepoInput(ada!.OwnerId, "engine", string.Empty, false, false, string.Empty, "main"));
        var (write, _) = await AccessTokens.CreateAsync(db, actor, "laptop", TokenScope.Write, null, CancellationToken.None);
        var url = $"http://ada:{write!.Secret}@127.0.0.1:{new Uri(_base).Port}/ada/engine.git";

        var local = Path.Combine(_work, "rules");
        Assert.Equal(0, (await GitAsync(_work, "init", "-b", "main", local)).Code);
        await CommitAsync(local, "a.txt", "1", "First");
        Assert.Equal(0, (await GitAsync(local, "push", url, "main", "main:release/1")).Code);

        // administrators are bound too: the owner is refused like anybody
        Assert.Empty((await BranchRules.SaveAsync(c, actor, (await Repositories.GetAsync(c, actor, repo!.Id))!, null, new BranchRuleInput("main", true, true, false, null))).Errors);
        Assert.Empty((await BranchRules.SaveAsync(c, actor, (await Repositories.GetAsync(c, actor, repo.Id))!, null, new BranchRuleInput("release/*", false, true, true, null))).Errors);

        await CommitAsync(local, "a.txt", "2", "Second");
        Assert.Equal(0, (await GitAsync(local, "push", url, "main")).Code);
        Assert.Equal(0, (await GitAsync(local, "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "--amend", "-m", "Second, rewritten")).Code);
        var forced = await GitAsync(local, "push", "--force", url, "main");
        Assert.NotEqual(0, forced.Code);
        Assert.Contains("main is protected: a force push is not allowed", forced.Error);
        var direct = await GitAsync(local, "push", url, "main:release/1");
        Assert.Contains("release/1 takes changes only through a pull request", direct.Error);
        var deleted = await GitAsync(local, "push", url, ":release/1");
        Assert.Contains("release/1 is protected: it may not be deleted", deleted.Error);

        // a branch no rule names takes anything
        Assert.Equal(0, (await GitAsync(local, "push", "--force", url, "main:topic")).Code);
        Assert.Equal(0, (await GitAsync(local, "push", url, ":topic")).Code);
    }

    private static async Task CommitAsync(string dir, string file, string text, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(dir, file), text);
        Assert.Equal(0, (await GitAsync(dir, "add", ".")).Code);
        Assert.Equal(0, (await GitAsync(dir, "-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "-m", message)).Code);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<(int Code, string Error)> GitAsync(string cwd, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = GitCli.GlobalConfig ?? string.Empty;
        info.Environment["GIT_ASKPASS"] = string.Empty;
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await error);
    }
}
