using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace MatGit.Services;

/// <summary>Small helpers for the markup of the toolkit: icons, the logo, initials, sizes.</summary>
public static partial class Ui
{
    public const string AppId = "matgit";
    public const string AppName = "MatGit";

    /// <summary>The accent of MatGit: a bronze (white text on it 6.3:1), 1.04 from Matcad (the nearest app, MatDesign IDENT-04); the first rust #9c3d12 was too close to Matcad's rust.</summary>
    public const string Accent = "#7c5a00";

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex NameRegex();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColourRegex();

    /// <summary>An icon from the page's inline sprite (the toolkit's and the app's own).</summary>
    public static IHtmlContent Icon(string name, string? extraClass = null, string? colour = null)
    {
        if (!NameRegex().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not an icon name.", nameof(name));
        }

        var cls = string.IsNullOrEmpty(extraClass) ? "mat-icon" : $"mat-icon {extraClass}";
        var data = IsColour(colour) ? $" data-colour=\"{colour}\"" : string.Empty;
        return new HtmlString($"<svg class=\"{cls}\"{data} aria-hidden=\"true\" focusable=\"false\"><use href=\"#mat-i-{name}\"></use></svg>");
    }

    public static bool IsColour(string? value) => value is not null && ColourRegex().IsMatch(value);

    /// <summary>The logo of the menu and the sign-in: the mark of MatGit.</summary>
    public static IHtmlContent Logo(string size = "md")
        => new HtmlString($"<span class=\"mat-logo mat-logo--{size} mg-logo\" role=\"img\" aria-label=\"{AppName}\"><svg class=\"mat-icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"#mat-i-matgit\"></use></svg></span>");

    public static string Initials(string name)
    {
        var letters = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));
        return letters.Length == 0 ? "?" : letters;
    }

    /// <summary>One of the eight hues (<c>mg-hue--0</c> .. <c>7</c> in app.css) a name always gets: people and repositories are told apart at a glance.</summary>
    public static string Hue(string? name)
    {
        var hash = 2166136261u;
        foreach (var ch in (name ?? string.Empty).ToLowerInvariant())
        {
            hash = (hash ^ ch) * 16777619u;
        }

        return "mg-hue--" + ((hash >> 8) % 8).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The avatar of a person or an organization: the initials in the hue of the name. Size <c>sm</c>, <c>lg</c>, <c>xl</c> or empty; <paramref name="tip"/> names them on hover.</summary>
    public static IHtmlContent Avatar(string? name, string size = "sm", string? tip = null)
    {
        var text = string.IsNullOrWhiteSpace(name) ? "?" : name;
        var cls = "mat-avatar" + (size.Length > 0 ? " mat-avatar--" + size : string.Empty) + " mg-avatar " + Hue(text);
        var title = tip is null ? string.Empty : $" data-tip=\"{WebUtility.HtmlEncode(tip)}\"";
        return new HtmlString($"<span class=\"{cls}\"{title} aria-hidden=\"true\">{WebUtility.HtmlEncode(Initials(text))}</span>");
    }

    /// <summary>The tile of a repository: its kind as an icon (private, fork, archived) in the hue of its name.</summary>
    public static IHtmlContent RepoTile(string fullName, bool isPrivate, bool isFork = false, bool isArchived = false, string? extraClass = null)
    {
        var icon = Icon(isArchived ? "archive" : isPrivate ? "lock" : isFork ? "fork" : "repo");
        return new HtmlString($"<span class=\"mg-tile {Hue(fullName)}{(extraClass is null ? string.Empty : " " + extraClass)}\" aria-hidden=\"true\">{icon}</span>");
    }

    /// <summary>The icon of a file by its name: text, picture, archive, script, or just a file.</summary>
    public static string FileIcon(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".MD" or ".MARKDOWN" or ".TXT" or ".RST" or ".ADOC" or ".PDF" => "file-text",
        ".PNG" or ".JPG" or ".JPEG" or ".GIF" or ".WEBP" or ".SVG" or ".ICO" or ".AVIF" or ".BMP" => "image",
        ".ZIP" or ".GZ" or ".TAR" or ".7Z" or ".RAR" => "archive",
        ".SH" or ".BASH" or ".PS1" or ".CMD" or ".BAT" => "terminal",
        _ => "file",
    };

    /// <summary>A share in percent as people read it: 12.3 %, never 0 for something that is there.</summary>
    public static string Percent(double value) => value < 0.1 ? "< " + 0.1.ToString("0.0", CultureInfo.CurrentUICulture) + " %" : value.ToString("0.0", CultureInfo.CurrentUICulture) + " %";

    /// <summary>A size for people: 812 B, 14.2 KB, 3.1 MB.</summary>
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var culture = CultureInfo.CurrentUICulture;
        return unit == 0 ? $"{bytes} B" : value.ToString(value < 10 ? "0.0" : "0", culture) + " " + units[unit];
    }
}
