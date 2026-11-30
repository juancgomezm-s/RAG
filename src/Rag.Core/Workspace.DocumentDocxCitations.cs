namespace Rag.Core;

public sealed partial class Workspace
{
    private List<DocumentDocxCitation> ResolveDocxCitations(string resultId, IReadOnlyList<string> evidenceIds,
        long maxOriginalBytes, CancellationToken cancellation) =>
        ResolveDocxCitations(resultId, evidenceIds, maxOriginalBytes, cancellation, onOriginalRead: null);

    private List<DocumentDocxCitation> ResolveDocxCitations(string resultId, IReadOnlyList<string> evidenceIds,
        long maxOriginalBytes, CancellationToken cancellation, Action<long>? onOriginalRead)
    {
        Wire.Require(evidenceIds is { Count: >= 1 and <= 5000 }
            && evidenceIds.All(id => LibraryDigest(id))
            && evidenceIds.Distinct(StringComparer.Ordinal).Count() == evidenceIds.Count,
            "Las referencias DOCX son inválidas, repetidas o exceden el límite.");
        Wire.Require(maxOriginalBytes > 0, "El presupuesto de revalidación DOCX está agotado.");

        var selected = _store.Read(state =>
        {
            var result = RequireDocumentResult(state, resultId);
            Wire.Require(result.Complete, "La cita DOCX no pertenece a un resultado vigente.");
            var selection = new List<(DocumentResource Resource, DocumentSegment Segment, DocumentCorpusPlan Plan,
                Snapshot Snapshot, InventoryEntry Entry)>();
            foreach (var evidenceId in evidenceIds)
            {
                cancellation.ThrowIfCancellationRequested();
                var resource = result.Resources.SingleOrDefault(item => item.Docx is not null
                    && item.Segments.Any(segment => segment.EvidenceId == evidenceId));
                Wire.Require(resource?.Docx is not null, "La cita DOCX es ajena al resultado seleccionado.");
                var segment = resource.Segments.Single(item => item.EvidenceId == evidenceId);
                var hasEvidence = state.Evidence.TryGetValue(evidenceId, out var evidence);
                Wire.Require(hasEvidence && evidence is not null && !evidence.Obsolete,
                    "La cita DOCX no conserva evidencia vigente.");
                var checkedEvidence = evidence!;
                Wire.Require(segment.Location.Docx is not null && DocumentDocxValidation.IsValidLocator(segment.Location.Docx)
                    && checkedEvidence.Location == segment.Location && checkedEvidence.SourceSha256 == resource.SourceSha256
                    && checkedEvidence.ProducerTaskId == result.TaskId && checkedEvidence.Origin == result.Version,
                    "La cita DOCX no conserva su procedencia derivada.");
                var plan = state.DocumentCorpusPlans[result.PlanId];
                var snapshot = state.Snapshots[plan.SnapshotId];
                var entry = snapshot.Entries.Single(item => item.Path == resource.UnitPath);
                selection.Add((resource, segment, plan, snapshot, entry));
            }
            Wire.Require(selection.All(item => item.Resource.Id == selection[0].Resource.Id
                && item.Plan.Id == selection[0].Plan.Id && item.Snapshot.Id == selection[0].Snapshot.Id),
                "Las referencias DOCX deben pertenecer al mismo recurso.");
            return selection;
        });

        var source = selected[0];
        byte[]? original = null;
        var observation = EvidenceAuditReader.Read(source.Snapshot.Root,
            new(source.Entry.Path, source.Resource.SourceSha256, source.Entry.Bytes!.Value, []),
            new(MaxFileBytes: source.Plan.Spec.MaxFileBytes), maxOriginalBytes, cancellation,
            bytes => original = bytes);
        onOriginalRead?.Invoke(observation.BytesRead);
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(observation.Status == EvidenceAuditStatus.VerifiedAtRead && original is not null,
            "No se pudo verificar el original DOCX dentro del presupuesto de revalidación.");
        var parsed = DocumentDocxExtraction.Extract(source.Snapshot.SourceId, source.Resource.UnitPath, original,
            source.Resource.SourceSha256, source.Plan.Spec, cancellation);
        Wire.Require((parsed.State is DocumentTextState.Ready or DocumentTextState.Empty) && parsed.Origin is not null
            && Wire.Encode(parsed.Origin) == Wire.Encode(source.Resource.Docx),
            "El original DOCX ya no coincide con la extracción citada.");

        var parsedByLocator = parsed.Segments.Where(segment => segment.Location.Docx is not null)
            .ToDictionary(segment => segment.Location.Docx!);
        var citations = new List<DocumentDocxCitation>(selected.Count);
        foreach (var item in selected)
        {
            cancellation.ThrowIfCancellationRequested();
            var locator = item.Segment.Location.Docx!;
            Wire.Require(parsedByLocator.TryGetValue(locator, out var validated)
                && validated.Text == item.Segment.Text && validated.Sha256 == item.Segment.Sha256,
                "El localizador DOCX no coincide con el texto derivado citado.");
            citations.Add(new(resultId, item.Segment.EvidenceId, source.Snapshot.SourceId, source.Snapshot.Id,
                source.Resource.UnitPath, source.Resource.SourceSha256, validated!.Text, locator, original));
        }
        return citations;
    }
}
