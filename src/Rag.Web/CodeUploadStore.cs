using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

internal sealed record CodeUploadFile(string Path, byte[] Bytes);

/// <summary>Immutable, local-only storage for explicitly selected source snapshots.</summary>
internal sealed partial class CodeUploadStore
{
    private const int MaxFiles = 64;
    private const int MaxFileBytes = 256 * 1024;
    private const int MaxBatchBytes = 4 * 1024 * 1024;
    private const long MaxCatalogBytes = 8 * 1024 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".p", ".w", ".i", ".cls", ".df", ".pf", ".cs", ".fs", ".vb", ".js", ".jsx", ".ts", ".tsx",
        ".py", ".java", ".kt", ".go", ".rs", ".c", ".h", ".cpp", ".hpp", ".sql", ".json", ".yaml", ".yml",
        ".xml", ".md", ".txt"
    };

    private sealed record FileRow(string Path, long Bytes, string Sha256);
    private sealed record RevisionRow(string Id, Guid Batch, string PreviewId, string RequestSha256,
        string? Parent, DateTimeOffset AtUtc, string Title, string PayloadPath, List<FileRow> Files,
        string SnapshotId)
    {
        // Absent only on uploads committed before maintenance revisions were introduced.
        public int? ConfigurationRevision { get; init; }
    }
    private sealed record ConfigurationRow(int Number, DateTimeOffset AtUtc, CodeUploadMaintenanceAction Action,
        string Reason, Guid OperationId, string RequestSha256, string PreviewId, string Title, bool Active)
    {
        // Absent from legacy lifecycle rows; only ConfigureProfile rows carry a profile.
        public AnalysisProfile? Profile { get; init; }
    }
    private sealed record SourceRow(string Id, string Title, List<RevisionRow> Revisions)
    {
        // Missing fields in format-1 catalogs are the pre-maintenance baseline: active at version zero.
        public bool Active { get; init; } = true;
        public int ConfigurationRevision { get; init; }
        public Guid? LastOperationId { get; init; }
        public List<ConfigurationRow> Configurations { get; init; } = [];
    }
    private sealed class Catalog
    {
        public int FormatVersion { get; set; } = 1;
        public Dictionary<string, SourceRow> Sources { get; set; } = new(StringComparer.Ordinal);
    }
    private sealed record Envelope(int FormatVersion, string Sha256, string Payload);
    private sealed record DiffRow(string path, string kind);
    private sealed record Prepared(string RequestSha256, string PreviewId, List<FileRow> Files,
        string? ExpectedRevision, string RevisionId);

    private readonly string _state;
    private readonly string? _root;
    private readonly string _catalogDirectory;
    private readonly string _catalogPath;
    private readonly object _processLock = new();

    public CodeUploadStore(string state, string? root)
    {
        _state = Paths.Full(state);
        _catalogDirectory = Path.Combine(_state, "code-upload-store");
        _catalogPath = Path.Combine(_catalogDirectory, "catalog.json");
        if (root is null) return;

        Wire.Require(Path.IsPathFullyQualified(root) && !root.StartsWith(@"\\", StringComparison.Ordinal),
            "Configura una carpeta local absoluta para las cargas de código.");
        _root = Paths.Full(root);
        var volume = Path.GetPathRoot(_root)!;
        Wire.Require(_root != volume && new DriveInfo(volume).DriveType != DriveType.Network,
            "La carpeta de cargas debe estar en una unidad local concreta.");
        Paths.Separate(_root, _state);
        Paths.NoLinks(_root);
        Paths.NoLinks(_state);
    }

    public object List()
    {
        var scope = _root is null ? null : Path.GetDirectoryName(_root);
        if (_root is null || !File.Exists(_catalogPath))
            return new { configured = _root is not null, scope, sources = Array.Empty<object>() };
        return Read(catalog => new
        {
            configured = true,
            scope,
            sources = catalog.Sources.Values.OrderBy(x => x.Id, StringComparer.Ordinal).Select(source =>
            {
                var latest = source.Revisions.LastOrDefault();
                var profile = CurrentProfile(source);
                return new { source.Id, source.Title, source.Active, configurationRevision = source.ConfigurationRevision,
                    lastOperationId = source.LastOperationId, profileConfigured = IsProfileExplicit(source),
                    profile, profileId = profile.Fingerprint, unknowns = profile.Unknowns(), latest = latest?.Id,
                    revisions = source.Revisions.Select(revision =>
                    {
                        var uploadProfile = ProfileAtConfiguration(source, revision.ConfigurationRevision);
                        return new { revision.Id, revision.AtUtc, revision.Title,
                            revision.ConfigurationRevision, files = revision.Files.Count, revision.SnapshotId,
                            profileAtUpload = uploadProfile, profileIdAtUpload = uploadProfile.Fingerprint,
                            unknownsAtUpload = uploadProfile.Unknowns(),
                            profileMatchesConfiguredAtUpload = uploadProfile.Fingerprint == profile.Fingerprint };
                    }).ToList() };
            }).ToList()
        });
    }

    public object History(string id)
    {
        ValidateId(id);
        if (_root is null || !File.Exists(_catalogPath)) throw new InvalidOperationException("Fuente de código desconocida.");
        return Read<object>(catalog =>
        {
            var source = catalog.Sources.GetValueOrDefault(id);
            Wire.Require(source is not null, "Fuente de código desconocida.");
            var configuredProfile = CurrentProfile(source!);
            return new { id = source!.Id, title = source.Title, source.Active,
                configurationRevision = source.ConfigurationRevision, lastOperationId = source.LastOperationId,
                profileConfigured = IsProfileExplicit(source), profile = configuredProfile,
                profileId = configuredProfile.Fingerprint, unknowns = configuredProfile.Unknowns(),
                configurations = source.Configurations.AsEnumerable().Reverse().Select(row => new
                {
                    row.Number, row.AtUtc, row.Action, row.Reason, row.OperationId, row.RequestSha256, row.PreviewId,
                    row.Title, row.Active, profile = row.Profile,
                    profileId = row.Profile?.Fingerprint, unknowns = row.Profile?.Unknowns()
                }).ToList(),
                revisions = source.Revisions.Select(revision =>
                {
                    var uploadProfile = ProfileAtConfiguration(source!, revision.ConfigurationRevision);
                    return new { id = revision.Id, atUtc = revision.AtUtc,
                    title = revision.Title, configurationRevision = revision.ConfigurationRevision,
                    parent = revision.Parent, snapshotId = revision.SnapshotId,
                    profileAtUpload = uploadProfile, profileIdAtUpload = uploadProfile.Fingerprint,
                    unknownsAtUpload = uploadProfile.Unknowns(),
                    profileMatchesConfiguredAtUpload = uploadProfile.Fingerprint == configuredProfile.Fingerprint,
                    files = revision.Files.Select(file => new { file.Path, file.Bytes, file.Sha256 }).ToList() };
                }).ToList() };
        });
    }

    /// <summary>Compares two verified immutable revisions of one uploaded source without changing its history.</summary>
    public object Compare(string id, string before, string after, CancellationToken token)
    {
        RequireConfigured(); ValidateId(id); ValidateRevisionId(before); ValidateRevisionId(after);
        Wire.Require(!string.Equals(before, after, StringComparison.Ordinal),
            "Selecciona dos revisiones distintas para comparar.");
        token.ThrowIfCancellationRequested();
        Wire.Require(File.Exists(_catalogPath), "Fuente de código desconocida.");
        return Read<object>(catalog =>
        {
            token.ThrowIfCancellationRequested();
            var source = catalog.Sources.GetValueOrDefault(id);
            Wire.Require(source is not null, "Fuente de código desconocida.");
            Wire.Require(source!.Active, "La fuente de código está retirada; reactívala para comparar revisiones.");
            var oldRevision = source.Revisions.SingleOrDefault(row => row.Id == before);
            var newRevision = source.Revisions.SingleOrDefault(row => row.Id == after);
            Wire.Require(oldRevision is not null && newRevision is not null,
                "Una o ambas revisiones no pertenecen a esta fuente o son desconocidas.");

            // Verify both complete payloads against their own immutable receipts before exposing a diff.
            RequirePayloadPath(id, oldRevision!);
            VerifyPayload(oldRevision.PayloadPath, oldRevision.Files, token);
            token.ThrowIfCancellationRequested();
            RequirePayloadPath(id, newRevision!);
            VerifyPayload(newRevision.PayloadPath, newRevision.Files, token);
            token.ThrowIfCancellationRequested();

            var changes = Diff(oldRevision.Files, newRevision.Files);
            var rows = changes.Select(change =>
            {
                var path = change.path;
                var oldFile = oldRevision.Files.SingleOrDefault(file => file.Path == path);
                var newFile = newRevision.Files.SingleOrDefault(file => file.Path == path);
                return new
                {
                    path,
                    status = change.kind,
                    before = oldFile is null ? null : new { path = oldFile.Path, bytes = oldFile.Bytes, sha256 = oldFile.Sha256 },
                    after = newFile is null ? null : new { path = newFile.Path, bytes = newFile.Bytes, sha256 = newFile.Sha256 }
                };
            }).ToList();
            var changedRows = changes.Where(change => change.kind != "SinCambio").ToList();
            return new
            {
                sourceId = source.Id,
                beforeRevision = new { id = oldRevision.Id, atUtc = oldRevision.AtUtc, title = oldRevision.Title,
                    configurationRevision = oldRevision.ConfigurationRevision, snapshotId = oldRevision.SnapshotId },
                afterRevision = new { id = newRevision.Id, atUtc = newRevision.AtUtc, title = newRevision.Title,
                    configurationRevision = newRevision.ConfigurationRevision, snapshotId = newRevision.SnapshotId },
                verified = true,
                hasChanges = changedRows.Count > 0,
                summary = new
                {
                    added = changedRows.Count(change => change.kind == "Agregado"),
                    removed = changedRows.Count(change => change.kind == "Retirado"),
                    modified = changedRows.Count(change => change.kind == "Modificado"),
                    unchanged = changes.Count(change => change.kind == "SinCambio")
                },
                changes = rows
            };
        });
    }

    public object Preview(string id, string title, Guid batch, string? expectedRevision,
        IReadOnlyList<CodeUploadFile> files, CancellationToken token)
    {
        RequireConfigured();
        var prepared = Prepare(id, title, batch, expectedRevision, files);
        token.ThrowIfCancellationRequested();
        return Read<object>(catalog =>
        {
            token.ThrowIfCancellationRequested();
            var source = catalog.Sources.GetValueOrDefault(id);
            var latest = source?.Revisions.LastOrDefault();
            Wire.Require(source is null || source.Active,
                "La fuente de código está retirada; reactívala para previsualizar cargas.");
            var completed = source?.Revisions.SingleOrDefault(row => row.Batch == batch);
            if (completed is not null)
            {
                RequireSameRequest(completed, prepared);
                RequirePayloadPath(id, completed);
                var position = source!.Revisions.IndexOf(completed);
                var oldRows = position > 0 ? source.Revisions[position - 1].Files : null;
                return View(id, source!.Title, completed, Diff(oldRows, completed.Files), PreviewId(id, completed),
                    source, ProfileAtConfiguration(source, completed.ConfigurationRevision),
                    IsProfileExplicitAtConfiguration(source, completed.ConfigurationRevision));
            }
            EnsureExpected(latest?.Id, expectedRevision);
            var changes = Diff(latest?.Files, prepared.Files);
            var configurationRevision = source?.ConfigurationRevision ?? 0;
            var canonicalTitle = source is not null && configurationRevision > 0 ? source.Title : title;
            var profile = source is null ? LegacyUploadProfile : CurrentProfile(source);
            var profileConfigured = source is not null && IsProfileExplicit(source);
            return new { previewId = UploadPreviewId(prepared.PreviewId, id, configurationRevision), sourceId = id,
                title = canonicalTitle, revisionTitle = title, expectedRevision, configurationRevision,
                profileConfigured, profile, profileId = profile.Fingerprint, unknowns = profile.Unknowns(),
                files = prepared.Files.Select(x => new { path = x.Path, bytes = x.Bytes, sha256 = x.Sha256 }).ToList(),
                changes };
        });
    }

    public object Confirm(string id, string title, Guid batch, string? expectedRevision,
        IReadOnlyList<CodeUploadFile> files, string previewId, CancellationToken token)
    {
        RequireConfigured();
        var prepared = Prepare(id, title, batch, expectedRevision, files);
        token.ThrowIfCancellationRequested();
        lock (_processLock)
        {
            Directory.CreateDirectory(_catalogDirectory);
            Paths.NoLinks(_catalogDirectory);
            using var held = AcquireLock();
            var catalog = Load();
            var source = catalog.Sources.GetValueOrDefault(id);
            var latest = source?.Revisions.LastOrDefault();
            Wire.Require(source is null || source.Active,
                "La fuente de código está retirada; reactívala para cargar contenido.");
            var replay = source?.Revisions.SingleOrDefault(row => row.Batch == batch);
            if (replay is not null)
            {
                RequireSameRequest(replay, prepared);
                Wire.Require(previewId == PreviewId(id, replay),
                    "La vista previa no corresponde al lote de contenido confirmado.");
                RequirePayloadPath(id, replay);
                VerifyPayload(replay.PayloadPath, replay.Files);
                var replayProfile = ProfileAtConfiguration(source!, replay.ConfigurationRevision);
                var currentProfile = CurrentProfile(source!);
                return new { sourceId = id, id = replay.Id, files = replay.Files.Count, title = source!.Title,
                    active = source.Active, configurationRevision = replay.ConfigurationRevision ?? 0,
                    currentConfigurationRevision = source.ConfigurationRevision,
                    profileConfigured = IsProfileExplicitAtConfiguration(source, replay.ConfigurationRevision),
                    profile = replayProfile, profileId = replayProfile.Fingerprint, unknowns = replayProfile.Unknowns(),
                    currentProfile = currentProfile, currentProfileId = currentProfile.Fingerprint,
                    currentProfileConfigured = IsProfileExplicit(source), currentUnknowns = currentProfile.Unknowns() };
            }
            var configurationRevision = source?.ConfigurationRevision ?? 0;
            Wire.Require(previewId == UploadPreviewId(prepared.PreviewId, id, configurationRevision),
                "La vista previa no corresponde al contenido ni a la configuración vigente.");
            EnsureExpected(latest?.Id, expectedRevision);
            Wire.Require(source is not null || catalog.Sources.Count < 256,
                "El catálogo admite hasta 256 fuentes locales.");
            Wire.Require(source is null || source.Revisions.Count < 512,
                "El historial admite hasta 512 revisiones por fuente.");
            token.ThrowIfCancellationRequested();

            var sourceRoot = SafeChild(_root!, id);
            EnsureDirectory(sourceRoot);
            var payload = SafeChild(sourceRoot, prepared.RevisionId);
            Materialize(payload, prepared.Files, files, token);

            // Each immutable revision has its own workspace state. Inventory uses only the
            // shared static scanner and records hashes/tasks; no analyzer is invoked here.
            var profile = source is null ? LegacyUploadProfile : CurrentProfile(source);
            var profileConfigured = source is not null && IsProfileExplicit(source);
            var workbench = new CodeWorkbench(_state, payload, profile, profileConfigured);
            var snapshotId = workbench.PrepareUploadInventory(profile, files, token);
            token.ThrowIfCancellationRequested();

            source ??= new SourceRow(id, title, []);
            var revision = new RevisionRow(prepared.RevisionId, batch, prepared.PreviewId, prepared.RequestSha256,
                expectedRevision, DateTimeOffset.UtcNow, title, payload, prepared.Files, snapshotId)
            { ConfigurationRevision = configurationRevision };
            source = source with
            {
                // Once a source has an explicit maintenance revision, uploads cannot silently undo its rename.
                Title = source.ConfigurationRevision == 0 ? title : source.Title,
                Revisions = [.. source.Revisions, revision]
            };
            catalog.Sources[id] = source;
            Save(catalog);
            return new { sourceId = id, id = revision.Id, files = revision.Files.Count, title = source.Title,
                active = source.Active, configurationRevision = source.ConfigurationRevision,
                profileConfigured, profile, profileId = profile.Fingerprint, unknowns = profile.Unknowns() };
        }
    }

    public T Use<T>(string id, string revision, Func<CodeWorkbench, CodeSourceRevision, T> action)
    {
        RequireConfigured(); ValidateId(id); ValidateRevisionId(revision);
        ArgumentNullException.ThrowIfNull(action);
        Wire.Require(File.Exists(_catalogPath), "Fuente de código desconocida.");
        return Read(catalog =>
        {
            var source = catalog.Sources.GetValueOrDefault(id);
            var row = source?.Revisions.SingleOrDefault(item => item.Id == revision);
            Wire.Require(row is not null, "Revisión de código desconocida.");
            Wire.Require(source!.Active, "La fuente de código está retirada; reactívala para acceder a su contenido.");
            RequirePayloadPath(id, row!);
            VerifyPayload(row!.PayloadPath, row.Files);
            var profile = CurrentProfile(source);
            var profileConfigured = IsProfileExplicit(source);
            var workbench = new CodeWorkbench(_state, row.PayloadPath, profile, profileConfigured);
            var configuration = new CodeSourceRevision(row.Batch, row.RequestSha256,
                source.Revisions.IndexOf(row) + 1, row.AtUtc, row.Title, true, profile)
            {
                ConfigurationRevision = profileConfigured ? source.ConfigurationRevision : null,
                AnalysisProfileExplicit = profileConfigured
            };
            return action(workbench, configuration);
        });
    }

    private Prepared Prepare(string id, string title, Guid batch, string? expectedRevision,
        IReadOnlyList<CodeUploadFile> files)
    {
        ValidateId(id);
        Wire.Require(title is { Length: >= 1 and <= 120 } && title == title.Trim()
            && title.All(character => !char.IsControl(character)), "Indica un título de hasta 120 caracteres.");
        Wire.Require(batch != Guid.Empty, "El lote requiere un identificador GUID no vacío.");
        if (expectedRevision is not null) ValidateRevisionId(expectedRevision);
        Wire.Require(files is { Count: >= 1 and <= MaxFiles }, "Selecciona entre 1 y 64 archivos.");
        Wire.Require(files.All(file => file is not null && file.Bytes is not null), "La selección contiene un archivo inválido.");

        var rows = new List<FileRow>(files.Count);
        long aggregate = 0;
        foreach (var file in files)
        {
            ValidatePath(file.Path);
            Wire.Require(file.Bytes.Length is >= 1 and <= MaxFileBytes, "Cada archivo debe contener entre 1 byte y 256 KiB.");
            aggregate = checked(aggregate + file.Bytes.LongLength);
            Wire.Require(aggregate <= MaxBatchBytes, "El lote admite hasta 4 MiB.");
            Wire.Require(!file.Bytes.AsSpan().Contains((byte)0), "Los archivos de código no pueden contener bytes nulos.");
            rows.Add(new(file.Path, file.Bytes.LongLength,
                Convert.ToHexStringLower(SHA256.HashData(file.Bytes))));
        }
        Wire.Require(rows.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == rows.Count,
            "La selección contiene rutas duplicadas o colisiones de mayúsculas/minúsculas.");
        var sorted = rows.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();
        var pathSet = sorted.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Wire.Require(sorted.All(file => !Enumerable.Range(1, file.Path.Count(character => character == '/'))
            .Select(level => string.Join('/', file.Path.Split('/').Take(level))).Any(pathSet.Contains)),
            "Un archivo de la selección colisiona con una carpeta de otro archivo.");
        var request = Wire.Hash(Wire.Encode(new { id, title, batch, expectedRevision, files = sorted }));
        var preview = Wire.Hash(Wire.Encode(new { request, binding = "code-upload-preview-v1" }));
        var revisionId = "r-" + Wire.Hash(Wire.Encode(new { id, request, parent = expectedRevision }))[..32];
        return new(request, preview, sorted, expectedRevision, revisionId);
    }

    private static List<DiffRow> Diff(List<FileRow>? oldRows, List<FileRow> newRows)
    {
        // Revisions identify files by their exact stored path; previews and comparisons must agree.
        var old = (oldRows ?? []).ToDictionary(row => row.Path, StringComparer.Ordinal);
        var latest = newRows.ToDictionary(row => row.Path, StringComparer.Ordinal);
        return old.Keys.Union(latest.Keys, StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ThenBy(path => path, StringComparer.Ordinal)
            .Select(path =>
            {
                var kind = !old.ContainsKey(path) ? "Agregado" : !latest.ContainsKey(path) ? "Retirado"
                    : old[path].Sha256 == latest[path].Sha256 ? "SinCambio" : "Modificado";
                return new DiffRow(path, kind);
            }).ToList();
    }

    private static object View(string sourceId, string sourceTitle, RevisionRow row, List<DiffRow> changes,
        string previewId, SourceRow source, AnalysisProfile profile, bool profileConfigured) => new
    {
        previewId, sourceId, title = sourceTitle, revisionTitle = row.Title, expectedRevision = row.Parent,
        configurationRevision = row.ConfigurationRevision ?? 0,
        currentConfigurationRevision = source.ConfigurationRevision, profileConfigured, profile,
        profileId = profile.Fingerprint, unknowns = profile.Unknowns(),
        currentProfile = CurrentProfile(source), currentProfileId = CurrentProfile(source).Fingerprint,
        currentProfileConfigured = IsProfileExplicit(source), currentUnknowns = CurrentProfile(source).Unknowns(),
        files = row.Files.Select(file => new { path = file.Path, bytes = file.Bytes, sha256 = file.Sha256 }).ToList(),
        changes
    };

    private static AnalysisProfile LegacyUploadProfile => new()
    { Name = "Carga local sin perfil OpenEdge confirmado" };

    private static bool IsProfileExplicit(SourceRow source) => source.Configurations.Any(row =>
        row.Action == CodeUploadMaintenanceAction.ConfigureProfile && row.Profile is not null);

    private static bool IsProfileExplicitAtConfiguration(SourceRow source, int? configurationRevision) =>
        configurationRevision is { } revision && revision > 0
        && source.Configurations.Take(revision).Any(row => row.Action == CodeUploadMaintenanceAction.ConfigureProfile
            && row.Profile is not null);

    private static AnalysisProfile CurrentProfile(SourceRow source) =>
        source.Configurations.LastOrDefault(row => row.Action == CodeUploadMaintenanceAction.ConfigureProfile)?.Profile
        ?? LegacyUploadProfile;

    private static AnalysisProfile ProfileAtConfiguration(SourceRow source, int? configurationRevision)
    {
        if (configurationRevision is not { } revision || revision <= 0) return LegacyUploadProfile;
        return source.Configurations.Take(revision)
            .LastOrDefault(row => row.Action == CodeUploadMaintenanceAction.ConfigureProfile)?.Profile
            ?? LegacyUploadProfile;
    }

    private static AnalysisProfile ValidateUploadProfile(AnalysisProfile? profile)
    {
        Wire.Require(profile is not null, "Indica el perfil de análisis.");
        CodeWorkbench.ValidateProfile(profile);
        var requestedEncoding = profile.EncodingName;
        Wire.Require(!string.IsNullOrWhiteSpace(requestedEncoding)
            && requestedEncoding.Length <= 64, "Indica una codificación explícita de hasta 64 caracteres.");

        var encodingCodePage = requestedEncoding!.Trim().ToLowerInvariant() switch
        {
            "utf-8" or "utf8" => 65001,
            "windows-1252" or "cp1252" => 1252,
            "iso-8859-1" or "latin1" => 28591,
            "us-ascii" or "ascii" => 20127,
            _ => 0
        };
        Wire.Require(encodingCodePage != 0,
            "La carga admite perfiles compatibles con los decodificadores vigentes: utf-8, windows-1252, iso-8859-1 y us-ascii. UTF-16 no es compatible con la restricción actual de bytes NUL.");
        var encodingName = encodingCodePage == 1252 ? "windows-1252" : System.Text.Encoding.GetEncoding(encodingCodePage).WebName;

        static bool ValidOptionalVersion(string? value) => value is null
            || value.Length is >= 1 and <= 128 && value == value.Trim() && !value.Any(char.IsControl);
        Wire.Require(ValidOptionalVersion(profile.LanguageVersion) && ValidOptionalVersion(profile.SchemaVersion),
            "La versión de lenguaje y esquema debe ser desconocida o contener hasta 128 caracteres sin controles ni espacios externos.");
        Wire.Require(profile.ProPath is null || profile.ProPath.Count <= 64
            && profile.ProPath.All(path => path is { Length: <= 512 }),
            "PROPATH admite hasta 64 rutas relativas de 512 caracteres cada una.");
        Wire.Require(profile.Defines is null || profile.Defines.Count <= 64
            && profile.Defines.All(pair => pair.Key is { Length: >= 1 and <= 128 }
                && pair.Value is { Length: <= 512 } && !pair.Key.Any(char.IsControl) && !pair.Value.Any(char.IsControl)),
            "Defines admite hasta 64 pares con nombre de 128 y valor de 512 caracteres, sin controles.");
        return profile with { EncodingName = encodingName };
    }

    private static void RequireSameRequest(RevisionRow existing, Prepared prepared)
        => Wire.Require(existing.RequestSha256 == prepared.RequestSha256 && existing.PreviewId == prepared.PreviewId
            && existing.Id == prepared.RevisionId, "El GUID de lote ya se usó con otra selección o revisión base.");

    private static void EnsureExpected(string? latest, string? expected)
        => Wire.Require(string.Equals(latest, expected, StringComparison.Ordinal),
            "La última revisión cambió desde la selección; vuelve a consultar la fuente y previsualiza otra vez.");

    private void Materialize(string target, List<FileRow> rows, IReadOnlyList<CodeUploadFile> files, CancellationToken token)
    {
        if (Directory.Exists(target)) { VerifyPayload(target, rows); return; }
        var sourceRoot = Path.GetDirectoryName(target)!;
        var privateArea = Path.Combine(sourceRoot, ".rag-state");
        EnsureDirectory(privateArea);
        var staging = Path.Combine(privateArea, "upload-" + Guid.NewGuid().ToString("N"));
        EnsureDirectory(staging);
        try
        {
            foreach (var file in files.OrderBy(item => item.Path, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var destination = SafeChild(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                EnsureDirectory(Path.GetDirectoryName(destination)!);
                using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                           65536, FileOptions.WriteThrough))
                { stream.Write(file.Bytes); stream.Flush(flushToDisk: true); }
            }
            token.ThrowIfCancellationRequested();
            VerifyPayload(staging, rows);
            Paths.NoLinks(staging);
            Wire.Require(!Directory.Exists(target) && !File.Exists(target), "La revisión destino ya existe; no se sobrescribe.");
            Directory.Move(staging, target);
        }
        catch
        {
            // An interrupted private staging tree is ignored; a retry creates a fresh one.
            throw;
        }
    }

    private static void VerifyPayload(string directory, List<FileRow> rows, CancellationToken token = default)
    {
        Paths.NoLinks(directory);
        Wire.Require(Directory.Exists(directory), "El contenido de la revisión no está disponible.");
        var observed = new List<FileRow>();
        var pending = new Stack<string>(); pending.Push(directory);
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            foreach (var child in Directory.GetFileSystemEntries(current).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(child);
                Wire.Require(!attributes.HasFlag(FileAttributes.ReparsePoint), "La revisión contiene un enlace; no se sigue.");
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(child);
                else
                {
                    var relative = Paths.Relative(directory, child);
                    var info = new FileInfo(child);
                    Wire.Require(info.Length <= MaxFileBytes, "Un archivo de la revisión excede el tamaño admitido.");
                    var digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(child)));
                    observed.Add(new(relative, info.Length, digest));
                }
            }
        }
        Wire.Require(observed.OrderBy(x => x.Path, StringComparer.Ordinal).SequenceEqual(
            rows.OrderBy(x => x.Path, StringComparer.Ordinal)), "El contenido de la revisión no coincide exactamente con su manifiesto.");
    }

    private static void ValidatePath(string path)
    {
        Wire.Require(path is { Length: <= 512 } && path.IsNormalized(NormalizationForm.FormC)
            && Paths.SafeRelative(path) && !path.Contains(':') && !path.Any(char.IsControl), "Ruta de archivo insegura.");
        var segments = path.Split('/');
        Wire.Require(segments.All(segment => segment.Length <= 120 && segment == segment.TrimEnd(' ', '.')
            && !segment.Any(character => "<>:\"|?*".Contains(character))
            && !segment.Equals(".git", StringComparison.OrdinalIgnoreCase)
            && !segment.Equals(".rag-state", StringComparison.OrdinalIgnoreCase)
            && !segment.Equals(".rag-upload.json", StringComparison.OrdinalIgnoreCase)
            && !ReservedDevice(segment)), "Ruta reservada o no compatible con Windows.");
        Wire.Require(Extensions.Contains(Path.GetExtension(path)), "La extensión no está habilitada para inventario de código textual.");
    }

    private static bool ReservedDevice(string segment)
    {
        var stem = segment.Split('.')[0].TrimEnd(' ', '.').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³');
    }

    private static void ValidateId(string id) => Wire.Require(id is { Length: >= 1 and <= 64 }
        && char.IsAsciiLetterOrDigit(id[0]) && id.All(character => character is >= 'a' and <= 'z'
            or >= '0' and <= '9' or '-' or '_'), "Identificador de fuente inválido.");

    private static void ValidateRevisionId(string value) => Wire.Require(value is { Length: 34 }
        && value.StartsWith("r-", StringComparison.Ordinal) && value.AsSpan(2).ToString().All(Uri.IsHexDigit),
        "Identificador de revisión inválido.");

    private void RequireConfigured() => Wire.Require(_root is not null, "La carpeta local de cargas de código no está configurada.");

    private static string SafeChild(string parent, string child)
    {
        var path = Paths.Full(Path.Combine(parent, child));
        Wire.Require(Paths.Within(path, parent), "Destino fuera del área de cargas autorizada.");
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        return path;
    }

    private void RequirePayloadPath(string id, RevisionRow row)
    {
        var expected = Paths.Full(Path.Combine(_root!, id, row.Id));
        Wire.Require(string.Equals(Paths.Full(row.PayloadPath), expected,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
            "La ruta física registrada no corresponde a la fuente y revisión.");
    }

    private static void EnsureDirectory(string directory)
    {
        Paths.NoLinks(directory);
        Directory.CreateDirectory(directory);
        Paths.NoLinks(directory);
    }

    private T Read<T>(Func<Catalog, T> action)
    {
        lock (_processLock)
        {
            using var held = AcquireLock(createDirectory: false);
            return action(Load());
        }
    }

    private FileStream? AcquireLock(bool createDirectory = true)
    {
        if (!Directory.Exists(_catalogDirectory))
        {
            if (!createDirectory) return null;
            EnsureDirectory(_catalogDirectory);
        }
        Paths.NoLinks(_catalogDirectory);
        var path = Path.Combine(_catalogDirectory, ".catalog.lock");
        if (File.Exists(path)) Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "El bloqueo no puede ser un enlace.");
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private Catalog Load()
    {
        if (!File.Exists(_catalogPath)) return new();
        var info = new FileInfo(_catalogPath);
        Wire.Require(!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length <= MaxCatalogBytes,
            "El catálogo está enlazado o excede el tamaño admitido.");
        try
        {
            var envelope = Wire.Decode<Envelope>(File.ReadAllText(_catalogPath, Encoding.UTF8));
            Wire.Require(envelope.FormatVersion == 1 && Wire.Hash(envelope.Payload) == envelope.Sha256,
                "El catálogo no supera la verificación de integridad.");
            var catalog = Wire.Decode<Catalog>(envelope.Payload);
            Wire.Require(catalog.FormatVersion == 1 && catalog.Sources is not null, "Formato de catálogo no admitido.");
            foreach (var (id, source) in catalog.Sources)
            {
                ValidateId(id);
                Wire.Require(source.Id == id && source.Revisions is { Count: <= 512 }, "Fuente o historial inválido.");
                Wire.Require(source.Revisions.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() == source.Revisions.Count
                    && source.Revisions.Select(row => row.Batch).Distinct().Count() == source.Revisions.Count, "Historial duplicado.");
                foreach (var row in source.Revisions)
                {
                    ValidateRevisionId(row.Id);
                    Wire.Require(row.ConfigurationRevision is null
                        || row.ConfigurationRevision is >= 0 and <= MaxConfigurationHistory
                            && row.ConfigurationRevision <= source.ConfigurationRevision,
                        "La revisión de configuración de la carga es inválida.");
                }
                ValidateConfigurationHistory(source);
            }
            return catalog;
        }
        catch (JsonException ex) { throw new InvalidDataException("Catálogo JSON inválido; se conserva para revisión.", ex); }
    }

    private void Save(Catalog catalog)
    {
        var payload = Wire.Encode(catalog);
        var bytes = Encoding.UTF8.GetBytes(Wire.Encode(new Envelope(1, Wire.Hash(payload), payload)));
        Wire.Require(bytes.LongLength <= MaxCatalogBytes, "El catálogo excede el tamaño admitido.");
        var temporary = Path.Combine(_catalogDirectory, ".catalog-" + Guid.NewGuid().ToString("N") + ".tmp");
        Paths.NoLinks(_catalogDirectory);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       65536, FileOptions.WriteThrough))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            Paths.NoLinks(_catalogDirectory);
            File.Move(temporary, _catalogPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
