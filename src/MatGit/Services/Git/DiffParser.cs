using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MatGit.Services.Git;

/// <summary>
/// Reads the patch git writes (<c>git diff -p</c>): the files, their hunks and lines with their numbers. A diff that is too large is cut off: after
/// <see cref="MaxFiles"/> files or <see cref="MaxLines"/> lines the rest is counted but not kept, and a file with more than <see cref="MaxFileLines"/> lines is shown
/// as too large.
/// </summary>
public static partial class DiffParser
{
    public const int MaxFiles = 300;
    public const int MaxLines = 20000;
    public const int MaxFileLines = 3000;

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkRegex();

    public static GitDiff Parse(string patch)
    {
        var files = new List<DiffFile>();
        var additions = 0;
        var deletions = 0;
        var keptLines = 0;
        var truncated = false;

        Builder? file = null;
        var hunkLines = new List<DiffLine>();
        string? hunkHeader = null;
        int oldLine = 0, newLine = 0;

        void CloseHunk()
        {
            if (file is not null && hunkHeader is not null)
            {
                file.Hunks.Add(new DiffHunk(hunkHeader, hunkLines));
            }

            hunkHeader = null;
            hunkLines = [];
        }

        void CloseFile()
        {
            CloseHunk();
            if (file is null)
            {
                return;
            }

            additions += file.Additions;
            deletions += file.Deletions;
            if (files.Count < MaxFiles)
            {
                files.Add(file.Build());
            }
            else
            {
                truncated = true;
            }

            file = null;
        }

        foreach (var raw in patch.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                CloseFile();
                file = new Builder();
                var (a, b) = SplitHeader(line["diff --git ".Length..]);
                file.OldPath = a;
                file.NewPath = b;
                continue;
            }

            if (file is null)
            {
                continue;
            }

            if (hunkHeader is null)
            {
                if (line.StartsWith("new file mode", StringComparison.Ordinal))
                {
                    file.Status = DiffStatus.Added;
                }
                else if (line.StartsWith("deleted file mode", StringComparison.Ordinal))
                {
                    file.Status = DiffStatus.Deleted;
                }
                else if (line.StartsWith("rename from ", StringComparison.Ordinal))
                {
                    file.Status = DiffStatus.Renamed;
                    file.OldPath = Unquote(line["rename from ".Length..]);
                }
                else if (line.StartsWith("rename to ", StringComparison.Ordinal))
                {
                    file.Status = DiffStatus.Renamed;
                    file.NewPath = Unquote(line["rename to ".Length..]);
                }
                else if (line.StartsWith("copy from ", StringComparison.Ordinal))
                {
                    file.Status = DiffStatus.Copied;
                    file.OldPath = Unquote(line["copy from ".Length..]);
                }
                else if (line.StartsWith("copy to ", StringComparison.Ordinal))
                {
                    file.Status = DiffStatus.Copied;
                    file.NewPath = Unquote(line["copy to ".Length..]);
                }
                else if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line.StartsWith("GIT binary patch", StringComparison.Ordinal))
                {
                    file.IsBinary = true;
                }
                else if (line.StartsWith("--- ", StringComparison.Ordinal))
                {
                    var path = Unquote(line[4..]);
                    if (path != "/dev/null")
                    {
                        file.OldPath = StripPrefix(path, "a/");
                    }
                }
                else if (line.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    var path = Unquote(line[4..]);
                    if (path != "/dev/null")
                    {
                        file.NewPath = StripPrefix(path, "b/");
                    }
                }
            }

            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                var match = HunkRegex().Match(line);
                if (match.Success)
                {
                    CloseHunk();
                    hunkHeader = line;
                    oldLine = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    newLine = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                    continue;
                }
            }

            if (hunkHeader is null)
            {
                continue;
            }

            if (line.StartsWith('\\'))
            {
                // "\ No newline at end of file"
                continue;
            }

            DiffLine? parsed = line.Length == 0
                ? null
                : line[0] switch
                {
                    '+' => new DiffLine(DiffLineKind.Added, null, newLine++, line[1..]),
                    '-' => new DiffLine(DiffLineKind.Removed, oldLine++, null, line[1..]),
                    ' ' => new DiffLine(DiffLineKind.Context, oldLine++, newLine++, line[1..]),
                    _ => null,
                };
            if (parsed is null)
            {
                continue;
            }

            if (parsed.Kind == DiffLineKind.Added)
            {
                file.Additions++;
            }
            else if (parsed.Kind == DiffLineKind.Removed)
            {
                file.Deletions++;
            }

            file.LineCount++;
            if (file.LineCount > MaxFileLines)
            {
                file.TooLarge = true;
                continue;
            }

            if (keptLines >= MaxLines)
            {
                truncated = true;
                file.TooLarge = true;
                continue;
            }

            keptLines++;
            hunkLines.Add(parsed);
        }

        CloseFile();
        return new GitDiff(files, additions, deletions, truncated);
    }

    /// <summary>
    /// The two paths of <c>diff --git a/x b/x</c>: quoted ones are read as such; otherwise the line is split in its middle when both halves name the same path (a
    /// path with a space is then still right), else at <c> b/</c>.
    /// </summary>
    private static (string A, string B) SplitHeader(string rest)
    {
        if (rest.StartsWith('"'))
        {
            var end = ClosingQuote(rest, 0);
            var a = Unquote(rest[..(end + 1)]);
            var b = Unquote(rest[(end + 2)..]);
            return (StripPrefix(a, "a/"), StripPrefix(b, "b/"));
        }

        if ((rest.Length - 1) % 2 == 0)
        {
            var half = (rest.Length - 1) / 2;
            var left = rest[..half];
            var right = rest[(half + 1)..];
            if (left.StartsWith("a/", StringComparison.Ordinal) && right.StartsWith("b/", StringComparison.Ordinal) && left[2..] == right[2..])
            {
                return (left[2..], right[2..]);
            }
        }

        var split = rest.IndexOf(" b/", StringComparison.Ordinal);
        if (split > 0)
        {
            return (StripPrefix(rest[..split], "a/"), Unquote(rest[(split + 1)..]) is var b2 ? StripPrefix(b2, "b/") : string.Empty);
        }

        return (rest, rest);
    }

    private static int ClosingQuote(string text, int start)
    {
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '"')
            {
                return i;
            }
        }

        return text.Length - 1;
    }

    private static string StripPrefix(string path, string prefix) => path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path;

    /// <summary>A path git wrote in C quotes (<c>"a/caf\303\251 \"x\""</c>) back to its text; a path without quotes as it is (a tab may follow it).</summary>
    public static string Unquote(string text)
    {
        if (text.Length < 2 || text[0] != '"')
        {
            var tab = text.IndexOf('\t');
            return tab >= 0 ? text[..tab] : text;
        }

        var bytes = new List<byte>();
        for (var i = 1; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                break;
            }

            if (c != '\\' || i + 1 >= text.Length)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
                continue;
            }

            var n = text[++i];
            switch (n)
            {
                case 'n': bytes.Add((byte)'\n'); break;
                case 't': bytes.Add((byte)'\t'); break;
                case 'r': bytes.Add((byte)'\r'); break;
                case 'a': bytes.Add(7); break;
                case 'b': bytes.Add(8); break;
                case 'f': bytes.Add(12); break;
                case 'v': bytes.Add(11); break;
                case >= '0' and <= '7' when i + 2 < text.Length:
                    bytes.Add((byte)Convert.ToInt32(text.Substring(i, 3), 8));
                    i += 2;
                    break;
                default: bytes.Add((byte)n); break;
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private sealed class Builder
    {
        public string OldPath { get; set; } = string.Empty;

        public string NewPath { get; set; } = string.Empty;

        public DiffStatus Status { get; set; } = DiffStatus.Modified;

        public bool IsBinary { get; set; }

        public int Additions { get; set; }

        public int Deletions { get; set; }

        public int LineCount { get; set; }

        public bool TooLarge { get; set; }

        public List<DiffHunk> Hunks { get; } = [];

        public DiffFile Build()
            => new(OldPath, NewPath, Status, IsBinary, Additions, Deletions, TooLarge ? [] : Hunks, TooLarge);
    }
}
