namespace Rag.Core;

public sealed record ParameterFileLimits(int MaxFileBytes = 262144, int MaxTotalBytes = 1048576, int MaxOccurrences = 2000)
{
    public void Validate() => Wire.Require(MaxFileBytes is >= 1 and <= 1048576 && MaxTotalBytes is >= 1 and <= 4194304
        && MaxOccurrences is >= 1 and <= 10000, "Presupuesto de configuración .pf fuera de rango.");
}

public enum ParameterFileOption { NestedFile, Database, LogicalDatabase, Host, Service, Network, User, Password, InternalCodePage, StreamCodePage }
public enum ParameterFileFindingStatus
{
    ArgumentWithheld, MissingOrAmbiguousArgument, Unclassified, UnsupportedLine,
    SelectedCandidate, AmbiguousCandidates, OutsideSelection, UnsupportedReference
}

public sealed record ParameterFileFinding(int Line, ParameterFileOption? Option, ParameterFileFindingStatus Status,
    EvidenceLocation Location, List<string> SelectedCandidates);

public enum ParameterFileCoverage { NotRead, CompleteSubset, Partial }

public sealed record ParameterFileUnit(string UnitPath, string SourceSha256, EvidenceAuditStatus ReadStatus, long BytesRead,
    ParameterFileCoverage Coverage, string? DiagnosticCode, List<ParameterFileFinding> Findings);

public sealed record ParameterFileReport(string SourceId, string SnapshotId, string ProfileId, long Generation, bool CurrentAtCompletion,
    ParameterFileLimits Limits, long BytesRead, List<ParameterFileUnit> Units, List<List<string>> CandidateCycles, string ScopeStatement);
