namespace Rag.Core;

// Source syntax only. Table copy is not a scalar value/variable or runtime proof.
public sealed record AblTableFormal(string Id, int Position, string Mode, string Kind, string? Name,
    string? TypeName, bool Supported, EvidenceLocation Location);
public sealed record AblTableActual(string Id, int Position, string Mode, string Kind, string? Name,
    string? TypeName, bool Supported, EvidenceLocation Location);
public sealed record AblTableRun(string Id, string? Target, bool Supported, List<AblTableActual> Arguments, EvidenceLocation Location);
public sealed record AblTableInterface(List<AblTableFormal> Formals, List<AblTableRun> Runs, bool DeclarationOnly);
