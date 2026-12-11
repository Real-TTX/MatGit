using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Api;
using MatGit.Services.Git;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services.Hooks;

/// <summary>A row of the list of the webhooks of a repository.</summary>
public sealed record WebhookRow(long Id, string Url, WebhookEvents Events, bool IsActive, bool HasSecret, DateTime Created, DateTime? LastDelivery, DeliveryState? LastState,
    int? LastStatusCode);

/// <summary>The form of a webhook: an empty secret keeps the one there is (<see cref="ClearSecret"/> removes it).</summary>
public sealed record WebhookInput(string Url, string Secret, bool ClearSecret, WebhookEvents Events, bool IsActive);

/// <summary>A row of the recent deliveries of a webhook.</summary>
public sealed record DeliveryRow(long Id, Guid DeliveryId, string Event, string? Action, bool IsTest, DeliveryState State, int? StatusCode, int? DurationMs, string? Error,
    DateTime Created, DateTime? Delivered);

/// <summary>One delivery with its request and its answer.</summary>
public sealed record DeliveryView(long Id, long WebhookId, Guid DeliveryId, string Event, string? Action, bool IsTest, string Url, string? RequestHeaders, string RequestBody,
    DeliveryState State, int? StatusCode, string? ResponseHeaders, string? ResponseBody, string? Error, int? DurationMs, DateTime Created, DateTime? Delivered);

/// <summary>
/// The webhooks of a repository: its administrators manage them (list, create, change, delete, test, see and send again what was delivered); the business layer
/// fires them (<see cref="PushAsync"/>, <see cref="IssueAsync(GitContext, Actor, RepoView, int, string, ApiChanges?, CancellationToken)"/>,
/// <see cref="CommentAsync"/>) after a push, a change of an issue or a pull request, a comment; <see cref="WebhookQueue"/> delivers them (<see cref="DeliverAsync"/>):
/// POST, JSON, signed with HMAC-SHA256 of the body with the secret (<c>X-MatGit-Signature-256: sha256=…</c>, also under the names of GitHub and Gitea).
/// A webhook never reaches an address of the local network unless the installation allows it (Administration → System, the same switch as the imports): checked
/// when it is saved and again at every connection. A failing webhook never breaks what fired it.
/// </summary>
public static class Webhooks
{
    public const int MaxPerRepository = 20;

    /// <summary>How long deliveries are kept.</summary>
    public const int KeepDays = 30;

    /// <summary>How much of an answer is kept.</summary>
    public const int MaxResponse = 16 * 1024;

    /// <summary>The events, with their names in the payloads and headers.</summary>
    public static readonly IReadOnlyList<(WebhookEvents Event, string Name)> Events =
        [(WebhookEvents.Push, "push"), (WebhookEvents.Issues, "issues"), (WebhookEvents.PullRequest, "pull_request"), (WebhookEvents.IssueComment, "issue_comment"),
            (WebhookEvents.Status, "status")];

    public static IReadOnlyList<string> EventNames(WebhookEvents events) => Events.Where(e => events.HasFlag(e.Event)).Select(e => e.Name).ToList();

    // ---- managed by the administrators of the repository ----

    /// <summary>The webhooks of a repository; null when the actor may not manage them.</summary>
    public static async Task<List<WebhookRow>?> ListAsync(GitContext c, RepoView repo, CancellationToken ct = default)
        => !repo.CanAdmin ? null : await Rows(c.Db.Webhooks.AsNoTracking().Where(h => h.RepositoryId == repo.Id).OrderBy(h => h.Id)).ToListAsync(ct);

    public static async Task<WebhookRow?> GetAsync(GitContext c, RepoView repo, long id, CancellationToken ct = default)
        => !repo.CanAdmin ? null : await Rows(c.Db.Webhooks.AsNoTracking().Where(h => h.Id == id && h.RepositoryId == repo.Id)).FirstOrDefaultAsync(ct);

    private static IQueryable<WebhookRow> Rows(IQueryable<Webhook> query)
        => query.Select(h => new WebhookRow(h.Id, h.Url, h.Events, h.IsActive, h.SecretProtected != null, h.CreateDate, h.LastDeliveryDate, h.LastState, h.LastStatusCode));

