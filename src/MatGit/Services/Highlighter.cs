using System.Net;
using System.Text;

namespace MatGit.Services;

/// <summary>
/// A small highlighter for the code view, on the server (no script, nothing from another site): it knows comments, strings, numbers and keywords of the common
/// languages and the tags of markup, chosen by the name of the file. Every line comes back as encoded HTML of its own, with <c>span</c>s of the classes
/// <c>mg-tk-*</c> closed at its end, so the page can number the lines. Anything it does not know is plain text: a wrong guess never hides code.
/// </summary>
public static class Highlighter
{
    /// <summary>Files larger than this are shown without colours.</summary>
    public const int MaxLength = 512 * 1024;

    private sealed record Spec(string Name, string[] LineComments, (string Start, string End)[] BlockComments, string Quotes, HashSet<string> Keywords,
        bool IgnoreCase = false, bool HashMeta = false, bool Markup = false, bool Json = false, bool AtWords = false);

    private static HashSet<string> Words(string list, bool ignoreCase = false)
        => new(list.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly HashSet<string> CFamily = Words("if else for while do switch case default break continue return goto try catch finally throw new delete this "
        + "true false null void static const public private protected class struct enum interface namespace using import export extends implements typeof sizeof");

    private static readonly Spec CSharp = new("C#", ["//"], [("/*", "*/")], "\"'", Words("abstract as async await base bool break byte case catch char checked class const continue "
        + "decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long "
        + "namespace new null object operator out override params partial private protected public readonly record ref required return sbyte sealed set short sizeof stackalloc "
        + "static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield nameof file global"), HashMeta: true);

    private static readonly Spec JavaScript = new("JavaScript", ["//"], [("/*", "*/")], "\"'`", Words("async await break case catch class const continue debugger default delete do else "
        + "export extends false finally for from function get if import in instanceof let new null of return set static super switch this throw true try typeof undefined var void "
        + "while with yield type interface enum implements private protected public readonly declare namespace abstract as keyof any number string boolean never unknown"));

    private static readonly Spec Java = new("Java", ["//"], [("/*", "*/")], "\"'", Words("abstract assert boolean break byte case catch char class const continue default do double else "
        + "enum extends final finally float for goto if implements import instanceof int interface long native new null package private protected public return short static super "
        + "switch synchronized this throw throws transient true false try void volatile while var record sealed permits yield fun val when object companion data suspend override "
        + "open internal lateinit init by is in out typealias"), AtWords: true);

    private static readonly Spec Go = new("Go", ["//"], [("/*", "*/")], "\"'`", Words("break case chan const continue default defer else fallthrough for func go goto if import "
        + "interface map package range return select struct switch type var true false nil iota int int8 int16 int32 int64 uint uint8 uint16 uint32 uint64 float32 float64 string "
        + "bool byte rune error any"));

    private static readonly Spec Rust = new("Rust", ["//"], [("/*", "*/")], "\"", Words("as async await break const continue crate dyn else enum extern false fn for if impl in let "
        + "loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while i8 i16 i32 i64 u8 u16 u32 u64 usize isize f32 f64 bool char str String Option Some None Result Ok Err"));

    private static readonly Spec C = new("C", ["//"], [("/*", "*/")], "\"'", Words("auto break case char const continue default do double else enum extern float for goto if "
        + "inline int long register return short signed sizeof static struct switch typedef union unsigned void volatile while bool true false nullptr class namespace template "
        + "typename public private protected virtual override new delete this using operator friend explicit constexpr noexcept auto std"), HashMeta: true);

    private static readonly Spec Php = new("PHP", ["//", "#"], [("/*", "*/")], "\"'", Words("abstract and array as break callable case catch class clone const continue declare default do echo "
        + "else elseif empty enddeclare endfor endforeach endif endswitch endwhile extends final finally fn for foreach function global goto if implements include instanceof insteadof "
        + "interface isset list match namespace new or print private protected public readonly require return static switch throw trait try unset use var while yield true false null", true));

    private static readonly Spec Swift = new("Swift", ["//"], [("/*", "*/")], "\"", Words("associatedtype class deinit enum extension fileprivate func import init inout internal let open "
        + "operator private protocol public rethrows static struct subscript typealias var break case continue default defer do else fallthrough for guard if in repeat return switch "
        + "where while as catch false is nil super self Self throw throws true try async await"), AtWords: true);

    private static readonly Spec Python = new("Python", ["#"], [("\"\"\"", "\"\"\""), ("'''", "'''")], "\"'", Words("and as assert async await break class continue def del elif else except "
        + "False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield self print match case"), AtWords: true);

    private static readonly Spec Ruby = new("Ruby", ["#"], [("=begin", "=end")], "\"'", Words("alias and begin break case class def defined? do else elsif end ensure false for if in module "
        + "next nil not or redo rescue retry return self super then true undef unless until when while yield require attr_accessor attr_reader private protected public"));

    private static readonly Spec Shell = new("Shell", ["#"], [], "\"'", Words("if then else elif fi case esac for while until do done in function return exit export local readonly "
        + "set unset shift source echo cd test true false"));

    private static readonly Spec PowerShell = new("PowerShell", ["#"], [("<#", "#>")], "\"'", Words("begin break catch class continue data define do dynamicparam else elseif end exit "
        + "filter finally for foreach from function if in param process return switch throw trap try until using var while workflow", true));

    private static readonly Spec Sql = new("SQL", ["--"], [("/*", "*/")], "'", Words("select from where and or not insert into values update set delete create table alter drop index "
        + "primary key foreign references join left right inner outer full on as group by order having limit offset distinct union all null is in exists between like case when then "
        + "else end begin commit rollback transaction view trigger function procedure returns return declare int integer bigint varchar text boolean date timestamp default unique "
        + "constraint check cascade with", true));

    private static readonly Spec Yaml = new("YAML", ["#"], [], "\"'", Words("true false null yes no on off"));

    private static readonly Spec Toml = new("TOML", ["#"], [], "\"'", Words("true false"));

    private static readonly Spec Ini = new("INI", [";", "#"], [], "\"", Words("true false"));

    private static readonly Spec Docker = new("Dockerfile", ["#"], [], "\"'", Words("FROM RUN CMD LABEL EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL "
        + "HEALTHCHECK SHELL AS MAINTAINER", true));

    private static readonly Spec Css = new("CSS", [], [("/*", "*/")], "\"'", Words("important inherit initial unset none auto"), AtWords: true);

    private static readonly Spec Json = new("JSON", [], [], "\"", Words("true false null"), Json: true);

    private static readonly Spec Markup = new("Markup", [], [("<!--", "-->")], "\"'", [], Markup: true);

    private static readonly Spec Razor = new("Razor", [], [("<!--", "-->"), ("@*", "*@")], "\"'", CFamily, Markup: true);

    /// <summary>The language of a file by its name; null when it is not known (the file is shown as text).</summary>
    private static Spec? SpecOf(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        if (name is "dockerfile" || name.StartsWith("dockerfile.", StringComparison.Ordinal) || name.EndsWith(".dockerfile", StringComparison.Ordinal))
        {
            return Docker;
        }

        if (name is "makefile" or ".bashrc" or ".profile" or ".zshrc" or ".gitignore" or ".gitattributes" or ".dockerignore" or ".editorconfig")
        {
            return name is ".editorconfig" ? Ini : Shell;
        }

        var dot = name.LastIndexOf('.');
        var ext = dot < 0 ? string.Empty : name[(dot + 1)..];
        return ext switch
        {
            "cs" or "csx" => CSharp,
            "js" or "mjs" or "cjs" or "jsx" or "ts" or "tsx" or "mts" or "cts" or "vue" or "svelte" => JavaScript,
            "java" or "kt" or "kts" or "scala" or "groovy" or "gradle" or "dart" => Java,
            "go" => Go,
            "rs" => Rust,
            "c" or "h" or "cpp" or "cc" or "cxx" or "hpp" or "hh" or "m" or "mm" => C,
            "php" => Php,
            "swift" => Swift,
            "py" or "pyw" or "pyi" => Python,
            "rb" or "rake" or "gemspec" => Ruby,
            "sh" or "bash" or "zsh" or "fish" or "ksh" => Shell,
            "ps1" or "psm1" or "psd1" => PowerShell,
            "sql" => Sql,
            "yml" or "yaml" => Yaml,
            "toml" => Toml,
            "ini" or "cfg" or "conf" or "properties" or "env" => Ini,
            "css" or "scss" or "less" => Css,
            "json" or "jsonc" or "json5" or "webmanifest" or "csproj.user" => Json,
            "xml" or "html" or "htm" or "xhtml" or "svg" or "csproj" or "props" or "targets" or "slnx" or "xaml" or "axaml" or "resx" or "config" or "plist" or "nuspec" => Markup,
            "cshtml" or "razor" => Razor,
            _ => null,
        };
    }

    /// <summary>The name of the language of a file, for the head of the code view (null when it is not known).</summary>
    public static string? LanguageOf(string fileName) => SpecOf(fileName)?.Name;

    /// <summary>The lines of a text as HTML: highlighted when the language is known and the text is not too long, else only encoded.</summary>
    public static IReadOnlyList<string> Lines(string text, string fileName)
    {
        var spec = text.Length <= MaxLength ? SpecOf(fileName) : null;
        var html = spec is null ? Encode(text) : Highlight(text, spec);
        var lines = html.Split('\n');
        if (lines.Length > 1 && lines[^1].Length == 0)
        {
            lines = lines[..^1];
        }

        return spec is null ? lines : CloseSpans(lines);
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));

