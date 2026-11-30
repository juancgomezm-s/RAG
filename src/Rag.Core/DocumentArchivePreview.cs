using System.IO.Compression;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

public sealed record DocumentArchivePreviewReport(string Sha256, long Bytes, long DeclaredBytes,
    List<DocumentArchiveEntryView> Entries);

public sealed record DocumentArchiveEntryView(string Path, long Bytes, long CompressedBytes, string Status,
    string? Reason);

public sealed record DocumentArchivePayload(string ArchivePath, string Name, byte[] Bytes);

/// <summary>Inspects bounded ZIP entries in memory, validating CSV/DOCX subsets without extracting to disk or persisting contents.</summary>
public static class DocumentArchivePreview
{
    public const int MaxArchiveBytes = 1048576;
    private const int MaxEntries = 128;
    private const long MaxDeclaredBytes = 8L * 1024 * 1024;
    private const long MaxCandidateBytes = 1024L * 1024;

    public static DocumentArchivePreviewReport Inspect(byte[] bytes, bool pdfEnabled,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        cancellation.ThrowIfCancellationRequested();
        if (bytes.Length is < 22 or > MaxArchiveBytes)
            throw new InvalidDataException("El ZIP debe tener entre 22 bytes y 1 MiB.");

        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (archive.Entries.Count > MaxEntries)
                throw new InvalidDataException($"El ZIP excede el límite de {MaxEntries} entradas.");

            var declared = 0L;
            foreach (var entry in archive.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.Length < 0 || entry.CompressedLength < 0)
                    throw new InvalidDataException("El ZIP declara tamaños inválidos.");
                declared = checked(declared + entry.Length);
            }
            if (declared > MaxDeclaredBytes)
                throw new InvalidDataException("El ZIP declara más de 8 MiB expandidos.");