    /// <summary>Creates or changes a webhook (administrators of the repository). Answers its id, or the errors by field.</summary>
    public static async Task<(long? Id, List<FieldError> Errors)> SaveAsync(GitContext c, Actor actor, RepoView repo, long? id, WebhookInput input, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
        }

        Webhook? hook = null;
        if (id is { } existing)
        {
            hook = await c.Db.Webhooks.FirstOrDefaultAsync(h => h.Id == existing && h.RepositoryId == repo.Id, ct);
            if (hook is null)
            {
                return (null, [new FieldError(string.Empty, Text.T("Common.NotAllowed"))]);
            }
        }

        var errors = new List<FieldError>();
        var url = (input.Url ?? string.Empty).Trim();
        if (await CheckUrlAsync(c.Db, url, ct) is { } urlError)
        {
            errors.Add(new FieldError(nameof(WebhookInput.Url), urlError));
        }

        var events = input.Events & (WebhookEvents.Push | WebhookEvents.Issues | WebhookEvents.PullRequest | WebhookEvents.IssueComment | WebhookEvents.Status);
        if (events == WebhookEvents.None)
        {
            errors.Add(new FieldError(nameof(WebhookInput.Events), Text.T("Webhooks.Events.Required")));
        }

        var secret = input.Secret ?? string.Empty;
        if (secret.Length > 200)
        {
            errors.Add(new FieldError(nameof(WebhookInput.Secret), Text.T("Common.TooLong", 200)));
        }

        if (hook is null && await c.Db.Webhooks.CountAsync(h => h.RepositoryId == repo.Id, ct) >= MaxPerRepository)
        {
            errors.Add(new FieldError(nameof(WebhookInput.Url), Text.T("Webhooks.TooMany", MaxPerRepository)));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        if (hook is null)
        {
            hook = new Webhook { RepositoryId = repo.Id };
            c.Db.Webhooks.Add(hook);
        }

        hook.Url = url;
        hook.Events = events;
        hook.IsActive = input.IsActive;
        if (input.ClearSecret)
        {
            hook.SecretProtected = null;
        }
        else if (secret.Length > 0)
        {
            var queue = c.Hooks ?? throw new InvalidOperationException("The secret of a webhook needs the queue of the webhooks (DataProtection).");
            hook.SecretProtected = queue.Protect(secret);
        }

        await c.Db.SaveChangesAsync(ct);
        await ActivityLog.AddAsync(c.Db, actor, "webhook", repo.Id, repo.FullName, Address(url), $"{repo.Url}/settings/hooks/edit?id={hook.Id}", ct);
        return (hook.Id, []);
    }

    /// <summary>Deletes a webhook with its deliveries (administrators of the repository).</summary>
    public static async Task<bool> DeleteAsync(GitContext c, Actor actor, RepoView repo, long id, CancellationToken ct = default)
    {
        if (!repo.CanAdmin)
        {
            return false;
        }

        var url = await c.Db.Webhooks.Where(h => h.Id == id && h.RepositoryId == repo.Id).Select(h => h.Url).FirstOrDefaultAsync(ct);
        if (url is null || await c.Db.Webhooks.Where(h => h.Id == id).ExecuteDeleteAsync(ct) == 0)
        {
            return false;
        }

        await ActivityLog.AddAsync(c.Db, actor, "webhook", repo.Id, repo.FullName, Address(url), $"{repo.Url}/settings/hooks", ct);
        return true;
    }

    /// <summary>
    /// Sends a test (also when the webhook is inactive): a push of the last commit of the default branch, or a <c>ping</c> for an empty repository. Answers the id of the
    /// delivery; null when the actor may not.
    /// </summary>
    public static async Task<long?> TestAsync(GitContext c, Actor actor, RepoView repo, long id, CancellationToken ct = default)
    {
        var hook = repo.CanAdmin ? await c.Db.Webhooks.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id && h.RepositoryId == repo.Id, ct) : null;
        if (hook is null)
        {
            return null;
        }

