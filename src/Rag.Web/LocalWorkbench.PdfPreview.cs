using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Rag.Core;

namespace Rag.Web;

internal sealed record LibraryPdfPreviewBlockView(int Order, string Kind, string Text, int? HeadingLevel);

internal sealed record LibraryPdfPreviewInput(string? RefreshId, string? Path, bool? StructuredPdf,
    int? Page, string? Token);

internal sealed record LibraryPdfPreviewResponse(string RefreshId, string ResourceId, string Path,
    string SourceSha256, string Mode, string Extractor, string ReportSha256, string Token,
    DateTimeOffset ExpiresUtc, bool Reused, int Page, int PageCount, string? Text,
    IReadOnlyList<LibraryPdfPreviewBlockView>? StructuredBlocks, bool DisplayTruncated, int TotalBlocks);

internal sealed record LibraryPdfPreviewApplyLease(
    IReadOnlyDictionary<string, DocumentPdfReport> ReportsByResourceId,
    IReadOnlyDictionary<string, string> ExpectedReportSha256,
    IReadOnlyDictionary<string, LibraryPdfPreviewExpectation> ExpectationsByResourceId,
    LibraryPdfBytesExtractor? Extract)
{
    internal bool HasTokens => ReportsByResourceId.Count > 0;
    internal static LibraryPdfPreviewApplyLease Empty { get; } = new(
        new Dictionary<string, DocumentPdfReport>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, LibraryPdfPreviewExpectation>(StringComparer.Ordinal), null);
}

internal sealed class LibraryPdfPreviewBadRequestException(string message) : ArgumentException(message);
internal sealed class LibraryPdfPreviewTokenException(string code, string message) : InvalidOperationException(message)
{
    internal string Code { get; } = code;
}
internal sealed class LibraryPdfPreviewWorkerUnavailableException()
    : Exception("El worker PDF local no est\u00e1 configurado para previsualizar.");

/// <summary>Bounded, process-local cache for exact PDF reports shown to the operator.</summary>
internal sealed class LibraryPdfPreviewCache
{
    internal const int MaxEntries = 8;
    internal const long MaxJsonBytes = 16L * 1024 * 1024;
    internal static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);

    internal sealed record Entry(string IdentityKey, string Token, string LibraryId, string RefreshId,
        LibraryDocument Document, string Mode, string Extractor, string ReportSha256,
        DocumentPdfReport Report, long JsonBytes, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _byToken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _tokenByIdentity = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly TimeSpan _ttl;
    private long _jsonBytes;

    internal LibraryPdfPreviewCache(TimeProvider? clock = null, TimeSpan? ttl = null)
    {
        _clock = clock ?? TimeProvider.System;
        _ttl = ttl ?? DefaultTtl;
        if (_ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ttl));
    }

    internal DateTimeOffset UtcNow => _clock.GetUtcNow();

    internal bool TryGet(string token, out Entry? entry)
    {
        lock (_gate)
        {
            PruneExpired(_clock.GetUtcNow());
            return _byToken.TryGetValue(token, out entry);
        }
    }

    internal bool TryGetByIdentity(string identityKey, out Entry? entry)
    {
        lock (_gate)
        {
            PruneExpired(_clock.GetUtcNow());
            if (_tokenByIdentity.TryGetValue(identityKey, out var token)
                && _byToken.TryGetValue(token, out entry)) return true;
            entry = null;
            return false;
        }
    }

    internal Entry Add(string identityKey, string libraryId, string refreshId, LibraryDocument document,
        string mode, string extractor, string reportSha256, DocumentPdfReport report, long jsonBytes)
    {
        if (jsonBytes is < 0 or > MaxJsonBytes)
            throw new LibraryPdfPreviewExtractionException();

        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            PruneExpired(now);
            if (_tokenByIdentity.TryGetValue(identityKey, out var existingToken)
                && _byToken.TryGetValue(existingToken, out var existing)) return existing;

            while (_byToken.Count >= MaxEntries || _jsonBytes > MaxJsonBytes - jsonBytes)
                EvictOldest();

            string token;
            do { token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(); }
            while (_byToken.ContainsKey(token));

            var entry = new Entry(identityKey, token, libraryId, refreshId, document, mode, extractor,
                reportSha256, report, jsonBytes, now, now + _ttl);
            _byToken.Add(token, entry);
            _tokenByIdentity[identityKey] = token;
            _jsonBytes = checked(_jsonBytes + jsonBytes);
            return entry;
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        foreach (var token in _byToken.Values.Where(item => item.ExpiresUtc <= now)
                     .Select(item => item.Token).ToArray()) Remove(token);
    }

    private void EvictOldest()
    {
        if (_byToken.Count == 0) throw new LibraryPdfPreviewExtractionException();
        Remove(_byToken.Values.MinBy(item => item.CreatedUtc)!.Token);
    }

    private void Remove(string token)
    {
        if (!_byToken.Remove(token, out var removed)) return;
        if (_tokenByIdentity.TryGetValue(removed.IdentityKey, out var current) && current == token)
            _tokenByIdentity.Remove(removed.IdentityKey);
        _jsonBytes -= removed.JsonBytes;
    }
}

