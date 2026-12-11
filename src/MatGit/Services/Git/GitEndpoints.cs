using System.IO.Compression;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Mail;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Services.Git;

/// <summary>
/// The addresses that are not pages: git over HTTP (<c>/owner/repo.git/info/refs</c>, <c>git-upload-pack</c>, <c>git-receive-pack</c>), raw files and archives of a
/// ref, and the answers of the search fields (<c>/live/…</c>). Every one asks the business layer who may do what (<see cref="Repositories.FindAsync"/>,
/// <see cref="RepoView.CanWrite"/>); a repository the caller may not read is 404, or 401 for a caller without credentials, so git asks for them.
/// </summary>
public static class GitEndpoints
{
    public static void MapGit(this WebApplication app)
    {
        app.MapGet("/{owner}/{repo}/info/refs", InfoRefsAsync).AllowAnonymous().DisableAntiforgery();
        app.MapPost("/{owner}/{repo}/git-upload-pack", (HttpContext http, string owner, string repo) => ServiceAsync(http, owner, repo, GitProtocol.UploadPack))
            .AllowAnonymous().DisableAntiforgery();
        app.MapPost("/{owner}/{repo}/git-receive-pack", (HttpContext http, string owner, string repo) => ServiceAsync(http, owner, repo, GitProtocol.ReceivePack))
            .AllowAnonymous().DisableAntiforgery();
        app.MapGet("/{owner}/{repo}/raw/{**path}", RawAsync).AllowAnonymous();
        app.MapGet("/{owner}/{repo}/archive/{**file}", ArchiveAsync).AllowAnonymous();
        app.MapGet("/live/suggest", SuggestAsync).AllowAnonymous();
        app.MapGet("/live/people", PeopleAsync);
    }

    /// <summary>The context of the business layer for a request, and the actor: the signed-in person, else the person of HTTP Basic, else nobody.</summary>
    private static async Task<(GitContext Context, Actor Actor, bool Tried, bool SignInRequired)> ResolveAsync(HttpContext http, bool basic)
    {
        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var c = new GitContext(db, services.GetRequiredService<RepositoryStore>(), services.GetRequiredService<MailService>(), await Instance.BaseUrlAsync(db, http),
            services.GetRequiredService<Hooks.WebhookQueue>(), await services.GetRequiredService<SshServer>().AddressAsync(db, http.RequestAborted));
        var me = services.GetRequiredService<CurrentUser>();
        var actor = me.Actor;
        var tried = false;
        if (!actor.IsSignedIn && basic)
        {
            (actor, tried) = await GitAuth.AuthenticateAsync(http, db, services.GetRequiredService<PasswordService>(), services.GetRequiredService<IMemoryCache>(), http.RequestAborted);
            me.ActingUserId = actor.UserId;
        }

        var settings = await SettingsStore.LoadAsync(db, http.RequestAborted);
        return (c, actor, tried, settings.RequireSignIn && !actor.IsSignedIn);
    }

    private static async Task<IResult> InfoRefsAsync(HttpContext http, string owner, string repo, string? service)
    {
        if (!GitProtocol.IsService(service))
        {
            return Results.Text("Only the smart HTTP protocol of git is served (service=git-upload-pack or git-receive-pack).\n", "text/plain", statusCode: 403);
        }

        var (c, actor, _, signIn) = await ResolveAsync(http, basic: true);
        var found = signIn ? null : await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (Refuse(http, actor, found, service!) is { } refused)
        {
            return refused;
        }

        await GitProtocol.AdvertiseAsync(http, c.PathOf(found!.Id), service!, http.RequestAborted);
        return Results.Empty;
    }

