using T = Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblNominalScope(string Id, string Kind, string? ParentId, string Name,
    EvidenceLocation Header, EvidenceLocation Extent, string HeaderEvidenceId);
public sealed record AblOwnMemberReference(string AccessId, string Name, string? ScopeId, string Status,
    List<string> DeclarationIds, List<string> DeclarationEvidenceIds, string AccessEvidenceId,
    EvidenceLocation Location, List<string> Reasons);
public sealed record AblOwnMemberReferenceReport(string Id, string Version, string StructureResultId,
    string DataResultId, string SnapshotId, string ProfileId, long Generation, List<AblNominalScope> Scopes,
    List<AblOwnMemberReference> References, int SourceAccesses, int ExcludedAccesses, bool RuntimeVerified, bool EffectiveContextVerified, string ScopeStatement);

/// <summary>Read-only nominal overlay. It never rewrites bindings, dispatch, or runtime certainty.</summary>
public sealed class AblOwnMemberReferenceAnalyzer
{
    public const string Version = "abl-own-member-references/1";
    public AblOwnMemberReferenceReport Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure,
        AblDataResult data, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(structure.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version && structure.Analysis.Complete
            && data.AdapterVersion is AblDataAnalyzer.Version or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.FieldCopyVersion && data.Analysis.Complete && data.StructureResultId == structure.Id
            && structure.SnapshotId == snapshot.Id && data.SnapshotId == snapshot.Id && structure.ProfileId == snapshot.Profile.Fingerprint
            && data.ProfileId == structure.ProfileId && data.Generation == structure.Generation && structure.UnitPath == unit.Path
            && data.UnitPath == unit.Path && structure.SourceSha256 == unit.Sha256 && data.SourceSha256 == unit.Sha256,
            "Nominal references require exact complete structure/data inputs.");
        Wire.Require(data.Analysis.Accesses.Count <= 10000 && structure.Analysis.Routines.Count <= 1000,
            "Nominal reference report budget exceeded.");
        List<AblNominalScope> scopes = []; List<AblOwnMemberReference> references = [];
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, structure.Analysis.TextLimits, cancellation,
            (tokens, locate, complete) =>
            {
                Wire.Require(complete, "Nominal hierarchy requires complete physical tokens.");
                static bool Is(T t, string word) => t.Kind == "word" && t.Value.Equals(word, StringComparison.OrdinalIgnoreCase);
                static bool Contains(EvidenceLocation outer, EvidenceLocation inner) => inner.ByteOffset >= outer.ByteOffset
                    && inner.ByteOffset + inner.ByteLength <= outer.ByteOffset + outer.ByteLength;
                var classHeaders = structure.Analysis.Diagnostics.Select((d,i)=>(d,i))
                    .Where(x=>x.d.Code == "STRUCT_CLASS_DECLARED" && x.d.Location is not null).ToList();
                Wire.Require(classHeaders.Count <= 100, "Class scope budget exceeded.");
                var located = tokens.Select((t,i)=>(Token:t,Index:i,Location:locate(t.Start,t.End))).ToList();
                var tokenAt=located.ToDictionary(t=>t.Location.ByteOffset,t=>t.Index);
                IEnumerable<T> TokensIn(EvidenceLocation range)
                {
                    if(!tokenAt.TryGetValue(range.ByteOffset,out var start))yield break;
                    for(var i=start;i<tokens.Count&&located[i].Location.ByteOffset<range.ByteOffset+range.ByteLength;i++)yield return tokens[i];
                }

                foreach(var (diagnostic,index) in classHeaders)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var header=diagnostic.Location!;
                    var headerTokens=TokensIn(header).ToArray();
                    Wire.Require(AblStructureAnalyzer.ClassHeaderError(headerTokens,out _) is null, "Invalid nominal class header.");
                    var next=classHeaders.Where(x=>x.d.Location!.ByteOffset>header.ByteOffset).Select(x=>x.d.Location!.ByteOffset).DefaultIfEmpty(long.MaxValue).Min();
                    var ends=located.Where(x=>x.Location.ByteOffset>header.ByteOffset&&x.Location.ByteOffset<next
                        &&Is(x.Token,"END")&&x.Index+2<tokens.Count&&Is(tokens[x.Index+1],"CLASS")&&tokens[x.Index+2].Kind==".").ToList();
                    Wire.Require(ends.Count==1,"Ambiguous class closure; hierarchy not invented.");
                    var end=located[ends[0].Index+2].Location;
                    scopes.Add(new(Wire.Id(Version,"class",structure.Id,header.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        "Class",null,headerTokens[1].Value,header,new(header.ByteOffset,end.ByteOffset+end.ByteLength-header.ByteOffset,headerTokens[1].Value),structure.EvidenceByItem["diagnostic:"+index]));
                }
                var classes=scopes.ToList();
                foreach(var routine in structure.Analysis.Routines.Where(r=>r.Kind is AblRoutineKind.Method or AblRoutineKind.Constructor))
                {
                    Wire.Require(routine.Closed&&routine.Body is not null,"Unclosed object routine.");
                    var owners=classes.Where(c=>Contains(c.Extent,routine.Header)&&Contains(c.Extent,routine.Body!)).ToList();
                    Wire.Require(owners.Count==1,"Routine without unique physical class owner.");
                    scopes.Add(new(routine.Id,routine.Kind.ToString(),owners[0].Id,routine.Name,routine.Header,routine.Body!,structure.EvidenceByItem[routine.Id]));
                }
                var staticScopes=scopes.Where(s=>s.ParentId is not null&&TokensIn(s.Header).Any(t=>Is(t,"STATIC"))).Select(s=>s.Id).ToHashSet();
                var statements=data.Analysis.Statements.ToDictionary(s=>s.Id);
                var safeCodes=new HashSet<string>(StringComparer.Ordinal){"STRUCT_CLASS_DECLARED","STRUCT_OBJECT_DISPATCH","STRUCT_CLASS_MEMBER_SCOPE",
                    "STRUCT_USING","STRUCT_ANNOTATION","STRUCT_SCHEMA_UNRESOLVED","STRUCT_IMPLICIT_ASSIGNMENT","STRUCT_ASSIGN_COMPLEX","STRUCT_DATA_TARGET","STRUCT_MULTI_RECORD","STRUCT_OBJECT_RETURN"};
                var diagnostics=structure.Analysis.Diagnostics.Where(d=>!safeCodes.Contains(d.Code)&&!d.Code.StartsWith("STRUCT_CALL_",StringComparison.Ordinal)).ToList();
                foreach(var access in data.Analysis.Accesses.Where(a=>a.Name is not null && a.Role is "ReadName" or "WriteName"))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var statement=statements[access.StatementId];var name=access.Name!;var reasons=new List<string>{"NOMINAL_TEXT_ONLY","INHERITANCE_NOT_SEARCHED","RUNTIME_AND_EFFECTIVE_CONTEXT_UNVERIFIED"};
                    var routines=scopes.Where(s=>s.ParentId is not null&&Contains(s.Extent,access.Location)).ToList();
                    var scope=routines.Count==1?routines[0]:null;var owner=scope is null?null:classes.Single(c=>c.Id==scope.ParentId);
                    var status="Unresolved";List<AblDeclaration> candidates=[];
                    var position=tokenAt.GetValueOrDefault(access.Location.ByteOffset,-1);
                    var qualified=position<0||position>0&&tokens[position-1].Kind==":";
                    var opaque=diagnostics.Any(d=>d.Location is null||d.Code is "STRUCT_INCLUDE" or "STRUCT_INCLUDE_UNCLOSED" or "STRUCT_PREPROCESSOR"
                        ||scope is not null&&Contains(scope.Extent,d.Location)
                        ||owner is not null&&Contains(owner.Extent,d.Location)&&!scopes.Any(s=>s.ParentId==owner.Id&&Contains(s.Extent,d.Location)));
                    var staticRoutine=scope is not null&&staticScopes.Contains(scope.Id);
                    if(scope is null||statement.ScopeId!=scope.Id||statement.FormUnknown||qualified||opaque||staticRoutine)
                    {status="ContextUnknown";reasons.Add(staticRoutine?"STATIC_CONTEXT_NOT_SUPPORTED":"SCOPE_OR_SYNTAX_NOT_PROVEN");}
                    else
                    {
                        candidates=structure.Analysis.Declarations.Where(d=>d.ScopeId==scope.Id&&d.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToList();
                        var local=candidates.Count>0;
                        if(!local)candidates=structure.Analysis.Declarations.Where(d=>d.DeclaringClass==owner!.Name&&Contains(owner.Extent,d.Location)
                            &&d.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToList();
                        if(candidates.Count>1){status="Ambiguous";reasons.Add("MULTIPLE_DECLARATIONS_IN_SAME_NOMINAL_SCOPE");}
                        else if(candidates.Count==1)
                        {
                            var declaration=candidates[0];
                            if(!declaration.DetailsComplete||declaration.Location.ByteOffset>=access.Location.ByteOffset||declaration.Kind==AblDeclarationKind.Buffer)
                            {status="ContextUnknown";reasons.Add("INCOMPLETE_NONPRIOR_OR_BUFFER_DECLARATION");}
                            else status=local?"LocalShadowCandidate":"OwnMemberCandidate";
                        }
                        else reasons.Add("NO_OWN_OR_LOCAL_DECLARATION");
                    }
                    references.Add(new(access.Id,name,scope?.Id,status,candidates.Select(d=>d.Id).ToList(),
                        candidates.Select(d=>structure.EvidenceByItem[d.Id]).ToList(),data.EvidenceByItem[access.Id],access.Location,reasons));
                }
            });
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(lexical.Complete,"Physical read incomplete; report not published.");
        var identity=Wire.Id(Version,structure.Id,data.Id,Wire.Encode(scopes),Wire.Encode(references));
        return new(identity,Version,structure.Id,data.Id,snapshot.Id,structure.ProfileId,structure.Generation,scopes,references,data.Analysis.Accesses.Count,data.Analysis.Accesses.Count-references.Count,false,false,
            "Only bare ReadName/WriteName accesses from the supplied data unit; not a complete inventory of all member uses. Nominal own-class/local declaration candidates with physical evidence; no inherited lookup, dispatch, runtime value or effective context verified. Historical data bindings unchanged.");
    }
}

public sealed partial class Workspace
{
    public AblOwnMemberReferenceReport ReadOwnMemberReferences(string structureResultId,string dataResultId,CancellationToken cancellation=default)
    {
        var input=_store.Read(state=>
        {
            Wire.Require(state.StructureUnits.TryGetValue(structureResultId,out var structure)&&CurrentStructure(state,structure),"Structure is not current.");
            Wire.Require(state.DataUnits.TryGetValue(dataResultId,out var data)&&CurrentData(state,data)&&data.StructureResultId==structure.Id,"Data is not current or belongs to another structure.");
            return (Structure:structure,Data:data,Snapshot:state.Snapshots[structure.SnapshotId]);
        });
        var report=new AblOwnMemberReferenceAnalyzer().Analyze(input.Snapshot,input.Snapshot.Entries.Single(e=>e.Path==input.Structure.UnitPath),input.Structure,input.Data,cancellation);
        _store.Read(state=>{Wire.Require(CurrentStructure(state,input.Structure)&&CurrentData(state,input.Data),"Inputs changed while computing nominal references.");return 0;});
        return report;
    }
}
