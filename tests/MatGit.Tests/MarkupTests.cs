using System.Text.RegularExpressions;

namespace MatGit.Tests;

/// <summary>Rules of the markup the pages are held to, read from the sources.</summary>
public sealed partial class MarkupTests
{
    [GeneratedRegex("""<form\b[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex FormRegex();

    /// <summary>
    /// A form that posts carries the anti-forgery token: the tag helper adds it by itself only when the form has no <c>action</c>; a form with one needs
    /// <c>asp-antiforgery="true"</c> or <c>@Html.AntiForgeryToken()</c> (else the post is refused with 400).
    /// </summary>
    [Fact]
    public void Every_form_that_posts_carries_the_token()
    {
        var pages = Path.Combine(PlatformTests.Root(), "src", "MatGit", "Pages");
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(pages, "*.cshtml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match form in FormRegex().Matches(text))
            {
                var tag = form.Value;
                if (!tag.Contains("method=\"post\"", StringComparison.OrdinalIgnoreCase) || !tag.Contains(" action=", StringComparison.Ordinal)
                    || tag.Contains("asp-antiforgery=\"true\"", StringComparison.Ordinal))
                {
                    continue;
                }

                var end = text.IndexOf("</form>", form.Index, StringComparison.OrdinalIgnoreCase);
                var body = end < 0 ? string.Empty : text[form.Index..end];
                if (!body.Contains("AntiForgeryToken()", StringComparison.Ordinal))
                {
                    missing.Add($"{Path.GetRelativePath(pages, file)}: {tag}");
                }
            }
        }

        Assert.Empty(missing);
    }

    /// <summary>Every icon a page names is in the sprite of the toolkit or of the app.</summary>
    [Fact]
    public void Every_icon_of_the_pages_is_in_a_sprite()
    {
        var root = Path.Combine(PlatformTests.Root(), "src", "MatGit");
        var sprite = File.ReadAllText(Path.Combine(root, "wwwroot", "matui", "matui-icons.svg")) + File.ReadAllText(Path.Combine(root, "wwwroot", "img", "app-icons.svg"));
        var known = Regex.Matches(sprite, "id=\"mat-i-([a-z0-9-]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cshtml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(file), """Ui\.Icon\("([a-z0-9-]+)"|\("([a-z0-9-]+)", "mg-|=> \("([a-z0-9-]+)", |\? \("([a-z0-9-]+)", """))
            {
                var name = m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
                used.Add(name);
            }
        }

        var missing = used.Where(n => !known.Contains(n)).ToList();
        Assert.Empty(missing);
    }
}
