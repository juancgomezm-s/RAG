using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Rag.Core;

public sealed record WikipediaCaptureSelection(long OldId, List<string> Anchors, WikipediaThumbnailSelection? Thumbnail = null);
public sealed record WikipediaThumbnailSelection(string Anchor, string CommonsFile, int Width);
public sealed record WikipediaCaptureRequest(string Schema, List<WikipediaCaptureSelection> Articles);
public sealed record WikipediaCapturedFile(string File, string Sha256, long Bytes, string? Url);
public sealed record WikipediaCapturedRevision(long OldId, string Url, string Sha256, string Json);
public sealed record WikipediaCaptureResult(string Directory, int Articles, int Sections, int Figures, long Bytes,
    List<WikipediaCapturedFile> Files, List<WikipediaCapturedRevision> RevisionChecks);

/// <summary>Explicit, small public captures. This client is never used during retrieval.</summary>
public static class WikipediaCapture
{
    public const string Schema = "wikipedia-capture/1";
    private const int MaximumPackageBytes = 24 * 1024 * 1024;
    private const string Agent = "RAG-WikipediaCapture/1.0 (+https://github.com/juancgomezm-s/RAG)";

    public static async Task<WikipediaCaptureResult> CaptureAsync(WikipediaCaptureRequest request, string destination, CancellationToken token = default)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
            UseDefaultCredentials = false, Credentials = null, MaxResponseHeadersLength = 32,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return await CaptureAsync(request, destination, client, Task.Delay, token);
    }

    // Injectable transport/delay only for deterministic tests; public callers cannot configure hosts or credentials.
    internal static async Task<WikipediaCaptureResult> CaptureAsync(WikipediaCaptureRequest request, string destination,
        HttpClient client, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken token)
    {
        Validate(request);
        destination = Paths.Full(destination); Paths.NoLinks(destination);
        Wire.Require(!Directory.Exists(destination) && !File.Exists(destination), "La captura requiere una carpeta de destino nueva.");
        var parent = Path.GetDirectoryName(destination)!;
        Wire.Require(Directory.Exists(parent), "Crea primero la carpeta contenedora del destino.");
        var temporary = Path.Combine(parent, ".wikipedia-capture-" + Guid.NewGuid().ToString("N"));
        var packet = Path.Combine(temporary, "packet"); Directory.CreateDirectory(packet);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var ct = deadline.Token; var files = new List<WikipediaCapturedFile>(); var articles = new List<WikipediaCaptureArticle>();
        var revisions = new List<WikipediaCapturedRevision>();
        long total = 0;
        void Save(string name, byte[] bytes, string? url)
        {
            Wire.Require(total + bytes.Length <= MaximumPackageBytes, "La captura supera el presupuesto de 24 MiB.");
            File.WriteAllBytes(WikipediaOffline.Child(packet, name), bytes); total += bytes.Length;
            files.Add(new(name, WikipediaOffline.Sha(bytes), bytes.LongLength, url));
        }
        try
        {
            for (var index = 0; index < request.Articles.Count; index++)
            {
                var selected = request.Articles[index]; var number = index + 1;
                var uri = Api("es.wikipedia.org", "action=parse&oldid=" + selected.OldId.ToString(CultureInfo.InvariantCulture)
                    + "&prop=text%7Csections%7Crevid&disableeditsection=1");
                var capturedUtc = DateTimeOffset.UtcNow;
                var raw = await Fetch(client, uri, 8 * 1024 * 1024, "application/json", delay, ct);
                using var json = Parse(raw); var parse = json.RootElement.GetProperty("parse");
                Wire.Require(parse.GetProperty("revid").GetInt64() == selected.OldId, "La captura pertenece a otra revisión.");
                // parse does not return namespace. Verify the selected revision independently, not by guessing from its title.
                var revisionUri = Api("es.wikipedia.org", "action=query&prop=revisions&rvprop=ids&revids=" + selected.OldId.ToString(CultureInfo.InvariantCulture));
                var revisionBytes = await Fetch(client, revisionUri, 32768, "application/json", delay, ct);
                using var revisionJson = Parse(revisionBytes);
                var pageInfo = revisionJson.RootElement.GetProperty("query").GetProperty("pages").EnumerateArray().Single();
                Wire.Require(pageInfo.GetProperty("ns").GetInt32() == 0 && pageInfo.GetProperty("title").GetString() == parse.GetProperty("title").GetString()
                    && pageInfo.GetProperty("pageid").GetInt64() == parse.GetProperty("pageid").GetInt64()
                    && pageInfo.GetProperty("revisions").EnumerateArray().Single().GetProperty("revid").GetInt64() == selected.OldId,
                    "La revisión no corresponde al artículo público capturado.");
                revisions.Add(new(selected.OldId, revisionUri.AbsoluteUri, WikipediaOffline.Sha(revisionBytes), WikipediaOffline.Utf8.GetString(revisionBytes)));
                var name = $"article-{number}.json"; Save(name, raw, uri.AbsoluteUri);
                var article = new WikipediaCaptureArticle(name, WikipediaOffline.Sha(raw), selected.OldId, capturedUtc,
                    "Colaboradores de Wikipedia en español; historial de la revisión enlazada", "CC-BY-SA-4.0", selected.Anchors);
                if (selected.Thumbnail is { } thumbnail)
                {
                    // First prove that this exact raster variant occurs in the selected section, before fetching Commons/media.
                    var fragment = HtmlToMarkdown.WikipediaSection(parse.GetProperty("text").GetString()!, thumbnail.Anchor);
                    var reference = HtmlToMarkdown.WikipediaImageReference(fragment, thumbnail.CommonsFile, "thumbnail", thumbnail.Width);
                    var commons = Api("commons.wikimedia.org", "action=query&prop=imageinfo&iiprop=url%7Csize%7Csha1%7Ctimestamp%7Cextmetadata"
                        + "&iiurlwidth=" + thumbnail.Width.ToString(CultureInfo.InvariantCulture) + "&titles=" + Uri.EscapeDataString("File:" + thumbnail.CommonsFile));
                    var metadata = await Fetch(client, commons, 8 * 1024 * 1024, "application/json", delay, ct);
                    using var captured = Parse(metadata);
                    var page = captured.RootElement.GetProperty("query").GetProperty("pages").EnumerateArray().Single();
                    Wire.Require(page.GetProperty("title").GetString()?.Replace('_', ' ') == "File:" + thumbnail.CommonsFile.Replace('_', ' '), "Commons devolvió otro archivo.");
                    var info = page.GetProperty("imageinfo").EnumerateArray().Single();
                    // imageinfo may append tracking parameters. Preserve its raw capture, but fetch only
                    // the exact resource path already verified in the article (same policy as the shared validator).
                    var capturedMedia = new Uri(info.GetProperty("thumburl").GetString()!, UriKind.Absolute);
                    var media = new Uri(capturedMedia.GetLeftPart(UriPartial.Path), UriKind.Absolute);
                    Wire.Require(MediaUrl(media) && media.AbsoluteUri == reference.Url
                        && info.GetProperty("thumbwidth").GetInt32() == thumbnail.Width, "Commons no confirma la variante de esta sección.");
                    var ext = info.GetProperty("extmetadata");
                    var author = HtmlToMarkdown.CapturedCredit(ext.GetProperty("Artist").GetProperty("value").GetString()!);
                    var license = HtmlToMarkdown.CapturedCredit(ext.GetProperty("LicenseShortName").GetProperty("value").GetString()!);
                    license = license == "Public domain" ? license : license.Replace(' ', '-');
                    Wire.Require(license is "Public domain" or "CC0-1.0" or "CC-BY-4.0" or "CC-BY-SA-4.0", "La licencia de la miniatura no está admitida; no se descargó el medio.");
                    var png = await Fetch(client, media, 1048576, "image/png", delay, ct);
                    var size = WikipediaPngEvidence.Validate(png, WikipediaOffline.Sha(png));
                    Wire.Require(size.Width == thumbnail.Width && size.Height == info.GetProperty("thumbheight").GetInt32(), "Dimensiones de miniatura distintas de Commons.");
                    var imageName = $"figure-{number}.png"; var commonsName = $"commons-{number}.json";
                    Save(commonsName, metadata, commons.AbsoluteUri); Save(imageName, png, media.AbsoluteUri);
                    article = article with { Figures = [new(thumbnail.Anchor, imageName, WikipediaOffline.Sha(png), thumbnail.CommonsFile,
                        author, license, "thumbnail", OriginalSha1: info.TryGetProperty("sha1", out var sha) ? sha.GetString() : null,
                        OriginalTimestamp: info.TryGetProperty("timestamp", out var stamp) ? stamp.GetDateTimeOffset() : null,
                        CommonsCaptureFile: commonsName, CommonsCaptureSha256: WikipediaOffline.Sha(metadata))] };
                }
                articles.Add(article);
            }
            var package = new WikipediaCapturePackage(articles.Any(a => a.Figures is { Count: > 0 }) ? WikipediaOffline.FiguresSchema : WikipediaOffline.Schema, "es-ES", articles);
            Save("package.json", WikipediaOffline.Utf8.GetBytes(Wire.Encode(package)), null);
            // Reuse the same validation as CLI prepare, Web preview and publication, without extras in the delivered folder.
            var validated = WikipediaOffline.Prepare(Path.Combine(packet, "package.json"), Path.Combine(temporary, "validated"));
            ct.ThrowIfCancellationRequested(); Paths.NoLinks(destination);
            Directory.Move(packet, destination); // same-volume rename, no overwrite; incomplete work never becomes an admissible package
            return new(destination, articles.Count, validated.Sections.Count, validated.Sections.Count(s => s.Figure is not null), total, files, revisions);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("La captura agotó su plazo de tres minutos; no se entregó un paquete parcial."); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException)
        { throw new InvalidOperationException("Wikimedia devolvió una respuesta incompatible; no se entregó un paquete parcial.", ex); }
        finally
        {
            Wire.Require(Paths.Within(temporary, parent) && Path.GetFileName(temporary).StartsWith(".wikipedia-capture-", StringComparison.Ordinal), "Preparación fuera del destino privado.");
            Paths.NoLinks(temporary);
            foreach (var entry in Directory.EnumerateFileSystemEntries(temporary, "*", SearchOption.AllDirectories))
                Wire.Require((File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0, "Preparación con enlace; se requiere revisión local.");
            Directory.Delete(temporary, recursive: true);
        }
    }

    private static void Validate(WikipediaCaptureRequest request)
    {
        Wire.Require(request.Schema == Schema && request.Articles is { Count: > 0 and <= 8 }
            && request.Articles.All(a => a is not null) && request.Articles.Select(a => a.OldId).Distinct().Count() == request.Articles.Count,
            "Selecciona de una a ocho revisiones explícitas distintas.");
        foreach (var a in request.Articles)
        {
            Wire.Require(a.OldId is > 0 and <= 9007199254740991 && a.Anchors is { Count: > 0 and <= 8 }
                && a.Anchors.All(x => x is not null && x.Length <= 300 && !x.Any(char.IsControl))
                && a.Anchors.Distinct(StringComparer.Ordinal).Count() == a.Anchors.Count, "Revisión o anclas no admitidas.");
            if (a.Thumbnail is { } f) Wire.Require(a.Anchors.Contains(f.Anchor, StringComparer.Ordinal) && f.Width is >= 128 and <= 1200
                && !string.IsNullOrWhiteSpace(f.CommonsFile) && f.CommonsFile.Length <= 240 && f.CommonsFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && !f.CommonsFile.Any(c => char.IsControl(c) || "/\\:#?[]".Contains(c)), "Selecciona una miniatura PNG de Commons y su sección exacta.");
        }
        Wire.Require(request.Articles.Sum(a => a.Anchors.Count) <= 8, "Este comando produce hasta ocho secciones, compatibles con Documentos.");
    }
    private static Uri Api(string host, string query) => new("https://" + host + "/w/api.php?format=json&formatversion=2&maxlag=5&" + query);
    private static bool MediaUrl(Uri u) => u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
        && u.Host == "thumb.wikimedia.org" && u.AbsolutePath.StartsWith("/wikipedia/commons/thumb/", StringComparison.Ordinal)
        && u.Query.Length == 0 && u.Fragment.Length == 0;
    private static JsonDocument Parse(byte[] raw) => JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 32 });

    private static async Task<byte[]> Fetch(HttpClient client, Uri uri, int maximum, string mime,
        Func<TimeSpan, CancellationToken, Task> delay, CancellationToken token)
    {
        Wire.Require(MediaUrl(uri) || uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
            && uri.Host is "es.wikipedia.org" or "commons.wikimedia.org" && uri.AbsolutePath == "/w/api.php", "Destino de captura no admitido.");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await delay(TimeSpan.FromMilliseconds(attempt == 0 ? 250 : 1000 * attempt), token);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd(Agent); request.Headers.Accept.ParseAdd(mime);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                async Task RespectRetryAfter()
                {
                    var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow);
                    Wire.Require(retry is null || retry <= TimeSpan.FromSeconds(5), "Wikimedia solicita una espera mayor; vuelve a intentar la captura más tarde. No se entregó un paquete parcial.");
                    if (retry > TimeSpan.Zero) await delay(retry.Value, token);
                }
                if ((response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable || (int)response.StatusCode >= 500) && attempt < 2)
                {
                    await RespectRetryAfter();
                    continue;
                }
                Wire.Require(response.IsSuccessStatusCode && response.RequestMessage?.RequestUri == uri, "Captura rechazada por HTTP o redirección; no se siguió otro destino.");
                Wire.Require(response.Content.Headers.ContentType?.MediaType == mime && response.Content.Headers.ContentLength is null or > 0
                    && (response.Content.Headers.ContentLength ?? 0) <= maximum, "Tipo o tamaño de respuesta no admitido.");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token); using var memory = new MemoryStream();
                var buffer = new byte[16384]; int count;
                while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                { Wire.Require(memory.Length + count <= maximum, "Respuesta sobre el límite de captura."); await memory.WriteAsync(buffer.AsMemory(0, count), timeout.Token); }
                var bytes = memory.ToArray(); Wire.Require(bytes.Length > 0, "Respuesta vacía.");
                if (mime == "application/json")
                {
                    using var json = Parse(bytes);
                    if (json.RootElement.TryGetProperty("error", out var error))
                    { if (error.TryGetProperty("code", out var code) && code.GetString() == "maxlag" && attempt < 2) { await RespectRetryAfter(); continue; }
                        throw new InvalidOperationException("La API no pudo capturar la revisión o archivo solicitado."); }
                }
                return bytes;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !token.IsCancellationRequested)
            { if (attempt == 2) throw new InvalidOperationException("Wikimedia no respondió tras tres intentos acotados; no se entregó un paquete parcial.", ex); }
        }
        throw new InvalidOperationException("Captura sin respuesta confirmada.");
    }
}
