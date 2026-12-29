using System.IO.Compression;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Rag.Core;

/// <summary>
/// Deterministic, local-only extraction of the literal main-body text from the supported
/// OOXML DOCX subset. This intentionally does not interpret layout, numbering, or Word fields.
/// </summary>
internal static class DocumentDocxExtraction
{
    internal const string Extractor = "docx-ooxml-body/1";
    internal const string Version = "document-docx-corpus/1";

    private const int MaxPackageBytes = 1024 * 1024;
    private const int MaxZipEntries = 128;
    private const long MaxExpandedBytes = 8L * 1024 * 1024;
    private const int MaxXmlPartBytes = 4 * 1024 * 1024;
    private const long MaxXmlCharacters = 4L * 1024 * 1024;
    private const int MaxParagraphs = 5000;
    // A document read in parts streams word/document.xml; the package itself (compressed) is held in memory.
    internal const int MaxLargeParagraphs = 200_000;
    private const int MaxLargeZipEntries = 1024;
    private const long MaxLargeExpandedBytes = 512L * 1024 * 1024;
    private const int MaxLargeParagraphBytes = 4 * 1024 * 1024;
    private const string MainPart = "word/document.xml";
    private const int MaxStyleDefinitions = 5000;
    private const int MaxUniqueCharacterStylesPerParagraph = 256;
    private const int MaxRelationships = 8192;
    private const int MaxXmlDepth = 64;

    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string RelationshipsNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string OfficeRelationshipsNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string MainDocumentContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly uint[] Crc32Table = CreateCrc32Table();

    private static readonly HashSet<string> AllowedParts = new(StringComparer.OrdinalIgnoreCase)
    {
        "[Content_Types].xml",
        "_rels/.rels",
        "docProps/app.xml",
        "docProps/core.xml",
        "docProps/custom.xml",
        "docProps/thumbnail.jpeg",
        "word/document.xml",
        "word/_rels/document.xml.rels",
        "word/styles.xml",
        "word/settings.xml",
        "word/numbering.xml",
        "word/theme/theme1.xml",
        "word/fontTable.xml",
        "word/webSettings.xml",
        "word/stylesWithEffects.xml"
    };

    private static readonly HashSet<string> AllowedRelationshipTypes = new(StringComparer.Ordinal)
    {
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument",
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties",
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/stylesWithEffects",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/fontTable",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/webSettings",
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink"
    };

