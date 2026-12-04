namespace Rag.Core;
public sealed record SchemaTriggerExcerpt(string SnapshotId,long Generation,string ReportId,string UnitPath,string SourceSha256,
    int FindingIndex,SchemaTriggerFinding Finding,string? OwnerText,string? DeclarationText,List<EvidenceAuditRange> Ranges,string Status);
public sealed partial class Workspace
{
    public SchemaTriggerExcerpt ReadSchemaTriggerDeclaration(string sourceId,string expectedSnapshotId,long expectedGeneration,
        IEnumerable<string> schemaUnits,SchemaTriggerLimits limits,string expectedReportId,string unitPath,int findingIndex,CancellationToken cancellation=default)
    {
        var snapshot=_store.Read(s=>{RequireSourceActivation(s,sourceId,expectedSnapshotId,expectedGeneration);return s.Snapshots[expectedSnapshotId];});
        var report=InspectSchemaTriggers(sourceId,schemaUnits,limits,cancellation);
        var reportId=Wire.Id("schema-trigger-report/1",Wire.Encode(report));
        Wire.Require(report.SnapshotId==expectedSnapshotId&&report.Generation==expectedGeneration&&report.CurrentAtCompletion&&reportId==expectedReportId,"La inspeccion de triggers cambio; vuelva a consultar.");
        var unit=report.Units.SingleOrDefault(u=>u.UnitPath==unitPath);
        Wire.Require(unit is not null&&findingIndex>=0&&findingIndex<unit.Findings.Count,"Declaracion fuera de la inspeccion seleccionada.");
        var finding=unit.Findings[findingIndex];
        Wire.Require(finding.OwnerLocation.ByteLength is >0 and <=16384&&finding.DeclarationLocation.ByteLength is >0 and <=16384,"Declaracion supera presupuesto de vista previa.");
        var entry=snapshot.Entries.Single(e=>e.Path==unitPath);
        var auditUnit=new EvidenceAuditUnit(unitPath,unit.SourceSha256,entry.Bytes!.Value,
            [new("owner",finding.OwnerLocation,Support.Extraido),new("declaration",finding.DeclarationLocation,Support.Extraido)]);
        byte[]? bytes=null;var observation=EvidenceAuditReader.Read(snapshot.ReadRoot,auditUnit,new(MaxUnits:1,MaxTotalBytes:4194304,MaxFileBytes:4194304,MaxRanges:2),4194304,cancellation,b=>bytes=b);
        Wire.Require(observation.Status==EvidenceAuditStatus.VerifiedAtRead&&bytes is not null,"No se pudo verificar el original del trigger: "+observation.Status);
        var known=AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName,out var encoding);
        string? Text(EvidenceLocation loc){if(!known)return null;try{return encoding.GetString(bytes!,checked((int)loc.ByteOffset),checked((int)loc.ByteLength));}catch(System.Text.DecoderFallbackException){return null;}}
        var owner=Text(finding.OwnerLocation);var declaration=Text(finding.DeclarationLocation);
        cancellation.ThrowIfCancellationRequested();_store.Read(s=>{RequireSourceActivation(s,sourceId,expectedSnapshotId,expectedGeneration);return true;});
        return new(expectedSnapshotId,expectedGeneration,reportId,unitPath,unit.SourceSha256,findingIndex,finding,owner,declaration,observation.Ranges,"VerifiedAtRead");
    }
}
