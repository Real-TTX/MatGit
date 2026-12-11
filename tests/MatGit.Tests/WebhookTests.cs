using System.Collections.Concurrent;
using System.Text.Json;
using MatGit.Data;
using MatGit.Services;
using MatGit.Services.Api;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MatGit.Tests;

/// <summary>
/// The webhooks: the signature and the headers (no database), the payloads the business layer writes after a push, an issue, a comment and a pull request, and the
/// queue that delivers them to a real receiver on this machine, signed, and refuses the local network unless System allows it.
/// </summary>
public sealed class WebhookTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public void The_signature_is_the_hmac_sha256_of_the_body()
    {
        // the example of GitHub's documentation of X-Hub-Signature-256
        var body = "Hello, World!"u8.ToArray();
        Assert.Equal("757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17", Webhooks.Sign("It's a Secret to Everybody", body));
    }

    [Fact]
    public void The_headers_name_the_event_and_the_signature_for_matgit_github_and_gitea()
    {
        var delivery = new WebhookDelivery { Event = "push" };
        var signed = Webhooks.Headers(delivery, 7, "abc123").ToDictionary(h => h.Name, h => h.Value);
        Assert.Equal("sha256=abc123", signed["X-MatGit-Signature-256"]);
        Assert.Equal("sha256=abc123", signed["X-Hub-Signature-256"]);
        Assert.Equal("abc123", signed["X-Gitea-Signature"]);
        Assert.Equal("push", signed["X-MatGit-Event"]);
        Assert.Equal("push", signed["X-GitHub-Event"]);
        Assert.Equal("push", signed["X-Gitea-Event"]);
        Assert.Equal(delivery.DeliveryId.ToString(), signed["X-MatGit-Delivery"]);
        Assert.Equal("7", signed["X-GitHub-Hook-ID"]);

        var plain = Webhooks.Headers(delivery, 7, null).Select(h => h.Name).ToList();
        Assert.DoesNotContain("X-MatGit-Signature-256", plain);
        Assert.DoesNotContain("X-Hub-Signature-256", plain);
    }

    [Fact]
    public void Payloads_are_written_in_snake_case_like_gitea()
    {
        var json = JsonSerializer.Serialize(new ApiPushPayload { Ref = "refs/heads/main", TotalCommits = 2, Repository = new ApiRepository { FullName = "ada/engine", CloneUrl = "x" } },
            ApiShapes.Json);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("refs/heads/main", root.GetProperty("ref").GetString());
        Assert.Equal(2, root.GetProperty("total_commits").GetInt32());
        Assert.Equal("ada/engine", root.GetProperty("repository").GetProperty("full_name").GetString());
        Assert.True(root.GetProperty("repository").TryGetProperty("clone_url", out _));
        Assert.True(root.TryGetProperty("head_commit", out _));
    }

    [DbFact]
    public async Task A_secret_is_kept_protected_and_a_local_address_needs_the_setting()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var services = Services(t);
        var c = t.Context with { Hooks = services.GetRequiredService<WebhookQueue>() };
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var bob = await t.ActorAsync(await t.AddUserAsync("Bob"));
        var (repo, _) = await Repositories.CreateAsync(c, ada, new RepoInput(ada.OwnerId!.Value, "engine", string.Empty, false, true, string.Empty, "main"));

        // the local network is closed by default
        var (none, errors) = await Webhooks.SaveAsync(c, ada, repo!, null, new WebhookInput("http://127.0.0.1:9/hook", string.Empty, false, WebhookEvents.Push, true));
        Assert.Null(none);
        Assert.Contains(errors, e => e.Field == nameof(WebhookInput.Url));
        Assert.NotNull(await Webhooks.CheckUrlAsync(t.Db, "ftp://example.com/hook", None));
        Assert.NotNull(await Webhooks.CheckUrlAsync(t.Db, "https://user:secret@example.com/hook", None));

        await AllowLocalAsync(t, true);
        var (id, saved) = await Webhooks.SaveAsync(c, ada, repo!, null, new WebhookInput("http://127.0.0.1:9/hook?token=abc", "s3cret", false, WebhookEvents.Push, true));
        Assert.Empty(saved);
        var row = await t.Db.Webhooks.AsNoTracking().FirstAsync(h => h.Id == id);
        Assert.NotNull(row.SecretProtected);
        Assert.DoesNotContain("s3cret", row.SecretProtected, StringComparison.Ordinal);
        Assert.Equal("s3cret", c.Hooks!.Unprotect(row.SecretProtected));

        // the log never keeps the query of the address (a token may be in it)
        Assert.DoesNotContain(await t.Db.Activities.AsNoTracking().Where(a => a.Action == "webhook").Select(a => a.Detail).ToListAsync(), d => d!.Contains("token"));

        // an empty secret keeps it, the switch removes it
        Assert.Empty((await Webhooks.SaveAsync(c, ada, repo!, id, new WebhookInput("http://127.0.0.1:9/hook", string.Empty, false, WebhookEvents.Push | WebhookEvents.Issues, true))).Errors);
        Assert.True((await Webhooks.GetAsync(c, repo!, id!.Value, None))!.HasSecret);
        Assert.Empty((await Webhooks.SaveAsync(c, ada, repo!, id, new WebhookInput("http://127.0.0.1:9/hook", string.Empty, true, WebhookEvents.Push, true))).Errors);
        Assert.False((await Webhooks.GetAsync(c, repo!, id.Value, None))!.HasSecret);

        // only the administrators of the repository see and change its webhooks
        var seenByBob = (await Repositories.FindAsync(c, bob, "ada", "engine"))!;
        Assert.Null(await Webhooks.ListAsync(c, seenByBob, None));
        Assert.Null((await Webhooks.SaveAsync(c, bob, seenByBob, id, new WebhookInput("http://127.0.0.1:9/x", string.Empty, false, WebhookEvents.Push, true))).Id);
        Assert.False(await Webhooks.DeleteAsync(c, bob, seenByBob, id.Value));
        Assert.True(await Webhooks.DeleteAsync(c, ada, repo!, id.Value));
        Assert.Empty((await Webhooks.ListAsync(c, repo!, None))!);
    }

    [DbFact]
    public async Task Pushes_issues_comments_and_pull_requests_write_their_payloads()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var services = Services(t);
        var c = t.Context with { Hooks = services.GetRequiredService<WebhookQueue>() };
        await AllowLocalAsync(t, true);
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var (repo, _) = await Repositories.CreateAsync(c, ada, new RepoInput(ada.OwnerId!.Value, "notes", string.Empty, false, true, string.Empty, "main"));
        var all = WebhookEvents.Push | WebhookEvents.Issues | WebhookEvents.PullRequest | WebhookEvents.IssueComment | WebhookEvents.Status;
        var (hook, _) = await Webhooks.SaveAsync(c, ada, repo!, null, new WebhookInput("http://127.0.0.1:9/all", string.Empty, false, all, true));
        var (onlyPush, _) = await Webhooks.SaveAsync(c, ada, repo!, null, new WebhookInput("http://127.0.0.1:9/push", string.Empty, false, WebhookEvents.Push, true));
        var (inactive, _) = await Webhooks.SaveAsync(c, ada, repo!, null, new WebhookInput("http://127.0.0.1:9/off", string.Empty, false, all, false));

        // a commit in the browser is a push of main
        var (_, _, editErrors) = await FileEditor.SaveAsync(c, ada, repo!, new FileEdit("main", null, "docs/plan.md", "# Plan\n", "Add a plan\n\nWith a body.", string.Empty), None);
        Assert.Empty(editErrors);
        var push = await LastAsync(t, hook!.Value, "push");
        Assert.Equal("refs/heads/main", push.GetProperty("ref").GetString());
        var commits = push.GetProperty("commits");
        Assert.Equal(1, commits.GetArrayLength());
        Assert.StartsWith("Add a plan\n\nWith a body.", commits[0].GetProperty("message").GetString());
        Assert.Equal(new[] { "docs/plan.md" }, commits[0].GetProperty("added").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal("ada", commits[0].GetProperty("author").GetProperty("username").GetString());
        Assert.Equal(push.GetProperty("after").GetString(), push.GetProperty("head_commit").GetProperty("id").GetString());
        Assert.Equal("ada/notes", push.GetProperty("repository").GetProperty("full_name").GetString());
        Assert.Equal("http://localhost/ada/notes.git", push.GetProperty("repository").GetProperty("clone_url").GetString());
        Assert.Equal("ada", push.GetProperty("sender").GetProperty("login").GetString());
        Assert.EndsWith("@users.noreply.matgit", push.GetProperty("pusher").GetProperty("email").GetString());
        Assert.Equal("refs/heads/main", (await LastAsync(t, onlyPush!.Value, "push")).GetProperty("ref").GetString());

        // an issue opened and commented
        repo = (await Repositories.GetAsync(c, ada, repo!.Id))!;
        var (number, _) = await Issues.CreateAsync(c, ada, repo, new IssueInput("It breaks", "Steps", string.Empty, []));
        var opened = await LastAsync(t, hook.Value, "issues");
        Assert.Equal("opened", opened.GetProperty("action").GetString());
        Assert.Equal(number, opened.GetProperty("issue").GetProperty("number").GetInt32());
        Assert.Equal("open", opened.GetProperty("issue").GetProperty("state").GetString());
        Assert.Equal("It breaks", opened.GetProperty("issue").GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, opened.GetProperty("issue").GetProperty("pull_request").ValueKind);

        Assert.True((await Issues.CommentAsync(c, ada, repo, number!.Value, "Same here", null)).Ok);
        var comment = await LastAsync(t, hook.Value, "issue_comment");
        Assert.Equal("created", comment.GetProperty("action").GetString());
        Assert.Equal("Same here", comment.GetProperty("comment").GetProperty("body").GetString());
        Assert.False(comment.GetProperty("is_pull").GetBoolean());

        Assert.Null(await Issues.SetStateAsync(c, ada, repo, number.Value, true));
        Assert.Equal("closed", (await LastAsync(t, hook.Value, "issues")).GetProperty("action").GetString());

        // a pull request opened and merged: closed with merged, and the push of its base
        await FileEditor.SaveAsync(c, ada, repo, new FileEdit("main", null, "docs/idea.md", "# Idea\n", "Add an idea", "idea"), None);
        repo = (await Repositories.GetAsync(c, ada, repo.Id))!;
        var (pullNumber, pullErrors) = await PullRequests.CreateAsync(c, ada, repo, "main", "idea", new IssueInput("An idea", "Please merge", string.Empty, []), None);
        Assert.Empty(pullErrors);
        var pullOpened = await LastAsync(t, hook.Value, "pull_request");
        Assert.Equal("opened", pullOpened.GetProperty("action").GetString());
        var pr = pullOpened.GetProperty("pull_request");
        Assert.Equal("idea", pr.GetProperty("head").GetProperty("ref").GetString());
        Assert.Equal("main", pr.GetProperty("base").GetProperty("ref").GetString());
        Assert.True(pr.GetProperty("mergeable").GetBoolean());
        Assert.False(pr.GetProperty("merged").GetBoolean());

        Assert.Null(await PullRequests.MergeAsync(c, ada, repo, pullNumber!.Value, MergeStyle.Merge, string.Empty, deleteBranch: false, None));
        var merged = await LastAsync(t, hook.Value, "pull_request");
        Assert.Equal("closed", merged.GetProperty("action").GetString());
        Assert.True(merged.GetProperty("pull_request").GetProperty("merged").GetBoolean());
        Assert.Equal("closed", merged.GetProperty("pull_request").GetProperty("state").GetString());
        var basePush = await LastAsync(t, hook.Value, "push");
        Assert.Equal("refs/heads/main", basePush.GetProperty("ref").GetString());
        Assert.Equal(merged.GetProperty("pull_request").GetProperty("merge_commit_sha").GetString(), basePush.GetProperty("after").GetString());

        // a check reported for the merge commit
        var mergeCommit = merged.GetProperty("pull_request").GetProperty("merge_commit_sha").GetString()!;
        var (status, statusErrors) = await CommitStatuses.CreateAsync(c, ada, repo, mergeCommit, new StatusInput("failure", "https://ci.example.com/runs/7", "Red", "ci/build"), None);
        Assert.Empty(statusErrors);
        var reported = await LastAsync(t, hook.Value, "status");
        Assert.Equal(status!.Id, reported.GetProperty("id").GetInt64());
        Assert.Equal(mergeCommit, reported.GetProperty("sha").GetString());
        Assert.Equal("failure", reported.GetProperty("state").GetString());
        Assert.Equal("ci/build", reported.GetProperty("context").GetString());
        Assert.Equal("https://ci.example.com/runs/7", reported.GetProperty("target_url").GetString());
        Assert.Equal(mergeCommit, reported.GetProperty("commit").GetProperty("id").GetString());
        Assert.Equal("ada/notes", reported.GetProperty("repository").GetProperty("full_name").GetString());
        Assert.Equal("ada", reported.GetProperty("sender").GetProperty("login").GetString());

        // the hook that takes pushes only got pushes, the inactive one nothing; every delivery waits in the queue
        Assert.All(await t.Db.WebhookDeliveries.AsNoTracking().Where(d => d.WebhookId == onlyPush.Value).Select(d => d.Event).ToListAsync(), e => Assert.Equal("push", e));
        Assert.False(await t.Db.WebhookDeliveries.AnyAsync(d => d.WebhookId == inactive!.Value));
        Assert.All(await t.Db.WebhookDeliveries.AsNoTracking().Select(d => d.State).ToListAsync(), s => Assert.Equal(DeliveryState.Pending, s));
    }

    [DbFact]
    public async Task The_queue_delivers_signed_keeps_the_answer_and_refuses_the_local_network()
    {
        await using var t = await TestDatabase.CreateAsync();
        await using var receiver = await Receiver.StartAsync();
        using var services = Services(t);
        var queue = services.GetRequiredService<WebhookQueue>();
        var c = t.Context with { Hooks = queue };
        await AllowLocalAsync(t, true);
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var (repo, _) = await Repositories.CreateAsync(c, ada, new RepoInput(ada.OwnerId!.Value, "engine", string.Empty, false, true, string.Empty, "main"));
        var (hookId, _) = await Webhooks.SaveAsync(c, ada, repo!, null, new WebhookInput(receiver.Url, "It's a Secret to Everybody", false, WebhookEvents.Push, true));

        await queue.StartAsync(None);
        try
        {
            // the test of a repository with a commit is a push of it
            var first = await Webhooks.TestAsync(c, ada, repo!, hookId!.Value);
            var delivered = await DoneAsync(t, first!.Value);
            Assert.Equal(DeliveryState.Succeeded, delivered.State);
            Assert.Equal(202, delivered.StatusCode);
            Assert.Equal("received", delivered.ResponseBody);
            Assert.True(delivered.IsTest);
            Assert.NotNull(delivered.DurationMs);
            Assert.Contains("X-MatGit-Signature-256: sha256=", delivered.RequestHeaders, StringComparison.Ordinal);

            var (headers, body) = Assert.Single(receiver.Received);
            Assert.Equal(delivered.RequestBody, body);
            Assert.Equal("push", headers["X-MatGit-Event"]);
            Assert.Equal("push", headers["X-GitHub-Event"]);
            Assert.StartsWith("application/json", headers["Content-Type"], StringComparison.Ordinal);
            var signature = "sha256=" + Webhooks.Sign("It's a Secret to Everybody", System.Text.Encoding.UTF8.GetBytes(body));
            Assert.Equal(signature, headers["X-MatGit-Signature-256"]);
            Assert.Equal(signature, headers["X-Hub-Signature-256"]);
            using (var payload = JsonDocument.Parse(body))
            {
                Assert.Equal("Initial commit\n", payload.RootElement.GetProperty("head_commit").GetProperty("message").GetString());
            }

            var hook = (await Webhooks.GetAsync(c, repo!, hookId.Value, None))!;
            Assert.Equal(DeliveryState.Succeeded, hook.LastState);
            Assert.Equal(202, hook.LastStatusCode);

            // an answer that is no 2xx failed (and is kept)
            receiver.Status = 500;
            var second = await DoneAsync(t, (await Webhooks.RedeliverAsync(c, ada, repo!, first.Value))!.Value);
            Assert.Equal(DeliveryState.Failed, second.State);
            Assert.Equal(500, second.StatusCode);
            Assert.Equal(delivered.RequestBody, second.RequestBody);
            Assert.NotEqual(delivered.DeliveryId, second.DeliveryId);

            // with the local network closed, the address is refused when it connects: nothing arrives
            await AllowLocalAsync(t, false);
            var third = await DoneAsync(t, (await Webhooks.RedeliverAsync(c, ada, repo!, first.Value))!.Value);
            Assert.Equal(DeliveryState.Failed, third.State);
            Assert.Equal("local-network", third.Error);
            Assert.Null(third.StatusCode);
            Assert.Equal(2, receiver.Received.Count);

            receiver.Status = 202;

            // a host System lists reaches the receiver with the local network closed; another name of the same machine does not
            var settings = await SettingsStore.LoadAsync(t.Db);
            settings.WebhookHosts = "jenkins\n" + new Uri(receiver.Url).Host;
            await t.Db.SaveChangesAsync();
            Assert.Null(await Webhooks.CheckUrlAsync(t.Db, receiver.Url, None));
            Assert.NotNull(await Webhooks.CheckUrlAsync(t.Db, receiver.Url.Replace(new Uri(receiver.Url).Host, "localhost", StringComparison.Ordinal), None));
            var fourth = await DoneAsync(t, (await Webhooks.RedeliverAsync(c, ada, repo!, first.Value))!.Value);
            Assert.Equal(DeliveryState.Succeeded, fourth.State);
            Assert.Equal(3, receiver.Received.Count);
        }
        finally
        {
            await queue.StopAsync(None);
        }
    }

    [DbFact]
    public async Task Deliveries_are_kept_thirty_days()
    {
        await using var t = await TestDatabase.CreateAsync();
        await AllowLocalAsync(t, true);
        var ada = await t.ActorAsync(await t.AddUserAsync("Ada"));
        var (repo, _) = await Repositories.CreateAsync(t.Context, ada, new RepoInput(ada.OwnerId!.Value, "engine", string.Empty, false, false, string.Empty, "main"));
        var hook = new Webhook { RepositoryId = repo!.Id, Url = "http://127.0.0.1:9/hook" };
        t.Db.Webhooks.Add(hook);
        await t.Db.SaveChangesAsync();
        t.Db.WebhookDeliveries.AddRange(
            new WebhookDelivery { WebhookId = hook.Id, Event = "push", Url = hook.Url, CreateDate = DateTime.UtcNow.AddDays(-31), State = DeliveryState.Succeeded },
            new WebhookDelivery { WebhookId = hook.Id, Event = "push", Url = hook.Url, State = DeliveryState.Succeeded });
        await t.Db.SaveChangesAsync();
        t.Db.ChangeTracker.Clear();

        Assert.Equal(1, (await Instance.CleanUpAsync(t.Context)).Deliveries);
        Assert.Equal(1, await t.Db.WebhookDeliveries.CountAsync());

        // a repository that goes takes its webhooks and their deliveries with it
        Assert.True(await Repositories.DeleteAsync(t.Context, ada, repo.Id));
        Assert.False(await t.Db.Webhooks.AnyAsync());
        Assert.False(await t.Db.WebhookDeliveries.AnyAsync());
    }

    /// <summary>What the queue needs: the database of the test, the folder of its repositories, keys of DataProtection that live as long as the test.</summary>
    private static ServiceProvider Services(TestDatabase t)
    {
        var services = new ServiceCollection();
        services.AddLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(t.ConnectionString));
        services.AddSingleton(new RepositoryStore(t.Data));
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton<WebhookQueue>();
        return services.BuildServiceProvider();
    }

    private static async Task AllowLocalAsync(TestDatabase t, bool allow)
    {
        var settings = await SettingsStore.LoadAsync(t.Db);
        settings.ImportFromLocalNetwork = allow;
        await t.Db.SaveChangesAsync();
    }

    /// <summary>The payload of the newest delivery of an event to a webhook.</summary>
    private static async Task<JsonElement> LastAsync(TestDatabase t, long hookId, string evt)
    {
        var body = await t.Db.WebhookDeliveries.AsNoTracking().Where(d => d.WebhookId == hookId && d.Event == evt).OrderByDescending(d => d.Id).Select(d => d.RequestBody)
            .FirstOrDefaultAsync();
        Assert.True(body is not null, $"No delivery of {evt}.");
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    /// <summary>The delivery once the queue is done with it (at most 15 seconds).</summary>
    private static async Task<WebhookDelivery> DoneAsync(TestDatabase t, long id)
    {
        for (var i = 0; i < 150; i++)
        {
            var row = await t.Db.WebhookDeliveries.AsNoTracking().FirstAsync(d => d.Id == id);
            if (row.State is DeliveryState.Succeeded or DeliveryState.Failed)
            {
                return row;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"The delivery {id} was not sent.");
    }

    /// <summary>A receiver of webhooks on this machine: it keeps what it gets and answers with <see cref="Status"/>.</summary>
    private sealed class Receiver : IAsyncDisposable
    {
        private WebApplication _app = null!;

        public ConcurrentQueue<(Dictionary<string, string> Headers, string Body)> Received { get; } = new();

        public int Status { get; set; } = 202;

        public string Url { get; private set; } = string.Empty;

        public static async Task<Receiver> StartAsync()
        {
            var receiver = new Receiver();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var app = builder.Build();
            app.MapPost("/hook", async (HttpContext http) =>
            {
                using var reader = new StreamReader(http.Request.Body);
                var body = await reader.ReadToEndAsync();
                receiver.Received.Enqueue((http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body));
                return Results.Text("received", statusCode: receiver.Status);
            });
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            receiver._app = app;
            receiver.Url = address.TrimEnd('/') + "/hook";
            return receiver;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
