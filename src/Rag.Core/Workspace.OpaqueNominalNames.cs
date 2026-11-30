using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblOpaqueNominalName(string Id,string Name,string Kind,string? Direction,string? ContainerId,string? ContainerName,string ContainerBasis,EvidenceLocation VirtualName,List<AblProjectedControlOriginSlice> Origins,string DiagnosticCode);
public sealed record AblOpaquePhysicalName(string Id,string Name,string Kind,string? ContainerId,string? ContainerName,string EvidenceId);
public sealed record AblOpaqueNameOverlap(string LeftId,string RightId,string Name,string Relation,string NamespaceCompatibility);
public sealed record AblOpaqueDiagnosticSkip(string Code,EvidenceLocation? VirtualLocation,string Reason);
public sealed record AblOpaqueNameInventory(string Id,string Version,string ExpandedReportId,string ProvenanceReportId,string SnapshotId,string ProfileId,long Generation,string IncludeMapId,
    int TargetDiagnosticCount,bool InventoryComplete,List<AblOpaqueNominalName> Names,List<AblOpaquePhysicalName> PhysicalNames,List<AblOpaqueNameOverlap> Overlaps,List<AblOpaqueDiagnosticSkip> SkippedDiagnostics,
    List<string> PreservedExpandedBlockReasons,bool SyntaxValidated,bool BindingMayProceed,bool RuntimeVerified,string ScopeStatement);
