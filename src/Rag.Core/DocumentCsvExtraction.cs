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

                var row = document.Rows[index];
                var text = RenderRow(document.Header, row);
                byte[] textBytes;
                try { textBytes = StrictUtf8.GetBytes(text); }
                catch (EncoderFallbackException) { throw InvalidFormat(); }
                if (textBytes.Length > spec.MaxSegmentBytes) throw BudgetExceeded();
                totalBytes = checked(totalBytes + textBytes.Length);
                if (totalBytes > spec.MaxTotalBytes) throw BudgetExceeded();

                var rowSha256 = HashArray(row);
                rowHashes.Add(rowSha256);
                var locator = new DocumentCsvLocator(index + 2, 1, document.Header.Count,
                    headerSha256, rowSha256, 0, textBytes.Length);
                var segmentSha256 = Convert.ToHexString(SHA256.HashData(textBytes)).ToLowerInvariant();
                segments.Add(new("", segments.Count, text, new(0, 0, null) { Csv = locator },
                    segmentSha256, ""));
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
        if (header.Count is < 1 or > MaxColumns) throw BudgetExceeded();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in header)
        {
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(name)) throw InvalidFormat();
            if (CharacterCount(name) > MaxHeaderCharacters) throw BudgetExceeded();
            if (!names.Add(name)) throw InvalidFormat();
        }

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
        var fields = new List<string>(Math.Min(MaxColumns, 8));
        var field = new StringBuilder();
        var state = FieldState.Start;
        var recordTouched = false;

        void AddField()
        {
            fields.Add(field.ToString());
            if (fields.Count > MaxColumns) throw BudgetExceeded();
            field.Clear();
            state = FieldState.Start;
        }

        void AddRecord()
        {
            AddField();
            records.Add(fields);
            if (records.Count > MaxDataRows + 1) throw BudgetExceeded();
            fields = new List<string>(Math.Min(MaxColumns, 8));
            recordTouched = false;
        }

        for (var index = 0; index < source.Length; index++)
        {
            if ((index & 0x0fff) == 0) cancellation.ThrowIfCancellationRequested();
            var value = source[index];

            if (state == FieldState.Quoted)
            {
                if (value == '"')
                {
                    if (index + 1 < source.Length && source[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else state = FieldState.AfterQuote;
                    continue;
                }
                if (value == '\n') { field.Append('\n'); continue; }
                if (value == '\r')
                {
                    if (index + 1 >= source.Length || source[index + 1] != '\n') throw InvalidFormat();
                    field.Append('\n');
                    index++;
                    continue;
                }
                if (!IsAllowedFieldCharacter(value)) throw InvalidFormat();
                field.Append(value);
                continue;
            }

            if (value == '\r' || value == '\n')
            {
                if (value == '\r')
                {
                    if (index + 1 >= source.Length || source[index + 1] != '\n') throw InvalidFormat();
                    index++;
                }
                AddRecord();
                continue;
            }

            if (state == FieldState.AfterQuote)
            {
                if (value == ',') { AddField(); recordTouched = true; continue; }
                throw InvalidFormat();
            }

            if (value == ',') { AddField(); recordTouched = true; continue; }
            if (state == FieldState.Start && value == '"')
            {
                state = FieldState.Quoted;
                recordTouched = true;
                continue;
            }
            if (value == '"' || !IsAllowedFieldCharacter(value)) throw InvalidFormat();
            field.Append(value);
            state = FieldState.Unquoted;
            recordTouched = true;
        }

        cancellation.ThrowIfCancellationRequested();
        if (state == FieldState.Quoted) throw InvalidFormat();
        if (recordTouched || fields.Count != 0 || field.Length != 0 || state != FieldState.Start)
            AddRecord();
        return records;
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
