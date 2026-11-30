using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Rag.Core;

// F6-H1: continuidad del piloto.
// OPE-014: un respaldo terminado tiene manifiesto, fecha y revisión; declara qué dependencias externas y qué secretos NO contiene
//          sin exponer sus valores. Incluye el estado completo (modelo canónico, configuraciones de agentes, flujos, tareas y
//          proyecciones que viven en el estado) y las configuraciones declaradas fuera de él (política, perfiles de modelo).
// EVA-008: una restauración se acepta solo tras contrastarla en un destino controlado distinto del original: datos y conteos,
//          configuración, permisos y revocaciones vigentes, consultas de muestra y conservación del original y del respaldo.
public sealed record PilotConfigurationFile(string Role, string OriginalPath, string File, string Sha256, long Bytes);
public sealed record PilotExcludedSecret(string OriginalPath, List<string> Fields);
public sealed record PilotDependency(string Kind, string Detail);
public sealed record PilotBackupState(string Directory, string PackageFile, string PackageSha256, string ManifestSha256, int Files, long Bytes);
public sealed record PilotBackupManifest(string Format, DateTimeOffset CreatedUtc, string Revision, PilotBackupState State,
    List<PilotConfigurationFile> Configuration, List<PilotExcludedSecret> ExcludedSecrets, List<PilotDependency> ExternalDependencies,
    List<string> Limitations);
public sealed record PilotCheck(string Name, string Outcome, string Detail);
public sealed record PilotRestoreReport(string Format, DateTimeOffset StartedUtc, long DurationMs, string Backup, string BackupRevision,
    DateTimeOffset BackupCreatedUtc, string VerificationDirectory, bool Accepted, List<PilotCheck> Checks, List<string> Limitations);

public static class PilotContinuity
{
    public const string ManifestFile = "manifiesto-piloto.json";
    public const string StatePackage = "estado.zip";
    public const string BackupFormat = "rag-pilot-backup/1";
    public const string RestoreFormat = "rag-pilot-restore-check/1";
    public const string Pass = "correcto", Fail = "fallo", Info = "informativo";
    private static readonly Regex SecretName = new("(password|passwd|secret|token|api[-_]?key|apikey|credential|private[-_]?key|connectionstring)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Reference = new("(env|variable|name|ref)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] ConfigRoles = ["politica-acceso", "perfil-embeddings", "perfil-generacion", "configuracion"];

