using System.Globalization;
using Rag.Core;

namespace Rag.Web;

internal enum CodeUploadMaintenanceAction { Rename, Retire, Reactivate, ConfigureProfile }

internal sealed record CodeUploadMaintenanceChangeInput(CodeUploadMaintenanceAction Action, int ExpectedRevision,
    Guid OperationId, string Reason, string? Title = null);
internal sealed record CodeUploadMaintenancePreviewInput(CodeUploadMaintenanceChangeInput Change,
    AnalysisProfile? Profile = null);
internal sealed record CodeUploadMaintenanceApplyInput(CodeUploadMaintenanceChangeInput Change, string PreviewId,
    AnalysisProfile? Profile = null);

internal sealed partial class CodeUploadStore
{
    private const int MaxConfigurationHistory = 128;

    public object PreviewMaintenance(string id, CodeUploadMaintenanceChangeInput change, AnalysisProfile? profile = null)
    {
        profile = ValidateMaintenanceChange(change, profile);
        ValidateId(id);
        RequireConfigured();
        Wire.Require(File.Exists(_catalogPath), "Fuente de código desconocida.");
        return Read<object>(catalog =>
        {
            var source = catalog.Sources.GetValueOrDefault(id);
            Wire.Require(source is not null, "Fuente de código desconocida.");

            var requestHash = MaintenanceRequestHash(id, change, profile);
            var prior = source!.Configurations.SingleOrDefault(row => row.OperationId == change.OperationId);
            if (prior is not null)
            {
                Wire.Require(prior.RequestSha256 == requestHash,
                    "El identificador de operación ya se usó con otros datos.");
                Wire.Require(prior.Number == source.ConfigurationRevision,
                    "La operación ya se aplicó en una configuración anterior; actualiza la fuente.");
                return new
                {
                    id = prior.PreviewId, sourceId = id, action = prior.Action,
                    expectedRevision = prior.Number - 1, revision = prior.Number, prior.Reason,
                    current = ConfigurationView(source), proposed = ConfigurationView(source),
                    revisionsPreserved = true, alreadyApplied = true
                };
            }

            Wire.Require(change.ExpectedRevision == source.ConfigurationRevision,
                "La configuración cambió; actualiza la fuente antes de previsualizar el mantenimiento.");
            var candidate = MaintenanceCandidate(source, change);
            if (change.Action == CodeUploadMaintenanceAction.ConfigureProfile)
                Wire.Require(profile!.Fingerprint != CurrentProfile(source).Fingerprint,
                    "El perfil propuesto no cambia; no hay mantenimiento que aplicar.");
            ValidateMaintenanceCapacity(source, change.Action);
            var previewId = MaintenancePreviewId(id, source, requestHash);
            return new
            {
                id = previewId, sourceId = id, action = change.Action, change.ExpectedRevision,
                revision = checked(change.ExpectedRevision + 1), change.Reason,
                current = ConfigurationView(source),
                proposed = ConfigurationView(source with
                {
                    Title = candidate.Title,
                    Active = candidate.Active,
                    ConfigurationRevision = change.ExpectedRevision + 1,
                    LastOperationId = change.OperationId
                }, profile ?? CurrentProfile(source), profile is not null || IsProfileExplicit(source)),
                revisionsPreserved = true, alreadyApplied = false
            };
        });
    }

