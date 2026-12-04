namespace Rag.Core;

public sealed partial class Workspace
{
    public ParameterFileReport InspectParameterFiles(string sourceId, IEnumerable<string> units, ParameterFileLimits? limits = null,
        CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        limits ??= new();
        limits.Validate();
        cancellation.ThrowIfCancellationRequested();
        var paths = units.Take(33).Order(StringComparer.Ordinal).ToList();
        var selection = paths.ToHashSet(StringComparer.Ordinal);
        Wire.Require(paths.Count is >= 1 and <= 32 && selection.Count == paths.Count
            && paths.All(path => Paths.SafeRelative(path) && Path.GetExtension(path).Equals(".pf", StringComparison.OrdinalIgnoreCase)),
            "Seleccione de 1 a 32 rutas relativas .pf distintas de la fuente.");
        var input = _store.Read(state =>
        {
            RequireSourceActivation(state, sourceId, expectedSnapshotId, expectedGeneration);
            Wire.Require(state.Latest.TryGetValue(sourceId, out var snapshotId), "Fuente no inventariada.");
            var snapshot = state.Snapshots[snapshotId];
            var selectedEntries = snapshot.Entries.Where(entry => selection.Contains(entry.Path)
                && entry.State == EntryState.Incluida && !entry.IsDirectory && entry.Sha256 is not null && entry.Bytes is not null)
                .ToDictionary(entry => entry.Path, StringComparer.Ordinal);
            Wire.Require(selectedEntries.Count == paths.Count, "Hay archivos .pf fuera del inventario incluido. Revise la selección y las extensiones de la fuente.");
            var selected = paths.Select(path => new EvidenceAuditUnit(path, selectedEntries[path].Sha256!, selectedEntries[path].Bytes!.Value, [])).ToList();
            return (Snapshot: snapshot, Generation: state.SourceGenerations[sourceId], Units: selected);
        });

        var results = new List<ParameterFileUnit>();
        var remainingOccurrences = limits.MaxOccurrences;
        long bytesRead = 0;
        var readLimits = new EvidenceAuditLimits(MaxFileBytes: limits.MaxFileBytes);
        foreach (var unit in input.Units)
        {
            cancellation.ThrowIfCancellationRequested();
            var result = (Coverage: ParameterFileCoverage.NotRead, Diagnostic: (string?)null, Findings: new List<ParameterFileFinding>());
            var observation = remainingOccurrences == 0
                ? EvidenceAuditReader.NotRead(unit, EvidenceAuditStatus.BudgetExceeded, "OCCURRENCE_BUDGET")
                : EvidenceAuditReader.Read(input.Snapshot.ReadRoot, unit, readLimits, limits.MaxTotalBytes - bytesRead, cancellation,
                    bytes => result = ParameterFileObserver.Observe(bytes, input.Snapshot.Profile.EncodingName, unit.UnitPath,
                        selection, remainingOccurrences, cancellation));
            cancellation.ThrowIfCancellationRequested();
            results.Add(new(unit.UnitPath, unit.SourceSha256, observation.Status, observation.BytesRead, result.Coverage,
                observation.DiagnosticCode ?? result.Diagnostic, result.Findings));
            bytesRead += observation.BytesRead;
            remainingOccurrences -= result.Findings.Count;
        }
        var graph = results.ToDictionary(unit => unit.UnitPath, unit => new WorkItem
        {
            Id = unit.UnitPath,
            DependsOn = unit.Findings.SelectMany(finding => finding.SelectedCandidates).Distinct(StringComparer.Ordinal).ToList()
        }, StringComparer.Ordinal);
        var cycles = DependencyGraph.Cycles(graph);
        var current = _store.Read(state => state.Latest.GetValueOrDefault(sourceId) == input.Snapshot.Id
            && state.SourceGenerations.GetValueOrDefault(sourceId) == input.Generation);
        cancellation.ThrowIfCancellationRequested();
        return new(sourceId, input.Snapshot.Id, input.Snapshot.Profile.Fingerprint, input.Generation, current, limits, bytesRead,
            results, cycles, "Inventario textual de una selección .pf. Solo muestra opciones admitidas, localizadores y candidatos de la selección. "
            + "La configuración efectiva, la precedencia, las conexiones y la expansión de referencias requieren verificación aparte.");
    }
}
