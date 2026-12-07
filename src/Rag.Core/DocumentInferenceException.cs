namespace Rag.Core;

// Bounded diagnostics, without response bodies, endpoints, paths or credentials.
public sealed class DocumentInferenceException : InvalidOperationException
{
    public string Code { get; }
    public string Operation { get; }
    internal DocumentInferenceException(string code, string operation, string message) : base(message)
    { Code=code; Operation=operation; }
}
