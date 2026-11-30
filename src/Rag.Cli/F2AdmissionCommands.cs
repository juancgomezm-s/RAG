using Rag.Core;

namespace Rag.Cli;

public sealed record F2AdmissionSpec(string CampaignId, string HeldOutSampleKey, string ReferenceSha256,
    bool RealOpenEdgeDeclared, string OpenEdgeVersion, string ProfileConfigurationSha256, string ReproducibleConfiguration,
    bool IndependentCustodianDeclared, string CustodianDeclaration, string? Version = null);

public sealed record F2AdmissionCheck(string Item, string Status, string Detail);
public sealed record F2AdmissionReport(string Version, string CampaignId, string HeldOutSampleKey, string ReferenceSha256,
    string Disposition, bool ReadOnly, bool ReservedReferenceRead, bool AuthorizesExecution, bool AcceptsF2,
    List<F2AdmissionCheck> Checks, List<string> Limits);

public static partial class Program
{
    private static F2AdmissionReport BuildF2Admission(Workspace workspace, F2AdmissionSpec spec)
    {
        var version = spec.Version ?? "f2-admission/2";
        Wire.Require(version is "f2-admission/1" or "f2-admission/2", "Versión de admisión desconocida.");
        var checks = new List<F2AdmissionCheck>();
        void Add(string item, bool met, string detail) => checks.Add(new(item, met ? "DeclaredOrMatched" : "MissingOrUnverified", detail));

        var campaignOverview = workspace.ShowCampaign(spec.CampaignId);
        var campaign = campaignOverview.Campaign;
        Add("campaign-current", campaignOverview.Current, campaignOverview.Current ? "La campaña corresponde a protocolos vigentes." : "La campaña está obsoleta.");
        var sample = campaign.Samples.SingleOrDefault(x => x.Key == spec.HeldOutSampleKey);
        Add("held-out-sample", sample is not null && campaign.Spec.Samples.Any(x => x.Key == spec.HeldOutSampleKey && x.Role == "HeldOut"),
            sample is null ? "La clave indicada no está en el manifiesto." : "La clave existe en el manifiesto de campaña.");
        Add("held-out-separation", sample is { InventoryPartial: false } && campaign.Samples.All(x => x.Key == sample.Key
            || (x.CorpusSha256 != sample.CorpusSha256 && x.ReferenceSha256 != sample.ReferenceSha256)),
            "El inventario reservado debe estar completo y sus huellas deben diferir de las otras muestras.");
        if (version == "f2-admission/2")
        {
            var validHeld = sample is not null && campaign.Spec.Samples.Any(x => x.Key == sample.Key && x.Role == "HeldOut");
            var snapshots = campaign.Samples.Select(x => (Manifest: x, Snapshot: workspace.GetSnapshot(x.SnapshotId))).ToList();
            var incomplete = snapshots.Any(x => x.Manifest.InventoryPartial || x.Manifest.IncludedUnits == 0 || x.Snapshot.IsPartial
                || x.Snapshot.Entries.Any(e => !e.IsDirectory && (e.State is EntryState.Inaccesible or EntryState.Inestable
                    || e.State == EntryState.Incluida && (e.Sha256 is null || e.Bytes is null))));
            var matches = 0; var unresolved = 0;
            if (validHeld && !incomplete)
            {
                var heldFiles = snapshots.Single(x => x.Manifest.Key == sample!.Key).Snapshot.Entries
                    .Where(e => !e.IsDirectory && e.State == EntryState.Incluida).Select(e => (e.Sha256!, e.Bytes!.Value)).ToHashSet();
                var decisions = (campaignOverview.SharedFileDecisions ?? []).GroupBy(x => (x.Spec.HeldSampleKey, x.Spec.PreviousSampleKey, x.Spec.Sha256, x.Spec.Bytes))
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.RegisteredRevision).First().Spec.Decision);
                foreach (var other in snapshots.Where(x => x.Manifest.Key != sample!.Key))
                foreach (var file in other.Snapshot.Entries.Where(e => !e.IsDirectory && e.State == EntryState.Incluida)
                    .Select(e => (Sha256: e.Sha256!, Bytes: e.Bytes!.Value)).Distinct().Where(heldFiles.Contains))
                {
                    matches++;
                    if (!decisions.TryGetValue((sample!.Key, other.Manifest.Key, file.Sha256, file.Bytes), out var decision) || decision != "Accept") unresolved++;
                }
            }
            Add("held-out-file-overlap", validHeld && !incomplete && unresolved == 0,
                !validHeld ? "La muestra seleccionada no es una muestra reservada declarada."
                : incomplete ? "Inventario incompleto, vacío o con huellas desconocidas; no se concluye separación."
                : $"Coincidencias exactas por tamaño y SHA-256 entre muestras: {matches}; sin aceptación declarada vigente: {unresolved}. La aceptación declarada no acredita independencia.");
        }
        Add("campaign-incidents", campaignOverview.RelevantIncidents.Count == 0,
            $"Incidencias registradas que afectan la campaña: {campaignOverview.RelevantIncidents.Count}.");

        EvaluationComparison? comparison = sample is null ? null : workspace.CompareEvaluation(sample.ProtocolId);
        var protocol = comparison?.Protocol;
        var snapshot = sample is null ? null : workspace.GetSnapshot(sample.SnapshotId);
        var profileMatched = snapshot is not null && snapshot.Profile.Fingerprint == sample!.ProfileId;
        Add("profile-reproducible", profileMatched && snapshot!.Profile.Unknowns().Count == 0,
            profileMatched ? "El manifiesto coincide con el perfil persistido; unknowns=" + string.Join(",", snapshot!.Profile.Unknowns()) : "No se pudo igualar el perfil del manifiesto con su instantánea.");
        Add("openedge-real-profile-declaration", spec.RealOpenEdgeDeclared && !string.IsNullOrWhiteSpace(spec.OpenEdgeVersion)
            && Digest(spec.ProfileConfigurationSha256) && !string.IsNullOrWhiteSpace(spec.ReproducibleConfiguration),
            "Declaración aportada por el operador; la CLI no autentica instalación, versión ni configuración fuera del expediente.");
        Add("openedge-version-matches-profile", snapshot is not null
            && string.Equals(snapshot.Profile.LanguageVersion, spec.OpenEdgeVersion, StringComparison.Ordinal),
            "La versión OpenEdge declarada debe coincidir literalmente con LanguageVersion del perfil persistido.");
        Add("protocol-profile-match", protocol is not null && sample is not null && protocol.ProfileId == sample.ProfileId,
            "Se compara la huella del perfil del protocolo con el manifiesto reservado.");
        Add("held-out-visibility", protocol?.Spec.VisibilityDeclaration == "CustodianDeclaredHidden",
            protocol?.Spec.VisibilityDeclaration ?? "Falta protocolo para la muestra reservada.");
        Add("criteria-prior-to-measurement", protocol is not null && comparison!.Variants.Where(v => v.Run is not null)
            .All(v => v.Run!.RegisteredRevision > protocol.RegisteredRevision) && protocol.Spec.Dimensions.Count == 7
            && protocol.Spec.Dimensions.All(d => d.MinimumPrecision is not null || d.MinimumRecall is not null || d.MinimumAdjudicated is not null),
            "Comprueba protocolo previo a las salidas registradas y umbrales declarados; no juzga su idoneidad.");

        var matchingRef = sample is not null && protocol is not null && Digest(spec.ReferenceSha256)
            && sample.ReferenceSha256 == spec.ReferenceSha256 && protocol.Spec.ReferenceSha256 == spec.ReferenceSha256;
        Add("reserved-reference", matchingRef,
            "La huella declarada se contrasta con el compromiso previo del protocolo y el manifiesto de la muestra.");
        Add("independent-custodian-declaration", spec.IndependentCustodianDeclared
            && spec.CustodianDeclaration is { Length: <= 120 } && !string.IsNullOrWhiteSpace(spec.CustodianDeclaration),
            "La independencia solo consta como declaración; identidad, custodia y separación no se autentican.");

        var complete = checks.All(c => c.Status == "DeclaredOrMatched");
        var limits = new List<string>
            { "La inspección es local, de solo lectura y basada en declaraciones/manifiestos existentes.",
              "No autentica perfil OpenEdge real ni independencia/custodia de referencia.",
              "Nunca abre o lee el contenido de la referencia reservada.",
              "No autoriza ejecuciones ni acepta F2; requiere revisión y decisión humana." };
        limits.Add(version == "f2-admission/1" ? "Versión histórica: no comprueba intersecciones parciales de archivos; no usarla como prueba de separación."
            : "Las coincidencias de bytes no prueban ni descartan independencia; no cubren archivos excluidos ni similitud semántica.");
        return new(version, spec.CampaignId, spec.HeldOutSampleKey, spec.ReferenceSha256,
            complete ? "PrerequisitesDeclaredForHumanReview" : "PrerequisitesIncomplete",
            true, false, false, false, checks, limits);
    }

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