    private static async Task<IResult> ServiceAsync(HttpContext http, string owner, string repo, string service)
    {
        var (c, actor, _, signIn) = await ResolveAsync(http, basic: true);
        var found = signIn ? null : await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (Refuse(http, actor, found, service) is { } refused)
        {
            return refused;
        }

        var dir = c.PathOf(found!.Id);
        if (service == GitProtocol.UploadPack)
        {
            await GitProtocol.ServeAsync(http, dir, service, http.RequestAborted);
            return Results.Empty;
        }

        var before = await GitReader.RefSnapshotAsync(dir, http.RequestAborted);
        var rules = await BranchRules.HookRulesAsync(c.Db, found.Id, http.RequestAborted);
        await GitProtocol.ServeAsync(http, dir, service, http.RequestAborted, c.Store.Hooks, rules);

        // what the push changed is read from the refs, after git is done: the answer has gone out already, so this never makes the client wait
        var changes = PushEvents.Between(before, await GitReader.RefSnapshotAsync(dir, CancellationToken.None));
        try
        {
            await PushEvents.AfterChangeAsync(c, actor, found.Id, changes, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("MatGit.Push").LogWarning(ex, "After the push to {Repository}", found.FullName);
        }

        return Results.Empty;
    }

    /// <summary>401 (credentials wanted), 404 (not there for the caller) or 403 (read but not write), or null when the service may run.</summary>
    private static IResult? Refuse(HttpContext http, Actor actor, RepoView? repo, string service)
    {
        var write = service == GitProtocol.ReceivePack;
        if (repo is null)
        {
            return actor.IsSignedIn ? Results.Text("Repository not found\n", "text/plain", statusCode: 404) : GitAuth.Challenge(http);
        }

        if (!write)
        {
            return null;
        }

        if (repo.CanWrite)
        {
            return null;
        }

        if (!actor.IsSignedIn)
        {
            return GitAuth.Challenge(http);
        }

        return Results.Text(repo.IsArchived ? "The repository is archived: it is read only.\n" : "You may not push to this repository.\n", "text/plain", statusCode: 403);
    }

    /// <summary>A file as it is (<c>/owner/repo/raw/main/docs/a.png</c>): pictures with their type, text as plain text, anything else to download; never run by the browser.</summary>
    private static async Task<IResult> RawAsync(HttpContext http, string owner, string repo, string? path)
    {
        var (c, actor, _, signIn) = await ResolveAsync(http, basic: true);
        var found = signIn ? null : await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var at = found is null ? null : await CodeBrowser.ResolveAsync(c, found, path, http.RequestAborted);
        var entry = at is null || at.Path.Length == 0 ? null : await CodeBrowser.EntryAsync(c, found!, at, http.RequestAborted);
        if (entry is not { Kind: GitEntryKind.File or GitEntryKind.Link })
        {
            return Results.NotFound();
        }

        var name = entry.Name;
        var type = ContentTypeOf(name);
        var dir = c.PathOf(found!.Id);
        if (type is null)
        {
            var (head, _, _) = await GitReader.BlobAsync(dir, entry.ObjectId, 8000, http.RequestAborted);
            type = GitReader.IsBinary(head) ? "application/octet-stream" : "text/plain; charset=utf-8";
        }

        var headers = http.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; sandbox";
        headers.XContentTypeOptions = "nosniff";
        headers.CacheControl = at!.Kind == RefKind.Commit ? "private, max-age=86400" : "private, max-age=60";
        headers.ETag = $"\"{entry.ObjectId}\"";
        if (http.Request.Headers.IfNoneMatch.ToString() == $"\"{entry.ObjectId}\"")
        {
            return Results.StatusCode(304);
        }

        http.Response.ContentType = type;
        http.Response.ContentLength = entry.Size;
        if (type == "application/octet-stream")
        {
            headers.ContentDisposition = $"attachment; filename=\"{SafeFileName(name)}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}";
        }

        await GitReader.CopyBlobAsync(dir, entry.ObjectId, http.Response.Body, http.RequestAborted);
        return Results.Empty;
    }

    /// <summary>An archive of a ref: <c>/owner/repo/archive/main.zip</c> or <c>…/v1.0.tar.gz</c>, everything in a folder named after the repository and the ref.</summary>
    private static async Task<IResult> ArchiveAsync(HttpContext http, string owner, string repo, string? file)
    {
        var name = file ?? string.Empty;
        var zip = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        var tgz = name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase);
        if (!zip && !tgz)
        {
            return Results.NotFound();
        }

        var (c, actor, _, signIn) = await ResolveAsync(http, basic: true);
        var found = signIn ? null : await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var refName = name[..^(zip ? 4 : 7)];
        var at = found is null ? null : await CodeBrowser.ResolveAsync(c, found, refName, http.RequestAborted);
        if (at is null || at.Path.Length > 0)
        {
            return Results.NotFound();
        }

        var folder = SafeFileName($"{found!.Name}-{at.Ref.Replace('/', '-')}");
        http.Response.ContentType = zip ? "application/zip" : "application/gzip";
        http.Response.Headers.ContentDisposition = $"attachment; filename=\"{folder}{(zip ? ".zip" : ".tar.gz")}\"";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var args = new List<string> { "archive", "--format=" + (zip ? "zip" : "tar"), $"--prefix={folder}/", "--end-of-options", at.Commit };
        if (zip)
        {
            await GitCli.StreamAsync(c.PathOf(found.Id), args, null, http.Response.Body, http.RequestAborted);
        }
        else
        {
            await using var gzip = new GZipStream(http.Response.Body, CompressionLevel.Fastest, leaveOpen: true);
            await GitCli.StreamAsync(c.PathOf(found.Id), args, null, gzip, http.RequestAborted);
        }

        return Results.Empty;
    }