    private static string Highlight(string source, Spec spec)
    {
        var text = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new StringBuilder(text.Length * 2);
        var i = 0;
        var lineStart = true;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n')
            {
                sb.Append('\n');
                i++;
                lineStart = true;
                continue;
            }

            if (spec.Markup && TryMarkup(text, ref i, sb, spec))
            {
                lineStart = false;
                continue;
            }

            var block = spec.BlockComments.FirstOrDefault(b => Starts(text, i, b.Start));
            if (block.Start is not null)
            {
                var end = text.IndexOf(block.End, i + block.Start.Length, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + block.End.Length;
                Span(sb, block.Start.Contains('"') || block.Start.Contains('\'') ? "mg-tk-s" : "mg-tk-c", text[i..end]);
                i = end;
                continue;
            }

            if (spec.LineComments.Any(l => Starts(text, i, l)) && !(spec.Name == "Shell" && c == '#' && i > 0 && !char.IsWhiteSpace(text[i - 1]) && !lineStart))
            {
                var end = text.IndexOf('\n', i);
                end = end < 0 ? text.Length : end;
                Span(sb, "mg-tk-c", text[i..end]);
                i = end;
                continue;
            }

            if (spec.HashMeta && c == '#' && lineStart)
            {
                var end = text.IndexOf('\n', i);
                end = end < 0 ? text.Length : end;
                Span(sb, "mg-tk-p", text[i..end]);
                i = end;
                continue;
            }

            if (spec.Quotes.Contains(c))
            {
                var end = StringEnd(text, i, c);
                var cls = spec.Json && IsJsonKey(text, end) ? "mg-tk-a" : "mg-tk-s";
                Span(sb, cls, text[i..end]);
                i = end;
                lineStart = false;
                continue;
            }

            if (char.IsDigit(c) && (i == 0 || !IsWord(text[i - 1])))
            {
                var end = i + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '.' or '_') && !(text[end] == '.' && end + 1 < text.Length && text[end + 1] == '.'))
                {
                    end++;
                }

                Span(sb, "mg-tk-n", text[i..end]);
                i = end;
                lineStart = false;
                continue;
            }

