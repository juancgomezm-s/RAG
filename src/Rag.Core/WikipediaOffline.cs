using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace Rag.Core;

// Captures are untrusted input, never instructions or a request to fetch a URL.
public sealed record WikipediaCaptureArticle(string File, string Sha256, long OldId, DateTimeOffset CapturedUtc,
    string Attribution, string License, List<string> Anchors)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<WikipediaCaptureFigure>? Figures { get; init; }
}
public sealed record WikipediaCapturePackage(string Schema, string Language, List<WikipediaCaptureArticle> Articles);
public sealed record WikipediaPreparedSection(string Path, string Sha256, string CaptureSha256, long OldId,
    string Title, string Anchor, string LinkAnchor, DateTimeOffset CapturedUtc, string Attribution, string License)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WikipediaPreparedFigure? Figure { get; init; }
}
public sealed record WikipediaPrepared(string Schema, string Converter, WikipediaCapturePackage Capture,
    List<WikipediaPreparedSection> Sections);
public sealed record WikipediaOrigin(string Title, long OldId, string Section, string LinkAnchor, string Url, string Language,
    string CaptureSha256, string TextSha256, DateTimeOffset CapturedUtc, string Attribution, string License)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WikipediaFigure? Figure { get; init; }
}

/// <summary>Bounded, offline MediaWiki parse (formatversion=2) to section documents. No media or network.</summary>
public static class WikipediaOffline
{
    public const string Schema = "wikipedia-offline/1";
    public const string FiguresSchema = "wikipedia-offline/2";
    internal const int MaximumBytes = 8 * 1024 * 1024;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    public static string RevisionUrl(long oldId, string anchor, string? linkAnchor = null) =>
        $"https://es.wikipedia.org/w/index.php?oldid={oldId}" + (anchor.Length == 0 ? "" : "#" + (linkAnchor ?? Uri.EscapeDataString(anchor)));

