namespace Rag.Core;

public sealed record LibraryRetentionVersion(string Version, string? Resource, string Path, int Segments,
    DateTimeOffset? LastPublicationCreated, bool? OutsidePolicy, string Decision, List<string> Reasons);
public sealed record LibraryRetentionPreview(string Library, string Storage, int KeepHistoricalVersions,
    long StateRevision, string? Publication, string? Pending, string PreviewId, long? TotalVersions,
    bool InventoryComplete, string RecoveryPoint, List<LibraryRetentionVersion> Versions,
    List<string> Protections, List<string> Warnings)
{
    public string Version => "library-retention-preview/1";
    public bool CanApply => false;
    public int WouldRemove => 0;
    public long ReclaimableBytes => 0;
}

public sealed partial class Workspace
{
    internal const int RetentionPreviewMaximumVersions = 200;

    /// <summary>Advisory metadata snapshot only. No deletion, permission change or persistent policy.</summary>
    public LibraryRetentionPreview PreviewDocumentLibraryRetention(string id, int keepHistoricalVersions = 1,
        CancellationToken cancellation = default)
    {
        Wire.Require(ValidLibraryId(id) && keepHistoricalVersions is >= 1 and <= 20,
            "Elige una biblioteca y entre 1 y 20 versiones históricas por recurso.");
        cancellation.ThrowIfCancellationRequested();
        using var sync = OpenLibraryLock("sync", sharedRead: true, cancellation: cancellation);
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: cancellation);
        var selection = _store.Read(s => (Library: RequireLibrary(s, id), s.Revision));
        var library = selection.Library;
        var warnings = new List<string>();
        var protections = new List<string>
        {
            "Publicación activa y permisos: se conservan todas sus versiones, incluso las retiradas de lectura.",
            "Toda versión vinculada a una publicación histórica se conserva; sus citas siguen sujetas a acceso vigente.",
            "Manifiesto pendiente y diario recuperable: no se retiran versiones ni checkpoints.",
            "Originales, figuras, recorridos, citas y comprobantes históricos se conservan sin eliminar archivos.",
            "Respaldos y dependencias de reversión se conservan. No se buscan respaldos externos ni se deduce que no existan."
        };
        RetentionIndexInventory? inventory = null;
        if (IsIndexedLibrary(library))
        {
            try
            {
                using var index = LibraryIndexStore.OpenReadOnly(LibraryIndexPath(library), pooling: false);
                inventory = index.RetentionInventory(RetentionPreviewMaximumVersions, cancellation);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException or FormatException)
            { warnings.Add("No se pudo verificar el inventario SQLite. Se conserva todo; revisa el índice local."); }
        }
        else warnings.Add("Esta vista previa sólo clasifica metadatos SQLite. El formato actual se conserva íntegro.");