    public object ApplyMaintenance(string id, CodeUploadMaintenanceChangeInput change, string previewId,
        AnalysisProfile? profile, CancellationToken token)
    {
        profile = ValidateMaintenanceChange(change, profile);
        ValidateId(id);
        RequireConfigured();
        Wire.Require(previewId is { Length: 32 } && previewId.All(Uri.IsHexDigit),
            "Confirma primero una vista previa válida del mantenimiento.");
        token.ThrowIfCancellationRequested();

        lock (_processLock)
        {
            using var held = AcquireLock(createDirectory: false);
            Wire.Require(File.Exists(_catalogPath), "Fuente de código desconocida.");
            var catalog = Load();
            var source = catalog.Sources.GetValueOrDefault(id);
            Wire.Require(source is not null, "Fuente de código desconocida.");
            var requestHash = MaintenanceRequestHash(id, change, profile);

            // A retry is acknowledged only while this exact operation is still the current configuration.
            var replay = source!.Configurations.SingleOrDefault(row => row.OperationId == change.OperationId);
            if (replay is not null)
            {
                Wire.Require(replay.RequestSha256 == requestHash && replay.PreviewId == previewId,
                    "La operación ya se aplicó con otros datos o una vista previa distinta.");
                Wire.Require(replay.Number == source.ConfigurationRevision
                    && source.LastOperationId == replay.OperationId,
                    "La operación ya se aplicó en una configuración anterior; actualiza la fuente.");
                return AppliedView(source, replay.Number);
            }

            Wire.Require(change.ExpectedRevision == source.ConfigurationRevision,
                "La configuración cambió desde la vista previa; actualiza la fuente y revísala otra vez.");
            var candidate = MaintenanceCandidate(source, change);
            if (change.Action == CodeUploadMaintenanceAction.ConfigureProfile)
                Wire.Require(profile!.Fingerprint != CurrentProfile(source).Fingerprint,
                    "El perfil propuesto no cambia; no hay mantenimiento que aplicar.");
            ValidateMaintenanceCapacity(source, change.Action);
            Wire.Require(previewId == MaintenancePreviewId(id, source, requestHash),
                "La vista previa venció o no coincide con el estado vigente; revísala otra vez.");
            token.ThrowIfCancellationRequested();

            var revision = checked(change.ExpectedRevision + 1);
            var row = new ConfigurationRow(revision, DateTimeOffset.UtcNow, change.Action, change.Reason,
                change.OperationId, requestHash, previewId, candidate.Title, candidate.Active) { Profile = profile };
            var updated = source with
            {
                Title = candidate.Title,
                Active = candidate.Active,
                ConfigurationRevision = revision,
                LastOperationId = change.OperationId,
                Configurations = [.. source.Configurations, row]
            };
            catalog.Sources[id] = updated;
            Save(catalog);
            return AppliedView(updated, revision);
        }
    }

    private static object AppliedView(SourceRow source, int applied) => new
    {
        source = ConfigurationView(source), applied, active = source.Active, historyRevision = applied
    };

    private static object ConfigurationView(SourceRow source, AnalysisProfile? profile = null, bool? profileConfigured = null)
    {
        profile ??= CurrentProfile(source);
        profileConfigured ??= IsProfileExplicit(source);
        return new
        {
            id = source.Id, title = source.Title, active = source.Active,
            configurationRevision = source.ConfigurationRevision, lastOperationId = source.LastOperationId,
            profileConfigured, profile, profileId = profile.Fingerprint, unknowns = profile.Unknowns()
        };
    }

    private static string MaintenanceRequestHash(string id, CodeUploadMaintenanceChangeInput change) =>
        Wire.Id("code-upload-maintenance-request/1", id, Wire.Encode(change));

    private static string MaintenanceRequestHash(string id, CodeUploadMaintenanceChangeInput change,
        AnalysisProfile? profile) => change.Action == CodeUploadMaintenanceAction.ConfigureProfile
            ? Wire.Id("code-upload-profile-maintenance-request/1", id, Wire.Encode(change), Wire.Encode(profile))
            : MaintenanceRequestHash(id, change);

    private static string MaintenancePreviewId(string id, SourceRow current, string requestHash) =>
        Wire.Id("code-upload-maintenance-preview/1", id, requestHash,
        current.ConfigurationRevision.ToString(CultureInfo.InvariantCulture), current.Title,
        current.Active ? "active" : "retired")[..32];

    private static string UploadPreviewId(string previewId, string sourceId, int configurationRevision) =>
        configurationRevision == 0 ? previewId
            : Wire.Id("code-upload-preview-configuration/1", sourceId, previewId,
                configurationRevision.ToString(CultureInfo.InvariantCulture));

    private static string PreviewId(string sourceId, RevisionRow row) => row.ConfigurationRevision is { } revision
        ? UploadPreviewId(row.PreviewId, sourceId, revision)
        : row.PreviewId;

