using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private const string TechnicalProvenanceVersion = "technical-provenance/1";
    internal static void ValidateTechnicalProvenanceSpec(WorkspaceState state, string snapshotId, TechnicalProvenanceSpec spec)
    {
        Wire.Require(state.Snapshots.TryGetValue(snapshotId, out var snapshot), "Instantánea técnica desconocida.");
        Wire.Require(spec is not null && spec.Key is { Length: >= 1 and <= 128 }
            && spec.Key.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') && Paths.SafeRelative(spec.UnitPath),
            "Clave o ruta de procedencia inválida.");
        Wire.Require(spec.DeclaredBasis is { } basis && Enum.IsDefined(basis) && (spec.ReuseDecision is null || Enum.IsDefined(spec.ReuseDecision.Value)),
            "Nivel de evidencia o decisión inválidos.");
        Wire.Text(spec.InspectedScope, "alcance inspeccionado declarado");
        Wire.Require(snapshot.Entries.Any(e => e.Path == spec.UnitPath && !e.IsDirectory && e.State == EntryState.Incluida && e.Sha256 is not null),
            "Artefacto fuera del inventario incluido.");
        Wire.Require(spec.DeclaredVersion is null || !string.IsNullOrWhiteSpace(spec.DeclaredVersion) && spec.DeclaredVersion.Length <= 256,
            "Versión declarada inválida.");
        Wire.Require(spec.DeclaredLicense is null || !string.IsNullOrWhiteSpace(spec.DeclaredLicense) && spec.DeclaredLicense.Length <= 2048,
            "Licencia declarada inválida.");
        Wire.Require(spec.PublishedSha256 is null || spec.PublishedSha256.Length == 64 && spec.PublishedSha256.All(Uri.IsHexDigit)
            && spec.PublishedSha256 == spec.PublishedSha256.ToLowerInvariant(),
            "Hash publicado inválido.");
        Wire.Require(spec.ReuseDecision is null ? spec.DecisionReason is null : !string.IsNullOrWhiteSpace(spec.DecisionReason)
            && spec.DecisionReason.Length <= 8192, "La decisión de reutilización requiere un motivo.");
        Wire.Require(spec.Links is { Count: <= 16 } && spec.Links.Distinct().Count() == spec.Links.Count
            && spec.Links.All(link => link is not null && Enum.IsDefined(link.Relation) && state.TechnicalProvenance.ContainsKey(link.RecordId)),
            "Relaciones técnicas desconocidas, repetidas o fuera de rango.");
    }

    public TechnicalProvenanceRecord RegisterTechnicalProvenance(string snapshotId, TechnicalProvenanceSpec spec) => _store.Update(state =>
    {
        Wire.Require(spec is not null, "Falta la especificación de procedencia.");
        Wire.Require(spec.Links is null || spec.Links.Count <= 16 && spec.Links.All(link => link is not null),
            "Relaciones técnicas inválidas.");
        spec = spec with
        {
            PublishedSha256 = spec.PublishedSha256?.ToLowerInvariant(),
            Links = (spec.Links ?? []).OrderBy(link => link.Relation).ThenBy(link => link.RecordId, StringComparer.Ordinal).ToList()
        };
        ValidateTechnicalProvenanceSpec(state, snapshotId, spec);
        var snapshot = state.Snapshots[snapshotId];
        Wire.Require(state.Latest.GetValueOrDefault(snapshot.SourceId) == snapshot.Id, "La procedencia se registra sobre la revisión vigente.");
        var generation = state.SourceGenerations[snapshot.SourceId];
        var id = Wire.Id(TechnicalProvenanceVersion, snapshotId, generation.ToString(CultureInfo.InvariantCulture), Wire.Encode(spec));
        if (state.TechnicalProvenance.TryGetValue(id, out var previous)) return previous;
        var entry = snapshot.Entries.Single(e => e.Path == spec.UnitPath);
        var comparison = spec.PublishedSha256 is null ? "NotDeclared" : spec.PublishedSha256 == entry.Sha256 ? "MatchesInventory" : "DiffersFromInventory";
        var record = new TechnicalProvenanceRecord(id, TechnicalProvenanceVersion, snapshotId, snapshot.Profile.Fingerprint,
            generation, entry.Sha256!, spec, comparison, "DeclaredLocally", state.Revision + 1);
        state.TechnicalProvenance.Add(id, record);
        return record;
    });

    private static bool CurrentTechnicalProvenance(WorkspaceState state, TechnicalProvenanceRecord record)
    {
        var snapshot = state.Snapshots[record.SnapshotId];
        return state.Latest.GetValueOrDefault(snapshot.SourceId) == snapshot.Id
            && state.SourceGenerations[snapshot.SourceId] == record.Generation;
    }

    public List<AblResultView<TechnicalProvenanceRecord>> TechnicalProvenance(string? sourceId = null, bool all = false) => _store.Read(state =>
        state.TechnicalProvenance.Values.Where(r => sourceId is null || state.Snapshots[r.SnapshotId].SourceId == sourceId)
            .OrderBy(r => r.RegisteredRevision)
            .Select(r => new AblResultView<TechnicalProvenanceRecord>(r, CurrentTechnicalProvenance(state, r)))
            .Where(r => all || r.Current).ToList());

    public AblResultView<TechnicalProvenanceRecord> ShowTechnicalProvenance(string id) => _store.Read(state =>
    {
        Wire.Require(state.TechnicalProvenance.TryGetValue(id, out var record), "Registro de procedencia desconocido.");
        return new AblResultView<TechnicalProvenanceRecord>(record, CurrentTechnicalProvenance(state, record));
    });
}
