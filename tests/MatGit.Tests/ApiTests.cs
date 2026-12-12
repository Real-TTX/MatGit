using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Git;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MatGit.Tests;

/// <summary>
/// The REST API (<c>/api/v1</c>, the shapes of Gitea) on the whole app: tokens in the header (<c>token</c>, <c>Bearer</c>, Basic), a token that only reads, the person,
/// repositories created, found, listed and deleted, branches, issues with comments and a change of state, pull requests; what another person may not see is 404.
/// </summary>
public sealed class ApiTests : IAsyncLifetime
{
    private TestDatabase? _database;
    private WebApplicationFactory<Program>? _factory;

    public async Task InitializeAsync()
    {
        if (TestDatabase.Admin is null)
        {
            return;
        }

        _database = await TestDatabase.CreateAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.UseSetting("ConnectionStrings:Default", _database.ConnectionString);
            web.UseSetting("DataDirectory", _database.Data);
            web.UseSetting("Logging:LogLevel:Default", "Warning");
        });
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
    }

    [DbFact]
    public async Task The_version_is_open_and_the_person_needs_a_token()
    {
        using var anonymous = _factory!.CreateClient();
        var version = await JsonAsync(await anonymous.GetAsync("/api/v1/version"));
        Assert.StartsWith("1.22.0+matgit-", version.GetProperty("version").GetString());

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/user")).StatusCode);
        using var wrong = Client("token mgt_thisisnotatoken");
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync("/api/v1/user")).StatusCode);

        var (write, _) = await TokensAsync("Ada");
        using var ada = Client("token " + write);
        var me = await JsonAsync(await ada.GetAsync("/api/v1/user"));
        Assert.Equal("ada", me.GetProperty("login").GetString());
        Assert.Equal("ada@example.com", me.GetProperty("email").GetString());
        Assert.Equal("Ada", me.GetProperty("full_name").GetString());

        // Bearer and HTTP Basic (user and token, as git) name the same person
        using var bearer = Client("Bearer " + write);
        Assert.Equal("ada", (await JsonAsync(await bearer.GetAsync("/api/v1/user"))).GetProperty("login").GetString());
        using var basic = Client("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ada:" + write)));
        Assert.Equal("ada", (await JsonAsync(await basic.GetAsync("/api/v1/user"))).GetProperty("login").GetString());

        // somebody else sees the person, not the address
        var (bobToken, _) = await TokensAsync("Bob");
        using var bob = Client("token " + bobToken);
        var seen = await JsonAsync(await bob.GetAsync("/api/v1/users/ada"));
        Assert.Equal("ada", seen.GetProperty("login").GetString());
        Assert.EndsWith("@users.noreply.matgit", seen.GetProperty("email").GetString());

        var missing = await anonymous.GetAsync("/api/v1/nothing/here");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True((await JsonAsync(missing)).TryGetProperty("message", out _));
    }

    [DbFact]
    public async Task Repositories_are_created_found_listed_and_deleted_by_who_may()
    {
        var (write, read) = await TokensAsync("Ada");
        var (bobToken, _) = await TokensAsync("Bob");
        using var ada = Client("token " + write);
        using var reader = Client("token " + read);
        using var bob = Client("token " + bobToken);
        using var anonymous = _factory!.CreateClient();

        var created = await ada.PostAsync("/api/v1/user/repos", Body(new { name = "engine", description = "The engine", @private = true, auto_init = true, gitignores = "VisualStudio" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var repo = await JsonAsync(created);
        Assert.Equal("ada/engine", repo.GetProperty("full_name").GetString());
        Assert.True(repo.GetProperty("private").GetBoolean());
        Assert.False(repo.GetProperty("empty").GetBoolean());
        Assert.Equal("main", repo.GetProperty("default_branch").GetString());
        Assert.EndsWith("/ada/engine.git", repo.GetProperty("clone_url").GetString());
        Assert.True(repo.GetProperty("permissions").GetProperty("admin").GetBoolean());
        Assert.Equal("ada", repo.GetProperty("owner").GetProperty("login").GetString());

        // the same name again, a token that only reads, nobody: refused
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ada.PostAsync("/api/v1/user/repos", Body(new { name = "engine" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/v1/user/repos", Body(new { name = "other" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/v1/user/repos", Body(new { name = "other" }))).StatusCode);

        // a private repository is not there for others
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/v1/repos/ada/engine")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync("/api/v1/repos/ada/engine")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync("/api/v1/repos/ada/engine")).StatusCode);
        Assert.Equal(0, (await JsonAsync(await bob.GetAsync("/api/v1/repos/search?q=engine"))).GetProperty("data").GetArrayLength());
        var found = await ada.GetAsync("/api/v1/repos/search?q=engine");
        Assert.Equal("1", found.Headers.GetValues("X-Total-Count").Single());
        Assert.Equal("ada/engine", (await JsonAsync(found)).GetProperty("data")[0].GetProperty("full_name").GetString());
        Assert.Single((await JsonAsync(await ada.GetAsync("/api/v1/user/repos"))).EnumerateArray());
        Assert.Single((await JsonAsync(await reader.GetAsync("/api/v1/users/ada/repos"))).EnumerateArray());

        // the branches with their last commit
        var branches = await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/engine/branches"));
        Assert.Equal("main", branches[0].GetProperty("name").GetString());
        Assert.Equal("Initial commit\n", branches[0].GetProperty("commit").GetProperty("message").GetString());
        Assert.Equal(40, branches[0].GetProperty("commit").GetProperty("id").GetString()!.Length);
        Assert.Equal(HttpStatusCode.OK, (await ada.GetAsync("/api/v1/repos/ada/engine/branches/main")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync("/api/v1/repos/ada/engine/branches/nope")).StatusCode);

        // a read-only token never deletes; the owner does
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync("/api/v1/repos/ada/engine")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ada.DeleteAsync("/api/v1/repos/ada/engine")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync("/api/v1/repos/ada/engine")).StatusCode);
    }

    [DbFact]
    public async Task Issues_and_pull_requests_are_listed_opened_commented_and_closed()
    {
        var (write, read) = await TokensAsync("Ada");
        var (bobToken, _) = await TokensAsync("Bob");
        using var ada = Client("token " + write);
        using var reader = Client("token " + read);
        using var bob = Client("token " + bobToken);
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync("/api/v1/user/repos", Body(new { name = "notes", auto_init = true }))).StatusCode);

        var opened = await bob.PostAsync("/api/v1/repos/ada/notes/issues", Body(new { title = "It breaks", body = "Steps …" }));
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var issue = await JsonAsync(opened);
        Assert.Equal(1, issue.GetProperty("number").GetInt32());
        Assert.Equal("open", issue.GetProperty("state").GetString());
        Assert.Equal("bob", issue.GetProperty("user").GetProperty("login").GetString());
        Assert.EndsWith("/ada/notes/issues/1", issue.GetProperty("html_url").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/v1/repos/ada/notes/issues", Body(new { title = "No" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bob.PostAsync("/api/v1/repos/ada/notes/issues", Body(new { title = " " }))).StatusCode);

        var comment = await ada.PostAsync("/api/v1/repos/ada/notes/issues/1/comments", Body(new { body = "Thanks!" }));
        Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        Assert.Equal("Thanks!", (await JsonAsync(comment)).GetProperty("body").GetString());
        var comments = await JsonAsync(await reader.GetAsync("/api/v1/repos/ada/notes/issues/1/comments"));
        Assert.Equal("ada", Assert.Single(comments.EnumerateArray()).GetProperty("user").GetProperty("login").GetString());

        // the state through PATCH, as tea closes an issue; somebody else may not
        using (var other = Client("token " + (await TokensAsync("Carol")).Write))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await other.PatchAsync("/api/v1/repos/ada/notes/issues/1", Body(new { state = "closed" }))).StatusCode);
        }

        var closed = await bob.PatchAsync("/api/v1/repos/ada/notes/issues/1", Body(new { state = "closed", title = "It broke" }));
        Assert.Equal(HttpStatusCode.Created, closed.StatusCode);
        var changed = await JsonAsync(closed);
        Assert.Equal("closed", changed.GetProperty("state").GetString());
        Assert.Equal("It broke", changed.GetProperty("title").GetString());
        Assert.Equal(0, (await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/notes/issues"))).GetArrayLength());
        var all = await ada.GetAsync("/api/v1/repos/ada/notes/issues?state=all");
        Assert.Equal("1", all.Headers.GetValues("X-Total-Count").Single());

        // a pull request (made through the business layer, the API reads it)
        using (var scope = _factory!.Services.CreateScope())
        {
            var c = new GitContext(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<RepositoryStore>());
            var actor = await _database!.ActorAsync(await _database.Db.Users.FindAsync(await UserIdAsync("ada")) ?? throw new InvalidOperationException());
            var repo = (await Repositories.FindAsync(c, actor, "ada", "notes"))!;
            var (_, _, errors) = await FileEditor.SaveAsync(c, actor, repo, new FileEdit("main", null, "idea.md", "# Idea\n", "Add an idea", "idea"), CancellationToken.None);
            Assert.Empty(errors);
            repo = (await Repositories.FindAsync(c, actor, "ada", "notes"))!;
            Assert.Equal(2, (await PullRequests.CreateAsync(c, actor, repo, "main", "idea", new IssueInput("An idea", "Merge me", string.Empty, []), CancellationToken.None)).Number);
        }

        var pulls = await JsonAsync(await reader.GetAsync("/api/v1/repos/ada/notes/pulls"));
        var pull = Assert.Single(pulls.EnumerateArray());
        Assert.Equal(2, pull.GetProperty("number").GetInt32());
        Assert.Equal("idea", pull.GetProperty("head").GetProperty("ref").GetString());
        Assert.Equal("main", pull.GetProperty("base").GetProperty("ref").GetString());
        Assert.True(pull.GetProperty("mergeable").GetBoolean());
        Assert.False(pull.GetProperty("merged").GetBoolean());
        Assert.Equal(40, pull.GetProperty("head").GetProperty("sha").GetString()!.Length);
        Assert.Equal("ada/notes", pull.GetProperty("base").GetProperty("repo").GetProperty("full_name").GetString());
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/v1/repos/ada/notes/pulls/2")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync("/api/v1/repos/ada/notes/pulls/1")).StatusCode);

        // the issues of a repository are issues and pull requests unless a type is given
        Assert.Equal(2, (await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/notes/issues?state=all"))).GetArrayLength());
        var onlyIssues = await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/notes/issues?state=all&type=issues"));
        Assert.Equal(JsonValueKind.Null, Assert.Single(onlyIssues.EnumerateArray()).GetProperty("pull_request").ValueKind);
        var onlyPulls = await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/notes/issues?state=all&type=pulls"));
        Assert.False(Assert.Single(onlyPulls.EnumerateArray()).GetProperty("pull_request").GetProperty("merged").GetBoolean());
    }

    [DbFact]
    public async Task Statuses_are_reported_by_writers_and_read_by_readers()
    {
        var (write, read) = await TokensAsync("Ada");
        var (bobToken, _) = await TokensAsync("Bob");
        using var ada = Client("token " + write);
        using var reader = Client("token " + read);
        using var bob = Client("token " + bobToken);
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync("/api/v1/user/repos", Body(new { name = "ci", auto_init = true }))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync("/api/v1/user/repos", Body(new { name = "secret", auto_init = true, @private = true }))).StatusCode);
        var sha = (await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/ci/branches/main"))).GetProperty("commit").GetProperty("id").GetString()!;

        // a writer reports; the answer is Gitea's CommitStatus
        var build = await ada.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}",
            Body(new { state = "success", context = "ci/build", target_url = "https://ci.example.com/runs/1", description = "Built" }));
        Assert.Equal(HttpStatusCode.Created, build.StatusCode);
        var status = await JsonAsync(build);
        Assert.Equal("success", status.GetProperty("state").GetString());
        Assert.Equal("ci/build", status.GetProperty("context").GetString());
        Assert.Equal("ada", status.GetProperty("creator").GetProperty("login").GetString());
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "failure", context = "ci/lint" }))).StatusCode);

        // the combined state is the worst of the newest report of each check; by the commit or by the branch
        var combined = await JsonAsync(await reader.GetAsync($"/api/v1/repos/ada/ci/commits/{sha}/status"));
        Assert.Equal("failure", combined.GetProperty("state").GetString());
        Assert.Equal(2, combined.GetProperty("total_count").GetInt32());
        Assert.Equal(sha, combined.GetProperty("sha").GetString());
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success", context = "ci/lint" }))).StatusCode);
        Assert.Equal("success", (await JsonAsync(await bob.GetAsync("/api/v1/repos/ada/ci/commits/main/status"))).GetProperty("state").GetString());

        // every report is kept, newest first, and can be filtered by state
        var all = await reader.GetAsync($"/api/v1/repos/ada/ci/statuses/{sha}");
        Assert.Equal("3", all.Headers.GetValues("X-Total-Count").Single());
        Assert.Equal("ci/lint", (await JsonAsync(all))[0].GetProperty("context").GetString());
        Assert.Single((await JsonAsync(await reader.GetAsync($"/api/v1/repos/ada/ci/commits/main/statuses?state=failure"))).EnumerateArray());
        Assert.Equal("pending", (await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/secret/commits/main/status"))).GetProperty("state").GetString());

        // who may not report: a token that only reads, a reader of the repository; nobody sees what they may not read; what is wrong is 422
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success" }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync("/api/v1/repos/ada/secret/commits/main/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PostAsync("/api/v1/repos/ada/secret/statuses/main", Body(new { state = "success" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ada.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "green" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ada.PostAsync("/api/v1/repos/ada/ci/statuses/0000000", Body(new { state = "success" }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync("/api/v1/repos/ada/ci/commits/nothing/status")).StatusCode);

        // a branch shows what its rules require; a branch with a slash is written feature%2Fx
        Assert.True((await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/ci/branches/main"))).GetProperty("user_can_push").GetBoolean());
        using (var scope = _factory!.Services.CreateScope())
        {
            var c = new GitContext(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<RepositoryStore>());
            var actor = await _database!.ActorAsync(await _database.Db.Users.FindAsync(await UserIdAsync("ada")) ?? throw new InvalidOperationException());
            var repo = (await Repositories.FindAsync(c, actor, "ada", "ci"))!;
            Assert.Empty((await FileEditor.SaveAsync(c, actor, repo, new FileEdit("main", null, "x.md", "x\n", "X", "feature/x"), CancellationToken.None)).Errors);
            Assert.Empty((await BranchRules.SaveAsync(c, actor, repo, null, new BranchRuleInput("main", true, true, true, "ci/build"))).Errors);
        }

        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync("/api/v1/repos/ada/ci/statuses/feature%2Fx", Body(new { state = "success", context = "ci/build" }))).StatusCode);
        Assert.Equal("success", (await JsonAsync(await reader.GetAsync("/api/v1/repos/ada/ci/commits/feature%2Fx/status"))).GetProperty("state").GetString());
        var writable = await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/ci/branches/main"));
        Assert.False(writable.GetProperty("user_can_push").GetBoolean());
        Assert.True(writable.GetProperty("user_can_merge").GetBoolean());

        var branch = await JsonAsync(await reader.GetAsync("/api/v1/repos/ada/ci/branches/main"));
        Assert.True(branch.GetProperty("protected").GetBoolean());
        Assert.True(branch.GetProperty("enable_status_check").GetBoolean());
        Assert.Equal("ci/build", Assert.Single(branch.GetProperty("status_check_contexts").EnumerateArray()).GetString());
        Assert.False(branch.GetProperty("user_can_push").GetBoolean());
        Assert.Equal("main", branch.GetProperty("effective_branch_protection_name").GetString());
    }

    [DbFact]
    public async Task A_check_source_reports_only_its_checks_and_nobody_else_sets_them()
    {
        var (write, _) = await TokensAsync("Ada");
        using var ada = Client("token " + write);
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync("/api/v1/user/repos", Body(new { name = "ci", auto_init = true }))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync("/api/v1/user/repos", Body(new { name = "other", auto_init = true, @private = true }))).StatusCode);
        var sha = (await JsonAsync(await ada.GetAsync("/api/v1/repos/ada/ci/branches/main"))).GetProperty("commit").GetProperty("id").GetString()!;
        string secret;
        using (var scope = _factory!.Services.CreateScope())
        {
            var c = new GitContext(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<RepositoryStore>());
            var actor = await _database!.ActorAsync(await _database.Db.Users.FindAsync(await UserIdAsync("ada")) ?? throw new InvalidOperationException());
            var repo = (await Repositories.FindAsync(c, actor, "ada", "ci"))!;
            secret = (await CheckSources.CreateAsync(c, actor, repo, new CheckSourceInput("Runner", "ci/build"))).Source!.Secret;
        }

        using var runner = Client("token " + secret);
        using var bearer = Client("Bearer " + secret);
        using var wrong = Client("token mgc_thisisnotasource");

        // the source reports its check; the report names it as the creator
        var report = await runner.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success", context = "ci/build", target_url = "https://ci.example.com/9" }));
        Assert.Equal(HttpStatusCode.Created, report.StatusCode);
        Assert.Equal("Runner", (await JsonAsync(report)).GetProperty("creator").GetProperty("login").GetString());
        Assert.Equal(HttpStatusCode.Created, (await bearer.PostAsync($"/api/v1/repos/ada/ci/statuses/main", Body(new { state = "pending", context = "ci/build" }))).StatusCode);

        // nobody else sets it, its administrator neither; a check it does not own, another repository, anything but reporting: refused
        Assert.Equal(HttpStatusCode.Forbidden, (await ada.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success", context = "ci/build" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ada.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success", context = "docs" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success", context = "docs" }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await runner.PostAsync("/api/v1/repos/ada/other/statuses/main", Body(new { state = "success", context = "ci/build" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.GetAsync("/api/v1/repos/ada/ci")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.GetAsync("/api/v1/user")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await runner.PostAsync("/api/v1/user/repos", Body(new { name = "x" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "success", context = "ci/build" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await runner.PostAsync($"/api/v1/repos/ada/ci/statuses/{sha}", Body(new { state = "green", context = "ci/build" }))).StatusCode);

        // the combined state: the newest report of the source and the writer's docs
        var combined = await JsonAsync(await ada.GetAsync($"/api/v1/repos/ada/ci/commits/{sha}/status"));
        Assert.Equal("pending", combined.GetProperty("state").GetString());
        Assert.Equal(2, combined.GetProperty("total_count").GetInt32());
    }

    /// <summary>A person with a token that writes and one that only reads.</summary>
    private async Task<(string Write, string Read)> TokensAsync(string name)
    {
        var user = await _database!.AddUserAsync(name);
        var actor = await _database.ActorAsync(user);
        var (write, _) = await AccessTokens.CreateAsync(_database.Db, actor, "cli", TokenScope.Write, null, CancellationToken.None);
        var (read, _) = await AccessTokens.CreateAsync(_database.Db, actor, "ci", TokenScope.Read, null, CancellationToken.None);
        return (write!.Secret, read!.Secret);
    }

    private async Task<long> UserIdAsync(string name)
    {
        using var scope = _factory!.Services.CreateScope();
        return (await People.FindAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), name))!.Value.Id;
    }

    private HttpClient Client(string authorization)
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(authorization);
        return client;
    }

    private static StringContent Body(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.Content.Headers.ContentType?.MediaType == "application/json", $"{(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}
