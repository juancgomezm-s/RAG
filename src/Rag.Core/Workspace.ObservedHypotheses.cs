namespace Rag.Core;
public sealed record ObservedHypothesisContext(ObservedHypothesisAnswer Answer,ObservedRuleAdmission Admission);

public sealed partial class Workspace
{
    public HypothesisPlan PrepareObservedHypothesis(string admissionId,string packetFile,CancellationToken cancellation=default)
    {
        var admitted=ReadObservedRules(admissionId,packetFile,cancellation);
        var pins=BuildObservedRules(admitted.SnapshotId,admitted.Generation,packetFile,cancellation);
        return _store.Update(s=>{
            cancellation.ThrowIfCancellationRequested();
            var a=s.ObservedRuleAdmissions![admissionId];
            Wire.Require(Wire.Encode(a)==Wire.Encode(admitted),"Admisión cambiada antes de proponer.");
            var dossier=s.RuleIngestionDossiers![a.DossierId];RequireCurrentRuleIngestion(s,dossier);
            CheckObservedInputs(pins,cancellation);
            var result=HypothesisInput(s,dossier.Report!.ExploreResultId);
            var keys=a.Candidates.Where(c=>ObservedHypothesisProjection.Proposal(c) is not null).Select(c=>c.Key).Order(StringComparer.Ordinal).ToList();
            Wire.Require(keys.Count>0,"Sin nombre compuesto respaldado: no se inventa un concepto de negocio.");
            var origin=new HypothesisSuggestionOrigin(ObservedHypothesisProjection.Version,a.Id,new(),keys);
            return PrepareHypothesisInState(s,result,ObservedHypothesisProjection.Select(s,result,origin),null,origin);
        });
    }
    public List<HypothesisPackage> ObservedHypotheses(string admissionId) => _store.Read(s=>{
        Wire.Require(s.ObservedRuleAdmissions?.ContainsKey(admissionId)==true,"Admisión desconocida.");
        RequireCurrentRuleIngestion(s,s.RuleIngestionDossiers![s.ObservedRuleAdmissions![admissionId].DossierId]);
        return s.HypothesisPackages.Values.Where(p=>s.HypothesisPlans[p.PlanId].SuggestedBy is {Version:ObservedHypothesisProjection.Version} origin
            && origin.ReportId==admissionId && CurrentHypothesis(s,p)).OrderBy(p=>p.CreatedRevision).ToList();
    });
    public ObservedHypothesisAnswer RetrieveObservedHypothesis(string packageId,string packetFile,string question,CancellationToken cancellation=default)
        => ReadObservedHypothesisContext(packageId,packetFile,question,cancellation).Answer;
    // One fresh admission reconstruction, shared with a consumer that must also
    // bind observed activation. The legacy answer-only API retains its contract.
    public ObservedHypothesisContext ReadObservedHypothesisContext(string packageId,string packetFile,string question,CancellationToken cancellation=default)
    {
        HypothesisProjection.Text(question,240);
        var binding=_store.Read(s=>{var p=RequireHypothesis(s,packageId);var origin=s.HypothesisPlans[p.PlanId].SuggestedBy;
            Wire.Require(origin?.Version==ObservedHypothesisProjection.Version,"El paquete no conserva procedencia de relación admitida.");return origin!.ReportId;});
        var admission=ReadObservedRules(binding,packetFile,cancellation);
        var graph=HypothesisGraph(packageId);cancellation.ThrowIfCancellationRequested();
        var matches=graph.Candidates.Where(c=>ObservedHypothesisProjection.Matches(c,question)).ToList();
        var ids=matches.Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        var contrasts=graph.Contrasts.Where(c=>ids.Contains(c.LeftCandidateId)||ids.Contains(c.RightCandidateId)).ToList();
        var conflicting=contrasts.Count>0||matches.Select(c=>Wire.Encode(c.Fields.Where(f=>f.Kind=="Effect").Select(f=>f.Proposal))).Distinct().Count()>1;
        // A contradiction remains visible, but never selects a winning definition.
        var evidence=matches.SelectMany(c=>c.Fields).SelectMany(f=>f.SourceEvidenceIds).ToHashSet(StringComparer.Ordinal);
        var citations=admission.Candidates.SelectMany(ObservedRuleContract.Citations).Where(c=>evidence.Contains(c.EvidenceId)).DistinctBy(c=>c.EvidenceId).ToList();
        _=HypothesisGraph(packageId); // recheck current generation/profile after the physical evidence read
        return new(new(conflicting?"Conflict":matches.Count==1?"Partial":"Unknown",conflicting?"ReviewRequired":matches.Count==1?"ProposedSourceRelationOnly":matches.Count==0?"UnsupportedQuestionOrConcept":"AmbiguousConcept",
            packageId,matches,citations,contrasts,"Consulta determinista de relaciones propuestas mediante alias léxicos; no respuesta generativa ni aceptación semántica o empresarial. Activación limitada a las sesiones admitidas; excepciones y validez desconocidas."),admission);
    }
}