    private static SourceRow MaintenanceCandidate(SourceRow source, CodeUploadMaintenanceChangeInput change)
    {
        switch (change.Action)
        {
            case CodeUploadMaintenanceAction.Rename:
                Wire.Require(source.Active, "Reactiva la fuente antes de renombrarla.");
                Wire.Require(change.Title is { Length: >= 1 and <= 120 } && change.Title == change.Title.Trim()
                    && change.Title.All(character => !char.IsControl(character)),
                    "Indica un nombre de 1 a 120 caracteres sin controles ni espacios externos.");
                Wire.Require(!string.Equals(source.Title, change.Title, StringComparison.Ordinal),
                    "El nombre ya coincide; no hay cambios que aplicar.");
                return source with { Title = change.Title };
            case CodeUploadMaintenanceAction.Retire:
                Wire.Require(source.Active && change.Title is null,
                    "Solo una fuente activa puede retirarse; la retirada solo cambia su vigencia.");
                return source with { Active = false };
            case CodeUploadMaintenanceAction.Reactivate:
                Wire.Require(!source.Active && change.Title is null,
                    "Solo una fuente retirada puede reactivarse; la reactivación conserva el nombre.");
                return source with { Active = true };
            case CodeUploadMaintenanceAction.ConfigureProfile:
                Wire.Require(source.Active && change.Title is null,
                    "Reactiva la fuente antes de configurar el perfil; el cambio no altera el nombre.");
                return source;
            default:
                throw new InvalidOperationException("Acción de mantenimiento no admitida.");
        }
    }

    private static AnalysisProfile? ValidateMaintenanceChange(CodeUploadMaintenanceChangeInput? change,
        AnalysisProfile? profile)
    {
        Wire.Require(change is not null && Enum.IsDefined(change.Action),
            "Indica una operación de mantenimiento válida.");
        Wire.Require(change!.ExpectedRevision is >= 0 and < MaxConfigurationHistory
            && change.OperationId != Guid.Empty
            && change.Reason is { Length: >= 3 and <= 500 } && change.Reason == change.Reason.Trim()
            && !change.Reason.Any(char.IsControl),
            "Indica una revisión, operación única y motivo válidos.");
        if (change.Action == CodeUploadMaintenanceAction.Rename)
            Wire.Require(change.Title is { Length: >= 1 and <= 120 } && change.Title == change.Title.Trim()
                && change.Title.All(character => !char.IsControl(character)), "Indica un nombre de hasta 120 caracteres.");
        else
            Wire.Require(change.Title is null, "La operación de mantenimiento no cambia el nombre de la fuente.");
        if (change.Action == CodeUploadMaintenanceAction.ConfigureProfile)
            return ValidateUploadProfile(profile);
        Wire.Require(profile is null, "El perfil solo se admite al configurar el perfil de análisis.");
        return null;
    }

    private static void ValidateMaintenanceCapacity(SourceRow source, CodeUploadMaintenanceAction action)
    {
        var limit = action == CodeUploadMaintenanceAction.Retire ? MaxConfigurationHistory : MaxConfigurationHistory - 1;
        Wire.Require(source.ConfigurationRevision < limit,
            action == CodeUploadMaintenanceAction.Retire
                ? "El historial de mantenimiento alcanzó su límite."
                : "Se reserva la última revisión para poder retirar la fuente.");
        Wire.Require(source.Configurations.Count < MaxConfigurationHistory,
            "El historial de mantenimiento alcanzó su límite.");
    }

