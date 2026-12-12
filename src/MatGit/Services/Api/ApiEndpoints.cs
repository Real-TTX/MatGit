using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using MatGit.Services.Mail;
using Microsoft.Extensions.Caching.Memory;

namespace MatGit.Services.Api;

/// <summary>A call of the REST API: the context of the business layer and who calls.</summary>
public sealed record ApiCall(GitContext Context, Actor Actor);

/// <summary>
/// The REST API under <c>/api/v1</c>, modelled on the Gitea API (paths, parameters, JSON shapes: <see cref="ApiShapes"/>), so tools written for Gitea such as
/// <c>tea</c> work with MatGit: the person (<c>/user</c>), repositories (list, search, get, create, delete), branches, labels, issues (list, get, create, change,
/// comments) and pull requests (list, get). <c>/api</c> itself is the platform contract (MatPlatform) and is not touched.
/// Who calls: an access token (<c>Authorization: token mgt_…</c> or <c>Bearer mgt_…</c>), HTTP Basic (user and token or password, as for git), or the browser that is
/// signed in, for reading only (a change needs a token, so no other site can make the browser change anything). A token that only reads never changes anything.
/// Every call goes through the business layer, which checks <see cref="Permissions"/>: what the caller may not read is 404, what they may read but not change 403.
/// </summary>
public static class ApiEndpoints
{
    public const string Prefix = "/api/v1";

    public const int DefaultLimit = 30;

    public const int MaxLimit = 50;

    /// <summary>The version of the Gitea API this one follows (<c>/version</c>: tools such as the Gitea SDK check it before they use a feature).</summary>
    public const string GiteaVersion = "1.22.0";

    private const string CallKey = "MatGit.Api";

    private const string SourceKey = "MatGit.Api.Source";

    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup(Prefix).AllowAnonymous().DisableAntiforgery().AddEndpointFilter(AuthenticateAsync);

        api.MapGet("/version", () => Json(new ApiVersion($"{GiteaVersion}+matgit-{AppInfo.Version}")));
        api.MapGet("/user", Typed(MeAsync));
        api.MapGet("/user/repos", Typed(MyRepositoriesAsync));
        api.MapPost("/user/repos", Typed(http => CreateRepositoryAsync(http, null)));
        api.MapGet("/users/{username}", UserAsync);
        api.MapGet("/users/{username}/repos", OwnerRepositoriesAsync);
        api.MapGet("/orgs/{username}/repos", OwnerRepositoriesAsync);
        api.MapPost("/orgs/{org}/repos", (HttpContext http, string org) => CreateRepositoryAsync(http, org));
        api.MapGet("/repos/search", Typed(SearchAsync));
        api.MapGet("/repos/{owner}/{repo}", RepositoryAsync);
        api.MapDelete("/repos/{owner}/{repo}", DeleteRepositoryAsync);
        api.MapGet("/repos/{owner}/{repo}/branches", BranchesAsync);
        api.MapGet("/repos/{owner}/{repo}/branches/{**branch}", BranchAsync);
        api.MapPost("/repos/{owner}/{repo}/statuses/{sha}", CreateStatusAsync);
        api.MapGet("/repos/{owner}/{repo}/statuses/{sha}", (HttpContext http, string owner, string repo, string sha) => StatusesAsync(http, owner, repo, sha));
        api.MapGet("/repos/{owner}/{repo}/commits/{reference}/statuses", (HttpContext http, string owner, string repo, string reference) => StatusesAsync(http, owner, repo, reference));
        api.MapGet("/repos/{owner}/{repo}/commits/{reference}/status", CombinedStatusAsync);
        api.MapGet("/repos/{owner}/{repo}/labels", LabelsAsync);
        api.MapGet("/repos/{owner}/{repo}/issues", IssuesAsync);
        api.MapPost("/repos/{owner}/{repo}/issues", CreateIssueAsync);
        api.MapGet("/repos/{owner}/{repo}/issues/{index:int}", IssueAsync);
        api.MapMethods("/repos/{owner}/{repo}/issues/{index:int}", [HttpMethods.Patch], EditIssueAsync);
        api.MapGet("/repos/{owner}/{repo}/issues/{index:int}/comments", CommentsAsync);
        api.MapPost("/repos/{owner}/{repo}/issues/{index:int}/comments", CreateCommentAsync);
        api.MapGet("/repos/{owner}/{repo}/pulls", PullsAsync);
        api.MapGet("/repos/{owner}/{repo}/pulls/{index:int}", PullAsync);

