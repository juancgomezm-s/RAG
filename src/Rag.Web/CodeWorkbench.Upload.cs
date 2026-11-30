using Rag.Core;

namespace Rag.Web;

internal sealed partial class CodeWorkbench
{
    // Capture a bounded, read-only inventory for the uploaded revision. This deliberately
    // commits only the static inventory; it never claims or executes analyzer work.
    internal string PrepareUploadInventory(AnalysisProfile profile, IReadOnlyList<CodeUploadFile> files,
        CancellationToken cancellation)
    {
        RequireAvailable();
        ValidateProfile(profile);
        var extensions = files.Select(file => Path.GetExtension(file.Path)).Distinct(StringComparer.OrdinalIgnoreCase);
        var snapshot = new InventoryScanner().Scan(_root!, SourceId, profile, extensions, cancellation);
        var included = snapshot.Entries.Where(entry => entry.State == EntryState.Incluida).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        Wire.Require(!snapshot.IsPartial && included.Count == files.Count
            && files.All(file => included.TryGetValue(file.Path, out var entry)
                && entry.Bytes == file.Bytes.LongLength
                && entry.Sha256 == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file.Bytes))),
            "El inventario no coincide con los archivos exactos de la carga; se conserva el payload para reanudar.");
        cancellation.ThrowIfCancellationRequested();
        _workspace!.Commit(snapshot);
        return snapshot.Id;
    }
}
