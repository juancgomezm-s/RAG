using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

/// <summary>
/// Deterministic local parser for the deliberately small UTF-8, comma-delimited CSV subset.
/// It treats every cell as literal text and never evaluates spreadsheet formulas.
/// </summary>
internal static class DocumentCsvExtraction
{
    internal const string Extractor = "csv-utf8-header/1";
    internal const string Version = "document-csv-corpus/1";

    private const int MaxSourceBytes = 1024 * 1024;
    private const int MaxDataRows = 5000;
    private const int MaxColumns = 64;
    private const int MaxHeaderCharacters = 256;
    private const int MaxSegmentBytes = 8192;
    private const int MaxTotalBytes = 4 * 1024 * 1024;
    // One field of a small file may use the whole file; the row limit rejects it later with the same code.
    private const int MaxFieldCharacters = MaxSourceBytes;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string? ValidateContent(ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
    {
        try
        {
            _ = Parse(bytes, cancellation);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (CsvFailure failure) { return failure.Code; }
        catch (DecoderFallbackException) { return "CSV_UNSUPPORTED_ENCODING"; }
        catch (OverflowException) { return "CSV_BUDGET_EXCEEDED"; }
    }

    internal static DocumentCsvExtractionResult Extract(string sourceId, string unitPath,
        ReadOnlyMemory<byte> verifiedBytes, string expectedSourceSha256,
        DocumentCorpusSpec spec, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var sourceMismatch = Unsupported("CSV_SOURCE_HASH_MISMATCH");
        if (spec is null || spec.XlsxExtractor is not null) return Unsupported("CSV_INVALID_FORMAT");
        if (verifiedBytes.Length > MaxSourceBytes || verifiedBytes.Length > spec.MaxFileBytes)
            return Unsupported("CSV_BUDGET_EXCEEDED");
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrEmpty(unitPath)
            || spec.CsvExtractor != Extractor || spec.PdfExtractor is not null
            || spec.DocxExtractor is not null || !Paths.SafeRelative(unitPath)
            || !unitPath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            || spec.Units is not { Count: 1 } || !StringComparer.Ordinal.Equals(spec.Units[0], unitPath))
            return Unsupported("CSV_INVALID_FORMAT");

        if (!IsLowerSha256(expectedSourceSha256)) return sourceMismatch;

        string sourceSha256;
        try { sourceSha256 = Convert.ToHexString(SHA256.HashData(verifiedBytes.Span)).ToLowerInvariant(); }
        catch (ArgumentException) { return sourceMismatch; }
        if (!StringComparer.Ordinal.Equals(sourceSha256, expectedSourceSha256)) return sourceMismatch;

        if (spec.MaxSegmentBytes is < 1 or > MaxSegmentBytes || spec.MaxSegments is < 1 or > MaxDataRows
            || spec.MaxTotalBytes is < 1 or > MaxTotalBytes)
            return Unsupported("CSV_BUDGET_EXCEEDED");

        try
        {
            cancellation.ThrowIfCancellationRequested();
            var document = Parse(verifiedBytes, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var headerSha256 = HashArray(document.Header);
            var rowHashes = new List<string>(document.Rows.Count);
            var segments = new List<DocumentSegment>(document.Rows.Count);
            long totalBytes = 0;

            for (var index = 0; index < document.Rows.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (segments.Count >= spec.MaxSegments) throw BudgetExceeded();

                var (segment, textBytes, rowSha256) = RowSegment(document.Header, headerSha256, document.Rows[index], index + 2,
                    segments.Count, spec.MaxSegmentBytes);
                totalBytes = checked(totalBytes + textBytes);
                if (totalBytes > spec.MaxTotalBytes) throw BudgetExceeded();
                rowHashes.Add(rowSha256);
                segments.Add(segment);
            }

            var report = new CsvExtractionReport(Extractor, sourceSha256, headerSha256, rowHashes);
            var stableResourceId = Wire.Id("document-source-unit/1", sourceId, unitPath);
            var origin = new DocumentCsvOrigin(stableResourceId,
                Wire.Id(stableResourceId, sourceSha256, Extractor), Extractor, Wire.Hash(Wire.Encode(report)),
                document.Rows.Count, document.Header.Count, headerSha256);
            var state = segments.Count == 0 ? DocumentTextState.Empty : DocumentTextState.Ready;
            return new(state, segments, origin, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (CsvFailure failure) { return Unsupported(failure.Code); }
        catch (OverflowException) { return Unsupported("CSV_BUDGET_EXCEEDED"); }
        catch (DecoderFallbackException) { return Unsupported("CSV_UNSUPPORTED_ENCODING"); }
    }

    private static ParsedCsv Parse(ReadOnlyMemory<byte> input, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (input.Length > MaxSourceBytes) throw BudgetExceeded();
        if (input.Length == 0) throw InvalidFormat();

        var bytes = input.Span;
        if (HasUnsupportedBom(bytes)) throw UnsupportedEncoding();
        var start = bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        if (start == bytes.Length) throw InvalidFormat();

        string source;
        try { source = StrictUtf8.GetString(bytes[start..]); }
        catch (DecoderFallbackException) { throw UnsupportedEncoding(); }

        var rows = ParseRecords(source, cancellation);
        if (rows.Count == 0) throw InvalidFormat();

        var header = rows[0];
        ValidateHeader(header, cancellation);

        if (rows.Count - 1 > MaxDataRows) throw BudgetExceeded();
        for (var index = 1; index < rows.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (rows[index].Count != header.Count) throw InvalidFormat();
        }

        return new(header, rows.Skip(1).ToList());
    }

    private static List<List<string>> ParseRecords(string source, CancellationToken cancellation)
    {
        var records = new List<List<string>>();
        var reader = new RecordReader(new StringReader(source), cancellation);
        while (reader.Next() is { } record)
        {
            records.Add(record);
            if (records.Count > MaxDataRows + 1) throw BudgetExceeded();
        }
        return records;
    }

    /// <summary>Reads one record at a time and tracks its byte position, so a file never has to fit in memory.</summary>
    private sealed class RecordReader(TextReader source, CancellationToken cancellation)
    {
        private readonly char[] _buffer = new char[32 * 1024];
        private int _position, _length;
        private bool _ended;

        /// <summary>UTF-8 bytes consumed so far; strict decoding makes the count exact.</summary>
        internal long Offset { get; private set; }

        private int Peek()
        {
            if (_position == _length)
            {
                if (_ended) return -1;
                cancellation.ThrowIfCancellationRequested();
                _length = source.ReadBlock(_buffer, 0, _buffer.Length);
                _position = 0;
                if (_length == 0) { _ended = true; return -1; }
            }
            return _buffer[_position];
        }

        private int Read()
        {
            var value = Peek();
            if (value < 0) return -1;
            _position++;
            Offset += value < 0x80 ? 1 : value < 0x800 || char.IsSurrogate((char)value) ? 2 : 3;
            return value;
        }

        internal List<string>? Next()
        {
            var fields = new List<string>(8);
            var field = new StringBuilder();
            var state = FieldState.Start;
            var touched = false;

            void AddField()
            {
                fields.Add(field.ToString());
                if (fields.Count > MaxColumns) throw BudgetExceeded();
                field.Clear();
                state = FieldState.Start;
            }

            while (true)
            {
                var next = Read();
                if (next < 0) break;
                var value = (char)next;
                if (field.Length > MaxFieldCharacters) throw BudgetExceeded();
                if (state == FieldState.Quoted)
                {
                    if (value == '"')
                    {
                        if (Peek() == '"') { field.Append('"'); Read(); }
                        else state = FieldState.AfterQuote;
                        continue;
                    }
                    if (value == '\n') { field.Append('\n'); continue; }
                    if (value == '\r')
                    {
                        if (Peek() != '\n') throw InvalidFormat();
                        field.Append('\n');
                        Read();
                        continue;
                    }
                    if (!IsAllowedFieldCharacter(value)) throw InvalidFormat();
                    field.Append(value);
                    continue;
                }
                if (value is '\r' or '\n')
                {
                    if (value == '\r')
                    {
                        if (Peek() != '\n') throw InvalidFormat();
                        Read();
                    }
                    AddField();
                    return fields;
                }
                if (state == FieldState.AfterQuote)
                {
                    if (value == ',') { AddField(); touched = true; continue; }
                    throw InvalidFormat();
                }
                if (value == ',') { AddField(); touched = true; continue; }
                if (state == FieldState.Start && value == '"')
                {
                    state = FieldState.Quoted;
                    touched = true;
                    continue;
                }
                if (value == '"' || !IsAllowedFieldCharacter(value)) throw InvalidFormat();
                field.Append(value);
                state = FieldState.Unquoted;
                touched = true;
            }

            cancellation.ThrowIfCancellationRequested();
            if (state == FieldState.Quoted) throw InvalidFormat();
            if (!touched && fields.Count == 0 && field.Length == 0 && state == FieldState.Start) return null;
            AddField();
            return fields;
        }
    }

    private static void ValidateHeader(List<string> header, CancellationToken cancellation)
    {
        if (header.Count is < 1 or > MaxColumns) throw BudgetExceeded();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in header)
        {
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(name)) throw InvalidFormat();
            if (CharacterCount(name) > MaxHeaderCharacters) throw BudgetExceeded();
            if (!names.Add(name)) throw InvalidFormat();
        }
    }

    private static (DocumentSegment Segment, int Bytes, string RowSha256) RowSegment(List<string> header, string headerSha256,
        List<string> row, int ordinal, int number, int maxSegmentBytes)
    {
        var text = RenderRow(header, row);
        byte[] textBytes;
        try { textBytes = StrictUtf8.GetBytes(text); }
        catch (EncoderFallbackException) { throw InvalidFormat(); }
        if (textBytes.Length > maxSegmentBytes) throw BudgetExceeded();
        var rowSha256 = HashArray(row);
        var locator = new DocumentCsvLocator(ordinal, 1, header.Count, headerSha256, rowSha256, 0, textBytes.Length);
        return (new("", number, text, new(0, 0, null) { Csv = locator },
            Convert.ToHexString(SHA256.HashData(textBytes)).ToLowerInvariant(), ""), textBytes.Length, rowSha256);
    }

    private static DocumentCsvOrigin PartOrigin(string sourceId, string unitPath, string sourceSha256, string headerSha256,
        List<string> rowHashes, int totalRows, int columns)
    {
        var stable = Wire.Id("document-source-unit/1", sourceId, unitPath);
        return new(stable, Wire.Id(stable, sourceSha256, Extractor), Extractor,
            Wire.Hash(Wire.Encode(new CsvExtractionReport(Extractor, sourceSha256, headerSha256, rowHashes))), totalRows, columns, headerSha256);
    }

    private static RecordReader OpenRecords(Stream stream, out long bom, CancellationToken cancellation)
    {
        var head = new byte[4];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        var bytes = head.AsSpan(0, read);
        if (HasUnsupportedBom(bytes)) throw UnsupportedEncoding();
        bom = bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        if (read <= bom) throw InvalidFormat();
        stream.Position = bom;
        return new(new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: false, 128 * 1024, leaveOpen: true), cancellation);
    }

    /// <summary>Reads a file of any admitted size row by row. Every part records the byte range of its rows.</summary>
    internal static void ReadParts(Stream stream, string unitPath, Func<string> partSource, string sourceSha256, DocumentLargeTotals? totals,
        Action<DocumentPart> emit, CancellationToken cancellation)
    {
        var ordinal = 1;
        try
        {
            var records = OpenRecords(stream, out var bom, cancellation);
            var header = records.Next() ?? throw InvalidFormat();
            ValidateHeader(header, cancellation);
            var headerSha256 = HashArray(header);
            var segments = new List<DocumentSegment>();
            var hashes = new List<string>();
            var start = bom + records.Offset;
            var text = 0;
            void Flush()
            {
                if (segments.Count == 0) return;
                var end = bom + records.Offset;
                emit(new(0, start, end - start, 0, segments)
                { Csv = PartOrigin(partSource(), unitPath, sourceSha256, headerSha256, hashes, totals?.Rows ?? ordinal - 1, header.Count) });
                start = end;
                segments = [];
                hashes = [];
                text = 0;
            }
            while (records.Next() is { } row)
            {
                ordinal++;
                if (row.Count != header.Count) throw InvalidFormat();
                var (segment, bytes, hash) = RowSegment(header, headerSha256, row, ordinal, segments.Count, MaxSegmentBytes);
                segments.Add(segment);
                hashes.Add(hash);
                text += bytes;
                if (segments.Count >= DocumentLargeExtraction.PartFragments || text >= DocumentLargeExtraction.PartBytes) Flush();
            }
            Flush();
        }
        catch (CsvFailure failure)
        {
            throw new DocumentUnreadableException(failure.Code, DocumentLargeExtraction.Reason(failure.Code) + $" Revisa la fila {ordinal + (ordinal == 1 ? 0 : 1)}.");
        }
        catch (Exception exception) when (exception is DecoderFallbackException or OverflowException)
        { throw new DocumentUnreadableException("CSV_UNSUPPORTED_ENCODING", DocumentLargeExtraction.Reason("CSV_UNSUPPORTED_ENCODING")); }
    }

    /// <summary>Reads again only the rows of one stored part, to check a citation against the original file.</summary>
    internal static DocumentPart ReadPart(Stream stream, string unitPath, string sourceId, string sourceSha256, DocumentCorpusPart part,
        int firstRow, int totalRows, CancellationToken cancellation)
    {
        try
        {
            var header = OpenRecords(stream, out _, cancellation).Next() ?? throw InvalidFormat();
            ValidateHeader(header, cancellation);
            if (part.Start < 0 || part.Length is < 1 or > 64 * 1024 * 1024 || part.Start > stream.Length - part.Length) throw InvalidFormat();
            var window = new byte[part.Length];
            stream.Position = part.Start;
            stream.ReadExactly(window);
            var records = new RecordReader(new StringReader(StrictUtf8.GetString(window)), cancellation);
            var headerSha256 = HashArray(header);
            var segments = new List<DocumentSegment>();
            var hashes = new List<string>();
            while (records.Next() is { } row)
            {
                if (row.Count != header.Count) throw InvalidFormat();
                var (segment, _, hash) = RowSegment(header, headerSha256, row, firstRow + segments.Count, segments.Count, MaxSegmentBytes);
                segments.Add(segment);
                hashes.Add(hash);
            }
            return new(part.Number, part.Start, part.Length, 0, segments)
            { Csv = PartOrigin(sourceId, unitPath, sourceSha256, headerSha256, hashes, totalRows, header.Count) };
        }
        catch (Exception exception) when (exception is CsvFailure or DecoderFallbackException or OverflowException)
        { throw new InvalidOperationException("El original CSV de la biblioteca ya no coincide con la extracción citada."); }
    }

    private static bool IsAllowedFieldCharacter(char value) => value == '\t' || !char.IsControl(value);

    private static int CharacterCount(string value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes()) count++;
        return count;
    }

