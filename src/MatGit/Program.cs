using System.Globalization;
using System.Reflection;
using System.Threading.RateLimiting;
using MatGit;
using MatGit.Data;
using MatGit.Localization;
using MatGit.Platform;
using MatGit.Services;
using MatGit.Services.Api;
using MatGit.Services.Git;
using MatGit.Services.Hooks;
using MatGit.Services.Mail;
using MatPlatform;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;

if (args.Contains("--healthcheck"))
{
    return await HealthCheck.RunAsync();
}

// sshd runs the app as its helper (a key, or git for a key): answered before the web host is built
if (args is ["--ssh", ..])
{
    return await SshHelper.RunAsync(args[1..]);
}

var builder = WebApplication.CreateBuilder(args);

// ---- the database (PostgreSQL): the connection string of appsettings.json fits the compose files, no variable is needed ----
// No Kerberos on the database connection (the image has no GSSAPI library: Npgsql would look for it and log an error at every start).
var connection = new Npgsql.NpgsqlConnectionStringBuilder(
    builder.Configuration.GetConnectionString("Default") ?? "Host=db;Port=5432;Database=matgit;Username=matgit;Password=matgit")
{
    GssEncryptionMode = Npgsql.GssEncryptionMode.Disable,
}.ConnectionString;

// A deleted account or repository (soft delete) drops out of every query, also as the end of a required relationship: wanted, so EF need not warn about it.
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connection)
    .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning)));

// The keys that protect the cookie are in the volume (they survive a restart), next to the repositories and the empty configuration git runs with.
var dataDir = Path.GetFullPath(builder.Configuration["DataDirectory"] ?? "/data");
var keys = Path.Combine(dataDir, "keys");
Directory.CreateDirectory(keys);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keys)).SetApplicationName("MatGit");
var gitConfig = Path.Combine(dataDir, "gitconfig");
if (!File.Exists(gitConfig))
{
    File.WriteAllText(gitConfig, string.Empty);
}

GitCli.GlobalConfig = gitConfig;
GitCli.Executable = builder.Configuration["Git:Executable"] ?? "git";

// A push can be gigabytes: git over HTTP takes bodies of any size (it lifts the limit per request); the pages keep a limit.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64L * 1024 * 1024);

builder.Services.AddMemoryCache();
builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<Assets>();
builder.Services.AddSingleton<PasswordService>();
builder.Services.AddSingleton(new RepositoryStore(dataDir));
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<MenuService>();
builder.Services.AddHostedService<MaintenanceService>();

// Git over SSH: OpenSSH's sshd as a child process on port 7022 (in the image), its keys and settings in /data/ssh, the keys of the people asked from the app.
// Ssh__PublicPort (a broker that published 7022 at another port of the host) fixes the port of the clone addresses.
var ssh =builder.Configuration.GetSection("Ssh").Get<SshOptions>() ?? new SshOptions();
builder.Services.AddSingleton(sp => new SshServer(Path.Combine(dataDir, "ssh"), ssh, sp.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(),
    sp.GetRequiredService<IHostApplicationLifetime>(), sp.GetRequiredService<ILogger<SshServer>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<SshServer>());

// The mail through MatSMTP (only when the environment names it).
builder.Services.AddSingleton<MailService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MailService>());

// The webhooks: written to the database when something happens, delivered in the background (signed, never into the local network unless System allows it).
builder.Services.AddSingleton<WebhookQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WebhookQueue>());

// The Mat platform contract (MatDesign docs/PLATFORM.md, contract 2): /api, /api/health, /api/state, /api/configure, /api/actions with MAT_API_KEY or a token of
// MatIdentity, what MatGit consumes (identity.oidc, mail.smtp; shown in Administration → Connections) and the contributions to a shell. The package MatPlatform
// (a copy in MatPlatform/) serves the endpoints; MatGitPlatform describes MatGit and supplies the values. MAT_PUBLIC_URL fixes the public address,
// Ssh__PublicPort the SSH port of the clone addresses.
var publicUrl = MatPlatformSettings.From(builder.Configuration, MatGitPlatform.AppId).AppPublicUrl;
var platform = builder.AddMatPlatform<MatGitPlatform>(o => MatGitPlatform.Describe(o, publicUrl, ssh.FixedPublicPort), o =>
{
    o.DefaultLanguage = Languages.Default;
    o.DataDirectory = dataDir;
    o.ConnectionsAccess = http => Task.FromResult(http.User.IsInRole(nameof(UserRole.Admin)));
});

