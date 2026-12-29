using System.Text;

namespace Rag.Core;

public sealed record PortableReferenceRegistration(string ReceiptSha256, string PackageSha256, int References, int RequiredFiles);
internal sealed record PortableReference(string Library, string Publication, string Version, List<string> EvidenceIds, string? IndexSha256);
internal sealed record PortableRequiredFile(string Id, string Kind, long Bytes, string Sha256);
internal sealed record PortableReferenceReceipt(string Format, string PackageSha256, string PackageManifestSha256,
    string ExportRevision, long StateRevision, List<PortableReference> References, List<PortableRequiredFile> RequiredFiles);

// Local, owner-controlled provenance, not a signature or a proof that an external package still exists.
internal static class PortableReferenceRegistry
{
    internal const string Folder = "portable-reference-receipts", Format = "portable-reference-receipt/1";
    internal static bool IsRegistry(string relative) => relative.Replace('\\','/').StartsWith(Folder + "/", StringComparison.Ordinal);
    internal static void Validate(PortableReferenceReceipt r)
    {
        static bool Hash(string? s) => s is { Length: 64 } && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
        Wire.Require(r.Format == Format && Hash(r.PackageSha256) && Hash(r.PackageManifestSha256) && Hash(r.ExportRevision)
            && r.StateRevision >= 0 && r.References is { Count: <= 256 } && r.RequiredFiles is { Count: > 0 and <= 4096 }, "Recibo portable no cubierto.");
        Wire.Require(r.References.All(x => x is not null && Workspace.ValidLibraryId(x.Library) && Hash(x.Publication) && Hash(x.Version)
            && (x.IndexSha256 is null || Hash(x.IndexSha256)) && x.EvidenceIds is { Count: > 0 and <= 8192 } && x.EvidenceIds.All(Hash)
            && x.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == x.EvidenceIds.Count)
            && r.References.Sum(x => (long)x.EvidenceIds.Count) <= 8192
            && r.References.Select(x => Wire.Id(x.Library,x.Publication,x.Version)).Distinct(StringComparer.Ordinal).Count() == r.References.Count, "Referencias duplicadas o inválidas.");
        Wire.Require(r.RequiredFiles.All(x => x is not null && Hash(x.Id) && Hash(x.Sha256) && x.Bytes >= 0 && x.Kind is "Index" or "IndexAuxiliary" or "Original" or "FigureReport" or "ManagedState" or "PackageMember")
            && r.RequiredFiles.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == r.RequiredFiles.Count, "Dependencias duplicadas o inválidas.");
        Wire.Require(r.References.All(x => x.IndexSha256 is null || r.RequiredFiles.Any(f => f.Kind == "Index" && f.Sha256 == x.IndexSha256)), "Falta índice declarado.");
    }
    internal static string Save(string state, PortableReferenceReceipt receipt)
    {
        Validate(receipt); var body = Wire.Encode(receipt); Wire.Require(Encoding.UTF8.GetByteCount(body) <= 1024 * 1024, "Recibo fuera de presupuesto.");
        var sha = Wire.Hash(body); var folder = Path.Combine(state, Folder); Paths.NoLinks(folder); Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, sha + ".json"); Paths.NoLinks(file);
        if (File.Exists(file)) { Wire.Require(File.ReadAllText(file) == body, "Registro incompatible."); return sha; }
        var temp = Path.Combine(folder, ".pending-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var s = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { var bytes = Encoding.UTF8.GetBytes(body); s.Write(bytes); s.Flush(true); }
            try { File.Move(temp, file); } catch (IOException) when (File.Exists(file)) { Wire.Require(File.ReadAllText(file) == body, "Registro concurrente incompatible."); }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return sha;
    }
}

