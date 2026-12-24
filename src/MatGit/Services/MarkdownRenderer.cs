using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MatGit.Services.Git;

namespace MatGit.Services;

/// <summary>Where the relative links of a document lead: the folder of the document in its repository at a ref (for a README), or nowhere (an issue, a comment).</summary>
public sealed record MarkdownBase(string RepoUrl, string Ref, string Folder)
{
    public string Src(string path) => $"{RepoUrl}/src/{GitNames.UrlPath(Ref)}/{GitNames.UrlPath(path)}";

    public string Raw(string path) => $"{RepoUrl}/raw/{GitNames.UrlPath(Ref)}/{GitNames.UrlPath(path)}";
}

/// <summary>
/// Markdown as people write it on a forge (README, issues, comments) into HTML that is safe to show: no HTML of the author at all (it is shown as text), only the
/// extensions that write plain markup (tables, task lists, footnotes, strike-through, automatic links, heading ids), never generic attributes or embedded media.
/// Every link is checked: http, https, mailto and addresses of this site; anything else (<c>javascript:</c>, <c>data:</c> …) loses its address. Relative links of a
/// README lead into the repository (files to their page, pictures to their raw file). The page has the only h1: headings are one level lower (h1 becomes h2), and the
/// alignment of a column is an attribute, because the policy of the site allows no inline style.
/// </summary>
public static partial class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseFootnotes()
        .UseListExtras()
        .UseDefinitionLists()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .Build();

    public static string ToHtml(string? markdown, MarkdownBase? links = null)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var document = Markdown.Parse(markdown.Length > 1_000_000 ? markdown[..1_000_000] : markdown, Pipeline);
        foreach (var heading in document.Descendants<HeadingBlock>())
        {
            heading.Level = Math.Min(heading.Level + 1, 6);
        }

        foreach (var link in document.Descendants<LinkInline>())
        {
            link.Url = Rewrite(link.Url, link.IsImage, links);
            if (link.Reference is { } reference)
            {
                reference.Url = Rewrite(reference.Url, link.IsImage, links);
            }
        }

        foreach (var auto in document.Descendants<AutolinkInline>())
        {
            if (Rewrite(auto.Url, false, null) is not { Length: > 0 } safe)
            {
                auto.Url = string.Empty;
            }
            else
            {
                auto.Url = safe;
            }
        }

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();
        return ColumnStyle().Replace(writer.ToString(), "<$1 align=\"$2\">");
    }

    /// <summary>What Markdig writes for an aligned column of a table; text of the author never looks like this (its &lt; is written as an entity).</summary>
    [GeneratedRegex("""<(t[hd]) style="text-align: (left|center|right);">""", RegexOptions.CultureInvariant)]
    private static partial Regex ColumnStyle();

    /// <summary>The address a link may have: safe as it is, made to lead into the repository, or empty.</summary>
    public static string Rewrite(string? url, bool image, MarkdownBase? links)
    {
        var u = (url ?? string.Empty).Trim();
        if (u.Length == 0)
        {
            return string.Empty;
        }

        if (u.StartsWith('#'))
        {
            return u;
        }

        if (Uri.TryCreate(u, UriKind.Absolute, out var absolute) && !u.StartsWith('/'))
        {
            return absolute.Scheme switch
            {
                "http" or "https" => u,
                "mailto" when !image => u,
                _ => string.Empty,
            };
        }

        if (u.StartsWith("//", StringComparison.Ordinal) || u.Contains(':', StringComparison.Ordinal) && u.IndexOf(':') < (u.IndexOfAny(['/', '?', '#']) is var i && i >= 0 ? i : u.Length))
        {
            return string.Empty;
        }

        if (u.StartsWith('/') || links is null)
        {
            return u.StartsWith('/') ? u : string.Empty;
        }

        // a relative link of a document in a repository: ./docs/a.md, ../img/x.png, img/x.png#frag
        var cut = u.IndexOfAny(['?', '#']);
        var path = cut < 0 ? u : u[..cut];
        var tail = cut < 0 ? string.Empty : u[cut..];
        var parts = new List<string>(links.Folder.Length == 0 ? [] : links.Folder.Split('/'));
        foreach (var part in Uri.UnescapeDataString(path).Split('/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(part);
        }

        var target = string.Join('/', parts);
        return (image ? links.Raw(target) : links.Src(target)) + tail;
    }

    /// <summary>Is this the name of a Markdown file?</summary>
    public static bool IsMarkdown(string fileName)
        => fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase)
           || fileName.EndsWith(".mdown", StringComparison.OrdinalIgnoreCase);
}
