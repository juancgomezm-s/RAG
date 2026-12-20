namespace Rag.Core;

public sealed partial class Workspace
{
    private const long MaxBenchmarkOriginalBytes = 32L * 1024 * 1024;

    public DocumentAnswerPreflightReport PreflightDocumentAnswerBenchmark(DocumentHybridIndex index,
        DocumentAnswerBenchmarkProtocol protocol, IDocumentEmbeddings embeddings, DocumentGeneration generator,
        CancellationToken cancellation = default)
    {
        Wire.Require(protocol is not null && embeddings is not null && generator is not null, "Faltan protocolo o perfiles de evaluación.");
        var pending = _store.Read(state =>
        {
            var bound = RequireBoundAnswerBenchmark(state, index, protocol, embeddings, generator, cancellation);
            var expectedIds = bound.Targets.SelectMany(t => t).Select(t => t.EvidenceId).ToHashSet(StringComparer.Ordinal);
            var originals = new List<DocumentBenchmarkOriginal>();
            var references = new List<DocumentBenchmarkReferenceRead>();
            var docxReferences = new List<(string ResultId, string EvidenceId, string Text, DocumentDocxLocator Locator, string SegmentSha256, long ExpectedOriginalBytes)>();
            var csvReferences = new List<(string ResultId, string EvidenceId, string Text, DocumentCsvLocator Locator, string SegmentSha256, long ExpectedOriginalBytes)>();
            var xlsxReferences = new List<(string ResultId, string EvidenceId, string Text, DocumentXlsxLocator Locator, string SegmentSha256, long ExpectedOriginalBytes)>();
            var complete = true;
            long bytesRead = 0;
            foreach (var id in index.Spec.CorpusResultIds.Order(StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                var corpus = state.DocumentCorpusResults[id];
                var plan = state.DocumentCorpusPlans[corpus.PlanId];
                var snapshot = state.Snapshots[plan.SnapshotId];
                var inventory = snapshot.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
                complete &= corpus.Complete;
                foreach (var resource in corpus.Resources)
                {
                    var expected = resource.Segments.Where(s => expectedIds.Contains(s.EvidenceId)).ToList();
                    var anchors = expected.Where(s => s.Location.PdfPage is null && s.Location.Docx is null && s.Location.Csv is null && s.Location.Xlsx is null)
                        .Select(s => new EvidenceAuditAnchor(s.EvidenceId, s.Location, Support.Extraido)).ToList();
                    var entry = inventory[resource.UnitPath];
                    var observation = EvidenceAuditReader.Read(snapshot.Root,
                        new(resource.UnitPath, resource.SourceSha256, entry.Bytes!.Value, anchors),
                        new(MaxFileBytes: plan.Spec.MaxFileBytes), MaxBenchmarkOriginalBytes - bytesRead, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    bytesRead += observation.BytesRead;
                    originals.Add(new(id, snapshot.SourceId, snapshot.Id, resource.UnitPath, resource.SourceSha256,
                        entry.Bytes.Value, resource.TextState, observation));
                    var rangeHashes = observation.Ranges.ToDictionary(r => r.EvidenceId, r => r.Sha256, StringComparer.Ordinal);
                    foreach (var segment in expected)
                    {
                        var status = observation.Status != EvidenceAuditStatus.VerifiedAtRead ? DocumentReferenceReadStatus.OriginalUnverified
                            : segment.Location.Xlsx is not null
                                ? AddXlsxReference(xlsxReferences, id, segment, entry.Bytes!.Value)
                                : segment.Location.Csv is not null
                                ? AddCsvReference(csvReferences, id, segment, entry.Bytes!.Value)
                                : segment.Location.Docx is not null
                                    ? AddDocxReference(docxReferences, id, segment, entry.Bytes!.Value)
                                    : segment.Location.PdfPage is not null ? DocumentReferenceReadStatus.PdfOriginalVerifiedPageDeclared
                                    : rangeHashes.GetValueOrDefault(segment.EvidenceId) == segment.Sha256 ? DocumentReferenceReadStatus.ByteRangeVerified
                                    : DocumentReferenceReadStatus.ByteRangeMismatch;
                        references.Add(new(segment.EvidenceId, segment.Location, status));
                    }
                }
            }
            return (Report: new DocumentAnswerPreflightReport("document-answer-preflight/1", bound.Sha256, bound.IndexSha256, Now,
                complete, false, bytesRead, originals, references), DocxReferences: docxReferences, CsvReferences: csvReferences, XlsxReferences: xlsxReferences);
        });
        var report = pending.Report;
        long remainingOriginalBytes = Math.Max(0, MaxBenchmarkOriginalBytes - pending.Report.BytesRead);
        foreach (var group in pending.DocxReferences.GroupBy(reference => reference.ResultId, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var expectedOriginalBytes = group.First().ExpectedOriginalBytes;
            if (expectedOriginalBytes <= 0 || expectedOriginalBytes > remainingOriginalBytes)
                continue;
            remainingOriginalBytes -= expectedOriginalBytes;
            List<DocumentDocxCitation> verified;
            try
            {
                verified = ResolveDocxCitations(group.Key, group.Select(reference => reference.EvidenceId).ToList(),
                    expectedOriginalBytes, cancellation,
                    bytesRead => report = report with { BytesRead = checked(report.BytesRead + bytesRead) });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                // A failed original/reparse check remains an ordinary unverified reference.
                continue;
            }
            if (verified.Count == 0) continue;
            var verifiedById = verified.ToDictionary(citation => citation.EvidenceId, StringComparer.Ordinal);
            foreach (var reference in group)
            {
                if (!verifiedById.TryGetValue(reference.EvidenceId, out var citation)) continue;
                var referenceIndex = report.References.FindIndex(r => r.EvidenceId == reference.EvidenceId
                    && r.Location.Docx is not null);
                if (referenceIndex >= 0 && citation.Locator == reference.Locator
                    && citation.Locator == report.References[referenceIndex].Location.Docx
                    && citation.Text == reference.Text
                    && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(citation.Text))).ToLowerInvariant() == reference.SegmentSha256)
                    report.References[referenceIndex] = report.References[referenceIndex] with
                    { Status = DocumentReferenceReadStatus.DocxOriginalVerifiedLocator };
            }
        }
        remainingOriginalBytes = Math.Max(0, MaxBenchmarkOriginalBytes - report.BytesRead);
        foreach (var group in pending.CsvReferences.GroupBy(reference => reference.ResultId, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var expectedOriginalBytes = group.First().ExpectedOriginalBytes;
            if (expectedOriginalBytes <= 0 || expectedOriginalBytes > remainingOriginalBytes)
                continue;
            remainingOriginalBytes -= expectedOriginalBytes;
            List<DocumentCsvCitation> verified;
            try
            {
                verified = ResolveCsvCitations(group.Key, group.Select(reference => reference.EvidenceId).ToList(),
                    expectedOriginalBytes, cancellation,
                    bytesRead => report = report with { BytesRead = checked(report.BytesRead + bytesRead) });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                continue;
            }
            if (verified.Count == 0) continue;
            var verifiedById = verified.ToDictionary(citation => citation.EvidenceId, StringComparer.Ordinal);
            foreach (var reference in group)
            {
                if (!verifiedById.TryGetValue(reference.EvidenceId, out var citation)) continue;
                var referenceIndex = report.References.FindIndex(item => item.EvidenceId == reference.EvidenceId
                    && item.Location.Csv is not null);
                if (referenceIndex >= 0 && citation.Locator == reference.Locator
                    && citation.Text == reference.Text
                    && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(citation.Text))).ToLowerInvariant() == reference.SegmentSha256)
                    report.References[referenceIndex] = report.References[referenceIndex] with
                    { Status = DocumentReferenceReadStatus.CsvOriginalVerifiedLocator };
            }
        }
        foreach (var group in pending.XlsxReferences.GroupBy(reference => reference.ResultId, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var expectedOriginalBytes = group.First().ExpectedOriginalBytes;
            if (expectedOriginalBytes <= 0 || expectedOriginalBytes > remainingOriginalBytes)
                continue;
            remainingOriginalBytes -= expectedOriginalBytes;
            List<DocumentXlsxCitation> verified;
            try
            {
                verified = ResolveXlsxCitations(group.Key, group.Select(reference => reference.EvidenceId).ToList(),
                    expectedOriginalBytes, cancellation,
                    bytesRead => report = report with { BytesRead = checked(report.BytesRead + bytesRead) });
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                continue;
            }
            if (verified.Count == 0) continue;
            var verifiedById = verified.ToDictionary(citation => citation.EvidenceId, StringComparer.Ordinal);
            foreach (var reference in group)
            {
                if (!verifiedById.TryGetValue(reference.EvidenceId, out var citation)) continue;
                var referenceIndex = report.References.FindIndex(item => item.EvidenceId == reference.EvidenceId
                    && item.Location.Xlsx is not null);
                if (referenceIndex >= 0 && citation.Locator == reference.Locator
                    && citation.Text == reference.Text
                    && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(citation.Text))).ToLowerInvariant() == reference.SegmentSha256)
                    report.References[referenceIndex] = report.References[referenceIndex] with
                    { Status = DocumentReferenceReadStatus.XlsxOriginalVerifiedLocator };
            }
        }
        var ready = report.CompleteCorpus
            && report.Originals.All(o => o.Observation.Status == EvidenceAuditStatus.VerifiedAtRead)
            && report.References.All(r => r.Status is DocumentReferenceReadStatus.ByteRangeVerified
                or DocumentReferenceReadStatus.PdfOriginalVerifiedPageDeclared or DocumentReferenceReadStatus.DocxOriginalVerifiedLocator
                or DocumentReferenceReadStatus.CsvOriginalVerifiedLocator or DocumentReferenceReadStatus.XlsxOriginalVerifiedLocator);
        return report with { OriginalsReady = ready };

