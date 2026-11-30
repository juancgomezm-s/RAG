using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblIncludedSimpleUse(string Id,string Name,string Role,string OccurrenceId,string SourceUnitPath,string SourceSha256,EvidenceLocation PhysicalLocation,EvidenceLocation VirtualLocation,string SourceEvidenceId,string? ScopeId,string Status,List<string> CandidateDeclarationIds,List<string> Reasons);
public sealed record AblIncludedSimpleUseSkip(string SourceUnitPath,EvidenceLocation PhysicalStatement,string Reason);
public sealed record AblIncludedSimpleUsesReport(string Id,string Version,string ProvenanceReportId,AblExpandedNominalReport Expanded,bool ScanComplete,List<string> BlockReasons,int AssignmentStatementsObserved,List<AblIncludedSimpleUse> Uses,List<AblIncludedSimpleUseSkip> SkippedStatements,bool EffectiveBindingVerified,bool InheritanceSearched,bool RuntimeVerified,string ScopeStatement);
public sealed partial class Workspace
{
 public const string IncludedSimpleUsesVersion="abl-included-simple-uses/1";
 public AblIncludedSimpleUsesReport ReadIncludedSimpleUses(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
 => ReadIncludedUsesCore(structureResultId,dataResultId,includeMapId,false,[],cancellation);
 private AblIncludedSimpleUsesReport ReadIncludedUsesCore(string structureResultId,string dataResultId,string includeMapId,bool expressions,List<AblIncludedAssignment> assignments,CancellationToken cancellation)
 {
  var version=expressions?"abl-included-expression-uses/1":IncludedSimpleUsesVersion;
  var provenance=ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation);var expanded=ReadExpandedOwnMemberScopes(structureResultId,dataResultId,includeMapId,cancellation);
  Wire.Require(expanded.ProvenanceReportId==provenance.Id,"Included usage provenance changed.");var blocked=expanded.BlockReasons.ToList();var uses=new List<AblIncludedSimpleUse>();var skipped=new List<AblIncludedSimpleUseSkip>();int observed=0,totalTokens=0;long links=0;
  AblIncludedSimpleUsesReport Result()=>new(Wire.Id(version,expanded.Id,Wire.Encode(uses),Wire.Encode(skipped),Wire.Encode(blocked)),version,provenance.Id,expanded,blocked.Count==0,blocked,observed,uses,skipped,false,false,false,
   (expressions ? "Closed ASSIGN expression subset: bare targets, names/literals, parentheses and plus; multiple assignments. Syntactic input relationships only, not values, types, execution order or reaching definitions. Statements contained in one physical projection segment. " : "Additional included-source uses only in exact ASSIGN bare-name = bare-name or literal statements contained in one physical projection segment. ")+"Per-invocation nominal candidates, not effective binding. Other statement forms and cross-segment statements excluded explicitly; not exhaustive access discovery. Original root reports and historical graph unchanged. No inherited lookup or runtime claim.");
  if(!expanded.ConstructionComplete)return Result();
  var snapshot=_store.Read(s=>s.Snapshots[expanded.SnapshotId]);
  static bool Contains(EvidenceLocation a,EvidenceLocation b)=>b.ByteOffset>=a.ByteOffset&&b.ByteLength>=0&&b.ByteOffset+b.ByteLength<=a.ByteOffset+a.ByteLength;
  static bool Word(T t,string value)=>t.Kind=="word"&&t.Value.Equals(value,StringComparison.OrdinalIgnoreCase);
  static bool Name(T t)=>t.Kind=="word"&&AblDynamicAnalyzer.Simple(t.Value)&&!t.Value.Contains('.');
  var groups=expanded.Declarations.GroupBy(d=>d.ScopeId).ToDictionary(g=>g.Key,g=>g.GroupBy(d=>d.Declaration.Name,StringComparer.OrdinalIgnoreCase).ToDictionary(n=>n.Key,n=>n.ToList(),StringComparer.OrdinalIgnoreCase));
  List<AblExpandedNominalDeclaration> Lookup(string? scope,string name)=>scope is not null&&groups.TryGetValue(scope,out var names)&&names.TryGetValue(name,out var values)?values:[];
  var physical=provenance.Segments.Where(s=>s.SourceUnitResultId is not null&&s.SourceUnitResultId!=provenance.Root.UnitResultId&&s.SourceLocation is not null&&s.OccurrenceId is not null).GroupBy(s=>s.SourceUnitResultId!).ToList();long bytesBudget=0;var paths=new HashSet<string>(StringComparer.Ordinal);
  foreach(var group in physical)
  {
   cancellation.ThrowIfCancellationRequested();var source=provenance.Units.Single(u=>u.Id==group.Key);var entry=snapshot.Entries.Single(e=>e.Path==source.UnitPath);
   if(paths.Add(source.UnitPath)&&(!TryReserveProjectedSourceBytes(ref bytesBudget,entry.Bytes??long.MaxValue,ProjectedSourceBytesBudget))){blocked.Add("SOURCE_BYTE_BUDGET");break;}
   var lexical=new AblAnalyzer().AnalyzeWithTokens(snapshot,entry,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
   {
    totalTokens+=tokens.Count;if(!complete||totalTokens>50000){blocked.Add("INCLUDED_TOKEN_BUDGET_OR_INCOMPLETE");return;}
    for(var i=0;i<tokens.Count;i++)
    {
     cancellation.ThrowIfCancellationRequested();if(!Word(tokens[i],"ASSIGN"))continue;observed++;if(observed>5000){blocked.Add("ASSIGNMENT_BUDGET");return;}
     var end=FindIncludedStatementEnd(i,tokens.Count,index=>tokens[index].Kind==".",cancellation);
     var range=locate(tokens[i].Start,tokens[Math.Min(end,tokens.Count-1)].End);
     if(end==tokens.Count||end-i>128){skipped.Add(new(source.UnitPath,range,end==tokens.Count?"ASSIGN_STATEMENT_UNTERMINATED":"ASSIGN_STATEMENT_TOKEN_BUDGET"));i=end;continue;}
     var priorBoundary=i==0||tokens[i-1].Kind is "." or ":";
     var exact=priorBoundary&&end<tokens.Count&&end-i==4&&Name(tokens[i+1])&&tokens[i+2].Value=="="&&(Name(tokens[i+3])||tokens[i+3].Kind=="string"&&tokens[i+3].Literal||tokens[i+3].Kind=="word"&&tokens[i+3].Value.Length>0&&tokens[i+3].Value.All(char.IsAsciiDigit));
     List<IncludedAssignmentSyntax> syntax=[];
     if(expressions)exact=priorBoundary&&end<tokens.Count&&TryIncludedAssignments(tokens,i+1,end,out syntax);
     if(!exact){skipped.Add(new(source.UnitPath,range,"ASSIGN_FORM_OUTSIDE_SIMPLE_SUBSET"));i=end;continue;}
     var segments=group.Where(s=>Contains(s.SourceLocation!,range)).ToList();
     if(segments.Count==0){skipped.Add(new(source.UnitPath,range,"STATEMENT_NOT_CONTAINED_IN_ONE_PHYSICAL_SEGMENT"));i=end;continue;}
     var selected=new List<(T Token,string Role)>{(tokens[i+1],"WriteName")};if(Name(tokens[i+3])&&!new[]{"TRUE","FALSE","YES","NO"}.Contains(tokens[i+3].Value,StringComparer.OrdinalIgnoreCase))selected.Add((tokens[i+3],"ReadName"));
     if(expressions)selected=syntax.SelectMany(a=>new[]{(a.Target,"WriteName")}.Concat(a.Reads.Select(t=>(t,"ReadName")))).ToList();
     foreach(var segment in segments)
     {
     var firstUse=uses.Count;
     foreach(var (token,role) in selected)
     {
      cancellation.ThrowIfCancellationRequested();Wire.Require(segment.SourceEvidenceId is not null,"Included source citation missing.");var location=locate(token.Start,token.End);var virtualLocation=new EvidenceLocation(segment.VirtualOffset+location.ByteOffset-segment.SourceLocation!.ByteOffset,location.ByteLength,token.Value);var scopes=expanded.Scopes.Where(s=>s.ParentId is not null&&Contains(s.VirtualExtent,virtualLocation)).ToList();string? scopeId=null;string status="ContextUnknown";List<string> candidates=[];var reasons=new List<string>{"DECLARED_EXPANSION_ONLY","EFFECTIVE_BINDING_UNVERIFIED","INHERITANCE_NOT_SEARCHED"};
      if(scopes.Count!=1)reasons.Add("EXPANDED_ROUTINE_SCOPE_NOT_UNIQUE");else
      {
       var scope=scopes[0];scopeId=scope.Id;var local=Lookup(scope.Id,token.Value);var choices=local.Count>0?local:Lookup(scope.ParentId,token.Value);candidates=choices.Select(d=>d.Declaration.Id).ToList();
       if(choices.Count==0){status="NoOwnOrLocalCandidate";reasons.Add("EXTERNAL_OR_UNKNOWN_NAME");}
       else if(choices.Count>1){status="Ambiguous";reasons.Add("MULTIPLE_DECLARATIONS_IN_SCOPE");}
       else if(choices[0].Declaration.Kind==AblDeclarationKind.Buffer||!choices[0].Declaration.DetailsComplete||choices[0].Declaration.Location.ByteOffset>=virtualLocation.ByteOffset)reasons.Add("UNSUPPORTED_OR_NONPRIOR_LOCAL_NO_FALLBACK");
       else status=local.Count>0?"ExpandedLocalCandidate":"ExpandedOwnCandidate";
      }
      links+=candidates.Count;if(links>20000||uses.Count>=10000){blocked.Add("INCLUDED_USE_OR_LINK_BUDGET");return;}
      uses.Add(new(Wire.Id(version,expanded.Id,segment.Id,location.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),role),token.Value,role,segment.OccurrenceId!,source.UnitPath,source.SourceSha256,location,virtualLocation,segment.SourceEvidenceId!,scopeId,status,candidates,reasons));
     }
     if(expressions)foreach(var assignment in syntax)
     {
      var write=uses.Skip(firstUse).Single(u=>u.Role=="WriteName"&&u.PhysicalLocation.ByteOffset==locate(assignment.Target.Start,assignment.Target.End).ByteOffset);
      var reads=assignment.Reads.Select(t=>uses.Skip(firstUse).Single(u=>u.Role=="ReadName"&&u.PhysicalLocation.ByteOffset==locate(t.Start,t.End).ByteOffset).Id).ToList();
      assignments.Add(new(Wire.Id("included-assignment",write.Id),segment.OccurrenceId!,source.UnitPath,range,locate(assignment.ExpressionStart,assignment.ExpressionEnd),write.Id,reads,"SyntacticInputsOnly",false));
     }
     }
     i=end;
    }
   });
   if(!lexical.Complete)blocked.Add("INCLUDED_SOURCE_READ_INCOMPLETE");if(blocked.Count>0)break;
  }
  cancellation.ThrowIfCancellationRequested();Wire.Require(ReadExpandedOwnMemberScopes(structureResultId,dataResultId,includeMapId,cancellation).Id==expanded.Id,"Sources changed during included use discovery.");
  if(blocked.Count>0){uses.Clear();assignments.Clear();}return Result();
 }
 private static int FindIncludedStatementEnd(int start,int count,Func<int,bool> isTerminator,CancellationToken cancellation)
 {
  var end=start;while(end<count&&!isTerminator(end)){if((end-start)%128==0)cancellation.ThrowIfCancellationRequested();end++;}return end;
 }

}
