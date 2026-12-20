using Rag.Core;

namespace Rag.Cli;

public sealed record F2AdmissionSpec(string CampaignId, string HeldOutSampleKey, string ReferenceSha256,
    bool RealOpenEdgeDeclared, string OpenEdgeVersion, string ProfileConfigurationSha256, string ReproducibleConfiguration,
    bool IndependentCustodianDeclared, string CustodianDeclaration, string? Version = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public F2AdmissionPublicReview? PublicReview { get; init; }
}

// Commitments only: no reserved reference paths/content, signatures or native execution are consumed here.
public sealed record F2AdmissionNativeReference(string Kind, string ReferenceSha256, string CorpusSha256,
    string ProfileId, string OpenEdgeVersion, string ReceiptSha256);
public sealed record F2AdmissionPublicReview(string CampaignInputSha256, string ProtocolInputSha256,
    string CriteriaSourceSha256, string SourceExposure, string? SeparationRecordSha256,
    string? CustodyRecordSha256, string? AgreementRecordSha256, bool MatchingAgreed,
    bool ThresholdsAgreed, bool BudgetAndStopRulesAgreed, F2AdmissionNativeReference? NativeReference)
{
    public const string OriginalCriteriaSha256 = "3246f137f41a8f13a36475ae76412df9ed2c5f63a702b87ac3320de1c0c7fe44";
}

public sealed record F2AdmissionCheck(string Item, string Status, string Detail);
public sealed record F2AdmissionReport(string Version, string CampaignId, string HeldOutSampleKey, string ReferenceSha256,
    string Disposition, bool ReadOnly, bool ReservedReferenceRead, bool AuthorizesExecution, bool AcceptsF2,
    List<F2AdmissionCheck> Checks, List<string> Limits);