        static DocumentReferenceReadStatus AddDocxReference(List<(string ResultId, string EvidenceId, string Text, DocumentDocxLocator Locator, string SegmentSha256, long ExpectedOriginalBytes)> references,
            string resultId, DocumentSegment segment, long expectedOriginalBytes)
        {
            references.Add((resultId, segment.EvidenceId, segment.Text, segment.Location.Docx!, segment.Sha256, expectedOriginalBytes));
            return DocumentReferenceReadStatus.OriginalUnverified;
        }

        static DocumentReferenceReadStatus AddCsvReference(List<(string ResultId, string EvidenceId, string Text, DocumentCsvLocator Locator, string SegmentSha256, long ExpectedOriginalBytes)> references,
            string resultId, DocumentSegment segment, long expectedOriginalBytes)
        {
            references.Add((resultId, segment.EvidenceId, segment.Text, segment.Location.Csv!, segment.Sha256, expectedOriginalBytes));
            return DocumentReferenceReadStatus.OriginalUnverified;
        }
        static DocumentReferenceReadStatus AddXlsxReference(List<(string ResultId, string EvidenceId, string Text, DocumentXlsxLocator Locator, string SegmentSha256, long ExpectedOriginalBytes)> references,
            string resultId, DocumentSegment segment, long expectedOriginalBytes)
        {
            references.Add((resultId, segment.EvidenceId, segment.Text, segment.Location.Xlsx!, segment.Sha256, expectedOriginalBytes));
            return DocumentReferenceReadStatus.OriginalUnverified;
        }
    }

    public async Task<DocumentVerifiedAnswerBenchmarkReport> EvaluateVerifiedDocumentAnswerBenchmarkAsync(DocumentHybridIndex index,
        DocumentAnswerBenchmarkProtocol protocol, IDocumentEmbeddings embeddings, DocumentGeneration generator,
        CancellationToken cancellation = default)
    {
        var before = PreflightDocumentAnswerBenchmark(index, protocol, embeddings, generator, cancellation);
        if (!before.OriginalsReady)
            return new(DocumentVerifiedBenchmarkStatus.BlockedBeforeEvaluation, before, null, null);
        var evaluation = await EvaluateDocumentAnswerBenchmarkAsync(index, protocol, embeddings, generator, cancellation).ConfigureAwait(false);
        var after = PreflightDocumentAnswerBenchmark(index, protocol, embeddings, generator, cancellation);
        var status = after.OriginalsReady ? DocumentVerifiedBenchmarkStatus.VerifiedAtBothReads
            : DocumentVerifiedBenchmarkStatus.OriginalsUnverifiedAfterEvaluation;
        return new(status, before, evaluation, after);
    }
}