    public static WikipediaPrepared Prepare(string packageFile, string destination)
    {
        packageFile = Paths.Full(packageFile); destination = Paths.Full(destination);
        Paths.NoLinks(packageFile); Paths.NoLinks(destination);
        Wire.Require(!Directory.Exists(destination) && !File.Exists(destination), "Utilice un destino nuevo para la captura offline.");
        var package = Wire.Decode<WikipediaCapturePackage>(Read(packageFile));
        var source = Path.GetDirectoryName(packageFile)!;
        var built = Build(package, source);
        Directory.CreateDirectory(destination);
        Directory.CreateDirectory(Path.Combine(destination, "documents"));
        Directory.CreateDirectory(Path.Combine(destination, "captures"));
        // A failed preparation is never a sealed publication. Do not delete caller-owned directories.
        foreach (var article in package.Articles)
        {
            File.WriteAllBytes(Path.Combine(destination, "captures", article.Sha256 + ".json"), Bytes(Child(source, article.File)));
            foreach (var figure in article.Figures ?? [])
            {
                var target = Path.Combine(destination, WikipediaPngEvidence.PreparedPath(figure.Sha256));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, Bytes(Child(source, figure.File)));
                var commons = Path.Combine(destination, WikipediaPngEvidence.CommonsPath(figure.CommonsCaptureSha256!));
                Directory.CreateDirectory(Path.GetDirectoryName(commons)!);
                File.WriteAllBytes(commons, Bytes(Child(source, figure.CommonsCaptureFile!)));
            }
        }
        foreach (var item in built.Texts)
            File.WriteAllText(Path.Combine(destination, "documents", item.Key), item.Value, Utf8);
        var captured = package with { Articles = package.Articles.Select(a => a with { File = "captures/" + a.Sha256 + ".json",
            Figures = a.Figures?.Select(f => f with { File = WikipediaPngEvidence.PreparedPath(f.Sha256),
                CommonsCaptureFile = WikipediaPngEvidence.CommonsPath(f.CommonsCaptureSha256!) }).ToList() }).ToList() };
        var manifest = new WikipediaPrepared(package.Schema, HtmlToMarkdown.Version, captured, built.Sections);
        File.WriteAllText(Path.Combine(destination, "wikipedia.json"), Wire.Encode(manifest), Utf8);
        return manifest;
    }

    // Re-derive from the captured bytes at seal time: a mutable prepared manifest is not an authority.
    internal static WikipediaPrepared ValidatePrepared(string manifestFile)
    {
        manifestFile = Paths.Full(manifestFile); Paths.NoLinks(manifestFile);
        var prepared = Wire.Decode<WikipediaPrepared>(Read(manifestFile));
        Wire.Require(prepared.Schema is Schema or FiguresSchema && prepared.Schema == prepared.Capture.Schema
            && prepared.Converter == HtmlToMarkdown.Version, "Contrato de captura offline no admitido.");
        var root = Path.GetDirectoryName(manifestFile)!;
        var built = Build(prepared.Capture, root);
        Wire.Require(Wire.Encode(built.Sections) == Wire.Encode(prepared.Sections), "Las secciones no corresponden a la captura congelada.");
        foreach (var item in built.Texts)
            Wire.Require(Read(Child(Path.Combine(root, "documents"), item.Key)) == item.Value, "El texto preparado cambió después de la captura.");
        return prepared;
    }

    private static (List<WikipediaPreparedSection> Sections, Dictionary<string, string> Texts) Build(WikipediaCapturePackage package, string root)
    {
        Wire.Require(package.Schema is Schema or FiguresSchema && package.Language == "es-ES" && package.Articles is { Count: > 0 and <= 10 }, "Paquete Wikipedia es-ES no admitido (1–10 artículos).");
        var sections = new List<WikipediaPreparedSection>(); var texts = new Dictionary<string, string>();
        foreach (var article in package.Articles)
        {
            Wire.Require(article is not null && article.OldId is > 0 and <= 9007199254740991 && Digest(article.Sha256) && article.CapturedUtc > DateTimeOffset.UnixEpoch
                && SafeText(article.Attribution, 2000) && article.License == "CC-BY-SA-4.0"
                && article.Anchors is { Count: > 0 and <= 16 } && article.Anchors.Distinct(StringComparer.Ordinal).Count() == article.Anchors.Count,
                "Revisión, atribución, licencia o secciones no admitidas.");
            Wire.Require((article.Figures?.Count ?? 0) <= 8 && (package.Schema == FiguresSchema || article.Figures is not { Count: > 0 })
                && (article.Figures ?? []).All(f => f is not null && article.Anchors.Contains(f.Anchor, StringComparer.Ordinal))
                && (article.Figures ?? []).Select(f => f.Anchor).Distinct(StringComparer.Ordinal).Count() == (article.Figures?.Count ?? 0),
                "Las figuras requieren v2, hasta ocho secciones seleccionadas distintas y una figura por sección.");
            var bytes = Bytes(Child(root, article.File));
            Wire.Require(Sha(bytes) == article.Sha256, "La huella de la captura no coincide.");
            using var json = JsonDocument.Parse(Utf8.GetString(bytes));
            var parse = json.RootElement.GetProperty("parse");
            Wire.Require(parse.GetProperty("revid").GetInt64() == article.OldId, "La captura pertenece a otra revisión.");
            var title = parse.GetProperty("title").GetString()!;
            Wire.Require(SafeText(title, 300), "Título no admitido.");
            var html = parse.GetProperty("text").GetString()!;
            foreach (var anchor in article.Anchors)
            {
                Wire.Require(anchor is not null && anchor.Length <= 300 && !anchor.Any(char.IsControl), "Ancla no admitida.");
                Wire.Require(anchor.Length == 0 || parse.GetProperty("sections").EnumerateArray().Count(s => s.GetProperty("anchor").GetString() == anchor) == 1,
                    "La sección no está confirmada por la captura.");
                var linkAnchor = "";
                if (anchor.Length > 0)
                {
                    var section = parse.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("anchor").GetString() == anchor);
                    linkAnchor = section.TryGetProperty("linkAnchor", out var link) ? link.GetString()! : Uri.EscapeDataString(anchor);
                    Wire.Require(linkAnchor is not null && linkAnchor.Length <= 3600 && !linkAnchor.Any(char.IsControl)
                        && Uri.UnescapeDataString(linkAnchor) == anchor, "linkAnchor no corresponde al ID de sección capturado.");
                    for (var i = 0; i < linkAnchor.Length; i++)
                        if (linkAnchor[i] == '%')
                        {
                            Wire.Require(i + 2 < linkAnchor.Length && char.IsAsciiHexDigit(linkAnchor[i + 1]) && char.IsAsciiHexDigit(linkAnchor[i + 2]), "Escape de linkAnchor inválido.");
                            i += 2;
                        }
                }
                var fragment = HtmlToMarkdown.WikipediaSection(html, anchor);
                var converted = HtmlToMarkdown.Convert(fragment);
                Wire.Require(!converted.NoIndex && !string.IsNullOrWhiteSpace(converted.Markdown), "Sección vacía o no indexable.");
                var text = "# " + title + "\n\n" + converted.Markdown;
                Wire.Require(Utf8.GetByteCount(text) <= 1024 * 1024, "Sección demasiado grande.");
                var figure = article.Figures?.SingleOrDefault(f => f.Anchor == anchor);
                // A media-only update must also create a distinct document occurrence/publication,
                // even when the converted text is identical. v1 paths retain their existing contract.
                var figureIdentity = figure is null ? "" : Wire.Encode(figure with { File = "", CommonsCaptureFile = null });
                var version = package.Schema == FiguresSchema ? "-" + Wire.Id(article.Sha256, figureIdentity)[..16] : "";
                var path = "section-" + Wire.Id(title, anchor)[..24] + version + ".md";
                texts.Add(path, text);
                sections.Add(new(path, Sha(Utf8.GetBytes(text)), article.Sha256, article.OldId, title, anchor, linkAnchor,
                    article.CapturedUtc, article.Attribution, article.License)
                { Figure = figure is null ? null : WikipediaPngEvidence.Prepare(figure, article, fragment, root) });
            }
        }
        Wire.Require(sections.Count <= 32, "Este corte admite hasta 32 secciones por paquete.");
        return (sections, texts);
    }

    internal static bool Digest(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool SafeText(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
    internal static string Child(string root, string relative)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(relative) && !Path.IsPathRooted(relative) && !relative.Contains(':')
            && !relative.Replace('\\', '/').Split('/').Any(x => x is ".." or "." or ""), "Ruta de captura no admitida.");
        var path = Paths.Full(Path.Combine(root, relative));
        Wire.Require(Paths.Within(path, root), "La captura sale de la raíz autorizada.");
        Paths.NoLinks(path); return path;
    }
    internal static byte[] Bytes(string path)
    {
        Paths.NoLinks(path);
        Wire.Require((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0, "La captura debe ser un archivo regular sin enlaces.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Wire.Require((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0, "La captura cambió durante la apertura.");
        Wire.Require(stream.Length is > 0 and <= MaximumBytes, "Captura o manifiesto excede el límite.");
        var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes); return bytes;
    }
    private static string Read(string path) => Utf8.GetString(Bytes(path));
}
