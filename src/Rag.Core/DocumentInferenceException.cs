namespace Rag.Core;

// Bounded diagnostics, without response bodies, endpoints, paths or credentials.
public sealed class DocumentInferenceException : InvalidOperationException
{
    public string Code { get; }
    public string Operation { get; }
    /// <summary>What the model had written when it ran out of space. Never an answer by itself.</summary>
    internal string? Unfinished { get; init; }
    internal DocumentInferenceException(string code, string operation, string message) : base(message)
    { Code=code; Operation=operation; }
}
