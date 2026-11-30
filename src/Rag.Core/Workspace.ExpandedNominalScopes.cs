using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblExpandedNominalScope(string Id,string Kind,string? ParentId,string Name,EvidenceLocation VirtualHeader,EvidenceLocation VirtualExtent,List<AblProjectedControlOriginSlice> HeaderOrigins);
public sealed record AblExpandedNominalDeclaration(AblDeclaration Declaration,string ScopeId,string Status,List<string> SameScopeDeclarationIds,List<string> ShadowedOwnDeclarationIds,List<AblProjectedControlOriginSlice> Origins);
public sealed record AblExpandedNominalReport(string Id,string Version,string ProvenanceReportId,string SnapshotId,string ProfileId,long Generation,
    string IncludeMapId,string RootId,string RootPath,long VirtualLength,bool ConstructionComplete,List<string> BlockReasons,
    List<AblExpandedNominalScope> Scopes,List<AblExpandedNominalDeclaration> Declarations,List<AblDiagnostic> Diagnostics,
    bool SymbolsResolved,bool EffectiveExpansionVerified,bool RuntimeVerified,string ScopeStatement)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblExpandedTypedDeclaration>? TypedDeclarations { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? UseBindingBlockReasons { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblTerminalFinallyCertificate>? TerminalFinallyCertificates { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblLabeledWhileCertificate>? LabeledWhileCertificates { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblAvailableElseCertificate>? AvailableElseCertificates { get; init; }
}
public sealed partial class Workspace
{
    public const string ExpandedNominalVersion="abl-expanded-nominal-scopes/2";
    public AblExpandedNominalReport ReadExpandedOwnMemberScopes(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        => ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,false,cancellation);
    public const string ExpandedTypedNominalVersion="abl-expanded-nominal-scopes/3";
    public AblExpandedNominalReport ReadExpandedTypedScopes(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        => ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation);
    public const string ExpandedRichTypedNominalVersion="abl-expanded-nominal-scopes/4";
    public AblExpandedNominalReport ReadExpandedRichTypedScopes(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        => ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation,extended:true);
    private AblExpandedNominalReport ReadExpandedNominalScopesCore(string structureResultId,string dataResultId,string includeMapId,bool typed,CancellationToken cancellation,
        Action<AblExpandedNominalReport,ReadOnlyMemory<byte>,AnalysisProfile,AblProjectedControlAnalysis>? observe=null,bool extended=false,bool terminalFinally=false,bool labeledWhile=false,bool availableElse=false)
    {
        var version=availableElse?ExpandedAvailableElseVersion:labeledWhile?ExpandedLabeledWhileVersion:terminalFinally?ExpandedTerminalFinallyVersion:extended?ExpandedRichTypedNominalVersion:typed?ExpandedTypedNominalVersion:ExpandedNominalVersion;
        var provenance=ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation);
        var report=_store.Read(state=>
        {
            cancellation.ThrowIfCancellationRequested();var map=RequireProfileIncludeMap(state,includeMapId);var root=map.Projection.Roots.Single(r=>r.Id==provenance.Root.Id);
            var snapshot=state.Snapshots[map.SnapshotId];var reasons=new List<string>();var scopes=new List<AblExpandedNominalScope>();var declarations=new List<AblExpandedNominalDeclaration>();var diagnostics=new List<AblDiagnostic>();
            var typedDeclarations=new List<AblExpandedTypedDeclaration>();var finallyCertificates=new List<AblTerminalFinallyCertificate>();var labelCertificates=new List<AblLabeledWhileCertificate>();var elseCertificates=new List<AblAvailableElseCertificate>();
            AblExpandedNominalReport Result()
            {
                var result=new AblExpandedNominalReport(Wire.Id(version,provenance.Id,Wire.Encode(reasons),Wire.Encode(scopes),Wire.Encode(declarations),Wire.Encode(diagnostics)),version,provenance.Id,
                snapshot.Id,map.ProfileId,map.Generation,map.Id,root.Id,root.UnitPath,root.VirtualLength,reasons.Count==0,reasons,scopes,declarations,diagnostics,false,false,false,
                "Candidate expanded nominal scopes/declarations only; virtual coordinates mapped to physical slices or explicit generated anchors. Shadowing is a nominal declaration relation, not resolution of uses or validation of execution/inheritance. /1 and /2 unchanged; no persistent graph or evidence created.");
                var typedResult= !typed?result:result with { Id=Wire.Id(result.Id,Wire.Encode(typedDeclarations)),TypedDeclarations=typedDeclarations,
                    UseBindingBlockReasons=["TYPED_NAMESPACE_INTERACTIONS_NOT_RESOLVED","UNQUALIFIED_FIELD_LOOKUP_NOT_IMPLEMENTED","EFFECTIVE_EXPANSION_UNVERIFIED"],
                    ScopeStatement=extended?"Typed scope construction /4 with /7 explicit field options, before-table, index and data-relation clauses. Values, constraints, schema compatibility, runtime and uses remain unverified. /2 and /3 unchanged.":"Typed candidate scope construction /3 over persisted /6 data and verified physical include slices. Targets remain syntax candidates, never AVM bindings. Field and handle interactions forbid promotion to existing scalar-use consumers. Historical /2 remains unchanged." };
                var finalResult= !terminalFinally?typedResult:typedResult with {Id=Wire.Id(typedResult.Id,Wire.Encode(reasons.Count==0?finallyCertificates:[])),TerminalFinallyCertificates=reasons.Count==0?finallyCertificates:[],ScopeStatement="Nominal /5 with /7 typed data and certified terminal method FINALLY cleanup only. No execution order, error semantics, cleanup success or use binding asserted. LABEL/ELSE remain unsupported; historical /2,/3,/4 unchanged."};
                var labeledResult= !labeledWhile?finalResult:finalResult with {Id=Wire.Id(finalResult.Id,Wire.Encode(reasons.Count==0?labelCertificates:[])),LabeledWhileCertificates=reasons.Count==0?labelCertificates:[],ScopeStatement="Nominal /6: terminal FINALLY plus certified unique label on DO WHILE identifier in METHOD. Block ancestry and bytes are syntax only, not LEAVE/RETRY binding or runtime. ELSE remains unsupported; /2-/5 unchanged."};
                return !availableElse?labeledResult:labeledResult with {Id=Wire.Id(labeledResult.Id,Wire.Encode(reasons.Count==0?elseCertificates:[])),AvailableElseCertificates=reasons.Count==0?elseCertificates:[],ScopeStatement="Nominal /7: certified IF AVAILABLE simple-name with two ASSIGN statement branches in METHOD. Branch association is textual only; availability, assignment semantics, namespaces, execution and uses remain unverified. /2-/6 unchanged."};
            }
            if(!root.Complete||root.Truncated||root.Issues.Count>0)reasons.Add("INCLUDE_ROOT_INCOMPLETE");
            if(provenance.ProfileUnknowns.Count>0)reasons.Add("DECLARED_PROFILE_INCOMPLETE");
            if(root.VirtualLength>1024*1024)reasons.Add("VIRTUAL_BYTE_BUDGET");
            if(provenance.Segments.Any(s=>s.Kind=="ProfileSubstitution"))reasons.Add("PROFILE_SUBSTITUTION_SCOPE_UNSUPPORTED");
            if(!AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName,out var encoding))reasons.Add("ENCODING_UNSUPPORTED");
            if(reasons.Count>0)return Result();
            var units=state.IncludeProfilePreprocessing!.Units;var bytesByUnit=new Dictionary<string,byte[]>(StringComparer.Ordinal);var bytesByPath=new Dictionary<string,byte[]>(StringComparer.Ordinal);long total=0;
            var origins=new List<AblProjectedControlOrigin>();using var projected=new MemoryStream((int)root.VirtualLength);
            try
            {
                foreach(var source in provenance.Units)
                {
                    cancellation.ThrowIfCancellationRequested();var unit=units[source.Id];var entry=snapshot.Entries.Single(e=>e.Path==unit.UnitPath);
                    if(!bytesByPath.TryGetValue(unit.UnitPath,out var bytes))
                    {
                        if(entry.Bytes is not {} length||!TryReserveProjectedSourceBytes(ref total,length,ProjectedSourceBytesBudget))throw new ProjectionReconstructionFailure("SOURCE_TOTAL_BYTE_BUDGET","Source budget exceeded.");
                        bytes=ReadProjectedIncludeSource(snapshot,unit,cancellation);bytesByPath.Add(unit.UnitPath,bytes);
                    }
                    bytesByUnit.Add(unit.Id,bytes);
                }
                foreach(var segment in provenance.Segments.OrderBy(s=>s.VirtualOffset))
                {
                    cancellation.ThrowIfCancellationRequested();if(segment.VirtualOffset!=projected.Length||segment.VirtualLength<=0)throw new ProjectionReconstructionFailure("SEGMENT_LAYOUT_INVALID","Noncontiguous segments.");
                    var anchor=units[segment.AnchorUnitResultId];byte[] chunk;string? path=null,hash=null;long? offset=null;
                    if(segment.SourceLocation is {} location&&segment.SourceUnitResultId is {} sourceId)
                    {
                        var bytes=bytesByUnit[sourceId];var unit=units[sourceId];
                        if(location.ByteOffset<0||location.ByteLength!=segment.VirtualLength||location.ByteLength>bytes.LongLength||location.ByteOffset>bytes.LongLength-location.ByteLength)throw new ProjectionReconstructionFailure("SOURCE_RANGE_INVALID","Invalid physical slice.");
                        chunk=bytes.AsSpan((int)location.ByteOffset,(int)location.ByteLength).ToArray();path=unit.UnitPath;hash=unit.SourceSha256;offset=location.ByteOffset;
                    }
                    else if(segment.Kind=="GeneratedSpace")chunk=GeneratedSpaceBytes(map,segment,units,encoding);
                    else throw new ProjectionReconstructionFailure("SEGMENT_KIND_UNSUPPORTED","No physical source or known generated space.");
                    if(chunk.LongLength!=segment.VirtualLength)throw new ProjectionReconstructionFailure("SEGMENT_LENGTH_MISMATCH","Incorrect reconstructed length.");
                    projected.Write(chunk);origins.Add(new(segment.Id,segment.VirtualOffset,segment.VirtualLength,segment.Kind,path,hash,offset,anchor.UnitPath,anchor.SourceSha256,segment.AnchorLocation.ByteOffset,segment.OccurrenceId,segment.SourceEvidenceId,segment.EvidenceId));
                }
                if(projected.Length!=root.VirtualLength)throw new ProjectionReconstructionFailure("ROOT_LENGTH_MISMATCH","Incomplete reconstruction.");
            }
            catch(ProjectionReconstructionFailure e){reasons.Add(e.Code);return Result();}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException){reasons.Add("SOURCE_READ_UNVERIFIED");return Result();}
            var textLimits=new AblLimits(MaxFileBytes:1024*1024,MaxTokens:50000);var structure=new AblStructureAnalyzer().AnalyzeProjected(projected.ToArray(),snapshot.Profile,textLimits,new(MaxItems:5000),cancellation,typed,extended);
            diagnostics.AddRange(structure.Diagnostics);
            var mapper=new AblProjectedControlAnalysis("range-map-only",map.Id,root.Id,root.UnitPath,root.VirtualLength,new(false,true,0,[],[],[],textLimits,new()),origins,true,false,true,false,"");
            if(terminalFinally)finallyCertificates=CertifyTerminalFinally(projected.ToArray(),snapshot.Profile,structure,mapper,cancellation);
            if(labeledWhile)labelCertificates=CertifyLabeledWhile(projected.ToArray(),snapshot.Profile,structure,mapper,cancellation);
            if(availableElse)elseCertificates=CertifyAvailableElse(projected.ToArray(),snapshot.Profile,structure,mapper,cancellation);
            var safe=new HashSet<string>(StringComparer.Ordinal){"STRUCT_CLASS_DECLARED","STRUCT_CLASS_MEMBER_SCOPE","STRUCT_USING","STRUCT_ANNOTATION","STRUCT_SCHEMA_UNRESOLVED","STRUCT_IMPLICIT_ASSIGNMENT","STRUCT_ASSIGN_COMPLEX","STRUCT_DATA_TARGET","STRUCT_MULTI_RECORD","STRUCT_OBJECT_RETURN","STRUCT_OBJECT_DISPATCH"};
            if(!structure.Complete)reasons.Add("VIRTUAL_STRUCTURE_INCOMPLETE");
            // No diagnostic whitelist for typed data: each context marker must have
            // an exact, complete typed declaration certificate produced by the closed parser.
            if(structure.Diagnostics.Any(d=>!safe.Contains(d.Code)&&!d.Code.StartsWith("STRUCT_CALL_",StringComparison.Ordinal)
                && !(typed && TypedContextCertificate(structure,d,extended))
                && !(terminalFinally&&d.Code=="STRUCT_FINALLY"&&finallyCertificates.Count(c=>c.VirtualHeader==d.Location)==1)
                && !(labeledWhile&&d.Code=="STRUCT_LABEL"&&labelCertificates.Count(c=>c.VirtualLabel==d.Location)==1)
                && !(availableElse&&d.Code=="STRUCT_ELSE_GUARD_UNMODELED"&&elseCertificates.Count(c=>c.VirtualElse==d.Location)==1)))reasons.Add("UNSUPPORTED_SCOPE_OR_SYNTAX");
            if(reasons.Count>0)return Result();
            // Reuse the established range mapper; this container is not a control analysis claim.
            
            static bool Contains(EvidenceLocation outer,EvidenceLocation inner)=>inner.ByteOffset>=outer.ByteOffset&&inner.ByteOffset+inner.ByteLength<=outer.ByteOffset+outer.ByteLength;
            var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(projected.ToArray(),snapshot.Profile.EncodingName,textLimits,cancellation,(tokens,locate,complete)=>
            {
                if(!complete){reasons.Add("VIRTUAL_TOKENS_INCOMPLETE");return;}
                static bool Is(T t,string word)=>t.Kind=="word"&&t.Value.Equals(word,StringComparison.OrdinalIgnoreCase);
                if(structure.Routines.Any(r=>tokens.Any(t=>Is(t,"STATIC")&&Contains(r.Header,locate(t.Start,t.End))))){reasons.Add("STATIC_SCOPE_UNSUPPORTED");return;}
                var headers=structure.Diagnostics.Where(d=>d.Code=="STRUCT_CLASS_DECLARED"&&d.Location is not null).Select(d=>d.Location!).OrderBy(l=>l.ByteOffset).ToList();
                if(headers.Count is 0 or >100){reasons.Add("CLASS_HEADER_COUNT_UNSUPPORTED");return;}
                for(var n=0;n<headers.Count;n++)
                {
                    var header=headers[n];var boundary=n+1<headers.Count?headers[n+1].ByteOffset:long.MaxValue;
                    var ht=tokens.Where(t=>Contains(header,locate(t.Start,t.End))).ToArray();
                    var ends=Enumerable.Range(0,Math.Max(0,tokens.Count-2)).Where(i=>Is(tokens[i],"END")&&Is(tokens[i+1],"CLASS")&&tokens[i+2].Kind=="."&&locate(tokens[i].Start,tokens[i].End).ByteOffset>header.ByteOffset&&locate(tokens[i].Start,tokens[i].End).ByteOffset<boundary).ToList();
                    if(AblStructureAnalyzer.ClassHeaderError(ht,out _) is not null||ends.Count!=1){reasons.Add("CLASS_CLOSURE_AMBIGUOUS");return;}
                    var end=locate(tokens[ends[0]+2].Start,tokens[ends[0]+2].End);scopes.Add(new(Wire.Id(version,provenance.Id,"class",header.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture)),"Class",null,ht[1].Value,header,new(header.ByteOffset,end.ByteOffset+end.ByteLength-header.ByteOffset,null),mapper.MapVirtualRange(header.ByteOffset,header.ByteLength)));
                }
            });
            cancellation.ThrowIfCancellationRequested();if(!lexical.Complete)reasons.Add("VIRTUAL_TOKENS_INCOMPLETE");
            if(reasons.Count>0){scopes.Clear();return Result();}
            var classes=scopes.ToList();
            var routineScopes=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var routine in structure.Routines)
            {
                cancellation.ThrowIfCancellationRequested();
                if(routine.Kind is not (AblRoutineKind.Method or AblRoutineKind.Constructor)||!routine.Closed||routine.Body is null){reasons.Add("ROUTINE_SCOPE_UNSUPPORTED");break;}
                var owners=classes.Where(c=>Contains(c.VirtualExtent,routine.Header)&&Contains(c.VirtualExtent,routine.Body)).ToList();
                if(owners.Count!=1){reasons.Add("ROUTINE_OWNER_AMBIGUOUS");break;}
                var routineScopeId=Wire.Id(version,provenance.Id,"routine",routine.Id);routineScopes.Add(routine.Id,routineScopeId);
                scopes.Add(new(routineScopeId,routine.Kind.ToString(),owners[0].Id,routine.Name,routine.Header,routine.Body,mapper.MapVirtualRange(routine.Header.ByteOffset,routine.Header.ByteLength)));
            }
            var assignments=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var declaration in structure.Declarations)
            {
                cancellation.ThrowIfCancellationRequested();
                var owners=declaration.DeclaringClass is not null?classes.Where(c=>c.Name==declaration.DeclaringClass&&Contains(c.VirtualExtent,declaration.Location)).ToList()
                    :scopes.Where(s=>s.ParentId is not null&&routineScopes.TryGetValue(declaration.ScopeId??"",out var mappedScope)&&s.Id==mappedScope&&(Contains(s.VirtualExtent,declaration.Location)||Contains(s.VirtualHeader,declaration.Location))).ToList();
                if(owners.Count!=1||!declaration.DetailsComplete){reasons.Add("DECLARATION_SCOPE_UNPROVEN");break;}
                assignments.Add(declaration.Id,owners[0].Id);
            }
            if(reasons.Count>0){scopes.Clear();return Result();}
            if(typed)
            {
                var typedResult=BuildExpandedTypedDeclarations(structure,scopes,routineScopes,mapper,cancellation,version);
                if(typedResult is null){reasons.Add("TYPED_SCOPE_OR_RELATION_UNPROVEN");scopes.Clear();return Result();}
                typedDeclarations.AddRange(typedResult);
            }
            var relations=BuildExpandedNominalRelations(structure.Declarations,assignments,scopes,cancellation);
            if(relations is null){reasons.Add("DECLARATION_RELATION_BUDGET");scopes.Clear();typedDeclarations.Clear();return Result();}
            foreach(var relation in relations)
            {
                cancellation.ThrowIfCancellationRequested();
                declarations.Add(new(relation.Declaration,relation.ScopeId,relation.Status,relation.SameScopeDeclarationIds,relation.ShadowedOwnDeclarationIds,mapper.MapVirtualRange(relation.Declaration.Location.ByteOffset,relation.Declaration.Location.ByteLength)));
            }
            var final=Result();observe?.Invoke(final,projected.ToArray(),snapshot.Profile,mapper);return final;
        });
        cancellation.ThrowIfCancellationRequested();Wire.Require(ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation).Id==provenance.Id,"Provenance changed during expanded scope reconstruction.");return report;
    }
    internal sealed record ExpandedNominalRelation(AblDeclaration Declaration,string ScopeId,string Status,List<string> SameScopeDeclarationIds,List<string> ShadowedOwnDeclarationIds);
    internal static List<ExpandedNominalRelation>? BuildExpandedNominalRelations(IEnumerable<AblDeclaration> input,IReadOnlyDictionary<string,string> assignments,IReadOnlyList<AblExpandedNominalScope> scopes,CancellationToken cancellation)
    {
        var scopeIndex=scopes.ToDictionary(s=>s.Id,StringComparer.Ordinal);
        var groups=new Dictionary<string,Dictionary<string,List<string>>>(StringComparer.Ordinal);
        var declarations=new List<AblDeclaration>();
        foreach(var declaration in input)
        {
            cancellation.ThrowIfCancellationRequested();declarations.Add(declaration);
            var scopeId=assignments[declaration.Id];
            if(!groups.TryGetValue(scopeId,out var names))groups.Add(scopeId,names=new(StringComparer.OrdinalIgnoreCase));
            if(!names.TryGetValue(declaration.Name,out var ids))names.Add(declaration.Name,ids=[]);
            ids.Add(declaration.Id);
        }
        List<string> Lookup(string? scope,string name)=>scope is not null&&groups.TryGetValue(scope,out var names)&&names.TryGetValue(name,out var ids)?ids:[];
        long budget=0;var result=new List<ExpandedNominalRelation>();
        foreach(var declaration in declarations)
        {
            cancellation.ThrowIfCancellationRequested();var scope=scopeIndex[assignments[declaration.Id]];
            var same=Lookup(scope.Id,declaration.Name);var shadows=Lookup(scope.ParentId,declaration.Name);
            budget+=same.Count+shadows.Count;if(budget>20000)return null;
            var status=same.Count>1?"AmbiguousSameScope":scope.ParentId is null?"OwnDeclarationCandidate":shadows.Count>0?"LocalShadowCandidate":"LocalDeclarationCandidate";
            result.Add(new(declaration,scope.Id,status,same.ToList(),shadows.ToList()));
        }
        return result;
    }

}



