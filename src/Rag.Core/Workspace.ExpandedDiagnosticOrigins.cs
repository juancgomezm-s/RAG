namespace Rag.Core;
public sealed record AblExpandedDiagnosticOrigin(string Id,string Code,string Message,EvidenceLocation? VirtualLocation,string MappingStatus,List<AblProjectedControlOriginSlice> Origins);
public sealed record AblExpandedDiagnosticOriginsReport(string Id,string Version,string ExpandedReportId,string ProvenanceReportId,string SnapshotId,string ProfileId,long Generation,string IncludeMapId,List<string> PreservedBlockReasons,List<AblExpandedDiagnosticOrigin> Diagnostics,bool DiagnosticsComplete,bool BindingMayProceed,bool RuntimeVerified,string ScopeStatement);
public sealed partial class Workspace
{
 public const string ExpandedDiagnosticOriginsVersion="abl-expanded-diagnostic-origins/1";
 public AblExpandedDiagnosticOriginsReport ReadExpandedDiagnosticOrigins(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
 {
  var expanded=ReadExpandedOwnMemberScopes(structureResultId,dataResultId,includeMapId,cancellation);
  var provenance=ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation);
  Wire.Require(expanded.ProvenanceReportId==provenance.Id,"Diagnostic provenance changed.");
  Wire.Require(expanded.Diagnostics.Count<=5000,"Diagnostic budget exceeded; no silent truncation.");
  var units=provenance.Units.ToDictionary(u=>u.Id,StringComparer.Ordinal);var segments=provenance.Segments.OrderBy(s=>s.VirtualOffset).ToArray();var rows=new List<AblExpandedDiagnosticOrigin>();long slicesBudget=0;
  foreach(var d in expanded.Diagnostics)
  {
   cancellation.ThrowIfCancellationRequested();var slices=new List<AblProjectedControlOriginSlice>();var status="NoVirtualLocation";
   if(d.Location is {} location&&location.ByteOffset>=0&&location.ByteLength>0&&location.ByteOffset<=expanded.VirtualLength&&location.ByteLength<=expanded.VirtualLength-location.ByteOffset)
   {
    var end=location.ByteOffset+location.ByteLength;long cursor=location.ByteOffset;
    foreach(var s in segments)
    {
     cancellation.ThrowIfCancellationRequested();if(s.VirtualOffset>=end||s.VirtualLength<=0||s.VirtualOffset+s.VirtualLength<=location.ByteOffset)continue;
     var start=Math.Max(location.ByteOffset,s.VirtualOffset);var stop=Math.Min(end,s.VirtualOffset+s.VirtualLength);
     Wire.Require(start==cursor,"Diagnostic origins are not contiguous.");cursor=stop;
     Wire.Require(++slicesBudget<=20000,"Diagnostic origin budget exceeded; no partial mapping.");
     var anchor=units[s.AnchorUnitResultId];var source=s.SourceUnitResultId is {} sid?units[sid]:null;
     slices.Add(new(start,stop-start,s.Kind,source?.UnitPath,source?.SourceSha256,s.SourceLocation is {} physical?physical.ByteOffset+start-s.VirtualOffset:null,anchor.UnitPath,s.AnchorLocation.ByteOffset,s.OccurrenceId,s.SourceEvidenceId,s.EvidenceId));
    }
    Wire.Require(cursor==end,"Diagnostic origin coverage is incomplete.");status=slices.Any(s=>s.SourceUnitPath is null)?"ContainsGeneratedSegments":"PhysicalSegments";
   }
   else if(d.Location is not null)status="InvalidOrEmptyVirtualRange";
   rows.Add(new(Wire.Id(ExpandedDiagnosticOriginsVersion,expanded.Id,rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),Wire.Encode(d)),d.Code,d.Message,d.Location,status,slices));
  }
  cancellation.ThrowIfCancellationRequested();Wire.Require(ReadExpandedOwnMemberScopes(structureResultId,dataResultId,includeMapId,cancellation).Id==expanded.Id,"Expanded diagnostics changed during mapping.");
  var complete=expanded.Diagnostics.Count>0&&!expanded.BlockReasons.Any(r=>r is "VIRTUAL_STRUCTURE_INCOMPLETE" or "VIRTUAL_TOKENS_INCOMPLETE");
  return new(Wire.Id(ExpandedDiagnosticOriginsVersion,expanded.Id,Wire.Encode(rows)),ExpandedDiagnosticOriginsVersion,expanded.Id,provenance.Id,expanded.SnapshotId,expanded.ProfileId,expanded.Generation,expanded.IncludeMapId,expanded.BlockReasons.ToList(),rows,complete,false,false,
   "All observed structural diagnostics, including informational items, mapped to exact declared-projection origins. Not every diagnostic is a blocker. Generated segments are not physical citations. Empty or partial diagnostics never establish absence of blockers. Existing reasons, binding and runtime uncertainty remain unchanged.");
 }
}