        var recovery = "Unregistered";
        if (library.IndexMigration is { } receipt)
        {
            try
            {
                // Current registered point only. Do not scan other libraries, arbitrary paths or archives.
                var backup = ReadMigrationBackup(receipt);
                Wire.Require(backup.Library.Id == id, "Punto de recuperación de otra biblioteca.");
                VerifyRetainedMigrationDependencies(backup, cancellation);
                recovery = "VerifiedRetained";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.Text.Json.JsonException or ArgumentException or KeyNotFoundException)
            {
                recovery = "UnverifiedRetained";
                warnings.Add("No se pudo verificar el punto de migración o sus dependencias. Se conservan y requieren revisión local.");
            }
        }
        var complete = inventory is not null && inventory.Total == inventory.Versions.Count;
        if (inventory is not null && !complete)
            warnings.Add("Inventario parcial: se muestran hasta 200 versiones. Las demás se conservan sin clasificar.");
        var active = ManifestVersions(library.Published?.Manifest).ToHashSet(StringComparer.Ordinal);
        var pending = (library.Pending?.Documents ?? []).Select(x => x.VersionId).Concat(ManifestVersions(library.Pending)).ToHashSet(StringComparer.Ordinal);
        // SQLite resource_id is the extraction resource, not the stable library resource.
        // Bind identity only through validated manifests, never by same path or similar text.
        var identities = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Bind(LibrarySync? manifest)
        {
            foreach (var (version, resource) in (manifest?.Documents ?? []).Select(x => (x.VersionId, x.ResourceId))
                .Concat((manifest?.Completed ?? []).SelectMany(x => CheckpointVersions(x).Select(version => (version, x.Document.ResourceId)))))
            {
                if (!identities.TryGetValue(version, out var resources)) identities[version] = resources = [];
                resources.Add(resource);
            }
        }
        Bind(library.Published?.Manifest); Bind(library.Pending);
        long proofBytes = 0;
        if (inventory?.Publications.Count > 32) warnings.Add("Historial acotado a 32 comprobantes; las referencias restantes se conservan sin clasificar.");
        foreach (var publication in (inventory?.Publications ?? []).Take(32))
        {
            if (publication == library.Published?.Manifest.Id) continue;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var file = LibraryPublicationProofPath(publication); Paths.NoLinks(file);
                var size = new FileInfo(file).Length;
                proofBytes = checked(proofBytes + size);
                Wire.Require(size is > 0 and <= 512 * 1024 && proofBytes <= 2 * 1024 * 1024, "Historial fuera del presupuesto de vista previa.");
                var proof = ReadLibraryPublicationProof(publication);
                Wire.Require(proof is not null && proof.LibraryId == id, "Comprobante de otra biblioteca."); Bind(proof.Manifest);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { warnings.Add("No se pudo clasificar un comprobante histórico. Conservar sus versiones y dependencias; requiere revisión local."); }
        }
        string? Identity(string version) => identities.TryGetValue(version, out var resources) && resources.Count == 1 ? resources.Single() : null;
        var versions = new List<LibraryRetentionVersion>();
        foreach (var row in inventory?.Versions ?? [])
        {
            cancellation.ThrowIfCancellationRequested();
            var reasons = new List<string>();
            if (active.Contains(row.Version)) reasons.Add("Publicación activa.");
            if (pending.Contains(row.Version)) reasons.Add("Manifiesto pendiente.");
            if (row.PublicationReferences > 0) reasons.Add("Referencia de publicación histórica o actual; proteger citas y sus dependencias.");
            if (library.ProductPublish is { State: not "Done" }) reasons.Add("Existe un trabajo no completado; conservar su recuperación.");
            if (library.IndexMigration is not null) reasons.Add("Conservar dependencias del punto de migración/reversión.");
            bool? outside = null;
            var identity = Identity(row.Version);
            if (identity is null) reasons.Add("Identidad de biblioteca no acreditada por un manifiesto; conservar sin agrupar por nombre.");
            if (complete && active.Contains(row.Version)) outside = false;
            else if (complete && identity is not null && row.LastPublicationCreated is { } last)
            {
                // Recorded publication creation instants, not reuse/access history. The active cut has priority.
                var activeSlots = inventory!.Versions.Count(x => Identity(x.Version) == identity && active.Contains(x.Version));
                var newer = inventory.Versions.Where(x => Identity(x.Version) == identity
                        && !active.Contains(x.Version) && x.LastPublicationCreated > last)
                    .Select(x => x.LastPublicationCreated).Distinct().Count();
                outside = newer >= Math.Max(0, keepHistoricalVersions - activeSlots);
            }
            if (outside is not null)
            {
                reasons.Add(outside.Value ? "Fuera del objetivo de últimas publicaciones, pero protegida por sus referencias."
                    : "Dentro del objetivo de últimas publicaciones; empates se conservan juntos.");
            }
            if (row.PublicationReferences == 0)
                reasons.Add("Sin publicación registrada: fecha, reutilización y referencias no clasificadas. Conservar.");
            versions.Add(new(row.Version, identity, row.Path, row.Segments, row.LastPublicationCreated, outside, "Keep", reasons));
        }
        warnings.Add("Simulación, sin aplicación: falta acreditar eliminación transaccional recuperable y referencias externas. No se liberará espacio.");
        warnings.Add("No es una política guardada: publicar conserva la historia SQLite y las referencias no clasificadas; no autoriza poda general.");
        var after = _store.Read(s => s.Revision);
        if (after != selection.Revision) { complete = false; warnings.Add("El estado cambió durante la revisión. Actualiza la vista previa; no se modificó la biblioteca."); }
        var key = Wire.Id("library-retention-preview/1", id, selection.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            keepHistoricalVersions.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(versions),
            inventory?.Total.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown", recovery, complete.ToString());
        return new(id, library.Storage ?? "legacy", keepHistoricalVersions, selection.Revision,
            library.Published?.Manifest.Id, library.Pending?.Id, key, inventory?.Total, complete, recovery, versions, protections, warnings);
    }
}
