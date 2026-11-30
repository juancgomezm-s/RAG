using System.Security.Cryptography;

namespace Rag.Core;

// F3-H9: invalidación coherente. DAT-029 (cierre afectado por cambios de fuente), OPE-011/OPE-018 (revisiones coherentes o
// estado transitorio declarado), EVA-007 (recibido, procesado y consultable como hitos distintos).
public sealed record ModelSourceStatus(string UnitPath, string SnapshotId, string ModelSha256, string? CurrentSha256, string State);
public sealed record ConceptCoherence(string ConceptId, string Key, string State, List<string> Causes);
public sealed record KnowledgeCoherenceReport(string ResultId, bool Current, string Status, List<ModelSourceStatus> Sources,
    List<ConceptCoherence> Concepts, string Statement);

public sealed record ResourceMilestones(string Path, string? ResourceId, bool Received, bool Processed, bool Queryable, string? SourceSha256,
    string? PublishedSha256, List<string> Notes);
public sealed record LibraryCoherenceReport(string LibraryId, string? PublicationId, bool PendingSync, string Status, List<ResourceMilestones> Resources,
    int StaleCatalogFields, int StaleAnnotations, int DerivedOnRestricted, string Statement);

public sealed partial class Workspace
{
    /// <summary>DAT-029: un concepto que cita una fuente cambiada se invalida, y con él todo lo que depende de él.</summary>
    public KnowledgeCoherenceReport DocumentKnowledgeCoherence(string resultId)
    {
        var (result, current, sources) = _store.Read(state =>
        {
            var r = state.DocumentProposalResults.GetValueOrDefault(resultId) ?? throw new InvalidOperationException("Expediente documental desconocido.");
            var quotes = r.Report.Concepts.SelectMany(c => c.Fields.SelectMany(f => f.Quotes)).Select(q => (q.SnapshotId, q.UnitPath, q.SourceSha256))
                .Distinct().ToList();
            var list = quotes.Select(q =>
            {
                var root = state.Snapshots.GetValueOrDefault(q.SnapshotId)?.Root;
                return (q.UnitPath, q.SnapshotId, q.SourceSha256, Root: root);
            }).ToList();
            return (r, CurrentDocumentProposal(state, r), list);
        });
        var statuses = sources.Select(s =>
        {
            string? sha = null;
            var state = "SnapshotUnavailable";
            if (s.Root is not null && Paths.SafeRelative(s.UnitPath))
            {
                var path = Path.Combine(s.Root, s.UnitPath);
                if (File.Exists(path))
                {
                    sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
                    state = string.Equals(sha, s.SourceSha256, StringComparison.OrdinalIgnoreCase) ? "Current" : "Changed";
                }
                else state = "Missing";
            }
            return new ModelSourceStatus(s.UnitPath, s.SnapshotId, s.SourceSha256, sha, state);
        }).OrderBy(s => s.UnitPath, StringComparer.Ordinal).ToList();
        var changed = statuses.Where(s => s.State != "Current").Select(s => s.UnitPath).ToHashSet(StringComparer.Ordinal);
        var concepts = result.Report.Concepts;
        var causes = concepts.ToDictionary(c => c.Id, c => c.Fields.SelectMany(f => f.Quotes).Where(q => changed.Contains(q.UnitPath))
            .Select(q => "SOURCE_CHANGED:" + q.UnitPath).Distinct().ToList(), StringComparer.Ordinal);
        // Cierre: quien depende (directa o transitivamente) de un concepto invalidado también queda invalidado.
        var dependents = concepts.SelectMany(c => c.DependsOnConceptIds.Select(d => (From: d, To: c.Id))).ToLookup(e => e.From, e => e.To);
        var queue = new Queue<string>(causes.Where(c => c.Value.Count > 0).Select(c => c.Key));
        var byDependency = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var keyById = concepts.ToDictionary(c => c.Id, c => c.Key, StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var dependent in dependents[id])
            {
                var set = byDependency.TryGetValue(dependent, out var existing) ? existing : byDependency[dependent] = new(StringComparer.Ordinal);
                if (set.Add("DEPENDS_ON_INVALIDATED:" + keyById[id]) && causes[dependent].Count == 0 && set.Count == 1) queue.Enqueue(dependent);
            }
        }
        var rows = concepts.Select(c =>
        {
            var own = causes[c.Id];
            var inherited = byDependency.GetValueOrDefault(c.Id)?.Order(StringComparer.Ordinal).ToList() ?? [];
            var state = own.Count > 0 ? "Invalidated" : inherited.Count > 0 ? "InvalidatedByDependency" : "Coherent";
            return new ConceptCoherence(c.Id, c.Key, state, [.. own, .. inherited]);
        }).ToList();
        var status = !current ? "Superseded" : rows.Any(r => r.State != "Coherent") ? "Transitional" : "Coherent";
        return new(resultId, current, status, statuses, rows,
            "Compara las fuentes citadas por el modelo con las del inventario. Si cambiaron, el modelo y lo derivado de él (ficha, diccionario, "
            + "grafo y documentación) quedan en estado transitorio hasta reanalizar; no se presentan como vigentes.");
    }

    /// <summary>EVA-007: recibido (en la fuente), procesado (en la publicación) y consultable (visible para este lector), por separado.</summary>
    public LibraryCoherenceReport DocumentLibraryCoherence(string libraryId)
    {
        var (library, visible) = _store.Read(state =>
        {
            var l = RequireLibrary(state, libraryId);
            return (l, VisibleLibraryDocuments(l).Select(x => x.Document.ResourceId).ToHashSet(StringComparer.Ordinal));
        });
        var published = library.Published?.Manifest.Completed.Select(x => x.Document).ToList() ?? [];
        var byPath = published.ToDictionary(d => d.Path, StringComparer.Ordinal);
        var received = Directory.Exists(library.Root)
            ? Directory.EnumerateFiles(library.Root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(library.Root, f).Replace('\\', '/'))
                .Where(p => !p.Split('/').Any(part => part.StartsWith('.')) && (DocumentTextExtraction.Supports(p) || DocumentPdfExtraction.IsPdf(p)))
                .ToList()
            : [];
        var paths = received.Concat(byPath.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var rows = paths.Select(path =>
        {
            var file = Path.Combine(library.Root, path);
            var isReceived = received.Contains(path, StringComparer.Ordinal);
            var sourceSha = isReceived ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant() : null;
            var doc = byPath.GetValueOrDefault(path);
            var notes = new List<string>();
            if (doc is not null && sourceSha is not null && !string.Equals(doc.Sha256, sourceSha, StringComparison.OrdinalIgnoreCase))
                notes.Add("SOURCE_CHANGED_SINCE_PUBLICATION");
            if (doc is null && isReceived) notes.Add("NOT_YET_PUBLISHED");
            if (doc is not null && !isReceived) notes.Add("REMOVED_FROM_SOURCE");
            if (doc is not null && !visible.Contains(doc.ResourceId)) notes.Add("NOT_QUERYABLE_FOR_THIS_READER");
            return new ResourceMilestones(path, doc?.ResourceId, isReceived, doc is not null, doc is not null && visible.Contains(doc.ResourceId),
                sourceSha, doc?.Sha256, notes);
        }).ToList();
        var catalog = CatalogLocked(state => (state.Entries.Values.Where(e => e.LibraryId == libraryId).ToList(), false));
        var versions = published.ToDictionary(d => d.ResourceId, d => d.VersionId, StringComparer.Ordinal);
        var staleFields = catalog.Sum(e => e.Fields.Count(f => versions.TryGetValue(e.ResourceId, out var v) && f.SourceVersionId != v));
        var staleNotes = catalog.Sum(e => e.Annotations.Count(a => versions.TryGetValue(e.ResourceId, out var v) && a.VersionId != v));
        var restricted = catalog.Count(e => versions.ContainsKey(e.ResourceId) && !visible.Contains(e.ResourceId) && (e.Fields.Count + e.Annotations.Count) > 0);
        var pending = library.Pending is not null;
        var transitional = pending || rows.Any(r => r.Notes.Any(n => n is "SOURCE_CHANGED_SINCE_PUBLICATION" or "NOT_YET_PUBLISHED" or "REMOVED_FROM_SOURCE"))
            || staleFields + staleNotes > 0;
        return new(libraryId, library.Published?.Manifest.Id, pending, transitional ? "Transitional" : "Coherent", rows, staleFields, staleNotes, restricted,
            "Recibido: está en la carpeta de origen. Procesado: forma parte de la publicación. Consultable: este lector puede recuperarlo. "
            + "Con cambios sin publicar o derivados de una versión anterior, la biblioteca se declara en estado transitorio.");
    }
}