internal sealed partial class LocalWorkbench
{
    private const int PdfPreviewMaxDisplayBlocks = 128;
    private const int PdfPreviewMaxDisplayUtf8Bytes = 64 * 1024;
    private const int PdfPreviewMaxPages = 64;
    private const long PdfPreviewMaxReportUtf8Bytes = 16L * 1024 * 1024;
    private static readonly UTF8Encoding PdfPreviewUtf8 = new(false, true);
    private static readonly string LegacyPdfPreviewExtractor = LocalDoclingWorker.StructuredExtractor[..
        LocalDoclingWorker.StructuredExtractor.LastIndexOf("/structured.", StringComparison.Ordinal)];

    // Internal setter permits the HTTP fixture to advance time without changing the public host API.
    internal LibraryPdfPreviewCache PdfPreviewCache { get; set; } = new();
    private readonly SemaphoreSlim _pdfPreviewExtractionGate = new(1, 1);

    internal Task<LibraryPdfPreviewResponse> PreviewLibraryPdfAsync(LibraryPdfPreviewInput input,
        CancellationToken cancellation)
    {
        if (input is null || string.IsNullOrWhiteSpace(input.RefreshId) || string.IsNullOrWhiteSpace(input.Path)
            || input.StructuredPdf is null || input.Page is null)
            throw new LibraryPdfPreviewBadRequestException("El cuerpo de la vista previa est\u00e1 incompleto.");
        return PreviewLibraryPdfAsync(input.RefreshId, input.Path, input.StructuredPdf.Value,
            input.Page.Value, input.Token, cancellation);
    }

    internal async Task<LibraryPdfPreviewResponse> PreviewLibraryPdfAsync(string refreshId, string path,
        bool structuredPdf, int page, string? token, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ManagesLibrary || _library is null)
            throw new LibraryPdfPreviewNotFoundException();
        if (page is < 1 or > PdfPreviewMaxPages)
            throw new LibraryPdfPreviewBadRequestException("El n\u00famero de p\u00e1gina est\u00e1 fuera del l\u00edmite.");
        if (string.IsNullOrWhiteSpace(refreshId) || refreshId.Length > 128
            || string.IsNullOrWhiteSpace(path) || path.Length > 1024)
            throw new LibraryPdfPreviewBadRequestException("La identidad de la vista previa es inv\u00e1lida.");

        var requestedMode = structuredPdf ? "structured" : "legacy";
        if (token is not null)
        {
            if (token.Length is < 32 or > 128 || !PdfPreviewCache.TryGet(token, out var cached)
                || cached is null || !MatchesRequest(cached, _library, refreshId, path, requestedMode))
                throw StalePreviewToken();
            try { await ValidateCachedPreviewAsync(cached, structuredPdf, cancellation).ConfigureAwait(false); }
            catch (LibraryPdfPreviewStaleException) { throw StalePreviewToken(); }
            return BuildPreviewResponse(cached, page, reused: true);
        }

