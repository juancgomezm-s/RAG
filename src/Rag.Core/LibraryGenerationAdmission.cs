using System.Data;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

// Participating Windows/local-filesystem clients only. No retirement or cleanup operation.
internal static class LibraryGenerationAdmission
{
    private sealed record Binding(string Version, string Library, string Generation);
    internal sealed record Closure(string Operation, string BindingSha256);
    private static readonly AsyncLocal<(string Path, string Seal)?> Maintenance = new();
    private static readonly AsyncLocal<Action?> BeforeTenure = new();
    internal static IDisposable ObserveAdmission(Action observation)
    { var previous = BeforeTenure.Value; BeforeTenure.Value = observation; return new Observation(() => BeforeTenure.Value = previous); }
    private sealed class Observation(Action restore) : IDisposable { public void Dispose() => restore(); }
    internal static bool IsGenerationPath(string path) => Location(path) is not null;
    private static (string State, string Library, string Generation, string Control)? Location(string path)
    {
        path = Paths.Full(path); var generation = Path.GetFileNameWithoutExtension(path); var folder = Path.GetDirectoryName(path)!;
        if (!path.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(generation, "N", out _)
            || !folder.EndsWith(".generations", StringComparison.OrdinalIgnoreCase)) return null;
        var library = Path.GetFileName(folder)[..^12]; var index = Path.GetDirectoryName(folder)!;
        if (!Workspace.ValidLibraryId(library) || !string.Equals(Path.GetFileName(index), "index", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(Path.GetDirectoryName(index)), "document-library", StringComparison.OrdinalIgnoreCase)) return null;
        var state = Path.GetDirectoryName(Path.GetDirectoryName(index)!)!;
        return (state, library, generation, Path.Combine(state, "document-library", "generation-admission", library, generation));
    }
    private static string BindingFile(string control) => Path.Combine(control, "binding.json");
    private static void Regular(string file)
    { Paths.NoLinks(file); Wire.Require((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0, "La coordinación requiere archivos regulares, sin enlaces."); }
    internal static bool SupportsRoot(string path)
    {
        path = Paths.Full(path);
        if (!OperatingSystem.IsWindows() || path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return false;
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } synced && Path.IsPathFullyQualified(synced) && Paths.Within(path, synced)) return false;
        return true;
    }
    private static void RequireLocal(string path) => Wire.Require(SupportsRoot(path), "Admisión sólo en Windows y unidad local fija, fuera de raíces de sincronización conocidas; no se acredita coordinación de red.");
    private static FileStream Lock(string control, string name, bool shared)
    {
        RequireLocal(control); var file = Path.Combine(control, name); Paths.NoLinks(file);
        Regular(file);
        return new(file, FileMode.Open, FileAccess.Read, shared ? FileShare.Read : FileShare.None);
    }
    private static string Validate(string path, string? seal = null)
    {
        RequireLocal(path);
        var location = Location(path) ?? throw new InvalidOperationException("Ruta no cubierta por admisión de generación.");
        Regular(path); Paths.NoLinks(location.Control); var file = BindingFile(location.Control); Regular(file);
        Wire.Require(new FileInfo(file).Length <= 4096, "Identidad de coordinación inválida.");
        var text = File.ReadAllText(file); var b = Wire.Decode<Binding>(text); var hash = Wire.Hash(text);
        Wire.Require(b.Version == "library-generation-admission/1" && b.Library == location.Library && b.Generation == location.Generation
            && (seal is null || hash == seal), "Identidad de coordinación incompatible.");
        return hash;
    }
    internal static string Prepare(string path)
    {
        RequireLocal(path); var l = Location(path) ?? throw new InvalidOperationException("Ruta no cubierta."); Paths.NoLinks(l.Control);
        Wire.Require(!Directory.Exists(l.Control), "Ya existe coordinación para este candidato."); Directory.CreateDirectory(l.Control);
        foreach (var name in new[] { "admit.lock", "readers.lock" }) { using var f = new FileStream(Path.Combine(l.Control, name), FileMode.CreateNew, FileAccess.Write, FileShare.None); f.Flush(true); }
        var text = Wire.Encode(new Binding("library-generation-admission/1", l.Library, l.Generation));
        using (var file = new FileStream(BindingFile(l.Control), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(System.Text.Encoding.UTF8.GetBytes(text)); file.Flush(true); }
        return Validate(path, Wire.Hash(text));
    }
    internal static IDisposable UseMaintenance(string path, string? seal)
    {
        if (seal is null) return new Scope(null, false);
        path = Paths.Full(path); _ = Validate(path, seal); var prior = Maintenance.Value; Maintenance.Value = (path, seal); return new Scope(prior, true);
    }
    private sealed class Scope((string Path, string Seal)? prior, bool restore) : IDisposable
    { public void Dispose() { if (restore) Maintenance.Value = prior; } }
    internal static void RequireBinding(string path, string seal) => _ = Validate(path, seal);
    private static string? KnownSeal(DocumentLibraryState l, string generation)
    {
        var entries = (l.IndexGenerationJournal ?? []).Concat(l.IndexCompaction is { } r ? [r] : []);
        foreach (var receipt in entries)
        {
            if (receipt.Generation == generation && receipt.AdmissionSha256 is { } own) return own;
            if (receipt.PreviousGeneration == generation && receipt.PreviousAdmissionSha256 is { } previous) return previous;
        }
        return null;
    }
    private static string RequireKnown(string path, bool selected)
    {
        var l = Location(path)!.Value; var state = WorkspaceStore.OpenReadOnly(l.State).ReadAdmissionSnapshot();
        Wire.Require(state.DocumentLibraries?.TryGetValue(l.Library, out _) == true, "Biblioteca de coordinación ausente."); var library = state.DocumentLibraries![l.Library];
        Wire.Require(!selected || library.Storage == Workspace.LibraryAdmittedGenerationStorage && library.IndexGeneration == l.Generation,
            "Selección de generación obsoleta o cliente no coordinado; no se redirige a otra versión.");
        return KnownSeal(library, l.Generation) ?? throw new InvalidOperationException("Generación sin recibo de coordinación conocido.");
    }
    private static Closure? Closed(string control, string seal)
    {
        var file = Path.Combine(control, "closed.json");
        try { Regular(file); } catch (FileNotFoundException) { return null; }
        Wire.Require(new FileInfo(file).Length <= 4096, "Cierre de admisión inválido."); var value = Wire.Decode<Closure>(File.ReadAllText(file));
        Wire.Require(Guid.TryParseExact(value.Operation, "N", out _) && value.BindingSha256 == seal, "Cierre de admisión incompatible."); return value;
    }
    internal static IDisposable? Enter(string path, string? pinnedSeal)
    {
        var location = Location(path); if (location is null) return null;
        var l = location.Value; var binding = BindingFile(l.Control);
        if (pinnedSeal is null && !File.Exists(binding))
        {
            Wire.Require(Maintenance.Value is not { } pending || !string.Equals(pending.Path, Paths.Full(path), StringComparison.OrdinalIgnoreCase), "Falta la identidad del mantenimiento coordinado; no se omite admisión.");
            var state = WorkspaceStore.OpenReadOnly(l.State).ReadAdmissionSnapshot();
            Wire.Require(state.DocumentLibraries?.GetValueOrDefault(l.Library) is not { } library || KnownSeal(library, l.Generation) is null,
                "Falta la identidad de una generación coordinada; no se omite la admisión.");
            return null; // Legacy/uncovered: never eligible for this barrier.
        }
        using var gate = Lock(l.Control, "admit.lock", false);
        var privileged = Maintenance.Value is { } context && string.Equals(context.Path, Paths.Full(path), StringComparison.OrdinalIgnoreCase);
        var expected = privileged ? Maintenance.Value!.Value.Seal : RequireKnown(path, true);
        var seal = Validate(path, expected); Wire.Require(pinnedSeal is null || seal == pinnedSeal, "Identidad de generación desplazada.");
        Wire.Require(Closed(l.Control, seal) is null, "Admisión de esta generación cerrada; se conserva el lector anterior.");
        BeforeTenure.Value?.Invoke(); // Scoped engineering barrier; no host option or remote input.
        return Lock(l.Control, "readers.lock", true); // Acquired before releasing gate: no selection/admission gap.
    }
    internal static string? PinIfPresent(string path)
    { var l = Location(path); return l is not null && File.Exists(BindingFile(l.Value.Control)) ? Validate(path) : null; }
    internal static Closure CloseAdmission(string path)
    {
        var l = Location(path) ?? throw new InvalidOperationException("Generación no coordinada."); using var gate = Lock(l.Control, "admit.lock", false);
        var seal = Validate(path, RequireKnown(path, false)); var existing = Closed(l.Control, seal); if (existing is not null) return existing;
        var value = new Closure(Guid.NewGuid().ToString("N"), seal); var file = Path.Combine(l.Control, "closed.json");
        // CreateNew + flush. A torn marker fails closed, never implies open admission.
        using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { f.Write(System.Text.Encoding.UTF8.GetBytes(Wire.Encode(value))); f.Flush(true); }
        return value;
    }
    internal static IDisposable TryDrain(string path, string operation)
    {
        var l = Location(path) ?? throw new InvalidOperationException("Generación no coordinada."); using var gate = Lock(l.Control, "admit.lock", false);
        var seal = Validate(path, RequireKnown(path, false)); Wire.Require(Closed(l.Control, seal)?.Operation == operation, "Cierre desplazado.");
        return Lock(l.Control, "readers.lock", false); // Fails immediately with any participating connection/reader.
    }
    internal static void Reopen(string path, string operation)
    {
        var l = Location(path) ?? throw new InvalidOperationException("Generación no coordinada."); using var gate = Lock(l.Control, "admit.lock", false);
        var seal = Validate(path, RequireKnown(path, false)); Wire.Require(Closed(l.Control, seal)?.Operation == operation, "Cierre desplazado.");
        using var drained = Lock(l.Control, "readers.lock", false); File.Delete(Path.Combine(l.Control, "closed.json")); // Only control marker, never an index file.
    }

    internal static FileStream HoldInspectionFile(string path)
    {
        RequireLocal(path); Regular(path);
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Wire.Require(held.Length <= 32L * 1024 * 1024, "Inspección fuera de presupuesto.");
            foreach (var suffix in new[] { "-wal", "-journal" })
                if (File.Exists(path + suffix)) { Regular(path + suffix); Wire.Require(new FileInfo(path + suffix).Length == 0, "Archivo con journal/WAL pendiente; conservar sin inspeccionar."); }
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    internal sealed class Connection(string path, string connectionString, string? pinnedSeal, string? inspectionUri = null) : SqliteConnection(connectionString)
    {
        private IDisposable? _tenure;
        private IDisposable? _inspectionFile;
        private void Release() { _tenure?.Dispose(); _tenure = null; _inspectionFile?.Dispose(); _inspectionFile = null; }
        public override void Open()
        {
            Wire.Require(State == ConnectionState.Closed, "La conexión ya está abierta.");
            var settings = new SqliteConnectionStringBuilder(ConnectionString);
            Wire.Require((inspectionUri is null ? string.Equals(Paths.Full(settings.DataSource), Paths.Full(path), StringComparison.OrdinalIgnoreCase)
                    : inspectionUri == new Uri(Paths.Full(path)).AbsoluteUri + "?immutable=1" && settings.DataSource == inspectionUri && settings.Mode == SqliteOpenMode.ReadOnly && !settings.Pooling)
                && (!IsGenerationPath(path) || !settings.Pooling && settings.Mode != SqliteOpenMode.ReadWriteCreate), "No se cambia el destino, creación ni pooling de una conexión coordinada.");
            try { if (inspectionUri is not null) _inspectionFile = HoldInspectionFile(path); _tenure = Enter(path, pinnedSeal); base.Open(); } catch { Release(); throw; }
        }
        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
            try { Open(); return Task.CompletedTask; } catch (Exception e) { return Task.FromException(e); }
        }
        public override void Close()
        { try { base.Close(); } finally { if (State == ConnectionState.Closed) Release(); } }
        protected override void Dispose(bool disposing)
        { try { base.Dispose(disposing); } finally { if (State == ConnectionState.Closed) Release(); } }
    }
}