        var dir = c.PathOf(repo.Id);
        var head = repo.IsEmpty ? null : await GitReader.ResolveAsync(dir, "refs/heads/" + repo.DefaultBranch, ct);
        object payload;
        string evt;
        if (head is not null)
        {
            var parent = (await GitReader.CommitAsync(dir, head, ct))?.Parents.FirstOrDefault();
            payload = await WebhookPayloads.PushAsync(c, actor, repo, new RefChange("refs/heads/" + repo.DefaultBranch, parent, head), ct);
            evt = "push";
        }
        else
        {
            payload = await WebhookPayloads.PingAsync(c, actor, repo, hook, ct);
            evt = "ping";
        }

        var ids = await QueueAsync(c, [(hook.Id, hook.Url)], evt, null, payload, isTest: true, ct);
        return ids[0];
    }

    /// <summary>The newest deliveries of a webhook (administrators of the repository).</summary>
    public static async Task<List<DeliveryRow>> DeliveriesAsync(GitContext c, RepoView repo, long hookId, int take, CancellationToken ct = default)
        => !repo.CanAdmin ? [] : await c.Db.WebhookDeliveries.AsNoTracking().Where(d => d.WebhookId == hookId && d.Webhook!.RepositoryId == repo.Id)
            .OrderByDescending(d => d.Id).Take(take)
            .Select(d => new DeliveryRow(d.Id, d.DeliveryId, d.Event, d.Action, d.IsTest, d.State, d.StatusCode, d.DurationMs, d.Error, d.CreateDate, d.DeliveredDate))
            .ToListAsync(ct);

    /// <summary>One delivery with its request and its answer (administrators of the repository).</summary>
    public static async Task<DeliveryView?> DeliveryAsync(GitContext c, RepoView repo, long id, CancellationToken ct = default)
        => !repo.CanAdmin ? null : await c.Db.WebhookDeliveries.AsNoTracking().Where(d => d.Id == id && d.Webhook!.RepositoryId == repo.Id)
            .Select(d => new DeliveryView(d.Id, d.WebhookId, d.DeliveryId, d.Event, d.Action, d.IsTest, d.Url, d.RequestHeaders, d.RequestBody, d.State, d.StatusCode,
                d.ResponseHeaders, d.ResponseBody, d.Error, d.DurationMs, d.CreateDate, d.DeliveredDate))
            .FirstOrDefaultAsync(ct);

    /// <summary>Sends a delivery again (the same payload as a new delivery, to the address the webhook has now). Answers the id of the new delivery.</summary>
    public static async Task<long?> RedeliverAsync(GitContext c, Actor actor, RepoView repo, long id, CancellationToken ct = default)
    {
        var old = repo.CanAdmin
            ? await c.Db.WebhookDeliveries.AsNoTracking().Where(d => d.Id == id && d.Webhook!.RepositoryId == repo.Id)
                .Select(d => new { d.WebhookId, d.Webhook!.Url, d.Event, d.Action, d.IsTest, d.RequestBody }).FirstOrDefaultAsync(ct)
            : null;
        if (old is null)
        {
            return null;
        }

        var delivery = new WebhookDelivery { WebhookId = old.WebhookId, Event = old.Event, Action = old.Action, IsTest = old.IsTest, Url = old.Url, RequestBody = old.RequestBody };
        c.Db.WebhookDeliveries.Add(delivery);
        await c.Db.SaveChangesAsync(ct);
        c.Hooks?.Enqueue(delivery.Id);
        return delivery.Id;
    }

    /// <summary>
    /// The message for an address a webhook may not post to, or null: http or https only, no user in the address (the secret signs instead), and, unless the
    /// installation allows it, no address of the local network.
    /// </summary>
    public static async Task<string?> CheckUrlAsync(AppDbContext db, string url, CancellationToken ct)
    {
        if (url.Length is 0 or > 500 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            return Text.T("Webhooks.Url.Invalid");
        }

        if (uri.UserInfo.Length > 0)
        {
            return Text.T("Webhooks.Url.UserInfo");
        }

        var settings = await SettingsStore.LoadAsync(db, ct);
        if (settings.ImportFromLocalNetwork || IsListedHost(settings.WebhookHosts, url))
        {
            return null;
        }

        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) ? [ip] : await Dns.GetHostAddressesAsync(uri.DnsSafeHost, ct);
        }
        catch (SocketException)
        {
            return Text.T("Webhooks.Url.Host");
        }

        return addresses.Length == 0 || addresses.Any(Repositories.IsLocal) ? Text.T("Webhooks.Url.Local") : null;
    }

    /// <summary>The most hosts of the local network System may list for webhooks.</summary>
    public const int MaxHosts = 50;

    /// <summary>
    /// The hosts of the local network webhooks may post to (System, <see cref="SystemSetting.WebhookHosts"/>): one per line (or by commas or spaces), in lower case,
    /// each once; an address in brackets loses them.
    /// </summary>
    public static List<string> ParseHosts(string? text)
        => (text ?? string.Empty).Split(['\n', '\r', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(h => h.Trim('[', ']').ToLowerInvariant()).Where(h => h.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Is this a host System may list: a name or an address, nothing else (no scheme, no port, no path)?</summary>
    public static bool IsHost(string host) => host.Length <= 253 && Uri.CheckHostName(host) is not UriHostNameType.Unknown and not UriHostNameType.Basic;

    /// <summary>Does an address name a host System lists for webhooks in the local network (its name as it is written in the address, not what it resolves to)?</summary>
    public static bool IsListedHost(string? hosts, string url)
        => !string.IsNullOrWhiteSpace(hosts) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && ParseHosts(hosts).Contains(uri.Host.Trim('[', ']').ToLowerInvariant(), StringComparer.Ordinal);

    /// <summary>The address without its query (a token in it stays out of the log).</summary>
    public static string Address(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Path) : url;

    // ---- fired by the business layer ----

    /// <summary>A push: one delivery per branch or tag that changed.</summary>
    public static async Task PushAsync(GitContext c, Actor actor, long repoId, IReadOnlyList<RefChange> changes, CancellationToken ct)
    {
        try
        {
            var hooks = await HooksAsync(c, repoId, WebhookEvents.Push, ct);
            var refs = changes.Where(x => x.IsBranch || x.IsTag).ToList();
            if (hooks.Count == 0 || refs.Count == 0 || await ViewAsync(c, actor, repoId, ct) is not { } repo)
            {
                return;
            }

            foreach (var change in refs)
            {
                await QueueAsync(c, hooks, "push", null, await WebhookPayloads.PushAsync(c, actor, repo, change, ct), isTest: false, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Forget(c, ex, "push");
        }
    }

    /// <summary>An issue (<c>issues</c>) or a pull request (<c>pull_request</c>) opened, edited, closed, reopened, merged (<c>closed</c>), its head pushed (<c>synchronized</c>).</summary>
    public static async Task IssueAsync(GitContext c, Actor actor, RepoView repo, int number, string action, ApiChanges? changes, CancellationToken ct)
    {
        try
        {
            var isPull = await c.Db.Issues.AsNoTracking().Where(i => i.RepositoryId == repo.Id && i.Number == number).Select(i => (bool?)i.IsPull).FirstOrDefaultAsync(ct);
            if (isPull is null)
            {
                return;
            }

            var kind = isPull.Value ? WebhookEvents.PullRequest : WebhookEvents.Issues;
            var hooks = await HooksAsync(c, repo.Id, kind, ct);
            if (hooks.Count > 0 && await WebhookPayloads.IssueAsync(c, actor, repo, number, action, changes, ct) is { } payload)
            {
                await QueueAsync(c, hooks, isPull.Value ? "pull_request" : "issues", action, payload, isTest: false, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Forget(c, ex, action);
        }
    }

    /// <summary>The same for a repository known by its id (a push to the head of a pull request of another repository).</summary>
    public static async Task IssueAsync(GitContext c, Actor actor, long repoId, int number, string action, CancellationToken ct)
    {
        try
        {
            if (await ViewAsync(c, actor, repoId, ct) is { } repo)
            {
                await IssueAsync(c, actor, repo, number, action, null, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Forget(c, ex, action);
        }
    }

    /// <summary>A comment of an issue or a pull request written (<c>created</c>), changed (<c>edited</c>, with the old text) or deleted (<c>deleted</c>).</summary>
    public static async Task CommentAsync(GitContext c, Actor actor, RepoView repo, int number, long commentId, string action, string? oldBody, CancellationToken ct)
    {
        try
        {
            var hooks = await HooksAsync(c, repo.Id, WebhookEvents.IssueComment, ct);
            if (hooks.Count > 0 && await WebhookPayloads.CommentAsync(c, actor, repo, number, commentId, action, oldBody, ct) is { } payload)
            {
                await QueueAsync(c, hooks, "issue_comment", action, payload, isTest: false, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Forget(c, ex, "issue_comment");
        }
    }

    /// <summary>A check of a commit reported (<c>status</c>).</summary>
    public static async Task StatusAsync(GitContext c, Actor actor, RepoView repo, StatusView status, CancellationToken ct)
    {
        try
        {
            var hooks = await HooksAsync(c, repo.Id, WebhookEvents.Status, ct);
            if (hooks.Count > 0)
            {
                await QueueAsync(c, hooks, "status", null, await WebhookPayloads.StatusAsync(c, actor, repo, status, ct), isTest: false, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Forget(c, ex, "status");
        }
    }

    /// <summary>The active webhooks of a repository that take an event.</summary>
    private static async Task<List<(long Id, string Url)>> HooksAsync(GitContext c, long repoId, WebhookEvents kind, CancellationToken ct)
        => (await c.Db.Webhooks.AsNoTracking().Where(h => h.RepositoryId == repoId && h.IsActive && ((int)h.Events & (int)kind) != 0)
            .Select(h => new { h.Id, h.Url }).ToListAsync(ct)).Select(h => (h.Id, h.Url)).ToList();

    /// <summary>The repository as the actor sees it; as the installation sees it when the actor does not (a push to a fork whose base they do not read).</summary>
    private static async Task<RepoView?> ViewAsync(GitContext c, Actor actor, long repoId, CancellationToken ct)
        => await Repositories.GetAsync(c, actor, repoId, ct) ?? await Repositories.GetAsync(c, Actor.System("webhooks"), repoId, ct);

    /// <summary>Writes one delivery per webhook (the same payload for all) and queues them.</summary>
    private static async Task<List<long>> QueueAsync(GitContext c, IReadOnlyList<(long Id, string Url)> hooks, string evt, string? action, object payload, bool isTest,
        CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(payload, payload.GetType(), ApiShapes.Json);
        var rows = hooks.Select(h => new WebhookDelivery { WebhookId = h.Id, Event = evt, Action = action, IsTest = isTest, Url = h.Url, RequestBody = body }).ToList();
        c.Db.WebhookDeliveries.AddRange(rows);
        try
        {
            await c.Db.SaveChangesAsync(ct);
        }
        catch
        {
            foreach (var row in rows)
            {
                c.Db.Entry(row).State = EntityState.Detached;
            }

            throw;
        }

        foreach (var row in rows)
        {
            c.Hooks?.Enqueue(row.Id);
        }

        return rows.Select(r => r.Id).ToList();
    }

    private static void Forget(GitContext c, Exception ex, string what) => c.Hooks?.Failed(ex, what);

    // ---- delivered by the queue ----

    /// <summary>The signature of a body: HMAC-SHA256 with the secret, in lower-case hex (the headers add <c>sha256=</c> where GitHub does).</summary>
    public static string Sign(string secret, byte[] body) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    /// <summary>
    /// The headers of a delivery: the own ones (<c>X-MatGit-…</c>) and the same under the names of GitHub and Gitea, so receivers written for either understand it;
    /// the signatures only with a secret.
    /// </summary>
    public static List<(string Name, string Value)> Headers(WebhookDelivery delivery, long hookId, string? signature)
    {
        var id = delivery.DeliveryId.ToString();
        var headers = new List<(string, string)>
        {
            ("Content-Type", "application/json"),
            ("User-Agent", $"MatGit-Hookshot/{AppInfo.Version}"),
            ("X-MatGit-Delivery", id),
            ("X-MatGit-Event", delivery.Event),
            ("X-MatGit-Hook-ID", hookId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("X-GitHub-Delivery", id),
            ("X-GitHub-Event", delivery.Event),
            ("X-GitHub-Hook-ID", hookId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("X-Gitea-Delivery", id),
            ("X-Gitea-Event", delivery.Event),
            ("X-Gitea-Event-Type", delivery.Event),
        };
        if (signature is not null)
        {
            headers.Add(("X-MatGit-Signature-256", "sha256=" + signature));
            headers.Add(("X-Hub-Signature-256", "sha256=" + signature));
            headers.Add(("X-Gitea-Signature", signature));
        }

        return headers;
    }

    /// <summary>
    /// Sends one delivery (the queue calls it): claims it (so it never goes out twice), posts it signed, keeps the answer (its status, its headers, the start of its
    /// body, how long it took) and notes it at the webhook. No redirect is followed; an address of the local network is refused unless the installation allows it.
    /// </summary>
    public static async Task DeliverAsync(GitContext c, WebhookQueue queue, long deliveryId, CancellationToken ct)
    {
        var claimed = await c.Db.WebhookDeliveries.Where(d => d.Id == deliveryId && d.State == DeliveryState.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, DeliveryState.Sending), ct);
        if (claimed == 0)
        {
            return;
        }

        var delivery = await c.Db.WebhookDeliveries.Include(d => d.Webhook).FirstOrDefaultAsync(d => d.Id == deliveryId, ct);
        if (delivery?.Webhook is not { } hook)
        {
            return;
        }

        var body = Encoding.UTF8.GetBytes(delivery.RequestBody);
        var secret = queue.Unprotect(hook.SecretProtected);
        var headers = Headers(delivery, hook.Id, secret is null ? null : Sign(secret, body));
        delivery.RequestHeaders = string.Join('\n', headers.Select(h => $"{h.Name}: {h.Value}"));
        var settings = await SettingsStore.LoadAsync(c.Db, ct);
        var allowLocal = settings.ImportFromLocalNetwork || IsListedHost(settings.WebhookHosts, delivery.Url);
        var watch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, delivery.Url) { Content = new ByteArrayContent(body) };
            foreach (var (name, value) in headers)
            {
                if (name == "Content-Type")
                {
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                }
                else
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }
            }

            using var response = await (allowLocal ? queue.Open : queue.Guarded).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            delivery.StatusCode = (int)response.StatusCode;
            delivery.ResponseHeaders = string.Join('\n', response.Headers.Concat(response.Content.Headers).Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));
            delivery.ResponseBody = await StartOfAsync(response, ct);
            delivery.State = response.IsSuccessStatusCode ? DeliveryState.Succeeded : DeliveryState.Failed;
        }
        catch (Exception ex) when (Is<LocalNetworkRefusedException>(ex))
        {
            delivery.State = DeliveryState.Failed;
            delivery.Error = "local-network";
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException && !ct.IsCancellationRequested)
        {
            delivery.State = DeliveryState.Failed;
            delivery.Error = "timeout";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            delivery.State = DeliveryState.Failed;
            delivery.Error = Cut(ex.GetBaseException().Message, 500);
        }

        delivery.DurationMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds);
        delivery.DeliveredDate = DateTime.UtcNow;

        // the webhook first: once a delivery reads as done, its webhook says so too
        await c.Db.Webhooks.Where(h => h.Id == hook.Id).ExecuteUpdateAsync(s => s
            .SetProperty(h => h.LastDeliveryDate, delivery.DeliveredDate)
            .SetProperty(h => h.LastState, delivery.State)
            .SetProperty(h => h.LastStatusCode, delivery.StatusCode), CancellationToken.None);
        await c.Db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>The deliveries older than <see cref="KeepDays"/> go (the housekeeping).</summary>
    public static Task<int> CleanUpAsync(AppDbContext db, DateTime now, CancellationToken ct)
    {
        var before = now.AddDays(-KeepDays);
        return db.WebhookDeliveries.Where(d => d.CreateDate < before).ExecuteDeleteAsync(ct);
    }

    private static async Task<string> StartOfAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxResponse];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return new UTF8Encoding(false, false).GetString(buffer, 0, read);
    }

    private static bool Is<T>(Exception? ex)
        where T : Exception
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is T)
            {
                return true;
            }
        }

        return false;
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}