public static partial class Program
{
    private static F2AdmissionReport BuildF2Admission(Workspace workspace, F2AdmissionSpec spec)
    {
        var version = spec.Version ?? "f2-admission/2";
        Wire.Require(version is "f2-admission/1" or "f2-admission/2" or "f2-admission/3", "Versión de admisión desconocida.");
        Wire.Require(spec.PublicReview is null || version == "f2-admission/3", "PublicReview requiere f2-admission/3; no se omite en versiones históricas.");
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
        if (version is "f2-admission/2" or "f2-admission/3")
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

        // Inspect commitments and already recorded runs, never request measurement or comparison work.
        var protocol = sample is null ? null : workspace.EvaluationProtocols(all: true).SingleOrDefault(p => p.Result.Id == sample.ProtocolId)?.Result;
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
        Add("criteria-prior-to-measurement", protocol is not null && campaignOverview.Runs.Where(r => r.ProtocolId == protocol.Id)
            .All(r => r.RegisteredRevision > protocol.RegisteredRevision) && protocol.Spec.Dimensions.Count == 7
            && protocol.Spec.Dimensions.All(d => d.MinimumPrecision is not null || d.MinimumRecall is not null || d.MinimumAdjudicated is not null),
            "Comprueba protocolo previo a las salidas registradas y umbrales declarados; no juzga su idoneidad.");

        var matchingRef = sample is not null && protocol is not null && Digest(spec.ReferenceSha256)
            && sample.ReferenceSha256 == spec.ReferenceSha256 && protocol.Spec.ReferenceSha256 == spec.ReferenceSha256;
        Add("reserved-reference", matchingRef,
            "La huella declarada se contrasta con el compromiso previo del protocolo y el manifiesto de la muestra.");
        Add("independent-custodian-declaration", spec.IndependentCustodianDeclared
            && spec.CustodianDeclaration is { Length: <= 120 } && !string.IsNullOrWhiteSpace(spec.CustodianDeclaration),
            "La independencia solo consta como declaración; identidad, custodia y separación no se autentican.");

        if (version == "f2-admission/3")
        {
            var review = spec.PublicReview;
            var bound = review is not null && protocol is not null
                && review.CampaignInputSha256 == campaign.InputSha256 && review.ProtocolInputSha256 == protocol.InputSha256;
            Add("public-review-commitment", bound,
                "La ficha debe citar exactamente los compromisos registrados de campaña y protocolo; no se traslada un acuerdo a otra revisión.");
            Add("original-criteria-source", review?.CriteriaSourceSha256 == F2AdmissionPublicReview.OriginalCriteriaSha256,
                "El borrador público usa el CSV original fijado de los 19 ACE; no introduce mínimos ni reemplaza criterios.");
            Add("source-exposure-and-separation", bound && protocol!.Spec.VisibilityDeclaration == "CustodianDeclaredHidden"
                && review!.SourceExposure == "HeldOutSeparationDeclared" && Digest(review.SeparationRecordSha256),
                "Unknown, KnownDevelopment y CandidateUnreviewed siguen pendientes. Una muestra conocida (incluido Sports2000 de desarrollo) no se vuelve reserva al cambiar su etiqueta; declaración y revisión de exposición son externas.");
            Add("custody-record", bound && spec.IndependentCustodianDeclared && Digest(review!.CustodyRecordSha256),
                "Requiere compromiso del acta de custodia separada para esta campaña/protocolo. La CLI no autentica personas ni aislamiento.");
            Add("matching-agreement", bound && review!.MatchingAgreed && Digest(review.AgreementRecordSha256),
                "Matching por las siete dimensiones y variantes de equivalencia debe acordarse antes de medir, con acta vinculada; no se deduce de un SHA de referencia.");
            Add("thresholds-agreement", bound && review!.ThresholdsAgreed && Digest(review.AgreementRecordSha256),
                "Umbrales/mínimos requieren acuerdo explícito vinculado. Una propuesta D4 o valores técnicos de prueba no son aprobación.");
            Add("budget-and-stop-agreement", bound && review!.BudgetAndStopRulesAgreed && Digest(review.AgreementRecordSha256),
                "Fijar presupuesto, intentos y continuar/corregir/detener antes de la campaña, sin elegir la mejor ejecución.");
            Add("criteria-match-campaign", protocol is not null && campaign.Spec.Requirements.All(r =>
            {
                var d = protocol.Spec.Dimensions.Single(x => x.Kind == r.Dimension);
                return (!r.Precision || d.MinimumPrecision is not null)
                    && (!r.Recall || d.MinimumRecall is not null && d.ReferenceCount is not null)
                    && (!r.MinimumSample || d.MinimumAdjudicated is not null);
            }), "Cada métrica/mínimo exigido por la campaña debe tener valor previo; null queda pendiente. No se rellenan ni recalculan umbrales.");
            var native = review?.NativeReference;
            Add("native-reference-provenance", bound && matchingRef && native is not null && sample is not null
                && native.Kind == "IndependentAvmExecutionDeclared" && native.ReferenceSha256 == spec.ReferenceSha256
                && native.CorpusSha256 == sample.CorpusSha256 && native.ProfileId == sample.ProfileId
                && native.OpenEdgeVersion == spec.OpenEdgeVersion && Digest(native.ReceiptSha256),
                "El SHA sólo compromete bytes. Este corpus ABL público requiere una referencia AVM independiente declarada, ligada a corpus/perfil/versión y recibo. La CLI no abre el recibo ni verifica ejecución o resultados: exige revisión externa.");
        }

        var complete = checks.All(c => c.Status == "DeclaredOrMatched");
        var limits = new List<string>
            { "La inspección es local, de solo lectura y basada en declaraciones/manifiestos existentes.",
              "No autentica perfil OpenEdge real ni independencia/custodia de referencia.",
              "Nunca abre o lee el contenido de la referencia reservada.",
              "No autoriza ejecuciones ni acepta F2; requiere revisión y decisión humana." };
        limits.Add(version == "f2-admission/1" ? "Versión histórica: no comprueba intersecciones parciales de archivos; no usarla como prueba de separación."
            : "Las coincidencias de bytes no prueban ni descartan independencia; no cubren archivos excluidos ni similitud semántica.");
        if (version == "f2-admission/3") limits.Add("El complemento público sólo comprueba declaraciones y vínculos; no autentica actas, custodia, exposición previa ni referencia AVM. No es un sello de aprobación ni una barrera de ejecución del resto de comandos.");
        return new(version, spec.CampaignId, spec.HeldOutSampleKey, spec.ReferenceSha256,
            complete ? "PrerequisitesDeclaredForHumanReview" : "PrerequisitesIncomplete",
            true, false, false, false, checks, limits);
    }

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
