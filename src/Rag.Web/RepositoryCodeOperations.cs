using System.Text;
using Rag.Core;

namespace Rag.Web;

internal sealed record RepositoryCodePreviewInput(string Url, RepositoryRefKind RefKind, string Revision, string? Subfolder);
internal sealed record RepositoryCodeConfirmInput(string PreviewSha256);
internal sealed record RepositoryRegistrationInput(string Id, string Title, RepositoryProvider Provider, string Url,
    RepositoryRefKind RefKind, string Revision, string? Subfolder, string? PreviewId, string? EncodingName = null);
internal sealed record RepositoryMaintenanceChangeInput(RepositoryMaintenanceAction Action, int ExpectedRevision,
    Guid OperationId, string Reason, string? Title = null, RepositoryProvider? Provider = null, string? Url = null,
    RepositoryRefKind? RefKind = null, string? Revision = null, string? Subfolder = null);
internal sealed record RepositoryMaintenancePreviewInput(RepositoryMaintenanceChangeInput Change);
internal sealed record RepositoryMaintenanceApplyInput(RepositoryMaintenanceChangeInput Change, string PreviewId);
internal sealed record RepositoryProfileChangeInput(RepositoryProfileMaintenanceAction Action, int ExpectedSourceRevision,
    int ExpectedProfileRevision, Guid OperationId, string Reason);
internal sealed record RepositoryProfilePreviewInput(RepositoryProfileChangeInput Change, AnalysisProfile Profile);
internal sealed record RepositoryProfileApplyInput(RepositoryProfileChangeInput Change, AnalysisProfile Profile, string PreviewId);

internal sealed class RepositoryCodeOperations
{
    private readonly string _analysisState;
    private readonly RepositorySourceCatalog _catalog;
    private readonly bool _fixtureMode;
    private readonly bool _synchronizationEnabled;
    private readonly object _registrationGate = new();
    private readonly Dictionary<string, (RepositoryRegistrationInput Input, RepositoryRegistration Registration, DateTimeOffset Expires)> _registrationPreviews = new(StringComparer.Ordinal);

    public RepositoryCodeOperations(string state, IReadOnlyList<RepositoryRegistration> registrations,
        Func<RepositoryProvider, HttpMessageHandler>? handler = null, bool allowNetwork = false,
        Func<string, string?>? credentials = null, string? repositoryRoot = null,
        IReadOnlyList<string>? bitbucketServerInstances = null)
    {
        _analysisState = Path.Combine(Paths.Full(state), "repository-analysis");
        foreach (var entry in registrations)
            CodeWorkbench.ValidateProfile(entry?.Profile);
        _fixtureMode = handler is not null;
        _synchronizationEnabled = allowNetwork;
        _catalog = new(state, registrations, handler, credentials ?? Environment.GetEnvironmentVariable, allowNetwork,
            repositoryRoot, bitbucketServerInstances);
    }

