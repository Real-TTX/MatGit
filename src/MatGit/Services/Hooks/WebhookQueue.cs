using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using MatGit.Data;
using MatGit.Services.Git;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MatGit.Services.Hooks;

/// <summary>A connection the webhooks may not make: an address of the local network while the installation does not allow it (Administration → System).</summary>
public sealed class LocalNetworkRefusedException(string host) : Exception($"{host} is an address of the local network.");

/// <summary>
/// The deliveries of the webhooks go out in the background, like the mail (<see cref="MatGit.Services.Mail.MailService"/>), so a push or a page never waits for a receiver and a
/// receiver that is down never breaks one. A delivery is written to the database first (<see cref="Webhooks"/>), then its id is queued; a few workers send them
/// (<see cref="Hooks.Webhooks.DeliverAsync"/>). What waits when the app stops goes out when it starts again; a full queue loses nothing either: every two minutes the
/// deliveries still waiting are queued again (a delivery is claimed before it is sent, so it never goes out twice).
/// The secrets are protected here with DataProtection (the keys of the volume, like the cookie). Two HTTP clients: one that never connects to an address of the
/// local network (it checks every address it connects to, after the name is resolved, so a name that changes its address cannot get round it), and one for the
/// installations that allow it. Neither follows a redirect or a proxy.
/// </summary>
public sealed class WebhookQueue : BackgroundService
{
    /// <summary>How many deliveries are sent at the same time.</summary>
    public const int Workers = 4;

    /// <summary>How long a receiver has to answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Channel<long> _queue = Channel.CreateBounded<long>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.Wait });
    private readonly IServiceScopeFactory _scopes;
    private readonly IDataProtector _protector;
    private readonly ILogger<WebhookQueue> _logger;

    public WebhookQueue(IServiceScopeFactory scopes, IDataProtectionProvider protection, ILogger<WebhookQueue> logger)
    {
        _scopes = scopes;
        _protector = protection.CreateProtector("MatGit.Webhooks.Secret");
        _logger = logger;
        Guarded = new HttpClient(Handler(guarded: true)) { Timeout = Timeout };
        Open = new HttpClient(Handler(guarded: false)) { Timeout = Timeout };
    }

    /// <summary>The client that never connects to an address of the local network.</summary>
    public HttpClient Guarded { get; }

    /// <summary>The client that connects anywhere (the installation allows the local network).</summary>
    public HttpClient Open { get; }

    /// <summary>The secret as it is kept (only this app reads it back).</summary>
    public string Protect(string secret) => _protector.Protect(secret);

    /// <summary>The secret of a kept value; null when there is none or the keys that protected it are gone.</summary>
    public string? Unprotect(string? kept)
    {
        if (string.IsNullOrEmpty(kept))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(kept);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Queues a delivery that is in the database. A full queue drops nothing: the delivery waits there and is queued again later.</summary>
    public void Enqueue(long deliveryId) => _queue.Writer.TryWrite(deliveryId);

    /// <summary>A payload could not be made (the event itself happened; only its webhooks miss it).</summary>
    public void Failed(Exception ex, string what) => _logger.LogWarning(ex, "The webhooks of {Event} could not be prepared.", what);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecoverAsync(stoppingToken);
            var workers = Enumerable.Range(0, Workers).Select(_ => WorkAsync(stoppingToken)).ToList();
            workers.Add(SweepAsync(stoppingToken));
            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException)
        {
            // the app stops
        }
    }

    /// <summary>After a start: what was being sent when the app stopped failed (it may have arrived), what waits is queued.</summary>
    private async Task RecoverAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.WebhookDeliveries.Where(d => d.State == DeliveryState.Sending)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, DeliveryState.Failed).SetProperty(d => d.Error, "interrupted"), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The deliveries of the webhooks could not be recovered.");
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var since = DateTime.UtcNow.AddDays(-1);
                var waiting = await db.WebhookDeliveries.AsNoTracking().Where(d => d.State == DeliveryState.Pending && d.CreateDate > since)
                    .OrderBy(d => d.Id).Select(d => d.Id).Take(500).ToListAsync(ct);
                foreach (var id in waiting)
                {
                    Enqueue(id);
                }

                // what waited a whole day goes no more
                await db.WebhookDeliveries.Where(d => d.State == DeliveryState.Pending && d.CreateDate <= since)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, DeliveryState.Failed).SetProperty(d => d.Error, "expired"), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The waiting deliveries of the webhooks could not be read.");
            }

            await Task.Delay(TimeSpan.FromMinutes(2), ct);
        }
    }

    private async Task WorkAsync(CancellationToken ct)
    {
        await foreach (var id in _queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var services = scope.ServiceProvider;
                var c = new GitContext(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<RepositoryStore>(), Hooks: this);
                await Webhooks.DeliverAsync(c, this, id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The delivery {Delivery} of a webhook failed.", id);
            }
        }
    }

    private static SocketsHttpHandler Handler(bool guarded) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = Timeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = guarded ? ConnectOutsideAsync : null,
    };

    /// <summary>Connects to the addresses of the name, but only when none of them is one of the local network.</summary>
    private static async ValueTask<Stream> ConnectOutsideAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0 || addresses.Any(Repositories.IsLocal))
        {
            throw new LocalNetworkRefusedException(host);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public override void Dispose()
    {
        Guarded.Dispose();
        Open.Dispose();
        base.Dispose();
    }
}
