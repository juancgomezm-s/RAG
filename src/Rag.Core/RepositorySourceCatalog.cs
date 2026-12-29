using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

public enum RepositoryProvider { GitHub, BitbucketCloud, GitLab, BitbucketServerDataCenter }
public enum RepositoryRefKind { Branch, Tag, Commit }
public enum RepositoryMaintenanceAction { Register, Configure, Retire, Reactivate, ConfigureProfile }
public enum RepositoryProfileMaintenanceAction { Initial, ConfigureProfile }
public sealed record RepositorySourceSpec(RepositoryProvider Provider, string Url, RepositoryRefKind RefKind,
    string Revision, string? Subfolder = null, bool Private = false, string? CredentialReference = null);
public sealed record RepositorySourceCatalogConfiguration(List<string> BitbucketServerInstances,
    List<RepositoryRegistration> Registrations);
public sealed record RepositoryRegistration(string Id, string Title, RepositorySourceSpec Source, AnalysisProfile Profile, bool Active = true);
public sealed record RepositoryFileStamp(string Path, string Sha256, int Bytes);
public sealed record RepositorySnapshot(string Id, string Commit, string ManifestSha256, List<RepositoryFileStamp> Files,
    int ConfigurationRevision = 1)
{
    // Missing fields identify the original repository snapshot wire format.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ProfileRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProfileId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TreeDirectory { get; init; }
}
public sealed record RepositoryChange(string Path, string Kind);
public sealed record RepositoryPreview(string PreviewSha256, string? BaseSnapshotId, RepositorySnapshot Snapshot, List<RepositoryChange> Changes);
public sealed record RepositorySourceState(string RegistrationSha256, List<RepositorySnapshot> History,
    RepositoryPreview? Preview = null, string? LastConfirmed = null)
{
    // Missing fields in persisted states use the historical last-snapshot selection until the next confirmation.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CurrentSnapshotId { get; init; }
}
public sealed record RepositoryRegistrationRevision(int Number, DateTimeOffset AtUtc, RepositoryMaintenanceAction Action,
    string Reason, Guid OperationId, string RequestSha256, RepositoryRegistration Registration, string? PreviewId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ProfileRevision = null);
public sealed record RepositoryProfileRevision(int Number, DateTimeOffset AtUtc, RepositoryProfileMaintenanceAction Action,
    string Reason, Guid OperationId, string RequestSha256, AnalysisProfile Profile, string? PreviewId = null);
public sealed record RepositoryRegistrationChangePreview(string Id, Guid OperationId, RepositoryMaintenanceAction Action,
    int ExpectedRevision, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, string Reason,
    string RequestSha256, RepositoryRegistration Current, RepositoryRegistration Registration,
    bool AlreadyApplied = false);
public sealed record RepositoryProfileChangePreview(string Id, Guid OperationId, RepositoryProfileMaintenanceAction Action,
    int ExpectedSourceRevision, int ExpectedProfileRevision, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc,
    string Reason, string RequestSha256, AnalysisProfile Current, AnalysisProfile Profile,
    bool AlreadyApplied = false)
{
    public string SourceId { get; init; } = "";
}
public sealed record RegisteredRepositorySource(string Id, RepositoryRegistration Registration, DateTimeOffset RegisteredUtc,
    List<RepositoryRegistrationRevision>? History = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RepositoryProfileRevision>? ProfileHistory { get; init; }
}
public sealed record RepositorySnapshotHistoryItem(RepositorySnapshot Snapshot, int? ConfigurationRevision, bool Usable);
public sealed record RepositoryHistoryMetadata(RepositoryRegistrationRevision Current,
    IReadOnlyList<RepositoryRegistrationRevision> Revisions, IReadOnlyList<RepositorySnapshotHistoryItem> Snapshots,
    string? CurrentSnapshotId = null);
public sealed record RepositorySnapshotRoot(RepositorySnapshot Snapshot, string Root, int ConfigurationRevision);
internal sealed record RepositoryFile(string Path, byte[] Bytes);
internal sealed record RepositoryDownload(string Commit, List<RepositoryFile> Files);
internal sealed record RepositorySourceLocation(string Owner, string Name, string? BitbucketServerInstance,
    string? CanonicalUrl = null);

public sealed class RepositorySourceCatalog
{
    private const int MaxHistory = 32;
    private const int MaxStoredTrees = 64;
    private const int MaxConfigurationHistory = 128;

