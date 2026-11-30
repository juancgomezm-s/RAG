namespace Rag.Core;

public sealed record AblBufferFieldLimits(int MaxStatements = 10000, int MaxAccesses = 20000, int MaxIncludeBytes = 4 * 1024 * 1024)
{
    public void Validate() => Wire.Require(MaxStatements is >= 1 and <= 100000 && MaxAccesses is >= 1 and <= 200000
        && MaxIncludeBytes is >= 1 and <= 16 * 1024 * 1024, "Presupuestos BUFFER-FIELD fuera de rango.");
}

public sealed record AblBufferFieldAnchor(string UnitPath, EvidenceLocation Location, string Kind);

public sealed record AblBufferFieldAccess(
    string RoutineId,
    string RoutineName,
    string RecordName,
    string FieldName,
    string Operation,
    AblBufferFieldAnchor Access,
    AblBufferFieldAnchor? Assignment,
    AblBufferFieldAnchor? Read,
    AblBufferFieldAnchor? Guard,
    AblBufferFieldAnchor? Lookup,
    AblBufferFieldAnchor? Receiver,
    AblBufferFieldAnchor? ReceiverSource,
    string? CandidateBufferName,
    string CandidateStatus,
    AblBufferFieldAnchor? CandidateInclude,
    AblBufferFieldAnchor? CandidateDeclaration,
    List<AblBufferFieldAnchor> Alternatives);

public sealed record AblBufferFieldDraft(bool Complete, List<AblBufferFieldAccess> Accesses,
    List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblBufferFieldLimits Limits);