    private static void ValidateConfigurationHistory(SourceRow source)
    {
        Wire.Require(source.ConfigurationRevision is >= 0 and <= MaxConfigurationHistory
            && source.Configurations is { Count: <= MaxConfigurationHistory },
            "El historial de mantenimiento de la carga es inválido.");
        if (source.ConfigurationRevision == 0)
        {
            Wire.Require(source.Configurations.Count == 0 && source.LastOperationId is null && source.Active,
                "La carga base no puede tener estado de mantenimiento sin historial.");
            return;
        }

        Wire.Require(source.Configurations.Count == source.ConfigurationRevision
            && source.LastOperationId == source.Configurations[^1].OperationId,
            "La revisión de mantenimiento no coincide con su historial.");
        var operationIds = new HashSet<Guid>();
        var previewIds = new HashSet<string>(StringComparer.Ordinal);
        ConfigurationRow? previous = null;
        var lastProfile = LegacyUploadProfile;
        foreach (var (row, index) in source.Configurations.Select((row, index) => (row, index)))
        {
            Wire.Require(row is not null && row.Number == index + 1 && row.AtUtc != default
                && (previous is null || row.AtUtc >= previous.AtUtc)
                && Enum.IsDefined(row.Action) && row.OperationId != Guid.Empty && operationIds.Add(row.OperationId)
                && row.Reason is { Length: >= 3 and <= 500 } && row.Reason == row.Reason.Trim()
                && !row.Reason.Any(char.IsControl) && row.PreviewId is { Length: 32 } && row.PreviewId.All(Uri.IsHexDigit)
                && previewIds.Add(row.PreviewId) && IsDigest(row.RequestSha256)
                && row.Title is { Length: >= 1 and <= 120 } && row.Title == row.Title.Trim()
                && !row.Title.Any(char.IsControl), "Fila de historial de mantenimiento inválida.");
            if (row.Action == CodeUploadMaintenanceAction.ConfigureProfile)
            {
                Wire.Require(row.Profile is not null, "La fila ConfigureProfile requiere un perfil.");
                var normalizedProfile = ValidateUploadProfile(row.Profile);
                Wire.Require(normalizedProfile.Fingerprint == row.Profile.Fingerprint
                    && normalizedProfile.EncodingName == row.Profile.EncodingName
                    && normalizedProfile.Name == row.Profile.Name,
                    "El perfil histórico no está normalizado.");
                Wire.Require(row.Profile.Fingerprint != lastProfile.Fingerprint,
                    "El historial no puede incluir una configuración de perfil sin cambio.");
                lastProfile = row.Profile;
            }
            else
                Wire.Require(row.Profile is null, "Solo ConfigureProfile puede cambiar el perfil.");
            var expected = new CodeUploadMaintenanceChangeInput(row.Action, row.Number - 1,
                row.OperationId, row.Reason, row.Action == CodeUploadMaintenanceAction.Rename ? row.Title : null);
            Wire.Require(row.RequestSha256 == MaintenanceRequestHash(source.Id, expected, row.Profile),
                "La huella de solicitud de mantenimiento no coincide con el historial.");
            if (previous is null)
            {
                Wire.Require((row.Action is CodeUploadMaintenanceAction.Rename or CodeUploadMaintenanceAction.Retire
                    or CodeUploadMaintenanceAction.ConfigureProfile)
                    && row.Active == (row.Action is CodeUploadMaintenanceAction.Rename or CodeUploadMaintenanceAction.ConfigureProfile),
                    "La primera transición de mantenimiento es inválida.");
            }
            else
            {
                var validTransition = row.Action switch
                {
                    CodeUploadMaintenanceAction.Rename => previous.Active && row.Active
                        && !string.Equals(previous.Title, row.Title, StringComparison.Ordinal),
                    CodeUploadMaintenanceAction.Retire => previous.Active && !row.Active && previous.Title == row.Title,
                    CodeUploadMaintenanceAction.Reactivate => !previous.Active && row.Active && previous.Title == row.Title,
                    CodeUploadMaintenanceAction.ConfigureProfile => previous.Active && row.Active && previous.Title == row.Title,
                    _ => false
                };
                Wire.Require(validTransition, "La transición de mantenimiento no coincide con el historial.");
            }
            previous = row;
        }
        Wire.Require(previous!.Title == source.Title && previous.Active == source.Active
            && previous.Number == source.ConfigurationRevision
            && (source.ConfigurationRevision < MaxConfigurationHistory || !source.Active),
            "El estado actual no coincide con el historial de mantenimiento.");
    }

    private static bool IsDigest(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