    public static RepositoryCodeOperations FromFile(string state, string path, bool allowNetwork, string? repositoryRoot = null)
    {
        Wire.Require(Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal),
            "El catálogo de repositorios requiere un archivo local absoluto.");
        path = Paths.Full(path);
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        var info = new FileInfo(path);
        Wire.Require(info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length is > 0 and <= 65536,
            "El catálogo de repositorios debe ser un JSON local de hasta 64 KiB.");
        var configuration = ReadConfiguration(File.ReadAllText(path, new UTF8Encoding(false, true)));
        return new(state, configuration.Registrations, allowNetwork: allowNetwork, repositoryRoot: repositoryRoot,
            bitbucketServerInstances: configuration.BitbucketServerInstances);
    }

    private static RepositorySourceCatalogConfiguration ReadConfiguration(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == System.Text.Json.JsonValueKind.Array)
            return new([], Wire.Decode<List<RepositoryRegistration>>(root.GetRawText()));

        Wire.Require(root.ValueKind == System.Text.Json.JsonValueKind.Object,
            "El catálogo debe ser un array de registros o un objeto administrado.");
        var properties = root.EnumerateObject().ToArray();
        Wire.Require(properties.Length == 2 && properties.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == 2
            && properties.All(x => x.Name is "bitbucketServerInstances" or "registrations"),
            "El objeto de catálogo solo admite bitbucketServerInstances y registrations.");
        var instances = root.TryGetProperty("bitbucketServerInstances", out var instanceRows)
            && instanceRows.ValueKind == System.Text.Json.JsonValueKind.Array
                ? instanceRows.EnumerateArray().Select(value => value.ValueKind == System.Text.Json.JsonValueKind.String
                    ? value.GetString()! : throw new InvalidDataException("Una instancia Bitbucket Server debe ser texto."))
                    .ToList()
                : throw new InvalidDataException("El catálogo requiere bitbucketServerInstances como array.");
        var registrations = root.TryGetProperty("registrations", out var registrationRows)
            && registrationRows.ValueKind == System.Text.Json.JsonValueKind.Array
                ? Wire.Decode<List<RepositoryRegistration>>(registrationRows.GetRawText())
                : throw new InvalidDataException("El catálogo requiere registrations como array.");
        return new(instances, registrations);
    }

    public object PreviewRegistration(RepositoryRegistrationInput input)
    {
        var registration = ToRegistration(input);
        Wire.Require(_catalog.Registrations.All(existing => existing.Id != registration.Id),
            "El identificador ya existe; conserva la configuración previa y elige otro.");
        var previewId = Guid.NewGuid().ToString("N");
        lock (_registrationGate)
        {
            RemoveExpiredRegistrationPreviews();
            Wire.Require(_registrationPreviews.Count < 64, "Hay demasiadas revisiones de registro pendientes; espera su vencimiento.");
            _registrationPreviews.Add(previewId, (input with { PreviewId = null }, registration, DateTimeOffset.UtcNow.AddMinutes(15)));
        }
        return RegistrationPreviewView(previewId, registration);
    }

    public object ConfirmRegistration(RepositoryRegistrationInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var previewId = input.PreviewId;
        Wire.Require(previewId is { Length: 32 } && previewId.All(Uri.IsHexDigit),
            "Confirma primero la revisión vigente de registro.");
        (RepositoryRegistrationInput Input, RepositoryRegistration Registration, DateTimeOffset Expires) pending;
        lock (_registrationGate)
        {
            RemoveExpiredRegistrationPreviews();
            Wire.Require(_registrationPreviews.TryGetValue(previewId, out pending), "La revisión del registro venció; previsualízala otra vez.");
            Wire.Require(pending.Input == (input with { PreviewId = null }), "El registro cambió después de la revisión; previsualízalo otra vez.");
        }
        var registered = _catalog.AddRegistration(pending.Registration);
        lock (_registrationGate) _registrationPreviews.Remove(previewId);
        return new
        {
            configured = true,
            synchronizationEnabled = _synchronizationEnabled,
            source = SourceView(registered, 1, profileRevision: 1)
        };
    }

    private static object RegistrationPreviewView(string previewId, RepositoryRegistration registration) => new
    {
        previewId, id = registration.Id, title = registration.Title, provider = registration.Source.Provider,
        url = registration.Source.Url, refKind = registration.Source.RefKind, revision = registration.Source.Revision,
        subfolder = registration.Source.Subfolder, encodingName = registration.Profile.EncodingName
    };

    private RepositoryRegistration ToRegistration(RepositoryRegistrationInput input)
    {
        Wire.Require(input is not null && input.PreviewId is null && Enum.IsDefined(input.Provider)
            && Enum.IsDefined(input.RefKind), "Registro de repositorio incompleto.");
        var profile = new AnalysisProfile
        {
            Name = "perfil-inicial-codificacion",
            LanguageVersion = null,
            EncodingName = RepositorySourceCatalog.NormalizeEncodingName(input.EncodingName),
            SchemaVersion = null,
            ProPath = null,
            Defines = null
        };
        var registration = new RepositoryRegistration(input.Id, input.Title,
            new(input.Provider, input.Url, input.RefKind, input.Revision, input.Subfolder), profile);
        return _catalog.NormalizeRegistration(registration);
    }

    private void RemoveExpiredRegistrationPreviews()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in _registrationPreviews.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
            _registrationPreviews.Remove(key);
    }

    /// <summary>El archivo en la copia publicada de cada repositorio activo; sin contenido si esa copia no lo tiene.</summary>
    public IEnumerable<(string Id, byte[]? Bytes)> CurrentFiles(string path, Func<string, bool> selected)
    {
        foreach (var id in _catalog.Configurations().Where(x => x.Registration.Active).Select(x => x.Registration.Id).Where(selected))
        {
            (string Commit, byte[]? Bytes)? file;
            try { file = _catalog.ReadCurrentFile(id, path); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { continue; }
            if (file is { } found) yield return (id, found.Bytes);
        }
    }

    public object List() => new
    {
        configured = true,
        synchronizationEnabled = _synchronizationEnabled,
        fixtureMode = _fixtureMode,
        bitbucketServerConfigured = _catalog.BitbucketServerInstances.Count > 0,
        bitbucketServerInstances = _catalog.BitbucketServerInstances,
        sources = _catalog.Configurations()
            .Select(revision => SourceView(revision.Registration, revision.Number, revision.OperationId, revision.ProfileRevision)).ToList()
    };

    private static object SourceView(RepositoryRegistration entry, int configurationRevision, Guid? lastOperationId = null,
        int? profileRevision = null) => new
    {
        entry.Id, entry.Title, entry.Active, configurationRevision, sourceRevision = configurationRevision,
        profileRevision = profileRevision ?? 1, lastOperationId,
        entry.Source.Provider, entry.Source.Url, entry.Source.RefKind, entry.Source.Revision, entry.Source.Subfolder,
        entry.Source.Private,
        profile = IsUnknownProfile(entry.Profile) ? null : entry.Profile,
        profileId = IsUnknownProfile(entry.Profile) ? null : entry.Profile.Fingerprint,
        profileConfigured = !IsUnknownProfile(entry.Profile),
        unknowns = RepositorySourceCatalog.ProfileUnknowns(entry.Profile),
        credentialReferenceConfigured = entry.Source.Private && !string.IsNullOrWhiteSpace(entry.Source.CredentialReference)
    };

    public object PreviewMaintenance(string id, RepositoryMaintenanceChangeInput change)
    {
        ValidateChange(change);
        var current = _catalog.Configuration(id);
        var candidate = MaintenanceCandidate(current.Registration, change);
        var preview = _catalog.PreviewMaintenance(id, candidate, change.Action, change.ExpectedRevision,
            change.OperationId, change.Reason, MaintenanceHash(id, change));
        return new
        {
            preview.Id, sourceId = id, change.Action, change.ExpectedRevision,
            revision = checked(change.ExpectedRevision + 1), change.Reason,
            current = SourceView(current.Registration, current.Number, profileRevision: current.ProfileRevision),
            proposed = SourceView(candidate, checked(change.ExpectedRevision + 1), profileRevision: current.ProfileRevision),
            snapshotsPreserved = true, requiresResync = true
        };
    }

    public object ApplyMaintenance(string id, RepositoryMaintenanceChangeInput change, string previewId, CancellationToken token)
    {
        ValidateChange(change);
        Wire.Require(previewId is { Length: 32 } && previewId.All(Uri.IsHexDigit),
            "Confirma primero una revisión válida del mantenimiento.");
        var current = _catalog.Configuration(id);
        var candidate = MaintenanceCandidate(current.Registration, change);
        var applied = _catalog.ApplyMaintenance(id, candidate, change.Action, change.ExpectedRevision,
            change.OperationId, change.Reason, MaintenanceHash(id, change), previewId, token);
        return new
        {
            source = SourceView(applied.Registration, applied.Number, applied.OperationId, applied.ProfileRevision), applied = applied.Number,
            active = applied.Registration.Active, historyRevision = applied.Number
        };
    }

    public object PreviewProfile(string id, RepositoryProfileChangeInput change, AnalysisProfile profile)
    {
        ValidateProfileChange(change, profile);
        var current = _catalog.Configuration(id);
        var candidate = RepositorySourceCatalog.NormalizeProfile(profile);
        var requestHash = RepositorySourceCatalog.ProfileRequestHash(id, change.ExpectedSourceRevision,
            change.ExpectedProfileRevision, change.OperationId, change.Reason, candidate);
        var preview = _catalog.PreviewProfile(id, candidate, change.ExpectedSourceRevision,
            change.ExpectedProfileRevision, change.OperationId, change.Reason, requestHash);
        return new
        {
            previewId = preview.Id, sourceId = id, action = preview.Action,
            expectedSourceRevision = preview.ExpectedSourceRevision, expectedProfileRevision = preview.ExpectedProfileRevision,
            sourceRevision = preview.ExpectedSourceRevision, profileRevision = checked(preview.ExpectedProfileRevision + 1),
            proposedProfileRevision = checked(preview.ExpectedProfileRevision + 1), preview.CreatedUtc, preview.ExpiresUtc,
            preview.OperationId, preview.Reason, requestSha256 = preview.RequestSha256,
            current = IsUnknownProfile(preview.Current) ? null : preview.Current,
            currentProfileId = IsUnknownProfile(preview.Current) ? null : preview.Current.Fingerprint,
            currentUnknowns = RepositorySourceCatalog.ProfileUnknowns(preview.Current),
            proposed = preview.Profile, profileId = preview.Profile.Fingerprint,
            unknowns = RepositorySourceCatalog.ProfileUnknowns(preview.Profile), alreadyApplied = preview.AlreadyApplied,
            originUnchanged = true, snapshotsPreserved = true, requiresResync = false,
            requiresLocalInventory = true, requiresReinventory = true, analysisCurrent = false
        };
    }

    public object ApplyProfile(string id, RepositoryProfileChangeInput change, AnalysisProfile profile, string previewId,
        CancellationToken token)
    {
        ValidateProfileChange(change, profile);
        var candidate = RepositorySourceCatalog.NormalizeProfile(profile);
        var requestHash = RepositorySourceCatalog.ProfileRequestHash(id, change.ExpectedSourceRevision,
            change.ExpectedProfileRevision, change.OperationId, change.Reason, candidate);
        var applied = _catalog.ApplyProfile(id, candidate, change.ExpectedSourceRevision, change.ExpectedProfileRevision,
            change.OperationId, change.Reason, requestHash, previewId, token);
        return new
        {
            sourceId = id, applied = true, sourceRevision = change.ExpectedSourceRevision,
            profileRevision = applied.Number, action = applied.Action, applied.AtUtc, applied.OperationId, applied.Reason,
            profile = applied.Profile, profileId = applied.Profile.Fingerprint,
            unknowns = RepositorySourceCatalog.ProfileUnknowns(applied.Profile), configured = true,
            originUnchanged = true, snapshotsPreserved = true, requiresResync = false,
            requiresLocalInventory = true, requiresReinventory = true, analysisCurrent = false
        };
    }

    private static void ValidateProfileChange(RepositoryProfileChangeInput? change, AnalysisProfile? profile)
    {
        Wire.Require(change is not null && change.Action == RepositoryProfileMaintenanceAction.ConfigureProfile
            && change.ExpectedSourceRevision is > 0 and < 128 && change.ExpectedProfileRevision is > 0 and < 128
            && change.OperationId != Guid.Empty && change.Reason is { Length: >= 3 and <= 500 }
            && change.Reason == change.Reason.Trim() && !change.Reason.Any(char.IsControl),
            "Indica una configuración de perfil, ambas revisiones vigentes, una operación única y un motivo de 3 a 500 caracteres.");
        _ = RepositorySourceCatalog.NormalizeProfile(profile!);
    }

    private static string MaintenanceHash(string id, RepositoryMaintenanceChangeInput change) =>
        Wire.Id("repository-maintenance-request/1", id, Wire.Encode(change));

    private static void ValidateChange(RepositoryMaintenanceChangeInput? change)
    {
        Wire.Require(change is not null && change.Action is (RepositoryMaintenanceAction.Configure
            or RepositoryMaintenanceAction.Retire or RepositoryMaintenanceAction.Reactivate),
            "Indica una operación de mantenimiento válida.");
        Wire.Require(change.ExpectedRevision is > 0 and < 128 && change.OperationId != Guid.Empty
            && change.Reason is { Length: >= 3 and <= 500 } && change.Reason == change.Reason.Trim()
            && !change.Reason.Any(char.IsControl), "Indica la revisión vigente, una operación única y un motivo de 3 a 500 caracteres.");
    }

    private RepositoryRegistration MaintenanceCandidate(RepositoryRegistration current, RepositoryMaintenanceChangeInput change)
    {
        if (change.Action == RepositoryMaintenanceAction.Configure)
        {
            Wire.Require(change.Title is not null && change.Url is not null && change.Revision is not null
                && change.Provider is { } provider && Enum.IsDefined(provider)
                && change.RefKind is { } refKind && Enum.IsDefined(refKind), "Completa los campos de configuración.");
            var candidate = current with
            {
                Title = change.Title,
                Source = current.Source with { Provider = change.Provider.Value, Url = change.Url,
                    RefKind = change.RefKind.Value, Revision = change.Revision, Subfolder = change.Subfolder }
            };
            return _catalog.NormalizeRegistration(candidate);
        }
        Wire.Require(change.Title is null && change.Provider is null && change.Url is null && change.RefKind is null
            && change.Revision is null && change.Subfolder is null, "La retirada o reactivación no modifica la configuración de origen.");
        return current with { Active = change.Action == RepositoryMaintenanceAction.Reactivate };
    }

    public Task<RepositoryPreview> PreviewAsync(string id, RepositoryCodePreviewInput input, CancellationToken token)
    {
        var configuration = _catalog.Configuration(id);
        var entry = configuration.Registration;
        Wire.Require(input.Url == entry.Source.Url && input.RefKind == entry.Source.RefKind
            && input.Revision == entry.Source.Revision && input.Subfolder == entry.Source.Subfolder,
            "La URL, referencia o subcarpeta no coincide con el alcance autorizado.");
        return _catalog.PreviewAsync(id, configuration.Number, token);
    }

    public RepositorySnapshot Confirm(string id, RepositoryCodeConfirmInput input, CancellationToken token)
    {
        var current = _catalog.Configuration(id);
        var entry = current.Registration;
        var currentProfile = _catalog.CurrentProfile(id);
        var repositoryConfiguration = Configuration(entry, "", current.Number, currentProfile.Number);
        Action<RepositorySnapshot, string, CancellationToken>? prepare = IsUnknownProfile(entry.Profile) ? null
            : (snapshot, root, cancellation) =>
            {
                var context = repositoryConfiguration with { RepositorySnapshotId = snapshot.Id };
                new CodeWorkbench(_analysisState, root, entry.Profile, profileExplicit: true,
                    repositoryConfiguration: context).PrepareRepository(snapshot, entry.Profile, cancellation);
            };
        return _catalog.Confirm(id, input.PreviewSha256, token, prepare);
    }

    private static bool IsUnknownProfile(AnalysisProfile profile) => RepositorySourceCatalog.IsUnknownProfile(profile);

    public object History(string id)
    {
        var history = _catalog.HistoryMetadata(id);
        var current = history.Current;
        var profileRevisions = _catalog.ProfileHistory(id);
        var currentProfile = profileRevisions[^1];
        var configured = !IsUnknownProfile(currentProfile.Profile);
        return new
        {
            id, currentRevision = current.Number, sourceRevision = current.Number,
            currentSnapshotId = history.CurrentSnapshotId,
            profileRevision = currentProfile.Number, active = current.Registration.Active,
            profileConfigured = configured,
            profile = configured ? currentProfile.Profile : null,
            profileId = configured ? currentProfile.Profile.Fingerprint : null,
            unknowns = RepositorySourceCatalog.ProfileUnknowns(currentProfile.Profile),
            revisions = history.Revisions.Reverse().Select(row => new
            {
                row.Number, row.AtUtc, row.Action, row.Reason, row.OperationId, row.Registration.Title, row.Registration.Active,
                row.Registration.Source.Provider, row.Registration.Source.Url, row.Registration.Source.RefKind,
                row.Registration.Source.Revision, row.Registration.Source.Subfolder
            }),
            profileRevisions = profileRevisions.Reverse().Select(row => new
            {
                row.Number, row.AtUtc, row.Action, row.Reason, row.OperationId,
                profile = IsUnknownProfile(row.Profile) ? null : row.Profile,
                profileId = IsUnknownProfile(row.Profile) ? null : row.Profile.Fingerprint,
                configured = !IsUnknownProfile(row.Profile),
                unknowns = RepositorySourceCatalog.ProfileUnknowns(row.Profile)
            }),
            snapshots = history.Snapshots.Reverse().Select(row =>
            {
                var published = _catalog.ProfileForSnapshot(id, row.Snapshot);
                var publishedConfigured = !IsUnknownProfile(published.Profile);
                var publishedProfileId = publishedConfigured ? published.Profile.Fingerprint : null;
                var profileMatches = publishedProfileId is not null && publishedProfileId == (configured ? currentProfile.Profile.Fingerprint : null);
                var analysisCurrent = row.Usable && publishedConfigured && configured
                    && published.Number == currentProfile.Number && publishedProfileId == currentProfile.Profile.Fingerprint;
                return new
                {
                    row.Snapshot.Id, row.Snapshot.Commit, row.Snapshot.ManifestSha256, row.Snapshot.Files,
                    isCurrent = row.Snapshot.Id == history.CurrentSnapshotId,
                    row.ConfigurationRevision, sourceRevision = row.ConfigurationRevision,
                    profileRevision = published.Number,
                    profileId = publishedProfileId,
                    profile = publishedConfigured ? published.Profile : null,
                    unknowns = RepositorySourceCatalog.ProfileUnknowns(published.Profile),
                    treeDirectory = row.Snapshot.TreeDirectory,
                    row.Usable,
                    profileMatchesConfigured = profileMatches,
                    analysisCurrent,
                    staleReason = !row.Usable ? "source-revision-changed"
                        : !publishedConfigured || !configured ? "profile-unconfirmed"
                        : published.Number != currentProfile.Number ? "profile-revision-changed"
                        : publishedProfileId != currentProfile.Profile.Fingerprint ? "profile-changed" : null
                };
            })
        };
    }

    public CodeInventoryPreviewResult PreviewInventory(string id, string repositorySnapshotId, int sourceRevision,
        int profileRevision, CodeInventoryInput input, CancellationToken cancellation)
    {
        Wire.Require(input.Profile is null && input.PreviewId is null,
            "El inventario del repositorio usa el perfil vigente y no acepta un perfil o previewId alternativo.");
        return _catalog.UseSnapshot(id, repositorySnapshotId, sourceRevision, profileRevision,
            (entry, snapshot, root, currentSourceRevision, currentProfileRevision) =>
            {
                Wire.Require(!IsUnknownProfile(entry.Profile), "Configura primero un perfil explícito en Mantenimientos.");
                var current = Configuration(entry, snapshot.Id, currentSourceRevision, currentProfileRevision);
                var workbench = new CodeWorkbench(_analysisState, root, entry.Profile, true, current);
                return workbench.PreviewInventory(input with { Profile = entry.Profile }, cancellation);
            });
    }

    public CodeInventoryResult Inventory(string id, string repositorySnapshotId, int sourceRevision,
        int profileRevision, CodeInventoryInput input, CancellationToken cancellation)
    {
        Wire.Require(input.Profile is null,
            "El inventario del repositorio usa el perfil vigente; no admite un perfil alternativo en el cuerpo.");
        Wire.Require(input.PreviewId is { Length: 64 } previewId && previewId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
            "Genera y revisa una vista previa del inventario local.");
        return _catalog.UseSnapshot(id, repositorySnapshotId, sourceRevision, profileRevision,
            (entry, snapshot, root, currentSourceRevision, currentProfileRevision) =>
            {
                Wire.Require(!IsUnknownProfile(entry.Profile), "Configura primero un perfil explícito en Mantenimientos.");
                var current = Configuration(entry, snapshot.Id, currentSourceRevision, currentProfileRevision);
                var workbench = new CodeWorkbench(_analysisState, root, entry.Profile, true, current);
                var committed = workbench.Inventory(input with { Profile = entry.Profile }, cancellation);
                return committed with { RepositorySnapshotId = snapshot.Id, SourceRevision = currentSourceRevision,
                    ProfileRevision = currentProfileRevision, ProfileId = entry.Profile.Fingerprint };
            });
    }

    public object CitationDiff(string id, string beforeId, string afterId, int? limit, CancellationToken cancellation,
        int? expectedSourceRevision = null, int? expectedProfileRevision = null)
    {
        Wire.Require(SnapshotId(beforeId) && SnapshotId(afterId) && beforeId != afterId,
            "Indica dos revisiones publicadas distintas para comparar sus citas.");
        return _catalog.UseSnapshotPair(id, beforeId, afterId, expectedSourceRevision, expectedProfileRevision,
            (registration, before, beforeRoot, after, afterRoot, sourceRevision, profileRevision) =>
        {
            cancellation.ThrowIfCancellationRequested();
            var currentProfile = _catalog.CurrentProfile(id);
            var latestConfiguration = Configuration(registration, beforeId, sourceRevision, profileRevision);
            var beforePublishedProfile = _catalog.ProfileForSnapshot(id, before);
            var afterPublishedProfile = _catalog.ProfileForSnapshot(id, after);
            var beforeContext = new RepositoryAnalysisContext(id, before.Id, before.ConfigurationRevision,
                beforePublishedProfile.Number, beforePublishedProfile.Profile.Fingerprint);
            var afterContext = new RepositoryAnalysisContext(id, after.Id, after.ConfigurationRevision,
                afterPublishedProfile.Number, afterPublishedProfile.Profile.Fingerprint);
            var earlier = new CodeWorkbench(_analysisState, beforeRoot, currentProfile.Profile,
                !IsUnknownProfile(currentProfile.Profile), latestConfiguration, beforeContext);
            var laterConfiguration = latestConfiguration with { RepositorySnapshotId = afterId };
            var later = new CodeWorkbench(_analysisState, afterRoot, currentProfile.Profile,
                !IsUnknownProfile(currentProfile.Profile), laterConfiguration, afterContext);
            return limit is { } count
                ? CodeWorkbench.CompareRepositoryCitations(earlier, before, beforePublishedProfile, sourceRevision,
                    profileRevision, later, after, afterPublishedProfile, sourceRevision, profileRevision, cancellation, count)
                : CodeWorkbench.CompareRepositoryCitations(earlier, before, beforePublishedProfile, sourceRevision,
                    profileRevision, later, after, afterPublishedProfile, sourceRevision, profileRevision, cancellation);
        });

        static bool SnapshotId(string value) => value.Length == 64
            && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    public object Catalog(string id, string snapshotId, int? expectedSourceRevision = null, int? expectedProfileRevision = null) =>
        _catalog.UseSnapshot(id, snapshotId, expectedSourceRevision, expectedProfileRevision,
            (entry, snapshot, root, number, profileRevision) =>
            {
                var current = Configuration(entry, snapshotId, number, profileRevision);
                var published = _catalog.ProfileForSnapshot(id, snapshot);
                return new CodeWorkbench(_analysisState, root, entry.Profile,
                    !IsUnknownProfile(entry.Profile), current,
                    repositoryReadContext: new(snapshot, published.Number, published.Profile.Fingerprint))
                    .Catalog(current, entry.Source, snapshot.Commit);
            });

    public T Use<T>(string id, string snapshotId, int? expectedSourceRevision, int? expectedProfileRevision,
        Func<CodeWorkbench, CodeSourceRevision, T> action) =>
        _catalog.UseSnapshot(id, snapshotId, expectedSourceRevision, expectedProfileRevision,
            (entry, snapshot, root, number, profileRevision) =>
            {
                var current = Configuration(entry, snapshotId, number, profileRevision);
                var published = _catalog.ProfileForSnapshot(id, snapshot);
                return action(new CodeWorkbench(_analysisState, root, entry.Profile,
                    !IsUnknownProfile(entry.Profile), current,
                    repositoryReadContext: new(snapshot, published.Number, published.Profile.Fingerprint)), current);
            });

    public T Use<T>(string id, string snapshotId, int? expectedConfiguration, Func<CodeWorkbench, CodeSourceRevision, T> action) =>
        Use(id, snapshotId, expectedConfiguration, null, action);

    private static CodeSourceRevision Configuration(RepositoryRegistration entry, string snapshotId, int sourceRevision,
        int profileRevision) => new(Guid.Empty, snapshotId, sourceRevision, DateTimeOffset.UnixEpoch, entry.Title, true, entry.Profile)
    {
        AnalysisProfileExplicit = !IsUnknownProfile(entry.Profile),
        RepositorySourceId = entry.Id,
        RepositorySnapshotId = snapshotId,
        RepositorySourceRevision = sourceRevision,
        RepositoryProfileRevision = profileRevision,
        RepositoryProfileId = IsUnknownProfile(entry.Profile) ? null : entry.Profile.Fingerprint
    };
}
