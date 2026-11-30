namespace Rag.Core;
public sealed record AblExpandedUseContrast(string AccessId,string Name,string BaselineStatus,string Status,string? ExpandedScopeId,
    EvidenceLocation PhysicalLocation,EvidenceLocation? VirtualLocation,string AccessEvidenceId,List<string> CandidateDeclarationIds,List<string> Reasons);
public sealed record AblExpandedUseContrastReport(string Id,string Version,string ProvenanceReportId,AblOwnMemberReferenceReport Baseline,
    AblExpandedNominalReport Expanded,bool ComparisonComplete,List<string> BlockReasons,List<AblExpandedUseContrast> References,
    bool EffectiveBindingVerified,bool InheritanceSearched,bool RuntimeVerified,string ScopeStatement);
public sealed partial class Workspace
{
    public const string ExpandedUseContrastVersion="abl-expanded-own-member-contrast/1";
    public AblExpandedUseContrastReport ContrastExpandedOwnMemberUses(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        =>ContrastExpandedOwnMemberUsesCore(structureResultId,dataResultId,includeMapId,cancellation,false);
    public const string RichExpandedUseContrastVersion="abl-expanded-own-member-contrast/2";
    public AblExpandedUseContrastReport ContrastRichExpandedOwnMemberUses(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        =>ContrastExpandedOwnMemberUsesCore(structureResultId,dataResultId,includeMapId,cancellation,true);
    public const string CertifiedExpandedUseContrastVersion="abl-expanded-own-member-contrast/3";
    public AblExpandedUseContrastReport ContrastCertifiedExpandedOwnMemberUses(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        =>ContrastExpandedOwnMemberUsesCore(structureResultId,dataResultId,includeMapId,cancellation,true,true);
    private AblExpandedUseContrastReport ContrastExpandedOwnMemberUsesCore(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation,bool rich,bool certified=false)
    {
        var version=certified?CertifiedExpandedUseContrastVersion:rich?RichExpandedUseContrastVersion:ExpandedUseContrastVersion;
        var provenance=ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation);var baseline=provenance.Baseline;
        var forms=new List<CertifiedNominalAccessForm>();var formBlocks=new List<string>();
        var expanded=certified?ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation,
            (report,bytes,profile,mapper)=>forms=CertifyNominalAccessForms(report,bytes,profile,mapper,formBlocks,cancellation),extended:true,terminalFinally:true,labeledWhile:true,availableElse:true)
            :rich?ReadExpandedAvailableElseScopes(structureResultId,dataResultId,includeMapId,cancellation):ReadExpandedOwnMemberScopes(structureResultId,dataResultId,includeMapId,cancellation);
        Wire.Require(expanded.ProvenanceReportId==provenance.Id,"Expanded scope provenance changed.");
        long candidateLinks=0;List<AblExpandedUseContrast> references=[];var blocked=expanded.BlockReasons.ToList();
        blocked.AddRange(formBlocks);
        AblExpandedUseContrastReport Result()=>new(Wire.Id(version,baseline.Id,expanded.Id,Wire.Encode(references),Wire.Encode(blocked)),version,provenance.Id,baseline,expanded,
            blocked.Count==0,blocked,references,false,false,false,
            (rich?"Nominal /7 with conservative typed-name collision veto; no namespace equivalence or field lookup inferred. ":"")+"Contrast of existing bare physical-root accesses with candidate expanded declarations. Does not discover uses inside includes or replace /1 statuses/historical data bindings. Local scope takes precedence without fallback past an ambiguous, nonprior or unsupported local. No effective symbol binding, inherited lookup, runtime behavior or atomic source snapshot verified.");
        if(!expanded.ConstructionComplete||blocked.Count>0)return Result();
        var input=_store.Read(state=>
        {
            Wire.Require(state.StructureUnits.TryGetValue(structureResultId,out var structure)&&CurrentStructure(state,structure),"Structure became obsolete.");
            Wire.Require(state.DataUnits.TryGetValue(dataResultId,out var data)&&CurrentData(state,data)&&data.StructureResultId==structure.Id,"Data became obsolete.");
            return(Structure:structure,Data:data,Snapshot:state.Snapshots[baseline.SnapshotId]);
        });
        static bool Contains(EvidenceLocation outer,EvidenceLocation inner)=>inner.ByteOffset>=outer.ByteOffset&&inner.ByteOffset+inner.ByteLength<=outer.ByteOffset+outer.ByteLength;
        var accessById=input.Data.Analysis.Accesses.ToDictionary(a=>a.Id);var statements=input.Data.Analysis.Statements.ToDictionary(s=>s.Id);
        var lexical=new AblAnalyzer().AnalyzeWithTokens(input.Snapshot,input.Snapshot.Entries.Single(e=>e.Path==input.Structure.UnitPath),input.Structure.Analysis.TextLimits,cancellation,(tokens,locate,complete)=>
        {
            Wire.Require(complete,"Physical access tokens incomplete.");var at=tokens.Select((t,i)=>(Token:t,Index:i,Location:locate(t.Start,t.End))).ToDictionary(x=>x.Location.ByteOffset);
            foreach(var reference in baseline.References)
            {
                cancellation.ThrowIfCancellationRequested();var reasons=new List<string>{"NOMINAL_CANDIDATE_ONLY","INHERITANCE_NOT_SEARCHED","EFFECTIVE_BINDING_UNVERIFIED"};string status="ContextUnknown";string? scopeId=null;EvidenceLocation? virtualLocation=null;List<string> candidates=[];
                var access=accessById[reference.AccessId];var statement=statements[access.StatementId];
                var bare=at.TryGetValue(reference.Location.ByteOffset,out var token)&&token.Token.Kind=="word"&&token.Token.Value.Equals(reference.Name,StringComparison.OrdinalIgnoreCase)&&token.Location.ByteLength==reference.Location.ByteLength
                    &&!reference.Name.Contains('.')&&(token.Index==0||tokens[token.Index-1].Kind!=":")&&(token.Index+1>=tokens.Count||tokens[token.Index+1].Kind!=":");
                var segments=provenance.Segments.Where(s=>s.SourceUnitResultId==provenance.Root.UnitResultId&&s.SourceLocation is {} physical&&Contains(physical,reference.Location)).ToList();
                var form=forms.SingleOrDefault(f=>f.SourcePath==input.Structure.UnitPath&&f.SourceSha256==input.Structure.SourceSha256
                    &&f.NameLocation.ByteOffset==reference.Location.ByteOffset&&f.NameLocation.ByteLength==reference.Location.ByteLength
                    &&f.StatementLocation.ByteOffset==statement.Location.ByteOffset&&f.StatementLocation.ByteLength==statement.Location.ByteLength
                    &&f.Name.Equals(reference.Name,StringComparison.OrdinalIgnoreCase)&&f.Operation==statement.Operation&&f.Role==access.Role);
                if(form is not null)reasons.Add(form.Reason);
                if((!bare||statement.FormUnknown)&&form is null){reasons.Add("ACCESS_FORM_NOT_PROVEN");}
                else if(segments.Count!=1){reasons.Add("PHYSICAL_TO_VIRTUAL_NOT_UNIQUE");}
                else
                {
                    var segment=segments[0];virtualLocation=new(segment.VirtualOffset+reference.Location.ByteOffset-segment.SourceLocation!.ByteOffset,reference.Location.ByteLength,reference.Name);
                    var scopes=expanded.Scopes.Where(s=>s.ParentId is not null&&Contains(s.VirtualExtent,virtualLocation)).ToList();
                    if(scopes.Count!=1){reasons.Add("EXPANDED_ROUTINE_SCOPE_NOT_UNIQUE");}
                    else
                    {
                        var scope=scopes[0];scopeId=scope.Id;
                        // The physical data unit must already place the access in the same nominal routine; don't repair unknown physical syntax.
                        var physicalScope=baseline.Scopes.SingleOrDefault(s=>s.Id==statement.ScopeId&&s.ParentId is not null);
                        var physicalOwner=physicalScope is null?null:baseline.Scopes.SingleOrDefault(s=>s.Id==physicalScope.ParentId);
                        var expandedOwner=expanded.Scopes.Single(s=>s.Id==scope.ParentId);
                        bool SamePhysicalHeader(AblExpandedNominalScope candidate,AblNominalScope original)
                        {
                            long cursor=original.Header.ByteOffset;
                            foreach(var origin in candidate.HeaderOrigins.OrderBy(o=>o.VirtualOffset))
                            {
                                if(origin.SourceUnitPath!=input.Structure.UnitPath||origin.SourceSha256!=input.Structure.SourceSha256||origin.SourceByteOffset!=cursor)return false;
                                cursor+=origin.VirtualLength;
                            }
                            return cursor==original.Header.ByteOffset+original.Header.ByteLength&&candidate.VirtualHeader.ByteLength==original.Header.ByteLength;
                        }
                        if(physicalScope is null||physicalOwner is null||physicalScope.Name!=scope.Name||physicalScope.Kind!=scope.Kind||physicalOwner.Name!=expandedOwner.Name
                            ||!SamePhysicalHeader(scope,physicalScope)||!SamePhysicalHeader(expandedOwner,physicalOwner)){reasons.Add("PHYSICAL_EXPANDED_SCOPE_MISMATCH");}
                        else
                        {
                            var local=expanded.Declarations.Where(d=>d.ScopeId==scope.Id&&d.Declaration.Name.Equals(reference.Name,StringComparison.OrdinalIgnoreCase)).ToList();
                            var choices=local.Count>0?local:expanded.Declarations.Where(d=>d.ScopeId==scope.ParentId&&d.Declaration.Name.Equals(reference.Name,StringComparison.OrdinalIgnoreCase)).ToList();
                            candidates=choices.Select(d=>d.Declaration.Id).ToList();
                            var typedCollision=rich&&expanded.TypedDeclarations!.Any(d=>(d.ScopeId==scope.Id||d.ScopeId==scope.ParentId)&&d.Declaration.Name.Equals(reference.Name,StringComparison.OrdinalIgnoreCase));
                            if(typedCollision){status="TypedNameInteractionUnknown";reasons.Add("TYPED_NAME_INTERACTION_UNRESOLVED_NO_FALLBACK");}
                            else if(choices.Count==0){status="NoOwnOrLocalCandidate";reasons.Add("INHERITED_AND_EXTERNAL_NAMES_NOT_RESOLVED");}
                            else if(choices.Count>1){status="Ambiguous";reasons.Add("MULTIPLE_DECLARATIONS_IN_NOMINAL_SCOPE");}
                            else if(choices[0].Declaration.Kind==AblDeclarationKind.Buffer||!choices[0].Declaration.DetailsComplete||choices[0].Declaration.Location.ByteOffset>=virtualLocation.ByteOffset){reasons.Add("UNSUPPORTED_OR_NONPRIOR_DECLARATION_NO_FALLBACK");}
                            else status=local.Count>0?"ExpandedLocalCandidate":"ExpandedOwnCandidate";
                        }
                    }
                }
                candidateLinks+=candidates.Count;if(candidateLinks>20000){blocked.Add("CANDIDATE_LINK_BUDGET");references.Clear();return;}
                references.Add(new(reference.AccessId,reference.Name,reference.Status,status,scopeId,reference.Location,virtualLocation,reference.AccessEvidenceId,candidates,reasons));
            }
        });
        cancellation.ThrowIfCancellationRequested();Wire.Require(lexical.Complete,"Physical access read incomplete.");
        Wire.Require(ReadOwnMemberReferenceProvenance(structureResultId,dataResultId,includeMapId,cancellation).Id==provenance.Id,"Provenance changed during use contrast.");
        if(rich)Wire.Require(ReadExpandedAvailableElseScopes(structureResultId,dataResultId,includeMapId,cancellation).Id==expanded.Id,"Rich nominal sources changed during contrast.");return Result();
    }
}