    /// <summary>Campos con aspecto de secreto y valor no vacío. Solo devuelve rutas; nunca valores.</summary>
    public static List<string> SecretFields(JsonNode? node, string path = "$")
    {
        var found = new List<string>();
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    var child = path + "." + key;
                    if (SecretName.IsMatch(key) && !Reference.IsMatch(key) && value is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0) found.Add(child);
                    else found.AddRange(SecretFields(value, child));
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++) found.AddRange(SecretFields(array[i], $"{path}[{i}]"));
                break;
        }
        return found;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Huella del estado vivo (ruta relativa y SHA-256; los archivos de bloqueo no cuentan). Solo lee.</summary>
    public static SortedDictionary<string, string> Fingerprint(string directory)
    {
        var root = Path.GetFullPath(directory);
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            map[Path.GetRelativePath(root, file).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        return map;
    }

    /// <summary>
    /// Crea un respaldo de piloto en una carpeta nueva: estado (paquete verificable existente) y configuraciones declaradas.
    /// Un archivo de configuración con secretos no se copia: se informa qué campos los contienen. Nunca sobrescribe.
    /// </summary>
    public static PilotBackupManifest CreateBackup(string stateDirectory, string outputDirectory, IReadOnlyList<(string Role, string Path)> configuration,
        bool offlineConfirmed, CancellationToken cancellation = default)
    {
        var output = Path.GetFullPath(outputDirectory);
        Wire.Require(!Directory.Exists(output) && !File.Exists(output), "La carpeta del respaldo ya existe; no se sobrescribe.");
        Wire.Require(Directory.Exists(Path.GetDirectoryName(output)), "La carpeta padre del respaldo debe existir.");
        Wire.Require(configuration.All(c => ConfigRoles.Contains(c.Role, StringComparer.Ordinal)), "Rol de configuración desconocido: " + string.Join(", ", ConfigRoles) + ".");
        var stage = output + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            var package = LocalWorkspaceBackup.Create(stateDirectory, Path.Combine(stage, StatePackage), offlineConfirmed, cancellation);
            var configs = new List<PilotConfigurationFile>(); var secrets = new List<PilotExcludedSecret>(); var dependencies = new List<PilotDependency>();
            Directory.CreateDirectory(Path.Combine(stage, "configuracion"));
            var index = 0;
            foreach (var (role, path) in configuration)
            {
                cancellation.ThrowIfCancellationRequested();
                var full = Path.GetFullPath(path);
                Wire.Require(File.Exists(full), "No existe la configuración declarada: " + full);
                var bytes = File.ReadAllBytes(full);
                Wire.Require(bytes.Length <= 1024 * 1024, "La configuración excede 1 MiB: " + full);
                JsonNode? node;
                try { node = JsonNode.Parse(bytes); }
                catch (JsonException) { throw new InvalidOperationException("Solo se respaldan configuraciones JSON: " + full); }
                var fields = SecretFields(node);
                if (fields.Count > 0) { secrets.Add(new(full, fields)); continue; }
                var name = $"{++index:00}-{role}-{Path.GetFileName(full)}";
                File.WriteAllBytes(Path.Combine(stage, "configuracion", name), bytes);
                configs.Add(new(role, full, "configuracion/" + name, Sha(bytes), bytes.Length));
                if (role is "perfil-embeddings" or "perfil-generacion" && node is JsonObject profile)
                    dependencies.Add(new("modelo", $"{profile["model"]?.GetValue<string>() ?? "(sin modelo)"} en {profile["endpoint"]?.GetValue<string>() ?? "(sin endpoint)"}; pesos y servidor fuera del respaldo"));
            }
            var libraries = WorkspaceStore.OpenReadOnly(stateDirectory).Read(s => (s.DocumentLibraries ?? []).Values.Where(l => l is not null).Select(l => (l!.Id, l.Root)).ToList());
            foreach (var (id, root) in libraries) dependencies.Add(new("fuente", $"biblioteca {id}: {root} (los originales no se copian)"));
            dependencies.AddRange(package.ExternalDependencies.Select(d => new PilotDependency("declarada", d)));
            var state = new PilotBackupState(package.StateDirectory, StatePackage, package.PackageSha256, package.ManifestSha256, package.FileCount, package.TotalBytes);
            var limitations = new List<string>(package.Limitations)
            {
                "Las configuraciones con secretos no se copian; hay que reponerlas desde su custodio.",
                "Restaurar el estado no restaura la política ni los perfiles: se reponen a mano desde configuracion/ tras contrastarlos."
            };
            var draft = new PilotBackupManifest(BackupFormat, package.CreatedUtc, "", state, configs, secrets, dependencies, limitations);
            var manifest = draft with { Revision = Sha(Encoding.UTF8.GetBytes(Wire.Encode(draft))) };
            File.WriteAllText(Path.Combine(stage, ManifestFile), Wire.Encode(manifest), new UTF8Encoding(false));
            Directory.Move(stage, output);
            return manifest;
        }
        catch
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    public static PilotBackupManifest ReadManifest(string backupDirectory)
    {
        var manifest = JsonSerializer.Deserialize<PilotBackupManifest>(File.ReadAllBytes(Path.Combine(backupDirectory, ManifestFile)), Wire.Json)
            ?? throw new InvalidDataException("Manifiesto vacío.");
        Wire.Require(manifest.Format == BackupFormat, "Formato de respaldo de piloto desconocido.");
        Wire.Require(manifest.Revision == Sha(Encoding.UTF8.GetBytes(Wire.Encode(manifest with { Revision = "" }))), "La revisión del manifiesto no coincide con su contenido.");
        return manifest;
    }

    private sealed record LibrarySnapshot(string Id, string? PublishedId, int Published, int Accessible, HashSet<string> Revoked, Dictionary<string, string> Paths);

    private static Dictionary<string, LibrarySnapshot> Libraries(string state)
    {
        var workspace = new Workspace(state);
        var ids = WorkspaceStore.OpenReadOnly(state).Read(s => (s.DocumentLibraries ?? []).Keys.ToList());
        var result = new Dictionary<string, LibrarySnapshot>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var admin = workspace.GetDocumentLibraryAdministration(id);
            if (admin is null) continue;
            var revoked = WorkspaceStore.OpenReadOnly(state).Read(s => s.DocumentLibraries![id]!.Revoked.ToHashSet(StringComparer.Ordinal));
            result[id] = new(id, admin.Library.PublishedId, admin.Documents.Count, admin.Documents.Count(d => d.Allowed), revoked,
                admin.Documents.ToDictionary(d => d.Document.ResourceId, d => d.Document.Path, StringComparer.Ordinal));
        }
        return result;
    }

    private static List<string> Search(string state, string library, string query)
    {
        var hits = new Workspace(state).SearchDocumentLibraryLexical(library, new DocumentHybridSearchSpec(query, DocumentHybridMode.Lexical, Match: "any", TopK: 10)).Search?.Hits ?? [];
        return hits.Select(h => h.UnitPath + "#" + h.Segment.Id).ToList();
    }

    /// <summary>
    /// Restaura el respaldo en un destino controlado y lo contrasta con el estado vivo. Solo lee el estado vivo y el respaldo.
    /// Con <paramref name="applyCurrentRevocations"/>, las revocaciones posteriores al respaldo se reaplican en la copia antes de
    /// contrastar; sin ello, una copia que reactivaría documentos revocados no se acepta.
    /// </summary>
    public static PilotRestoreReport VerifyRestore(string backupDirectory, string liveStateDirectory, string verificationDirectory,
        IReadOnlyList<string> queries, bool applyCurrentRevocations, CancellationToken cancellation = default)
    {
        Wire.Require(queries.Count is >= 1 and <= 20 && queries.All(q => q.Trim().Length is >= 2 and <= 200), "Indica 1-20 consultas de muestra (2-200 caracteres).");
        var started = DateTimeOffset.UtcNow; var watch = Stopwatch.StartNew();
        var backup = Path.GetFullPath(backupDirectory); var live = Path.GetFullPath(liveStateDirectory); var target = Path.GetFullPath(verificationDirectory);
        var checks = new List<PilotCheck>();
        void Add(string name, bool ok, string detail) => checks.Add(new(name, ok ? Pass : Fail, detail));
        var manifest = ReadManifest(backup);
        var package = Path.Combine(backup, manifest.State.PackageFile);
        var packageBefore = Sha(File.ReadAllBytes(package));
        var liveBefore = Fingerprint(live);

        var verify = LocalWorkspaceBackup.Verify(package, cancellation);
        Add("paquete", verify.Valid && verify.PackageSha256 == manifest.State.PackageSha256,
            verify.Valid ? $"Paquete íntegro: {verify.FileCount} archivos, {verify.TotalBytes} bytes, creado {manifest.CreatedUtc:O}." : "El paquete no superó su verificación.");
        foreach (var c in manifest.Configuration)
        {
            var copy = Path.Combine(backup, c.File);
            Add("configuracion:" + c.Role, File.Exists(copy) && Sha(File.ReadAllBytes(copy)) == c.Sha256, $"Copia de {Path.GetFileName(c.OriginalPath)} íntegra.");
            if (File.Exists(c.OriginalPath) && Sha(File.ReadAllBytes(c.OriginalPath)) != c.Sha256)
                checks.Add(new("deriva:" + c.Role, Info, $"La configuración vigente de {Path.GetFileName(c.OriginalPath)} cambió desde el respaldo; se mantiene la vigente salvo que se reponga a mano."));
        }
        foreach (var s in manifest.ExcludedSecrets)
            checks.Add(new("secretos", Info, $"{Path.GetFileName(s.OriginalPath)} no está en el respaldo: {s.Fields.Count} campos con secretos ({string.Join(", ", s.Fields)}). Repónla desde su custodio."));
        if (checks.Any(c => c.Outcome == Fail)) return Finish();

        var restored = LocalWorkspaceBackup.RestoreForVerification(package, target, cancellation);
        Add("datos", restored.RestoredFileCount == manifest.State.Files && restored.RestoredBytes == manifest.State.Bytes,
            $"Restaurados {restored.RestoredFileCount} archivos y {restored.RestoredBytes} bytes, comprobados contra el manifiesto.");

        var liveLibraries = Libraries(live); var copyLibraries = Libraries(target);
        foreach (var (id, current) in liveLibraries)
        {
            if (!copyLibraries.TryGetValue(id, out var copy)) { checks.Add(new("biblioteca:" + id, Info, "La biblioteca no existía en el respaldo.")); continue; }
            checks.Add(new("conteos:" + id, Info,
                $"Respaldo: {copy.Published} documentos publicados, {copy.Accessible} accesibles. Vigente: {current.Published} y {current.Accessible}."
                + (copy.PublishedId == current.PublishedId ? " Misma publicación." : " La publicación cambió desde el respaldo.")));
            var reactivated = current.Revoked.Where(r => !copy.Revoked.Contains(r)).Order(StringComparer.Ordinal).ToList();
            if (reactivated.Count > 0 && applyCurrentRevocations)
            {
                var workspace = new Workspace(target);
                foreach (var resource in reactivated)
                    if (copy.Paths.TryGetValue(resource, out var path)) workspace.SetDocumentLibraryAccess(id, path, allowed: false);
                copy = Libraries(target)[id];
                reactivated = current.Revoked.Where(r => !copy.Revoked.Contains(r) && copy.Paths.ContainsKey(r)).ToList();
                checks.Add(new("revocaciones-reaplicadas:" + id, Info, "Se reaplicaron en la copia las revocaciones posteriores al respaldo."));
            }
            reactivated = reactivated.Where(copy.Paths.ContainsKey).ToList();
            Add("revocaciones:" + id, reactivated.Count == 0, reactivated.Count == 0
                ? $"La copia respeta las {current.Revoked.Count} revocaciones vigentes."
                : $"La copia reactivaría {reactivated.Count} documentos revocados después del respaldo. Reaplica las revocaciones vigentes antes de aceptar.");
            foreach (var query in queries)
            {
                cancellation.ThrowIfCancellationRequested();
                var fromCopy = Search(target, id, query.Trim());
                var revokedPaths = current.Revoked.Where(current.Paths.ContainsKey).Select(r => current.Paths[r]).ToHashSet(StringComparer.Ordinal);
                var leaked = fromCopy.Where(h => revokedPaths.Contains(h[..h.LastIndexOf('#')])).ToList();
                Add($"consulta:{id}:{query.Trim()}", leaked.Count == 0, leaked.Count > 0 ? $"La consulta devuelve {leaked.Count} pasajes de documentos revocados hoy."
                    : copy.PublishedId == current.PublishedId && Search(live, id, query.Trim()).SequenceEqual(fromCopy)
                        ? $"{fromCopy.Count} pasajes, idénticos a los del estado vigente."
                        : $"{fromCopy.Count} pasajes; ninguno de documentos revocados (la publicación difiere de la vigente, así que el orden puede variar).");
            }
        }
        return Finish();

        PilotRestoreReport Finish()
        {
            var liveAfter = Fingerprint(live);
            Add("original", liveAfter.SequenceEqual(liveBefore), "El estado vivo no cambió durante el contraste.");
            Add("punto-de-retorno", File.Exists(package) && Sha(File.ReadAllBytes(package)) == packageBefore, "El respaldo se conserva sin cambios.");
            var report = new PilotRestoreReport(RestoreFormat, started, watch.ElapsedMilliseconds, backup, manifest.Revision, manifest.CreatedUtc, target,
                checks.All(c => c.Outcome != Fail), checks,
                [
                    "La duración mide restaurar y contrastar en este equipo; no es el RTO del servicio con usuarios ni incluye reponer modelos o configuraciones.",
                    "La copia de verificación no sustituye al original: ponerla en servicio es una decisión aparte."
                ]);
            File.WriteAllText(Path.Combine(backup, $"restauracion-{started:yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..6]}.json"), Wire.Encode(report), new UTF8Encoding(false));
            return report;
        }
    }

    /// <summary>Respaldos de piloto y contrastes encontrados en una carpeta (para medir RPO y la duración de restauración).</summary>
    public static (List<PilotBackupManifest> Backups, List<PilotRestoreReport> Restores) Scan(string directory)
    {
        var backups = new List<PilotBackupManifest>(); var restores = new List<PilotRestoreReport>();
        if (!Directory.Exists(directory)) return (backups, restores);
        foreach (var folder in Directory.EnumerateDirectories(directory))
        {
            if (!File.Exists(Path.Combine(folder, ManifestFile))) continue;
            try { backups.Add(ReadManifest(folder)); } catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException) { continue; }
            foreach (var file in Directory.EnumerateFiles(folder, "restauracion-*.json"))
                try { if (JsonSerializer.Deserialize<PilotRestoreReport>(File.ReadAllBytes(file), Wire.Json) is { Format: RestoreFormat } r) restores.Add(r); }
                catch (JsonException) { }
        }
        return (backups.OrderByDescending(b => b.CreatedUtc).ToList(), restores.OrderByDescending(r => r.StartedUtc).ToList());
    }
}
