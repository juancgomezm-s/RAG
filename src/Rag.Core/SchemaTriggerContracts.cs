namespace Rag.Core;

public sealed record SchemaTriggerLimits(int MaxFileBytes = 4194304, int MaxDeclarations = 2000)
{
    public void Validate() => Wire.Require(MaxFileBytes is >= 1 and <= 4194304 && MaxDeclarations is >= 1 and <= 10000,
        "Presupuesto de inspección de triggers fuera de rango.");
}

public enum SchemaTriggerEvent { Create, Delete, Find, Write, Assign }
public enum SchemaTriggerBinding { CandidatesOnly, UnknownProPath, NoCandidateInInventory, UnsupportedProcedure }
public sealed record SchemaTriggerCandidate(string UnitPath, string SourceSha256);
public sealed record SchemaTriggerFinding(string? Database, string Table, string? Field, SchemaTriggerEvent Event,
    bool OverrideDeclared, string? DeclaredCrc, EvidenceLocation OwnerLocation, EvidenceLocation DeclarationLocation,
    string? Procedure, SchemaTriggerBinding Binding, bool SearchIncomplete, List<SchemaTriggerCandidate> Candidates,
    int ObservedDeclarationsForEvent);
public sealed record SchemaTriggerUnit(string UnitPath, string SourceSha256, bool CompleteSubset,
    List<AblDiagnostic> Diagnostics, List<SchemaTriggerFinding> Findings);
public sealed record SchemaTriggerReport(string SourceId, string SnapshotId, string ProfileId, long Generation,
    bool CurrentAtCompletion, SchemaTriggerLimits Limits, List<SchemaTriggerUnit> Units, string ScopeStatement);

internal sealed record SchemaTriggerClause(SchemaTriggerEvent Event, bool OverrideDeclared, string? DeclaredCrc,
    string? Procedure, EvidenceLocation Location);
internal sealed record SchemaTriggerObservation(string? Database, string Table, string? Field,
    EvidenceLocation OwnerLocation, SchemaTriggerClause Clause);
