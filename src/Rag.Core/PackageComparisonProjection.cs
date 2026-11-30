using System.Globalization;

namespace Rag.Core;

internal sealed class PackageComparisonBudgetException(string message) : Exception(message);
internal static class PackageComparisonProjection
{
    internal const string Version = "package-comparison/1", Kind = "local.package-comparison.v1";
    internal const string Scope = "Comparación técnica de dos expedientes declarados; correspondencias únicas de concepto son candidatas. "
        + "Cambios de texto, archivo o rango no demuestran cambios de política. Auditorías seleccionadas son observaciones puntuales históricas. "
        + "No fusiona revisiones, valida negocio, elige autoridad, ejecuta reglas o acepta fases.";
    internal static void Input(WorkspaceState s, string beforeId, string afterId, PackageComparisonSpec spec)
    {
        Wire.Require(s.HypothesisPackages.TryGetValue(beforeId, out var before) && s.HypothesisPackages.ContainsKey(afterId) && beforeId != afterId,
            "Seleccione dos expedientes existentes y distintos.");
        var after = s.HypothesisPackages[afterId]; var bt = s.Tasks[before.TaskId]; var at = s.Tasks[after.TaskId];
        Wire.Require(bt.SourceId == at.SourceId && bt.Generation <= at.Generation, "No se comparan fuentes distintas o generaciones en orden inverso.");
        Wire.Require(before.CreatedRevision == 0 || after.CreatedRevision == 0 || before.CreatedRevision < after.CreatedRevision,
            "Orden de expedientes contrario a sus revisiones registradas.");
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.Key) && spec.Pairs is not null && spec.Pairs.Count <= 10000,
            "Clave/pares de comparación inválidos.");
        Wire.Require(spec.AllowProfileChange || bt.ProfileId == at.ProfileId, "Perfiles diferentes: declare AllowProfileChange explícitamente para comparar con aviso.");
        var beforeKeys = before.Model.Candidates.Select(c => c.Key).ToHashSet(StringComparer.Ordinal); var afterKeys = after.Model.Candidates.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        Wire.Require(spec.Pairs.All(p => p is not null && beforeKeys.Contains(p.BeforeKey) && afterKeys.Contains(p.AfterKey))
            && spec.Pairs.Select(p => p.BeforeKey).Distinct(StringComparer.Ordinal).Count() == spec.Pairs.Count
            && spec.Pairs.Select(p => p.AfterKey).Distinct(StringComparer.Ordinal).Count() == spec.Pairs.Count, "Correspondencia ajena o que reutiliza un extremo.");
        void Audit(string? id, string package)
        { Wire.Require(id is null || s.EvidenceAuditResults.TryGetValue(id, out var r) && s.EvidenceAuditPlans[r.PlanId].PackageId == package, "Auditoría ajena al expediente de su lado."); }
        Audit(spec.BeforeAuditId, beforeId); Audit(spec.AfterAuditId, afterId);
    }
    private static List<string> Anchors(HypothesisCandidate c) => c.Fields.SelectMany(f => f.SourceEvidenceIds.Concat(f.EvidenceId is null ? [] : new[] { f.EvidenceId }))
        .Concat(c.EvidenceId is null ? [] : new[] { c.EvidenceId }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    private static List<string> FieldAnchors(HypothesisField f) => f.SourceEvidenceIds.Concat(f.EvidenceId is null ? [] : new[] { f.EvidenceId }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    private static string Locator(EvidenceRecord e) => Wire.Id(e.UnitPath, e.Location.ByteOffset.ToString(CultureInfo.InvariantCulture), e.Location.ByteLength.ToString(CultureInfo.InvariantCulture));
    private sealed record AuditIndex(Dictionary<string, string> Proofs, Dictionary<string, string> UnitStatuses);
    private static AuditIndex Index(EvidenceAuditResult? audit) => new(
        audit?.Report.Units.Where(u => u.Status == EvidenceAuditStatus.VerifiedAtRead).SelectMany(u => u.Ranges)
            .ToDictionary(r => r.EvidenceId, r => r.Sha256, StringComparer.Ordinal) ?? new(StringComparer.Ordinal),
        audit?.Report.Units.ToDictionary(u => u.UnitPath, u => u.Status.ToString(), StringComparer.Ordinal) ?? new(StringComparer.Ordinal));
    private static Dictionary<string, PackageComparisonAnchor> Groups(WorkspaceState s, IEnumerable<string> ids, AuditIndex audit, CancellationToken cancellation)
    {
        var proofs = audit.Proofs;
        var result = new Dictionary<string, PackageComparisonAnchor>(StringComparer.Ordinal);
        foreach (var group in ids.Distinct(StringComparer.Ordinal).Select(id => s.Evidence[id]).GroupBy(Locator).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); var first = group.First(); var records = group.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
            var hashes = records.Where(e => proofs.ContainsKey(e.Id)).Select(e => proofs[e.Id]).Distinct(StringComparer.Ordinal).ToList();
            var allKnown = records.All(e => proofs.ContainsKey(e.Id));
            var physical = audit.UnitStatuses.GetValueOrDefault(first.UnitPath) ?? "NotSelected";
            if (hashes.Count > 1) physical = "ConflictingRecordedDigests";
            result.Add(group.Key, new(group.Key, first.UnitPath, first.Location.ByteOffset, first.Location.ByteLength,
                records.Select(e => e.Location.Symbol).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), first.SourceSha256,
                records.Select(e => e.Id).ToList(), records.Select(e => e.Support.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
                physical, allKnown && hashes.Count == 1 ? hashes[0] : null));
        }
        return result;
    }
    private static List<PackageEvidenceDelta> Evidence(WorkspaceState s, IEnumerable<string> beforeIds, IEnumerable<string> afterIds,
        AuditIndex beforeAudit, AuditIndex afterAudit, CancellationToken cancellation)
    {
        var before = Groups(s, beforeIds, beforeAudit, cancellation); var after = Groups(s, afterIds, afterAudit, cancellation); var deltas = new List<PackageEvidenceDelta>();
        foreach (var id in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); before.TryGetValue(id, out var b); after.TryGetValue(id, out var a);
            var status = b is null ? "AfterOnly" : a is null ? "BeforeOnly" : b.SourceSha256 == a.SourceSha256 ? "SameInventoriedBytes"
                : b.ObservedRangeSha256 is not null && a.ObservedRangeSha256 is not null
                    ? b.ObservedRangeSha256 == a.ObservedRangeSha256 ? "SameObservedRangeBytes" : "ObservedRangeBytesChanged" : "FileHashChangedRangeUnknown";
            deltas.Add(new(id, b, a, status, b is not null && a is not null && b.SourceSha256 != a.SourceSha256,
                b is not null && a is not null && (!b.Symbols.SequenceEqual(a.Symbols) || !b.Supports.SequenceEqual(a.Supports))));
        }
        return deltas;
    }
    internal static PackageComparisonReport Build(WorkspaceState s, PackageComparisonPlan p, PackageComparisonLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate(); Input(s, p.BeforePackageId, p.AfterPackageId, p.Spec); cancellation.ThrowIfCancellationRequested();
        var before = s.HypothesisPackages[p.BeforePackageId]; var after = s.HypothesisPackages[p.AfterPackageId];
        var all = before.Model.Candidates.Concat(after.Model.Candidates).ToList();
        if (all.Count > limits.MaxCandidates || all.Sum(c => (long)c.Fields.Count) > limits.MaxFields
            || all.SelectMany(Anchors).Distinct(StringComparer.Ordinal).LongCount() > limits.MaxAnchors)
            throw new PackageComparisonBudgetException("Presupuesto de candidatos/campos/anclas agotado; comparación sin publicar.");
        var bByKey = before.Model.Candidates.ToDictionary(c => c.Key, StringComparer.Ordinal); var aByKey = after.Model.Candidates.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var pairs = p.Spec.Pairs.Select(x => (Before: x.BeforeKey, After: x.AfterKey, Kind: "ExplicitCorrespondence")).ToList();
        var usedB = pairs.Select(x => x.Before).ToHashSet(StringComparer.Ordinal); var usedA = pairs.Select(x => x.After).ToHashSet(StringComparer.Ordinal);
        var bConcept = before.Model.Candidates.GroupBy(c => c.Concept, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var aConcept = after.Model.Candidates.GroupBy(c => c.Concept, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        if (p.Spec.MatchUniqueConcepts)
            foreach (var b in before.Model.Candidates.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                if (usedB.Contains(b.Key) || bConcept[b.Concept].Count != 1 || !aConcept.TryGetValue(b.Concept, out var candidates) || candidates.Count != 1 || usedA.Contains(candidates[0].Key)) continue;
                pairs.Add((b.Key, candidates[0].Key, "UniqueConceptCandidate")); usedB.Add(b.Key); usedA.Add(candidates[0].Key);
            }
        var ambiguous = new List<PackageComparisonAmbiguity>(); var added = new List<string>(); var removed = new List<string>();
        var remainingB = before.Model.Candidates.Where(c => !usedB.Contains(c.Key)).ToList(); var remainingA = after.Model.Candidates.Where(c => !usedA.Contains(c.Key)).ToList();
        var remainingBg = remainingB.GroupBy(c => c.Concept, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(c => c.Key).Order(StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
        var remainingAg = remainingA.GroupBy(c => c.Concept, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(c => c.Key).Order(StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var concept in remainingBg.Keys.Concat(remainingAg.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); var bs = remainingBg.GetValueOrDefault(concept) ?? [];
            var ats = remainingAg.GetValueOrDefault(concept) ?? [];
            if (bs.Count > 0 && ats.Count > 0) ambiguous.Add(new(concept, bs, ats,
                bConcept[concept].Count > 1 || aConcept[concept].Count > 1 ? "ConceptCollision" : "CorrespondenceNotSelected")); else { removed.AddRange(bs); added.AddRange(ats); }
        }
        var mapping = pairs.ToDictionary(x => x.Before, x => x.After, StringComparer.Ordinal);
        var mappedAfter = mapping.Values.ToHashSet(StringComparer.Ordinal);
        var bIds = before.Model.Candidates.ToDictionary(c => c.Id, c => c.Key, StringComparer.Ordinal); var aIds = after.Model.Candidates.ToDictionary(c => c.Id, c => c.Key, StringComparer.Ordinal);
        EvidenceAuditResult? ba = p.Spec.BeforeAuditId is { } bid ? s.EvidenceAuditResults[bid] : null;
        EvidenceAuditResult? aa = p.Spec.AfterAuditId is { } aid ? s.EvidenceAuditResults[aid] : null;
        var bAudit = Index(ba); var aAudit = Index(aa);
        var changes = new List<PackageCandidateDelta>();
        foreach (var pair in pairs.OrderBy(x => x.Before, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); var b = bByKey[pair.Before]; var a = aByKey[pair.After]; var metadata = new List<string>();
            if (b.Concept != a.Concept) metadata.Add("ConceptText"); if (b.Summary != a.Summary) metadata.Add("SummaryText"); if (b.Support != a.Support) metadata.Add("SupportLabel");
            if (!b.Aliases.Order(StringComparer.Ordinal).SequenceEqual(a.Aliases.Order(StringComparer.Ordinal))) metadata.Add("Aliases");
            var fields = new List<PackageFieldDelta>();
            var bFields = b.Fields.ToDictionary(f => (f.Kind, f.Key)); var aFields = a.Fields.ToDictionary(f => (f.Kind, f.Key));
            foreach (var identity in bFields.Keys.Concat(aFields.Keys).Distinct().OrderBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested(); var bf = bFields.GetValueOrDefault(identity); var af = aFields.GetValueOrDefault(identity);
                var status = bf is null ? "FieldAdded" : af is null ? "FieldRemoved" : bf.State == "Unknown" && af.State == "Unknown" ? "UnknownUnchanged"
                    : af.State == "Unknown" ? "BecameUnknown" : bf.State == "Unknown" ? "NowProposed" : bf.Proposal == af.Proposal ? "SameProposalText" : "ProposalTextChanged";
                fields.Add(new(identity.Key, identity.Kind, bf, af, status, Evidence(s, bf is null ? [] : FieldAnchors(bf), af is null ? [] : FieldAnchors(af), bAudit, aAudit, cancellation)));
            }
            var bdeps = b.DependsOnCandidateIds.Select(id => bIds[id]).Order(StringComparer.Ordinal).ToList(); var adeps = a.DependsOnCandidateIds.Select(id => aIds[id]).Order(StringComparer.Ordinal).ToList();
            var mapped = bdeps.All(mapping.ContainsKey) && bdeps.Select(key => mapping[key]).Order(StringComparer.Ordinal).SequenceEqual(adeps);
            var dependencyStatus = bdeps.Any(key => !mapping.ContainsKey(key)) || adeps.Any(key => !mappedAfter.Contains(key)) ? "CorrespondenceIncomplete"
                : mapped ? "SameUnderSelectedPairs" : "DifferentUnderSelectedPairs";
            changes.Add(new(b.Key, a.Key, pair.Kind, metadata, fields, bdeps, adeps, mapped, dependencyStatus, Evidence(s, Anchors(b), Anchors(a), bAudit, aAudit, cancellation)));
        }
        static PackageComparisonAudit? AuditView(EvidenceAuditResult? r) => r is null ? null : new(r.Id, r.StartedUtc, r.FinishedUtc, r.Report.Complete, r.Report.VerifiedUnits);
        List<List<string>> Cycles(HypothesisPackage package, Dictionary<string, string> keys) => package.Model.DependencyCycles
            .Select(c => c.Select(id => keys[id]).Order(StringComparer.Ordinal).ToList()).OrderBy(c => Wire.Encode(c), StringComparer.Ordinal).ToList();
        return new(s.Tasks[before.TaskId].ProfileId != s.Tasks[after.TaskId].ProfileId, before.CreatedRevision > 0 && after.CreatedRevision > before.CreatedRevision ? "RecordedRevisionOrder" : "DeclaredOrder",
            AuditView(ba), AuditView(aa), changes, added.Order(StringComparer.Ordinal).ToList(), removed.Order(StringComparer.Ordinal).ToList(), ambiguous,
            Cycles(before, bIds), Cycles(after, aIds), before.Model.OpenQuestionIds.Order(StringComparer.Ordinal).ToList(), after.Model.OpenQuestionIds.Order(StringComparer.Ordinal).ToList(), "TechnicalComparisonOnly");
    }
}
