using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace MatGit.Services.Git;

/// <summary>The outcome of one call of git: the exit code, what it wrote (UTF-8) and its messages.</summary>
public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Git failed in a way the caller did not expect (the message of git, never shown to a visitor as it is).</summary>
public sealed class GitException(string message) : Exception(message);

/// <summary>
/// Runs the <c>git</c> program (MatGit keeps every repository as a bare repository and lets git do the work, like the server of git itself). Every call gets the same
/// environment: no system or personal configuration (an empty file of the volume is the global one), no prompt for a password, the messages in English, and
/// <c>safe.directory=*</c> (the repositories are MatGit's own). Arguments are a list, never a command line, so nothing a person typed is ever parsed by a shell.
/// </summary>
public static class GitCli
{
    /// <summary>The program (<c>git</c> on the path; tests may set another).</summary>
    public static string Executable { get; set; } = "git";

    /// <summary>An empty file that serves as the global configuration (set at start-up to a file in the volume).</summary>
    public static string? GlobalConfig { get; set; }

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>The start of a call: <c>git -c safe.directory=* [--git-dir dir] args…</c> with the environment of every call plus <paramref name="env"/>.</summary>
    public static ProcessStartInfo StartInfo(string? gitDir, IEnumerable<string> args, IReadOnlyDictionary<string, string?>? env = null)
    {
        var info = new ProcessStartInfo(Executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("safe.directory=*");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("core.quotePath=false");
        if (gitDir is not null)
        {
            info.ArgumentList.Add("--git-dir=" + gitDir);
        }

        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        if (GlobalConfig is not null)
        {
            info.Environment["GIT_CONFIG_GLOBAL"] = GlobalConfig;
        }

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_ASKPASS"] = string.Empty;
        info.Environment["SSH_ASKPASS"] = string.Empty;
        info.Environment["LC_ALL"] = "C";
        info.Environment["LANGUAGE"] = "en";
        info.Environment.Remove("GIT_DIR");
        info.Environment.Remove("GIT_INDEX_FILE");
        info.Environment.Remove("GIT_WORK_TREE");
        if (env is not null)
        {
            foreach (var (key, value) in env)
            {
                if (value is null)
                {
                    info.Environment.Remove(key);
                }
                else
                {
                    info.Environment[key] = value;
                }
            }
        }

        return info;
    }

    /// <summary>Runs git and collects what it writes (at most <paramref name="maxOutput"/> characters; more is cut off).</summary>
    public static async Task<GitResult> RunAsync(string? gitDir, IReadOnlyList<string> args, CancellationToken ct, string? input = null,
        IReadOnlyDictionary<string, string?>? env = null, int maxOutput = 64 * 1024 * 1024, TimeSpan? timeout = null)
    {
        using var process = Start(gitDir, args, env);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? TimeSpan.FromMinutes(2));
        try
        {
            var error = ReadLimitedAsync(process.StandardError, 64 * 1024, limit.Token);
            var output = ReadLimitedAsync(process.StandardOutput, maxOutput, limit.Token);
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
            }

            process.StandardInput.Close();
            var text = await output;
            var messages = await error;
            await process.WaitForExitAsync(limit.Token);
            return new GitResult(process.ExitCode, text, messages);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    /// <summary>Runs git, writes <paramref name="input"/> into it and copies what it writes into <paramref name="output"/> (bytes, for packs, blobs and archives).</summary>
    public static async Task<(int ExitCode, string Error)> StreamAsync(string? gitDir, IReadOnlyList<string> args, Stream? input, Stream output, CancellationToken ct,
        IReadOnlyDictionary<string, string?>? env = null, TimeSpan? timeout = null)
    {
        using var process = Start(gitDir, args, env);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? TimeSpan.FromHours(2));
        try
        {
            var error = ReadLimitedAsync(process.StandardError, 64 * 1024, limit.Token);
            var copyOut = process.StandardOutput.BaseStream.CopyToAsync(output, 81920, limit.Token);
            if (input is not null)
            {
                await input.CopyToAsync(process.StandardInput.BaseStream, 81920, limit.Token);
            }

            process.StandardInput.Close();
            await copyOut;
            var messages = await error;
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, messages);
        }
        catch (Exception) when (!process.HasExited)
        {
            Kill(process);
            throw;
        }
    }

    /// <summary>Runs git and returns at most <paramref name="max"/> bytes of what it writes; <c>Truncated</c> says whether there was more.</summary>
    public static async Task<(byte[] Bytes, bool Truncated, int ExitCode)> BytesAsync(string gitDir, IReadOnlyList<string> args, int max, CancellationToken ct)
    {
        using var process = Start(gitDir, args, null);
        process.StandardInput.Close();
        var error = ReadLimitedAsync(process.StandardError, 16 * 1024, ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        var truncated = false;
        var stream = process.StandardOutput.BaseStream;
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            var room = max - (int)buffer.Length;
            if (read > room)
            {
                buffer.Write(chunk, 0, Math.Max(0, room));
                truncated = true;
                Kill(process);
                break;
            }

            buffer.Write(chunk, 0, read);
        }

        await error;
        await process.WaitForExitAsync(ct);
        return (buffer.ToArray(), truncated, truncated ? 0 : process.ExitCode);
    }

    /// <summary>The records git writes, split at <paramref name="separator"/>, read while git runs: the caller may stop early (git is stopped then).</summary>
    public static async IAsyncEnumerable<string> RecordsAsync(string gitDir, IReadOnlyList<string> args, char separator, [EnumeratorCancellation] CancellationToken ct)
    {
        using var process = Start(gitDir, args, null);
        process.StandardInput.Close();
        _ = ReadLimitedAsync(process.StandardError, 16 * 1024, CancellationToken.None);
        var reader = process.StandardOutput;
        var current = new StringBuilder();
        var buffer = new char[8192];
        var finished = false;
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] == separator)
                    {
                        yield return current.ToString();
                        current.Clear();
                    }
                    else
                    {
                        current.Append(buffer[i]);
                    }
                }
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
            }

            finished = true;
        }
        finally
        {
            if (!finished)
            {
                Kill(process);
            }
        }
    }

    private static Process Start(string? gitDir, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?>? env)
    {
        var process = new Process { StartInfo = StartInfo(gitDir, args, env) };
        if (!process.Start())
        {
            throw new GitException("git could not be started.");
        }

        return process;
    }

    private static async Task<string> ReadLimitedAsync(StreamReader reader, int max, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (sb.Length < max)
            {
                sb.Append(buffer, 0, Math.Min(read, max - sb.Length));
            }
        }

        return sb.ToString();
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // it ended meanwhile
        }
    }
}
