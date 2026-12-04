using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

namespace Rag.Core;

public sealed record WikipediaCaptureFigure(string Anchor, string File, string Sha256, string CommonsFile,
    string Author, string License, string Variant, long? CommonsDescriptionOldId = null,
    string? OriginalSha1 = null, DateTimeOffset? OriginalTimestamp = null,
    string? CommonsCaptureFile = null, string? CommonsCaptureSha256 = null);
public sealed record WikipediaFigure(string Id, string Sha256, string CommonsFile, string CommonsUrl, string Author,
    string License, string Variant, int Width, int Height, string CapturedImageUrl, string Caption,
    long? CommonsDescriptionOldId, string? OriginalSha1, DateTimeOffset? OriginalTimestamp,
    string CommonsCaptureSha256, string? Credit);
public sealed record WikipediaPreparedFigure(string File, WikipediaFigure Metadata);

internal static class WikipediaPngEvidence
{
    internal static string PreparedPath(string sha256) => "captures/images/" + sha256 + ".png";
    internal static string CommonsPath(string sha256) => "captures/commons/" + sha256 + ".json";
    internal static WikipediaPreparedFigure Prepare(WikipediaCaptureFigure input, WikipediaCaptureArticle article, string html, string root)
    {
        Wire.Require(WikipediaOffline.Digest(input.Sha256) && input.Variant is "original" or "thumbnail"
            && Text(input.CommonsFile, 240) && input.CommonsFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            && !input.CommonsFile.Any(c => "/\\:#?[]".Contains(c)) && Text(input.Author, 2000)
            && input.License is "Public domain" or "CC0-1.0" or "CC-BY-4.0" or "CC-BY-SA-4.0"
            && (input.CommonsDescriptionOldId is null or > 0)
            && (input.OriginalSha1 is null || input.OriginalSha1.Length == 40 && input.OriginalSha1.All(char.IsAsciiHexDigit))
            && (input.OriginalTimestamp is null || input.OriginalTimestamp > DateTimeOffset.UnixEpoch)
            && WikipediaOffline.Digest(input.CommonsCaptureSha256) && input.CommonsCaptureFile is not null,
            "Identidad, licencia, autor o variante de figura no admitidos.");
        var bytes = WikipediaOffline.Bytes(WikipediaOffline.Child(root, input.File));
        var size = Validate(bytes, input.Sha256);
        var reference = HtmlToMarkdown.WikipediaImageReference(html, input.CommonsFile, input.Variant, size.Width);
        var metadataBytes = WikipediaOffline.Bytes(WikipediaOffline.Child(root, input.CommonsCaptureFile));
        Wire.Require(WikipediaOffline.Sha(metadataBytes) == input.CommonsCaptureSha256, "La captura Commons cambió.");
        using var captured = JsonDocument.Parse(metadataBytes);
        var page = captured.RootElement.GetProperty("query").GetProperty("pages").EnumerateArray().Single();
        Wire.Require(page.GetProperty("title").GetString()?.Replace('_', ' ') == "File:" + input.CommonsFile.Replace('_', ' '), "La captura Commons pertenece a otro archivo.");
        var info = page.GetProperty("imageinfo").EnumerateArray().Single();
        var originalSha1 = info.TryGetProperty("sha1", out var sha1) ? sha1.GetString()?.ToLowerInvariant() : null;
        var timestamp = info.TryGetProperty("timestamp", out var time) ? time.GetDateTimeOffset() : (DateTimeOffset?)null;
        Wire.Require((originalSha1 is null || originalSha1.Length == 40 && originalSha1.All(char.IsAsciiHexDigit))
            && (input.OriginalSha1 is null || input.OriginalSha1.Equals(originalSha1, StringComparison.OrdinalIgnoreCase))
            && (input.OriginalTimestamp is null || input.OriginalTimestamp == timestamp), "Versión de medio distinta de la captura Commons.");
        var prefix = input.Variant == "thumbnail" ? "thumb" : "";
        Wire.Require(Uri.TryCreate(info.GetProperty(prefix == "" ? "url" : "thumburl").GetString(), UriKind.Absolute, out var capturedUrl)
            && capturedUrl.GetLeftPart(UriPartial.Path) == reference.Url
            && info.GetProperty(prefix + "width").GetInt32() == size.Width && info.GetProperty(prefix + "height").GetInt32() == size.Height,
            "La variante PNG no corresponde a la captura Commons y la sección.");
        var credit = info.GetProperty("extmetadata");
        var author = HtmlToMarkdown.CapturedCredit(credit.GetProperty("Artist").GetProperty("value").GetString()!);
        var licenseText = HtmlToMarkdown.CapturedCredit(credit.GetProperty("LicenseShortName").GetProperty("value").GetString()!);
        var license = licenseText == "Public domain" ? licenseText : licenseText.Replace(' ', '-');
        var creditText = credit.TryGetProperty("Credit", out var sourceCredit) ? HtmlToMarkdown.CapturedCredit(sourceCredit.GetProperty("value").GetString()!) : null;
        Wire.Require(author == input.Author && license == input.License && (creditText?.Length ?? 0) <= 2000, "Atribución o licencia no coincide con Commons capturado.");
        if (input.Variant == "original" && originalSha1 is not null)
            Wire.Require(Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(bytes)) == originalSha1, "SHA-1 del original distinto del proveedor.");
        var figure = new WikipediaFigure("", input.Sha256, input.CommonsFile,
            "https://commons.wikimedia.org/wiki/File:" + Uri.EscapeDataString(input.CommonsFile.Replace(' ', '_')),
            input.Author, input.License, input.Variant, size.Width, size.Height, reference.Url, reference.Caption,
            input.CommonsDescriptionOldId, originalSha1, timestamp, input.CommonsCaptureSha256!, creditText);
        // An occurrence is not identified by image hash alone, even when identical bytes are deduplicated.
        figure = figure with { Id = Wire.Id("wikipedia-png/1", article.OldId.ToString(System.Globalization.CultureInfo.InvariantCulture), article.Sha256, input.Anchor, Wire.Encode(figure)) };
        return new(PreparedPath(input.Sha256), figure);
    }

    // PNG only, bounded, non-interlaced RGB/RGBA8. Reuse the common hash/pixel budget,
    // then validate all chunks, CRC and exact inflated scanline length/filter values.
    internal static (int Width, int Height) Validate(byte[] bytes, string sha256)
    {
        Wire.Require(bytes.Length is >= 57 and <= 1048576, "PNG fuera del presupuesto de 1 MiB.");
        _ = VisualImageEvidence.PngBytes(Convert.ToBase64String(bytes), sha256);
        Wire.Require(bytes.Length >= 57, "PNG truncado.");
        var width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)));
        var height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4)));
        Wire.Require(bytes[24] == 8 && bytes[25] is 2 or 6 && bytes[26] == 0 && bytes[27] == 0 && bytes[28] == 0,
            "Este corte admite PNG RGB/RGBA de 8 bits sin entrelazado.");
        using var compressed = new MemoryStream();
        var position = 8; var header = false; var data = false; var endedData = false; var end = false;
        while (position < bytes.Length)
        {
            Wire.Require(bytes.Length - position >= 12, "Chunk PNG truncado.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position, 4));
            Wire.Require(length <= (uint)(bytes.Length - position - 12), "Longitud PNG inválida.");
            var count = (int)length;
            var type = System.Text.Encoding.ASCII.GetString(bytes, position + 4, 4);
            Wire.Require(Crc(bytes.AsSpan(position + 4, count + 4)) == BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + count + 8, 4)), "CRC PNG inválido.");
            Wire.Require(header || type == "IHDR", "Falta encabezado PNG.");
            if (data && type != "IDAT") endedData = true;
            switch (type)
            {
                case "IHDR": Wire.Require(!header && count == 13, "Encabezado PNG duplicado o inválido."); header = true; break;
                case "IDAT": Wire.Require(!endedData && !end, "Datos PNG no contiguos."); data = true; compressed.Write(bytes, position + 8, count); break;
                case "IEND": Wire.Require(data && count == 0 && position + 12 == bytes.Length, "Fin PNG inválido o bytes adicionales."); end = true; break;
                case "gAMA": Wire.Require(count == 4, "gAMA inválido."); break;
                case "cHRM": Wire.Require(count == 32, "cHRM inválido."); break;
                case "sRGB": Wire.Require(count == 1, "sRGB inválido."); break;
                case "bKGD": Wire.Require(count == 6, "bKGD inválido."); break;
                case "pHYs": Wire.Require(count == 9, "pHYs inválido."); break;
                case "tIME": Wire.Require(count == 7, "tIME inválido."); break;
                case "tEXt": Wire.Require(count is > 1 and <= 65536, "Texto PNG fuera de presupuesto."); break;
                default: throw new InvalidOperationException("Chunk PNG no admitido; no se sirve SVG, animación ni contenido añadido.");
            }
            position += count + 12;
        }
        Wire.Require(header && data && end, "PNG incompleto.");
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var row = new byte[checked(width * (bytes[25] == 2 ? 3 : 4))];
        for (var y = 0; y < height; y++)
        {
            var filter = zlib.ReadByte(); Wire.Require(filter is >= 0 and <= 4, "Filtro o fila PNG inválida.");
            zlib.ReadExactly(row);
        }
        Wire.Require(zlib.ReadByte() == -1, "Datos PNG descomprimidos fuera de presupuesto.");
        return (width, height);
    }
    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data) { crc ^= value; for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u); }
        return ~crc;
    }
    private static bool Text(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
}
