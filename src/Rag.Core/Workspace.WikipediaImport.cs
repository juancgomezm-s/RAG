namespace Rag.Core;

public sealed record WikipediaLibraryImport(Guid Id, string ManifestPath, string ManifestSha256, string Prefix,
    string? PreviousPublication, long AccessRevision, string SourceSha256, bool MakeVisible, string State,
    Guid? JobId = null, string? PublicationId = null);

public sealed partial class Workspace
{
    public WikipediaLibraryImport? ReadWikipediaImport(string library) => _store.Read(s => s.DocumentLibraries?.GetValueOrDefault(library)?.WikipediaImport);

    // Producer must hold the existing publication lease. No grants are made by admission.
    public WikipediaLibraryImport BeginWikipediaImport(string libraryId, Guid id, string manifestPath, string manifestSha256, bool visible)
    {
        Wire.Require(!_store.IsReadOnly && id != Guid.Empty && Paths.Within(manifestPath, _store.DirectoryPath), "Preparación fuera del almacenamiento autorizado.");
        Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(manifestPath)) == manifestSha256, "La preparación cambió.");
        var prepared = WikipediaOffline.ValidatePrepared(manifestPath);
        Wire.Require(prepared.Sections.Count <= LibraryDocumentLimit, "La carga Web admite ocho secciones por paquete.");
        var prior = _store.Read(s => RequireLibrary(s, libraryId));
        Wire.Require(IsIndexedLibrary(prior) && prior.Maintenance is { Active: true }, "Este flujo requiere una biblioteca SQLite registrada y activa.");
        if (prior.WikipediaImport is { State: "Ready" } active)
        { Wire.Require(active.Id == id && active.ManifestSha256 == manifestSha256 && active.MakeVisible == visible, "Resuelve primero el paquete pendiente, conservando su opción original."); return active; }
        var prefix = "inbox-" + id.ToString("N") + "/";
        var files = ReadMaintenanceSource(prior, default);
        Wire.Require(!files.Any(f => f.Path.StartsWith(prefix, StringComparison.Ordinal)), "El lote ya existe fuera de esta operación.");
        var added = prepared.Sections.Select(f => new LibraryDocument("", "", prefix + f.Path, new FileInfo(WikipediaOffline.Child(Path.Combine(Path.GetDirectoryName(manifestPath)!, "documents"), f.Path)).Length, f.Sha256));
        var expected = ProductSourceFingerprint(files.Concat(added).OrderBy(f => f.Path, StringComparer.Ordinal));
        var record = new WikipediaLibraryImport(id, Paths.Relative(_store.DirectoryPath, manifestPath), manifestSha256, prefix,
            prior.Published?.Manifest.Id, prior.AccessRevision, expected, visible, "Ready");
        return _store.Update(s => { var current = RequireLibrary(s, libraryId);
            Wire.Require(SameLibrary(current, prior), "Cambió la biblioteca durante la admisión.");
            s.DocumentLibraries![libraryId] = current with { WikipediaImport = record }; return record; });
    }

    // Called with the publisher stopped and the owned upload quarantined, never restoring an old ACL snapshot.
    public void CancelWikipediaImport(string libraryId, Guid id) => _store.Update(s =>
    {
        var current = RequireLibrary(s, libraryId); var pending = current.WikipediaImport;
        Wire.Require(pending is { State: "Ready" } && pending.Id == id && current.Published?.Manifest.Id == pending.PreviousPublication
            && current.ProductPublish is not { State: "Running" }, "No se puede retirar un paquete en ejecución o ya publicado.");
        s.DocumentLibraries![libraryId] = current with { WikipediaImport = pending with { State = "Cancelled" }, Pending = null, Blocked = null }; return true;
    });

    private DocumentLibraryState AttachWikipediaPublication(DocumentLibraryState prior, DocumentLibraryState next)
    {
        if (next.Published is null) return next;
        var import = prior.WikipediaImport is { State: "Ready" } p ? p : null;
        var bindings = new List<WikipediaBinding>();
        if (prior.Published is { } previous && prior.WikipediaEvidenceSeals?.GetValueOrDefault(previous.Manifest.Id) is { } digest)
        {
            Wire.Require(WikipediaOffline.Digest(digest), "Sello de procedencia inválido.");
            var bytes = WikipediaOffline.Bytes(WikipediaSealPath(digest));
            Wire.Require(WikipediaOffline.Sha(bytes) == digest, "El sello previo fue alterado.");
            var old = Wire.Decode<WikipediaSeal>(WikipediaOffline.Utf8.GetString(bytes));
            Wire.Require(old.LibraryId == prior.Id && old.PublicationId == previous.Manifest.Id && old.Schema is "wikipedia-evidence/1" or "wikipedia-evidence/2", "Procedencia previa incompatible.");
            foreach (var binding in old.Bindings)
            {
                var item = next.Published.Manifest.Completed.SingleOrDefault(c => c.Document.ResourceId == binding.ResourceId
                    && c.Document.VersionId == binding.VersionId && c.Document.Sha256 == binding.DocumentSha256);
                if (item is not null && WikipediaSegments(next, item).Any(s => s.EvidenceId == binding.EvidenceId && s.Sha256 == binding.SegmentSha256)) bindings.Add(binding);
            }
        }
        if (import is not null)
        {
            Wire.Require(IsIndexedLibrary(next) && prior.ProductPublish is { State: "Running", Stage: "Syncing" } job
                && job.Id == import.JobId && job.MakeVisible == import.MakeVisible && prior.AccessRevision == import.AccessRevision
                && prior.Published?.Manifest.Id == import.PreviousPublication
                && ProductSourceFingerprint(next.Published.Manifest.Documents.OrderBy(d => d.Path, StringComparer.Ordinal)) == import.SourceSha256,
                "El paquete no coincide con el trabajo, corte o acceso esperado.");
            var manifest = WikipediaOffline.Child(_store.DirectoryPath, import.ManifestPath);
            Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(manifest)) == import.ManifestSha256, "La preparación cambió antes del sello.");
            var prepared = WikipediaOffline.ValidatePrepared(manifest);
            foreach (var section in prepared.Sections)
            {
                var item = next.Published.Manifest.Completed.SingleOrDefault(c => c.Document.Path == import.Prefix + section.Path && c.Document.Sha256 == section.Sha256);
                Wire.Require(item is not null, "Falta una sección del paquete en la publicación completa.");
                foreach (var segment in WikipediaSegments(next, item))
                    bindings.Add(new(item.Document.ResourceId, item.Document.VersionId, item.Document.Sha256, segment.EvidenceId, segment.Sha256, section));
                if (section.Figure is { } figure)
                {
                    var image = WikipediaOffline.Bytes(WikipediaOffline.Child(Path.GetDirectoryName(manifest)!, figure.File));
                    _ = WikipediaPngEvidence.Validate(image, figure.Metadata.Sha256); PreserveWikipediaImage(figure.Metadata.Sha256, image);
                }
            }
        }
        if (bindings.Count == 0) return next;
        Wire.Require(bindings.Select(b => b.EvidenceId).Distinct(StringComparer.Ordinal).Count() == bindings.Count, "Procedencias duplicadas en el paquete.");
        var seal = new WikipediaSeal("wikipedia-evidence/2", next.Id, next.Published.Manifest.Id, bindings);
        var content = WikipediaOffline.Utf8.GetBytes(Wire.Encode(seal));
        Wire.Require(content.Length <= WikipediaOffline.MaximumBytes, "Sello de procedencia demasiado grande.");
        var hash = WikipediaOffline.Sha(content); var path = WikipediaSealPath(hash); Paths.NoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(content); file.Flush(true); }
            try { File.Move(temp, path); } catch (IOException) when (File.Exists(path)) { Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(path)) == hash, "Sello existente alterado."); }
        } finally { if (File.Exists(temp)) File.Delete(temp); }
        var seals = new Dictionary<string, string>(next.WikipediaEvidenceSeals ?? []) { [next.Published.Manifest.Id] = hash };
        return next with { WikipediaEvidenceSeals = seals, WikipediaImport = import is null ? next.WikipediaImport : import with { State = "Published", PublicationId = next.Published.Manifest.Id } };
    }

    private List<DocumentSegment> WikipediaSegments(DocumentLibraryState library, LibraryCheckpoint item)
    {
        if (item.Parts is not null)
        {
            var store = LibraryIndex(library);
            return CheckpointVersions(item).SelectMany(version => store.ReadVersions([version])[version].Result.Resources
                .Single(r => r.SourceSha256 == item.Document.Sha256).Segments).ToList();
        }
        Wire.Require(item.Unreadable is null, "Sección sin pasajes completos.");
        var result = IsIndexedLibrary(library)
            ? LibraryIndex(library).ReadVersions([item.Document.VersionId])[item.Document.VersionId].Result
            : LibraryWorkspace()._store.Read(s => RequireDocumentResult(s, item.ResultId));
        Wire.Require(result.Complete && result.Id == item.ResultId, "Extracción de sección incompleta o ajena al corte.");
        var resource = result.Resources.Single(r => r.SourceSha256 == item.Document.Sha256);
        var segments = resource.Segments.Where(s => IsIndexedLibrary(library) || item.SegmentIds.Contains(s.Id)).ToList();
        Wire.Require(segments.Count > 0, "Sección sin pasajes completos."); return segments;
    }
}
