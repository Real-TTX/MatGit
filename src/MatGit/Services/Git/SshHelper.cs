using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace MatGit.Services.Git;

/// <summary>
/// The helper sshd runs: <c>dotnet MatGit.dll --ssh keys &lt;folder&gt; &lt;type&gt; &lt;key&gt;</c> (the <c>AuthorizedKeysCommand</c>: the line of
/// <c>authorized_keys</c> for a key MatGit knows, else nothing) and <c>--ssh serve &lt;folder&gt; &lt;id&gt;</c> (the forced command of that line: git for the key
/// that signed in). Both ask the app (<see cref="SshEndpoints"/>) at the address and with the secret of <c>&lt;folder&gt;/helper.json</c>. git itself runs here with the
/// input and output of the SSH channel, so no byte of a pack passes through the app; after a push the app is told, and does what follows a push.
/// This runs before the web host is built (see Program): it starts in a fraction of a second.
/// </summary>
public static class SshHelper
{
    /// <summary>The most the helper reads of what post-receive wrote (some ten thousand refs); more: /done compares the refs instead.</summary>
    private const long MaxUpdates = 1 << 20;

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            return args switch
            {
                ["keys", var folder, var type, var key] => await KeysAsync(folder, type, key),
                ["serve", var folder, var id] when long.TryParse(id, out var keyId) => await ServeAsync(folder, keyId),
                _ => await UsageAsync(),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync("MatGit cannot be reached right now; try again in a moment.");
            return 1;
        }
    }

    private static async Task<int> KeysAsync(string folder, string type, string key)
    {
        using var http = await ClientAsync(folder, TimeSpan.FromSeconds(15));
        using var response = await http.PostAsJsonAsync("/internal/ssh/keys", new SshKeyQuery(type, key));
        response.EnsureSuccessStatusCode();
        await Console.Out.WriteAsync(await response.Content.ReadAsStringAsync());
        await Console.Out.FlushAsync();
        return 0;
    }

    private static async Task<int> ServeAsync(string folder, long keyId)
    {
        using var http = await ClientAsync(folder, TimeSpan.FromMinutes(5));
        var command = Environment.GetEnvironmentVariable("SSH_ORIGINAL_COMMAND");
        SshServeAnswer? answer;
        using (var response = await http.PostAsJsonAsync("/internal/ssh/serve", new SshServeQuery(keyId, command)))
        {
            response.EnsureSuccessStatusCode();
            answer = await response.Content.ReadFromJsonAsync<SshServeAnswer>();
        }

        if (answer is not { Ok: true, Service: { } service, Dir: { } dir })
        {
            await Console.Error.WriteLineAsync(answer?.Message ?? "Refused.");
            return 1;
        }

        // the same git as over HTTP (an empty global configuration, no prompt, safe.directory), its input and output those of the channel; GIT_PROTOCOL comes from
        // the client through sshd (AcceptEnv), for protocol version 2
        GitCli.Executable = answer.Git ?? "git";
        GitCli.GlobalConfig = answer.Config;

        // a push: git's post-receive (the hooks of the folder of SSH, none of the repository) writes the refs it updated into a file of this push, so /done
        // reports exactly them and not what somebody else changed while this session was open
        var hooks = Path.Combine(folder, SshServer.HooksFolder);
        var rules = answer.Ticket is null ? null : answer.Rules;
        if (rules is not null && !File.Exists(Path.Combine(hooks, "pre-receive")))
        {
            // branch rules that could not be checked refuse the push rather than let it pass
            await Console.Error.WriteLineAsync("MatGit cannot check the branch rules of this repository right now; try again in a moment.");
            return 1;
        }

        var pushed = answer.Ticket is not null && File.Exists(Path.Combine(hooks, "post-receive")) ? Path.GetTempFileName() : null;
        var info = GitCli.StartInfo(dir, pushed is null && rules is null ? [service[4..], dir] : [.. GitHooks.HooksPath(hooks), service[4..], dir]);
        if (pushed is not null)
        {
            info.Environment[SshServer.PushedVariable] = pushed;
        }

        if (rules is not null)
        {
            info.Environment[GitHooks.RulesVariable] = rules;
        }

        info.RedirectStandardInput = false;
        info.RedirectStandardOutput = false;
        info.RedirectStandardError = false;
        info.StandardOutputEncoding = null;
        info.StandardErrorEncoding = null;
        int code;
        using (var git = Process.Start(info) ?? throw new IOException("git could not be started."))
        {
            await git.WaitForExitAsync();
            code = git.ExitCode;
        }

        string? updates = null;
        if (pushed is not null)
        {
            try
            {
                updates = new FileInfo(pushed).Length <= MaxUpdates ? await File.ReadAllTextAsync(pushed) : null;
            }
            finally
            {
                File.Delete(pushed);
            }
        }

        if (answer.Ticket is { } ticket)
        {
            try
            {
                using var done = await http.PostAsJsonAsync("/internal/ssh/done", new SshDoneQuery(ticket, updates));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // the push itself is done; the app catches up with the next one
            }
        }

        return code;
    }

    private static async Task<HttpClient> ClientAsync(string folder, TimeSpan timeout)
    {
        await using var file = File.OpenRead(Path.Combine(folder, SshServer.HelperFile));
        var address = await JsonSerializer.DeserializeAsync<HelperAddress>(file) ?? throw new IOException("helper.json is empty.");
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address.Url), Timeout = timeout };
        http.DefaultRequestHeaders.Add(SshEndpoints.SecretHeader, address.Secret);
        return http;
    }

    private static async Task<int> UsageAsync()
    {
        await Console.Error.WriteLineAsync("MatGit --ssh keys <folder> <type> <key> | serve <folder> <key id> (run by sshd)");
        return 2;
    }
}