    /// <summary>The search of the header bar (SHELL-20): repositories and owners while typing, in the shape of the toolkit's search.</summary>
    private static async Task<IResult> SuggestAsync(HttpContext http, string? q, int? limit)
    {
        var (c, actor, _, signIn) = await ResolveAsync(http, basic: false);
        var text = (q ?? string.Empty).Trim();
        if (signIn || text.Length == 0)
        {
            return Results.Json(new { groups = Array.Empty<object>() });
        }

        var max = Math.Clamp(limit ?? 8, 1, 20);
        var repos = await Repositories.SuggestAsync(c, actor, text, max, http.RequestAborted);
        var (owners, _, _) = await Owners.ListAsync(c.Db, actor, OwnerKind.User, text, "name", false, 1, 4, http.RequestAborted);
        var (orgs, _, _) = await Owners.ListAsync(c.Db, actor, OwnerKind.Organization, text, "name", false, 1, 4, http.RequestAborted);
        var groups = new List<object>();
        if (repos.Count > 0)
        {
            groups.Add(new
            {
                name = Text.T("Repos.Title"),
                items = repos.Select(r => new { title = r.FullName, text = r.Description ?? string.Empty, href = r.Url, icon = r.IsPrivate ? "lock" : "repo", kind = "repository", id = r.Id }),
            });
        }

        var people = owners.Concat(orgs).Take(6).ToList();
        if (people.Count > 0)
        {
            groups.Add(new
            {
                name = Text.T("Explore.People"),
                items = people.Select(o => new { title = o.Name, text = o.DisplayName == o.Name ? string.Empty : o.DisplayName, href = "/" + o.Name, icon = o.Kind == OwnerKind.User ? "user" : "users", kind = "owner", id = o.Id }),
            });
        }

        return Results.Json(new { groups });
    }

    /// <summary>The people for a select picker (FORM-25): the name as the value, the display name as the description.</summary>
    private static async Task<IResult> PeopleAsync(HttpContext http, string? q, int? page)
    {
        var (c, actor, _, _) = await ResolveAsync(http, basic: false);
        var found = await People.SuggestAsync(c.Db, actor, q ?? string.Empty, 20, http.RequestAborted);
        return Results.Json(new { items = found.Select(p => new { value = p.Name, name = p.Name, description = p.DisplayName }), more = false });
    }

    /// <summary>The content type of a file by its name, for the types that are shown as they are; null for the others (the content decides).</summary>
    private static string? ContentTypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".avif" => "image/avif",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/octet-stream",
        _ => null,
    };

    private static string SafeFileName(string name) => new(name.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray());
}