public static partial class PortableWorkspaceRecovery
{
    // Separate explicit write: ordinary portable-create remains source-preserving.
    public static PortableReferenceRegistration RegisterReferences(string state, string package, string expectedPackageSha256,
        string expectedRevision, bool offlineConfirmed, CancellationToken ct = default)
    {
        Wire.Require(offlineConfirmed, "Confirma origen sin escritores activos."); state = Full(state); package = Full(package); Paths.Separate(package,state);
        var verified = LocalWorkspaceBackup.Verify(package,ct);
        Wire.Require(verified.Valid && verified.PackageSha256 == expectedPackageSha256, "Paquete no verificable.");
        var stage = Path.Combine(Path.GetTempPath(), ".rag-portable-reference-" + Guid.NewGuid().ToString("N"));
        try
        {
            LocalWorkspaceBackup.RestoreForVerification(package,stage,ct); var m = ReadPortable(stage); ValidateOuter(verified,m);
            Wire.Require(string.Equals(m.StateOrigin,state,StringComparison.OrdinalIgnoreCase), "El paquete pertenece a otro origen.");
            var config = m.Configuration.Select(c => new PortableConfiguration(c.Role,c.Original)).ToList();
            var reviewed = ReviewExport(state,config,ct);
            Wire.Require(reviewed.Preview.Ready && reviewed.Preview.Revision == expectedRevision && Wire.Encode(reviewed.Manifest) == Wire.Encode(m), "Revisión o permisos obsoletos; no se registra.");
            var innerPackage = Path.Combine(stage,"state.zip"); var inner = LocalWorkspaceBackup.Verify(innerPackage,ct);
            Wire.Require(inner.Valid && inner.StateDirectory is not null && string.Equals(Paths.Full(inner.StateDirectory),state,StringComparison.OrdinalIgnoreCase), "Estado interno incompatible.");
            Wire.Require(inner.Files.Count + verified.Files.Count <= 4096, "Inventario de archivos fuera del presupuesto del registro.");
            var included = reviewed.Inspection.Files.Where(f => !m.Excluded.Contains(f.RelativePath) && !PortableReferenceRegistry.IsRegistry(f.RelativePath)).OrderBy(f => f.RelativePath,StringComparer.Ordinal).ToList();
            var captured = inner.Files.Where(f => !PortableReferenceRegistry.IsRegistry(f.RelativePath)).OrderBy(f => f.RelativePath,StringComparer.Ordinal).ToList();
            Wire.Require(Wire.Encode(included) == Wire.Encode(captured), "El estado ya no corresponde al paquete.");
            var copiedState = Path.Combine(stage,"state"); LocalWorkspaceBackup.RestoreForVerification(innerPackage,copiedState,ct);
            var evidence = Workspace.OpenReadOnly(copiedState).CapturePortableReferenceEvidence(inner.Files,ct);
            var required = captured.Select(f => new PortableRequiredFile(Wire.Id("portable-state-file",f.RelativePath),
                f.RelativePath.StartsWith("document-library/index/",StringComparison.Ordinal) && f.RelativePath.EndsWith(".sqlite",StringComparison.Ordinal) ? "Index"
                : f.RelativePath.StartsWith("document-library/index/",StringComparison.Ordinal) && new[]{".sqlite-wal",".sqlite-shm",".sqlite-journal"}.Any(s => f.RelativePath.EndsWith(s,StringComparison.Ordinal)) ? "IndexAuxiliary"
                : f.RelativePath.StartsWith("document-library/originals/",StringComparison.Ordinal) ? "Original"
                : f.RelativePath.StartsWith("pdf-figure-evidence/",StringComparison.Ordinal) ? "FigureReport" : "ManagedState", f.Bytes,f.Sha256))
                .Concat(verified.Files.Select(f => new PortableRequiredFile(Wire.Id("portable-package-file",f.RelativePath),"PackageMember",f.Bytes,f.Sha256))).ToList();
            var exportRevision = Wire.Hash(Wire.Encode(new { manifest = m, files = inner.Files }));
            var receipt = new PortableReferenceReceipt(PortableReferenceRegistry.Format,expectedPackageSha256,verified.ManifestSha256!,exportRevision,evidence.Revision,evidence.References,required);
            // Recheck source and package before the only persistent write. Registration grants no access.
            Wire.Require(ReviewExport(state,config,ct).Preview.Revision == expectedRevision && LocalWorkspaceBackup.Verify(package,ct).PackageSha256 == expectedPackageSha256, "Origen o paquete cambiado.");
            ct.ThrowIfCancellationRequested(); var sha = WorkspaceStore.OpenReadOnly(state).Read(current => {
                Wire.Require(current.Revision == receipt.StateRevision, "Estado o permisos cambiaron antes del registro.");
                return PortableReferenceRegistry.Save(state,receipt);
            });
            return new(sha,expectedPackageSha256,evidence.References.Count,required.Count);
        }
        finally { RemoveOwned(stage,".rag-portable-reference-"); }
    }
}

public sealed partial class Workspace
{
    internal (long Revision, List<PortableReference> References) CapturePortableReferenceEvidence(IReadOnlyList<LocalWorkspaceBackupFile> captured, CancellationToken ct)
    {
        return _store.Read(state =>
        {
            var refs = new List<PortableReference>();
            foreach (var library in (state.DocumentLibraries ?? []).Values)
            {
                Wire.Require(library.Published is not null && library.Pending is null, "Publicación incompleta.");
                var publication = library.Published.Manifest; Wire.Require(refs.Count + publication.Completed.Count <= 256, "Referencias fuera del presupuesto del registro.");
                using var index = IsIndexedLibrary(library) ? LibraryIndexStore.OpenReadOnly(LibraryIndexPath(library),pooling:false) : null;
                var indexSha = index is null ? null : captured.Single(f => f.RelativePath.Replace('\\','/') == Path.GetRelativePath(_store.DirectoryPath,LibraryIndexPath(library)).Replace('\\','/')).Sha256;
                foreach (var step in publication.Completed) foreach (var version in CheckpointVersions(step))
                {
                    ct.ThrowIfCancellationRequested(); var bundle = index is null ? LibraryWorkspace().ReadLibraryVersionBundle(version,step.ResultId) : index.ReadVersions([version])[version];
                    LibraryIndexStore.ValidateBundle(bundle);
                    Wire.Require((step.Parts is not null || bundle.Result.Id == step.ResultId) && bundle.VersionId == version && bundle.Result.Resources.Single().SourceSha256 == step.Document.Sha256, "Bundle de otro corte.");
                    var ids = bundle.Result.Resources.Single().Segments.Select(s => s.EvidenceId).Order(StringComparer.Ordinal).ToList();
                    Wire.Require(step.Parts is not null || ids.Count == CheckpointSegments(step), "Evidencia incompleta.");
                    Wire.Require(refs.Sum(r => (long)r.EvidenceIds.Count) + ids.Count <= 8192, "Evidencias fuera del presupuesto del registro.");
                    refs.Add(new(library.Id,publication.Id,version,ids,indexSha));
                }
            }
            return (state.Revision,refs.OrderBy(r => r.Library,StringComparer.Ordinal).ThenBy(r => r.Version,StringComparer.Ordinal).ToList());
        });
    }
}
