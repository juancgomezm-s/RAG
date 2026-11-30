namespace Rag.Core;

public sealed record AblMenuLimits(int MaxUnits=32, int MaxFileBytes=1048576, int MaxTotalBytes=8388608, int MaxItems=4000)
{
    public void Validate() => Wire.Require(MaxUnits is >=1 and <=64 && MaxFileBytes is >=1 and <=4194304
        && MaxTotalBytes is >=1 and <=16777216 && MaxItems is >=1 and <=20000,"Presupuesto de menú fuera de rango.");
}
public sealed record MenuCitation(string UnitPath,string SourceSha256,EvidenceLocation Location);
public sealed record MenuDeclaration(string Id,string Kind,string Name,string? Label,MenuCitation Citation);
public sealed record MenuCandidateEdge(string Kind,string From,string? To,string? Target,string State,
    List<string> Candidates,List<MenuCitation> Citations);
public sealed record MenuCoverageGap(string Code,string UnitPath,string? Target,MenuCitation? Citation);
public sealed record AblMenuReport(string SourceId,string SnapshotId,string ProfileId,long Generation,string AdapterVersion,
    bool CurrentAtCompletion,string Coverage,List<MenuDeclaration> Declarations,List<MenuCandidateEdge> Edges,
    List<MenuCoverageGap> Gaps,string ScopeStatement);