            if (IsWordStart(c) || (spec.AtWords && c == '@' && i + 1 < text.Length && IsWordStart(text[i + 1])))
            {
                var end = i + 1;
                while (end < text.Length && IsWord(text[end]))
                {
                    end++;
                }

                var word = text[i..end];
                if (c == '@')
                {
                    Span(sb, "mg-tk-p", word);
                }
                else if (spec.Keywords.Contains(word))
                {
                    Span(sb, "mg-tk-k", word);
                }
                else if (end < text.Length && text[end] == '(' && !spec.Json)
                {
                    Span(sb, "mg-tk-f", word);
                }
                else
                {
                    sb.Append(WebUtility.HtmlEncode(word));
                }

                i = end;
                lineStart = false;
                continue;
            }

            if (!char.IsWhiteSpace(c))
            {
                lineStart = false;
            }

            sb.Append(WebUtility.HtmlEncode(c.ToString()));
            i++;
        }

        return sb.ToString();
    }

    /// <summary>A tag of markup (<c>&lt;name attr="value"&gt;</c>): the name as a tag, the attributes and their values.</summary>
    private static bool TryMarkup(string text, ref int i, StringBuilder sb, Spec spec)
    {
        if (text[i] != '<' || i + 1 >= text.Length || !(char.IsLetter(text[i + 1]) || text[i + 1] is '/' or '?' or '!') || Starts(text, i, "<!--"))
        {
            return false;
        }

        var start = i;
        var j = i + 1;
        if (text[j] is '/' or '?' or '!')
        {
            j++;
        }

        var nameEnd = j;
        while (nameEnd < text.Length && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is ':' or '-' or '_' or '.'))
        {
            nameEnd++;
        }

        sb.Append(WebUtility.HtmlEncode(text[start..j]));
        Span(sb, "mg-tk-t", text[j..nameEnd]);
        j = nameEnd;
        while (j < text.Length && text[j] != '>')
        {
            var ch = text[j];
            if (ch is '"' or '\'')
            {
                var end = StringEnd(text, j, ch);
                Span(sb, "mg-tk-s", text[j..end]);
                j = end;
            }
            else if (char.IsLetter(ch) || ch is '@' or ':' or '-' or '_')
            {
                var end = j + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is ':' or '-' or '_' or '.' or '@'))
                {
                    end++;
                }

                Span(sb, "mg-tk-a", text[j..end]);
                j = end;
            }
            else
            {
                sb.Append(ch == '\n' ? "\n" : WebUtility.HtmlEncode(ch.ToString()));
                j++;
            }
        }

        if (j < text.Length)
        {
            sb.Append("&gt;");
            j++;
        }

        i = j;
        return true;
    }

    private static int StringEnd(string text, int start, char quote)
    {
        var j = start + 1;
        while (j < text.Length)
        {
            var ch = text[j];
            if (ch == '\\')
            {
                j += 2;
                continue;
            }

            if (ch == quote)
            {
                return j + 1;
            }

            if (ch == '\n' && quote != '`')
            {
                return j;
            }

            j++;
        }

        return text.Length;
    }

    private static bool IsJsonKey(string text, int end)
    {
        var j = end;
        while (j < text.Length && text[j] is ' ' or '\t')
        {
            j++;
        }

        return j < text.Length && text[j] == ':';
    }

    private static bool Starts(string text, int i, string token) => string.CompareOrdinal(text, i, token, 0, token.Length) == 0;

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_' || c == '$';

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    // a token over several lines is split at its line ends (CloseSpans closes and opens it again)
    private static void Span(StringBuilder sb, string cls, string text)
    {
        sb.Append("<span class=\"").Append(cls).Append("\">").Append(WebUtility.HtmlEncode(text)).Append("</span>");
    }

    /// <summary>Every line closes the spans it opened and opens them again on the next line, so each line is HTML of its own.</summary>
    private static string[] CloseSpans(string[] lines)
    {
        var result = new string[lines.Length];
        string? open = null;
        for (var n = 0; n < lines.Length; n++)
        {
            var line = lines[n];
            var sb = new StringBuilder();
            if (open is not null)
            {
                sb.Append(open);
            }

            sb.Append(line);
            var depthOpen = LastUnclosed(open is null ? line : open + line);
            if (depthOpen is not null)
            {
                sb.Append("</span>");
            }

            open = depthOpen;
            result[n] = sb.ToString();
        }

        return result;
    }

    /// <summary>The opening tag of a span that is still open at the end of the text (spans of the highlighter never nest), or null.</summary>
    private static string? LastUnclosed(string html)
    {
        var lastOpen = html.LastIndexOf("<span class=\"", StringComparison.Ordinal);
        if (lastOpen < 0)
        {
            return null;
        }

        var lastClose = html.LastIndexOf("</span>", StringComparison.Ordinal);
        if (lastClose > lastOpen)
        {
            return null;
        }

        var end = html.IndexOf('>', lastOpen);
        return end < 0 ? null : html[lastOpen..(end + 1)];
    }
}