public sealed partial class Workspace
{
 public const string OpaqueNameInventoryVersion="abl-opaque-nominal-names/2";
 public AblOpaqueNameInventory ReadOpaqueNominalNames(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
 {
  var provenance=ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation);var expanded=ReadExpandedOwnMemberScopes(structureResultId,dataResultId,includeMapId,cancellation);
  Wire.Require(expanded.ProvenanceReportId==provenance.Id,"Expanded/provenance identity mismatch.");
  var result=_store.Read(state=>
  {
   cancellation.ThrowIfCancellationRequested();var map=RequireProfileIncludeMap(state,includeMapId);var snapshot=state.Snapshots[map.SnapshotId];var units=state.IncludeProfilePreprocessing!.Units;
   var structure=state.StructureUnits[structureResultId];Wire.Require(CurrentStructure(state,structure),"Structure obsolete.");
   var diagnostics=expanded.Diagnostics.Where(d=>d.Code is "STRUCT_DECLARATION" or "STRUCT_OBJECT_PARAMETER").ToList();Wire.Require(diagnostics.Count<=1000,"Opaque diagnostic budget exceeded.");
   List<AblOpaqueNominalName> names=[];List<AblOpaqueDiagnosticSkip> skipped=[];List<AblOpaquePhysicalName> scalar=[];List<AblOpaqueNameOverlap> overlaps=[];
   bool available=expanded.Diagnostics.Count>0||expanded.ConstructionComplete;
   bool scanComplete=!expanded.BlockReasons.Any(r=>r is "VIRTUAL_STRUCTURE_INCOMPLETE" or "VIRTUAL_TOKENS_INCOMPLETE");
   AblOpaqueNameInventory Result()=>new(Wire.Id(OpaqueNameInventoryVersion,expanded.Id,Wire.Encode(names),Wire.Encode(scalar),Wire.Encode(overlaps),Wire.Encode(skipped)),OpaqueNameInventoryVersion,expanded.Id,provenance.Id,snapshot.Id,map.ProfileId,map.Generation,map.Id,
    diagnostics.Count,available&&scanComplete&&skipped.Count==0,names,scalar,overlaps,skipped,expanded.BlockReasons.ToList(),false,false,false,
    "Name-only inventory of explicit TEMP-TABLE/DATASET/BEFORE-TABLE declarations and opaque method parameters. Physical or invocation containers are candidates, not proven expanded scopes. Name overlaps do not establish namespace collisions, shadowing or binding. Fields are not scalar variables. Existing expanded blockers and /1 statuses remain unchanged; no runtime execution verified.");
   if(!available)return Result();
   Wire.Require(AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName,out var encoding),"Opaque inventory encoding unknown.");
   var byteCache=new Dictionary<string,byte[]>(StringComparer.Ordinal);long sourceBytes=0,rangeBytes=0;
   static bool Contains(EvidenceLocation a,EvidenceLocation b)=>b.ByteOffset>=a.ByteOffset&&b.ByteOffset+b.ByteLength<=a.ByteOffset+a.ByteLength;
   AblNominalScope? Container(EvidenceLocation location)
   {
    var routines=provenance.Baseline.Scopes.Where(s=>s.ParentId is not null&&(Contains(s.Header,location)||Contains(s.Extent,location))).ToList();
    if(routines.Count==1)return routines[0];if(routines.Count>1)return null;
    var classes=provenance.Baseline.Scopes.Where(s=>s.ParentId is null&&Contains(s.Extent,location)).ToList();return classes.Count==1?classes[0]:null;
   }
   List<AblProjectedControlOriginSlice> Origins(EvidenceLocation range)
   {
    var slices=new List<AblProjectedControlOriginSlice>();var end=range.ByteOffset+range.ByteLength;
    foreach(var s in provenance.Segments.Where(s=>s.VirtualOffset<end&&s.VirtualOffset+s.VirtualLength>range.ByteOffset).OrderBy(s=>s.VirtualOffset))
    {
     var start=Math.Max(range.ByteOffset,s.VirtualOffset);var stop=Math.Min(end,s.VirtualOffset+s.VirtualLength);var anchor=units[s.AnchorUnitResultId];var source=s.SourceUnitResultId is {} sid?units[sid]:null;
     slices.Add(new(start,stop-start,s.Kind,source?.UnitPath,source?.SourceSha256,s.SourceLocation is {} physical?physical.ByteOffset+start-s.VirtualOffset:null,anchor.UnitPath,s.AnchorLocation.ByteOffset,s.OccurrenceId,s.SourceEvidenceId,s.EvidenceId));
    }
    Wire.Require(slices.Sum(s=>s.VirtualLength)==range.ByteLength,"Opaque range origin coverage incomplete.");return slices;
   }
   foreach(var declaration in structure.Analysis.Declarations)
   {var scope=Container(declaration.Location);scalar.Add(new(declaration.Id,declaration.Name,"Physical-"+declaration.Kind,scope?.Id,scope?.Name,structure.EvidenceByItem[declaration.Id]));}
   foreach(var diagnostic in diagnostics)
   {
    cancellation.ThrowIfCancellationRequested();var location=diagnostic.Location;
    if(location is null||location.ByteLength<=0||location.ByteLength>65536||rangeBytes+location.ByteLength>1024*1024){skipped.Add(new(diagnostic.Code,location,"RANGE_BUDGET_OR_MISSING_LOCATION"));continue;}rangeBytes+=location.ByteLength;
    var slices=Origins(location);using var stream=new MemoryStream();
    foreach(var slice in slices)
    {
     if(slice.SourceUnitPath is null||slice.SourceByteOffset is null){skipped.Add(new(diagnostic.Code,location,"GENERATED_OR_SUBSTITUTED_SYNTAX"));break;}
     if(!byteCache.TryGetValue(slice.SourceUnitPath,out var bytes))
     {
      var unit=units.Values.Single(u=>provenance.Units.Any(p=>p.Id==u.Id)&&u.UnitPath==slice.SourceUnitPath);var entry=snapshot.Entries.Single(e=>e.Path==unit.UnitPath);
      Wire.Require(entry.Bytes is {} length&&TryReserveProjectedSourceBytes(ref sourceBytes,length,ProjectedSourceBytesBudget),"Opaque inventory source byte budget exceeded.");try{bytes=ReadProjectedIncludeSource(snapshot,unit,cancellation);}catch(ProjectionReconstructionFailure e){throw new InvalidOperationException("Opaque source unverified: "+e.Code,e);}byteCache.Add(unit.UnitPath,bytes);
     }
     Wire.Require(slice.SourceByteOffset>=0&&slice.VirtualLength<=bytes.LongLength&&slice.SourceByteOffset<=bytes.LongLength-slice.VirtualLength,"Opaque source range invalid.");stream.Write(bytes.AsSpan((int)slice.SourceByteOffset,(int)slice.VirtualLength));
    }
    if(stream.Length!=location.ByteLength)continue;
    List<(T Token,string Kind,string? Direction)> selected=[];bool parsed=false;
    static bool Is(T t,string word)=>t.Kind=="word"&&t.Value.Equals(word,StringComparison.OrdinalIgnoreCase);
    static bool Name(T t)=>t.Kind=="word"&&t.Value.Length>0&&(char.IsLetter(t.Value[0])||t.Value[0]=='_')&&t.Value.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-')&&!new[]{"VALUE","FOR","FIELD","INDEX","AS","LIKE","NO-UNDO"}.Contains(t.Value,StringComparer.OrdinalIgnoreCase);
    var lex=new AblAnalyzer().AnalyzeProjectedWithTokens(stream.ToArray(),snapshot.Profile.EncodingName,new(MaxFileBytes:65536,MaxTokens:10000),cancellation,(tokens,locate,complete)=>
    {
     if(!complete)return;var t=tokens.ToArray();var n=0;string? direction=null;
     if(diagnostic.Code=="STRUCT_DECLARATION")
     {
      if(t.Length<3||!Is(t[n++],"DEFINE"))return;var modifiers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      while(n<t.Length&&new[]{"PRIVATE","PUBLIC","PROTECTED","STATIC"}.Contains(t[n].Value,StringComparer.OrdinalIgnoreCase)){if(!modifiers.Add(t[n++].Value.ToUpperInvariant()))return;}
      if(modifiers.Count(x=>x is "PRIVATE" or "PUBLIC" or "PROTECTED")>1)return;
      if(n+1>=t.Length||!new[]{"TEMP-TABLE","DATASET"}.Contains(t[n].Value,StringComparer.OrdinalIgnoreCase)||!Name(t[n+1])||n+2<t.Length&&t[n+2].Kind=="(")return;
      var kind=t[n++].Value.ToUpperInvariant();selected.Add((t[n++],kind,null));parsed=true;
      if(kind=="TEMP-TABLE")for(var i=n;i+1<t.Length&&!Is(t[i],"FIELD")&&!Is(t[i],"INDEX");i++)if(Is(t[i],"BEFORE-TABLE")){if(!Name(t[i+1])){parsed=false;selected.Clear();return;}selected.Add((t[i+1],"BEFORE-TABLE",null));}
     }
     else
     {
      if(t.Length>0&&new[]{"INPUT","OUTPUT","INPUT-OUTPUT"}.Contains(t[0].Value,StringComparer.OrdinalIgnoreCase))direction=t[n++].Value.ToUpperInvariant();
      if(n+1>=t.Length||!new[]{"DATASET","TABLE","BUFFER","DATASET-HANDLE","TABLE-HANDLE"}.Contains(t[n].Value,StringComparer.OrdinalIgnoreCase)||!Name(t[n+1])||n+2<t.Length&&t[n+2].Kind=="(")return;
      selected.Add((t[n+1],"PARAMETER-"+t[n].Value.ToUpperInvariant(),direction??"INPUT"));parsed=true;
     }
     foreach(var item in selected)
     {
      var relative=locate(item.Token.Start,item.Token.End);var virtualName=new EvidenceLocation(location.ByteOffset+relative.ByteOffset,relative.ByteLength,item.Token.Value);var origin=Origins(virtualName);AblNominalScope? container=null;var basis="UnknownContainer";
      if(origin.Count==1&&origin[0].SourceByteOffset is {} physical)
      {
       if(origin[0].SourceUnitPath==provenance.Root.UnitPath){container=Container(new(physical,origin[0].VirtualLength,null));basis=container is null?"UnknownContainer":"PhysicalContainerCandidate";}
       else if(origin[0].OccurrenceId is {} occurrenceId)
       {
        var occurrence=provenance.Occurrences.Single(o=>o.Id==occurrenceId);var seen=new HashSet<string>();
        while(occurrence.ParentId is {} parent&&seen.Add(occurrence.Id)){occurrence=provenance.Occurrences.Single(o=>o.Id==parent);}
        if(occurrence.UnitResultId==provenance.Root.UnitResultId&&state.Evidence.TryGetValue(occurrence.MarkerEvidenceId,out var marker)){container=Container(marker.Location);basis=container is null?"UnknownContainer":"IncludeInvocationContainerOnly";}
       }
      }
      names.Add(new(Wire.Id(OpaqueNameInventoryVersion,provenance.Id,diagnostic.Code,item.Kind,virtualName.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)),item.Token.Value,item.Kind,item.Direction,container?.Id,container?.Name,basis,virtualName,origin,diagnostic.Code));
     }
    });
    cancellation.ThrowIfCancellationRequested();if(!lex.Complete||!parsed)skipped.Add(new(diagnostic.Code,location,"NAME_PREFIX_NOT_RECOGNIZED"));
   }
   Wire.Require(names.Count<=2000,"Opaque name count budget exceeded.");
   var all=names.Select(n=>(n.Id,n.Name,n.ContainerId,Opaque:true)).Concat(scalar.Select(n=>(n.Id,n.Name,n.ContainerId,Opaque:false))).ToList();
   foreach(var group in all.GroupBy(n=>n.Name,StringComparer.OrdinalIgnoreCase))
   {var list=group.ToList();for(var i=0;i<list.Count;i++)for(var j=i+1;j<list.Count;j++)
    {cancellation.ThrowIfCancellationRequested();var a=list[i];var b=list[j];if(!a.Opaque&&!b.Opaque)continue;Wire.Require(overlaps.Count<2000,"Opaque overlap budget exceeded; no partial collision report.");var relation=a.ContainerId is null||b.ContainerId is null?"UnknownContainer":a.ContainerId==b.ContainerId?"SameCandidateContainer":"DifferentOrNestedCandidateContainers";overlaps.Add(new(a.Id,b.Id,a.Name,relation,"Unknown-NoBindingOrCollisionProven"));}}
   return Result();
  });
  cancellation.ThrowIfCancellationRequested();Wire.Require(ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation).Id==provenance.Id,"Opaque inventory provenance changed.");return result;
 }
}
