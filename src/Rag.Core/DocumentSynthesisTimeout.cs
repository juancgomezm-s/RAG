namespace Rag.Core;

// Closed diagnostic schema: no query, document IDs, hashes, content, model output, credentials or reasoning.
public enum DocumentSynthesisTimeoutStage { TransportPreparation = 1, Selection, EvidenceReview, GroundingReview }
public sealed record DocumentSynthesisTimeoutDiagnostic(string Version, DocumentSynthesisTimeoutStage Stage,
    string TimeoutScope, int TimeoutSeconds, int StartedCalls, int CompletedCalls, long ElapsedMilliseconds, long ActiveStageMilliseconds);
public sealed class DocumentSynthesisTimeoutException : InvalidOperationException
{
    public DocumentSynthesisTimeoutDiagnostic Diagnostic { get; }
    internal DocumentSynthesisTimeoutException(string message, DocumentSynthesisTimeoutDiagnostic diagnostic) : base(message) => Diagnostic = diagnostic;
}
internal sealed class DocumentOperationTimeoutException(string message) : InvalidOperationException(message);
