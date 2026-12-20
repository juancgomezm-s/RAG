namespace Rag.Core;

public enum DocumentReferenceReadStatus { ByteRangeVerified = 1, PdfOriginalVerifiedPageDeclared, OriginalUnverified, ByteRangeMismatch, DocxOriginalVerifiedLocator, CsvOriginalVerifiedLocator, XlsxOriginalVerifiedLocator }
public sealed record DocumentBenchmarkOriginal(string CorpusResultId, string SourceId, string SnapshotId, string UnitPath,
    string ExpectedSha256, long ExpectedBytes, DocumentTextState TextState, EvidenceAuditObservation Observation);
public sealed record DocumentBenchmarkReferenceRead(string EvidenceId, EvidenceLocation Location, DocumentReferenceReadStatus Status);
public sealed record DocumentAnswerPreflightReport(string Version, string ProtocolSha256, string IndexSha256,
    DateTimeOffset CompletedUtc, bool CompleteCorpus, bool OriginalsReady, long BytesRead,
    List<DocumentBenchmarkOriginal> Originals, List<DocumentBenchmarkReferenceRead> References);
public enum DocumentVerifiedBenchmarkStatus { VerifiedAtBothReads = 1, BlockedBeforeEvaluation, OriginalsUnverifiedAfterEvaluation }
public sealed record DocumentVerifiedAnswerBenchmarkReport(DocumentVerifiedBenchmarkStatus Status, DocumentAnswerPreflightReport Before,
    DocumentAnswerBenchmarkReport? Evaluation, DocumentAnswerPreflightReport? After);
