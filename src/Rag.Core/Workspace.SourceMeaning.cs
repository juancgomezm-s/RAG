using System.Text;
namespace Rag.Core;

public sealed record SourceMeaningView(string Version,string DossierId,string SnapshotId,string ProfileId,long Generation,
    string State,List<string> Reasons,List<HypothesisPackage> Packages,ObservedHypothesisAnswer? Answer);

public sealed partial class Workspace
{
    // A syntactic routing capability, never evidence of support or authorization.
    public static bool IsSourceRelationQuestionForm(string question)=>RelationQuestionIntent.IsQuestion(question);
    internal const string SourceMeaningVersion="source-label-relation/1";
    sealed record SourceMeaningDraft(RuleIngestionDossier Dossier,HypothesisSpec Spec,List<RuleCandidateCitation> Citations,List<(string Path,string Sha)> Pins,List<string> Reasons,List<string> AmbiguousLabels);
    SourceMeaningDraft ReadSourceMeaning(string dossierId,CancellationToken ct)
    {
        var input=_store.Read(s=>{var d=s.RuleIngestionDossiers?.GetValueOrDefault(dossierId);Wire.Require(d?.Report is not null,"Falta expediente/recorrido.");RequireCurrentRuleIngestion(s,d!);var r=HypothesisInput(s,d!.Report!.ExploreResultId);var snap=s.Snapshots[d.SnapshotId];
            var graph=s.ExploreGraphs[r.GraphId];var visited=r.Analysis.Visits.Select(v=>v.NodeId).ToHashSet();var paths=graph.Graph.Nodes.Where(n=>n.Kind=="Unit"&&visited.Contains(n.Id)).Select(n=>n.UnitPath).Distinct().Order(StringComparer.Ordinal).ToList();
            var allowed=HypothesisProjection.AllowedEvidence(s,r);var evidence=allowed.Select(id=>s.Evidence[id]).ToList();
            var units=s.StructureUnits.Values.Where(u=>u.SnapshotId==snap.Id&&u.Generation==d.Generation&&paths.Contains(u.UnitPath)&&CurrentAbl(s,u.TaskId,u.Attempt)).ToList();
            return(D:d,Snapshot:snap,Paths:paths,Evidence:evidence,Units:units);});
        Wire.Require(input.Paths.Count<=32,"El corte de etiquetas admite hasta 32 unidades; reduzca el ámbito sin inventar cobertura.");
        var proposals=new List<HypothesisProposal>();var citations=new List<RuleCandidateCitation>();var pins=new List<(string,string)>();var reasons=new List<string>();
        var ambiguousLabels=input.Units.SelectMany(u=>(u.Analysis.DataDeclarations??[]).Where(d=>d.Kind==AblDataDeclarationKind.Field).SelectMany(d=>(d.Options??[]).Where(o=>o.Kind=="LABEL"&&o.ValueKind=="string").Select(o=>new{Key=string.Join(' ',MeaningTerms(o.Value)),Declaration=u.UnitPath+":"+d.Id})))
            .GroupBy(x=>x.Key,StringComparer.Ordinal).Where(g=>g.Select(x=>x.Declaration).Distinct().Count()>1).Select(g=>g.Key).ToList();
        foreach(var path in input.Paths){ct.ThrowIfCancellationRequested();var full=ObservedChild(input.Snapshot.Root,path);var bytes=ObservedFile(full,65536);var sha=ObservedSha(bytes);
            Wire.Require(input.Snapshot.Entries.Any(e=>e.Path==path&&e.Sha256==sha),"Fuente cambió respecto de la revisión.");pins.Add((full,sha));
            var form=AblAccumulatorSource.Read(bytes,path);var units=input.Units.Where(u=>u.UnitPath==path&&u.SourceSha256==sha).ToList();
            if(form is null||units.Count!=1){reasons.Add("NoClosedLocalAccumulator");continue;}
            var unit=units[0];var ds=unit.Analysis.DataDeclarations??[];var dest=form.Destination.Split('.');
            var datasets=ds.Where(d=>d.Kind==AblDataDeclarationKind.Dataset&&d.ScopeId==AblStructureAnalyzer.MainScope&&d.DeclaringClass is null&&d.Name.Equals(form.Dataset,StringComparison.OrdinalIgnoreCase)).ToList();
            if(datasets.Count!=1||datasets[0].TargetNames.Count!=2||!datasets[0].TargetNames.Contains(dest[0],StringComparer.OrdinalIgnoreCase)||!datasets[0].TargetNames.Contains(form.Rows,StringComparer.OrdinalIgnoreCase)){reasons.Add("ClosedDatasetDeclarationNotEstablished");continue;}
            var parents=ds.Where(d=>d.Kind==AblDataDeclarationKind.TempTable&&d.Name.Equals(dest[0],StringComparison.OrdinalIgnoreCase)&&d.ScopeId==AblStructureAnalyzer.MainScope&&d.DeclaringClass is null).ToList();
            if(parents.Count!=1||unit.Analysis.Declarations.Any(d=>d.Kind==AblDeclarationKind.Buffer)||ds.Any(d=>d.Kind==AblDataDeclarationKind.TempTable&&d.Name.Equals(dest[0],StringComparison.OrdinalIgnoreCase)&&d.Id!=parents[0].Id)){reasons.Add("AmbiguousDeclarationScope");continue;}
            var fields=ds.Where(d=>d.Kind==AblDataDeclarationKind.Field&&d.ParentId==parents[0].Id&&d.Name.Equals(dest[1],StringComparison.OrdinalIgnoreCase)&&d.TypeName?.Equals("DECIMAL",StringComparison.OrdinalIgnoreCase)==true).ToList();
            var rows=ds.Where(d=>d.Kind==AblDataDeclarationKind.TempTable&&d.Name.Equals(form.Rows,StringComparison.OrdinalIgnoreCase)&&d.ScopeId==AblStructureAnalyzer.MainScope&&d.DeclaringClass is null).ToList();
            var values=rows.Count==1?ds.Where(d=>d.Kind==AblDataDeclarationKind.Field&&d.ParentId==rows[0].Id&&d.Name.Equals(form.Value.Split('.')[1],StringComparison.OrdinalIgnoreCase)&&d.TypeName is not null&&(d.TypeName.Equals("DECIMAL",StringComparison.OrdinalIgnoreCase)||d.TypeName.Equals("INTEGER",StringComparison.OrdinalIgnoreCase))).ToList():[];
            if(fields.Count!=1||values.Count!=1||fields.Concat(values).Any(d=>d.Options?.Any(o=>o.Kind=="EXTENT"||o.Kind=="LIKE")==true)){reasons.Add("ScalarDeclarationNotEstablished");continue;}
            var labels=fields.Count==1?(fields[0].Options??[]).Where(o=>o.Kind=="LABEL"&&o.ValueKind=="string").ToList():[];
            if(labels.Count!=1||string.IsNullOrWhiteSpace(labels[0].Value)||labels[0].Value.Length>120||labels[0].Value.Any(char.IsControl)||MeaningTerms(labels[0].Value).Count==0){reasons.Add("NoUnambiguousSourceLabel");continue;}
            var field=fields[0];var routine=unit.Analysis.Routines.SingleOrDefault(r=>r.Name.Equals(form.Routine,StringComparison.OrdinalIgnoreCase)&&r.Closed);
            if(routine is null){reasons.Add("MissingRoutineScope");continue;}
            var metadataMatches=false;
            if(field.Location.ByteOffset>=0&&field.Location.ByteLength is >0 and <=AblEvidenceMaxRangeBytes&&field.Location.ByteOffset+field.Location.ByteLength<=bytes.Length)
                _=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes.AsSpan((int)field.Location.ByteOffset,(int)field.Location.ByteLength).ToArray(),input.Snapshot.Profile.EncodingName,new(MaxFileBytes:AblEvidenceMaxRangeBytes,MaxTokens:2048),ct,(tokens,_,complete)=>{
                    var labelTokens=tokens.Select((t,i)=>(t,i)).Where(x=>x.t.Kind=="word"&&x.t.Value.Equals("LABEL",StringComparison.OrdinalIgnoreCase)).ToList();
                    metadataMatches=complete&&tokens.Count>=6&&tokens[0].Value.Equals("FIELD",StringComparison.OrdinalIgnoreCase)&&tokens[1].Value.Equals(dest[1],StringComparison.OrdinalIgnoreCase)&&tokens[2].Value.Equals("AS",StringComparison.OrdinalIgnoreCase)&&tokens[3].Value.Equals("DECIMAL",StringComparison.OrdinalIgnoreCase)
                        &&labelTokens.Count==1&&labelTokens[0].i+1<tokens.Count&&tokens[labelTokens[0].i+1].Kind=="string"&&tokens[labelTokens[0].i+1].Literal&&tokens[labelTokens[0].i+1].Value==labels[0].Value;
                });
            if(!metadataMatches){reasons.Add("NoOriginalLabelEvidence");continue;}
            RuleCandidateCitation? Cite(long offset,long length){var e=input.Evidence.Where(e=>e.UnitPath==path&&e.SourceSha256==sha&&e.Support==Support.Extraido&&e.Location.ByteOffset<=offset&&e.Location.ByteOffset+e.Location.ByteLength>=offset+length&&e.Location.ByteLength<=AblEvidenceMaxRangeBytes).OrderBy(e=>e.Location.ByteLength).FirstOrDefault();if(e is null)return null;
                var x=ReadAblEvidence(input.Snapshot.SourceId,input.Snapshot.Root,input.Snapshot.Id,e.Id,ct);return new(e.Id,path,sha,e.Location.ByteOffset,e.Location.ByteLength,x.RangeSha256,x.Text);}
            var label=Cite(field.Location.ByteOffset,field.Location.ByteLength);var selection=Cite(form.Selection.Offset,form.Selection.Length);var addition=Cite(form.Addition.Offset,form.Addition.Length);var effect=Cite(form.Effect.Offset,form.Effect.Length);var scope=Cite(routine.Header.ByteOffset,routine.Header.ByteLength);
            if(label is null||selection is null||addition is null||effect is null||scope is null){reasons.Add("MissingOriginalClauseEvidence");continue;}
            var key=Wire.Id(SourceMeaningVersion,input.Snapshot.Id,path,sha,field.Id,form.Body.Citation.RangeSha256);
            proposals.Add(new(key,labels[0].Value,[labels[0].Value],$"Relación propuesta para la etiqueta fuente «{labels[0].Value}»; destino {form.Destination}, sin aprobación comercial.",
                [new("selection","Condition",form.Selection.Citation.Quote,[selection.EvidenceId]),new("effect","Effect",$"Se acumula {form.Value} en {form.Destination}; selección: {form.Selection.Citation.Quote}",[addition.EvidenceId,effect.EvidenceId,selection.EvidenceId]),
                 new("label","Alternative",labels[0].Value,[label.EvidenceId]),new("scope","Scope",SourceMeaningVersion+"; sólo forma fuente local "+form.Routine+"; activación no demostrada.",[scope.EvidenceId]),new("exception","Exception",null,[]),new("validity","Validity",null,[])],[]));
            citations.AddRange(new[]{label,selection,addition,effect,scope});
        }
        if(ambiguousLabels.Count>0)reasons.Add("AmbiguousSourceLabels");
        return new(input.D,new(proposals.OrderBy(p=>p.Key,StringComparer.Ordinal).ToList()),citations.DistinctBy(c=>c.EvidenceId).ToList(),pins,reasons.Distinct().ToList(),ambiguousLabels);
    }
    static void CheckSourceMeaningPins(SourceMeaningDraft draft,CancellationToken ct){foreach(var p in draft.Pins){ct.ThrowIfCancellationRequested();Wire.Require(ObservedSha(ObservedFile(p.Path,65536))==p.Sha,"Fuente cambió antes de confirmar significado propuesto.");}}
    public HypothesisPlan? PrepareSourceMeaning(string dossierId,CancellationToken cancellation=default)
    {
        var draft=ReadSourceMeaning(dossierId,cancellation);if(draft.Spec.Candidates.Count==0)return null;
        return _store.Update(s=>{cancellation.ThrowIfCancellationRequested();var d=s.RuleIngestionDossiers![dossierId];RequireCurrentRuleIngestion(s,d);Wire.Require(Wire.Encode(d)==Wire.Encode(draft.Dossier),"Expediente cambiado.");CheckSourceMeaningPins(draft,cancellation);
            return PrepareHypothesisInState(s,HypothesisInput(s,d.Report!.ExploreResultId),draft.Spec,null,null);});
    }
    public SourceMeaningView SourceMeaning(string dossierId,string? packageId=null,string? question=null,CancellationToken cancellation=default)
    {
        if(question is not null)HypothesisProjection.Text(question,240);var draft=ReadSourceMeaning(dossierId,cancellation);
        var packages=_store.Read(s=>s.HypothesisPackages.Values.Where(p=>p.ExploreResultId==draft.Dossier.Report!.ExploreResultId&&CurrentHypothesis(s,p)&&Wire.Encode(s.HypothesisPlans[p.PlanId].Spec)==Wire.Encode(draft.Spec)).OrderBy(p=>p.CreatedRevision).ToList());
        var state=packages.Count>0?"Partial":"Unknown";var reasons=draft.Reasons.ToList();if(draft.Spec.Candidates.Count>0&&packages.Count==0)reasons.Add("MeaningNotFrozen");ObservedHypothesisAnswer? answer=null;
        if(question is not null){var p=packageId is null?null:packages.SingleOrDefault(p=>p.Id==packageId);Wire.Require(packageId is null||p is not null,"Paquete ajeno, obsoleto o no respaldado por etiquetas vigentes.");
            var matches=p?.Model.Candidates.Where(c=>SourceMeaningMatches(c,question)).ToList()??[];var contrasts=p is null?[]:HypothesisGraph(p.Id).Contrasts.Where(c=>matches.Any(m=>m.Id==c.LeftCandidateId||m.Id==c.RightCandidateId)).ToList();
            var conflict=matches.Count>1||contrasts.Count>0||matches.Any(c=>draft.AmbiguousLabels.Contains(string.Join(' ',MeaningTerms(c.Concept)),StringComparer.Ordinal));var ids=matches.SelectMany(c=>c.Fields).SelectMany(f=>f.SourceEvidenceIds).ToHashSet();
            answer=new(conflict?"Conflict":matches.Count==1?"Partial":"Unknown",conflict?"ReviewRequired":matches.Count==1?"ProposedSourceLabelRelation":draft.Spec.Candidates.Count==0?"NoSourceMeaningEvidence":p is null?"MeaningNotFrozen":"NotSupportedByProposedLabels",p?.Id??"",matches,draft.Citations.Where(c=>ids.Contains(c.EvidenceId)).ToList(),contrasts,"Relación estática por etiqueta explícita de fuente, propuesta y pendiente de revisión; no ejecución observada ni respuesta generativa en Consulta.");
        }
        CheckSourceMeaningPins(draft,cancellation);_=ReadRuleIngestion(dossierId);if(draft.Spec.Candidates.Count==0)reasons.Add("NoSourceMeaningEvidence");
        return new(SourceMeaningVersion,dossierId,draft.Dossier.SnapshotId,draft.Dossier.ProfileId,draft.Dossier.Generation,state,reasons,packages,answer);
    }
    static List<string> MeaningTerms(string text)=>new string(text.Normalize(NormalizationForm.FormD).Where(c=>System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.NonSpacingMark).Select(c=>char.IsLetterOrDigit(c)?char.ToLowerInvariant(c):' ').ToArray()).Split(' ',StringSplitOptions.RemoveEmptyEntries).Where(t=>t is not ("el" or "la" or "los" or "las" or "de" or "del" or "un" or "una")).ToList();
    internal static bool SourceMeaningMatches(HypothesisCandidate candidate,string question)=>RelationQuestionIntent.Targets(candidate.Aliases,question);
}
