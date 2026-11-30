namespace Rag.Core;

internal static class EvidenceAuditProjection
{
    internal const string Version = "evidence-audit/1", Kind = "local.evidence-audit.v1";
    internal const string Scope = "Verificación física puntual de hashes y rangos de evidencias conocidas; no guarda contenido fuente. "
        + "Current expresa vigencia lógica de la activación, no frescura física continua. No acredita soporte semántico, identidad/ACL empresarial, independencia o aceptación de negocio/fases.";
    internal static EvidenceAuditManifest Manifest(WorkspaceState s, HypothesisPackage p, EvidenceAuditSpec spec)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.Key) && spec.MaxEvidence is >= 1 and <= 400000, "Especificación de auditoría inválida.");
        var claims = new List<EvidenceAuditClaim>();
        foreach (var c in p.Model.Candidates.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            var ids = c.Fields.SelectMany(f => f.SourceEvidenceIds).Concat(c.EvidenceId is null ? [] : new[] { c.EvidenceId }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            claims.Add(new(c.Key, null, "Rule", false, ids));
            foreach (var f in c.Fields.OrderBy(f => f.Key, StringComparer.Ordinal)) claims.Add(new(c.Key, f.Key, f.Kind, f.State == "Unknown",
                f.SourceEvidenceIds.Concat(f.EvidenceId is null ? [] : new[] { f.EvidenceId }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()));
        }
        var evidenceIds = claims.SelectMany(c => c.EvidenceIds).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Wire.Require(evidenceIds.Count is > 0 && evidenceIds.Count <= spec.MaxEvidence, "Manifiesto vacío o superior al límite de evidencias; no se trunca silenciosamente.");
        var task = s.Tasks[p.TaskId]; var snapshot = s.Snapshots[task.SnapshotId];
        foreach (var id in evidenceIds)
            Wire.Require(s.Evidence.TryGetValue(id, out var e) && e.SnapshotId == task.SnapshotId && e.ProfileId == task.ProfileId && e.Generation == task.Generation,
                "Ancla de otra revisión/perfil/activación.");
        var units = evidenceIds.Select(id => s.Evidence[id]).GroupBy(e => e.UnitPath, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => { var entry = snapshot.Entries.Single(e => e.Path == g.Key); return new EvidenceAuditUnit(g.Key, entry.Sha256!, entry.Bytes!.Value,
                g.OrderBy(e => e.Id, StringComparer.Ordinal).Select(e => new EvidenceAuditAnchor(e.Id, e.Location, e.Support)).ToList()); }).ToList();
        return new(claims, units);
    }
    internal static EvidenceAuditReport Report(EvidenceAuditManifest manifest, List<EvidenceAuditObservation> observations)
    {
        var verified = observations.Where(u => u.Status == EvidenceAuditStatus.VerifiedAtRead).SelectMany(u => u.Ranges).Select(r => r.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var claims = manifest.Claims.Select(c => new EvidenceAuditClaimCheck(c.CandidateKey, c.FieldKey, c.Dimension, c.Unknown,
            c.EvidenceIds.Count == 0 ? "NoAnchors" : c.EvidenceIds.All(verified.Contains) ? "AnchorsVerifiedAtRead" : "AnchorsUnverified", c.EvidenceIds)).ToList();
        return new(observations.All(u => u.Status is not (EvidenceAuditStatus.BudgetExceeded or EvidenceAuditStatus.Cancelled)), observations.Sum(u => u.BytesRead),
            observations.Count(u => u.Status == EvidenceAuditStatus.VerifiedAtRead), verified.Count, observations, claims, "PhysicalEvidenceOnly");
    }
    internal static bool Digest(string? text) => text is { Length: 64 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string PlanId(string packageId, string? discovery, string? checkpoint, string hash, EvidenceAuditManifest manifest)
        => Wire.Id(Version, packageId, discovery ?? "", checkpoint ?? "", hash, Wire.Encode(manifest));
    internal static string ResultId(EvidenceAuditResult r) => Wire.Id("evidence-audit-result", Wire.Encode(r with { Id = "" }));
    internal static void ValidateReport(EvidenceAuditManifest manifest, EvidenceAuditLimits budget, EvidenceAuditReport report)
    {
        budget.Validate(); Wire.Require(report.Units is not null && report.Units.Count == manifest.Units.Count, "Auditoría omite unidades conocidas.");
        var attempted = 0; long total = 0;
        for (var i = 0; i < manifest.Units.Count; i++)
        {
            var expected = manifest.Units[i]; var observed = report.Units[i];
            Wire.Require(observed is not null && observed.UnitPath == expected.UnitPath && Enum.IsDefined(observed.Status)
                && observed.BytesRead >= 0 && observed.BytesRead <= budget.MaxFileBytes && observed.Ranges is not null
                && (observed.ObservedBytes is null || observed.ObservedBytes >= 0)
                && (observed.ObservedSha256 is null || Digest(observed.ObservedSha256)), "Observación física incoherente.");
            if (observed.Status is not (EvidenceAuditStatus.BudgetExceeded or EvidenceAuditStatus.Cancelled)) attempted++;
            total += observed.BytesRead; Wire.Require(total <= budget.MaxTotalBytes && attempted <= budget.MaxUnits, "Lecturas superan presupuesto.");
            if (observed.Status == EvidenceAuditStatus.VerifiedAtRead)
            {
                Wire.Require(observed.BytesRead == expected.ExpectedBytes && observed.ObservedBytes == expected.ExpectedBytes
                    && observed.ObservedSha256 == expected.SourceSha256 && observed.DiagnosticCode is null
                    && observed.Ranges.Count == expected.Anchors.Count, "Verificación sin hash/longitud/rangos completos.");
                for (var k = 0; k < expected.Anchors.Count; k++)
                {
                    var a = expected.Anchors[k]; var r = observed.Ranges[k];
                    Wire.Require(r.EvidenceId == a.EvidenceId && r.ByteOffset == a.Location.ByteOffset && r.ByteLength == a.Location.ByteLength && Digest(r.Sha256), "Rango verificado ajeno al manifiesto.");
                }
            }
            else Wire.Require(observed.Ranges.Count == 0 && !string.IsNullOrWhiteSpace(observed.DiagnosticCode), "Unidad no verificada publica rangos o carece de motivo.");
            if (observed.Status == EvidenceAuditStatus.Changed)
                Wire.Require(observed.ObservedSha256 is not null && (observed.ObservedSha256 != expected.SourceSha256 || observed.ObservedBytes != expected.ExpectedBytes), "Cambio sin hash/tamaño diferente.");
        }
        Wire.Require(report.VerifiedRanges <= budget.MaxRanges && Wire.Encode(report) == Wire.Encode(Report(manifest, report.Units)), "Resumen, claims, desconocidos o decisión de auditoría alterados.");
    }
}
