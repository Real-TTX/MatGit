using System.Net;
using System.Security.Cryptography;
using MatGit.Data;
using MatGit.Services.Mail;
using MatPlatform;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Services.Git;

/// <summary>A key sshd asks about (<c>%t %k</c> of <c>AuthorizedKeysCommand</c>).</summary>
public sealed record SshKeyQuery(string? Type, string? Key);

/// <summary>A key that signed in and what its client asked for (<c>SSH_ORIGINAL_COMMAND</c>, empty for a shell).</summary>
public sealed record SshServeQuery(long Key, string? Command);

/// <summary>
/// The end of a push: the ticket of <see cref="SshServeAnswer"/> and what git's post-receive wrote (<see cref="SshServer.PostReceive"/>); null or empty when it did
/// not run, then the refs are compared.
/// </summary>
public sealed record SshDoneQuery(string? Ticket, string? Updates = null);

/// <summary>What the helper runs: git's <paramref name="Service"/> in <paramref name="Dir"/>, or nothing and <paramref name="Message"/> for the client.</summary>
public sealed record SshServeAnswer(bool Ok, string? Message, string? Service = null, string? Dir = null, string? Git = null, string? Config = null, string? Ticket = null,
    string? Rules = null);

/// <summary>
/// What the SSH helper asks the app (<see cref="SshHelper"/>; never a browser): which key signs in (<c>/internal/ssh/keys</c>), may it run git there
/// (<c>/internal/ssh/serve</c>: <see cref="Repositories.FindAsync"/> and <see cref="RepoView.CanWrite"/>, like git over HTTP), and a push is done
/// (<c>/internal/ssh/done</c>: <see cref="PushEvents.AfterChangeAsync"/>). Only on a loopback address of the app (the local address, which no forwarded header
/// changes) and with the secret of this start; anything else is 404.
/// </summary>
public static class SshEndpoints
{
    public const string SecretHeader = "X-MatGit-Ssh";

    private sealed record PushTicket(long RepoId, string FullName, Actor Actor, Dictionary<string, string> Before);

    public static void MapSsh(this WebApplication app)
    {
        app.MapPost("/internal/ssh/keys", KeysAsync).AllowAnonymous().DisableAntiforgery();
        app.MapPost("/internal/ssh/serve", ServeAsync).AllowAnonymous().DisableAntiforgery();
        app.MapPost("/internal/ssh/done", DoneAsync).AllowAnonymous().DisableAntiforgery();
    }

    private static async Task<IResult> KeysAsync(HttpContext http, SshServer ssh, AppDbContext db)
    {
        if (!Allowed(http, ssh))
        {
            return Results.NotFound();
        }

        var query = await http.Request.ReadFromJsonAsync<SshKeyQuery>(http.RequestAborted);
        var found = await SshKeys.FindForSignInAsync(db, query?.Type, query?.Key, http.RequestAborted);
        return Results.Text(found is { } f ? ssh.AuthorizedLine(f.Id, f.Key) + "\n" : string.Empty, "text/plain");
    }

