using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Rag.Core;

static class FigureFixture
{
    internal static WikipediaPrepared Prepare(string root, long revision = 101, byte red = 220, byte blue = 40, bool original = false)
    {
        Directory.CreateDirectory(root);
        var png = Png(red, 30, blue); File.WriteAllBytes(Path.Combine(root, "image.png"), png);
        var originalUrl = "https://upload.wikimedia.org/wikipedia/commons/a/ab/Fixture.png";
        var imageUrl = original ? originalUrl : "https://thumb.wikimedia.org/wikipedia/commons/thumb/a/ab/Fixture.png/128px-Fixture.png";
        var providerSha1 = original ? Convert.ToHexStringLower(SHA1.HashData(png)) : new string('a', 40);
        var metadata = Wire.Encode(new { query = new { pages = new[] { new { title = "File:Fixture.png", imageinfo = new[] { new {
            sha1 = providerSha1, timestamp = "2020-01-01T00:00:00Z", url = originalUrl, width = 128, height = 80, thumburl = imageUrl, thumbwidth = 128, thumbheight = 80,
            extmetadata = new Dictionary<string, object> { ["Artist"] = new { value = "Autor sintético del ensayo" }, ["LicenseShortName"] = new { value = "CC0-1.0" }, ["Credit"] = new { value = "Imagen ficticia propia" } }
        } } } } } });
        File.WriteAllText(Path.Combine(root, "commons.json"), metadata);
        var raw = Wire.Encode(new { parse = new { title = "Agua sintética", revid = revision,
            text = "<h2 id='Proceso_del_agua'>Proceso del agua</h2><p>La evaporación transforma el agua líquida en vapor en este ejemplo ficticio.</p><img src='" + imageUrl + "' alt='Diagrama sintético de evaporación'><h2 id='Otra_sección'>Otra sección</h2><p>Sin imagen disponible.</p>",
            sections = new[] { new { anchor = "Proceso_del_agua" }, new { anchor = "Otra_sección" } } } });
        File.WriteAllText(Path.Combine(root, "capture.json"), raw);
        var figure = new WikipediaCaptureFigure("Proceso_del_agua", "image.png", Sha(png), "Fixture.png", "Autor sintético del ensayo", "CC0-1.0", original ? "original" : "thumbnail",
            OriginalSha1: providerSha1, OriginalTimestamp: DateTimeOffset.Parse("2020-01-01T00:00:00Z"), CommonsCaptureFile: "commons.json", CommonsCaptureSha256: Wire.Hash(metadata));
        var article = new WikipediaCaptureArticle("capture.json", Wire.Hash(raw), revision, DateTimeOffset.Parse("2026-12-04T00:00:00Z"),
            "Autores ficticios del ensayo", "CC-BY-SA-4.0", ["Proceso_del_agua", "Otra_sección"]) { Figures = [figure] };
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(new WikipediaCapturePackage(WikipediaOffline.FiguresSchema, "es-ES", [article])));
        return WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "prepared"));
    }
    internal static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static byte[] Png(byte red, byte green, byte blue, byte filter = 0, int extraRows = 0)
    {
        using var output = new MemoryStream(); output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string type, byte[] data)
        {
            var buffer = new byte[data.Length + 12]; BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)data.Length);
            Encoding.ASCII.GetBytes(type).CopyTo(buffer, 4); data.CopyTo(buffer, 8);
            var crc = uint.MaxValue; foreach (var value in buffer.AsSpan(4, data.Length + 4)) { crc ^= value; for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u); }
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(data.Length + 8), ~crc); output.Write(buffer);
        }
        var header = new byte[13]; BinaryPrimitives.WriteUInt32BigEndian(header, 128); BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 80); header[8] = 8; header[9] = 2; Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
            for (var y = 0; y < 80 + extraRows; y++) { zlib.WriteByte(filter); for (var x = 0; x < 128; x++) zlib.Write(new[] { red, green, blue }); }
        Chunk("IDAT", compressed.ToArray()); Chunk("IEND", []); return output.ToArray();
    }
}
