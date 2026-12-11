using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

namespace MatGit.Services.Git;

/// <summary>A command of git over SSH: the service (<see cref="GitProtocol.UploadPack"/> or <see cref="GitProtocol.ReceivePack"/>) and the repository it is for.</summary>
public sealed record SshGitCommand(string Service, string Owner, string Repository)
{
    public bool IsPush => Service == GitProtocol.ReceivePack;
}

/// <summary>
/// The smart HTTP protocol of git (what <c>git http-backend</c> does): the advertisement of the refs (<c>GET …/info/refs?service=…</c>) and the two services,
/// <c>git-upload-pack</c> (clone, fetch, pull) and <c>git-receive-pack</c> (push), both run as <c>git &lt;service&gt; --stateless-rpc</c> with the request as their input
/// and their output as the answer, streamed both ways. Protocol version 2 is passed on (<c>Git-Protocol</c>). Who may do what is decided before (<c>GitEndpoints</c>).
/// </summary>
public static partial class GitProtocol
{
    public const string UploadPack = "git-upload-pack";
    public const string ReceivePack = "git-receive-pack";

    [GeneratedRegex("^[A-Za-z0-9=:._-]+$")]
    private static partial Regex ProtocolValueRegex();

    public static bool IsService(string? name) => name is UploadPack or ReceivePack;

    /// <summary>
    /// What git asks for over SSH (<c>SSH_ORIGINAL_COMMAND</c>): <c>git-upload-pack '/owner/repo.git'</c> (an address <c>ssh://…/owner/repo.git</c>), the same without
    /// the slash (<c>git@host:owner/repo.git</c>), or <c>git upload-pack …</c>; null for anything else (no shell, no other program, no path outside the repositories).
    /// </summary>
    public static SshGitCommand? ParseSshCommand(string? command)
    {
        var text = (command ?? string.Empty).Trim();
        string? service = null;
        foreach (var (prefix, name) in new[] { ("git-upload-pack ", UploadPack), ("git upload-pack ", UploadPack), ("git-receive-pack ", ReceivePack), ("git receive-pack ", ReceivePack) })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                service = name;
                text = text[prefix.Length..].Trim();
                break;
            }
        }

        if (service is null)
        {
            return null;
        }

        // git quotes the path ('…'); a name of MatGit has no quote, backslash or space, so anything with one is not a repository of MatGit
        if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
        {
            text = text[1..^1];
        }

        if (text.Length == 0 || text.Any(ch => ch is '\'' or '"' or '\\' or '~' || char.IsWhiteSpace(ch) || char.IsControl(ch)))
        {
            return null;
        }

        var parts = text.Trim('/').Split('/');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0 ? new SshGitCommand(service, parts[0], parts[1]) : null;
    }

    /// <summary>The value of <c>Git-Protocol</c> for git (<c>version=2</c>), or null when there is none or it has characters git does not use there.</summary>
    public static string? ProtocolOf(HttpRequest request)
    {
        var value = request.Headers["Git-Protocol"].ToString();
        return value.Length is > 0 and < 256 && ProtocolValueRegex().IsMatch(value) ? value : null;
    }

    /// <summary>The refs and capabilities of a service (<c>info/refs</c>).</summary>
    public static async Task AdvertiseAsync(HttpContext http, string dir, string service, CancellationToken ct)
    {
        var protocol = ProtocolOf(http.Request);
        var response = http.Response;
        response.ContentType = $"application/x-{service}-advertisement";
        NoCache(response);
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        // protocol version 2 has no service line: the capabilities of the server come first
        if (protocol is null || !protocol.Contains("version=2", StringComparison.Ordinal))
        {
            await response.Body.WriteAsync(PacketLine($"# service={service}\n"), ct);
            await response.Body.WriteAsync("0000"u8.ToArray(), ct);
        }

        var (code, error) = await GitCli.StreamAsync(dir, [service[4..], "--stateless-rpc", "--advertise-refs", dir], null, response.Body, ct, Env(protocol), TimeSpan.FromMinutes(2));
        if (code != 0)
        {
            throw new GitException($"{service} --advertise-refs: {error.Trim()}");
        }
    }

    /// <summary>
    /// One request of a service: the body (maybe gzip) into git, what git writes back as the answer. A push with branch rules (<paramref name="rules"/>,
    /// <see cref="BranchRules.HookRules"/>) runs with the hooks of <paramref name="hooks"/>, whose <c>pre-receive</c> enforces them.
    /// </summary>
    public static async Task<int> ServeAsync(HttpContext http, string dir, string service, CancellationToken ct, string? hooks = null, string? rules = null)
    {
        var request = http.Request;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = null;
        }

        var response = http.Response;
        response.ContentType = $"application/x-{service}-result";
        NoCache(response);
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        Stream body = request.Body;
        if (request.Headers.ContentEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            body = new GZipStream(request.Body, CompressionMode.Decompress);
        }

        var env = Env(ProtocolOf(request)) ?? [];
        List<string> args = [service[4..], "--stateless-rpc", dir];
        if (rules is not null && hooks is not null && service == ReceivePack)
        {
            args.InsertRange(0, GitHooks.HooksPath(hooks));
            env[GitHooks.RulesVariable] = rules;
        }

        await using (body)
        {
            var (code, _) = await GitCli.StreamAsync(dir, args, body, response.Body, ct, env, TimeSpan.FromHours(6));
            return code;
        }
    }

    /// <summary>A line of the packet format: four hex digits of its length (with them), then the line.</summary>
    public static byte[] PacketLine(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Encoding.ASCII.GetBytes((bytes.Length + 4).ToString("x4", System.Globalization.CultureInfo.InvariantCulture)).Concat(bytes).ToArray();
    }

    private static Dictionary<string, string?>? Env(string? protocol) => protocol is null ? null : new Dictionary<string, string?> { ["GIT_PROTOCOL"] = protocol };

    private static void NoCache(HttpResponse response)
    {
        response.Headers.CacheControl = "no-cache, max-age=0, must-revalidate";
        response.Headers.Pragma = "no-cache";
        response.Headers.Expires = "Fri, 01 Jan 1980 00:00:00 GMT";
    }
}