    private readonly WorkspaceStore _store;
    private readonly Dictionary<string, RepositoryRegistration> _configured;
    private readonly Func<RepositoryProvider, HttpMessageHandler>? _handler;
    private readonly Func<string, string?>? _credentials;
    private readonly bool _allowNetwork;
    private readonly string[] _bitbucketServerInstances;
    private readonly string _repositoryRoot;
    private readonly string _sourceLockRoot;
    private readonly object _previewGate = new();
    private readonly Dictionary<string, (RepositoryRegistrationChangePreview Preview, RepositoryRegistrationRevision? AlreadyApplied)> _changePreviews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RepositoryProfileChangePreview Preview, RepositoryProfileRevision? AlreadyApplied)> _profilePreviews = new(StringComparer.Ordinal);

    public RepositorySourceCatalog(string state, IReadOnlyList<RepositoryRegistration> registrations,
        Func<RepositoryProvider, HttpMessageHandler>? handler = null, Func<string, string?>? credentials = null, bool allowNetwork = false,
        string? repositoryRoot = null, IReadOnlyList<string>? bitbucketServerInstances = null)
    {
        _bitbucketServerInstances = NormalizeBitbucketServerInstances(bitbucketServerInstances ?? []);
        Wire.Require(registrations is { Count: <= 16 }, "El catálogo admite hasta 16 repositorios autorizados.");
        _store = new(Path.Combine(Paths.Full(state), "repository-code"));
        _configured = new(StringComparer.Ordinal);
        foreach (var entry in registrations)
        {
            Wire.Require(entry is not null && ValidId(entry.Id) && entry.Title is { Length: >= 1 and <= 120 }
                && entry.Title == entry.Title.Trim() && !entry.Title.Any(char.IsControl) && entry.Profile is not null,
                "Registro de repositorio inválido.");
            var normalized = NormalizeRegistration(entry, _bitbucketServerInstances);
            Wire.Require(_configured.TryAdd(normalized.Id, normalized), "Registro de repositorio repetido.");
        }
        if (HasStoreState())
        {
            var saved = _store.Read(state => state.RegisteredRepositorySources?.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray()
                ?? Array.Empty<RegisteredRepositorySource>());
            foreach (var source in saved)
            {
                Wire.Require(source.Id == source.Registration.Id, "El registro persistido tiene un identificador inconsistente.");
                ValidateRegisteredSource(source);
                ValidateRegistration(source.Registration, _bitbucketServerInstances);
                if (_configured.TryGetValue(source.Id, out var configured))
                    Wire.Require(Wire.Encode(configured) == Wire.Encode(NormalizeRegistration(ConfigurationHistory(source).First().Registration,
                            _bitbucketServerInstances)),
                        "La configuración local cambió un registro persistido; conserva el historial y usa otro identificador.");
                else _configured.Add(source.Id, ConfigurationHistory(source).First().Registration);
            }
        }
        Wire.Require(_configured.Count <= 16, "El catálogo admite hasta 16 repositorios configurados.");
        _handler = handler;
        _credentials = credentials;
        Wire.Require(!PortableRepositoryRecovery.IsMounted(_store.DirectoryPath)||!allowNetwork&&handler is null,
            "El catálogo recuperado sólo admite lectura local; no active sincronización sobre dependencias externas.");
        _allowNetwork = allowNetwork;
        _repositoryRoot = ResolveRepositoryRoot(repositoryRoot);
        _sourceLockRoot = Path.Combine(_store.DirectoryPath, "source-locks");
    }

    public IReadOnlyList<string> BitbucketServerInstances => _bitbucketServerInstances;

    public RepositoryRegistration NormalizeRegistration(RepositoryRegistration registration) =>
        NormalizeRegistration(registration, _bitbucketServerInstances);

    public IReadOnlyList<RepositoryRegistration> Registrations => RegistrationRows().Select(x => x.Registration).OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();

    public RepositoryRegistration Registration(string id) => CurrentRegistration(id);

    public RepositoryRegistrationRevision Configuration(string id) => EffectiveConfiguration(RequireRecord(id));

    public IReadOnlyList<RepositoryRegistrationRevision> Configurations() => RegistrationRows()
        .Select(EffectiveConfiguration).OrderBy(row => row.Registration.Id, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<RepositoryProfileRevision> ProfileHistory(string id) => ProfileHistory(RequireRecord(id));

    public RepositoryProfileRevision CurrentProfile(string id) => ProfileHistory(id)[^1];

    public RepositoryProfileRevision ProfileForSnapshot(string id, RepositorySnapshot snapshot)
    {
        var source = RequireRecord(id);
        Wire.Require(SnapshotBelongsTo(snapshot, source, snapshot.ConfigurationRevision),
            "El snapshot no coincide con una revisi\u00f3n hist\u00f3rica de perfil.");
        var sourceRevision = ConfigurationHistory(source).Single(row => row.Number == snapshot.ConfigurationRevision);
        var requested = snapshot.ProfileRevision ?? sourceRevision.ProfileRevision;
        if (requested is { } profileRevision)
        {
            var exact = ProfileHistory(source).SingleOrDefault(row => row.Number == profileRevision);
            if (exact is not null) return exact;
        }
        var legacyFingerprint = sourceRevision.Registration.Profile.Fingerprint;
        return ProfileHistory(source).FirstOrDefault(row => row.Profile.Fingerprint == legacyFingerprint)
            ?? ProfileHistory(source)[0];
    }

    public static string ProfileRequestHash(string id, int expectedSourceRevision, int expectedProfileRevision,
        Guid operationId, string reason, AnalysisProfile profile) => Wire.Id("repository-profile-maintenance-request/1",
            id, expectedSourceRevision.ToString(CultureInfo.InvariantCulture),
            expectedProfileRevision.ToString(CultureInfo.InvariantCulture), operationId.ToString("D"), reason,
            Wire.Encode(profile));

    public IReadOnlyList<RepositoryRegistrationRevision> ConfigurationHistory(string id) => ConfigurationHistory(RequireRecord(id));

    public T UseSnapshot<T>(string id, string snapshotId, int? expectedConfiguration,
        Func<RepositoryRegistration, RepositorySnapshot, string, int, T> use)
        => UseSnapshot(id, snapshotId, expectedConfiguration, null,
            (registration, snapshot, root, sourceRevision, _) => use(registration, snapshot, root, sourceRevision));

    public T UseSnapshot<T>(string id, string snapshotId, int? expectedSourceRevision, int? expectedProfileRevision,
        Func<RepositoryRegistration, RepositorySnapshot, string, int, int, T> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        using var held = AcquireKnownSourceLock(id);
        var current = Configuration(id);
        Wire.Require(expectedSourceRevision is null || expectedSourceRevision == current.Number,
            "La configuraci\u00f3n cambi\u00f3; actualiza la p\u00e1gina antes de usar este snapshot.");
        Wire.Require(expectedProfileRevision is null || expectedProfileRevision == current.ProfileRevision,
            "El perfil cambi\u00f3; actualiza y vuelve a revisar el inventario.");
        Wire.Require(current.Registration.Active, "El repositorio est\u00e1 retirado del cat\u00e1logo.");
        var row = ReadState(id, current.Registration, current.Number);
        var snapshot = row?.History.SingleOrDefault(item => item.Id == snapshotId && item.ConfigurationRevision == current.Number);
        Wire.Require(snapshot is not null && IsSnapshotBoundTo(snapshot, current.Registration, current.Number),
            "El snapshot no est\u00e1 vigente para la configuraci\u00f3n actual.");
        VerifyTree(id, snapshot, default);
        return use(current.Registration, snapshot, Tree(id, snapshot), current.Number, current.ProfileRevision ?? 1);
    }

    public T UseSnapshotPair<T>(string id, string beforeSnapshotId, string afterSnapshotId, int? expectedConfiguration,
        Func<RepositoryRegistration, RepositorySnapshot, string, RepositorySnapshot, string, int, T> use)
        => UseSnapshotPair(id, beforeSnapshotId, afterSnapshotId, expectedConfiguration, null,
            (registration, before, beforeRoot, after, afterRoot, sourceRevision, _) =>
                use(registration, before, beforeRoot, after, afterRoot, sourceRevision));

    public T UseSnapshotPair<T>(string id, string beforeSnapshotId, string afterSnapshotId, int? expectedSourceRevision,
        int? expectedProfileRevision,
        Func<RepositoryRegistration, RepositorySnapshot, string, RepositorySnapshot, string, int, int, T> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        using var held = AcquireKnownSourceLock(id);
        var current = Configuration(id);
        Wire.Require(expectedSourceRevision is null || expectedSourceRevision == current.Number,
            "La configuraci\u00f3n cambi\u00f3; actualiza la p\u00e1gina antes de comparar snapshots.");
        Wire.Require(expectedProfileRevision is null || expectedProfileRevision == current.ProfileRevision,
            "El perfil cambi\u00f3; actualiza la p\u00e1gina antes de comparar snapshots.");
        Wire.Require(current.Registration.Active, "El repositorio est\u00e1 retirado del cat\u00e1logo.");
        var row = ReadState(id, current.Registration, current.Number);
        var before = row?.History.SingleOrDefault(item => item.Id == beforeSnapshotId && item.ConfigurationRevision == current.Number);
        var after = row?.History.SingleOrDefault(item => item.Id == afterSnapshotId && item.ConfigurationRevision == current.Number);
        Wire.Require(before is not null && after is not null
            && IsSnapshotBoundTo(before, current.Registration, current.Number)
            && IsSnapshotBoundTo(after, current.Registration, current.Number),
            "Ambos snapshots deben pertenecer a la configuraci\u00f3n vigente.");
        VerifyTree(id, before, default);
        VerifyTree(id, after, default);
        return use(current.Registration, before, Tree(id, before), after, Tree(id, after),
            current.Number, current.ProfileRevision ?? 1);
    }

    public RepositoryHistoryMetadata HistoryMetadata(string id)
    {
        using var held = AcquireKnownSourceLock(id);
        var record = RequireRecord(id);
        var revisions = ConfigurationHistory(record);
        var current = EffectiveConfiguration(record);
        var state = ReadState(id, current.Registration, current.Number);
        var snapshots = state?.History.ToArray() ?? [];
        var selected = CurrentSnapshot(state, current.Number);
        return new(current, revisions, snapshots.Select(snapshot =>
        {
            var config = revisions.SingleOrDefault(row => SnapshotBelongsTo(snapshot, record, row.Number));
            return new RepositorySnapshotHistoryItem(snapshot, config?.Number,
                current.Registration.Active && config?.Number == current.Number && IsSnapshotBoundTo(snapshot, current.Registration, current.Number));
        }).ToArray(), selected?.Id);
    }

    private RepositoryRegistration CurrentRegistration(string id) => Configuration(id).Registration;

    private IReadOnlyList<RegisteredRepositorySource> RegistrationRows()
    {
        var persisted = HasStoreState()
            ? _store.Read(state => state.RegisteredRepositorySources?.Values.OrderBy(row => row.Id, StringComparer.Ordinal).ToArray()
                ?? Array.Empty<RegisteredRepositorySource>())
            : Array.Empty<RegisteredRepositorySource>();
        var rows = persisted.ToDictionary(row => row.Id, StringComparer.Ordinal);
        foreach (var (id, registration) in _configured)
            rows.TryAdd(id, Baseline(registration));
        return rows.Values.OrderBy(row => row.Id, StringComparer.Ordinal).ToArray();
    }

    private RegisteredRepositorySource RequireRecord(string id)
    {
        ValidateId(id);
        if (HasStoreState())
        {
            var persisted = _store.Read(state => state.RegisteredRepositorySources?.GetValueOrDefault(id));
            if (persisted is not null) return persisted;
        }
        return Baseline(SeedRegistration(id));
    }

    private RepositoryRegistration SeedRegistration(string id) => _configured.TryGetValue(id, out var registration)
        ? registration : throw new InvalidDataException("No existe el repositorio en el cat\u00e1logo.");

    private RepositoryRegistrationRevision StateConfiguration(WorkspaceState state, string id)
    {
        var row = state.RegisteredRepositorySources?.GetValueOrDefault(id);
        return row is null ? EffectiveConfiguration(Baseline(SeedRegistration(id))) : EffectiveConfiguration(row);
    }

    private static RepositoryRegistrationRevision EffectiveConfiguration(RegisteredRepositorySource source)
    {
        var current = ConfigurationHistory(source)[^1];
        var profile = ProfileHistory(source)[^1];
        return current with { Registration = current.Registration with { Profile = profile.Profile }, ProfileRevision = profile.Number };
    }

    private static IReadOnlyList<RepositoryProfileRevision> ProfileHistory(RegisteredRepositorySource source)
    {
        if (source.ProfileHistory is { Count: > 0 }) return source.ProfileHistory;
        var initial = NormalizeLegacyUnknownProfile(ConfigurationHistory(source)[0].Registration.Profile);
        var request = Wire.Hash(Wire.Encode(new { source.Id, initial.Fingerprint, kind = "repository-profile-initial/1" }));
        var operation = new Guid(Convert.FromHexString(request[..32]));
        if (operation == Guid.Empty) operation = new Guid("00000000-0000-0000-0000-000000000001");
        return [new RepositoryProfileRevision(1, source.RegisteredUtc, RepositoryProfileMaintenanceAction.Initial,
            "Perfil inicial heredado", operation, request, initial)];
    }

    // Keep the exact legacy object and its fingerprint in persisted/history paths. The sentinel's
    // placeholder values are masked only by ProfileUnknowns when producing a view.
    private static AnalysisProfile NormalizeLegacyUnknownProfile(AnalysisProfile profile) => profile;

    private static bool SameExceptProfile(RepositoryRegistration left, RepositoryRegistration right) =>
        Wire.Encode(left) == Wire.Encode(right with { Profile = left.Profile });

    public static bool IsUnknownProfile(AnalysisProfile? profile) => profile is null
        || profile.Name == "perfil-desconocido"
            && (profile.LanguageVersion is null or "unknown")
            && (profile.SchemaVersion is null or "unknown");

    public static IReadOnlyList<string> ProfileUnknowns(AnalysisProfile? profile) => IsUnknownProfile(profile)
        ? ["versión de lenguaje", "codificación", "esquema", "PROPATH", "defines"]
        : profile!.Unknowns();

    private static IReadOnlyList<RepositoryRegistrationRevision> ConfigurationHistory(RegisteredRepositorySource source)
    {
        if (source.History is { Count: > 0 }) return source.History;
        var registration = source.Registration;
        var request = Wire.Hash(Wire.Encode(registration));
        var operation = new Guid(Convert.FromHexString(request[..32]));
        if (operation == Guid.Empty) operation = new Guid("00000000-0000-0000-0000-000000000001");
        return [new RepositoryRegistrationRevision(1, source.RegisteredUtc, RepositoryMaintenanceAction.Register,
            "Configuraci\u00f3n inicial", operation, request, registration)];
    }

    private static RegisteredRepositorySource Baseline(RepositoryRegistration registration, DateTimeOffset? registeredUtc = null)
    {
        var timestamp = registeredUtc ?? DateTimeOffset.UnixEpoch;
        var source = new RegisteredRepositorySource(registration.Id, registration, timestamp);
        var history = ConfigurationHistory(source);
        return source with { History = history.ToList() };
    }

    private bool SnapshotBelongsTo(RepositorySnapshot snapshot, RepositoryRegistration registration, int revision) =>
        SnapshotBelongsTo(snapshot, RequireRecord(registration.Id), revision);

    private static bool SnapshotBelongsTo(RepositorySnapshot snapshot, RegisteredRepositorySource source, int revision)
    {
        if (snapshot.ConfigurationRevision != revision) return false;
        var sourceRevision = ConfigurationHistory(source).SingleOrDefault(row => row.Number == revision);
        if (sourceRevision is null) return false;
        if (snapshot.ProfileRevision is not { } profileRevision)
            return snapshot.ProfileId is null && snapshot.TreeDirectory is null
                && snapshot.Id == SnapshotId(sourceRevision.Registration, revision, snapshot.Commit, snapshot.ManifestSha256);
        var profile = ProfileHistory(source).SingleOrDefault(row => row.Number == profileRevision);
        if (profile is null || snapshot.ProfileId != profile.Profile.Fingerprint) return false;
        if (profileRevision == 1)
            return snapshot.Id == SnapshotId(sourceRevision.Registration, revision, snapshot.Commit, snapshot.ManifestSha256);
        var registration = sourceRevision.Registration with { Profile = profile.Profile };
        return snapshot.Id == SnapshotId(registration, revision, profileRevision, profile.Profile, snapshot.Commit,
            snapshot.ManifestSha256);
    }

    private bool IsSnapshotBoundTo(RepositorySnapshot snapshot, RepositoryRegistration registration, int revision) =>
        SnapshotBelongsTo(snapshot, RequireRecord(registration.Id), revision);

    private static RepositorySnapshot? CurrentSnapshot(RepositorySourceState? state, int? configurationRevision)
    {
        if (state is null) return null;
        if (state.CurrentSnapshotId is { } selectedId)
        {
            var selected = state.History.SingleOrDefault(snapshot => snapshot.Id == selectedId);
            Wire.Require(selected is not null
                && (configurationRevision is null || selected.ConfigurationRevision == configurationRevision),
                "La publicación actual no pertenece a la revisión de origen esperada.");
            return selected;
        }
        return configurationRevision is null
            ? state.History.LastOrDefault()
            : state.History.LastOrDefault(snapshot => snapshot.ConfigurationRevision == configurationRevision);
    }

    private static bool SameSnapshotContent(RepositorySnapshot left, RepositorySnapshot right) =>
        left.Id == right.Id && left.Commit == right.Commit && left.ManifestSha256 == right.ManifestSha256
        && left.ConfigurationRevision == right.ConfigurationRevision
        && Wire.Encode(left.Files) == Wire.Encode(right.Files);

    private static string SnapshotId(RepositoryRegistration registration, int configurationRevision, string commit, string manifestSha256) =>
        configurationRevision == 1
            ? Wire.Id("repository-snapshot/1", Binding(registration, configurationRevision), commit, manifestSha256)
            : Wire.Id("repository-snapshot/2", Binding(registration, configurationRevision), commit, manifestSha256);

    private static string SnapshotId(RepositoryRegistration registration, int sourceRevision, int profileRevision,
        AnalysisProfile profile, string commit, string manifestSha256) => profileRevision == 1
        ? SnapshotId(registration, sourceRevision, commit, manifestSha256)
        : Wire.Id("repository-snapshot/3", Binding(registration with { Profile = profile }, sourceRevision),
            profileRevision.ToString(CultureInfo.InvariantCulture), profile.Fingerprint, commit, manifestSha256);

    private IDisposable AcquireSourceLock(string id, CancellationToken cancellation = default) => AcquireSourceLockCore(id, cancellation, true)
        ?? throw new InvalidOperationException("No se pudo adquirir el bloqueo de la fuente.");

    private IDisposable AcquireKnownSourceLock(string id)
    {
        _ = RequireRecord(id);
        return AcquireSourceLock(id);
    }

    private IDisposable? AcquireSourceLockCore(string id, CancellationToken cancellation, bool create)
    {
        ValidateId(id);
        if (!Directory.Exists(_sourceLockRoot))
        {
            if (!create) return null;
            Paths.NoLinks(_store.DirectoryPath);
            Directory.CreateDirectory(_store.DirectoryPath);
            Directory.CreateDirectory(_sourceLockRoot);
        }
        Paths.NoLinks(_sourceLockRoot);
        var path = Path.Combine(_sourceLockRoot, id + ".lock");
        Wire.Require(Paths.Within(path, _sourceLockRoot), "Ruta de bloqueo fuera del cat\u00e1logo.");
        if (File.Exists(path)) Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "El bloqueo no puede ser un enlace.");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(25); }
        }
    }

    private void ExpireChangePreviews()
    {
        foreach (var key in _changePreviews.Where(pair => pair.Value.Preview.ExpiresUtc <= DateTimeOffset.UtcNow)
                     .Select(pair => pair.Key).ToArray())
            _changePreviews.Remove(key);
    }

    public RepositoryRegistrationChangePreview PreviewMaintenance(string id, RepositoryRegistration candidate,
        RepositoryMaintenanceAction action, int expectedRevision, Guid operationId, string reason, string requestSha256)
    {
        candidate = NormalizeRegistration(candidate);
        _ = RequireRecord(id);
        using var held = AcquireSourceLock(id);
        var current = Configuration(id);
        ValidateMaintenanceRequest(candidate, action, reason, operationId, expectedRevision, requestSha256);
        lock (_previewGate)
        {
            ExpireChangePreviews();
            var applied = ConfigurationHistory(id).SingleOrDefault(row => row.OperationId == operationId);
            if (applied is not null)
            {
                Wire.Require(applied.RequestSha256 == requestSha256, "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                Wire.Require(applied.Number == current.Number && applied.PreviewId is not null,
                    "La operaci\u00f3n ya se aplic\u00f3 en una configuraci\u00f3n anterior; no se presentar\u00e1 como vigente.");
                Wire.Require(applied.Action == action && SameExceptProfile(applied.Registration, candidate)
                    && applied.Reason == reason, "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                return new(applied.PreviewId!, operationId, action, expectedRevision, applied.AtUtc,
                    applied.AtUtc.AddMinutes(15), applied.Reason, requestSha256, current.Registration, applied.Registration, true);
            }
            Wire.Require(expectedRevision == current.Number, "La configuraci\u00f3n cambi\u00f3. Actualiza el cat\u00e1logo antes de revisar otra vez.");
            ValidateMaintenanceChange(current.Registration, candidate, action);
            ValidateMaintenanceCapacity(current, action,
                ReadState(id, current.Registration, current.Number)?.History.Count ?? 0);
            var repeated = _changePreviews.Values.Select(x => x.Preview).SingleOrDefault(preview =>
                preview.Registration.Id == id && preview.OperationId == operationId);
            if (repeated is not null)
            {
                Wire.Require(repeated.RequestSha256 == requestSha256 && repeated.ExpectedRevision == expectedRevision,
                    "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                return repeated;
            }
            Wire.Require(_changePreviews.Count < 256, "Hay demasiados cambios pendientes; espera a que venzan o conf\u00edrmalos.");
            var now = DateTimeOffset.UtcNow;
            var preview = new RepositoryRegistrationChangePreview(Guid.NewGuid().ToString("N"), operationId, action,
                expectedRevision, now, now.AddMinutes(15), reason, requestSha256, current.Registration, candidate);
            _changePreviews.Add(preview.Id, (preview, null));
            return preview;
        }
    }

    public RepositoryRegistrationRevision ApplyMaintenance(string id, RepositoryRegistration candidate,
        RepositoryMaintenanceAction action, int expectedRevision, Guid operationId, string reason, string requestSha256,
        string previewId, CancellationToken cancellation = default)
    {
        candidate = NormalizeRegistration(candidate);
        _ = RequireRecord(id);
        using var held = AcquireSourceLock(id, cancellation);
        ValidateId(id);
        ValidateMaintenanceRequest(candidate, action, reason, operationId, expectedRevision, requestSha256);
        Wire.Require(previewId is { Length: 32 } && previewId.All(Uri.IsHexDigit), "Identificador de vista previa inv\u00e1lido.");
        RepositoryRegistrationChangePreview? preview;
        lock (_previewGate) preview = _changePreviews.TryGetValue(previewId, out var pending) ? pending.Preview : null;
        var appliedSuccessfully = false;
        try
        {
            var result = _store.Update(state =>
            {
                cancellation.ThrowIfCancellationRequested();
                var rows = state.RegisteredRepositorySources ??= new(StringComparer.Ordinal);
                var row = rows.GetValueOrDefault(id) ?? Baseline(SeedRegistration(id));
                ValidateRegisteredSource(row);
                var revisions = ConfigurationHistory(row);
                var current = revisions[^1];
                var profiles = ProfileHistory(row);
                var currentProfile = profiles[^1];
                var effectiveCurrent = current with
                {
                    Registration = current.Registration with { Profile = currentProfile.Profile },
                    ProfileRevision = currentProfile.Number
                };
                var replay = revisions.SingleOrDefault(entry => entry.OperationId == operationId);
                if (replay is not null)
                {
                    Wire.Require(replay.RequestSha256 == requestSha256,
                        "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                    Wire.Require(replay.Number == current.Number && replay.PreviewId == previewId,
                        "La operaci\u00f3n ya se aplic\u00f3 en una configuraci\u00f3n anterior; actualiza el cat\u00e1logo.");
                    return replay;
                }
                Wire.Require(current.Number == expectedRevision,
                    "La configuraci\u00f3n cambi\u00f3 desde la vista previa; actualiza el cat\u00e1logo.");
                ValidateMaintenanceChange(effectiveCurrent.Registration, candidate, action);
                ValidateMaintenanceCapacity(current, action,
                    state.RepositorySources?.GetValueOrDefault(id)?.History.Count ?? 0);
                Wire.Require(preview is not null && preview.Id == previewId && preview.OperationId == operationId
                    && preview.Action == action && preview.ExpectedRevision == expectedRevision
                    && preview.RequestSha256 == requestSha256 && Wire.Encode(preview.Registration) == Wire.Encode(candidate)
                    && Wire.Encode(preview.Current) == Wire.Encode(effectiveCurrent.Registration)
                    && preview.Reason == reason && preview.ExpiresUtc > DateTimeOffset.UtcNow,
                    "La vista previa venci\u00f3 o no coincide con los cambios; vuelve a revisarlos.");
                Wire.Require(_configured.TryGetValue(id, out var seed)
                    ? Wire.Encode(seed) == Wire.Encode(revisions[0].Registration)
                    : true, "La configuraci\u00f3n local inicial cambi\u00f3; conserva el historial y revisa el cat\u00e1logo.");
                var maxNextRevision = action == RepositoryMaintenanceAction.Retire
                    ? MaxConfigurationHistory : MaxConfigurationHistory - 1;
                Wire.Require(revisions.Count < maxNextRevision,
                    action == RepositoryMaintenanceAction.Retire
                        ? "El historial de configuraci\u00f3n alcanz\u00f3 su l\u00edmite."
                        : "Se reserva la \u00faltima revisi\u00f3n para poder retirar el repositorio.");
                var next = new RepositoryRegistrationRevision(expectedRevision + 1, DateTimeOffset.UtcNow, action,
                    reason, operationId, requestSha256, candidate, previewId, currentProfile.Number);
                rows[id] = new RegisteredRepositorySource(id, candidate, row.RegisteredUtc, [.. revisions, next])
                {
                    ProfileHistory = profiles.ToList()
                };
                if (state.RepositorySources?.GetValueOrDefault(id) is { } sourceState)
                {
                    RequireBinding(sourceState, current.Registration, current.Number);
                    state.RepositorySources[id] = sourceState with
                    {
                        RegistrationSha256 = Binding(candidate, next.Number),
                        Preview = null,
                        LastConfirmed = null,
                        CurrentSnapshotId = null
                    };
                }
                cancellation.ThrowIfCancellationRequested();
                return next;
            });
            appliedSuccessfully = true;
            return result;
        }
        finally
        {
            if (appliedSuccessfully && preview is not null && preview.OperationId == operationId && preview.RequestSha256 == requestSha256)
                lock (_previewGate) _changePreviews.Remove(previewId);
        }
    }

    public RepositoryProfileChangePreview PreviewProfile(string id, AnalysisProfile candidate, int expectedSourceRevision,
        int expectedProfileRevision, Guid operationId, string reason, string requestSha256)
    {
        candidate = NormalizeProfile(candidate);
        Wire.Require(requestSha256 == ProfileRequestHash(id, expectedSourceRevision, expectedProfileRevision,
                operationId, reason, candidate),
            "La huella de la solicitud de perfil no coincide con sus datos.");
        _ = RequireRecord(id);
        using var held = AcquireSourceLock(id);
        var currentSource = Configuration(id);
        var currentProfile = CurrentProfile(id);
        ValidateProfileRequest(candidate, expectedSourceRevision, expectedProfileRevision, operationId, reason, requestSha256);
        lock (_previewGate)
        {
            ExpireProfilePreviews();
            var applied = ProfileHistory(id).SingleOrDefault(row => row.OperationId == operationId);
            if (applied is not null)
            {
                Wire.Require(applied.RequestSha256 == requestSha256,
                    "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                Wire.Require(applied.Number == currentProfile.Number && applied.PreviewId is not null,
                    "La operaci\u00f3n de perfil ya se aplic\u00f3 en una revisi\u00f3n posterior.");
                Wire.Require(applied.Profile.Fingerprint == candidate.Fingerprint && applied.Reason == reason,
                    "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                return new(applied.PreviewId!, operationId, RepositoryProfileMaintenanceAction.ConfigureProfile,
                    expectedSourceRevision, expectedProfileRevision, applied.AtUtc, applied.AtUtc.AddMinutes(15),
                    applied.Reason, requestSha256, currentProfile.Profile, applied.Profile, true) { SourceId = id };
            }
            Wire.Require(expectedSourceRevision == currentSource.Number,
                "El origen cambi\u00f3. Actualiza el cat\u00e1logo antes de revisar el perfil.");
            ValidateProfileChange(currentSource, currentProfile, candidate, expectedSourceRevision,
                expectedProfileRevision, operationId, reason, requestSha256);
            var repeated = _profilePreviews.Values.Select(x => x.Preview).SingleOrDefault(preview =>
                preview.SourceId == id && preview.ExpectedSourceRevision == expectedSourceRevision && preview.OperationId == operationId
                    && preview.Current.Fingerprint == currentProfile.Profile.Fingerprint);
            if (repeated is not null)
            {
                Wire.Require(repeated.RequestSha256 == requestSha256 && repeated.ExpectedProfileRevision == expectedProfileRevision,
                    "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                return repeated;
            }
            Wire.Require(_profilePreviews.Count < 256,
                "Hay demasiados cambios de perfil pendientes; espera a que venzan o conf\u00edrmalos.");
            var now = DateTimeOffset.UtcNow;
            var preview = new RepositoryProfileChangePreview(Guid.NewGuid().ToString("N"), operationId,
                RepositoryProfileMaintenanceAction.ConfigureProfile, expectedSourceRevision, expectedProfileRevision,
                now, now.AddMinutes(15), reason, requestSha256, currentProfile.Profile, candidate) { SourceId = id };
            _profilePreviews.Add(preview.Id, (preview, null));
            return preview;
        }
    }

    public RepositoryProfileRevision ApplyProfile(string id, AnalysisProfile candidate, int expectedSourceRevision,
        int expectedProfileRevision, Guid operationId, string reason, string requestSha256, string previewId,
        CancellationToken cancellation = default)
    {
        candidate = NormalizeProfile(candidate);
        Wire.Require(requestSha256 == ProfileRequestHash(id, expectedSourceRevision, expectedProfileRevision,
                operationId, reason, candidate),
            "La huella de la solicitud de perfil no coincide con sus datos.");
        _ = RequireRecord(id);
        using var held = AcquireSourceLock(id, cancellation);
        ValidateProfileRequest(candidate, expectedSourceRevision, expectedProfileRevision, operationId, reason, requestSha256);
        Wire.Require(previewId is { Length: 32 } && previewId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
            "Identificador de vista previa de perfil inv\u00e1lido.");
        RepositoryProfileChangePreview? preview;
        lock (_previewGate) preview = _profilePreviews.TryGetValue(previewId, out var pending) ? pending.Preview : null;
        var appliedSuccessfully = false;
        try
        {
            var result = _store.Update(state =>
            {
                cancellation.ThrowIfCancellationRequested();
                var rows = state.RegisteredRepositorySources ??= new(StringComparer.Ordinal);
                var row = rows.GetValueOrDefault(id) ?? Baseline(SeedRegistration(id));
                ValidateRegisteredSource(row);
                var sourceRevisions = ConfigurationHistory(row);
                var currentSource = sourceRevisions[^1];
                var profiles = ProfileHistory(row);
                var currentProfile = profiles[^1];
                var replay = profiles.SingleOrDefault(entry => entry.OperationId == operationId);
                if (replay is not null)
                {
                    Wire.Require(replay.RequestSha256 == requestSha256,
                        "El identificador de operaci\u00f3n ya se us\u00f3 con otros datos.");
                    Wire.Require(replay.Number == currentProfile.Number && replay.PreviewId == previewId
                        && replay.Profile.Fingerprint == candidate.Fingerprint && replay.Reason == reason,
                        "La operaci\u00f3n de perfil ya se aplic\u00f3 en una revisi\u00f3n posterior.");
                    return replay;
                }
                Wire.Require(currentSource.Number == expectedSourceRevision,
                    "El origen cambi\u00f3 desde la vista previa; actualiza el cat\u00e1logo.");
                Wire.Require(currentProfile.Number == expectedProfileRevision,
                    "El perfil cambi\u00f3 desde la vista previa; actualiza el cat\u00e1logo.");
                Wire.Require(currentSource.Registration.Active,
                    "No se puede configurar un perfil en un repositorio retirado.");
                Wire.Require(candidate.Fingerprint != currentProfile.Profile.Fingerprint,
                    "El perfil no tiene cambios que aplicar.");
                Wire.Require(preview is not null && preview.Id == previewId && preview.OperationId == operationId
                    && preview.SourceId == id
                    && preview.Action == RepositoryProfileMaintenanceAction.ConfigureProfile
                    && preview.ExpectedSourceRevision == expectedSourceRevision
                    && preview.ExpectedProfileRevision == expectedProfileRevision
                    && preview.RequestSha256 == requestSha256
                    && preview.Current.Fingerprint == currentProfile.Profile.Fingerprint
                    && preview.Profile.Fingerprint == candidate.Fingerprint && preview.Reason == reason
                    && preview.ExpiresUtc > DateTimeOffset.UtcNow,
                    "La vista previa de perfil venci\u00f3 o no coincide con el cambio; vuelve a revisarlo.");
                Wire.Require(currentProfile.Number < MaxConfigurationHistory,
                    "El historial de perfiles alcanz\u00f3 su l\u00edmite.");
                var next = new RepositoryProfileRevision(currentProfile.Number + 1, DateTimeOffset.UtcNow,
                    RepositoryProfileMaintenanceAction.ConfigureProfile, reason, operationId, requestSha256,
                    candidate, previewId);
                var source = row with { ProfileHistory = [.. profiles, next] };
                ValidateRegisteredSource(source);
                rows[id] = source;
                if (state.RepositorySources?.GetValueOrDefault(id) is { } sourceState)
                {
                    RequireBinding(sourceState, currentSource.Registration, currentSource.Number);
                    // Pending provider previews captured the old profile. Keep the tree and every published
                    // receipt intact, but discard that unconfirmed preview and force a fresh review.
                    state.RepositorySources[id] = sourceState with { Preview = null, LastConfirmed = null };
                }
                cancellation.ThrowIfCancellationRequested();
                return next;
            });
            appliedSuccessfully = true;
            return result;
        }
        finally
        {
            if (appliedSuccessfully && preview is not null && preview.OperationId == operationId
                && preview.RequestSha256 == requestSha256)
                lock (_previewGate) _profilePreviews.Remove(previewId);
        }
    }

    private void ExpireProfilePreviews()
    {
        foreach (var key in _profilePreviews.Where(pair => pair.Value.Preview.ExpiresUtc <= DateTimeOffset.UtcNow)
                     .Select(pair => pair.Key).ToArray())
            _profilePreviews.Remove(key);
    }

    public Task<RepositoryPreview> PreviewAsync(string id, CancellationToken cancellation = default) =>
        PreviewAsyncCore(id, null, cancellation);

    public Task<RepositoryPreview> PreviewAsync(string id, int expectedConfiguration, CancellationToken cancellation = default) =>
        PreviewAsyncCore(id, expectedConfiguration, cancellation);

    private async Task<RepositoryPreview> PreviewAsyncCore(string id, int? expectedConfiguration, CancellationToken cancellation)
    {
        var captured = Configuration(id);
        if (expectedConfiguration is not null)
            Wire.Require(captured.Number == expectedConfiguration, "La configuraci\u00f3n cambi\u00f3. Actualiza el cat\u00e1logo antes de sincronizar.");
        var registered = captured.Registration;
        var rawSourceConfiguration = ConfigurationHistory(id)[^1];
        var profileRevision = captured.ProfileRevision ?? CurrentProfile(id).Number;
        Wire.Require(registered.Active, "El repositorio est\u00e1 retirado del cat\u00e1logo.");
        var configured = registered.Source;
        var location = Validate(configured, _bitbucketServerInstances);
        Wire.Require(_handler is not null || _allowNetwork, "La sincronización de repositorios no está habilitada en esta instancia.");
        cancellation.ThrowIfCancellationRequested();
        var previous = ReadState(id, registered, captured.Number);
        var basis = CurrentSnapshot(previous, captured.Number);
        var secret = configured.Private ? _credentials?.Invoke(configured.CredentialReference!) : null;
        Wire.Require(!configured.Private || secret is { Length: >= 1 and <= 4096 } && secret.All(c =>
            char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '~' or '+' or '/' or '='),
            "La credencial de lectura configurada no está disponible.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        using var http = new RepositoryHttp(configured.Provider, _handler?.Invoke(configured.Provider), secret,
            location.BitbucketServerInstance);
        RepositoryDownload downloaded;
        try
        {
            downloaded = await (configured.Provider switch
            {
                RepositoryProvider.GitHub => GitHubRepositoryAdapter.DownloadAsync(configured, location.Owner, location.Name, http, token),
                RepositoryProvider.BitbucketCloud => BitbucketRepositoryAdapter.DownloadAsync(configured, location.Owner, location.Name, http, token),
                RepositoryProvider.GitLab => GitLabRepositoryAdapter.DownloadAsync(configured, location.Owner, location.Name, http, token),
                RepositoryProvider.BitbucketServerDataCenter => BitbucketServerRepositoryAdapter.DownloadAsync(
                    configured, location.Owner, location.Name, http, token),
                _ => throw new InvalidDataException("Proveedor de repositorio no admitido.")
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new InvalidOperationException("Se agotó el tiempo de sincronización de repositorio."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or FormatException or KeyNotFoundException)
        { throw new InvalidOperationException("El proveedor no entregó una revisión completa y verificable."); }

        Wire.Require(IsCommit(downloaded.Commit) && (configured.RefKind != RepositoryRefKind.Commit || configured.Revision == downloaded.Commit)
            && downloaded.Files.Count <= RepositoryHttp.MaxFiles, "La revisión no corresponde al commit fijado o excede el alcance.");
        var encodingName = NormalizeEncodingName(registered.Profile.EncodingName);
        Wire.Require(AblAnalyzer.TryEncoding(encodingName, out var contentEncoding), "Codificacion de repositorio no soportada.");
        var files = downloaded.Files.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        List<RepositoryFileStamp> stamps = [];
        foreach (var file in files)
        {
            cancellation.ThrowIfCancellationRequested();
            RepositoryHttp.RelativePath(file.Path);
            Wire.Require(RepositoryHttp.Include(file.Path) && seen.Add(file.Path) && file.Bytes.Length <= RepositoryHttp.MaxFileBytes
                && (total += file.Bytes.Length) <= RepositoryHttp.MaxTotalBytes, "Ruta repetida, formato o tamaño no admitido en el repositorio.");
            string text;
            var bom = AblAnalyzer.Bom(file.Bytes);
            Wire.Require(bom.Length == 0 || bom.CodePage == contentEncoding.CodePage, "BOM incompatible con la codificacion declarada.");
            try { text = contentEncoding.GetString(file.Bytes); }
            catch (DecoderFallbackException) { throw new InvalidOperationException("Un archivo del alcance no es texto valido en la codificacion declarada."); }
            Wire.Require(!text.Contains('\0') && !text.TrimStart('\uFEFF').StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal),
                "El alcance contiene un archivo binario o un puntero Git LFS.");
            stamps.Add(new(file.Path, Hash(file.Bytes), file.Bytes.Length));
        }
        var manifest = Wire.Hash(Wire.Encode(stamps));
        var snapshot = new RepositorySnapshot(SnapshotId(rawSourceConfiguration.Registration, captured.Number,
                profileRevision, registered.Profile, downloaded.Commit, manifest),
            downloaded.Commit, manifest, stamps, captured.Number)
        {
            ProfileRevision = profileRevision,
            ProfileId = registered.Profile.Fingerprint
        };
        if (previous?.History.SingleOrDefault(item => item.Id == snapshot.Id) is { } existing)
        {
            Wire.Require(SameSnapshotContent(existing, snapshot)
                && SnapshotBelongsTo(existing, RequireRecord(id), captured.Number),
                "El ID de snapshot ya existe con otro contenido o vínculo; no se publica la vista previa.");
            // Preserve the existing immutable snapshot and its tree location on a return to an old commit.
            snapshot = existing;
        }
        var changes = Changes(basis, snapshot);
        var preview = new RepositoryPreview(Wire.Id("repository-preview/3", Binding(registered, captured.Number),
                basis?.Id ?? "", snapshot.Id, Guid.NewGuid().ToString("N")),
            basis?.Id, snapshot, changes);
        using var held = AcquireSourceLock(id, cancellation);
        return _store.Update(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            var config = StateConfiguration(state, id);
            Wire.Require(config.Number == captured.Number && config.ProfileRevision == profileRevision
                && Wire.Encode(config.Registration) == Wire.Encode(registered)
                && config.Registration.Active, "La configuración cambió o se retiró durante la sincronización; no se publicó la vista previa.");
            var configRows = state.RegisteredRepositorySources ??= new(StringComparer.Ordinal);
            if (!configRows.ContainsKey(id))
            {
                Wire.Require(configRows.Count < 16, "El catálogo alcanzó su límite de repositorios.");
                configRows.Add(id, Baseline(rawSourceConfiguration.Registration));
            }
            var rows = state.RepositorySources ??= new(StringComparer.Ordinal);
            var current = rows.GetValueOrDefault(id) ?? new(Binding(rawSourceConfiguration.Registration, captured.Number), []);
            RequireBinding(current, rawSourceConfiguration.Registration, captured.Number);
            var currentBasis = CurrentSnapshot(current, captured.Number);
            Wire.Require(currentBasis?.Id == basis?.Id, "Cambió el snapshot base. Repite la vista previa.");
            Wire.Require(current.History.Count < MaxHistory || current.History.Any(item => item.Id == snapshot.Id),
                "El historial de este repositorio alcanzó su límite.");
            Materialize(id, snapshot, files, cancellation);
            cancellation.ThrowIfCancellationRequested();
            rows[id] = current with { Preview = preview, LastConfirmed = null };
            return preview;
        });
    }

    public RepositorySnapshot Confirm(string id, string previewSha256, CancellationToken cancellation = default,
        Action<RepositorySnapshot, string, CancellationToken>? prepare = null)
    {
        _ = RequireRecord(id);
        using var held = AcquireSourceLock(id, cancellation);
        var configuration = Configuration(id);
        var registered = configuration.Registration;
        Wire.Require(registered.Active, "El repositorio est\u00e1 retirado del cat\u00e1logo.");
        var pending = ReadState(id, registered, configuration.Number);
        Wire.Require(pending is not null && previewSha256 is { Length: 64 }, "No hay una vista previa para confirmar.");
        return _store.Update(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            var latestConfiguration = StateConfiguration(state, id);
            Wire.Require(latestConfiguration.Number == configuration.Number
                && Wire.Encode(latestConfiguration.Registration) == Wire.Encode(registered)
                && latestConfiguration.Registration.Active,
                "La configuraci\u00f3n cambi\u00f3 o se retir\u00f3; actualiza el cat\u00e1logo.");
            var configRows = state.RegisteredRepositorySources ??= new(StringComparer.Ordinal);
            if (!configRows.ContainsKey(id))
            {
                Wire.Require(configRows.Count < 16, "El catálogo alcanzó su límite de repositorios.");
                configRows.Add(id, Baseline(registered));
            }
            var registeredSource = configRows.GetValueOrDefault(id);
            Wire.Require(registeredSource is not null
                && registeredSource.Id == id
                && Wire.Encode(StateConfiguration(state, id).Registration) == Wire.Encode(registered),
                "El registro del repositorio cambió durante la confirmación.");
            var sourceBinding = StateSourceConfiguration(state, id);
            var current = state.RepositorySources?.GetValueOrDefault(id);
            Wire.Require(current is not null, "No hay una vista previa para confirmar.");
            RequireBinding(current, sourceBinding.Registration, configuration.Number);
            var currentPublication = CurrentSnapshot(current, configuration.Number);
            if (current.Preview is null && current.LastConfirmed == previewSha256
                && currentPublication is { } already)
            {
                VerifyTree(id, already, cancellation);
                return already;
            }
            var candidate = current.Preview;
            var currentBasis = currentPublication;
            Wire.Require(candidate is not null && candidate.PreviewSha256 == previewSha256
                && candidate.BaseSnapshotId == currentBasis?.Id
                && SnapshotBelongsTo(candidate.Snapshot, registeredSource, configuration.Number),
                "La confirmación no coincide con la vista previa vigente.");

            var existing = current.History.SingleOrDefault(snapshot => snapshot.Id == candidate.Snapshot.Id);
            if (existing is not null)
            {
                Wire.Require(SameSnapshotContent(existing, candidate.Snapshot)
                    && SnapshotBelongsTo(existing, registeredSource, configuration.Number),
                    "El ID de snapshot ya existe con otro contenido o vínculo; no se cambia la publicación actual.");
            }
            else
            {
                Wire.Require(current.History.Count < MaxHistory, "El historial alcanzó su límite.");
            }
            var publication = existing ?? candidate.Snapshot;
            VerifyTree(id, publication, cancellation);
            if (existing is null && prepare is not null)
            {
                prepare(publication, Tree(id, publication), cancellation);
                VerifyTree(id, publication, cancellation);
            }
            if (existing is null) current.History.Add(publication);
            cancellation.ThrowIfCancellationRequested();
            state.RepositorySources![id] = current with
            {
                Preview = null,
                LastConfirmed = previewSha256,
                CurrentSnapshotId = publication.Id
            };
            return publication;
        });
    }

    public IReadOnlyList<RepositorySnapshot> History(string id)
    {
        using var held = AcquireKnownSourceLock(id);
        var current = Configuration(id);
        return ReadState(id, current.Registration, current.Number)?.History.ToArray() ?? [];
    }

    public RepositoryRegistration AddRegistration(RepositoryRegistration registration)
    {
        registration = NormalizeRegistration(registration);
        ValidateRegistration(registration);
        Wire.Require(!_configured.ContainsKey(registration.Id) && _configured.Count < 16,
            "El identificador ya existe o el catálogo alcanzó su límite; conserva el historial y usa otro identificador.");
        using var held = AcquireSourceLock(registration.Id);
        var saved = Baseline(registration, DateTimeOffset.UtcNow);
        _store.Update(state =>
        {
            var rows = state.RegisteredRepositorySources ??= new(StringComparer.Ordinal);
            Wire.Require(!rows.ContainsKey(registration.Id), "El identificador ya fue registrado; la configuración es inmutable.");
            Wire.Require(rows.Count < 16, "El catálogo alcanzó su límite de repositorios.");
            rows.Add(registration.Id, saved);
            return true;
        });
        _configured.Add(registration.Id, registration);
        return registration;
    }

    public RepositorySnapshot Open(string id, string? snapshotId = null) => Open(id, snapshotId, default);

    private RepositorySnapshot Open(string id, string? snapshotId, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var held = AcquireKnownSourceLock(id);
        var configuration = Configuration(id);
        Wire.Require(configuration.Registration.Active, "El repositorio est\u00e1 retirado del cat\u00e1logo.");
        var current = ReadState(id, configuration.Registration, configuration.Number);
        var snapshot = snapshotId is null
            ? CurrentSnapshot(current, configuration.Number)
            : current?.History.SingleOrDefault(x => x.Id == snapshotId && x.ConfigurationRevision == configuration.Number);
        Wire.Require(snapshot is not null && IsSnapshotBoundTo(snapshot, configuration.Registration, configuration.Number),
            "El snapshot no está publicado para este repositorio.");
        VerifyTree(id, snapshot, cancellation);
        cancellation.ThrowIfCancellationRequested();
        return snapshot;
    }

    /// <summary>
    /// One file of the published copy of a repository, checked against its manifest without reading the rest of the tree.
    /// Null when the repository has no copy in use; without bytes when the copy does not have that file.
    /// </summary>
    public (string Commit, byte[]? Bytes)? ReadCurrentFile(string id, string path)
    {
        using var held = AcquireKnownSourceLock(id);
        var configuration = Configuration(id);
        if (!configuration.Registration.Active) return null;
        var snapshot = CurrentSnapshot(ReadState(id, configuration.Registration, configuration.Number), configuration.Number);
        if (snapshot is null || !IsSnapshotBoundTo(snapshot, configuration.Registration, configuration.Number)) return null;
        // The copy of a subfolder names its files from there; who works on the repository names them from its root.
        var folder = configuration.Registration.Source.Subfolder is { Length: > 0 } subfolder ? subfolder.Trim('/') + "/" : null;
        var inside = folder is not null && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? path[folder.Length..] : null;
        var stamp = snapshot.Files.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))
            ?? (inside is null ? null : snapshot.Files.FirstOrDefault(x => string.Equals(x.Path, inside, StringComparison.OrdinalIgnoreCase)));
        if (stamp is null) return (snapshot.Commit, null);
        var file = Path.Combine(Tree(id, snapshot), stamp.Path.Replace('/', Path.DirectorySeparatorChar));
        Paths.NoLinks(Path.GetDirectoryName(file)!);
        var info = new FileInfo(file);
        Wire.Require(info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length == stamp.Bytes, "Falta un archivo del árbol fijado.");
        var bytes = File.ReadAllBytes(file);
        Wire.Require(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) == stamp.Sha256, "Un archivo del árbol fijado cambió.");
        return (snapshot.Commit, bytes);
    }

    public string SnapshotRoot(string id, string snapshotId)
    {
        var snapshot = Open(id, snapshotId);
        return Tree(id, snapshot);
    }

    public (RepositorySnapshot Snapshot, string Root) OpenSnapshot(string id, string snapshotId, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotId);
        var snapshot = Open(id, snapshotId, cancellation);
        return (snapshot, Tree(id, snapshot));
    }

    private RepositoryRegistration RequireRegistration(string id)
    {
        var result = _configured.GetValueOrDefault(id);
        Wire.Require(result is { Active: true }, "El repositorio no está habilitado en el catálogo.");
        return result;
    }

    private RepositorySourceState? ReadState(string id, RepositoryRegistration registered, int configurationRevision)
    {
        if (!File.Exists(Path.Combine(_store.DirectoryPath, "workspace.json"))
            && !File.Exists(Path.Combine(_store.DirectoryPath, ".workspace.initialized"))) return null;
        return _store.Read(state =>
        {
            var row = state.RepositorySources?.GetValueOrDefault(id);
            if (row is not null)
            {
                var source = state.RegisteredRepositorySources?.GetValueOrDefault(id)
                    ?? Baseline(SeedRegistration(id));
                var origin = ConfigurationHistory(source).SingleOrDefault(revision => revision.Number == configurationRevision);
                Wire.Require(origin is not null
                    && Wire.Encode(registered with { Profile = origin.Registration.Profile }) == Wire.Encode(origin.Registration),
                    "La configuraci\u00f3n del origen cambi\u00f3; usa un identificador nuevo.");
                RequireBinding(row, origin.Registration, configurationRevision);
            }
            return row;
        });
    }

    private RepositoryRegistrationRevision StateSourceConfiguration(WorkspaceState state, string id)
    {
        var source = state.RegisteredRepositorySources?.GetValueOrDefault(id) ?? Baseline(SeedRegistration(id));
        return ConfigurationHistory(source)[^1];
    }

    private static string Binding(RepositoryRegistration entry, int revision) => revision == 1
        ? Wire.Id("repository-registration/1", Wire.Encode(entry))
        : Wire.Id("repository-registration/2", Wire.Encode(entry), revision.ToString(CultureInfo.InvariantCulture));
    private static void RequireBinding(RepositorySourceState state, RepositoryRegistration entry, int revision) =>
        Wire.Require(state.RegistrationSha256 == Binding(entry, revision), "Cambió la autorización del repositorio. Usa un identificador nuevo.");

    private string SourceRoot(string id) => Path.Combine(_repositoryRoot, id);
    private string Tree(string id, RepositorySnapshot snapshot) => PortableRepositoryRecovery.Resolve(_store.DirectoryPath,id,snapshot)??Path.Combine(SourceRoot(id),
        snapshot.TreeDirectory ?? (snapshot.ConfigurationRevision == 1 ? snapshot.Commit : snapshot.Id));

    private void Materialize(string id, RepositorySnapshot snapshot, List<RepositoryFile> files, CancellationToken token)
    {
        Wire.Require(!PortableRepositoryRecovery.IsMounted(_store.DirectoryPath),"No se rematerializan dependencias de un catálogo recuperado.");
        var root = SourceRoot(id);
        var destination = Tree(id, snapshot);
        Paths.NoLinks(destination);
        if (Directory.Exists(destination)) { VerifyTree(id, snapshot, token); return; }
        Directory.CreateDirectory(root);
        Wire.Require(Directory.EnumerateFileSystemEntries(root).Take(MaxStoredTrees).Count() < MaxStoredTrees,
            "La fuente alcanzó su límite de árboles locales.");
        var staging = Path.Combine(root, ".candidate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Paths.NoLinks(target);
            Wire.Require(Paths.Within(target, staging), "Ruta fuera del árbol de ensayo.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(file.Bytes);
            stream.Flush(flushToDisk: true);
        }
        token.ThrowIfCancellationRequested();
        Directory.Move(staging, destination);
        VerifyTree(id, snapshot, token);
    }

    private void VerifyTree(string id, RepositorySnapshot snapshot, CancellationToken token)
    {
        Wire.Require(IsCommit(snapshot.Commit) && snapshot.ManifestSha256 == Wire.Hash(Wire.Encode(snapshot.Files)),
            "El manifiesto del repositorio no es válido.");
        var mounted=PortableRepositoryRecovery.Resolve(_store.DirectoryPath,id,snapshot);if(mounted is not null)return;
        var root = Tree(id, snapshot);
        Paths.NoLinks(root);
        Wire.Require(Directory.Exists(root), "Falta el árbol del repositorio.");
        var expected = snapshot.Files.ToDictionary(x => x.Path, StringComparer.Ordinal);
        var found = 0;
        var entries = 0;
        Walk(root);
        Wire.Require(found == expected.Count, "Falta un archivo del árbol fijado.");

        void Walk(string directory)
        {
            foreach (var item in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                Wire.Require(++entries <= RepositoryHttp.MaxEntries, "El árbol local supera el límite.");
                var attributes = File.GetAttributes(item);
                Wire.Require(!attributes.HasFlag(FileAttributes.ReparsePoint), "El árbol contiene un enlace local.");
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    var prefix = Path.GetRelativePath(root, item).Replace(Path.DirectorySeparatorChar, '/') + "/";
                    Wire.Require(expected.Keys.Any(path => path.StartsWith(prefix, StringComparison.Ordinal)), "Directorio ajeno al árbol fijado.");
                    Walk(item);
                    continue;
                }
                var path = Path.GetRelativePath(root, item).Replace(Path.DirectorySeparatorChar, '/');
                Wire.Require(expected.TryGetValue(path, out var stamp), "Archivo ajeno al árbol fijado.");
                using var stream = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.Read);
                Wire.Require(stream.Length == stamp!.Bytes && Convert.ToHexStringLower(SHA256.HashData(stream)) == stamp.Sha256,
                    "Cambió un archivo del árbol fijado.");
                found++;
            }
        }
    }

    private static List<RepositoryChange> Changes(RepositorySnapshot? basis, RepositorySnapshot candidate)
    {
        var old = (basis?.Files ?? []).ToDictionary(x => x.Path, StringComparer.Ordinal);
        var next = candidate.Files.ToDictionary(x => x.Path, StringComparer.Ordinal);
        return old.Keys.Concat(next.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(path =>
        {
            if (!old.TryGetValue(path, out var before)) return new RepositoryChange(path, "Added");
            if (!next.TryGetValue(path, out var after)) return new RepositoryChange(path, "Removed");
            return before == after ? null : new RepositoryChange(path, "Changed");
        }).OfType<RepositoryChange>().ToList();
    }

    private static RepositorySourceLocation Validate(RepositorySourceSpec source,
        IReadOnlyList<string>? bitbucketServerInstances = null)
    {
        Wire.Require(source is not null && Enum.IsDefined(source.Provider) && Enum.IsDefined(source.RefKind)
            && source.Url is { Length: >= 1 and <= 2048 }
            && (source.Provider == RepositoryProvider.BitbucketServerDataCenter || source.Url.Length <= 250),
            "Proveedor o URL de repositorio inválida.");
        Wire.Require(source.Provider != RepositoryProvider.GitLab || !source.Private,
            "La integración GitLab.com admite solo proyectos públicos en este incremento.");
        RepositorySourceLocation location;
        if (source.Provider == RepositoryProvider.BitbucketServerDataCenter)
        {
            location = ValidateBitbucketServerSource(source.Url, bitbucketServerInstances);
        }
        else
        {
            var origin = source.Provider switch
            {
                RepositoryProvider.GitHub => "https://github.com/",
                RepositoryProvider.BitbucketCloud => "https://bitbucket.org/",
                RepositoryProvider.GitLab => "https://gitlab.com/",
                _ => throw new InvalidDataException("Proveedor de repositorio no admitido.")
            };
            Wire.Require(source.Url.StartsWith(origin, StringComparison.Ordinal), "Usa la URL HTTPS canónica del proveedor.");
            var parts = source.Url[origin.Length..].Split('/');
            Wire.Require((source.Provider == RepositoryProvider.GitLab ? parts.Length is >= 2 and <= 8 : parts.Length == 2)
                && parts.All(part => ValidRepositorySegment(part) && !part.EndsWith(".git", StringComparison.OrdinalIgnoreCase)),
                "La URL debe contener solo propietario y repositorio, sin credenciales.");
            location = source.Provider == RepositoryProvider.GitLab
                ? new(string.Join('/', parts[..^1]), parts[^1], null)
                : new(parts[0], parts[1], null);
        }
        Wire.Require(source.RefKind == RepositoryRefKind.Commit ? IsCommit(source.Revision)
            : source.Revision is { Length: >= 1 and <= 120 } && !source.Revision.Contains("..", StringComparison.Ordinal)
            && source.Revision.Split('/').All(part => part.Length > 0 && char.IsAsciiLetterOrDigit(part[0])
                && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !part.EndsWith('.')
                && !part.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)), "Rama, etiqueta o commit inválido.");
        if (source.Subfolder is not null) RepositoryHttp.RelativePath(source.Subfolder);
        Wire.Require(source.Private ? source.CredentialReference is { Length: >= 10 and <= 80 } reference
            && reference.StartsWith("RAG_REPO_", StringComparison.Ordinal)
            && reference.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_') : source.CredentialReference is null,
            "Los repositorios privados requieren una referencia separada de lectura.");
        return location;
    }

    private static RepositorySourceLocation ValidateBitbucketServerSource(string url,
        IReadOnlyList<string>? bitbucketServerInstances)
    {
        Wire.Require(url is { Length: >= 1 and <= 2048 } && !url.Any(char.IsControl)
            && !url.Contains('%') && !url.Contains('\\') && !url.Contains('?') && !url.Contains('#'),
            "La URL de Bitbucket Server debe ser canónica, sin codificación, query ni fragmento.");
        Wire.Require(url.StartsWith("https://", StringComparison.Ordinal),
            "Usa la URL HTTPS de Bitbucket Server sin credenciales, puerto ni slash final.");
        Wire.Require(Uri.TryCreate(url, UriKind.Absolute, out var parsedUri),
            "Usa una URL absoluta válida para Bitbucket Server.");
        var uri = parsedUri!;
        Wire.Require(uri.Scheme == Uri.UriSchemeHttps && uri.HostNameType == UriHostNameType.Dns
            && uri.IsDefaultPort && uri.UserInfo.Length == 0 && !url.EndsWith("/", StringComparison.Ordinal),
            "Usa la URL HTTPS de Bitbucket Server sin credenciales, puerto ni slash final.");
        var authorityEnd = url.IndexOf('/', "https://".Length);
        var rawAuthority = authorityEnd < 0 ? url["https://".Length..] : url["https://".Length..authorityEnd];
        Wire.Require(!rawAuthority.Contains(':') && rawAuthority.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'),
            "Bitbucket Server requiere un host DNS HTTPS sin puerto explícito.");
        var host = uri.IdnHost.ToLowerInvariant();
        var authority = "https://" + host;
        var path = uri.AbsolutePath;
        var rawPath = authorityEnd < 0 ? "" : url[authorityEnd..];
        Wire.Require(path.StartsWith("/", StringComparison.Ordinal) && !path.EndsWith("/", StringComparison.Ordinal)
            && string.Equals(path, rawPath, StringComparison.Ordinal),
            "La ruta de Bitbucket Server no puede contener un slash final.");

        var configuredInstances = bitbucketServerInstances ?? [InferBitbucketServerInstance(authority, path)];
        foreach (var baseUrl in configuredInstances)
        {
            var parsedBase = new Uri(baseUrl, UriKind.Absolute);
            var baseAuthority = "https://" + parsedBase.IdnHost.ToLowerInvariant();
            if (!string.Equals(authority, baseAuthority, StringComparison.Ordinal)) continue;
            var basePath = parsedBase.AbsolutePath == "/" ? "" : parsedBase.AbsolutePath;
            if (basePath.Length > 0 && !path.StartsWith(basePath + "/", StringComparison.Ordinal)) continue;
            var remainder = basePath.Length == 0 ? path[1..] : path[(basePath.Length + 1)..];
            var parts = remainder.Split('/');
            string project;
            string repository;
            if (parts.Length == 4 && parts[0] == "projects" && parts[2] == "repos"
                && ValidRepositorySegment(parts[1])
                && ValidRepositorySegment(parts[3])
                && !parts[3].EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                project = parts[1];
                repository = parts[3];
            }
            else if (parts.Length == 3 && parts[0] == "scm" && ValidRepositorySegment(parts[1])
                && parts[2].EndsWith(".git", StringComparison.OrdinalIgnoreCase)
                && ValidRepositorySegment(parts[2][..^4])
                && !parts[2][..^4].EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                project = parts[1];
                repository = parts[2][..^4];
            }
            else
            {
                continue;
            }
            var canonical = (basePath.Length == 0 ? authority : authority + basePath)
                + $"/projects/{project}/repos/{repository}";
            return new(project, repository, basePath.Length == 0 ? authority : authority + basePath)
            {
                CanonicalUrl = canonical
            };
        }
        throw new InvalidOperationException("La instancia Bitbucket Server no está en el allowlist administrado o la URL no tiene una ruta de repositorio admitida.");
    }

    private static bool ValidRepositorySegment(string value) => value is { Length: >= 1 and <= 100 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
        && !value.EndsWith('.') && value != "." && value != "..";

    private static string[] NormalizeBitbucketServerInstances(IReadOnlyList<string> instances)
    {
        Wire.Require(instances is { Count: <= 16 }, "El allowlist Bitbucket Server admite hasta 16 instancias.");
        var normalized = new List<string>(instances.Count);
        foreach (var value in instances)
        {
            Wire.Require(value is { Length: >= 1 and <= 512 } && !value.Any(char.IsControl)
                && !value.Contains('%') && !value.Contains('\\') && !value.Contains('?') && !value.Contains('#')
                && !value.EndsWith("/", StringComparison.Ordinal),
                "Una instancia Bitbucket Server del catálogo no es válida.");
            Wire.Require(value.StartsWith("https://", StringComparison.Ordinal),
                "Una instancia Bitbucket Server requiere una base HTTPS sin credenciales ni puerto.");
            Wire.Require(Uri.TryCreate(value, UriKind.Absolute, out var parsedUri),
                "Una instancia Bitbucket Server requiere una URL absoluta válida.");
            var uri = parsedUri!;
            Wire.Require(uri.Scheme == Uri.UriSchemeHttps && uri.HostNameType == UriHostNameType.Dns
                && uri.IsDefaultPort && uri.UserInfo.Length == 0,
                "Una instancia Bitbucket Server requiere una base HTTPS sin credenciales ni puerto.");
            var authorityEnd = value.IndexOf('/', "https://".Length);
            var rawAuthority = authorityEnd < 0 ? value["https://".Length..] : value["https://".Length..authorityEnd];
            Wire.Require(!rawAuthority.Contains(':') && rawAuthority.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'),
                "Una instancia Bitbucket Server requiere un host DNS sin puerto explícito.");
            var rawPath = authorityEnd < 0 ? "" : value[authorityEnd..];
            var path = uri.AbsolutePath == "/" ? "" : uri.AbsolutePath;
            Wire.Require(string.Equals(path, rawPath, StringComparison.Ordinal)
                && (path.Length == 0 || path.StartsWith("/", StringComparison.Ordinal)
                && path.Split('/').Skip(1).All(segment => segment.Length > 0 && ValidRepositorySegment(segment))),
                "El context path de Bitbucket Server contiene segmentos inválidos.");
            var canonical = "https://" + uri.IdnHost.ToLowerInvariant() + path;
            Wire.Require(normalized.All(existing => !string.Equals(existing, canonical, StringComparison.Ordinal)),
                "La configuración de instancias Bitbucket Server contiene una base repetida.");
            normalized.Add(canonical);
        }
        return normalized.Order(StringComparer.Ordinal).ToArray();
    }

    private static RepositoryRegistration NormalizeRegistration(RepositoryRegistration entry,
        IReadOnlyList<string>? bitbucketServerInstances)
    {
        ValidateRegistration(entry, bitbucketServerInstances);
        if (entry.Source.Provider != RepositoryProvider.BitbucketServerDataCenter) return entry;
        var location = ValidateBitbucketServerSource(entry.Source.Url, bitbucketServerInstances);
        return entry with { Source = entry.Source with { Url = location.CanonicalUrl! } };
    }

    private static string InferBitbucketServerInstance(string authority, string path)
    {
        var parts = path.TrimStart('/').Split('/');
        var suffixLength = parts.Length >= 4 && parts[^4] == "projects" && parts[^2] == "repos" ? 4
            : parts.Length >= 3 && parts[^3] == "scm" ? 3 : 0;
        Wire.Require(suffixLength > 0, "La URL de Bitbucket Server no contiene una ruta de repositorio admitida.");
        var contextPath = parts.Length == suffixLength ? "" : "/" + string.Join('/', parts[..^suffixLength]);
        return authority + contextPath;
    }

    private static void ValidateId(string? id) => Wire.Require(ValidId(id), "Identificador de repositorio inválido.");

    private static bool ValidId(string? id)
    {
        if (id is not { Length: >= 1 and <= 48 } || !char.IsAsciiLetterOrDigit(id[0])
            || !id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')) return false;
        var device = id.Split('.')[0];
        return device is not ("con" or "prn" or "aux" or "nul")
            && !(device.Length == 4 && (device.StartsWith("com", StringComparison.Ordinal) || device.StartsWith("lpt", StringComparison.Ordinal))
                && device[3] is >= '1' and <= '9');
    }

    public static string NormalizeEncodingName(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "windows-1252" or "cp1252" => "windows-1252",
        "utf-8" or "utf8" => "utf-8", "iso-8859-1" or "latin1" => "iso-8859-1", "us-ascii" or "ascii" => "us-ascii",
        _ => throw new InvalidOperationException("Selecciona explicitamente utf-8, windows-1252, iso-8859-1 o us-ascii; no se detecta ni se sustituye la codificacion.")
    };

    public static AnalysisProfile NormalizeProfile(AnalysisProfile profile)
    {
        Wire.Require(profile is not null, "Falta el perfil de an\u00e1lisis.");
        var encoding = NormalizeEncodingName(profile.EncodingName);
        var normalized = profile with { EncodingName = encoding };
        ValidateProfile(normalized);
        return normalized;
    }

    private static void ValidateProfile(AnalysisProfile profile)
    {
        Wire.Require(profile.Name is { Length: >= 1 and <= 120 } && profile.Name == profile.Name.Trim()
            && !profile.Name.Any(char.IsControl) && profile.Name != "perfil-desconocido",
            "Indica un nombre de perfil expl\u00edcito de hasta 120 caracteres.");
        Wire.Require(profile.EncodingName == NormalizeEncodingName(profile.EncodingName), "Codificacion de repositorio no canonica.");
        Wire.Require(profile.LanguageVersion is null || profile.LanguageVersion is { Length: >= 1 and <= 128 }
            && profile.LanguageVersion == profile.LanguageVersion.Trim() && !profile.LanguageVersion.Any(char.IsControl),
            "La versi\u00f3n de lenguaje admite null o hasta 128 caracteres.");
        Wire.Require(profile.SchemaVersion is null || profile.SchemaVersion is { Length: >= 1 and <= 128 }
            && profile.SchemaVersion == profile.SchemaVersion.Trim() && !profile.SchemaVersion.Any(char.IsControl),
            "La versi\u00f3n de esquema admite null o hasta 128 caracteres.");
        Wire.Require(profile.ProPath is null || profile.ProPath.Count <= 64 && profile.ProPath.All(path =>
            path is { Length: >= 1 and <= 512 } && (path == "." || Paths.SafeRelative(path) && !path.Contains(':'))),
            "PROPATH admite null o hasta 64 rutas relativas de 1 a 512 caracteres.");
        Wire.Require(profile.Defines is null || profile.Defines.Count <= 64 && profile.Defines.All(pair =>
            pair.Key is { Length: >= 1 and <= 128 } && !pair.Key.Any(char.IsControl)
            && pair.Value is { Length: <= 512 } && !pair.Value.Any(char.IsControl)),
            "Defines admite null o hasta 64 entradas con claves de 1 a 128 y valores de hasta 512 caracteres.");
    }

    private static void ValidateProfileRequest(AnalysisProfile candidate, int expectedSourceRevision,
        int expectedProfileRevision, Guid operationId, string reason, string requestSha256)
    {
        Wire.Require(expectedSourceRevision >= 1 && expectedProfileRevision >= 1 && operationId != Guid.Empty
            && IsSha256(requestSha256), "Revisi\u00f3n, operaci\u00f3n o huella de perfil inv\u00e1lida.");
        Wire.Require(reason is { Length: >= 3 and <= 500 } && reason == reason.Trim() && !reason.Any(char.IsControl),
            "Indica un motivo de entre 3 y 500 caracteres sin controles.");
        ValidateProfile(candidate);
    }

    private static void ValidateProfileChange(RepositoryRegistrationRevision source, RepositoryProfileRevision current,
        AnalysisProfile candidate, int expectedSourceRevision, int expectedProfileRevision, Guid operationId,
        string reason, string requestSha256)
    {
        ValidateProfileRequest(candidate, expectedSourceRevision, expectedProfileRevision, operationId, reason, requestSha256);
        Wire.Require(expectedSourceRevision == source.Number && expectedProfileRevision == current.Number,
            "El origen o el perfil cambi\u00f3; actualiza el cat\u00e1logo antes de revisarlo.");
        Wire.Require(source.Registration.Active, "No se puede configurar un perfil en un repositorio retirado.");
        Wire.Require(candidate.Fingerprint != current.Profile.Fingerprint,
            "El perfil no tiene cambios que aplicar.");
        Wire.Require(current.Number < MaxConfigurationHistory, "El historial de perfiles alcanz\u00f3 su l\u00edmite.");
    }

    public static void ValidateRegistration(RepositoryRegistration entry) => ValidateRegistration(entry, null);

    private static void ValidateRegistration(RepositoryRegistration entry, IReadOnlyList<string>? bitbucketServerInstances)
    {
        Wire.Require(entry is not null && ValidId(entry.Id) && entry.Title is { Length: >= 1 and <= 120 }
            && entry.Title == entry.Title.Trim() && !entry.Title.Any(char.IsControl) && entry.Profile is not null,
            "Registro de repositorio inválido.");
        _ = Validate(entry.Source, bitbucketServerInstances);
    }

    private static void ValidateMaintenanceRequest(RepositoryRegistration candidate, RepositoryMaintenanceAction action,
        string reason, Guid operationId, int expectedRevision, string requestSha256)
    {
        Wire.Require(candidate is not null, "Falta la configuraci\u00f3n del repositorio.");
        Wire.Require(action is RepositoryMaintenanceAction.Configure or RepositoryMaintenanceAction.Retire or RepositoryMaintenanceAction.Reactivate,
            "Acci\u00f3n de mantenimiento no admitida.");
        Wire.Require(expectedRevision >= 1 && operationId != Guid.Empty && IsSha256(requestSha256),
            "Revisi\u00f3n, operaci\u00f3n o huella de solicitud inv\u00e1lida.");
        Wire.Require(reason is { Length: >= 3 and <= 500 } && reason == reason.Trim() && !reason.Any(char.IsControl),
            "Indica un motivo de entre 3 y 500 caracteres sin controles.");
        ValidateRegistration(candidate);
    }

    private static void ValidateMaintenanceChange(RepositoryRegistration current, RepositoryRegistration candidate,
        RepositoryMaintenanceAction action)
    {
        Wire.Require(candidate.Id == current.Id, "El identificador del repositorio es inmutable.");
        Wire.Require(Wire.Encode(candidate.Profile) == Wire.Encode(current.Profile)
            && candidate.Source.Private == current.Source.Private
            && candidate.Source.CredentialReference == current.Source.CredentialReference,
            "El perfil y las referencias privadas no se pueden cambiar mediante mantenimiento.");
        switch (action)
        {
            case RepositoryMaintenanceAction.Configure:
                Wire.Require(current.Active && candidate.Active, "Solo puede editarse un repositorio activo.");
                Wire.Require(Wire.Encode(candidate) != Wire.Encode(current), "No hay cambios que aplicar.");
                break;
            case RepositoryMaintenanceAction.Retire:
                Wire.Require(current.Active && !candidate.Active
                    && Wire.Encode(current with { Active = false }) == Wire.Encode(candidate),
                    "Retirar solo cambia la vigencia del registro.");
                break;
            case RepositoryMaintenanceAction.Reactivate:
                Wire.Require(!current.Active && candidate.Active
                    && Wire.Encode(current with { Active = true }) == Wire.Encode(candidate),
                    "Reactivar conserva la configuraci\u00f3n retirada; ed\u00edtala despu\u00e9s de reactivar.");
                break;
            default:
                throw new InvalidDataException("Acci\u00f3n de mantenimiento no admitida.");
        }
    }

    private static void ValidateMaintenanceHistoryChange(RepositoryRegistration current, RepositoryRegistration candidate,
        RepositoryMaintenanceAction action)
    {
        Wire.Require(candidate.Id == current.Id, "El identificador del repositorio es inmutable.");
        switch (action)
        {
            case RepositoryMaintenanceAction.Configure:
                Wire.Require(current.Active && candidate.Active
                    && current.Source.Private == candidate.Source.Private
                    && current.Source.CredentialReference == candidate.Source.CredentialReference
                    && !SameExceptProfile(current, candidate),
                    "La revisi\u00f3n de origen contiene cambios no permitidos.");
                break;
            case RepositoryMaintenanceAction.Retire:
                Wire.Require(current.Active && !candidate.Active
                    && SameExceptProfile(current, candidate with { Active = true }),
                    "Retirar solo cambia la vigencia del registro.");
                break;
            case RepositoryMaintenanceAction.Reactivate:
                Wire.Require(!current.Active && candidate.Active
                    && SameExceptProfile(current, candidate with { Active = false }),
                    "Reactivar conserva la configuraci\u00f3n retirada; ed\u00edtala despu\u00e9s de reactivar.");
                break;
            default:
                throw new InvalidDataException("Acci\u00f3n de mantenimiento no admitida en el historial.");
        }
    }

    private static void ValidateMaintenanceCapacity(RepositoryRegistrationRevision current,
        RepositoryMaintenanceAction action, int snapshotCount)
    {
        if (action == RepositoryMaintenanceAction.Retire) return;
        Wire.Require(current.Number < MaxConfigurationHistory - 1,
            "Se reserva la \u00faltima revisi\u00f3n para poder retirar el repositorio.");
        Wire.Require(snapshotCount < MaxHistory,
            "El historial de snapshots est\u00e1 lleno; conserva la historia y registra otra fuente antes de cambiar el alcance.");
    }

    private static bool IsSha256(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static void ValidateRegisteredSource(RegisteredRepositorySource source)
    {
        Wire.Require(source is not null && source.Registration is not null && source.Id == source.Registration.Id
            && source.RegisteredUtc != default,
            "Registro persistido de repositorio inv\u00e1lido.");
        ValidateRegistration(source.Registration);
        var history = ConfigurationHistory(source);
        Wire.Require(history.Count is >= 1 and <= MaxConfigurationHistory, "El historial de configuraci\u00f3n excede su l\u00edmite.");
        var operationIds = new HashSet<Guid>();
        var previewIds = new HashSet<string>(StringComparer.Ordinal);
        RepositoryRegistrationRevision? previous = null;
        for (var index = 0; index < history.Count; index++)
        {
            var row = history[index];
            Wire.Require(row is not null && row.Number == index + 1 && row.AtUtc != default
                && (previous is null || row.AtUtc >= previous.AtUtc)
                && row.OperationId != Guid.Empty && operationIds.Add(row.OperationId)
                && IsSha256(row.RequestSha256) && row.Reason is { Length: >= 3 and <= 500 }
                && row.Reason == row.Reason.Trim() && !row.Reason.Any(char.IsControl)
                && row.Registration.Id == source.Id,
                "Historial de configuraci\u00f3n inconsistente.");
            ValidateRegistration(row.Registration);
            if (index == 0)
            {
                Wire.Require(row.Action == RepositoryMaintenanceAction.Register && row.PreviewId is null,
                    "La revisi\u00f3n inicial del repositorio es inv\u00e1lida.");
            }
            else
            {
                Wire.Require(row.Action != RepositoryMaintenanceAction.Register
                    && row.PreviewId is { Length: 32 } id && id.All(Uri.IsHexDigit) && previewIds.Add(id),
                    "Revisi\u00f3n de mantenimiento sin vista previa coherente.");
                ValidateMaintenanceHistoryChange(previous!.Registration, row.Registration, row.Action);
            }
            Wire.Require(row.ProfileRevision is null || row.ProfileRevision >= 1,
                "La revisi\u00f3n de perfil ligada al origen es inv\u00e1lida.");
            previous = row;
        }
        Wire.Require(Wire.Encode(previous!.Registration) == Wire.Encode(source.Registration),
            "El registro actual no coincide con el final de su historial.");
        Wire.Require(history.Count < MaxConfigurationHistory || !source.Registration.Active,
            "Una configuraci\u00f3n activa debe conservar una revisi\u00f3n disponible para retirarse.");

        var profiles = ProfileHistory(source);
        Wire.Require(profiles.Count is >= 1 and <= MaxConfigurationHistory
            && profiles[0].Number == 1 && profiles[0].Action == RepositoryProfileMaintenanceAction.Initial
            && profiles[0].AtUtc == source.RegisteredUtc && profiles[0].PreviewId is null
            && Wire.Encode(profiles[0].Profile) == Wire.Encode(history[0].Registration.Profile),
            "El perfil inicial no conserva la representaci\u00f3n de registro heredada.");
        var profileOperationIds = new HashSet<Guid>(operationIds);
        var profilePreviewIds = new HashSet<string>(StringComparer.Ordinal);
        RepositoryProfileRevision? previousProfile = null;
        for (var index = 0; index < profiles.Count; index++)
        {
            var profile = profiles[index];
            Wire.Require(profile is not null && profile.Number == index + 1 && profile.AtUtc != default
                && (previousProfile is null || profile.AtUtc >= previousProfile.AtUtc)
                && profile.OperationId != Guid.Empty && profileOperationIds.Add(profile.OperationId)
                && IsSha256(profile.RequestSha256) && profile.Reason is { Length: >= 3 and <= 500 }
                && profile.Reason == profile.Reason.Trim() && !profile.Reason.Any(char.IsControl),
                "Historial de perfiles inconsistente.");
            if (index == 0)
            {
                Wire.Require(profile.Action == RepositoryProfileMaintenanceAction.Initial && profile.PreviewId is null,
                    "La revisi\u00f3n inicial del perfil es inv\u00e1lida.");
            }
            else
            {
                Wire.Require(profile.Action == RepositoryProfileMaintenanceAction.ConfigureProfile
                    && profile.PreviewId is { Length: 32 } previewId && previewId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
                    && profilePreviewIds.Add(previewId), "Revisi\u00f3n de perfil sin vista previa coherente.");
                Wire.Require(Wire.Encode(NormalizeProfile(profile.Profile)) == Wire.Encode(profile.Profile),
                    "Un perfil confirmado debe conservar su forma de codificacion can\u00f3nica.");
            }
            previousProfile = profile;
        }
        foreach (var row in history.Where(row => row.ProfileRevision is not null))
        {
            var profile = profiles.SingleOrDefault(item => item.Number == row.ProfileRevision);
            Wire.Require(profile is not null && profile.Profile.Fingerprint == row.Registration.Profile.Fingerprint,
                "Una revisi\u00f3n de origen referencia un perfil distinto al historial confirmado.");
        }
    }

    public static void ValidateSourceStates(Dictionary<string, RepositorySourceState>? states,
        Dictionary<string, RegisteredRepositorySource>? registrations = null)
    {
        if (states is null) return;
        Wire.Require(states.Count <= 16, "El estado de repositorios supera su l\u00edmite.");
        foreach (var (id, state) in states)
        {
            Wire.Require(ValidId(id) && state is not null && IsSha256(state.RegistrationSha256)
                && state.History is not null && state.History.Count <= MaxHistory && state.History.All(snapshot => snapshot is not null)
                && state.History.Select(snapshot => snapshot.Id).Distinct(StringComparer.Ordinal).Count() == state.History.Count
                && (state.LastConfirmed is null || IsSha256(state.LastConfirmed))
                && (state.CurrentSnapshotId is null || IsSha256(state.CurrentSnapshotId)),
                "Estado de snapshots de repositorio inconsistente.");
            foreach (var snapshot in state.History) ValidateSnapshot(snapshot);
            RepositoryRegistrationRevision? currentConfiguration = null;
            if (registrations is not null && registrations.TryGetValue(id, out var registered))
            {
                ValidateRegisteredSource(registered);
                var revisions = ConfigurationHistory(registered);
                currentConfiguration = revisions[^1];
                Wire.Require(state.RegistrationSha256 == Binding(currentConfiguration.Registration, currentConfiguration.Number)
                    && state.History.All(snapshot => SnapshotBelongsTo(snapshot, registered, snapshot.ConfigurationRevision)),
                    "El estado de snapshots no coincide con el historial de configuraci\u00f3n.");
            }
            if (state.CurrentSnapshotId is not null)
            {
                var selected = state.History.SingleOrDefault(snapshot => snapshot.Id == state.CurrentSnapshotId);
                Wire.Require(selected is not null
                    && (currentConfiguration is null || selected.ConfigurationRevision == currentConfiguration.Number
                        && SnapshotBelongsTo(selected, registrations!.GetValueOrDefault(id)!, currentConfiguration.Number)),
                    "La publicación actual no coincide con el snapshot o la revisión de origen vigente.");
            }
            if (state.Preview is { } preview)
            {
                ValidateSnapshot(preview.Snapshot);
                Wire.Require(IsSha256(preview.PreviewSha256) && preview.Changes is not null
                    && preview.Changes.Count <= RepositoryHttp.MaxFiles
                    && preview.Changes.All(change => change is not null
                        && (change.Kind is "Added" or "Changed" or "Removed") && Paths.SafeRelative(change.Path)),
                    "Vista previa de repositorio inconsistente.");
                var currentBase = CurrentSnapshot(state, currentConfiguration?.Number);
                Wire.Require(preview.BaseSnapshotId == currentBase?.Id
                    && (currentConfiguration is null || currentConfiguration.Registration.Active
                        && SnapshotBelongsTo(preview.Snapshot, registrations![id], currentConfiguration.Number)),
                    "La vista previa no se basa en la configuraci\u00f3n y el snapshot actuales.");
            }
        }

        static void ValidateSnapshot(RepositorySnapshot snapshot)
        {
            Wire.Require(snapshot is not null && IsSha256(snapshot.Id) && IsCommit(snapshot.Commit)
                && IsSha256(snapshot.ManifestSha256) && snapshot.ConfigurationRevision >= 1
                && (snapshot.ProfileRevision is null && snapshot.ProfileId is null && snapshot.TreeDirectory is null
                    || snapshot.ProfileRevision is >= 1 && IsSha256(snapshot.ProfileId)
                        && (snapshot.TreeDirectory is null || snapshot.TreeDirectory == snapshot.Commit || IsSha256(snapshot.TreeDirectory)))
                && snapshot.Files is not null && snapshot.Files.Count <= RepositoryHttp.MaxFiles && snapshot.Files.All(file => file is not null)
                && snapshot.ManifestSha256 == Wire.Hash(Wire.Encode(snapshot.Files))
                && snapshot.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == snapshot.Files.Count,
                "Snapshot de repositorio inconsistente.");
            var total = 0;
            foreach (var file in snapshot.Files)
            {
                RepositoryHttp.RelativePath(file.Path);
                Wire.Require(IsSha256(file.Sha256) && file.Bytes >= 0 && file.Bytes <= RepositoryHttp.MaxFileBytes
                    && (total += file.Bytes) <= RepositoryHttp.MaxTotalBytes,
                    "Manifiesto de repositorio inconsistente.");
            }
        }
    }

    private bool HasStoreState() => File.Exists(Path.Combine(_store.DirectoryPath, "workspace.json"))
        || File.Exists(Path.Combine(_store.DirectoryPath, ".workspace.initialized"));

    private string ResolveRepositoryRoot(string? repositoryRoot)
    {
        var root = repositoryRoot is null ? Path.Combine(_store.DirectoryPath, "trees") : Paths.Full(repositoryRoot);
        var volume = Path.GetPathRoot(root);
        Wire.Require(Path.IsPathFullyQualified(root) && !root.StartsWith(@"\\", StringComparison.Ordinal)
            && volume is not null && root != volume && new DriveInfo(volume).DriveType != DriveType.Network,
            "La carpeta de árboles de repositorio debe ser local y concreta.");
        if (repositoryRoot is not null) Paths.Separate(root, _store.DirectoryPath);
        Paths.NoLinks(root);
        return root;
    }

    internal static bool IsCommit(string? value) => value is { Length: 40 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

internal sealed class RepositoryHttp : IDisposable
{
    internal const int MaxFiles = 128, MaxFileBytes = 262144, MaxTotalBytes = 4194304, MaxEntries = 4096;
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", "bin", "obj", "artifacts", ".rag-state" };
    private readonly HttpClient _client;
    private readonly Uri _origin;
    private int _requests;

    internal RepositoryHttp(RepositoryProvider provider, HttpMessageHandler? handler, string? secret,
        string? bitbucketServerInstance = null)
    {
        _origin = new(provider switch
        {
            RepositoryProvider.GitHub => "https://api.github.com/",
            RepositoryProvider.BitbucketCloud => "https://api.bitbucket.org/",
            RepositoryProvider.GitLab => "https://gitlab.com/api/v4/",
            RepositoryProvider.BitbucketServerDataCenter when bitbucketServerInstance is { Length: > 0 }
                => bitbucketServerInstance.TrimEnd('/') + "/rest/api/1.0/",
            _ => throw new InvalidDataException("Proveedor de repositorio no admitido.")
        });
        _client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Rag-Repository-Source/1");
        if (provider == RepositoryProvider.GitHub) _client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        if (secret is not null) _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
    }

    internal async Task<JsonDocument> JsonAsync(string relative, CancellationToken token) =>
        JsonDocument.Parse(await BytesAsync(relative, MaxTotalBytes, token).ConfigureAwait(false));

    internal async Task<byte[]> BytesAsync(string relative, int limit, CancellationToken token)
    {
        Wire.Require(relative is { Length: >= 1 and <= 2048 } && !relative.StartsWith('/') && !relative.Contains('\\')
            && !relative.Contains('#') && !relative.Any(char.IsControl)
            && Uri.TryCreate(_origin, relative, out var absolute) && absolute.Scheme == _origin.Scheme
            && absolute.Host == _origin.Host && absolute.IsDefaultPort && absolute.UserInfo.Length == 0
            && !Uri.TryCreate(relative, UriKind.Absolute, out _), "Destino ajeno a la API del proveedor.");
        Wire.Require(++_requests <= MaxEntries && limit is >= 0 and <= MaxTotalBytes, "Límite de solicitudes o bytes de repositorio.");
        using var response = await _client.GetAsync(new Uri(_origin, relative), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        Wire.Require(response.IsSuccessStatusCode && (int)response.StatusCode == 200, $"La API de repositorio devolvió HTTP {(int)response.StatusCode}.");
        Wire.Require(response.Content.Headers.ContentLength is null || response.Content.Headers.ContentLength <= limit,
            "El contenido remoto supera el presupuesto.");
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var copy = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) return copy.ToArray();
            Wire.Require(copy.Length + count <= limit, "El contenido remoto supera el presupuesto.");
            copy.Write(buffer, 0, count);
        }
    }

    internal static string Segment(string value) => Uri.EscapeDataString(value);
    internal static bool Include(string path) => !path.Split('/').SkipLast(1).Any(ExcludedDirectories.Contains)
        && Path.GetExtension(path).ToLowerInvariant() is ".p" or ".w" or ".cls" or ".i"
            or ".df" or ".pf" or ".md" or ".txt" or ".cs" or ".js" or ".ts" or ".py" or ".java" or ".sql" or ".json" or ".yaml" or ".yml";
    internal static string RelativePath(string path)
    {
        Wire.Require(path is { Length: >= 1 and <= 220 }, "Ruta de repositorio fuera de alcance.");
        var parts = path.Split('/');
        Wire.Require(parts.Length <= 16 && parts.All(part => part is { Length: >= 1 and <= 100 }
            && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ' ')
            && !part.StartsWith(' ') && !part.EndsWith(' ') && !part.EndsWith('.')
            && !part.Equals(".git", StringComparison.OrdinalIgnoreCase)
            && !ReservedName(part.Split('.')[0].ToUpperInvariant())), "Ruta de repositorio insegura o no portable.");
        return path;
    }
    private static bool ReservedName(string part) => part is "CON" or "PRN" or "AUX" or "NUL"
        || part is { Length: 4 } && (part.StartsWith("COM", StringComparison.Ordinal) || part.StartsWith("LPT", StringComparison.Ordinal))
        && char.IsAsciiDigit(part[3]);
    public void Dispose() => _client.Dispose();
}
