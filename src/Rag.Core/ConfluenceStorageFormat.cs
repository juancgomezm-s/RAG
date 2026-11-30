using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Rag.Core;

/// <summary>
/// Converts Confluence storage format (XHTML with ac:/ri: elements) to Markdown text. It never
/// resolves external entities, DTDs or links; unknown macros keep only their visible text.
/// </summary>
public static class ConfluenceStorageFormat
{
    public const string Version = "confluence-storage-markdown/1";
    private const int MaxInputChars = 4 * 1024 * 1024;
    private const int MaxDepth = 64;
    private const char LineBreak = (char)0x2028;
    private static readonly XNamespace Ac = "urn:confluence:ac";
    private static readonly XNamespace Ri = "urn:confluence:ri";
    private static readonly Regex NamedEntity = new("&([A-Za-z][A-Za-z0-9]{1,31});", RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new("<[^>]*>", RegexOptions.CultureInvariant);
    private static readonly Regex ExtraBlankLines = new("\n{3,}", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SilentMacros = new(StringComparer.OrdinalIgnoreCase)
        { "toc", "children", "attachments", "pagetree", "recently-updated", "contentbylabel", "jira", "anchor", "excerpt-include" };
    private static readonly Dictionary<string, string> PanelLabels = new(StringComparer.OrdinalIgnoreCase)
        { ["info"] = "Información", ["note"] = "Nota", ["warning"] = "Advertencia", ["tip"] = "Consejo", ["panel"] = "Panel" };

    public sealed record Result(string Markdown, bool Simplified);

    public static Result ToMarkdown(string storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        Wire.Require(storage.Length <= MaxInputChars, "El cuerpo de la página excede el tamaño admitido.");
        XElement root;
        try
        {
            var xml = "<root xmlns:ac=\"" + Ac.NamespaceName + "\" xmlns:ri=\"" + Ri.NamespaceName + "\">"
                + ReplaceNamedEntities(storage) + "</root>";
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true,
                IgnoreProcessingInstructions = true, MaxCharactersInDocument = MaxInputChars * 2L,
                MaxCharactersFromEntities = 0
            };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            // Malformed storage: keep only visible text and report the simplification.
            var text = WebUtility.HtmlDecode(Tag.Replace(storage, " "));
            return new(Normalize(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))), true);
        }
        var output = new StringBuilder();
        Blocks(root, output, 0);
        return new(Normalize(output.ToString()), false);
    }

    private static string ReplaceNamedEntities(string value) => NamedEntity.Replace(value, match =>
    {
        var name = match.Groups[1].Value;
        if (name is "amp" or "lt" or "gt" or "quot" or "apos") return match.Value;
        var decoded = WebUtility.HtmlDecode(match.Value);
        if (decoded == match.Value) return "&amp;" + name + ";";
        var builder = new StringBuilder();
        foreach (var rune in decoded.EnumerateRunes()) builder.Append("&#x").Append(rune.Value.ToString("X")).Append(';');
        return builder.ToString();
    });

    private static string Normalize(string value)
    {
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(line => line.TrimEnd());
        return ExtraBlankLines.Replace(string.Join('\n', lines), "\n\n").Trim() + "\n";
    }

    private static void Blocks(XElement element, StringBuilder output, int depth)
    {
        Wire.Require(depth <= MaxDepth, "La página anida demasiados elementos.");
        var inline = new StringBuilder();
        void Flush()
        {
            var text = Collapse(inline.ToString());
            if (text.Length > 0) Paragraph(output, text);
            inline.Clear();
        }
        foreach (var node in element.Nodes())
        {
            if (node is XText text) { inline.Append(text.Value); continue; }
            if (node is not XElement child) continue;
            if (IsBlock(child)) { Flush(); Block(child, output, depth + 1); }
            else Inline(child, inline, depth + 1);
        }
        Flush();
    }

    private static bool IsBlock(XElement element)
    {
        var name = element.Name;
        if (name.Namespace == Ac)
            return name.LocalName is "structured-macro" or "macro" or "task-list" or "layout" or "layout-section"
                or "layout-cell" or "rich-text-body";
        return name.LocalName is "p" or "div" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "ul" or "ol"
            or "table" or "pre" or "blockquote" or "hr" or "section" or "article";
    }

    private static void Block(XElement element, StringBuilder output, int depth)
    {
        var name = element.Name;
        if (name.Namespace == Ac)
        {
            switch (name.LocalName)
            {
                case "structured-macro":
                case "macro":
                    Macro(element, output, depth);
                    return;
                case "task-list":
                    foreach (var task in element.Elements(Ac + "task"))
                    {
                        var done = string.Equals((string?)task.Element(Ac + "task-status"), "complete", StringComparison.OrdinalIgnoreCase);
                        var body = new StringBuilder();
                        var taskBody = task.Element(Ac + "task-body");
                        if (taskBody is not null) InlineChildren(taskBody, body, depth + 1);
                        output.Append(done ? "- [x] " : "- [ ] ").Append(Collapse(body.ToString())).Append('\n');
                    }
                    output.Append('\n');
                    return;
                default:
                    Blocks(element, output, depth);
                    return;
            }
        }
        switch (name.LocalName)
        {
            case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                var heading = new StringBuilder();
                InlineChildren(element, heading, depth);
                var title = Collapse(heading.ToString());
                if (title.Length > 0) output.Append("\n\n").Append('#', name.LocalName[1] - '0').Append(' ').Append(title).Append("\n\n");
                return;
            case "ul": case "ol":
                List(element, output, depth, 0);
                output.Append('\n');
                return;
            case "table":
                Table(element, output, depth);
                return;
            case "pre":
                Fence(output, element.Value, null);
                return;
            case "blockquote":
                var quoted = new StringBuilder();
                Blocks(element, quoted, depth);
                Quote(output, quoted.ToString());
                return;
            case "hr":
                output.Append("\n\n---\n\n");
                return;
            default:
                Blocks(element, output, depth);
                return;
        }
    }

    private static void Macro(XElement macro, StringBuilder output, int depth)
    {
        var name = (string?)macro.Attribute(Ac + "name") ?? "";
        if (SilentMacros.Contains(name)) return;
        string? Parameter(string key) => macro.Elements(Ac + "parameter")
            .FirstOrDefault(p => string.Equals((string?)p.Attribute(Ac + "name"), key, StringComparison.OrdinalIgnoreCase))?.Value;
        var plain = macro.Element(Ac + "plain-text-body");
        var rich = macro.Element(Ac + "rich-text-body");
        if (name is "code" or "noformat")
        {
            Fence(output, plain?.Value ?? rich?.Value ?? "", name == "code" ? Parameter("language") : null);
            return;
        }
        var body = new StringBuilder();
        if (rich is not null) Blocks(rich, body, depth + 1);
        else if (plain is not null) body.Append(plain.Value);
        if (PanelLabels.TryGetValue(name, out var label))
        {
            var heading = Parameter("title");
            Quote(output, "**" + (string.IsNullOrWhiteSpace(heading) ? label : label + ": " + Collapse(heading)) + "**\n\n" + body);
            return;
        }
        if (name == "expand")
        {
            var heading = Parameter("title");
            if (!string.IsNullOrWhiteSpace(heading)) Paragraph(output, "**" + Collapse(heading) + "**");
        }
        output.Append("\n\n").Append(body).Append("\n\n");
    }

    private static void List(XElement list, StringBuilder output, int depth, int level)
    {
        Wire.Require(level <= 16, "La página anida demasiadas listas.");
        var ordered = list.Name.LocalName == "ol";
        var number = 1;
        foreach (var item in list.Elements().Where(e => e.Name.LocalName == "li"))
        {
            var text = new StringBuilder();
            var nested = new List<XElement>();
            foreach (var node in item.Nodes())
            {
                if (node is XText t) text.Append(t.Value);
                else if (node is XElement e && e.Name.Namespace == XNamespace.None && e.Name.LocalName is "ul" or "ol") nested.Add(e);
                else if (node is XElement p && p.Name.Namespace == XNamespace.None && p.Name.LocalName is "p" or "div")
                {
                    InlineChildren(p, text, depth + 1);
                    text.Append(' ');
                }
                else if (node is XElement other) Inline(other, text, depth + 1);
            }
            output.Append(new string(' ', level * 2)).Append(ordered ? number++ + ". " : "- ").Append(Collapse(text.ToString())).Append('\n');
            foreach (var child in nested) List(child, output, depth + 1, level + 1);
        }
    }

    private static void Table(XElement table, StringBuilder output, int depth)
    {
        var rows = table.Descendants().Where(e => e.Name.LocalName == "tr").ToList();
        if (rows.Count == 0) return;
        var cells = rows.Select(row => row.Elements().Where(c => c.Name.LocalName is "td" or "th").Select(cell =>
        {
            var text = new StringBuilder();
            InlineChildren(cell, text, depth + 1);
            return Collapse(text.ToString()).Replace("|", "\\|");
        }).ToList()).Where(row => row.Count > 0).ToList();
        if (cells.Count == 0) return;
        var width = cells.Max(row => row.Count);
        output.Append("\n\n");
        for (var i = 0; i < cells.Count; i++)
        {
            var row = cells[i].Concat(Enumerable.Repeat("", width - cells[i].Count));
            output.Append("| ").Append(string.Join(" | ", row)).Append(" |\n");
            if (i == 0) output.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", width))).Append('\n');
        }
        output.Append('\n');
    }

    private static void InlineChildren(XElement element, StringBuilder output, int depth)
    {
        foreach (var node in element.Nodes())
        {
            if (node is XText text) output.Append(text.Value);
            else if (node is XElement child) Inline(child, output, depth + 1);
        }
    }

    private static void Inline(XElement element, StringBuilder output, int depth)
    {
        Wire.Require(depth <= MaxDepth, "La página anida demasiados elementos.");
        var name = element.Name;
        if (name.Namespace == Ac)
        {
            switch (name.LocalName)
            {
                case "link":
                    var linkBody = element.Element(Ac + "link-body") ?? element.Element(Ac + "plain-text-link-body");
                    var target = linkBody is not null ? Collapse(linkBody.Value)
                        : (string?)element.Element(Ri + "page")?.Attribute(Ri + "content-title")
                        ?? (string?)element.Element(Ri + "attachment")?.Attribute(Ri + "filename")
                        ?? (element.Element(Ri + "user") is not null ? "@usuario" : null)
                        ?? (string?)element.Element(Ri + "space")?.Attribute(Ri + "space-key") ?? "";
                    output.Append(target);
                    return;
                case "image":
                    var file = (string?)element.Element(Ri + "attachment")?.Attribute(Ri + "filename");
                    var alt = (string?)element.Attribute(Ac + "alt");
                    output.Append("[imagen").Append(string.IsNullOrWhiteSpace(alt ?? file) ? "" : ": " + Collapse(alt ?? file!)).Append(']');
                    return;
                case "emoticon": case "placeholder": case "parameter":
                    return;
                case "structured-macro": case "macro":
                    var macro = new StringBuilder();
                    Macro(element, macro, depth);
                    output.Append(' ').Append(Collapse(macro.ToString())).Append(' ');
                    return;
                default:
                    InlineChildren(element, output, depth);
                    return;
            }
        }
        if (name.Namespace == Ri) return;
        switch (name.LocalName)
        {
            case "br":
                output.Append(LineBreak);
                return;
            case "strong": case "b":
                Wrap(element, output, depth, "**");
                return;
            case "em": case "i":
                Wrap(element, output, depth, "*");
                return;
            case "s": case "del":
                Wrap(element, output, depth, "~~");
                return;
            case "code":
                var code = Collapse(element.Value);
                if (code.Length > 0) output.Append('`').Append(code.Replace("`", "'")).Append('`');
                return;
            case "a":
                var label = new StringBuilder();
                InlineChildren(element, label, depth);
                var text = Collapse(label.ToString());
                var href = (string?)element.Attribute("href");
                output.Append(href is not null && Uri.TryCreate(href, UriKind.Absolute, out var uri)
                    && uri.Scheme is "https" or "http" or "mailto" && text.Length > 0
                    ? "[" + text.Replace("]", "\\]") + "](" + uri.AbsoluteUri.Replace(")", "%29") + ")" : text);
                return;
            case "time":
                output.Append((string?)element.Attribute("datetime") ?? element.Value);
                return;
            default:
                InlineChildren(element, output, depth);
                return;
        }
    }

    private static void Wrap(XElement element, StringBuilder output, int depth, string marker)
    {
        var inner = new StringBuilder();
        InlineChildren(element, inner, depth);
        var text = Collapse(inner.ToString());
        if (text.Length > 0) output.Append(marker).Append(text).Append(marker);
    }

    private static void Paragraph(StringBuilder output, string text)
    {
        if (text.Length > 0) output.Append("\n\n").Append(text).Append("\n\n");
    }

    private static void Quote(StringBuilder output, string text)
    {
        var lines = Normalize(text).TrimEnd('\n').Split('\n');
        output.Append("\n\n");
        foreach (var line in lines) output.Append(line.Length == 0 ? ">" : "> " + line).Append('\n');
        output.Append('\n');
    }

    private static void Fence(StringBuilder output, string code, string? language)
    {
        var body = code.Replace("\r\n", "\n").Trim('\n');
        var fence = body.Contains("```", StringComparison.Ordinal) ? "~~~~" : "```";
        var lang = language is { Length: > 0 and <= 32 } && language.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '+' or '#')
            ? language : "";
        output.Append("\n\n").Append(fence).Append(lang).Append('\n').Append(body).Append('\n').Append(fence).Append("\n\n");
    }

    private static string Collapse(string value)
    {
        var builder = new StringBuilder(value.Length);
        var space = false;
        // Source newlines are HTML whitespace; only <br> (LineBreak) produces a line break.
        foreach (var c in value)
        {
            if (c == LineBreak) { builder.Append('\n'); space = false; continue; }
            if (char.IsWhiteSpace(c) || c == ' ') { space = true; continue; }
            if (space && builder.Length > 0 && builder[^1] != '\n') builder.Append(' ');
            space = false;
            builder.Append(c);
        }
        return builder.ToString().Trim();
    }
}