    private static string RenderRow(IReadOnlyList<string> header, IReadOnlyList<string> values)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < header.Count; index++)
        {
            if (index != 0) builder.Append('\n');
            builder.Append(header[index]).Append(": ").Append(values[index]);
        }
        return builder.ToString();
    }

    private static string HashArray(IReadOnlyList<string> values) => Wire.Hash(Wire.Encode(values));

    private static bool HasUnsupportedBom(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(new byte[] { 0xff, 0xfe }) || bytes.StartsWith(new byte[] { 0xfe, 0xff })
        || bytes.StartsWith(new byte[] { 0x00, 0x00, 0xfe, 0xff })
        || bytes.StartsWith(new byte[] { 0xff, 0xfe, 0x00, 0x00 });

    private static bool IsLowerSha256(string value) => value is { Length: 64 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static DocumentCsvExtractionResult Unsupported(string code) =>
        new(DocumentTextState.UnsupportedCsv, [], null, code);

    private static CsvFailure InvalidFormat() => new("CSV_INVALID_FORMAT");
    private static CsvFailure UnsupportedEncoding() => new("CSV_UNSUPPORTED_ENCODING");
    private static CsvFailure BudgetExceeded() => new("CSV_BUDGET_EXCEEDED");

    private sealed record ParsedCsv(List<string> Header, List<List<string>> Rows);
    private sealed record CsvExtractionReport(string Extractor, string SourceSha256, string HeaderSha256,
        List<string> RowSha256s);
    private enum FieldState { Start, Unquoted, Quoted, AfterQuote }
    private sealed class CsvFailure(string code) : Exception
    {
        internal string Code { get; } = code;
    }
}