            var entries = archive.Entries.ToList();
            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!SafeArchivePath(entry.FullName))
                    throw new InvalidDataException("El ZIP contiene una ruta absoluta o traversal no admitida.");
                if (IsUnsafeType(entry))
                    throw new InvalidDataException("El ZIP contiene un enlace, archivo especial o punto de reanálisis no admitido.");
            }
            if (entries.GroupBy(e => e.FullName.TrimEnd('/').Normalize(NormalizationForm.FormC), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidDataException("El ZIP contiene rutas duplicadas o colisiones de nombres en Windows.");

            var files = entries.Where(e => !IsDirectory(e)).ToList();
            RejectFileDirectoryCollisions(entries, files);
            var reasons = new Dictionary<ZipArchiveEntry, string>();
            foreach (var entry in files)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.Length == 0)
                    reasons[entry] = DocumentTextExtraction.IsDocx(entry.FullName) ? "DOCX_INVALID_PACKAGE"
                        : DocumentTextExtraction.IsCsv(entry.FullName) ? "CSV_INVALID_FORMAT" : "El archivo está vacío.";
                else if (entry.Length > MaxCandidateBytes)
                    reasons[entry] = DocumentTextExtraction.IsDocx(entry.FullName) ? "DOCX_BUDGET_EXCEEDED"
                        : DocumentTextExtraction.IsCsv(entry.FullName) ? "CSV_BUDGET_EXCEEDED" : "El archivo excede el límite de 1 MiB por documento.";
                else if (IsArchive(entry.FullName))
                    reasons[entry] = "No se procesan archivos comprimidos anidados.";
                else if (!DocumentTextExtraction.Supports(entry.FullName)
                    && !(pdfEnabled && DocumentPdfExtraction.IsPdf(entry.FullName)))
                    reasons[entry] = "Formato no admitido por el extractor configurado.";
                else if (DocumentTextExtraction.IsDocx(entry.FullName))
                {
                    var diagnostic = ValidateDocxEntry(entry, cancellation);
                    if (diagnostic is not null) reasons[entry] = diagnostic;
                }
                else if (DocumentTextExtraction.IsCsv(entry.FullName))
                {
                    var diagnostic = ValidateCsvEntry(entry, cancellation);
                    if (diagnostic is not null) reasons[entry] = diagnostic;
                }
            }

            var views = files.Select(entry =>
            {
                var reason = reasons.GetValueOrDefault(entry);
                return new DocumentArchiveEntryView(entry.FullName, entry.Length, entry.CompressedLength,
                    reason is null ? "Ready" : "Excluded", reason);
            }).ToList();
            return new(digest, bytes.LongLength, declared, views);
        }
        catch (InvalidDataException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or OverflowException)
        {
            throw new InvalidDataException("El archivo no es un ZIP válido o su directorio no se puede leer.", ex);
        }
    }

    private static string? ValidateDocxEntry(ZipArchiveEntry entry, CancellationToken cancellation)
    {
        if (entry.Length is <= 0 or > MaxCandidateBytes) return "DOCX_BUDGET_EXCEEDED";
        try
        {
            using var input = entry.Open();
            using var output = new MemoryStream((int)entry.Length);
            var buffer = new byte[81920];
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                if (output.Length + read > MaxCandidateBytes || output.Length + read > entry.Length)
                    return "DOCX_BUDGET_EXCEEDED";
                output.Write(buffer, 0, read);
            }
            if (output.Length != entry.Length) return "DOCX_INVALID_PACKAGE";
            return DocumentDocxExtraction.ValidatePackage(output.ToArray(), cancellation);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException)
        { return "DOCX_INVALID_PACKAGE"; }
    }

    private static string? ValidateCsvEntry(ZipArchiveEntry entry, CancellationToken cancellation)
    {
        if (entry.Length is <= 0 or > MaxCandidateBytes) return "CSV_BUDGET_EXCEEDED";
        try
        {
            using var input = entry.Open();
            using var output = new MemoryStream((int)entry.Length);
            var buffer = new byte[81920];
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                if (output.Length + read > MaxCandidateBytes || output.Length + read > entry.Length)
                    return "CSV_BUDGET_EXCEEDED";
                output.Write(buffer, 0, read);
            }
            if (output.Length != entry.Length) return "CSV_INVALID_FORMAT";
            try
            {
                DocumentCsvValidation.RequireValidContent(output.ToArray(), cancellation);
                return null;
            }
            catch (DocumentCsvInputException ex) { return ex.Code; }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException)
        { return "CSV_INVALID_FORMAT"; }
    }

    /// <summary>Reads a bounded selection into memory without writing or publishing files.</summary>
    public static List<DocumentArchivePayload> ExtractSelection(byte[] bytes, string expectedSha256,
        IReadOnlyList<string> paths, bool pdfEnabled, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(expectedSha256);
        cancellation.ThrowIfCancellationRequested();
        if (paths.Count is < 1 or > 8)
            throw new InvalidDataException("Seleccione entre 1 y 8 archivos del ZIP.");
        if (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("La huella SHA-256 esperada no es válida.");

        var actualDigest = SHA256.HashData(bytes);
        byte[] expectedDigest;
        try { expectedDigest = Convert.FromHexString(expectedSha256); }
        catch (FormatException ex) { throw new InvalidDataException("La huella SHA-256 esperada no es válida.", ex); }
        if (!CryptographicOperations.FixedTimeEquals(actualDigest, expectedDigest))
            throw new InvalidDataException("La huella del ZIP cambió desde la vista previa.");

        var report = Inspect(bytes, pdfEnabled, cancellation);
        var uniquePaths = new HashSet<string>(StringComparer.Ordinal);
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var views = report.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var selected = new List<(string Path, string Name)>();
        foreach (var path in paths)
        {
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || !uniquePaths.Add(path))
                throw new InvalidDataException("La selección contiene rutas vacías o duplicadas.");
            if (!views.TryGetValue(path, out var view))
                throw new InvalidDataException("La selección contiene una ruta que no corresponde a un archivo del ZIP.");
            if (!StringComparer.Ordinal.Equals(view.Status, "Ready"))
            {
                if (DocumentTextExtraction.IsDocx(path)
                    && (view.Reason is "DOCX_INVALID_PACKAGE" or "DOCX_UNSUPPORTED_STRUCTURE" or "DOCX_BUDGET_EXCEEDED"))
                    throw new DocumentDocxInputException(view.Reason);
                if (DocumentTextExtraction.IsCsv(path)
                    && (view.Reason is "CSV_INVALID_FORMAT" or "CSV_UNSUPPORTED_ENCODING" or "CSV_BUDGET_EXCEEDED"))
                    throw new DocumentCsvInputException(view.Reason);
                throw new InvalidDataException("La selección contiene un archivo excluido: " + path);
            }
            var name = path[(path.LastIndexOf('/') + 1)..];
            if (!uniqueNames.Add(name))
                throw new InvalidDataException("La selección contiene nombres de archivo que colisionan en Windows.");
            selected.Add((path, name));
        }

        try
        {
            var crcByEntry = ReadCentralDirectoryCrcs(bytes, cancellation);
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (crcByEntry.Count != archive.Entries.Count)
                throw new InvalidDataException("El directorio central del ZIP no coincide con sus entradas.");
            var byName = archive.Entries.Select((entry, index) => (entry, index))
                .ToDictionary(x => x.entry.FullName, x => x.index, StringComparer.Ordinal);
            var payloads = new List<DocumentArchivePayload>(selected.Count);
            long total = 0;
            foreach (var item in selected)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!byName.TryGetValue(item.Path, out var index))
                    throw new InvalidDataException("La entrada seleccionada dejó de estar disponible.");
                var entry = archive.Entries[index];
                if (entry.Length is <= 0 or > MaxCandidateBytes)
                    throw new InvalidDataException("El tamaño expandido del archivo seleccionado no es admisible.");
                total = checked(total + entry.Length);
                if (total > MaxDeclaredBytes)
                    throw new InvalidDataException("La selección excede el límite expandido de 8 MiB.");
                using var input = entry.Open();
                using var output = new MemoryStream((int)entry.Length);
                var buffer = new byte[81920];
                uint crc = 0xFFFFFFFF;
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var read = input.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    if (output.Length + read > MaxCandidateBytes || output.Length + read > entry.Length)
                        throw new InvalidDataException("El contenido expandido excede el tamaño declarado o el límite permitido.");
                    crc = UpdateCrc32(crc, buffer.AsSpan(0, read));
                    output.Write(buffer, 0, read);
                }
                if (output.Length != entry.Length || ~crc != crcByEntry[index])
                    throw new InvalidDataException("El contenido del archivo seleccionado está truncado o su CRC no coincide.");
                payloads.Add(new(item.Path, item.Name, output.ToArray()));
            }
            return payloads;
        }
        catch (InvalidDataException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or OverflowException or KeyNotFoundException)
        {
            throw new InvalidDataException("No se pudo validar el contenido de la selección ZIP.", ex);
        }
    }

    private static List<uint> ReadCentralDirectoryCrcs(byte[] bytes, CancellationToken cancellation)
    {
        // Locate EOCD; its comment is the only variable-length suffix permitted by ZIP.
        var min = Math.Max(0, bytes.Length - 22 - ushort.MaxValue);
        var eocd = -1;
        for (var i = bytes.Length - 22; i >= min; i--)
        {
            cancellation.ThrowIfCancellationRequested();
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i, 4)) != 0x06054b50) continue;
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + 20, 2));
            if (i + 22 + commentLength == bytes.Length) { eocd = i; break; }
        }
        if (eocd < 0) throw new InvalidDataException("No se encontró el final del directorio central ZIP.");
        var disk = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(eocd + 4, 2));
        var centralDisk = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(eocd + 6, 2));
        var diskCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(eocd + 8, 2));
        var totalCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(eocd + 10, 2));
        var centralSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(eocd + 12, 4));
        var centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(eocd + 16, 4));
        if (disk != 0 || centralDisk != 0 || diskCount != totalCount || totalCount == ushort.MaxValue
            || centralSize == uint.MaxValue || centralOffset == uint.MaxValue)
            throw new InvalidDataException("No se admite un directorio central ZIP dividido o ZIP64.");
        var start = (long)eocd - centralSize;
        if (start < 0 || start - centralOffset < 0 || start > bytes.Length)
            throw new InvalidDataException("El directorio central ZIP está fuera de límites.");
        // start may include a self-extracting prefix; offsets are relative to the archive start.
        var prefix = start - centralOffset;
        var cursor = checked((int)(prefix + centralOffset));
        var end = checked((int)(prefix + centralOffset + centralSize));
        var crcs = new List<uint>(totalCount);
        while (cursor < end)
        {
            cancellation.ThrowIfCancellationRequested();
            if (cursor + 46 > end || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor, 4)) != 0x02014b50)
                throw new InvalidDataException("Una entrada del directorio central ZIP está truncada o es inválida.");
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor + 16, 4));
            var compressed = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor + 20, 4));
            var uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor + 24, 4));
            if (compressed == uint.MaxValue || uncompressed == uint.MaxValue)
                throw new InvalidDataException("No se admite ZIP64 para extraer selecciones.");
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(cursor + 28, 2));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(cursor + 30, 2));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(cursor + 32, 2));
            var recordLength = checked(46 + nameLength + extraLength + commentLength);
            if (cursor + recordLength > end) throw new InvalidDataException("Una entrada ZIP excede el directorio central.");
            crcs.Add(crc);
            cursor += recordLength;
        }
        if (cursor != end || crcs.Count != totalCount)
            throw new InvalidDataException("El directorio central ZIP tiene longitud o conteo inconsistentes.");
        return crcs;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return crc;
    }

    private static bool SafeArchivePath(string path)
    {
        var directory = path.EndsWith('/');
        var candidate = directory ? path[..^1] : path;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('\\') || candidate.StartsWith('/')
            || Path.IsPathRooted(candidate) || candidate.Contains(':')) return false;
        return candidate.Length <= 1024 && candidate.IsNormalized(NormalizationForm.FormC) && Paths.SafeRelative(candidate)
            && candidate.Split('/').All(part => part.Length <= 255 && !part.EndsWith('.') && !part.EndsWith(' ')
                && !part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c))
                && !ReservedDevice(part.Split('.', 2)[0]));
    }

    private static bool ReservedDevice(string stem)
    {
        var upper = stem.TrimEnd(' ').ToUpperInvariant();
        return upper is "CON" or "PRN" or "AUX" or "NUL"
            || upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
                && upper[3] is >= '1' and <= '9' or '¹' or '²' or '³';
    }

    private static bool IsDirectory(ZipArchiveEntry entry)
        => entry.FullName.EndsWith('/') || (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0;

    private static bool IsUnsafeType(ZipArchiveEntry entry)
    {
        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        var directory = IsDirectory(entry);
        var unsafeUnixType = unixMode != 0 && unixMode != 0x8000 && !(directory && unixMode == 0x4000);
        return unsafeUnixType || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0;
    }

    private static bool IsArchive(string path)
        => Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2";

    private static void RejectFileDirectoryCollisions(List<ZipArchiveEntry> entries, List<ZipArchiveEntry> files)
    {
        var filePaths = files.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var path = entry.FullName.TrimEnd('/');
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                if (filePaths.Contains(path[..slash]))
                    throw new InvalidDataException("El ZIP contiene una colisión entre archivo y carpeta.");
            }
        }
    }
}
