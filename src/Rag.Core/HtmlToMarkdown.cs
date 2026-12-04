using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>
/// Tolerant HTML to Markdown conversion for public web pages. It keeps the main content (main/article/body),
/// drops scripts, styles, navigation, headers, footers and forms, and never executes or fetches anything.
/// </summary>
public static class HtmlToMarkdown
{
    public const string Version = "html-markdown/1";
    private const int MaxInputChars = 4 * 1024 * 1024;
    private static readonly Regex Token = new(@"<!--.*?-->|<!\[CDATA\[.*?\]\]>|<![^>]*>|<\?[^>]*>|</?([A-Za-z][A-Za-z0-9:-]*)((?:[^>""']|""[^""]*""|'[^']*')*)>",
        RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Attribute = new(@"([A-Za-z_:][A-Za-z0-9_:.-]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'=<>`]+))",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { "script", "style", "noscript", "template", "svg", "head", "nav", "footer", "header", "aside", "form", "button", "iframe", "select", "canvas", "dialog" };
    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase)
        { "br", "hr", "img", "input", "meta", "link", "area", "base", "col", "embed", "source", "track", "wbr" };
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
        { "p", "div", "section", "article", "main", "body", "blockquote", "dl", "dt", "dd", "figure", "figcaption", "details", "summary", "address" };

    public sealed record Result(string Title, string Markdown, bool NoIndex);

    // Select only an actual heading in the captured HTML, not a heading-shaped string in script/style.
    // MediaWiki has used both heading id= and a nested span id=.
    internal static string WikipediaSection(string html, string anchor)
    {
        Wire.Require(html.Length <= MaxInputChars, "La página excede el tamaño admitido.");
        var headings = new List<(int Start, int Level, List<string> Anchors)>();
        var skip = new Stack<string>();
        var active = -1;
        foreach (Match token in Token.Matches(html))
        {
            var name = token.Groups[1].Value.ToLowerInvariant();
            var closing = token.Value.StartsWith("</", StringComparison.Ordinal);
            if (Skipped.Contains(name))
            {
                if (closing) { if (skip.Count > 0 && skip.Peek() == name) skip.Pop(); }
                else if (!Void.Contains(name) && !token.Value.EndsWith("/>", StringComparison.Ordinal)) skip.Push(name);
                continue;
            }
            if (skip.Count > 0) continue;
            if (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6')
            {
                if (closing) { active = -1; continue; }
                active = headings.Count;
                headings.Add((token.Index, name[1] - '0', []));
            }
            if (!closing && active >= 0 && AttributeValue(token.Groups[2].Value, "id") is { Length: > 0 } id)
                headings[active].Anchors.Add(Decode(id));
        }
        if (anchor.Length == 0) return html[..(headings.Count == 0 ? html.Length : headings[0].Start)];
        var found = headings.Select((h, i) => (h, i)).Where(x => x.h.Anchors.Contains(anchor, StringComparer.Ordinal)).ToList();
        Wire.Require(found.Count == 1, "Ancla HTML ausente o ambigua en la captura.");
        var (heading, index) = found[0];
        var end = headings.Skip(index + 1).FirstOrDefault(h => h.Level <= heading.Level).Start;
        return html[heading.Start..(end == 0 ? html.Length : end)];
    }

    internal static string CapturedCredit(string html)
    {
        Wire.Require(html is not null && html.Length <= 16384, "Crédito capturado demasiado grande.");
        return Clean(Decode(Token.Replace(html, " ")));
    }

    internal static (string Url, string Caption) WikipediaImageReference(string html, string file, string variant, int width)
    {
        var found = new List<(string Url, string Caption)>();
        var skip = new Stack<string>();
        foreach (Match token in Token.Matches(html))
        {
            var name = token.Groups[1].Value.ToLowerInvariant();
            var closing = token.Value.StartsWith("</", StringComparison.Ordinal);
            if (Skipped.Contains(name))
            {
                if (closing) { if (skip.Count > 0 && skip.Peek() == name) skip.Pop(); }
                else if (!Void.Contains(name) && !token.Value.EndsWith("/>", StringComparison.Ordinal)) skip.Push(name);
                continue;
            }
            if (closing || name != "img" || skip.Count > 0) continue;
            var attributes = token.Groups[2].Value;
            var candidates = new List<string> { Decode(AttributeValue(attributes, "src") ?? "") };
            foreach (var part in Decode(AttributeValue(attributes, "srcset") ?? "").Split(','))
                candidates.Add(part.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
            var matches = new List<string>();
            foreach (var candidate in candidates)
            {
                if (!Uri.TryCreate(candidate.StartsWith("//", StringComparison.Ordinal) ? "https:" + candidate : candidate, UriKind.Absolute, out var uri)
                    || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) continue;
                var parts = Uri.UnescapeDataString(uri.AbsolutePath).Split('/');
                var expected = file.Replace(' ', '_');
                var match = variant == "original"
                    ? uri.Host == "upload.wikimedia.org" && uri.AbsolutePath.StartsWith("/wikipedia/commons/", StringComparison.Ordinal)
                        && !uri.AbsolutePath.StartsWith("/wikipedia/commons/thumb/", StringComparison.Ordinal) && parts[^1] == expected
                    : uri.Host == "thumb.wikimedia.org" && uri.AbsolutePath.StartsWith("/wikipedia/commons/thumb/", StringComparison.Ordinal)
                        && parts.Length >= 3 && parts[^2] == expected && parts[^1] == width + "px-" + expected;
                if (match) matches.Add(uri.GetLeftPart(UriPartial.Path));
            }
            if (matches.Count > 0)
            {
                Wire.Require(matches.Distinct(StringComparer.Ordinal).Count() == 1, "Variante de imagen ambigua en la sección.");
                var caption = Clean(Decode(AttributeValue(attributes, "alt") ?? ""));
                Wire.Require(caption.Length <= 2000, "Pie de imagen demasiado grande.");
                found.Add((matches[0], caption));
            }
        }
        Wire.Require(found.Count == 1, "La figura o variante no tiene una ocurrencia inequívoca en esta sección capturada.");
        return found[0];
    }

    public static Result Convert(string html, Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        Wire.Require(html.Length <= MaxInputChars, "La página excede el tamaño admitido.");
        var title = Clean(Decode(Between(html, "title") ?? ""));
        var noIndex = Regex.IsMatch(html, @"<meta\s[^>]*name\s*=\s*[""']?robots[""']?[^>]*content\s*=\s*[""'][^""']*noindex",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var region = Region(html, "main") ?? Region(html, "article") ?? Region(html, "body") ?? html;
        var output = new StringBuilder();
        var line = new StringBuilder();
        var skip = new Stack<string>();
        var lists = new Stack<(bool Ordered, int Next)>();
        var pre = 0;
        var quote = 0;
        string? href = null;
        var linkText = new StringBuilder();
        var inLink = false;
        List<List<string>>? table = null;
        List<string>? row = null;
        StringBuilder? cell = null;
        var position = 0;

        void Text(string raw)
        {
            if (skip.Count > 0 || raw.Length == 0) return;
            var text = pre > 0 ? Decode(raw) : Regex.Replace(Decode(raw), @"\s+", " ");
            if (cell is not null) { cell.Append(text); return; }
            if (inLink) { linkText.Append(text); return; }
            line.Append(text);
        }
        void Flush(bool paragraph = true)
        {
            var text = line.ToString();
            line.Clear();
            if (pre == 0) text = text.Trim();
            if (text.Length == 0) { if (paragraph) Break(); return; }
            var prefix = quote > 0 ? string.Concat(Enumerable.Repeat("> ", quote)) : "";
            foreach (var part in text.Split('\n')) output.Append(prefix).Append(pre > 0 ? part : part.Trim()).Append('\n');
            if (paragraph) Break();
        }
        void Break()
        {
            if (output.Length > 0 && !(output.Length >= 2 && output[^1] == '\n' && output[^2] == '\n')) output.Append('\n');
        }

        foreach (Match match in Token.Matches(region))
        {
            Text(region[position..match.Index]);
            position = match.Index + match.Length;
            var name = match.Groups[1].Value.ToLowerInvariant();
            if (name.Length == 0) continue; // comment, doctype, CDATA, processing instruction
            var closing = match.Value.StartsWith("</", StringComparison.Ordinal);
            var selfClosing = match.Value.EndsWith("/>", StringComparison.Ordinal) || Void.Contains(name);
            if (Skipped.Contains(name))
            {
                if (closing) { if (skip.Count > 0 && skip.Peek() == name) skip.Pop(); }
                else if (!selfClosing) skip.Push(name);
                continue;
            }
            if (skip.Count > 0) continue;
            var attributes = closing ? "" : match.Groups[2].Value;
            switch (name)
            {
                case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                    Flush();
                    if (!closing) line.Append('#', name[1] - '0').Append(' ');
                    else Flush();
                    break;
                case "br":
                    if (cell is not null) cell.Append(' ');
                    else if (pre > 0) line.Append('\n');
                    else Flush(paragraph: false);
                    break;
                case "hr":
                    Flush(); output.Append("---\n\n");
                    break;
                case "pre":
                    if (!closing) { Flush(); output.Append("```\n"); pre++; }
                    else if (pre > 0) { var code = line.ToString().Trim('\n'); line.Clear(); output.Append(code).Append("\n```\n\n"); pre--; }
                    break;
                case "code":
                    if (pre == 0 && cell is null && !inLink) line.Append('`');
                    break;
                case "strong": case "b":
                    if (pre == 0) (cell ?? (inLink ? linkText : line)).Append("**");
                    break;
                case "em": case "i":
                    if (pre == 0) (cell ?? (inLink ? linkText : line)).Append('*');
                    break;
                case "a":
                    if (!closing)
                    {
                        href = Resolve(AttributeValue(attributes, "href"), baseUri);
                        inLink = cell is null;
                        linkText.Clear();
                    }
                    else if (inLink)
                    {
                        var text = linkText.ToString().Trim();
                        line.Append(href is not null && text.Length > 0 ? "[" + text.Replace("]", "\\]") + "](" + href + ")" : text);
                        inLink = false;
                        href = null;
                    }
                    break;
                case "img":
                    var alt = Clean(Decode(AttributeValue(attributes, "alt") ?? ""));
                    if (alt.Length > 0) (cell ?? line).Append("[imagen: ").Append(alt).Append(']');
                    break;
                case "ul": case "ol":
                    Flush();
                    if (!closing) lists.Push((name == "ol", 1));
                    else if (lists.Count > 0) { lists.Pop(); if (lists.Count == 0) Break(); }
                    break;
                case "li":
                    Flush(paragraph: false);
                    if (!closing)
                    {
                        var indent = new string(' ', Math.Max(0, lists.Count - 1) * 2);
                        if (lists.Count > 0 && lists.Peek().Ordered)
                        {
                            var (ordered, next) = lists.Pop();
                            lists.Push((ordered, next + 1));
                            line.Append(indent).Append(next).Append(". ");
                        }
                        else line.Append(indent).Append("- ");
                    }
                    break;
                case "blockquote":
                    Flush();
                    quote = closing ? Math.Max(0, quote - 1) : quote + 1;
                    break;
                case "table":
                    Flush();
                    if (!closing) table = [];
                    else if (table is not null) { WriteTable(output, table); table = null; }
                    break;
                case "tr":
                    if (table is null) break;
                    if (!closing) row = [];
                    else if (row is not null) { if (row.Count > 0) table.Add(row); row = null; }
                    break;
                case "td": case "th":
                    if (row is null) break;
                    if (!closing) cell = new StringBuilder();
                    else if (cell is not null) { row.Add(Clean(cell.ToString()).Replace("|", "\\|")); cell = null; }
                    break;
                default:
                    if (Blocks.Contains(name)) Flush();
                    break;
            }
        }
        Text(region[position..]);
        Flush();
        var markdown = Regex.Replace(output.ToString(), @"\n{3,}", "\n\n").Trim();
        if (title.Length == 0)
        {
            var heading = Regex.Match(markdown, @"^# (.+)$", RegexOptions.Multiline);
            title = heading.Success ? heading.Groups[1].Value.Trim() : "";
        }
        return new(title.Length > 200 ? title[..200].TrimEnd() : title, markdown + "\n", noIndex);
    }

    private static void WriteTable(StringBuilder output, List<List<string>> rows)
    {
        if (rows.Count == 0) return;
        var width = rows.Max(r => r.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            output.Append("| ").Append(string.Join(" | ", rows[i].Concat(Enumerable.Repeat("", width - rows[i].Count)))).Append(" |\n");
            if (i == 0) output.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", width))).Append('\n');
        }
        output.Append('\n');
    }

    private static string? Region(string html, string tag)
    {
        var open = Regex.Match(html, "<" + tag + @"(\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!open.Success) return null;
        var close = html.LastIndexOf("</" + tag, StringComparison.OrdinalIgnoreCase);
        return close > open.Index ? html[(open.Index + open.Length)..close] : html[(open.Index + open.Length)..];
    }

    private static string? Between(string html, string tag)
    {
        var match = Regex.Match(html, "<" + tag + @"(\s[^>]*)?>(.*?)</" + tag + ">", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[2].Value : null;
    }

    private static string? AttributeValue(string attributes, string name)
    {
        foreach (Match match in Attribute.Matches(attributes))
            if (match.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                return match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
        return null;
    }

    private static string? Resolve(string? href, Uri? baseUri)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        href = WebUtility.HtmlDecode(href.Trim());
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) && (baseUri is null || !Uri.TryCreate(baseUri, href, out uri))) return null;
        return uri!.Scheme is "https" or "http" or "mailto" ? uri.AbsoluteUri.Replace(")", "%29") : null;
    }

    // Zero-width characters are dropped so empty permalink anchors ("¶"-style links) disappear.
    private static string Decode(string value) => WebUtility.HtmlDecode(value).Replace('\u00a0', ' ')
        .Replace("\u200b", "").Replace("\u200c", "").Replace("\u200d", "").Replace("\ufeff", "");
    private static string Clean(string value) => Regex.Replace(value, @"\s+", " ").Trim();
}
