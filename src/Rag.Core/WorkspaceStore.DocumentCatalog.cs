namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    /// <summary>Opt-in, offline-compatible publication boundary. The original envelope is retained on disk;
    /// until its atomic replacement, no reader uses the new catalog. Retrying after cancellation is safe.</summary>
    public DocumentCatalogMigration MigrateDocumentCatalog(CancellationToken cancellation = default)
    {
        Wire.Require(!_readOnly && Directory.Exists(DirectoryPath) && File.Exists(StatePath), "Se requiere un espacio existente con escritura.");
        Paths.NoLinks(DirectoryPath); Paths.NoLinks(StatePath);
        var lockPath = Path.Combine(DirectoryPath, ".workspace.lock");
        Wire.Require(!File.Exists(lockPath) || !File.GetAttributes(lockPath).HasFlag(FileAttributes.ReparsePoint), "El bloqueo no puede ser enlace.");
        using var held = Acquire(lockPath, false);
        var state = Load();
        Wire.Require(!File.Exists(Path.Combine(DirectoryPath, "portable-code-bindings.json")), "No se migra un espacio recuperado de solo lectura.");
        if (state.DocumentCatalog is { } existing)
            return new(false, existing.Revision, state.DocumentLibraries!.Count, existing.Rows);
        Wire.Require(state.DocumentLibraries is { Count: > 0 }, "No hay bibliotecas que migrar.");
        // Preserve the byte-exact previous envelope before changing its reference. No automatic rollback after new writes.
        cancellation.ThrowIfCancellationRequested();
        var backup = Path.Combine(DirectoryPath, $"workspace.catalog-before-{state.Revision}.bak"); Paths.NoLinks(backup);
        Wire.Require(!File.Exists(backup) || !File.GetAttributes(backup).HasFlag(FileAttributes.ReparsePoint), "El respaldo no puede ser enlace.");
        if (!File.Exists(backup))
        {
            var temporary = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var source = File.OpenRead(StatePath))
                using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { source.CopyTo(target); target.Flush(flushToDisk: true); }
                File.Move(temporary,backup);
            }
            finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        using (var source = File.OpenRead(StatePath))
        using (var saved = File.OpenRead(backup))
            Wire.Require(System.Security.Cryptography.SHA256.HashData(source).SequenceEqual(System.Security.Cryptography.SHA256.HashData(saved)), "El respaldo previo no coincide con la revisión actual.");
        var count = state.DocumentLibraries.Count;
        state.DocumentCatalog = new(Guid.NewGuid().ToString("N"), 0, new string('0',64), 0);
        state.Revision = checked(state.Revision + 1);
        var created = Path.Combine(DirectoryPath,DocumentCatalogStore.RelativePath(state.DocumentCatalog));
        try { Save(state, cancellation, createCatalog: true); }
        catch
        {
            // If publication failed, the original envelope is still authoritative. Do not delete a catalog
            // if the replacement completed but the marker write failed.
            if (Load(hydrateCatalog:false).DocumentCatalog?.Id != state.DocumentCatalog.Id && File.Exists(created)) File.Delete(created);
            throw;
        }
        return new(true, state.Revision, count, state.DocumentCatalog.Rows);
    }

    internal T ReadDocumentCatalogPage<T>(
        Func<WorkspaceState, T> legacy, Func<string,DocumentCatalogReference,T> page)
    {
        Paths.NoLinks(DirectoryPath);
        var lockPath = Path.Combine(DirectoryPath, ".workspace.lock");
        Wire.Require(!File.Exists(lockPath) || !File.GetAttributes(lockPath).HasFlag(FileAttributes.ReparsePoint), "El bloqueo no puede ser enlace.");
        using var held = Acquire(lockPath, _readOnly);
        var state = Load(hydrateCatalog: false);
        if (state.DocumentCatalog is not { } reference) return legacy(state);
        return page(DirectoryPath, reference);
    }
}
