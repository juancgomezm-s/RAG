using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateTechnicalProvenanceState(WorkspaceState state)
    {
        foreach (var (id, record) in state.TechnicalProvenance)
        {
            Workspace.ValidateTechnicalProvenanceSpec(state, record.SnapshotId, record.Spec);
            var snapshot = state.Snapshots[record.SnapshotId];
            var entry = snapshot.Entries.Single(e => e.Path == record.Spec.UnitPath);
            var comparison = record.Spec.PublishedSha256 is null ? "NotDeclared"
                : record.Spec.PublishedSha256 == entry.Sha256 ? "MatchesInventory" : "DiffersFromInventory";
            Wire.Require(id == record.Id && record.Version == "technical-provenance/1"
                && id == Wire.Id(record.Version, snapshot.Id, record.Generation.ToString(CultureInfo.InvariantCulture), Wire.Encode(record.Spec))
                && record.Generation > 0 && record.Generation <= state.SourceGenerations.GetValueOrDefault(snapshot.SourceId)
                && record.ProfileId == snapshot.Profile.Fingerprint && record.InventorySha256 == entry.Sha256
                && record.HashComparison == comparison && record.Attestation == "DeclaredLocally"
                && record.RegisteredRevision > 0 && record.RegisteredRevision <= state.Revision,
                "Identidad, hash o atribución de procedencia alterados.");
            foreach (var link in record.Spec.Links!)
                Wire.Require(state.TechnicalProvenance[link.RecordId].RegisteredRevision < record.RegisteredRevision,
                    "Relación técnica sin antecedente registrado.");
        }
    }
}