    internal static string? ValidatePackage(ReadOnlyMemory<byte> package, CancellationToken cancellation)
    {
        try
        {
            _ = ReadSupportedPackage(package, 4 * 1024 * 1024, cancellation);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (PackageFailure failure) { return failure.Code; }
        catch (Exception exception) when (IsExpectedPackageException(exception))
        {
            return "DOCX_INVALID_PACKAGE";
        }
    }

    internal static DocumentDocxExtractionResult Extract(string sourceId, string unitPath, ReadOnlyMemory<byte> verifiedBytes,
        string expectedSourceSha256, DocumentCorpusSpec spec, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var mismatch = new DocumentDocxExtractionResult(DocumentTextState.UnsupportedDocx, [], null, "DOCX_SOURCE_HASH_MISMATCH");
        if (expectedSourceSha256 is not { Length: 64 }
            || expectedSourceSha256.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return mismatch;

        string actualSourceSha256;
        try { actualSourceSha256 = Convert.ToHexString(SHA256.HashData(verifiedBytes.Span)).ToLowerInvariant(); }
        catch (ArgumentException) { return mismatch; }
        if (!StringComparer.Ordinal.Equals(actualSourceSha256, expectedSourceSha256)) return mismatch;

        if (spec is null || spec.DocxExtractor != Extractor || spec.PdfExtractor is not null
            || !Paths.SafeRelative(unitPath)
            || !unitPath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            || spec.Units is not { Count: 1 } || !StringComparer.Ordinal.Equals(spec.Units[0], unitPath))
            return Unsupported("DOCX_UNSUPPORTED_STRUCTURE");

        if (verifiedBytes.Length > MaxPackageBytes || verifiedBytes.Length > spec.MaxFileBytes)
            return Unsupported("DOCX_BUDGET_EXCEEDED");
        if (spec.MaxSegmentBytes is < 1 or > 8192 || spec.MaxSegments is < 1 or > 5000
            || spec.MaxTotalBytes is < 1 or > 4 * 1024 * 1024)
            return Unsupported("DOCX_BUDGET_EXCEEDED");

        try
        {
            var parsed = ReadSupportedPackage(verifiedBytes, spec.MaxTotalBytes, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var report = new DocumentDocxReport(Extractor, actualSourceSha256, parsed.Blocks);
            var segments = Project(spec, report, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var state = segments.Count == 0 ? DocumentTextState.Empty : DocumentTextState.Ready;
            var origin = Origin(sourceId, unitPath, report);
            return new(state, segments, origin, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (PackageFailure failure) { return Unsupported(failure.Code); }
        catch (Exception exception) when (IsExpectedPackageException(exception))
        {
            return Unsupported("DOCX_INVALID_PACKAGE");
        }
    }

    private static DocumentDocxExtractionResult Unsupported(string code) =>
        new(DocumentTextState.UnsupportedDocx, [], null, code);

    private static bool IsExpectedPackageException(Exception exception) => exception is
        InvalidDataException or IOException or XmlException or ArgumentException or InvalidOperationException
        or FormatException or OverflowException or DecoderFallbackException or NotSupportedException;

    private static ParsedPackage ReadSupportedPackage(ReadOnlyMemory<byte> package, int maxTextBytes,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (package.Length == 0) throw InvalidPackage();
        if (package.Length > MaxPackageBytes) throw BudgetExceeded();

        var entries = ReadEntries(package, large: false, cancellation, out var packagePaths);
        var styles = ValidateParts(entries, packagePaths, out var documentBytes, cancellation);
        var body = ParseMainDocument(documentBytes, cancellation);
        ValidateStyleUsage(body.StyleUses, styles, cancellation);

        long totalTextBytes = 0;
        foreach (var block in body.Blocks)
        {
            cancellation.ThrowIfCancellationRequested();
            byte[] blockBytes;
            try { blockBytes = StrictUtf8.GetBytes(block.Text); }
            catch (EncoderFallbackException) { throw InvalidPackage(); }
            if (!IsValidExtractedText(block.Text)) throw UnsupportedStructure();
            totalTextBytes = checked(totalTextBytes + blockBytes.Length);
            if (totalTextBytes > maxTextBytes) throw BudgetExceeded();
        }
        return new(body.Blocks);
    }

    private static StyleSet ValidateParts(Dictionary<string, byte[]> entries, Dictionary<string, string> packagePaths,
        out byte[] documentBytes, CancellationToken cancellation)
    {
        var contentTypesBytes = GetRequiredPart(entries, "[Content_Types].xml");
        var rootRelationshipsBytes = GetRequiredPart(entries, "_rels/.rels");
        documentBytes = GetRequiredPart(entries, MainPart);
        if (documentBytes.Length > MaxXmlPartBytes) throw BudgetExceeded();

        ValidateContentTypes(contentTypesBytes, packagePaths, cancellation);
        var relationships = ValidateRelationships(entries, packagePaths, rootRelationshipsBytes, cancellation);
        if (!relationships.RootHasDocxMainDocument) throw InvalidPackage();

        return entries.TryGetValue("word/styles.xml", out var stylesBytes)
            ? ParseStyles(stylesBytes, cancellation) : new StyleSet([], false, false);
    }

    /// <summary>
    /// Reads a document of any admitted size: the same package checks and the same paragraph reader, but word/document.xml
    /// is streamed and every part is handed over as soon as it is full.
    /// </summary>
    internal static void ReadParts(Stream stream, string unitPath, Func<string> partSource, string sourceSha256, DocumentLargeTotals? totals,
        Action<DocumentPart> emit, CancellationToken cancellation)
    {
        try
        {
            var package = new byte[checked((int)stream.Length)];
            stream.ReadExactly(package);
            var entries = ReadEntries(package, large: true, cancellation, out var packagePaths);
            var styles = ValidateParts(entries, packagePaths, out _, cancellation);

            var segments = new List<DocumentSegment>();
            var validated = new HashSet<string>(StringComparer.Ordinal);
            long first = 0;
            var text = 0;
            var blocks = 0;
            void Flush()
            {
                if (segments.Count == 0) return;
                var stable = Wire.Id("document-source-unit/1", partSource(), unitPath);
                var hash = Wire.Hash(Wire.Encode(segments.Select(s => new { s.Location.Docx, s.Sha256 }).ToList()));
                emit(new(0, first, segments.Count, 0, segments)
                { Docx = new(stable, Wire.Id(stable, sourceSha256, Extractor), Extractor, hash, totals?.Blocks ?? blocks) });
                first += segments.Count;
                segments = [];
                text = 0;
            }
            var sink = new BodySink(MaxLargeParagraphs, (block, use) =>
            {
                blocks++;
                if (validated.Add(Wire.Encode(use))) ValidateStyleUsage([use], styles, cancellation);
                byte[] bytes;
                try { bytes = StrictUtf8.GetBytes(block.Text); }
                catch (EncoderFallbackException) { throw InvalidPackage(); }
                if (!IsValidExtractedText(block.Text)) throw UnsupportedStructure();
                if (bytes.Length > MaxLargeParagraphBytes) throw BudgetExceeded();
                foreach (var segment in BlockSegments(block, bytes, DocumentLargeExtraction.MaxTextSegmentBytes, cancellation))
                {
                    segments.Add(segment with { Number = segments.Count });
                    text += segment.Location.Docx!.TextUtf8Length;
                    if (segments.Count >= DocumentLargeExtraction.PartFragments || text >= DocumentLargeExtraction.PartBytes) Flush();
                }
            });
            using (var archive = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read))
            {
                var main = archive.Entries.Single(entry => NormalizeEntryName(entry.FullName, out var directory) == MainPart && !directory);
                using var xml = main.Open();
                using var reader = CreateXmlReader(xml, MaxLargeExpandedBytes);
                ParseMainDocument(reader, sink, cancellation);
            }
            Flush();
        }
        catch (PackageFailure failure) { throw new DocumentUnreadableException(failure.Code, DocumentLargeExtraction.Reason(failure.Code)); }
        catch (Exception exception) when (exception is not (OperationCanceledException or DocumentUnreadableException)
            && exception is InvalidDataException or XmlException or FormatException or OverflowException or DecoderFallbackException or NotSupportedException)
        { throw new DocumentUnreadableException("DOCX_INVALID_PACKAGE", DocumentLargeExtraction.Reason("DOCX_INVALID_PACKAGE")); }
    }

    private static Dictionary<string, byte[]> ReadEntries(ReadOnlyMemory<byte> package, bool large, CancellationToken cancellation,
        out Dictionary<string, string> packagePaths)
    {
        var maxExpandedBytes = large ? MaxLargeExpandedBytes : MaxExpandedBytes;
        using var input = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(package, out var owned)
            ? new MemoryStream(owned.Array!, owned.Offset, owned.Count, writable: false) : new MemoryStream(package.ToArray(), writable: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count == 0) throw InvalidPackage();
        if (archive.Entries.Count > (large ? MaxLargeZipEntries : MaxZipEntries)) throw BudgetExceeded();
        var crcByName = ValidateCentralDirectory(package.Span, archive.Entries);

        var listed = new List<(ZipArchiveEntry Entry, string Name, bool IsDirectory)>();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        packagePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long declaredTotal = 0;
        long compressedTotal = 0;
        foreach (var entry in archive.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var normalized = NormalizeEntryName(entry.FullName, out var isDirectory);
            if (entry.Length < 0 || entry.CompressedLength < 0) throw InvalidPackage();
            if (entry.Length > maxExpandedBytes - declaredTotal) throw BudgetExceeded();
            if (entry.CompressedLength > package.Length - compressedTotal) throw InvalidPackage();
            declaredTotal += entry.Length;
            compressedTotal += entry.CompressedLength;
            ValidateEntryAttributes(entry, isDirectory);
            if (!names.TryAdd(normalized, normalized)) throw InvalidPackage();
            if (!IsAllowedPartOrDirectory(normalized, isDirectory)) throw UnsupportedStructure();
            if (!isDirectory) packagePaths.Add(normalized, normalized);
            listed.Add((entry, normalized, isDirectory));
        }

        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[16 * 1024];
        long actualTotal = 0;
        foreach (var (entry, name, isDirectory) in listed)
        {
            cancellation.ThrowIfCancellationRequested();
            if (isDirectory)
            {
                if (entry.Length != 0) throw InvalidPackage();
                continue;
            }

            var streamed = large && name == MainPart;
            var capture = IsParserXmlPart(name) && !streamed;
            if (capture && entry.Length > MaxXmlPartBytes) throw BudgetExceeded();
            using var stream = entry.Open();
            using var captured = capture ? new MemoryStream(checked((int)entry.Length)) : null;
            long entryActual = 0;
            var crc = uint.MaxValue;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                entryActual = checked(entryActual + read);
                actualTotal = checked(actualTotal + read);
                if (entryActual > entry.Length || actualTotal > maxExpandedBytes) throw BudgetExceeded();
                for (var index = 0; index < read; index++)
                    crc = Crc32Table[(int)((crc ^ buffer[index]) & 0xff)] ^ (crc >> 8);
                captured?.Write(buffer, 0, read);
            }
            if (entryActual != entry.Length) throw InvalidPackage();
            if (!crcByName.TryGetValue(name, out var expectedCrc) || ~crc != expectedCrc) throw InvalidPackage();
            if (captured is not null) result.Add(name, captured.ToArray());
            else if (streamed) result.Add(name, []);
        }

        return result;
    }

    private static Dictionary<string, uint> ValidateCentralDirectory(ReadOnlySpan<byte> package,
        IReadOnlyList<ZipArchiveEntry> archiveEntries)
    {
        const uint endSignature = 0x06054b50;
        const uint centralSignature = 0x02014b50;
        const uint localSignature = 0x04034b50;
        const uint descriptorSignature = 0x08074b50;

        var searchStart = Math.Max(0, package.Length - (22 + ushort.MaxValue));
        var endOffset = -1;
        for (var offset = package.Length - 22; offset >= searchStart; offset--)
        {
            if (ReadUInt32(package, offset) != endSignature) continue;
            var commentLength = ReadUInt16(package, offset + 20);
            if (offset + 22 + commentLength == package.Length) { endOffset = offset; break; }
        }
        if (endOffset < 0) throw InvalidPackage();

        var disk = ReadUInt16(package, endOffset + 4);
        var centralDisk = ReadUInt16(package, endOffset + 6);
        var diskEntries = ReadUInt16(package, endOffset + 8);
        var totalEntries = ReadUInt16(package, endOffset + 10);
        var centralSize = ReadUInt32(package, endOffset + 12);
        var centralOffset = ReadUInt32(package, endOffset + 16);
        if (disk != 0 || centralDisk != 0 || diskEntries != totalEntries || totalEntries != archiveEntries.Count)
            throw InvalidPackage();
        if (totalEntries is 0 or ushort.MaxValue || centralSize == uint.MaxValue || centralOffset == uint.MaxValue)
            throw InvalidPackage();
        if ((ulong)centralOffset + centralSize != (ulong)endOffset || centralOffset > int.MaxValue)
            throw InvalidPackage();

        var crcByName = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var localRanges = new List<(long Start, long End)>((int)totalEntries);
        var position = checked((int)centralOffset);
        for (var index = 0; index < totalEntries; index++)
        {
            if (position < 0 || position > endOffset - 46 || ReadUInt32(package, position) != centralSignature)
                throw InvalidPackage();
            var flags = ReadUInt16(package, position + 8);
            var method = ReadUInt16(package, position + 10);
            var crc = ReadUInt32(package, position + 16);
            var compressedSize = ReadUInt32(package, position + 20);
            var uncompressedSize = ReadUInt32(package, position + 24);
            var nameLength = ReadUInt16(package, position + 28);
            var extraLength = ReadUInt16(package, position + 30);
            var commentLength = ReadUInt16(package, position + 32);
            var diskStart = ReadUInt16(package, position + 34);
            var localOffset = ReadUInt32(package, position + 42);
            var recordEnd = (long)position + 46 + nameLength + extraLength + commentLength;
            if (recordEnd > endOffset || diskStart != 0 || compressedSize == uint.MaxValue
                || uncompressedSize == uint.MaxValue || localOffset == uint.MaxValue)
                throw InvalidPackage();
            if ((flags & 0x0001) != 0 || (flags & 0x0040) != 0) throw UnsupportedStructure();
            const int supportedFlags = 0x080E; // Deflate options, data descriptor, and UTF-8 path.
            if ((flags & ~supportedFlags) != 0 || method is not (0 or 8)) throw UnsupportedStructure();
            if (method == 0 && (flags & 0x0006) != 0) throw InvalidPackage();

            var nameBytes = package.Slice(position + 46, nameLength);
            var name = DecodeZipName(nameBytes, (flags & 0x0800) != 0);
            var normalizedName = NormalizeEntryName(name, out _);
            ValidateExtraFields(package.Slice(position + 46 + nameLength, extraLength));
            var entry = archiveEntries[index];
            if (!StringComparer.Ordinal.Equals(entry.FullName, name) || entry.Length != uncompressedSize
                || entry.CompressedLength != compressedSize) throw InvalidPackage();
            if (!crcByName.TryAdd(normalizedName, crc)) throw InvalidPackage();

            var local = checked((int)localOffset);
            if (local < 0 || (long)local + 30 > centralOffset || ReadUInt32(package, local) != localSignature)
                throw InvalidPackage();
            var localFlags = ReadUInt16(package, local + 6);
            var localMethod = ReadUInt16(package, local + 8);
            var localCrc = ReadUInt32(package, local + 14);
            var localCompressedSize = ReadUInt32(package, local + 18);
            var localUncompressedSize = ReadUInt32(package, local + 22);
            var localNameLength = ReadUInt16(package, local + 26);
            var localExtraLength = ReadUInt16(package, local + 28);
            var localHeaderEnd = (long)local + 30 + localNameLength + localExtraLength;
            if (localHeaderEnd > centralOffset || localFlags != flags || localMethod != method
                || localNameLength != nameLength || !package.Slice(local + 30, localNameLength).SequenceEqual(nameBytes))
                throw InvalidPackage();
            ValidateExtraFields(package.Slice(local + 30 + localNameLength, localExtraLength));

            var dataEnd = checked(localHeaderEnd + compressedSize);
            if (dataEnd > centralOffset) throw InvalidPackage();
            var recordEndLocal = dataEnd;
            if ((flags & 0x0008) != 0)
            {
                var descriptor = checked((int)dataEnd);
                if (ReadUInt32(package, descriptor) == descriptorSignature) descriptor += 4;
                if ((long)descriptor + 12 > centralOffset || ReadUInt32(package, descriptor) != crc
                    || ReadUInt32(package, descriptor + 4) != compressedSize
                    || ReadUInt32(package, descriptor + 8) != uncompressedSize)
                    throw InvalidPackage();
                recordEndLocal = descriptor + 12;
            }
            else if (localCrc != crc || localCompressedSize != compressedSize || localUncompressedSize != uncompressedSize)
                throw InvalidPackage();

            localRanges.Add((local, recordEndLocal));
            position = checked((int)recordEnd);
        }
        if (position != endOffset) throw InvalidPackage();
        localRanges.Sort((left, right) => left.Start.CompareTo(right.Start));
        if (localRanges[0].Start != 0) throw InvalidPackage();
        for (var index = 1; index < localRanges.Count; index++)
            if (localRanges[index].Start < localRanges[index - 1].End) throw InvalidPackage();
        return crcByName;
    }

    private static string DecodeZipName(ReadOnlySpan<byte> bytes, bool utf8)
    {
        if (!utf8)
        {
            foreach (var value in bytes)
                if (value > 0x7f) throw UnsupportedStructure();
        }
        try { return utf8 ? StrictUtf8.GetString(bytes) : Encoding.ASCII.GetString(bytes); }
        catch (DecoderFallbackException) { throw InvalidPackage(); }
    }

    private static void ValidateExtraFields(ReadOnlySpan<byte> extras)
    {
        var position = 0;
        while (position < extras.Length)
        {
            if (extras.Length - position < 4) throw InvalidPackage();
            var id = ReadUInt16(extras, position);
            var length = ReadUInt16(extras, position + 2);
            position += 4;
            if (length > extras.Length - position) throw InvalidPackage();
            if (id is 0x0001 or 0x7075 or 0x9901) throw UnsupportedStructure();
            position += length;
        }
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, int offset)
    {
        if (offset < 0 || offset > bytes.Length - sizeof(ushort)) throw InvalidPackage();
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, int offset)
    {
        if (offset < 0 || offset > bytes.Length - sizeof(uint)) throw InvalidPackage();
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static uint[] CreateCrc32Table()
    {
        var table = new uint[256];
        for (var index = 0; index < table.Length; index++)
        {
            var value = (uint)index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) == 0 ? value >> 1 : 0xEDB88320U ^ (value >> 1);
            table[index] = value;
        }
        return table;
    }

    private static string NormalizeEntryName(string fullName, out bool isDirectory)
    {
        if (string.IsNullOrEmpty(fullName) || fullName.Length > 512 || fullName.Contains('\\')
            || fullName.StartsWith('/') || fullName.Any(character => character == '\0' || char.IsControl(character) || character == ':'))
            throw InvalidPackage();

        isDirectory = fullName.EndsWith('/');
        var path = isDirectory ? fullName[..^1] : fullName;
        if (path.Length == 0) throw InvalidPackage();
        var components = path.Split('/');
        var normalized = new string[components.Length];
        for (var index = 0; index < components.Length; index++)
        {
            var component = components[index];
            if (component.Length == 0 || component is "." or ".." || component.EndsWith('.') || component.EndsWith(' '))
                throw InvalidPackage();
            string decoded;
            try { decoded = Uri.UnescapeDataString(component); }
            catch (UriFormatException) { throw InvalidPackage(); }
            if (decoded.Length == 0 || decoded is "." or ".." || decoded.Contains('/') || decoded.Contains('\\')
                || decoded.Contains(':') || decoded.Any(char.IsControl))
                throw InvalidPackage();
            normalized[index] = component.Normalize(NormalizationForm.FormC);
        }
        return string.Join("/", normalized) + (isDirectory ? "/" : "");
    }

    private static void ValidateEntryAttributes(ZipArchiveEntry entry, bool isDirectory)
    {
        var attributes = unchecked((uint)entry.ExternalAttributes);
        var unixType = (attributes >> 16) & 0xF000;
        const uint unixRegularFile = 0x8000;
        const uint unixDirectory = 0x4000;
        if (unixType != 0 && unixType != unixRegularFile && unixType != unixDirectory) throw InvalidPackage();
        if ((attributes & (uint)FileAttributes.ReparsePoint) != 0) throw InvalidPackage();
        if (isDirectory && unixType == unixRegularFile || !isDirectory && unixType == unixDirectory) throw InvalidPackage();
    }

    private static bool IsAllowedPartOrDirectory(string name, bool isDirectory)
    {
        if (!isDirectory) return AllowedParts.Contains(name)
            || name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) && TryGetRelationshipSource(name, out var source)
                && IsAllowedRelationshipSource(source);

        var trimmed = name[..^1];
        return trimmed is "_rels" or "docProps" or "word" or "word/_rels" or "word/theme";
    }

    private static bool IsAllowedRelationshipSource(string source) => source.Length == 0
        || AllowedParts.Contains(source) && !source.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);

    private static bool IsParserXmlPart(string name) => name == "[Content_Types].xml"
        || name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)
        || name is "word/document.xml" or "word/styles.xml";

    private static byte[] GetRequiredPart(Dictionary<string, byte[]> entries, string name) =>
        entries.TryGetValue(name, out var bytes) && entries.Keys.Any(key => StringComparer.Ordinal.Equals(key, name))
            ? bytes : throw InvalidPackage();

    private static void ValidateContentTypes(byte[] xml, IReadOnlyDictionary<string, string> packagePaths,
        CancellationToken cancellation)
    {
        using var reader = CreateXmlReader(xml);
        MoveToRoot(reader, ContentTypesNs, "Types");
        var rootDepth = reader.Depth;
        var overrides = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? mainType = null;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element)
            {
                if (IsNonWhitespaceText(reader)) throw InvalidPackage();
                continue;
            }
            if (reader.Depth != rootDepth + 1) throw UnsupportedStructure();
            if (reader.NamespaceURI != ContentTypesNs) throw UnsupportedStructure();
            if (reader.LocalName == "Override")
            {
                var partName = reader.GetAttribute("PartName");
                var contentType = reader.GetAttribute("ContentType");
                if (string.IsNullOrWhiteSpace(partName) || string.IsNullOrWhiteSpace(contentType)
                    || !partName.StartsWith("/", StringComparison.Ordinal)) throw InvalidPackage();
                var normalized = NormalizeRelationshipPath(partName[1..]);
                if (!overrides.Add(normalized)) throw InvalidPackage();
                if (!packagePaths.TryGetValue(normalized, out var actualPath)
                    || !StringComparer.Ordinal.Equals(actualPath, normalized)) throw InvalidPackage();
                if (normalized.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase)) mainType = contentType;
                if (IsExecutableContentType(contentType)) throw UnsupportedStructure();
            }
            else if (reader.LocalName == "Default")
            {
                var extension = reader.GetAttribute("Extension");
                var contentType = reader.GetAttribute("ContentType");
                if (string.IsNullOrWhiteSpace(extension) || string.IsNullOrWhiteSpace(contentType)) throw InvalidPackage();
                if (!defaults.Add(extension) || defaults.Count > MaxZipEntries) throw InvalidPackage();
                if (IsExecutableContentType(contentType)) throw UnsupportedStructure();
            }
            else throw UnsupportedStructure();
        }
        if (mainType is null) throw InvalidPackage();
        if (!StringComparer.Ordinal.Equals(mainType, MainDocumentContentType)) throw UnsupportedStructure();
    }

    private static bool IsExecutableContentType(string contentType) =>
        contentType.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("activeX", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("oleObject", StringComparison.OrdinalIgnoreCase);

    private static RelationshipSummary ValidateRelationships(Dictionary<string, byte[]> entries,
        IReadOnlyDictionary<string, string> packagePaths, byte[] rootRelationships, CancellationToken cancellation)
    {
        var rootHasMain = false;
        var relationshipCount = 0;
        foreach (var (name, xml) in entries.Where(entry => entry.Key.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!TryGetRelationshipSource(name, out var source)) throw InvalidPackage();
            var summary = ParseRelationships(xml, source, packagePaths, ref relationshipCount, cancellation);
            if (source.Length == 0)
            {
                if (!name.Equals("_rels/.rels", StringComparison.OrdinalIgnoreCase)) throw InvalidPackage();
                rootHasMain = summary.RootHasDocxMainDocument;
            }
        }
        if (!entries.TryGetValue("_rels/.rels", out var actualRoot) || !actualRoot.AsSpan().SequenceEqual(rootRelationships))
            throw InvalidPackage();
        return new(rootHasMain);
    }

    private static RelationshipSummary ParseRelationships(byte[] xml, string sourcePart,
        IReadOnlyDictionary<string, string> packagePaths, ref int relationshipCount, CancellationToken cancellation)
    {
        using var reader = CreateXmlReader(xml);
        MoveToRoot(reader, RelationshipsNs, "Relationships");
        var rootDepth = reader.Depth;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var rootHasMain = false;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element)
            {
                if (IsNonWhitespaceText(reader)) throw InvalidPackage();
                continue;
            }
            if (reader.Depth != rootDepth + 1) throw UnsupportedStructure();
            if (reader.NamespaceURI != RelationshipsNs || reader.LocalName != "Relationship") throw UnsupportedStructure();
            var id = reader.GetAttribute("Id");
            var type = reader.GetAttribute("Type");
            var target = reader.GetAttribute("Target");
            var mode = reader.GetAttribute("TargetMode");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || !ids.Add(id)
                || string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(target)) throw InvalidPackage();
            if (++relationshipCount > MaxRelationships) throw BudgetExceeded();
            if (StringComparer.OrdinalIgnoreCase.Equals(mode, "External")) throw UnsupportedStructure();
            if (mode is not null && !StringComparer.OrdinalIgnoreCase.Equals(mode, "Internal")) throw InvalidPackage();
            if (!AllowedRelationshipTypes.Contains(type)) throw UnsupportedStructure();

            var isHyperlink = type.EndsWith("/hyperlink", StringComparison.Ordinal);
            var targetPath = ResolveRelationshipTarget(sourcePart, target, isHyperlink);
            if (!packagePaths.TryGetValue(targetPath, out var actualPath)
                || !StringComparer.Ordinal.Equals(actualPath, targetPath))
                throw InvalidPackage();

            if (type.EndsWith("/header", StringComparison.Ordinal) || type.EndsWith("/footer", StringComparison.Ordinal)
                || type.EndsWith("/footnotes", StringComparison.Ordinal) || type.EndsWith("/endnotes", StringComparison.Ordinal)
                || type.EndsWith("/comments", StringComparison.Ordinal) || type.EndsWith("/commentsExtended", StringComparison.Ordinal)
                || type.EndsWith("/commentsIds", StringComparison.Ordinal)) throw UnsupportedStructure();
            if (sourcePart.Length == 0 && type == "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument")
            {
                if (!StringComparer.Ordinal.Equals(targetPath, "word/document.xml") || rootHasMain) throw InvalidPackage();
                rootHasMain = true;
            }
        }
        return new(rootHasMain);
    }

    private static bool TryGetRelationshipSource(string relationshipPath, out string sourcePart)
    {
        if (relationshipPath.Equals("_rels/.rels", StringComparison.OrdinalIgnoreCase))
        {
            sourcePart = "";
            return true;
        }
        var marker = relationshipPath.LastIndexOf("/_rels/", StringComparison.OrdinalIgnoreCase);
        if (marker < 0 || !relationshipPath.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
        {
            sourcePart = "";
            return false;
        }
        var directory = relationshipPath[..marker];
        var leaf = relationshipPath[(marker + "/_rels/".Length)..^".rels".Length];
        if (leaf.Length == 0 || leaf.Contains('/'))
        {
            sourcePart = "";
            return false;
        }
        sourcePart = directory + "/" + leaf;
        return true;
    }

    private static string ResolveRelationshipTarget(string sourcePart, string target, bool allowFragmentOnly)
    {
        if (target.Length > 1024 || target.StartsWith('/') || target.Contains('\\') || target.Contains('?') || target.Contains(':'))
            throw InvalidPackage();
        var fragment = target.IndexOf('#');
        if (fragment >= 0)
        {
            if (!allowFragmentOnly) throw InvalidPackage();
            target = target[..fragment];
            if (target.Length == 0) return sourcePart;
        }

        var rawParts = target.Split('/');
        if (rawParts.Any(part => part.Length == 0)) throw InvalidPackage();
        var decodedParts = new List<string>(rawParts.Length);
        foreach (var rawPart in rawParts)
        {
            string decoded;
            try { decoded = Uri.UnescapeDataString(rawPart); }
            catch (UriFormatException) { throw InvalidPackage(); }
            if (decoded.Length == 0 || decoded.Contains('/') || decoded.Contains('\\') || decoded.Contains(':')
                || decoded.Any(char.IsControl)) throw InvalidPackage();
            decodedParts.Add(decoded.Normalize(NormalizationForm.FormC));
        }

        var stack = new List<string>();
        if (sourcePart.Length != 0)
        {
            var sourceDirectory = sourcePart.Split('/');
            stack.AddRange(sourceDirectory.Take(sourceDirectory.Length - 1));
        }
        foreach (var part in decodedParts)
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (stack.Count == 0) throw InvalidPackage();
                stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(part);
        }
        if (stack.Count == 0) throw InvalidPackage();
        return string.Join("/", stack);
    }

    private static string NormalizeRelationshipPath(string path)
    {
        if (path.StartsWith('/') || path.Contains('\\') || path.Contains(':')) throw InvalidPackage();
        var parts = path.Split('/');
        if (parts.Any(part => part.Length == 0 || part is "." or "..")) throw InvalidPackage();
        return string.Join("/", parts.Select(part => part.Normalize(NormalizationForm.FormC)));
    }

    private static StyleSet ParseStyles(byte[] xml, CancellationToken cancellation)
    {
        using var reader = CreateXmlReader(xml);
        MoveToRoot(reader, WordNs, "styles");
        var styles = new Dictionary<string, StyleInfo>(StringComparer.Ordinal);
        StyleDraft? current = null;
        var styleDepth = -1;
        var globalNumbering = false;
        var globalHidden = false;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.NamespaceURI != WordNs) throw UnsupportedStructure();
                if (reader.LocalName == "style")
                {
                    if (current is not null) throw InvalidPackage();
                    var id = GetWordAttribute(reader, "styleId");
                    var type = GetWordAttribute(reader, "type");
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(type) || id.Length > 256)
                        throw InvalidPackage();
                    var isDefault = IsExplicitOnOff(GetWordAttribute(reader, "default"));
                    current = new(id, type, isDefault);
                    styleDepth = reader.Depth;
                    if (reader.IsEmptyElement)
                    {
                        if (styles.Count >= MaxStyleDefinitions) throw BudgetExceeded();
                        AddStyle(styles, current);
                        current = null;
                        styleDepth = -1;
                    }
                    continue;
                }

                if (current is not null)
                {
                    if (reader.LocalName == "basedOn" && reader.Depth == styleDepth + 1)
                        current.BasedOn = GetWordAttribute(reader, "val");
                    else if (reader.LocalName == "numPr") current.Numbered = true;
                    else if (IsHiddenProperty(reader.LocalName) && IsOnOff(GetWordAttribute(reader, "val"))) current.Hidden = true;
                }
                else
                {
                    if (reader.LocalName == "numPr") globalNumbering = true;
                    else if (IsHiddenProperty(reader.LocalName) && IsOnOff(GetWordAttribute(reader, "val"))) globalHidden = true;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && current is not null
                && reader.Depth == styleDepth && reader.NamespaceURI == WordNs && reader.LocalName == "style")
            {
                if (styles.Count >= MaxStyleDefinitions) throw BudgetExceeded();
                AddStyle(styles, current);
                current = null;
                styleDepth = -1;
            }
            else if ((reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA) && !string.IsNullOrWhiteSpace(reader.Value))
                throw InvalidPackage();
        }
        if (current is not null) throw InvalidPackage();
        return new(styles, globalNumbering, globalHidden);
    }

    private static void AddStyle(Dictionary<string, StyleInfo> styles, StyleDraft draft)
    {
        if (!styles.TryAdd(draft.Id, new(draft.Id, draft.Type, draft.BasedOn, draft.Numbered, draft.Hidden, draft.IsDefault)))
            throw InvalidPackage();
    }

    private static void ValidateStyleUsage(List<StyleUse> uses, StyleSet styles, CancellationToken cancellation)
    {
        if (styles.GlobalNumbering || styles.GlobalHidden) throw UnsupportedStructure();
        var validatedChains = new HashSet<(string ExpectedType, string Id)>();
        var usesImplicitParagraphStyle = uses.Any(use => use.ParagraphStyle is null);
        if (usesImplicitParagraphStyle)
        {
            // A paragraph with no explicit pStyle inherits the paragraph default. Validate
            // those defaults once, not once per paragraph. Chain memoization below also makes
            // overlapping basedOn paths linear in the number of distinct styles.
            foreach (var defaultStyle in styles.Styles.Values.Where(style => style.Type == "paragraph" && style.IsDefault))
            {
                cancellation.ThrowIfCancellationRequested();
                ValidateStyleChain(defaultStyle.Id, "paragraph", styles, validatedChains, cancellation);
            }
        }

        foreach (var use in uses)
        {
            cancellation.ThrowIfCancellationRequested();
            if (use.DirectNumbering || use.DirectHidden) throw UnsupportedStructure();
            if (use.ParagraphStyle is not null)
                ValidateStyleChain(use.ParagraphStyle, "paragraph", styles, validatedChains, cancellation);
            foreach (var runStyle in use.CharacterStyles)
                ValidateStyleChain(runStyle, "character", styles, validatedChains, cancellation);
        }
    }

    private static void ValidateStyleChain(string id, string expectedType, StyleSet styles,
        HashSet<(string ExpectedType, string Id)> validatedChains, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (validatedChains.Contains((expectedType, id))) return;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var chain = new List<StyleInfo>();
        var current = id;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (validatedChains.Contains((expectedType, current))) break;
            if (!visited.Add(current) || !styles.Styles.TryGetValue(current, out var style)) throw UnsupportedStructure();
            if (style.Type != expectedType) throw UnsupportedStructure();
            if (style.Numbered || style.Hidden) throw UnsupportedStructure();
            chain.Add(style);
            if (style.BasedOn is null) break;
            current = style.BasedOn;
        }

        foreach (var style in chain) validatedChains.Add((expectedType, style.Id));
    }

    private static BodyParse ParseMainDocument(byte[] xml, CancellationToken cancellation)
    {
        using var reader = CreateXmlReader(xml);
        var blocks = new List<DocumentDocxBlock>();
        var styleUses = new List<StyleUse>();
        ParseMainDocument(reader, new BodySink(MaxParagraphs, (block, use) => { blocks.Add(block); styleUses.Add(use); }), cancellation);
        return new(blocks, styleUses);
    }

    private static void ParseMainDocument(XmlReader reader, BodySink sink, CancellationToken cancellation)
    {
        MoveToRoot(reader, WordNs, "document");
        var foundBody = false;
        var nextTableOrdinal = 0;
        var rootDepth = reader.Depth;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == rootDepth + 1)
            {
                if (reader.NamespaceURI != WordNs || reader.LocalName != "body") throw UnsupportedStructure();
                if (foundBody) throw InvalidPackage();
                foundBody = true;
                ParseBody(reader, sink, ref nextTableOrdinal, cancellation);
            }
            else if (IsNonWhitespaceText(reader)) throw InvalidPackage();
        }
        if (!foundBody) throw InvalidPackage();
    }

    private static void ParseBody(XmlReader reader, BodySink sink,
        ref int nextTableOrdinal, CancellationToken cancellation)
    {
        var depth = reader.Depth;
        var paragraphOrdinal = 0;
        if (reader.IsEmptyElement) return;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) return;
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1)
            {
                RequireWordElement(reader);
                switch (reader.LocalName)
                {
                    case "p": AddParagraph(reader, sink, checked(++paragraphOrdinal), null, null, null, cancellation); break;
                    case "tbl": ParseTable(reader, sink, ref nextTableOrdinal, cancellation); break;
                    case "sectPr": SkipNonContentElement(reader, cancellation); break;
                    default: throw UnsupportedStructure();
                }
            }
            else if (IsNonWhitespaceText(reader)) throw InvalidPackage();
        }
        throw InvalidPackage();
    }

    private static void ParseTable(XmlReader reader, BodySink sink,
        ref int nextTableOrdinal, CancellationToken cancellation)
    {
        var tableOrdinal = checked(++nextTableOrdinal);
        var depth = reader.Depth;
        var rowOrdinal = 0;
        if (reader.IsEmptyElement) return;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) return;
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1)
            {
                RequireWordElement(reader);
                if (reader.LocalName == "tr")
                    ParseRow(reader, tableOrdinal, checked(++rowOrdinal), sink, ref nextTableOrdinal, cancellation);
                else if (reader.LocalName is "tblPr" or "tblGrid") SkipNonContentElement(reader, cancellation);
                else throw UnsupportedStructure();
            }
            else if (IsNonWhitespaceText(reader)) throw InvalidPackage();
        }
        throw InvalidPackage();
    }

    private static void ParseRow(XmlReader reader, int tableOrdinal, int rowOrdinal, BodySink sink, ref int nextTableOrdinal, CancellationToken cancellation)
    {
        var depth = reader.Depth;
        var cellOrdinal = 0;
        if (reader.IsEmptyElement) return;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) return;
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1)
            {
                RequireWordElement(reader);
                if (reader.LocalName == "tc")
                    ParseCell(reader, tableOrdinal, rowOrdinal, checked(++cellOrdinal), sink, ref nextTableOrdinal, cancellation);
                else if (reader.LocalName == "trPr") SkipNonContentElement(reader, cancellation);
                else throw UnsupportedStructure();
            }
            else if (IsNonWhitespaceText(reader)) throw InvalidPackage();
        }
        throw InvalidPackage();
    }

    private static void ParseCell(XmlReader reader, int tableOrdinal, int rowOrdinal, int cellOrdinal, BodySink sink, ref int nextTableOrdinal, CancellationToken cancellation)
    {
        var depth = reader.Depth;
        var paragraphOrdinal = 0;
        if (reader.IsEmptyElement) return;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) return;
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1)
            {
                RequireWordElement(reader);
                switch (reader.LocalName)
                {
                    case "p": AddParagraph(reader, sink, checked(++paragraphOrdinal), tableOrdinal, rowOrdinal, cellOrdinal, cancellation); break;
                    case "tbl": ParseTable(reader, sink, ref nextTableOrdinal, cancellation); break;
                    case "tcPr": SkipNonContentElement(reader, cancellation); break;
                    default: throw UnsupportedStructure();
                }
            }
            else if (IsNonWhitespaceText(reader)) throw InvalidPackage();
        }
        throw InvalidPackage();
    }

    private static void AddParagraph(XmlReader reader, BodySink sink,
        int paragraphOrdinal, int? tableOrdinal, int? rowOrdinal, int? cellOrdinal, CancellationToken cancellation)
    {
        if (sink.Count >= sink.Maximum) throw BudgetExceeded();
        var paragraph = ParseParagraph(reader, cancellation);
        sink.Add(new(sink.Count + 1, tableOrdinal is null ? "paragraph" : "table_cell_paragraph", paragraphOrdinal,
            tableOrdinal, rowOrdinal, cellOrdinal, paragraph.Text), paragraph.StyleUse);
    }

    private static ParsedParagraph ParseParagraph(XmlReader reader, CancellationToken cancellation)
    {
        var startDepth = reader.Depth;
        var builder = new StringBuilder();
        var characterStyles = new HashSet<string>(StringComparer.Ordinal);
        string? paragraphStyle = null;
        var directNumbering = false;
        var directHidden = false;
        var propertyDepths = new Stack<int>();
        var elementNames = new Dictionary<int, string> { [startDepth] = "p" };
        var textDepth = -1;

        if (reader.IsEmptyElement) return new("", new(null, [], false, false));
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.Depth == textDepth) textDepth = -1;
                if (propertyDepths.Count > 0 && reader.Depth == propertyDepths.Peek()) propertyDepths.Pop();
                elementNames.Remove(reader.Depth);
                if (reader.Depth == startDepth) return new(builder.ToString(),
                    new(paragraphStyle, characterStyles.Order(StringComparer.Ordinal).ToList(), directNumbering, directHidden));
                continue;
            }

            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.NamespaceURI != WordNs) throw UnsupportedStructure();
                var local = reader.LocalName;
                if (IsUnsupportedBodyElement(local)) throw UnsupportedStructure();
                var parent = elementNames.TryGetValue(reader.Depth - 1, out var parentName) ? parentName : null;
                if (!IsAllowedParagraphElement(local, parent, propertyDepths.Count > 0)) throw UnsupportedStructure();
                if (!reader.IsEmptyElement) elementNames[reader.Depth] = local;

                if (local is "pPr" or "rPr")
                {
                    if (reader.IsEmptyElement) continue;
                    propertyDepths.Push(reader.Depth);
                    continue;
                }
                if (local == "pStyle")
                {
                    if (propertyDepths.Count == 0 || propertyDepths.Peek() >= reader.Depth) throw InvalidPackage();
                    var value = GetWordAttribute(reader, "val");
                    if (string.IsNullOrWhiteSpace(value) || paragraphStyle is not null) throw InvalidPackage();
                    paragraphStyle = value;
                    continue;
                }
                if (local == "rStyle")
                {
                    if (propertyDepths.Count == 0 || propertyDepths.Peek() >= reader.Depth) throw InvalidPackage();
                    var value = GetWordAttribute(reader, "val");
                    if (string.IsNullOrWhiteSpace(value)) throw InvalidPackage();
                    if (characterStyles.Add(value) && characterStyles.Count > MaxUniqueCharacterStylesPerParagraph)
                        throw BudgetExceeded();
                    continue;
                }
                if (local == "numPr") { directNumbering = true; continue; }
                if (IsHiddenProperty(local) && IsOnOff(GetWordAttribute(reader, "val"))) directHidden = true;

                if (local == "t")
                {
                    if (textDepth >= 0) throw InvalidPackage();
                    textDepth = reader.Depth;
                    if (reader.IsEmptyElement) textDepth = -1;
                    continue;
                }
                if (local is "tab" or "br" or "cr")
                {
                    if (propertyDepths.Count == 0) builder.Append(local == "tab" ? '\t' : '\n');
                    continue;
                }
                if (local is "p" or "r" or "hyperlink" or "proofErr" or "bookmarkStart" or "bookmarkEnd"
                    or "permStart" or "permEnd" or "sectPr" or "lastRenderedPageBreak") continue;

                if (propertyDepths.Count > 0) continue;
                throw UnsupportedStructure();
            }

            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                if (textDepth >= 0) builder.Append(reader.Value);
                else if (propertyDepths.Count > 0 && string.IsNullOrWhiteSpace(reader.Value)) { }
                else if (!string.IsNullOrWhiteSpace(reader.Value)) throw InvalidPackage();
            }
        }
        throw InvalidPackage();
    }

    private static bool IsAllowedParagraphElement(string local, string? parent, bool insideProperties)
    {
        if (local == "pPr") return parent == "p" && !insideProperties;
        if (local == "rPr") return parent is "r" or "pPr";
        if (local == "pStyle") return parent == "pPr";
        if (local == "rStyle") return parent == "rPr";
        if (local == "sectPr") return parent == "pPr";
        if (local is "t" or "tab" or "br" or "cr" or "lastRenderedPageBreak")
            return parent == "r" && !insideProperties;
        if (insideProperties && (local is "p" or "r" or "hyperlink" or "proofErr" or "bookmarkStart" or "bookmarkEnd"
            or "permStart" or "permEnd")) return false;
        if (insideProperties) return true;
        return local switch
        {
            "r" => parent is "p" or "hyperlink",
            "hyperlink" => parent == "p",
            "proofErr" or "bookmarkStart" or "bookmarkEnd" or "permStart" or "permEnd" => parent == "p",
            _ => false
        };
    }

    private static void SkipNonContentElement(XmlReader reader, CancellationToken cancellation)
    {
        var startDepth = reader.Depth;
        if (reader.IsEmptyElement) return;
        while (reader.Read())
        {
            CheckXmlDepth(reader);
            cancellation.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == startDepth) return;
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.NamespaceURI != WordNs || IsUnsupportedBodyElement(reader.LocalName)) throw UnsupportedStructure();
                if (reader.LocalName is "headerReference" or "footerReference" or "footnoteReference" or "endnoteReference")
                    throw UnsupportedStructure();
            }
            else if ((reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA) && !string.IsNullOrWhiteSpace(reader.Value))
                throw UnsupportedStructure();
        }
        throw InvalidPackage();
    }

    private static bool IsUnsupportedBodyElement(string localName) => localName is
        "ins" or "del" or "moveFrom" or "moveTo" or "moveFromRangeStart" or "moveFromRangeEnd"
        or "moveToRangeStart" or "moveToRangeEnd" or "fldChar" or "fldSimple" or "instrText" or "delInstrText"
        or "altChunk" or "drawing" or "pict" or "object" or "OLEObject" or "txbxContent" or "subDoc"
        or "footnoteReference" or "endnoteReference" or "commentReference" or "commentRangeStart" or "commentRangeEnd"
        or "customXmlInsRangeStart" or "customXmlInsRangeEnd" or "customXmlDelRangeStart" or "customXmlDelRangeEnd"
        or "customXmlMoveFromRangeStart" or "customXmlMoveFromRangeEnd" or "customXmlMoveToRangeStart" or "customXmlMoveToRangeEnd"
        or "sdt" or "sdtContent" or "sdtPr" or "customXml" or "smartTag" or "sym" or "ptab"
        or "AlternateContent" or "Choice" or "Fallback" or "headerReference" or "footerReference";

    private static bool IsHiddenProperty(string localName) => localName is "vanish" or "specVanish" or "webHidden";

    private static bool IsOnOff(string? value) => value is null
        || !(value.Equals("0", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase)
            || value.Equals("off", StringComparison.OrdinalIgnoreCase)
            || value.Equals("no", StringComparison.OrdinalIgnoreCase));

    private static bool IsExplicitOnOff(string? value) => value is not null
        && !value.Equals("0", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("false", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("off", StringComparison.OrdinalIgnoreCase)
        && !value.Equals("no", StringComparison.OrdinalIgnoreCase);

    private static string? GetWordAttribute(XmlReader reader, string localName) => reader.GetAttribute(localName, WordNs);

    private static bool IsValidExtractedText(string text)
    {
        var position = 0;
        while (position < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(position), out var rune, out var consumed) != System.Buffers.OperationStatus.Done
                || Rune.IsControl(rune) && rune.Value is not (9 or 10 or 13)) return false;
            position += consumed;
        }
        return true;
    }

    private static List<DocumentSegment> Project(DocumentCorpusSpec spec, DocumentDocxReport report,
        CancellationToken cancellation)
    {
        var segments = new List<DocumentSegment>();
        long totalBytes = 0;
        foreach (var block in report.Blocks)
        {
            cancellation.ThrowIfCancellationRequested();
            byte[] blockBytes;
            try { blockBytes = StrictUtf8.GetBytes(block.Text); }
            catch (EncoderFallbackException) { throw InvalidPackage(); }
            totalBytes = checked(totalBytes + blockBytes.Length);
            if (totalBytes > spec.MaxTotalBytes) throw BudgetExceeded();
            foreach (var segment in BlockSegments(block, blockBytes, spec.MaxSegmentBytes, cancellation))
            {
                if (segments.Count >= spec.MaxSegments) throw BudgetExceeded();
                segments.Add(segment with { Number = segments.Count });
            }
        }
        return segments;
    }

    private static IEnumerable<DocumentSegment> BlockSegments(DocumentDocxBlock block, byte[] blockBytes, int maxSegmentBytes,
        CancellationToken cancellation)
    {
        if (blockBytes.Length == 0) yield break;
        var blockSha256 = Convert.ToHexString(SHA256.HashData(blockBytes)).ToLowerInvariant();
        var offset = 0;
        while (offset < blockBytes.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var length = FindUtf8ChunkLength(blockBytes, offset, maxSegmentBytes);
            if (length <= 0) throw InvalidPackage();
            string text;
            try { text = StrictUtf8.GetString(blockBytes, offset, length); }
            catch (DecoderFallbackException) { throw InvalidPackage(); }
            var locator = new DocumentDocxLocator(MainPart, block.BlockOrdinal, block.Kind,
                block.ParagraphOrdinal, block.TableOrdinal, block.RowOrdinal, block.CellOrdinal,
                blockSha256, offset, length);
            yield return new("", 0, text, new(0, 0, null) { Docx = locator },
                Convert.ToHexString(SHA256.HashData(blockBytes.AsSpan(offset, length))).ToLowerInvariant(), "");
            offset += length;
        }
    }

    private static int FindUtf8ChunkLength(byte[] bytes, int offset, int maximumBytes)
    {
        var position = offset;
        var span = bytes.AsSpan();
        while (position < bytes.Length)
        {
            var status = Rune.DecodeFromUtf8(span[position..], out _, out var consumed);
            if (status != System.Buffers.OperationStatus.Done) throw InvalidPackage();
            if (position - offset + consumed > maximumBytes) break;
            position += consumed;
        }
        return position - offset;
    }

    private static DocumentDocxOrigin Origin(string sourceId, string unitPath, DocumentDocxReport report)
    {
        var stableResourceId = Wire.Id("document-source-unit/1", sourceId, unitPath);
        return new(stableResourceId, Wire.Id(stableResourceId, report.SourceSha256, report.Extractor),
            report.Extractor, Wire.Hash(Wire.Encode(report)), report.Blocks.Count);
    }

    private static XmlReader CreateXmlReader(byte[] bytes)
    {
        if (bytes.Length > MaxXmlPartBytes) throw BudgetExceeded();
        return CreateXmlReader(new MemoryStream(bytes, writable: false), MaxXmlCharacters);
    }

    private static XmlReader CreateXmlReader(Stream xml, long maxCharacters)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = maxCharacters,
            MaxCharactersFromEntities = 0,
            IgnoreComments = false,
            IgnoreWhitespace = false,
            CheckCharacters = true,
            CloseInput = true
        };
        return XmlReader.Create(xml, settings);
    }

    private static void MoveToRoot(XmlReader reader, string namespaceUri, string localName)
    {
        if (reader.MoveToContent() != XmlNodeType.Element || reader.NamespaceURI != namespaceUri || reader.LocalName != localName)
            throw InvalidPackage();
    }

    private static void CheckXmlDepth(XmlReader reader)
    {
        if (reader.Depth > MaxXmlDepth) throw BudgetExceeded();
    }

    private static void RequireWordElement(XmlReader reader)
    {
        if (reader.NamespaceURI != WordNs) throw UnsupportedStructure();
    }

    private static bool IsNonWhitespaceText(XmlReader reader) =>
        (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)
        && !string.IsNullOrWhiteSpace(reader.Value);

    private static PackageFailure InvalidPackage() => new("DOCX_INVALID_PACKAGE");
    private static PackageFailure UnsupportedStructure() => new("DOCX_UNSUPPORTED_STRUCTURE");
    private static PackageFailure BudgetExceeded() => new("DOCX_BUDGET_EXCEEDED");

    private sealed class BodySink(int maximum, Action<DocumentDocxBlock, StyleUse> add)
    {
        internal int Maximum => maximum;
        internal int Count { get; private set; }
        internal void Add(DocumentDocxBlock block, StyleUse use) { Count++; add(block, use); }
    }
    private sealed record ParsedPackage(List<DocumentDocxBlock> Blocks);
    private sealed record RelationshipSummary(bool RootHasDocxMainDocument);
    private sealed record BodyParse(List<DocumentDocxBlock> Blocks, List<StyleUse> StyleUses);
    private sealed record ParsedParagraph(string Text, StyleUse StyleUse);
    private sealed record StyleUse(string? ParagraphStyle, List<string> CharacterStyles, bool DirectNumbering, bool DirectHidden);
    private sealed record StyleSet(Dictionary<string, StyleInfo> Styles, bool GlobalNumbering, bool GlobalHidden);
    private sealed record StyleInfo(string Id, string Type, string? BasedOn, bool Numbered, bool Hidden, bool IsDefault);

    private sealed class StyleDraft(string id, string type, bool isDefault)
    {
        internal string Id { get; } = id;
        internal string Type { get; } = type;
        internal bool IsDefault { get; } = isDefault;
        internal string? BasedOn { get; set; }
        internal bool Numbered { get; set; }
        internal bool Hidden { get; set; }
    }

    private sealed class PackageFailure(string code) : Exception
    {
        internal string Code { get; } = code;
    }
}
