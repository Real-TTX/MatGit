using System.Text.RegularExpressions;

namespace MatGit.Services.Git;

/// <summary>
/// What a name may be: of an owner and a repository (in the addresses), of a branch or a tag (the rules of <c>git check-ref-format</c>), of a path in a repository,
/// of a commit id. Everything a person types goes through here before it reaches git.
/// </summary>
public static partial class GitNames
{
    /// <summary>The empty tree of git (SHA-1): the parent of a first commit when its diff is drawn.</summary>
    public const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    /// <summary>The names an owner can never have: the first segments of the pages and files of MatGit, and words that mislead.</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "about", "account", "admin", "administrator", "api", "assets", "css", "error", "explore", "favicon.svg", "favicon.ico", "health", "img", "index",
        "issues", "js", "language", "live", "llms.txt", "login", "logout", "manifest.webmanifest", "matui", "new", "offline.html", "organizations", "overview",
        "pulls", "register", "repositories", "robots.txt", "root", "settings", "signin", "signout", "signup", "sitemap.xml", "sw.js", "system", "user", "users",
        "v2", "git", "matgit", "-", "_", ".", "..",
    };

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9_.-]{0,38}[A-Za-z0-9])?$")]
    private static partial Regex OwnerRegex();

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex RepositoryRegex();

    [GeneratedRegex("^[0-9a-f]{7,64}$")]
    private static partial Regex CommitRegex();

    /// <summary>An owner: 1 to 40 letters, digits, <c>- _ .</c>, starting and ending with a letter or digit, no two marks in a row, not a reserved word.</summary>
    public static bool IsOwnerName(string? name)
        => name is not null && OwnerRegex().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("--", StringComparison.Ordinal)
           && !Reserved.Contains(name) && !name.EndsWith(".git", StringComparison.OrdinalIgnoreCase);

    /// <summary>A repository: 1 to 100 letters, digits, <c>- _ .</c>, not only dots, not ending in <c>.git</c>, not <c>.</c> or <c>..</c>.</summary>
    public static bool IsRepositoryName(string? name)
        => name is not null && RepositoryRegex().IsMatch(name) && name.Trim('.').Length > 0 && !name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)
           && !name.StartsWith('.') && !name.Equals("info", StringComparison.OrdinalIgnoreCase);

    /// <summary>A full or short commit id (hex, 7 to 64 characters).</summary>
    public static bool IsCommitId(string? text) => text is not null && CommitRegex().IsMatch(text);

    /// <summary>A branch or tag name as <c>git check-ref-format --branch</c> takes it (without <c>refs/heads/</c>).</summary>
    public static bool IsRefName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name == "@" || name == "HEAD")
        {
            return false;
        }

        if (name.StartsWith('-') || name.StartsWith('/') || name.EndsWith('/') || name.EndsWith('.') || name.EndsWith(".lock", StringComparison.Ordinal))
        {
            return false;
        }

        if (name.Contains("..", StringComparison.Ordinal) || name.Contains("//", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (c < 0x20 || c == 0x7f || c is ' ' or '~' or '^' or ':' or '?' or '*' or '[' or '\\')
            {
                return false;
            }
        }

        return name.Split('/').All(part => part.Length > 0 && !part.StartsWith('.') && !part.EndsWith(".lock", StringComparison.Ordinal));
    }

    /// <summary>
    /// A path inside a repository: relative, separated by <c>/</c>, no empty part, no <c>.</c> or <c>..</c>, no <c>.git</c> folder, no control characters.
    /// Returns the cleaned path (no slash at either end), or null.
    /// </summary>
    public static string? CleanPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var trimmed = path.Replace('\\', '/').Trim('/');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (trimmed.Length > 4096 || trimmed.Any(c => c < 0x20 || c == 0x7f))
        {
            return null;
        }

        var parts = trimmed.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return string.Join('/', parts);
    }

    /// <summary>The folder of a path (<c>src/app/x.cs</c> → <c>src/app</c>), empty for the root.</summary>
    public static string Parent(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    /// <summary>The last part of a path.</summary>
    public static string FileName(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    /// <summary>A path joined from a folder and a name.</summary>
    public static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    /// <summary>A path as a part of an address: each part escaped, the slashes kept.</summary>
    public static string UrlPath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