// The interface speaks English and German (MatGit.Localization); every localizer reads the one catalog of JSON texts.
builder.Services.AddSingleton<Microsoft.Extensions.Localization.IStringLocalizerFactory, CatalogLocalizerFactory>();
builder.Services.AddSingleton(typeof(Microsoft.Extensions.Localization.IStringLocalizer<>), typeof(CatalogLocalizer<>));
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.DefaultRequestCulture = new RequestCulture(CultureInfo.InvariantCulture, Languages.UiCulture(Languages.Default));
    options.SupportedCultures = [CultureInfo.InvariantCulture];
    options.SupportedUICultures = [.. Languages.Codes.Select(Languages.UiCulture)];
    options.RequestCultureProviders = [new AccountLanguageProvider(), new AcceptLanguageHeaderRequestCultureProvider()];
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "matgit.session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.Cookie.IsEssential = true;
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/Login";
        o.SlidingExpiration = true;
        o.Events.OnValidatePrincipal = SessionService.ValidateAsync;
        o.Events.OnRedirectToLogin = context =>
        {
            // a script or an API call gets a status, not the sign-in page
            if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/live")
                || context.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }
            else
            {
                context.Response.Redirect(context.RedirectUri);
            }

            return Task.CompletedTask;
        };
    })

    // Sign-in through MatIdentity, only when MATIDENTITY_AUTHORITY is set (nothing changes without it); with it also the back-channel logout.
    .AddMatIdentitySignIn<MatGitIdentityUsers>(platform, o =>
    {
        o.CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/Login?local=1&denied=1";
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.RequireRole(nameof(UserRole.Admin)));
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

builder.Services.AddRazorPages(options =>
{
    // what a visitor may read without an account: the start page, Explore, the pages of people, organizations and public repositories (the pages check the rest,
    // and the setting "only after sign-in" closes them too)
    options.Conventions.AllowAnonymousToPage("/Index");
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AllowAnonymousToPage("/About");
    options.Conventions.AllowAnonymousToPage("/Account/Login");
    options.Conventions.AllowAnonymousToPage("/Account/Register");
    options.Conventions.AllowAnonymousToFolder("/Explore");
    options.Conventions.AllowAnonymousToFolder("/Profile");
    options.Conventions.AllowAnonymousToFolder("/Repo");
    options.Conventions.AuthorizeFolder("/Admin", "AdminOnly");

    // the code of a ref: /owner/repo/src/<ref>/<path> (the page /owner/repo is its root)
    options.Conventions.AddPageRoute("/Repo/Code", "{owner}/{repo}/src/{**path}");
    options.Conventions.AddPageRoute("/Repo/FileEdit", "{owner}/{repo}/new/{**path}");
    options.Conventions.AddPageRoute("/Repo/IssueEdit", "{owner}/{repo}/pulls/{number:int}/edit");
    options.Conventions.AddPageRoute("/Repo/Issues", "{owner}/{repo}/pulls");
    options.Conventions.AddPageRoute("/Repo/CommentEdit", "{owner}/{repo}/pulls/{number:int}/comments/{id:long}");
}).AddMvcOptions(o =>
{
    o.ModelBinderProviders.Insert(0, new EmptyStringBinderProvider());
    o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // the sign-in form: 10 attempts a minute per address
    o.AddPolicy("signin", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // behind a reverse proxy (Caddy, nginx, Traefik) the address and the scheme of the visitor are in the headers
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

await Database.MigrateWithRetryAsync(app);

app.UseForwardedHeaders();
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
}

app.UseStatusCodePagesWithReExecute("/Error", "?code={0}");
app.UseMiddleware<SecurityHeaders>();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // files are versioned with ?v= (asp-append-version): they can be kept for a long time
        ctx.Context.Response.Headers.CacheControl = ctx.Context.Request.Query.ContainsKey("v") ? "public,max-age=31536000,immutable" : "no-cache";
    },
});
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseRequestLocalization();
app.UseAuthorization();

// The language switch (EN / DE): the cookie for the pages without an account, and the account of a signed-in person.
app.MapPost("/language", async (HttpContext http, CurrentUser me, AppDbContext db, Microsoft.AspNetCore.Antiforgery.IAntiforgery anti) =>
{
    await anti.ValidateRequestAsync(http);
    var form = await http.Request.ReadFormAsync();
    var code = Languages.Normalize(form["language"].ToString());
    Languages.SetCookie(http.Response, code, http.Request.IsHttps);
    if (me.Id is { } id)
    {
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, code));
        SessionService.Invalidate();
    }

    var back = form["returnUrl"].ToString();
    return Results.LocalRedirect(!string.IsNullOrEmpty(back) && back.StartsWith('/') && !back.StartsWith("//", StringComparison.Ordinal) ? back : "/");
}).AllowAnonymous();

app.MapGet("/health", async (AppDbContext db) => await db.Database.CanConnectAsync() ? Results.Ok("ok") : Results.StatusCode(503)).AllowAnonymous();

app.MapGit();
app.MapApi();
app.MapSsh();
app.MapMatPlatform();
app.MapRazorPages();

app.Run();
return 0;

/// <summary>The build: <c>0.2.42-20261129</c> (release), <c>nightly-42-20261129</c> (development) or <c>local-20261129</c>.</summary>
public static class AppInfo
{
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "local";
}

public partial class Program;
