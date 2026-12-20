using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private static string DocumentPlanId(string snapshotId, long generation, DocumentCorpusSpec spec) =>
        Wire.Id(DocumentTextExtraction.VersionFor(spec), snapshotId, generation.ToString(CultureInfo.InvariantCulture), Wire.Encode(spec));
    private static bool CurrentDocumentPlan(WorkspaceState state, DocumentCorpusPlan plan)
    {
        var snapshot = state.Snapshots[plan.SnapshotId];
        return state.Latest.GetValueOrDefault(snapshot.SourceId) == snapshot.Id
            && state.SourceGenerations.GetValueOrDefault(snapshot.SourceId) == plan.Generation;
    }
    private static DocumentCorpusPlan RequireDocumentPlan(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentCorpusPlans.TryGetValue(id, out var plan) && CurrentDocumentPlan(state, plan), "Corpus documental desconocido u obsoleto.");
        return plan;
    }
    private static DocumentCorpusResult RequireDocumentResult(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentCorpusResults.TryGetValue(id, out var result)
            && CurrentDocumentPlan(state, state.DocumentCorpusPlans[result.PlanId]) && CurrentAbl(state, result.TaskId, result.Attempt),
            "Resultado documental desconocido, obsoleto o sustituido.");
        return result;
    }

    public DocumentCorpusPlan PrepareDocuments(string sourceId, DocumentCorpusSpec spec) => _store.Update(state =>
    {
        Wire.Require(spec is not null && spec.Units is { Count: >= 1 and <= 32 }, "Falta selección documental acotada.");
        spec = spec with { Units = spec.Units.Order(StringComparer.Ordinal).ToList() };
        DocumentTextExtraction.ValidateSpec(spec);
        Wire.Require(state.Latest.TryGetValue(sourceId, out var snapshotId), "Fuente no inventariada.");
        var snapshot = state.Snapshots[snapshotId];
        foreach (var path in spec.Units)
            Wire.Require(snapshot.Entries.Any(e => e.Path == path && !e.IsDirectory && e.State == EntryState.Incluida && e.Sha256 is not null),
                "Documento fuera del inventario incluido. Revise las extensiones y la selección.");
        var generation = state.SourceGenerations[sourceId];
        var id = DocumentPlanId(snapshot.Id, generation, spec);
        if (state.DocumentCorpusPlans.TryGetValue(id, out var previous)) return previous;
        var task = Add(state, snapshot, DocumentTextExtraction.Kind, id, "Ingesta documental local y fragmentos citables para evaluación técnica", null, [], 3, null);
        var plan = new DocumentCorpusPlan(id, DocumentTextExtraction.VersionFor(spec), snapshot.Id, generation, spec, task.Id, state.Revision + 1);
        state.DocumentCorpusPlans.Add(id, plan);
        return plan;
    });

    public List<AblResultView<DocumentCorpusPlan>> DocumentPlans(bool all = false) => _store.Read(state => state.DocumentCorpusPlans.Values
        .OrderBy(p => p.RegisteredRevision).Select(p => new AblResultView<DocumentCorpusPlan>(p, CurrentDocumentPlan(state, p)))
        .Where(view => all || view.Current).ToList());

    public List<AblResultView<DocumentCorpusResult>> DocumentResults(string? planId = null, bool all = false) => _store.Read(state =>
    {
        Wire.Require(planId is null || state.DocumentCorpusPlans.ContainsKey(planId), "Plan documental desconocido.");
        return state.DocumentCorpusResults.Values.Where(r => planId is null || r.PlanId == planId)
            .OrderBy(r => state.DocumentCorpusPlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<DocumentCorpusResult>(r,
                CurrentDocumentPlan(state, state.DocumentCorpusPlans[r.PlanId]) && CurrentAbl(state, r.TaskId, r.Attempt)))
            .Where(view => all || view.Current).ToList();
    });

    public DocumentCorpusRunReport RunDocuments(string planId, string owner = "documents-local", int leaseSeconds = 300,
        CancellationToken cancellation = default) => RunDocumentsCore(planId, null, owner, leaseSeconds, cancellation);

    public DocumentCorpusRunReport RunPdfDocuments(string planId, DocumentPdfReport extraction, string owner = "documents-local",
        int leaseSeconds = 300, CancellationToken cancellation = default) =>
        RunDocumentsCore(planId, extraction, owner, leaseSeconds, cancellation);

    private static void ValidateDocumentRun(Snapshot snapshot, DocumentCorpusPlan plan, DocumentPdfReport? extraction)
    {
        Wire.Require((extraction is null) == (plan.Spec.PdfExtractor is null), "Los planes PDF requieren un informe de extracción y los de texto no lo admiten.");
        if (extraction is not null)
        {
            var entry = snapshot.Entries.Single(e => e.Path == plan.Spec.Units.Single());
            DocumentPdfExtraction.ValidateReport(plan.Spec, entry.Sha256!, extraction);
        }
    }

    private DocumentCorpusRunReport RunDocumentsCore(string planId, DocumentPdfReport? extraction, string owner, int leaseSeconds,
        CancellationToken cancellation)
    {
        Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease documental fuera de rango.");
        var plan = _store.Read(state =>
        {
            var selected = RequireDocumentPlan(state, planId);
            ValidateDocumentRun(state.Snapshots[selected.SnapshotId], selected, extraction);
            return selected;
        });
        var processed = 0;
        string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, DocumentTextExtraction.Kind, taskId: plan.TaskId);
            if (claim is not null) { resultId = CompleteDocumentsCore(plan.Id, claim.ClaimToken!, extraction, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(state => state.Tasks[plan.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested);
    }

    public DocumentCorpusResult? CompleteDocuments(string planId, string token, CancellationToken cancellation = default) =>
        CompleteDocumentsCore(planId, token, null, cancellation);

    private DocumentCorpusResult? CompleteDocumentsCore(string planId, string token, DocumentPdfReport? extraction,
        CancellationToken cancellation)
    {
        var input = _store.Read(state =>
        {
            var plan = RequireDocumentPlan(state, planId);
            var task = RequireAblClaim(state, plan.TaskId, token, DocumentTextExtraction.Kind);
            var snapshot = state.Snapshots[plan.SnapshotId];
            ValidateDocumentRun(snapshot, plan, extraction);
            return (Plan: plan, Snapshot: snapshot, Attempt: task.Attempts);
        });
        try
        {
            var files = extraction is null ? DocumentTextExtraction.Read(input.Snapshot, input.Plan, cancellation)
                : DocumentPdfExtraction.Read(input.Snapshot, input.Plan, extraction, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var plan = RequireDocumentPlan(state, planId);
                var task = RequireAblClaim(state, plan.TaskId, token, DocumentTextExtraction.Kind);
                Wire.Require(task.Attempts == input.Attempt, "Cambió el intento de ingesta documental.");
                var resources = new List<DocumentResource>();
                var attempt = task.Attempts.ToString(CultureInfo.InvariantCulture);
                foreach (var file in files)
                {
                    var resourceId = Wire.Id(plan.Id, attempt, file.UnitPath, file.SourceSha256);
                    var chunks = file.Segments.Select(segment =>
                    {
                        var id = Wire.Id(resourceId, segment.Number.ToString(CultureInfo.InvariantCulture), Wire.Encode(segment.Location), segment.Sha256);
                        var claim = segment.Location.Xlsx is not null
                            ? "Texto derivado de hoja/rango XLSX " + id + "; no es un rango de bytes del original."
                            : segment.Location.Csv is not null
                            ? "Texto derivado de fila CSV " + id + "; contiene cabeceras y celdas normalizadas, no es un rango literal de bytes del original."
                            : segment.Location.Docx is not null
                                ? "Texto derivado de párrafo DOCX " + id + "; no es un rango literal de bytes del paquete original."
                                : segment.Location.PdfPage is null ? "Fragmento documental literal " + id + "; interpretación y revisión pendientes."
                                    : "Texto extraído de página PDF " + id + "; sin equivalencia literal con bytes del original.";
                        var evidence = AddEvidenceInState(state, plan.SnapshotId, file.UnitPath, segment.Location, Support.Extraido,
                            claim, task.Id, plan.Version);
                        return segment with { Id = id, EvidenceId = evidence.Id };
                    }).ToList();
                    resources.Add(file with { Id = resourceId, Segments = chunks });
                }
                var complete = resources.All(DocumentTextExtraction.Accepted);
                var resultId = Wire.Id(task.Id, attempt, Wire.Encode(resources));
                var result = new DocumentCorpusResult(resultId, plan.Version, plan.Id, task.Id, task.Attempts, complete, resources);
                state.DocumentCorpusResults.Add(result.Id, result);
                SetAblOutcome(task, complete ? WorkState.Resuelta : WorkState.Parcial, "Ingesta documental registrada: " + result.Id,
                    resources.SelectMany(r => r.Segments.Select(c => c.EvidenceId)).ToList());
                return result;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Finish(input.Plan.TaskId, token, WorkState.Parcial, "Ingesta cancelada antes de publicar recursos.");
            return null;
        }
    }

    public DocumentPdfCitation ResolvePdfCitation(string resultId, string evidenceId, CancellationToken cancellation = default) => _store.Read(state =>
    {
        var result = RequireDocumentResult(state, resultId);
        var resource = result.Resources.SingleOrDefault(r => r.Pdf is not null && r.Segments.Any(s => s.EvidenceId == evidenceId));
        Wire.Require(resource?.Pdf is not null, "Cita PDF ajena al resultado seleccionado.");
        var segment = resource.Segments.Single(s => s.EvidenceId == evidenceId);
        var plan = state.DocumentCorpusPlans[result.PlanId];
        var snapshot = state.Snapshots[plan.SnapshotId];
        var entry = snapshot.Entries.Single(e => e.Path == resource.UnitPath);
        var read = EvidenceAuditReader.Read(snapshot.Root, new(entry.Path, resource.SourceSha256, entry.Bytes!.Value, []),
            new(MaxFileBytes: plan.Spec.MaxFileBytes), plan.Spec.MaxTotalBytes, cancellation);
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(read.Status == EvidenceAuditStatus.VerifiedAtRead, "La cita PDF no se puede resolver sobre la versión original: " + read.DiagnosticCode);
        var page = segment.Location.PdfPage!.Value;
        var uri = new Uri(Paths.Full(Path.Combine(snapshot.Root, entry.Path))).AbsoluteUri
            + "#page=" + page.ToString(CultureInfo.InvariantCulture);
        return new DocumentPdfCitation(evidenceId, snapshot.SourceId, snapshot.Id, entry.Path, resource.SourceSha256,
            resource.Pdf.StableResourceId, resource.Pdf.ContentVersionId, page, uri);
    });

    public DocumentDocxCitation ResolveDocxCitation(string resultId, string evidenceId, CancellationToken cancellation = default) =>
        ResolveDocxCitations(resultId, [evidenceId], 1L * 1024 * 1024, cancellation).Single();

    public List<DocumentSegment> DocumentSegments(string resultId, string unitPath) => _store.Read(state =>
    {
        var result = RequireDocumentResult(state, resultId);
        var resource = result.Resources.SingleOrDefault(r => r.UnitPath == unitPath);
        Wire.Require(resource is not null, "Documento ajeno al resultado seleccionado.");
        return resource.Segments;
    });

    public DocumentSearchReport SearchDocuments(string resultId, string query, string match = "all", int maxHits = 10,
        bool allowPartial = false, CancellationToken cancellation = default)
    {
        Wire.Text(query, "consulta documental");
        Wire.Require(query.Length <= 2048 && match is "all" or "any" && maxHits is >= 1 and <= 50, "Consulta documental fuera de rango.");
        var terms = DocumentLexicalSearch.Terms(query);
        Wire.Require(terms.Count is >= 1 and <= 16 && terms.All(t => t.Length <= 64), "Use entre 1 y 16 términos distintos de hasta 64 caracteres.");
        return _store.Read(state =>
        {
            var result = RequireDocumentResult(state, resultId);
            Wire.Require(result.Complete || allowPartial, "Corpus incompleto. Su consulta requiere aceptar explícitamente la parcialidad.");
            return DocumentLexicalSearch.Search(state, result, terms, match, maxHits, cancellation);
        });
    }
}
