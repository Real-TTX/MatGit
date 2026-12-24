namespace MatGit.Services;

/// <summary>A language of a repository: its share of the code in percent and the colour of its dot (the colours people know from other forges).</summary>
public sealed record LanguageShare(string Name, string Colour, double Percent);

/// <summary>
/// The languages of a repository by the size of its files: known by the name of a file only (nothing is read). Folders of other people's code and of build output do not
/// count, nor do data and prose, unless there is nothing else (a repository of texts is Markdown).
/// </summary>
public static class LanguageStats
{
    public const string OtherColour = "#8a8f98";

    private static readonly Dictionary<string, (string Name, string Colour, bool Prose)> ByExtension = Build(
        ("C#", "#178600", false, "cs csx"), ("Razor", "#512be4", false, "cshtml razor"), ("TypeScript", "#3178c6", false, "ts tsx mts cts"),
        ("JavaScript", "#c9a800", false, "js mjs cjs jsx"), ("Vue", "#41b883", false, "vue"), ("Svelte", "#ff3e00", false, "svelte"),
        ("HTML", "#e34c26", false, "html htm xhtml"), ("CSS", "#663399", false, "css"), ("SCSS", "#c6538c", false, "scss sass less"), ("Python", "#3572a5", false, "py pyw pyi"),
        ("Go", "#00add8", false, "go"), ("Rust", "#b7410e", false, "rs"), ("Java", "#b07219", false, "java"), ("Kotlin", "#a97bff", false, "kt kts"), ("Scala", "#c22d40", false, "scala"),
        ("Dart", "#00b4ab", false, "dart"), ("Swift", "#f05138", false, "swift"), ("Objective-C", "#438eff", false, "m mm"), ("C", "#6e7681", false, "c h"),
        ("C++", "#f34b7d", false, "cpp cc cxx hpp hh"), ("PHP", "#4f5d95", false, "php"), ("Ruby", "#701516", false, "rb rake gemspec"), ("Shell", "#4e9a06", false, "sh bash zsh fish ksh"),
        ("PowerShell", "#012456", false, "ps1 psm1 psd1"), ("SQL", "#e38c00", false, "sql"), ("Lua", "#000080", false, "lua"), ("XAML", "#0c54c2", false, "xaml axaml"),
        ("Markdown", "#083fa1", true, "md markdown"), ("YAML", "#cb171e", true, "yml yaml"), ("JSON", "#6e7681", true, "json jsonc json5"), ("TOML", "#9c4221", true, "toml"),
        ("Text", "#8a8f98", true, "txt adoc rst"));

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "vendor", "dist", "bin", "obj", "third_party", "packages", ".git" };

    /// <summary>The languages of files (their paths and sizes), the largest first: at most <paramref name="max"/>, the rest as one more entry "Other" named by the caller.</summary>
    public static IReadOnlyList<LanguageShare> Of(IEnumerable<(string Path, long Size)> files, int max = 5, string other = "Other")
    {
        var code = new Dictionary<string, (string Colour, long Size)>(StringComparer.Ordinal);
        var prose = new Dictionary<string, (string Colour, long Size)>(StringComparer.Ordinal);
        foreach (var (path, size) in files)
        {
            var parts = path.Split('/');
            var name = parts[^1].ToLowerInvariant();
            if (size <= 0 || parts.Take(parts.Length - 1).Any(SkippedFolders.Contains) || name.EndsWith(".min.js", StringComparison.Ordinal) || name.EndsWith(".min.css", StringComparison.Ordinal)
                || Find(name) is not { } language)
            {
                continue;
            }

            var into = language.Prose ? prose : code;
            into[language.Name] = (language.Colour, (into.TryGetValue(language.Name, out var known) ? known.Size : 0) + size);
        }

        var counted = code.Count > 0 ? code : prose;
        double total = counted.Values.Sum(v => v.Size);
        if (total <= 0)
        {
            return [];
        }

        var sorted = counted.OrderByDescending(v => v.Value.Size).ThenBy(v => v.Key, StringComparer.Ordinal).ToList();
        var list = sorted.Take(sorted.Count > max ? max - 1 : max).Select(v => new LanguageShare(v.Key, v.Value.Colour, v.Value.Size * 100 / total)).ToList();
        if (sorted.Count > max)
        {
            list.Add(new LanguageShare(other, OtherColour, 100 - list.Sum(l => l.Percent)));
        }

        return list;
    }

    private static (string Name, string Colour, bool Prose)? Find(string name)
    {
        if (name is "dockerfile" || name.StartsWith("dockerfile.", StringComparison.Ordinal))
        {
            return ("Dockerfile", "#384d54", false);
        }

        if (name is ".profile" or ".bashrc" or ".zshrc" or "makefile")
        {
            return ("Shell", "#4e9a06", false);
        }

        var dot = name.LastIndexOf('.');
        return dot >= 0 && ByExtension.TryGetValue(name[(dot + 1)..], out var found) ? found : null;
    }

    private static Dictionary<string, (string Name, string Colour, bool Prose)> Build(params (string Name, string Colour, bool Prose, string Extensions)[] languages)
        => languages.SelectMany(l => l.Extensions.Split(' ').Select(e => (Extension: e, Language: (l.Name, l.Colour, l.Prose)))).ToDictionary(x => x.Extension, x => x.Language, StringComparer.Ordinal);
}
