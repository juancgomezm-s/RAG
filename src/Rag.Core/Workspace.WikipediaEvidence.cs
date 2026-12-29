namespace Rag.Core;

public sealed partial class Workspace
{
    private sealed record WikipediaBinding(string ResourceId, string VersionId, string DocumentSha256,
        string EvidenceId, string SegmentSha256, WikipediaPreparedSection Section);
    private sealed record WikipediaSeal(string Schema, string LibraryId, string PublicationId, List<WikipediaBinding> Bindings);
    private string WikipediaSealPath(string digest) => Path.Combine(LibraryStorage, "wikipedia-evidence", digest + ".json");
    private string WikipediaImagePath(string digest) => Path.Combine(LibraryStorage, "wikipedia-images", digest + ".png");

    /// <summary>Explicit operator action after publication. It grants no read access and never fetches a source.</summary>
    public string SealWikipediaEvidence(string libraryId, string preparedManifest, CancellationToken cancellation = default)
    {
        Wire.Require(!_store.IsReadOnly, "El sellado de evidencia requiere un almacenamiento con escritura autorizada.");
        var prepared = WikipediaOffline.ValidatePrepared(preparedManifest);
        var library = _store.Read(s => RequireLibrary(s, libraryId));
        var publication = RequireLibraryPublication(library).Manifest;
        var bindings = new List<WikipediaBinding>();
        foreach (var section in prepared.Sections)
        {
            cancellation.ThrowIfCancellationRequested();
            var document = publication.Completed.SingleOrDefault(x => x.Document.Path == section.Path)?.Document;
            Wire.Require(document is not null && document.Sha256 == section.Sha256, "La sección no está publicada en esta versión.");
            var segments = new List<DocumentSegment>();
            for (int part = 0, parts = 1; part < parts; part++)
            {
                var resource = ReadPublishedLibraryResource(libraryId, publication.Id, document.ResourceId, document.Sha256, cancellation, part);
                Wire.Require(resource.Complete, "La extracción de la sección no está completa.");
                parts = resource.Parts;
                segments.AddRange(resource.Segments);
            }
            Wire.Require(segments.Count > 0, "La extracción de la sección no está completa.");
            foreach (var segment in segments)
            {
                // Access is revalidated as well as extraction. The seal does not restore revoked rights.
                _ = ResolveDocumentLibraryCitation(libraryId, segment.EvidenceId, cancellation, publication.Id);
                bindings.Add(new(document.ResourceId, document.VersionId, document.Sha256, segment.EvidenceId, segment.Sha256, section));
            }
            if (section.Figure is { } figure)
            {
                var image = WikipediaOffline.Bytes(WikipediaOffline.Child(Path.GetDirectoryName(Paths.Full(preparedManifest))!, figure.File));
                _ = WikipediaPngEvidence.Validate(image, figure.Metadata.Sha256);
                PreserveWikipediaImage(figure.Metadata.Sha256, image);
            }
        }
        var seal = new WikipediaSeal(prepared.Schema == WikipediaOffline.FiguresSchema ? "wikipedia-evidence/2" : "wikipedia-evidence/1", libraryId, publication.Id, bindings);
        var bytes = WikipediaOffline.Utf8.GetBytes(Wire.Encode(seal));
        Wire.Require(bytes.Length <= WikipediaOffline.MaximumBytes, "Sello de evidencia demasiado grande.");
        var digest = WikipediaOffline.Sha(bytes);
        var path = WikipediaSealPath(digest); Paths.NoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Content-addressed and atomic. A failed state commit may leave an unreferenced file, never a valid seal.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path))
            { Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(path)) == digest, "Sello existente alterado."); }
            cancellation.ThrowIfCancellationRequested();
            _store.Update(s =>
            {
                var current = RequireLibrary(s, libraryId);
                Wire.Require(current.Published?.Manifest.Id == publication.Id, "La publicación cambió antes del sello; repita sobre la vigente.");
                Wire.Require(current.WikipediaEvidenceSeals?.GetValueOrDefault(publication.Id) is not { } prior || prior == digest,
                    "Esta publicación ya tiene otra procedencia sellada; no se sustituye silenciosamente.");
                var seals = new Dictionary<string, string>(current.WikipediaEvidenceSeals ?? [], StringComparer.Ordinal) { [publication.Id] = digest };
                s.DocumentLibraries![libraryId] = current with { WikipediaEvidenceSeals = seals };
                s.Revision++;
                return true;
            });
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return digest;
    }

    public WikipediaOrigin? ResolveWikipediaOrigin(string libraryId, string publicationId, string evidenceId, CancellationToken cancellation = default)
    {
        // This is intentionally first. Even metadata and old links are withheld after revocation.
        var citation = ResolveDocumentLibraryCitation(libraryId, evidenceId, cancellation, publicationId);
        var digest = _store.Read(s => RequireLibrary(s, libraryId).WikipediaEvidenceSeals?.GetValueOrDefault(publicationId));
        if (digest is null) return null;
        Wire.Require(WikipediaOffline.Digest(digest), "Identificador del sello no válido.");
        var bytes = WikipediaOffline.Bytes(WikipediaSealPath(digest));
        Wire.Require(WikipediaOffline.Sha(bytes) == digest, "La evidencia de origen fue alterada.");
        var seal = Wire.Decode<WikipediaSeal>(WikipediaOffline.Utf8.GetString(bytes));
        Wire.Require(seal.Schema is "wikipedia-evidence/1" or "wikipedia-evidence/2" && seal.LibraryId == libraryId && seal.PublicationId == publicationId,
            "El sello pertenece a otra biblioteca o publicación.");
        var binding = seal.Bindings.SingleOrDefault(x => x.EvidenceId == evidenceId);
        if (binding is null) return null; // Other ordinary documents remain ordinary citations.
        Wire.Require(binding.ResourceId == citation.Document.ResourceId && binding.VersionId == citation.Document.VersionId
            && binding.DocumentSha256 == citation.Document.Sha256 && binding.SegmentSha256 == citation.Segment.Sha256,
            "El origen no corresponde a la versión o pasaje citado.");
        var section = binding.Section;
        Wire.Require(section.Sha256 == binding.DocumentSha256 && section.OldId > 0, "Sección de origen inconsistente.");
        _ = ResolveDocumentLibraryCitation(libraryId, evidenceId, cancellation, publicationId);
        return new(section.Title, section.OldId, section.Anchor, section.LinkAnchor, WikipediaOffline.RevisionUrl(section.OldId, section.Anchor, section.LinkAnchor), "es-ES",
            section.CaptureSha256, section.Sha256, section.CapturedUtc, section.Attribution, section.License)
        { Figure = section.Figure?.Metadata };
    }

    public byte[] ReadWikipediaFigure(string libraryId, string publicationId, string evidenceId, string figureId, CancellationToken cancellation = default)
    {
        var origin = ResolveWikipediaOrigin(libraryId, publicationId, evidenceId, cancellation);
        Wire.Require(origin?.Figure is { } && origin.Figure.Id == figureId, "La figura no pertenece a esta sección y revisión autorizadas.");
        var figure = origin.Figure;
        Wire.Require(WikipediaOffline.Digest(figure.Sha256), "Huella de figura no admitida.");
        var bytes = WikipediaOffline.Bytes(WikipediaImagePath(figure.Sha256));
        var size = WikipediaPngEvidence.Validate(bytes, figure.Sha256);
        Wire.Require(size.Width == figure.Width && size.Height == figure.Height, "Dimensiones distintas de la variante sellada.");
        _ = ResolveWikipediaOrigin(libraryId, publicationId, evidenceId, cancellation);
        return bytes;
    }

    private void PreserveWikipediaImage(string sha256, byte[] bytes)
    {
        var path = WikipediaImagePath(sha256); Paths.NoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path))
            { Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(path)) == sha256, "PNG inmutable existente alterado."); }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