        // anything else of the API: a 404 as JSON (not the page of the app)
        api.Map("/{**rest}", () => Error(StatusCodes.Status404NotFound, Text.T("Api.NotFound")));
    }

    /// <summary>
    /// A handler that takes only the request, as a <see cref="Delegate"/>: else it would be taken for a <see cref="RequestDelegate"/>, and its answer would be dropped.
    /// </summary>
    private static Delegate Typed(Func<HttpContext, Task<IResult>> handler) => handler;

    // ---- who calls ----

    /// <summary>Finds the caller before every endpoint and refuses what they may not do at all (a wrong token, a change without one, a change with a read-only token).</summary>
    private static async ValueTask<object?> AuthenticateAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var me = services.GetRequiredService<CurrentUser>();
        var write = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method);
        var header = http.Request.Headers.Authorization.ToString();
        var actor = Actor.Anonymous;
        if (SourceToken(header) is { } sourceToken)
        {
            // a check source (mgc_…): it only reports checks (POST …/statuses/{sha}); which repository and which checks is the business layer's question
            if (await CheckSources.AuthenticateAsync(db, sourceToken, http.RequestAborted) is not { } source)
            {
                return Error(StatusCodes.Status401Unauthorized, Text.T("Api.Unauthorized"));
            }

            if (!HttpMethods.IsPost(http.Request.Method) || !IsStatusPath(http.Request.Path))
            {
                return Error(StatusCodes.Status403Forbidden, Text.T("Api.SourceOnlyStatuses"));
            }

            http.Items[SourceKey] = source;
            var sourceContext = new GitContext(db, services.GetRequiredService<RepositoryStore>(), services.GetRequiredService<MailService>(),
                await Instance.BaseUrlAsync(db, http), services.GetRequiredService<WebhookQueue>(), null);
            http.Items[CallKey] = new ApiCall(sourceContext, Actor.Anonymous);
            return await next(context);
        }

        if (header.Length > 0)
        {
            if (await CredentialsAsync(http, db, header) is not { } found)
            {
                return Error(StatusCodes.Status401Unauthorized, Text.T("Api.Unauthorized"));
            }

            actor = found;
        }
        else if (!write)
        {
            actor = me.Actor;
        }

        me.ActingUserId = actor.UserId;
        var open = http.Request.Path.Equals(Prefix + "/version", StringComparison.OrdinalIgnoreCase);
        if (!actor.IsSignedIn && !open && (write || (await SettingsStore.LoadAsync(db, http.RequestAborted)).RequireSignIn))
        {
            return Error(StatusCodes.Status401Unauthorized, Text.T("Api.Unauthorized"));
        }

        if (write && actor.ReadOnly)
        {
            return Error(StatusCodes.Status403Forbidden, Text.T("Api.ReadOnly"));
        }

        var c = new GitContext(db, services.GetRequiredService<RepositoryStore>(), services.GetRequiredService<MailService>(), await Instance.BaseUrlAsync(db, http),
            services.GetRequiredService<WebhookQueue>(), await services.GetRequiredService<SshServer>().AddressAsync(db, http.RequestAborted));
        http.Items[CallKey] = new ApiCall(c, actor);
        return await next(context);
    }

    /// <summary>The person of the header: <c>token mgt_…</c>, <c>Bearer mgt_…</c> or HTTP Basic; null when it names nobody. A known token is kept a minute.</summary>
    private static async Task<Actor?> CredentialsAsync(HttpContext http, AppDbContext db, string header)
    {
        var space = header.IndexOf(' ');
        var scheme = space < 0 ? header : header[..space];
        var value = space < 0 ? string.Empty : header[(space + 1)..].Trim();
        var services = http.RequestServices;
        var cache = services.GetRequiredService<IMemoryCache>();
        if (scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase))
        {
            var (basic, _) = await GitAuth.AuthenticateAsync(http, db, services.GetRequiredService<PasswordService>(), cache, http.RequestAborted);
            return basic.IsSignedIn ? basic : null;
        }

        if (!(scheme.Equals("token", StringComparison.OrdinalIgnoreCase) || scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            || !value.StartsWith(AccessTokens.Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var key = "apiauth:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        if (cache.TryGetValue(key, out Actor? known) && known is not null)
        {
            return known;
        }

        var actor = await AccessTokens.AuthenticateAsync(db, value, http.RequestAborted);
        if (actor is not null)
        {
            cache.Set(key, actor, TimeSpan.FromMinutes(1));
        }

        return actor;
    }

    private static ApiCall Call(HttpContext http) => (ApiCall)http.Items[CallKey]!;

    /// <summary>The secret of a check source in the header (<c>token mgc_…</c> or <c>Bearer mgc_…</c>); null for anything else.</summary>
    private static string? SourceToken(string header)
    {
        var space = header.IndexOf(' ');
        if (space < 0)
        {
            return null;
        }

        var scheme = header[..space];
        var value = header[(space + 1)..].Trim();
        return (scheme.Equals("token", StringComparison.OrdinalIgnoreCase) || scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            && value.StartsWith(CheckSources.Prefix, StringComparison.Ordinal) ? value : null;
    }

    /// <summary>Is this the path where checks are reported: <c>/api/v1/repos/{owner}/{repo}/statuses/{sha}</c>?</summary>
    private static bool IsStatusPath(PathString path)
    {
        var parts = (path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 7 && parts[0] == "api" && parts[1] == "v1" && parts[2] == "repos" && parts[5] == "statuses";
    }

    // ---- the person ----

    private static async Task<IResult> MeAsync(HttpContext http)
    {
        var (c, actor) = Call(http);
        if (actor.UserId is not { } id)
        {
            return Error(StatusCodes.Status401Unauthorized, Text.T("Api.Unauthorized"));
        }

        var users = await ApiShapes.UsersAsync(c, actor, [id], http.RequestAborted);
        return users.TryGetValue(id, out var user) ? Json(user) : NotFound();
    }

    private static async Task<IResult> UserAsync(HttpContext http, string username)
    {
        var (c, actor) = Call(http);
        var owner = await Owners.FindAsync(c.Db, actor, username, http.RequestAborted);
        var shapes = owner is null ? [] : await ApiShapes.OwnersAsync(c, actor, [owner.Id], http.RequestAborted);
        return owner is not null && shapes.TryGetValue(owner.Id, out var user) ? Json(user) : NotFound();
    }

    // ---- repositories ----

    private static async Task<IResult> MyRepositoriesAsync(HttpContext http)
    {
        var (c, actor) = Call(http);
        if (!actor.IsSignedIn)
        {
            return Error(StatusCodes.Status401Unauthorized, Text.T("Api.Unauthorized"));
        }

        var (page, limit) = Paging(http);
        var list = await Repositories.ListAsync(c, actor, new RepoCriteria(null, null, null, "name", false, page, limit, OnlyMine: true), http.RequestAborted);
        return await RepositoryListAsync(http, c, actor, list.Items, list.Matching, page, limit, search: false);
    }

    private static async Task<IResult> OwnerRepositoriesAsync(HttpContext http, string username)
    {
        var (c, actor) = Call(http);
        var owner = await Owners.FindAsync(c.Db, actor, username, http.RequestAborted);
        if (owner is null)
        {
            return NotFound();
        }

        var (page, limit) = Paging(http);
        var list = await Repositories.ListAsync(c, actor, new RepoCriteria(null, owner.Id, null, "name", false, page, limit), http.RequestAborted);
        return await RepositoryListAsync(http, c, actor, list.Items, list.Matching, page, limit, search: false);
    }

    /// <summary><c>/repos/search?q=&amp;uid=&amp;mode=fork|source&amp;private=&amp;archived=&amp;sort=alpha|created|updated|size|stars&amp;order=asc|desc</c>.</summary>
    private static async Task<IResult> SearchAsync(HttpContext http)
    {
        var (c, actor) = Call(http);
        var (page, limit) = Paging(http);
        var query = http.Request.Query;
        long? ownerId = long.TryParse(query["uid"], NumberStyles.None, CultureInfo.InvariantCulture, out var uid) && uid > 0 ? uid : null;
        string? kind = query["mode"].ToString() switch
        {
            "fork" => "fork",
            "source" => "source",
            _ => query["private"].ToString() switch
            {
                "true" => "private",
                "false" => "public",
                _ => query["archived"].ToString() == "true" ? "archived" : null,
            },
        };
        var sort = query["sort"].ToString() switch
        {
            "created" or "id" => "created",
            "updated" => "updated",
            "size" => "size",
            "stars" => "stars",
            _ => "name",
        };
        var descending = query["order"].ToString().Equals("desc", StringComparison.OrdinalIgnoreCase);
        var text = query["q"].ToString().Trim();
        var list = await Repositories.ListAsync(c, actor, new RepoCriteria(text.Length == 0 ? null : text, ownerId, kind, sort, descending, page, limit), http.RequestAborted);
        return await RepositoryListAsync(http, c, actor, list.Items, list.Matching, page, limit, search: true);
    }

    private static async Task<IResult> RepositoryListAsync(HttpContext http, GitContext c, Actor actor, IReadOnlyList<RepoRow> rows, int total, int page, int limit, bool search)
    {
        var views = await Repositories.ViewsAsync(c, actor, rows.Select(r => r.Id).ToList(), http.RequestAborted);
        var shapes = await ApiShapes.RepositoriesAsync(c, actor, views, http.RequestAborted);
        Total(http, c, total, page, limit);
        return search ? Json(new ApiSearchResult(true, shapes)) : Json(shapes);
    }

    private static async Task<IResult> RepositoryAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        return found is null ? NotFound() : Json(await ApiShapes.RepositoryAsync(c, actor, found, http.RequestAborted));
    }

    /// <summary>A new repository of the caller (<c>/user/repos</c>) or of an organization where they may create one (<c>/orgs/{org}/repos</c>).</summary>
    private static async Task<IResult> CreateRepositoryAsync(HttpContext http, string? org)
    {
        var (c, actor) = Call(http);
        if (await BodyAsync<ApiCreateRepoOption>(http) is not { } option)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.Body"));
        }

        long ownerId;
        if (org is null)
        {
            ownerId = actor.OwnerId ?? 0;
        }
        else
        {
            var owners = await Permissions.RepositoryOwnersAsync(c.Db, actor, http.RequestAborted);
            var match = owners.FirstOrDefault(o => o.Kind == OwnerKind.Organization && o.LowerName == org.ToLowerInvariant());
            if (match is null)
            {
                return await Owners.FindAsync(c.Db, actor, org, http.RequestAborted) is null ? NotFound() : Error(StatusCodes.Status403Forbidden, Text.T("Common.NotAllowed"));
            }

            ownerId = match.Id;
        }

        var branch = string.IsNullOrWhiteSpace(option.DefaultBranch) ? (await SettingsStore.LoadAsync(c.Db, http.RequestAborted)).DefaultBranch : option.DefaultBranch;
        var input = new RepoInput(ownerId, option.Name ?? string.Empty, option.Description ?? string.Empty, option.Private ?? false, option.AutoInit ?? false,
            Gitignore(option.Gitignores), branch);
        var (created, errors) = await Repositories.CreateAsync(c, actor, input, http.RequestAborted);
        if (created is null)
        {
            return Invalid(errors);
        }

        return Json(await ApiShapes.RepositoryAsync(c, actor, created, http.RequestAborted), StatusCodes.Status201Created);
    }

    private static async Task<IResult> DeleteRepositoryAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        return await Repositories.DeleteAsync(c, actor, found.Id, http.RequestAborted) ? Results.NoContent() : Error(StatusCodes.Status403Forbidden, Text.T("Common.NotAllowed"));
    }

    /// <summary>The templates of a .gitignore by the names Gitea knows (<c>Go</c>, <c>Node</c>, <c>VisualStudio</c> …): the first one MatGit has.</summary>
    private static string Gitignore(string? names)
    {
        foreach (var name in (names ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var key = name.ToLowerInvariant() switch
            {
                "visualstudio" or "csharp" or "dotnet" => "dotnet",
                "node" or "nodejs" => "node",
                var other => other,
            };
            if (Repositories.Gitignores.ContainsKey(key))
            {
                return key;
            }
        }

        return string.Empty;
    }

    // ---- branches and labels ----

    private static async Task<IResult> BranchesAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        var (page, limit) = Paging(http);
        var (names, _) = await CodeBrowser.RefNamesAsync(c, found, http.RequestAborted);
        var rules = await BranchRules.AllAsync(c.Db, found.Id, http.RequestAborted);
        var branches = new List<ApiBranch>();
        foreach (var name in names.Skip((page - 1) * limit).Take(limit))
        {
            if (await CodeBrowser.BranchCommitAsync(c, found, name, http.RequestAborted) is { } commit)
            {
                branches.Add(ApiShapes.Branch(found, name, (await ApiShapes.CommitsAsync(c, found, [commit], withFiles: false, http.RequestAborted))[0], rules));
            }
        }

        Total(http, c, names.Count, page, limit);
        return Json(branches);
    }

    private static async Task<IResult> BranchAsync(HttpContext http, string owner, string repo, string branch)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var commit = found is null ? null : await CodeBrowser.BranchCommitAsync(c, found, branch, http.RequestAborted);
        if (commit is null)
        {
            return NotFound();
        }

        var rules = await BranchRules.AllAsync(c.Db, found!.Id, http.RequestAborted);
        return Json(ApiShapes.Branch(found, branch, (await ApiShapes.CommitsAsync(c, found, [commit], withFiles: false, http.RequestAborted))[0], rules));
    }

    // ---- statuses of commits ----

    /// <summary><c>POST /repos/{owner}/{repo}/statuses/{sha}</c>: a CI system reports the state of a check (people who may write; a token that only reads never does).</summary>
    private static async Task<IResult> CreateStatusAsync(HttpContext http, string owner, string repo, string sha)
    {
        var (c, actor) = Call(http);
        if (http.Items[SourceKey] is CheckSourceCaller source)
        {
            return await CreateStatusAsSourceAsync(http, c, source, owner, repo, sha);
        }

        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        if (!found.CanWrite)
        {
            return Error(StatusCodes.Status403Forbidden, Text.T("Common.NotAllowed"));
        }

        if (await BodyAsync<ApiCreateStatusOption>(http) is not { } option)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.Body"));
        }

        var (status, errors) = await CommitStatuses.CreateAsync(c, actor, found, Uri.UnescapeDataString(sha), new StatusInput(option.State, option.TargetUrl, option.Description, option.Context),
            http.RequestAborted);
        if (status is null)
        {
            return errors.Any(e => e.Field.Length == 0) ? Error(StatusCodes.Status403Forbidden, errors[0].Message) : Invalid(errors);
        }

        return Json((await ApiShapes.StatusesAsync(c, actor, found, [status], http.RequestAborted))[0], StatusCodes.Status201Created);
    }

    /// <summary>A check reported by a check source: only in its own repository (any other answers 404, as if it were not there), only a check it owns (403).</summary>
    private static async Task<IResult> CreateStatusAsSourceAsync(HttpContext http, GitContext c, CheckSourceCaller source, string owner, string repo, string sha)
    {
        var found = await Repositories.FindAsync(c, Actor.System("check source"), owner, repo, http.RequestAborted);
        if (found is null || found.Id != source.RepositoryId)
        {
            return NotFound();
        }

        if (await BodyAsync<ApiCreateStatusOption>(http) is not { } option)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.Body"));
        }

        var (status, errors) = await CommitStatuses.CreateAsSourceAsync(c, source, found, Uri.UnescapeDataString(sha),
            new StatusInput(option.State, option.TargetUrl, option.Description, option.Context), http.RequestAborted);
        if (status is null)
        {
            return errors.Any(e => e.Field.Length == 0) ? Error(StatusCodes.Status403Forbidden, errors[0].Message) : Invalid(errors);
        }

        return Json((await ApiShapes.StatusesAsync(c, Actor.Anonymous, found, [status], http.RequestAborted))[0], StatusCodes.Status201Created);
    }

    /// <summary>
    /// <c>GET /repos/{owner}/{repo}/statuses/{sha}</c> and <c>/commits/{ref}/statuses</c>: every report of a commit, newest first
    /// (<c>?state=</c> only those of one state).
    /// </summary>
    private static async Task<IResult> StatusesAsync(HttpContext http, string owner, string repo, string reference)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        // a branch with a slash comes as feature%2Fx (a route value keeps %2F)
        var commit = found is null ? null : await CommitStatuses.ResolveAsync(c, found, Uri.UnescapeDataString(reference), http.RequestAborted);
        if (commit is null)
        {
            return NotFound();
        }

        var state = http.Request.Query["state"].ToString();
        CommitState? only = null;
        if (state.Length > 0)
        {
            only = CommitStatuses.Parse(state);
            if (only is null)
            {
                return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Statuses.State.Invalid"));
            }
        }

        var (page, limit) = Paging(http);
        var (items, total) = await CommitStatuses.ListAsync(c, found!, commit, only, page, limit, http.RequestAborted);
        Total(http, c, total, page, limit);
        return Json(await ApiShapes.StatusesAsync(c, actor, found!, items, http.RequestAborted));
    }

    /// <summary><c>GET /repos/{owner}/{repo}/commits/{ref}/status</c>: the checks of a commit together, the worst state of their newest reports.</summary>
    private static async Task<IResult> CombinedStatusAsync(HttpContext http, string owner, string repo, string reference)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var commit = found is null ? null : await CommitStatuses.ResolveAsync(c, found, Uri.UnescapeDataString(reference), http.RequestAborted);
        if (commit is null)
        {
            return NotFound();
        }

        var combined = await CommitStatuses.CombinedAsync(c, found!, commit, http.RequestAborted);
        return Json(await ApiShapes.CombinedAsync(c, actor, found!, combined, http.RequestAborted));
    }

    private static async Task<IResult> LabelsAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        var (page, limit) = Paging(http);
        var all = await Labels.AllAsync(c.Db, found.Id, http.RequestAborted);
        Total(http, c, all.Count, page, limit);
        return Json(all.Skip((page - 1) * limit).Take(limit).Select(l => ApiShapes.Label(c, found, l)).ToList());
    }

    // ---- issues ----

    /// <summary><c>/repos/{owner}/{repo}/issues?state=open|closed|all&amp;type=issues|pulls&amp;q=&amp;labels=a,b</c>: issues and pull requests together unless a type is given.</summary>
    private static async Task<IResult> IssuesAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        var query = http.Request.Query;
        bool? pulls = query["type"].ToString() switch
        {
            "issues" => false,
            "pulls" => true,
            _ => null,
        };
        long? label = null;
        var labelNames = query["labels"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (labelNames.Length > 0)
        {
            var all = await Labels.AllAsync(c.Db, found.Id, http.RequestAborted);
            label = all.FirstOrDefault(l => labelNames.Contains(l.Name, StringComparer.OrdinalIgnoreCase) || labelNames.Contains(l.Id.ToString(CultureInfo.InvariantCulture)))?.Id;
            if (label is null)
            {
                Total(http, c, 0, 1, DefaultLimit);
                return Json(Array.Empty<ApiIssue>());
            }
        }

        var (page, limit) = Paging(http);
        var text = query["q"].ToString().Trim();
        var list = await Issues.ListAsync(c, actor, found, new IssueCriteria(text.Length == 0 ? null : text, State(query["state"]), label, null, null, "created", true, page, limit, pulls),
            http.RequestAborted);
        var records = await Issues.RecordsAsync(c, found, list.Items.Select(i => i.Number).ToList(), http.RequestAborted);
        Total(http, c, list.Matching, page, limit);
        return Json(await ApiShapes.IssuesAsync(c, actor, found, records, http.RequestAborted));
    }

    private static async Task<IResult> IssueAsync(HttpContext http, string owner, string repo, int index)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var record = found is null ? null : (await Issues.RecordsAsync(c, found, [index], http.RequestAborted)).FirstOrDefault();
        return record is null ? NotFound() : Json((await ApiShapes.IssuesAsync(c, actor, found!, [record], http.RequestAborted))[0]);
    }

    private static async Task<IResult> CreateIssueAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        if (await BodyAsync<ApiCreateIssueOption>(http) is not { } option)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.Body"));
        }

        if (!Issues.CanOpen(found, actor) || !found.HasIssues)
        {
            return Error(StatusCodes.Status403Forbidden, Text.T("Common.NotAllowed"));
        }

        var assignee = !string.IsNullOrWhiteSpace(option.Assignee) ? option.Assignee : option.Assignees?.FirstOrDefault() ?? string.Empty;
        var input = new IssueInput(option.Title ?? string.Empty, option.Body ?? string.Empty, assignee, option.Labels ?? []);
        var (number, errors) = await Issues.CreateAsync(c, actor, found, input, http.RequestAborted);
        if (number is not { } created)
        {
            return Invalid(errors);
        }

        if (option.Closed == true)
        {
            await Issues.SetStateAsync(c, actor, found, created, true, http.RequestAborted);
        }

        var record = (await Issues.RecordsAsync(c, found, [created], http.RequestAborted))[0];
        return Json((await ApiShapes.IssuesAsync(c, actor, found, [record], http.RequestAborted))[0], StatusCodes.Status201Created);
    }

    /// <summary>Changes the title, the text or the state (<c>open</c>, <c>closed</c>) of an issue or a pull request; what is not given stays.</summary>
    private static async Task<IResult> EditIssueAsync(HttpContext http, string owner, string repo, int index)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var got = found is null ? null : await Issues.GetAsync(c, actor, found, index, http.RequestAborted);
        if (got is not { } current)
        {
            return NotFound();
        }

        if (await BodyAsync<ApiEditIssueOption>(http) is not { } option)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.Body"));
        }

        var issue = current.Issue;
        if (option.Title is not null || option.Body is not null)
        {
            var input = new IssueInput(option.Title ?? issue.Title, option.Body ?? issue.Body, issue.AssigneeName ?? string.Empty, issue.Labels.Select(l => l.Id).ToList());
            var (errors, denied) = await Issues.UpdateAsync(c, actor, found!, index, input, http.RequestAborted);
            if (denied)
            {
                return Error(StatusCodes.Status403Forbidden, Text.T("Common.NotAllowed"));
            }

            if (errors.Count > 0)
            {
                return Invalid(errors);
            }
        }

        if (option.State is { } state)
        {
            if (state is not ("open" or "closed"))
            {
                return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.State"));
            }

            if (await Issues.SetStateAsync(c, actor, found!, index, state == "closed", http.RequestAborted) is { } refused)
            {
                return Error(StatusCodes.Status403Forbidden, refused);
            }
        }

        var record = (await Issues.RecordsAsync(c, found!, [index], http.RequestAborted))[0];
        return Json((await ApiShapes.IssuesAsync(c, actor, found!, [record], http.RequestAborted))[0], StatusCodes.Status201Created);
    }

    private static async Task<IResult> CommentsAsync(HttpContext http, string owner, string repo, int index)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var record = found is null ? null : (await Issues.RecordsAsync(c, found, [index], http.RequestAborted)).FirstOrDefault();
        if (record is null)
        {
            return NotFound();
        }

        var comments = await Issues.CommentRecordsAsync(c, found!, record.Id, null, http.RequestAborted);
        return Json(await ApiShapes.CommentsAsync(c, actor, found!, record, comments, http.RequestAborted));
    }

    private static async Task<IResult> CreateCommentAsync(HttpContext http, string owner, string repo, int index)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var record = found is null ? null : (await Issues.RecordsAsync(c, found, [index], http.RequestAborted)).FirstOrDefault();
        if (record is null)
        {
            return NotFound();
        }

        if (await BodyAsync<ApiCreateCommentOption>(http) is not { } option)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, Text.T("Api.Body"));
        }

        var (ok, error, id) = await Issues.CommentAsync(c, actor, found!, index, option.Body ?? string.Empty, null, http.RequestAborted);
        if (!ok || id is null)
        {
            return error is null ? Error(StatusCodes.Status403Forbidden, Text.T("Common.NotAllowed")) : Invalid([error]);
        }

        var comment = await Issues.CommentRecordsAsync(c, found!, record.Id, id, http.RequestAborted);
        return Json((await ApiShapes.CommentsAsync(c, actor, found!, record, comment, http.RequestAborted))[0], StatusCodes.Status201Created);
    }

    // ---- pull requests ----

    private static async Task<IResult> PullsAsync(HttpContext http, string owner, string repo)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        if (found is null)
        {
            return NotFound();
        }

        var (page, limit) = Paging(http);
        var list = await Issues.ListAsync(c, actor, found, new IssueCriteria(null, State(http.Request.Query["state"]), null, null, null, "created", true, page, limit, true),
            http.RequestAborted);
        var records = await Issues.RecordsAsync(c, found, list.Items.Select(i => i.Number).ToList(), http.RequestAborted);
        Total(http, c, list.Matching, page, limit);
        return Json(await ApiShapes.PullsAsync(c, actor, found, records, http.RequestAborted));
    }

    private static async Task<IResult> PullAsync(HttpContext http, string owner, string repo, int index)
    {
        var (c, actor) = Call(http);
        var found = await Repositories.FindAsync(c, actor, owner, repo, http.RequestAborted);
        var record = found is null ? null : (await Issues.RecordsAsync(c, found, [index], http.RequestAborted)).FirstOrDefault();
        return record is not { IsPull: true } ? NotFound() : Json((await ApiShapes.PullsAsync(c, actor, found!, [record], http.RequestAborted))[0]);
    }

    // ---- answers ----

    private static IResult Json(object value, int status = StatusCodes.Status200OK) => Results.Json<object>(value, ApiShapes.Json, statusCode: status);

    private static IResult Error(int status, string message) => Results.Json(new ApiError(message), ApiShapes.Json, statusCode: status);

    private static IResult NotFound() => Error(StatusCodes.Status404NotFound, Text.T("Api.NotFound"));

    /// <summary>422 with the messages of the business layer, by field (<c>name: …</c>).</summary>
    private static IResult Invalid(IEnumerable<FieldError> errors)
        => Error(StatusCodes.Status422UnprocessableEntity, string.Join("; ", errors.Select(e => e.Field.Length > 0 ? $"{JsonNamingPolicy.SnakeCaseLower.ConvertName(e.Field)}: {e.Message}" : e.Message)));

    private static string State(string? state) => state is "closed" or "all" ? state : "open";

    private static (int Page, int Limit) Paging(HttpContext http)
    {
        var query = http.Request.Query;
        var page = int.TryParse(query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : 1;
        var limit = int.TryParse(query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out var l) && l > 0 ? Math.Min(l, MaxLimit) : DefaultLimit;
        return (page, limit);
    }

    /// <summary>How many there are in all (<c>X-Total-Count</c>) and the addresses of the other pages (<c>Link</c>), as Gitea answers a list.</summary>
    private static void Total(HttpContext http, GitContext c, int total, int page, int limit)
    {
        var headers = http.Response.Headers;
        headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);
        var last = Math.Max(1, (total + limit - 1) / limit);
        string Page(int n)
        {
            var pairs = http.Request.Query.Where(q => q.Key is not ("page" or "limit"))
                .SelectMany(q => q.Value.Select(v => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(v ?? string.Empty)}"))
                .Append($"page={n}").Append($"limit={limit}");
            return $"<{ApiShapes.Root(c)}{http.Request.Path}?{string.Join('&', pairs)}>";
        }

        var links = new List<string>();
        if (page < last)
        {
            links.Add($"{Page(page + 1)}; rel=\"next\"");
            links.Add($"{Page(last)}; rel=\"last\"");
        }

        if (page > 1)
        {
            links.Add($"{Page(1)}; rel=\"first\"");
            links.Add($"{Page(Math.Min(page - 1, last))}; rel=\"prev\"");
        }

        if (links.Count > 0)
        {
            headers.Link = string.Join(", ", links);
        }
    }

    /// <summary>The JSON body of a change (whatever its content type says); null when it is none.</summary>
    private static async Task<T?> BodyAsync<T>(HttpContext http)
        where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, ApiShapes.Json, http.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