    private static async Task<IResult> ServeAsync(HttpContext http, SshServer ssh, AppDbContext db, IMemoryCache cache, CurrentUser me)
    {
        if (!Allowed(http, ssh))
        {
            return Results.NotFound();
        }

        var ct = http.RequestAborted;
        var query = await http.Request.ReadFromJsonAsync<SshServeQuery>(ct);
        var actor = query is null ? null : await SshKeys.AuthenticateAsync(db, query.Key, ct);
        if (actor is null)
        {
            return Refuse("This key is not known (any more).");
        }

        me.ActingUserId = actor.UserId;
        if (string.IsNullOrWhiteSpace(query!.Command))
        {
            return Refuse($"Hi {actor.Name}! Your key signed you in, but MatGit offers git only, no shell.");
        }

        if (GitProtocol.ParseSshCommand(query.Command) is not { } command)
        {
            return Refuse("MatGit runs git only: git-upload-pack and git-receive-pack of a repository (owner/repository.git).");
        }

        var c = await ContextAsync(http, db);
        var found = await Repositories.FindAsync(c, actor, command.Owner, command.Repository, ct);
        if (found is null)
        {
            return Refuse("Repository not found.");
        }

        if (command.IsPush && !found.CanWrite)
        {
            return Refuse(actor.ReadOnly ? "This key only reads: clone, fetch and pull." : found.IsArchived ? "The repository is archived: it is read only." : "You may not push to this repository.");
        }

        var dir = c.PathOf(found.Id);
        string? ticket = null;
        string? rules = null;
        if (command.IsPush)
        {
            // what the push changed comes from git's post-receive (/done); the refs of now are the fallback when the hook did not run
            ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            cache.Set(TicketKey(ticket), new PushTicket(found.Id, found.FullName, actor, await GitReader.RefSnapshotAsync(dir, ct)), TimeSpan.FromHours(12));

            // the branch rules go to git's pre-receive, as over HTTP
            rules = await BranchRules.HookRulesAsync(db, found.Id, ct);
        }

        return Results.Json(new SshServeAnswer(true, null, command.Service, dir, GitCli.Executable, GitCli.GlobalConfig, ticket, rules));
    }

    private static async Task<IResult> DoneAsync(HttpContext http, SshServer ssh, AppDbContext db, IMemoryCache cache, CurrentUser me, ILoggerFactory logs)
    {
        if (!Allowed(http, ssh))
        {
            return Results.NotFound();
        }

        var query = await http.Request.ReadFromJsonAsync<SshDoneQuery>(http.RequestAborted);
        if (query?.Ticket is not { Length: 32 } key || !cache.TryGetValue(TicketKey(key), out PushTicket? ticket) || ticket is null)
        {
            return Results.NotFound();
        }

        cache.Remove(TicketKey(key));
        me.ActingUserId = ticket.Actor.UserId;
        var c = await ContextAsync(http, db);
        try
        {
            var changes = query.Updates is { Length: > 0 } updates
                ? PushEvents.FromPostReceive(updates)
                : PushEvents.Between(ticket.Before, await GitReader.RefSnapshotAsync(c.PathOf(ticket.RepoId), CancellationToken.None));
            await PushEvents.AfterChangeAsync(c, ticket.Actor, ticket.RepoId, changes, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logs.CreateLogger("MatGit.Push").LogWarning(ex, "After the push over SSH to {Repository}", ticket.FullName);
        }

        return Results.Ok();
    }

    /// <summary>Only the helper: a connection to a loopback address of the app (not changed by forwarded headers) with the secret of this start.</summary>
    private static bool Allowed(HttpContext http, SshServer ssh)
    {
        var local = http.Connection.LocalIpAddress;
        if (local is null)
        {
            return false;
        }

        if (local.IsIPv4MappedToIPv6)
        {
            local = local.MapToIPv4();
        }

        return IPAddress.IsLoopback(local) && ssh.IsSecret(http.Request.Headers[SecretHeader].ToString());
    }

    /// <summary>
    /// The context of the business layer. The request is the helper's, on the loopback address, so the links of webhooks and mails take the public address, else the
    /// one an administrator last opened MatGit at (<see cref="Instance.BackgroundBaseUrlAsync"/>).
    /// </summary>
    private static async Task<GitContext> ContextAsync(HttpContext http, AppDbContext db)
    {
        var services = http.RequestServices;
        return new GitContext(db, services.GetRequiredService<RepositoryStore>(), services.GetRequiredService<MailService>(), await Instance.BackgroundBaseUrlAsync(db, http),
            services.GetRequiredService<Hooks.WebhookQueue>(), await services.GetRequiredService<SshServer>().AddressAsync(db, http.RequestAborted));
    }

    private static IResult Refuse(string message) => Results.Json(new SshServeAnswer(false, message));

    private static string TicketKey(string ticket) => "ssh-push:" + ticket;
}