        if (page != 1)
            throw StalePreviewToken();
        var identityKey = Wire.Id("library-pdf-preview-cache/1", _library, refreshId, path, requestedMode);
        await _pdfPreviewExtractionGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (PdfPreviewCache.TryGetByIdentity(identityKey, out var existing) && existing is not null)
            {
                if (!MatchesRequest(existing, _library, refreshId, path, requestedMode))
                    throw StalePreviewToken();
                try { await ValidateCachedPreviewAsync(existing, structuredPdf, cancellation).ConfigureAwait(false); }
                catch (LibraryPdfPreviewStaleException) { throw StalePreviewToken(); }
                return BuildPreviewResponse(existing, page, reused: true);
            }

            cancellation.ThrowIfCancellationRequested();
            LibraryPdfBytesExtractor extractionCallback = _extractPdfFromBytes
                ?? ((_, _, _, _) => Task.FromException<DocumentPdfReport>(new LibraryPdfPreviewWorkerUnavailableException()));
            var extraction = await _workspace.PreviewLibraryPdfAsync(_library, refreshId, path, structuredPdf,
                extractionCallback, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();

            var document = extraction.Document;
            var report = extraction.Report;
            var effectiveExtractor = document.PdfExtractor ?? LegacyPdfPreviewExtractor;
            var actualMode = effectiveExtractor == LocalDoclingWorker.StructuredExtractor ? "structured"
                : effectiveExtractor == LegacyPdfPreviewExtractor ? "legacy" : null;
            var expectedExtractor = structuredPdf ? LocalDoclingWorker.StructuredExtractor : LegacyPdfPreviewExtractor;
            if (actualMode != requestedMode || effectiveExtractor != expectedExtractor
                || report.Extractor != expectedExtractor || report.SourceSha256 != document.Sha256)
                throw new LibraryPdfPreviewStaleException();

            var reportJson = Wire.Encode(report);
            long reportBytes;
            try { reportBytes = PdfPreviewUtf8.GetByteCount(reportJson); }
            catch (EncoderFallbackException ex) { throw new LibraryPdfPreviewExtractionException(ex); }
            if (reportBytes > PdfPreviewMaxReportUtf8Bytes) throw new LibraryPdfPreviewExtractionException();
            var reportSha256 = Wire.Hash(reportJson);
            var expectation = new LibraryPdfPreviewExpectation(document.ResourceId, document.Sha256,
                actualMode, expectedExtractor, reportSha256);
            ValidatePreviewsOrStale(_library, refreshId, structuredPdf, [expectation], cancellation);
            cancellation.ThrowIfCancellationRequested();

            var entry = PdfPreviewCache.Add(identityKey, _library, refreshId, document,
                actualMode, expectedExtractor, reportSha256, report, reportBytes);
            return BuildPreviewResponse(entry, page, reused: false);
        }
        finally { _pdfPreviewExtractionGate.Release(); }
    }

    internal LibraryPdfPreviewApplyLease PreflightPdfPreviewTokens(LibrarySyncInput input,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var tokens = input.PdfPreviewTokens;
        if (tokens is null || tokens.Count == 0) return LibraryPdfPreviewApplyLease.Empty;
        if (tokens.Count > LibraryPdfPreviewCache.MaxEntries || _library is null || !ManagesLibrary)
            throw new LibraryPdfPreviewBadRequestException("La lista de vistas previas excede el l\u00edmite o la gesti\u00f3n est\u00e1 deshabilitada.");
        if (string.IsNullOrWhiteSpace(input.PreviewId)) throw new LibraryPdfPreviewStaleException();

        var requestedMode = input.StructuredPdf ? "structured" : "legacy";
        var entries = new Dictionary<string, LibraryPdfPreviewCache.Entry>(StringComparer.Ordinal);
        var seenResources = new HashSet<string>(StringComparer.Ordinal);
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in tokens)
        {
            cancellation.ThrowIfCancellationRequested();
            if (item is null || string.IsNullOrWhiteSpace(item.ResourceId) || item.ResourceId.Length > 256
                || string.IsNullOrWhiteSpace(item.Token) || item.Token.Length is < 32 or > 128)
                throw new LibraryPdfPreviewBadRequestException("La lista de tokens contiene una entrada inv\u00e1lida.");
            if (!seenResources.Add(item.ResourceId))
                throw new LibraryPdfPreviewBadRequestException("La lista contiene recursos duplicados.");
            if (!seenTokens.Add(item.Token))
                throw new LibraryPdfPreviewBadRequestException("La lista contiene tokens duplicados.");
            if (!PdfPreviewCache.TryGet(item.Token, out var entry) || entry is null)
                throw StalePreviewToken();
            if (entry.LibraryId == _library && entry.RefreshId == input.PreviewId
                && entry.Document.ResourceId == item.ResourceId && entry.Mode != requestedMode)
                throw new LibraryPdfModeConflictException();
            if (!MatchesSyncRequest(entry, _library, input.PreviewId, requestedMode, item.ResourceId))
                throw StalePreviewToken();
            if (Wire.Hash(Wire.Encode(entry.Report)) != entry.ReportSha256)
                throw StalePreviewToken();
            entries[item.ResourceId] = entry;
        }

        var expectationMap = entries.Values.ToDictionary(entry => entry.Document.ResourceId, entry =>
            new LibraryPdfPreviewExpectation(entry.Document.ResourceId, entry.Document.Sha256,
                entry.Mode, entry.Extractor, entry.ReportSha256), StringComparer.Ordinal);
        try
        {
            ValidatePreviewsOrStale(_library, input.PreviewId!, input.StructuredPdf,
                expectationMap.Values.ToList(), cancellation);
        }
        catch (LibraryPdfPreviewStaleException) { throw StalePreviewToken(); }
        cancellation.ThrowIfCancellationRequested();

        var expectedHashes = entries.ToDictionary(pair => pair.Key, pair => pair.Value.ReportSha256, StringComparer.Ordinal);
        var reports = entries.ToDictionary(pair => pair.Key, pair => pair.Value.Report, StringComparer.Ordinal);
        LibraryPdfBytesExtractor extract = (document, verifiedBytes, extractor, token) =>
            ExtractForApplyAsync(entries, document, verifiedBytes, extractor, token);
        return new(reports, expectedHashes, expectationMap, extract);
    }

    private Task ValidateCachedPreviewAsync(LibraryPdfPreviewCache.Entry entry, bool structuredPdf,
        CancellationToken cancellation)
    {
        if (_library is null) throw new LibraryPdfPreviewStaleException();
        var expectation = new LibraryPdfPreviewExpectation(entry.Document.ResourceId, entry.Document.Sha256,
            entry.Mode, entry.Extractor, entry.ReportSha256);
        ValidatePreviewsOrStale(_library, entry.RefreshId, structuredPdf, [expectation], cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (Wire.Hash(Wire.Encode(entry.Report)) != entry.ReportSha256)
            throw StalePreviewToken();
        return Task.CompletedTask;
    }

    private Task<DocumentPdfReport> ExtractForApplyAsync(
        IReadOnlyDictionary<string, LibraryPdfPreviewCache.Entry> entries,
        LibraryDocument document, byte[] verifiedBytes, string extractor, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (entries.TryGetValue(document.ResourceId, out var entry))
        {
            if (entry.Document.Sha256 != document.Sha256 || entry.Document.Bytes != document.Bytes
                || entry.Extractor != extractor || (document.PdfExtractor ?? LegacyPdfPreviewExtractor) != extractor
                || Convert.ToHexString(SHA256.HashData(verifiedBytes)).ToLowerInvariant() != entry.Document.Sha256
                || Wire.Hash(Wire.Encode(entry.Report)) != entry.ReportSha256)
                throw StalePreviewToken();
            return Task.FromResult(entry.Report);
        }
        if (_extractPdfFromBytes is null) throw new LibraryPdfPreviewWorkerUnavailableException();
        return _extractPdfFromBytes(document, verifiedBytes, extractor, cancellation);
    }

    private void ValidatePreviewsOrStale(string libraryId, string refreshId, bool structuredPdf,
        IReadOnlyList<LibraryPdfPreviewExpectation> expectations, CancellationToken cancellation)
    {
        try { _workspace.ValidateLibraryPdfPreviewTokens(libraryId, refreshId, structuredPdf, expectations, cancellation); }
        catch (LibraryPdfPreviewNotFoundException) { throw new LibraryPdfPreviewStaleException(); }
    }

    private static LibraryPdfPreviewTokenException StalePreviewToken() =>
        new("pdf_preview_stale", "El token de vista previa expir\u00f3 o ya no corresponde; abre una vista previa nueva.");

    private static bool MatchesRequest(LibraryPdfPreviewCache.Entry entry, string libraryId,
        string refreshId, string path, string mode) => entry.LibraryId == libraryId
        && entry.RefreshId == refreshId && entry.Document.Path == path && entry.Mode == mode;

    private static bool MatchesSyncRequest(LibraryPdfPreviewCache.Entry entry, string libraryId,
        string refreshId, string mode, string resourceId) => entry.LibraryId == libraryId
        && entry.RefreshId == refreshId && entry.Mode == mode && entry.Document.ResourceId == resourceId;

    private static LibraryPdfPreviewResponse BuildPreviewResponse(LibraryPdfPreviewCache.Entry entry,
        int pageNumber, bool reused)
    {
        if (entry.Report.Pages is not { Count: >= 1 and <= PdfPreviewMaxPages })
            throw new LibraryPdfPreviewExtractionException();
        var page = entry.Report.Pages.SingleOrDefault(item => item.Page == pageNumber);
        if (page is null) throw new LibraryPdfPreviewBadRequestException("La p\u00e1gina solicitada no existe en el informe.");
        var totalBlocks = page.StructuredBlocks?.Count ?? 0;
        string? text = null;
        IReadOnlyList<LibraryPdfPreviewBlockView>? blocks = null;
        var displayTruncated = false;
        if (entry.Mode == "legacy")
        {
            var clipped = TruncateUtf8(page.Text, PdfPreviewMaxDisplayUtf8Bytes);
            text = clipped.Text;
            displayTruncated = clipped.Truncated;
        }
        else if (page.StructuredBlocks is { } structured)
        {
            var displayed = new List<LibraryPdfPreviewBlockView>(Math.Min(structured.Count, PdfPreviewMaxDisplayBlocks));
            var usedBytes = 0;
            foreach (var block in structured)
            {
                if (displayed.Count >= PdfPreviewMaxDisplayBlocks)
                {
                    displayTruncated = true;
                    break;
                }
                var clipped = TruncateUtf8(block.Text, PdfPreviewMaxDisplayUtf8Bytes - usedBytes);
                if (clipped.Text.Length == 0 && block.Text.Length > 0)
                {
                    displayTruncated = true;
                    break;
                }
                displayed.Add(new(block.Order, block.Kind, clipped.Text, block.HeadingLevel));
                usedBytes = checked(usedBytes + PdfPreviewUtf8.GetByteCount(clipped.Text));
                if (clipped.Truncated)
                {
                    displayTruncated = true;
                    break;
                }
            }
            if (displayed.Count < structured.Count) displayTruncated = true;
            blocks = displayed;
        }
        else
        {
            // A structured report may deliberately omit block spans when attribution is ambiguous.
            // Show its literal page text rather than fabricate structure or return an empty preview.
            var clipped = TruncateUtf8(page.Text, PdfPreviewMaxDisplayUtf8Bytes);
            text = clipped.Text;
            displayTruncated = clipped.Truncated;
        }

        return new(entry.RefreshId, entry.Document.ResourceId, entry.Document.Path, entry.Document.Sha256,
            entry.Mode, entry.Extractor, entry.ReportSha256, entry.Token, entry.ExpiresUtc, reused,
            pageNumber, entry.Report.Pages.Count, text, blocks, displayTruncated, totalBlocks);
    }

    private static (string Text, bool Truncated) TruncateUtf8(string value, int maxBytes)
    {
        var builder = new StringBuilder(Math.Min(value.Length, maxBytes));
        var used = 0;
        var position = 0;
        while (position < value.Length)
        {
            var status = Rune.DecodeFromUtf16(value.AsSpan(position), out var rune, out var consumed);
            if (status != OperationStatus.Done) throw new LibraryPdfPreviewExtractionException();
            var runeBytes = rune.Utf8SequenceLength;
            if (runeBytes > maxBytes - used) return (builder.ToString(), true);
            builder.Append(rune.ToString());
            used += runeBytes;
            position += consumed;
        }
        return (builder.ToString(), false);
    }
}
