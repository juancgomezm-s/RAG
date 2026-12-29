namespace Rag.Core;

public sealed partial class Workspace
{
    public List<LibraryDocument> DocumentLibraryDocuments(string libraryId) => _store.Read(state =>
    {
        var library = RequireLibrary(state, libraryId);
        return VisibleLibraryDocuments(library).Select(x => x.Document).ToList();
    });

    public string? PublishedDocumentLibraryId(string libraryId) =>
        _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId)?.Published?.Manifest.Id);

    /// <summary>
    /// The published text of one document, part by part, or null when who reads cannot open it. It comes from the
    /// extraction and does not hash the original again: it says what is published, it is not a citation.
    /// </summary>
    public (LibraryDocument Document, IEnumerable<PublishedLibraryResource> Parts)? ReadCurrentLibraryDocument(string libraryId, string path,
        CancellationToken cancellation = default)
    {
        var (publication, document) = _store.Read(state =>
        {
            var library = state.DocumentLibraries?.GetValueOrDefault(libraryId);
            return library is null ? (null, null) : (library.Published?.Manifest.Id, VisibleLibraryDocuments(library, path).FirstOrDefault()?.Document);
        });
        if (publication is null || document is null) return null;
        return (document, ReadPublishedLibraryParts(libraryId, publication, document.ResourceId, document.Sha256, cancellation));
    }

    /// <summary>
    /// Whether a published document says some words, whoever asks: a correction is closed for everybody, not only for the
    /// readers of the document. No text leaves this method. Null when the document is not published or could not be read.
    /// </summary>
    public TeamMemoryDatum? CompareLibraryDocument(string libraryId, string path, string says, string shouldSay, TeamMemoryPlace? place, CancellationToken cancellation = default)
    {
        using var server = DocumentReaderScope.EnterServer();
        if (ReadCurrentLibraryDocument(libraryId, path, cancellation) is not { } current) return null;
        TeamMemoryDatum? found = null;
        foreach (var part in current.Parts)
        {
            cancellation.ThrowIfCancellationRequested();
            found = found.GetValueOrDefault() | TeamMemoryText.Compare(string.Join(' ', part.Segments.OrderBy(x => x.Number).Select(x => x.Text)), says, shouldSay, place);
        }
        return found;
    }

    public DocumentLibraryAdministration? GetDocumentLibraryAdministration(string libraryId) => _store.Read(state =>
    {
        var library = state.DocumentLibraries?.GetValueOrDefault(libraryId);
        if (library is null) return null;
        var denied = library.Revoked.ToHashSet(StringComparer.Ordinal);
        var documents = library.Published?.Manifest.Documents ?? [];
        var unreadable = UnreadableDocuments(library);
        return new DocumentLibraryAdministration(LibraryStatus(library), documents.Select(document =>
        {
            var exclusion = LibraryReadExclusion(library, document) ?? (denied.Contains(document.ResourceId) ? "Revoked" : null);
            return new LibraryAccessDocument(document, exclusion is null, exclusion)
            { Audiences = library.ReadAudiences?.GetValueOrDefault(document.ResourceId) ?? [], Unreadable = unreadable?.GetValueOrDefault(document.ResourceId) };
        }).ToList(), library.Maintenance is not null) { PublishedSpace = library.Published?.Manifest.Space };
    });

    /// <summary>Published documents without fragments and the code of the reason, by resource; null when there are none.</summary>
    private static Dictionary<string, string>? UnreadableDocuments(DocumentLibraryState library)
    {
        Dictionary<string, string>? found = null;
        foreach (var step in library.Published?.Manifest.Completed ?? [])
            if (step.Unreadable is { } code) (found ??= new(StringComparer.Ordinal))[step.Document.ResourceId] = code;
        return found;
    }

    public DocumentLibraryStatus SetDocumentLibraryAccess(string libraryId, string path, bool allowed)
    {
        Wire.Require(Paths.SafeRelative(path), "Use la ruta relativa exacta del documento.");
        using var access = OpenLibraryLock("access");
        var library = ChangeLibrary(libraryId, current =>
        {
            var id = current.Maintenance is { } maintenance
                ? maintenance.Documents.Values.SingleOrDefault(item => item.Path == path)?.ResourceId
                : LibraryResourceId(libraryId, path);
            Wire.Require(id is not null && (!allowed || current.Maintenance is null
                || current.Maintenance.Active && !current.Maintenance.Documents[id].Retired), "El documento está retirado o es ajeno a la biblioteca.");
            Wire.Require(current.Revoked.Contains(id, StringComparer.Ordinal) || current.Published?.Manifest.Documents.Any(x => x.ResourceId == id) == true
                || current.Pending?.Documents.Any(x => x.ResourceId == id) == true, "Documento ajeno a la biblioteca.");
            return UpdateLibraryAccess(current, id, allowed);
        });
        return LibraryStatus(library);
    }

    public DocumentLibraryStatus SetPublishedDocumentLibraryAccess(string libraryId, string publicationId, string resourceId,
        bool expectedAllowed, bool allowed)
    {
        Wire.Require(LibraryDigest(publicationId) && LibraryDigest(resourceId), "Identificador de biblioteca inválido.");
        using var access = OpenLibraryLock("access");
        var library = ChangeLibrary(libraryId, current =>
        {
            var publication = RequireLibraryPublication(current);
            Wire.Require(publication.Manifest.Id == publicationId, "Cambió la publicación. Actualiza la biblioteca e inténtalo de nuevo.");
            var document = publication.Manifest.Documents.SingleOrDefault(x => x.ResourceId == resourceId);
            Wire.Require(document is not null && (!allowed || EligibleForLibraryRead(current, document)), "Documento retirado o ajeno a la publicación.");
            var currentlyAllowed = !current.Revoked.Contains(resourceId, StringComparer.Ordinal);
            Wire.Require(currentlyAllowed == expectedAllowed, "Cambió el acceso. Actualiza la biblioteca e inténtalo de nuevo.");
            return UpdateLibraryAccess(current, resourceId, allowed);
        });
        return LibraryStatus(library);
    }

    /// <summary>Fija las audiencias que pueden leer un documento publicado. Lista vacía: sin restricción por audiencia.</summary>
    public DocumentLibraryStatus SetPublishedDocumentReadAudiences(string libraryId, string publicationId, string resourceId,
        IReadOnlyList<string> expectedAudiences, IReadOnlyList<string> audiences)
    {
        Wire.Require(LibraryDigest(publicationId) && LibraryDigest(resourceId), "Identificador de biblioteca inválido.");
        Wire.Require(audiences.Count <= 16 && audiences.All(DocumentReaderScope.ValidAudience) && audiences.Distinct(StringComparer.Ordinal).Count() == audiences.Count,
            "Hasta 16 audiencias distintas en minúsculas, dígitos, guion o guion bajo (1-40).");
        using var access = OpenLibraryLock("access");
        var library = ChangeLibrary(libraryId, current =>
        {
            var publication = RequireLibraryPublication(current);
            Wire.Require(publication.Manifest.Id == publicationId, "Cambió la publicación. Actualiza la biblioteca e inténtalo de nuevo.");
            Wire.Require(publication.Manifest.Documents.Any(x => x.ResourceId == resourceId), "Documento ajeno a la publicación.");
            var present = current.ReadAudiences?.GetValueOrDefault(resourceId) ?? [];
            Wire.Require(present.Order(StringComparer.Ordinal).SequenceEqual(expectedAudiences.Order(StringComparer.Ordinal)),
                "Cambiaron las audiencias. Actualiza la biblioteca e inténtalo de nuevo.");
            var map = new SortedDictionary<string, List<string>>(current.ReadAudiences ?? new(), StringComparer.Ordinal);
            if (audiences.Count == 0) map.Remove(resourceId);
            else map[resourceId] = audiences.Order(StringComparer.Ordinal).ToList();
            return current with { ReadAudiences = map.Count == 0 ? null : map, AccessRevision = IsIndexedLibrary(current) ? checked(current.AccessRevision + 1) : current.AccessRevision };
        });
        return LibraryStatus(library);
    }

    private static DocumentLibraryState UpdateLibraryAccess(DocumentLibraryState library, string resourceId, bool allowed)
    {
        var revoked = library.Revoked.ToHashSet(StringComparer.Ordinal);
        if (allowed) revoked.Remove(resourceId);
        else revoked.Add(resourceId);
        return library with { Revoked = revoked.Order(StringComparer.Ordinal).ToList(), AccessRevision = IsIndexedLibrary(library) ? checked(library.AccessRevision + 1) : library.AccessRevision };
    }

    public Task<DocumentLibraryQuery> SearchDocumentLibraryAsync(string libraryId, DocumentHybridContextSpec spec,
        IDocumentEmbeddings embeddings, CancellationToken cancellation = default) =>
        QueryDocumentLibrary(libraryId, spec, embeddings, null, cancellation);

    public Task<DocumentLibraryQuery> AnswerDocumentLibraryAsync(string libraryId, DocumentHybridContextSpec spec,
        IDocumentEmbeddings embeddings, DocumentGeneration generator, CancellationToken cancellation = default)
    {
        Wire.Require(generator is not null, "Falta el generador de respuesta.");
        return QueryDocumentLibrary(libraryId, spec, embeddings, generator, cancellation);
    }

    public T ReadDocumentLibraryReviewScope<T>(string libraryId, Func<DocumentLibraryReviewScope?, T> read)
    {
        if (!Directory.Exists(LibraryStorage)) return read(null);
        using var access = OpenLibraryLock("access", sharedRead: true);
        var scope = _store.Read(state =>
        {
            var library = state.DocumentLibraries?.GetValueOrDefault(libraryId);
            if (library?.Published is not { } publication) return null;
            // Cached review text can disclose source content even without opening a citation.
            // Validate every visible dependency before any review callback (replay/list/view/compare).
            foreach (var item in VisibleLibraryDocuments(library))
            {
                try
                {
                    VerifyLibraryDependency(library, library.Root, item.Document, item.Document.Path);
                    VerifyLibraryDependency(library, LibraryVersionRoot(item.Document), item.Document,
                        Path.GetFileName(item.Document.Path));
                }
                catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
            }
            return ReviewScope(library, publication);
        });
        return read(scope);
    }

    private static DocumentLibraryReviewScope ReviewScope(DocumentLibraryState library, LibraryPublication publication)
    {
        var visible = VisibleLibraryDocuments(library).Select(row => row.Document.ResourceId + "/" + row.Document.VersionId)
            .Order(StringComparer.Ordinal);
        return new(publication.Manifest.Id, Wire.Id(visible.ToArray()));
    }

    private async Task<DocumentLibraryQuery> QueryDocumentLibrary(string libraryId, DocumentHybridContextSpec spec,
        IDocumentEmbeddings embeddings, DocumentGeneration? generator, CancellationToken cancellation)
    {
        // Una revocación confirmada no puede intercalarse entre el filtro y el envío del contexto.
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: cancellation);
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        var publication = RequireLibraryPublication(library);
        var visible = VisibleLibraryDocuments(library).Where(x => CheckpointSegments(x) > 0).ToList();
        var scope = generator is null ? null : ReviewScope(library, publication);
        if (visible.Count == 0) return new(publication.Manifest.Id, null, null)
            { ReviewScope = scope, EmbeddingSpace = publication.Manifest.Space };
        if (IsIndexedLibrary(library))
            return await QueryIndexedLibraryAsync(libraryId, library, publication, visible, spec, embeddings, generator, scope,
                cancellation).ConfigureAwait(false);
        var allowedSegments = visible.SelectMany(x => x.SegmentIds).ToHashSet(StringComparer.Ordinal);
        var staging = LibraryWorkspace();
        var storedIndex = ReadLibraryIndex(publication) ?? throw new InvalidOperationException("La publicación no tiene índice.");
        var index = staging.BuildLibraryHybridIndex(storedIndex.Spec with
        {
            CorpusResultIds = visible.Select(x => x.ResultId).Order(StringComparer.Ordinal).ToList(),
            Vectors = storedIndex.Spec.Vectors.Where(x => allowedSegments.Contains(x.SegmentId)).ToList()
        }, library.Storage == ExternalLibraryStorage, cancellation);
        var context = await staging.BuildDocumentEmbeddingContextAsync(index, spec, embeddings, cancellation).ConfigureAwait(false);
        if (spec.ExpandDocxTableRows) ValidateRowContext();
        void ValidateRowContext()
        {
            // Rankings, signal windows and counts also derive from visible documents, even when
            // the context budget excludes every citation. Validate all those dependencies.
            foreach (var item in visible)
            {
                cancellation.ThrowIfCancellationRequested();
                try { ReadLibraryBytes(library.Root, item.Document, item.Document.Path, cancellation); }
                catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
            }
            var returned = context.Search.Hits.Select(hit => (EvidenceId: hit.Citation.Id, Segment: hit.Segment))
                .Concat(context.Citations.Select(citation => (EvidenceId: citation.Evidence.Id, Segment: citation.Fragment.Segment)));
            foreach (var item in returned)
            {
                cancellation.ThrowIfCancellationRequested();
                var resolved = ResolveDocumentLibraryCitation(libraryId, item.EvidenceId, cancellation, publication.Manifest.Id);
                Wire.Require(resolved.Segment.Id == item.Segment.Id
                    && resolved.Segment.Text == item.Segment.Text
                    && resolved.Segment.Sha256 == item.Segment.Sha256
                    && resolved.Segment.Location == item.Segment.Location,
                    "El contexto de fila no coincide con la evidencia publicada.");
            }
        }
        var answer = generator is null ? null : await SelectDocumentAnswerAsync(context, generator, cancellation).ConfigureAwait(false);
        // External source edits do not acquire the library access lock. Revalidate before releasing /2 output.
        if (generator?.UsesMultiEvidence == true) ValidateRowContext();
        return new(publication.Manifest.Id, context, answer) { ReviewScope = scope, EmbeddingSpace = publication.Manifest.Space };
    }

    public DocumentLibraryCitation ResolveDocumentLibraryCitation(string libraryId, string evidenceId,
        CancellationToken cancellation = default) =>
        ResolveDocumentLibraryCitation(libraryId, evidenceId, cancellation, publicationId: null);

    public DocumentLibraryCitation ResolveDocumentLibraryCitation(string libraryId, string evidenceId,
        CancellationToken cancellation, string? publicationId)
    {
        Wire.Require(LibraryDigest(evidenceId) && (publicationId is null || LibraryDigest(publicationId)), "Identificador de evidencia o publicación inválido.");
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: cancellation);
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        var publication = RequireLibraryPublication(library);
        var generation = publication.Manifest.Id;
        LibrarySync? historical = null;
        if (publicationId is not null && publicationId != generation)
        {
            var proof = ReadLibraryPublicationProof(publicationId);
            // A saved SQLite citation is not a new search. Its verified manifest pins the
            // extraction; current access below still decides whether it may be read.
            if (IsIndexedLibrary(library) && proof?.LibraryId == libraryId) historical = proof.Manifest;
            else Wire.Require(IsEquivalentPublication(proof, libraryId, publication.Manifest, ReviewScope(library, publication).AccessSha256),
                "La cita pertenece a una publicación anterior sin un original equivalente verificable.");
            generation = publicationId;
        }
        var visible = VisibleLibraryDocuments(library).ToList();
        if (historical is not null)
        {
            var allowed = visible.ToDictionary(x => x.Document.ResourceId, StringComparer.Ordinal);
            visible = historical.Completed.Where(x => CheckpointSegments(x) > 0
                && allowed.TryGetValue(x.Document.ResourceId, out var current)
                && current.Document.Path == x.Document.Path).ToList();
        }
        else visible = visible.Where(x => CheckpointSegments(x) > 0).ToList();
        Wire.Require(visible.Count > 0, "Cita ajena a la publicación accesible.");
        var selection = IsIndexedLibrary(library) ? SelectIndexedCitation(library, visible, evidenceId)
            : LibraryWorkspace()._store.Read(state =>
        {
            foreach (var item in visible)
            {
                var result = RequireDocumentResult(state, item.ResultId);
                Wire.Require(result.Complete, "La cita pertenece a una extracción incompleta.");
                var resource = result.Resources.Single();
                Wire.Require(resource.SourceSha256 == item.Document.Sha256,
                    "La extracción no corresponde a la versión original publicada.");
                var segment = resource.Segments.SingleOrDefault(x => x.EvidenceId == evidenceId && item.SegmentIds.Contains(x.Id));
                if (segment is not null)
                {
                    var plan = state.DocumentCorpusPlans[result.PlanId];
                    var snapshot = state.Snapshots[plan.SnapshotId];
                    return new LibraryCitationSelection(item.Document, segment, result, resource, plan, snapshot);
                }
            }
            throw new InvalidOperationException("Cita ajena a la publicación accesible.");
        });
        if (selection.Plan.Spec.Part is not null)
            return ResolvePartCitation(library, generation, selection,
                historical is null && (library.Maintenance is not null || generation != publication.Manifest.Id), cancellation);
        Wire.Require(selection.Plan.Spec.MaxSegments == MaxSegmentsFor(selection.Document),
            "La cita no coincide con el presupuesto fijado en la publicación.");
        byte[] bytes;
        try
        {
            if (historical is null && (library.Maintenance is not null || generation != publication.Manifest.Id))
                ReadLibraryBytes(library.Root, selection.Document, selection.Document.Path, cancellation);
            bytes = ReadLibraryBytes(LibraryVersionRoot(selection.Document), selection.Document, Path.GetFileName(selection.Document.Path), cancellation);
        }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        if (selection.Segment.Location.Xlsx is not null)
        {
            Wire.Require(selection.Document.XlsxExtractor == DocumentXlsxExtraction.Extractor
                && selection.Plan.Spec.XlsxExtractor == DocumentXlsxExtraction.Extractor
                && selection.Resource.Xlsx is not null,
                "La cita XLSX no conserva el extractor registrado.");
            var parsed = DocumentXlsxExtraction.Extract(selection.Snapshot.SourceId, selection.Resource.UnitPath, bytes,
                selection.Document.Sha256, selection.Plan.Spec, cancellation);
            Wire.Require((parsed.State is DocumentTextState.Ready or DocumentTextState.Empty) && parsed.Origin is not null
                && Wire.Encode(parsed.Origin) == Wire.Encode(selection.Resource.Xlsx),
                "El original XLSX de la biblioteca ya no coincide con la extracción citada.");
            var verifiedSegment = parsed.Segments.SingleOrDefault(item => item.Location.Xlsx == selection.Segment.Location.Xlsx)
                ?? throw new InvalidOperationException("El localizador XLSX de la biblioteca no se pudo revalidar.");
            Wire.Require(verifiedSegment.Text == selection.Segment.Text
                && verifiedSegment.Sha256 == selection.Segment.Sha256,
                "El localizador XLSX de la biblioteca no coincide con el texto derivado citado.");
            return new(generation, selection.Document, selection.Segment, null)
            { XlsxBytes = bytes, XlsxOrigin = parsed.Origin };
        }
        if (selection.Segment.Location.Csv is not null)
        {
            Wire.Require(selection.Document.CsvExtractor == DocumentCsvExtraction.Extractor
                && selection.Plan.Spec.CsvExtractor == DocumentCsvExtraction.Extractor
                && selection.Resource.Csv is not null,
                "La cita CSV no conserva el extractor registrado.");
            var parsed = DocumentCsvExtraction.Extract(selection.Snapshot.SourceId, selection.Resource.UnitPath, bytes,
                selection.Document.Sha256, selection.Plan.Spec, cancellation);
            Wire.Require((parsed.State is DocumentTextState.Ready or DocumentTextState.Empty) && parsed.Origin is not null
                && Wire.Encode(parsed.Origin) == Wire.Encode(selection.Resource.Csv),
                "El original CSV de la biblioteca ya no coincide con la extracción citada.");
            var verifiedSegment = parsed.Segments.SingleOrDefault(item => item.Location.Csv == selection.Segment.Location.Csv)
                ?? throw new InvalidOperationException("El localizador CSV de la biblioteca no se pudo revalidar.");
            Wire.Require(verifiedSegment.Text == selection.Segment.Text
                && verifiedSegment.Sha256 == selection.Segment.Sha256,
                "El localizador CSV de la biblioteca no coincide con el texto derivado citado.");
            return new(generation, selection.Document, selection.Segment, null)
            { CsvBytes = bytes, CsvOrigin = parsed.Origin };
        }
        if (selection.Segment.Location.Docx is not null)
        {
            Wire.Require(selection.Document.DocxExtractor == DocumentDocxExtraction.Extractor
                && selection.Plan.Spec.DocxExtractor == DocumentDocxExtraction.Extractor
                && selection.Resource.Docx is not null,
                "La cita DOCX no conserva el extractor registrado.");
            var parsed = DocumentDocxExtraction.Extract(selection.Snapshot.SourceId, selection.Resource.UnitPath, bytes,
                selection.Document.Sha256, selection.Plan.Spec, cancellation);
            Wire.Require((parsed.State is DocumentTextState.Ready or DocumentTextState.Empty) && parsed.Origin is not null
                && Wire.Encode(parsed.Origin) == Wire.Encode(selection.Resource.Docx),
                "El original DOCX de la biblioteca ya no coincide con la extracción citada.");
            var verifiedSegment = parsed.Segments.SingleOrDefault(item => item.Location.Docx == selection.Segment.Location.Docx)
                ?? throw new InvalidOperationException("El localizador DOCX de la biblioteca no se pudo revalidar.");
            Wire.Require(verifiedSegment.Text == selection.Segment.Text
                && verifiedSegment.Sha256 == selection.Segment.Sha256,
                "El localizador DOCX de la biblioteca no coincide con el texto derivado citado.");
            return new(generation, selection.Document, selection.Segment, null) { DocxBytes = bytes };
        }
        return new(generation, selection.Document, selection.Segment,
            selection.Segment.Location.PdfPage is null ? null : bytes)
        { TextBytes = selection.Segment.Location.PdfPage is null ? bytes : null };
    }

    private static LibraryPublication RequireLibraryPublication(DocumentLibraryState library) =>
        library.Published ?? throw new InvalidOperationException("La biblioteca todavía no tiene una publicación.");

    private static bool EligibleForLibraryRead(DocumentLibraryState library, LibraryDocument document) => LibraryReadExclusion(library, document) is null;

    private static string? LibraryReadExclusion(DocumentLibraryState library, LibraryDocument document)
    {
        if (library.Maintenance is not { } maintenance) return null;
        if (!maintenance.Active) return "SourceRetired";
        if (!maintenance.Documents.TryGetValue(document.ResourceId, out var route) || route.Path != document.Path) return "HistoricalPath";
        return route.Retired ? "DocumentRetired" : null;
    }

    private static IEnumerable<LibraryCheckpoint> VisibleLibraryDocuments(DocumentLibraryState library, string? path = null)
    {
        // Un conjunto: con miles de documentos ocultos, buscar en la lista por cada documento es cuadrático.
        var denied = library.Revoked.ToHashSet(StringComparer.Ordinal);
        return (library.Published?.Manifest.Completed ?? [])
        // Con una ruta, los permisos se miran solo en ese documento.
        .Where(x => path is null || x.Document.Path == path)
        .Where(x => DocumentReaderScope.Allows(library.ReadAudiences?.GetValueOrDefault(x.Document.ResourceId)))
        .Where(x => DocumentQueryPrefilter.Allows(x.Document.ResourceId))
        .Where(x => DocumentQueryPrefilter.Allows(x.Document.ResourceId))
        .Where(x => !denied.Contains(x.Document.ResourceId) && EligibleForLibraryRead(library, x.Document));
    }
}
