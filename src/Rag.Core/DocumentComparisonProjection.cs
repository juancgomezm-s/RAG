using System.Globalization;

namespace Rag.Core;

internal static class DocumentComparisonProjection
{
    internal const string Version = "document-comparison/1";
    internal static DocumentComparisonSpec Validate(DocumentComparisonSpec spec)
    {
        Wire.Require(spec is not null && !string.IsNullOrWhiteSpace(spec.BeforeResultId) && !string.IsNullOrWhiteSpace(spec.AfterResultId)
            && spec.BeforeResultId != spec.AfterResultId, "Seleccione dos expedientes distintos y ordenados.");
        Wire.Require(spec.MaxPairs is >= 1 and <= 100 && spec.MaxFields is >= 1 and <= 600 && spec.MaxCitations is >= 0 and <= 20000,
            "Presupuestos de comparación documental fuera de rango.");
        var pairs = spec.Pairs ?? [];
        Wire.Require(pairs.Count <= 100 && pairs.All(p => p is not null && HypothesisProjection.Key(p.BeforeKey) && HypothesisProjection.Key(p.AfterKey))
            && pairs.Select(p => p.BeforeKey).Distinct(StringComparer.Ordinal).Count() == pairs.Count
            && pairs.Select(p => p.AfterKey).Distinct(StringComparer.Ordinal).Count() == pairs.Count, "Correspondencias explícitas inválidas o no uno a uno.");
        return spec with { Pairs = pairs.OrderBy(p => p.BeforeKey, StringComparer.Ordinal).ToList() };
    }
    private static string Locator(DocumentQuote q) => Wire.Id(q.SourceId, q.UnitPath, q.Location.ByteOffset.ToString(CultureInfo.InvariantCulture),
        q.Location.ByteLength.ToString(CultureInfo.InvariantCulture));
    private static List<DocumentQuoteChange> Quotes(DocumentProposalField before, DocumentProposalField after)
    {
        var left = before.Quotes.GroupBy(Locator).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var right = after.Quotes.GroupBy(Locator).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return left.Keys.Union(right.Keys).Order(StringComparer.Ordinal).Select(id =>
        {
            var b = left.GetValueOrDefault(id) ?? []; var a = right.GetValueOrDefault(id) ?? [];
            if (b.Count > 1 || a.Count > 1) return new DocumentQuoteChange(id, b, a, "AmbiguousLocator", null, null, null, null);
            if (b.Count == 0 || a.Count == 0) return new DocumentQuoteChange(id, b, a, b.Count == 0 ? "AddedLocator" : "RemovedLocator", null, null, null, null);
            return new DocumentQuoteChange(id, b, a, b[0].Text == a[0].Text && b[0].Sha256 == a[0].Sha256 ? "SameQuote" : "ChangedQuote",
                b[0].SourceSha256 != a[0].SourceSha256, b[0].Text != a[0].Text, b[0].Sha256 != a[0].Sha256, Wire.Encode(b[0]) != Wire.Encode(a[0]));
        }).ToList();
    }
    private sealed record Pair(DocumentConcept Before, DocumentConcept After, string Kind);
    internal static DocumentComparisonReport Build(DocumentComparisonSpec spec, DocumentProposalResult before, DocumentProposalResult after,
        DocumentKnowledgeHeader beforeHeader, DocumentKnowledgeHeader afterHeader, bool familyChanged, CancellationToken cancellation)
    {
        var bSources = beforeHeader.Corpora.ToDictionary(c => c.SourceId, StringComparer.Ordinal);
        var aSources = afterHeader.Corpora.ToDictionary(c => c.SourceId, StringComparer.Ordinal);
        var sourceChanges = bSources.Keys.Except(aSources.Keys).Concat(aSources.Keys.Except(bSources.Keys)).Order(StringComparer.Ordinal).ToList();
        var profiles = bSources.Keys.Intersect(aSources.Keys).Where(id => bSources[id].ProfileId != aSources[id].ProfileId).Order(StringComparer.Ordinal).ToList();
        Wire.Require(spec.AllowSourceSetChange || sourceChanges.Count == 0, "Cambio de fuentes requiere aceptación explícita.");
        Wire.Require(spec.AllowProfileChange || profiles.Count == 0, "Cambio de perfil requiere aceptación explícita.");
        Wire.Require(spec.AllowLimitedContext || !beforeHeader.LimitedContext && !afterHeader.LimitedContext, "Comparar contexto limitado requiere aceptación explícita.");
        var bNodes = before.Report.Concepts.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var aNodes = after.Report.Concepts.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var pairs = new List<Pair>(); var usedBefore = new HashSet<string>(StringComparer.Ordinal); var usedAfter = new HashSet<string>(StringComparer.Ordinal);
        void Add(DocumentConcept b, DocumentConcept a, string kind)
        { pairs.Add(new(b, a, kind)); usedBefore.Add(b.Key); usedAfter.Add(a.Key); }
        foreach (var explicitPair in spec.Pairs!)
        {
            Wire.Require(bNodes.ContainsKey(explicitPair.BeforeKey) && aNodes.ContainsKey(explicitPair.AfterKey), "Correspondencia explícita ajena a los extremos.");
            Add(bNodes[explicitPair.BeforeKey], aNodes[explicitPair.AfterKey], "Explicit");
        }
        foreach (var key in bNodes.Keys.Intersect(aNodes.Keys).Order(StringComparer.Ordinal))
            if (!usedBefore.Contains(key) && !usedAfter.Contains(key)) Add(bNodes[key], aNodes[key], "Key");
        var ambiguities = new List<DocumentComparisonAmbiguity>();
        if (spec.MatchUniqueNames)
        {
            var names = bNodes.Values.Where(c => !usedBefore.Contains(c.Key)).Select(c => c.Concept)
                .Intersect(aNodes.Values.Where(c => !usedAfter.Contains(c.Key)).Select(c => c.Concept), StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ThenBy(n => n, StringComparer.Ordinal).ToList();
            foreach (var name in names)
            {
                var b = bNodes.Values.Where(c => !usedBefore.Contains(c.Key) && c.Concept.Equals(name, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
                var a = aNodes.Values.Where(c => !usedAfter.Contains(c.Key) && c.Concept.Equals(name, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
                if (b.Count == 1 && a.Count == 1) Add(b[0], a[0], "UniqueName");
                else ambiguities.Add(new(name, b.Select(c => c.Key).ToList(), a.Select(c => c.Key).ToList()));
            }
        }
        var map = pairs.ToDictionary(p => p.Before.Id, p => p.After.Id, StringComparer.Ordinal);
        var mappedAfter = map.Values.ToHashSet(StringComparer.Ordinal);
        var included = new List<DocumentConceptChange>(); var omissions = new List<DocumentComparisonOmission>();
        var seeds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal); int fields = 0, citations = 0;
        void Seed(string key, string reason)
        { if (!seeds.TryGetValue(key, out var reasons)) seeds[key] = reasons = new(StringComparer.Ordinal); reasons.Add(reason); }
        foreach (var pair in pairs)
        {
            cancellation.ThrowIfCancellationRequested();
            var changes = pair.Before.Fields.OrderBy(f => f.Kind, StringComparer.Ordinal).Select(b =>
            {
                var a = pair.After.Fields.Single(f => f.Kind == b.Kind);
                var status = b.Proposal is null && a.Proposal is null ? "UnknownBoth" : b.Proposal is null ? "BecameProposed"
                    : a.Proposal is null ? "BecameUnknown" : b.Proposal == a.Proposal ? "SameDeclaration" : "ChangedDeclaration";
                return new DocumentFieldChange(b.Kind, b, a, status, b.State != a.State, Quotes(b, a));
            }).ToList();
            var quoteCost = changes.Sum(f => f.Citations.Count);
            var reason = included.Count == spec.MaxPairs ? "PairBudget" : changes.Count > spec.MaxFields - fields ? "FieldBudget"
                : quoteCost > spec.MaxCitations - citations ? "CitationBudget" : null;
            if (reason is not null)
            {
                omissions.Add(new(new(pair.Before.Key, pair.After.Key), pair.Kind, reason)); Seed(pair.After.Key, "ComparisonOmitted"); continue;
            }
            fields += changes.Count; citations += quoteCost;
            var metadata = new List<string>();
            if (pair.Before.Concept != pair.After.Concept) metadata.Add("ConceptName");
            if (!pair.Before.Aliases.SequenceEqual(pair.After.Aliases)) metadata.Add("Aliases");
            if (pair.Before.Attestation != pair.After.Attestation) metadata.Add("Attestation");
            var unknownB = pair.Before.DependsOnConceptIds.Where(id => !map.ContainsKey(id)).Order(StringComparer.Ordinal).ToList();
            var unknownA = pair.After.DependsOnConceptIds.Where(id => !mappedAfter.Contains(id)).Order(StringComparer.Ordinal).ToList();
            var dependencies = unknownB.Count > 0 || unknownA.Count > 0 ? "MappingIncomplete"
                : pair.Before.DependsOnConceptIds.Select(id => map[id]).Order(StringComparer.Ordinal).SequenceEqual(pair.After.DependsOnConceptIds.Order(StringComparer.Ordinal))
                    ? "SameDeclaredDependencies" : "ChangedDeclaredDependencies";
            included.Add(new(pair.Before.Key, pair.After.Key, pair.Kind, metadata, changes, pair.Before.DependsOnConceptIds,
                pair.After.DependsOnConceptIds, dependencies, unknownB, unknownA));
            if (metadata.Count > 0) Seed(pair.After.Key, "MetadataChanged");
            if (changes.Any(f => f.Status is not ("UnknownBoth" or "SameDeclaration"))) Seed(pair.After.Key, "FieldDeclarationChanged");
            if (changes.Any(f => f.SupportStateChanged)) Seed(pair.After.Key, "FieldSupportStateChanged");
            if (changes.SelectMany(f => f.Citations).Any(q => q.Status != "SameQuote" || q.SourceFileChanged == true || q.ProvenanceChanged == true)) Seed(pair.After.Key, "CitationChanged");
            if (dependencies != "SameDeclaredDependencies") Seed(pair.After.Key, dependencies);
        }
        var unmatchedB = bNodes.Keys.Where(k => !usedBefore.Contains(k)).Order(StringComparer.Ordinal).ToList();
        var unmatchedA = aNodes.Keys.Where(k => !usedAfter.Contains(k)).Order(StringComparer.Ordinal).ToList();
        foreach (var key in unmatchedA) Seed(key, "UnmatchedAfterConcept");
        var conflicts = new List<DocumentConflictChange>();
        var bConflicts = before.Report.Discrepancies.ToDictionary(d => d.Key, StringComparer.Ordinal);
        var aConflicts = after.Report.Discrepancies.ToDictionary(d => d.Key, StringComparer.Ordinal);
        foreach (var key in bConflicts.Keys.Union(aConflicts.Keys).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            bConflicts.TryGetValue(key, out var b); aConflicts.TryGetValue(key, out var a);
            var status = b is null ? "AddedInSelection" : a is null ? "RemovedInSelection"
                : !map.ContainsKey(b.LeftConceptId) || !map.ContainsKey(b.RightConceptId) ? "EndpointMappingIncomplete"
                : map[b.LeftConceptId] == a.LeftConceptId && map[b.RightConceptId] == a.RightConceptId && b.Category == a.Category && b.Note == a.Note && b.State == a.State
                    ? "SameDeclaredConflict" : "ChangedDeclaredConflict";
            conflicts.Add(new(key, b, a, status));
            if (a is not null && status != "SameDeclaredConflict")
                foreach (var id in new[] { a.LeftConceptId, a.RightConceptId }) Seed(after.Report.Concepts.Single(c => c.Id == id).Key, "ConflictChanged");
            else if (a is null && b is not null)
                foreach (var id in new[] { b.LeftConceptId, b.RightConceptId }.Where(map.ContainsKey))
                    Seed(after.Report.Concepts.Single(c => c.Id == map[id]).Key, "ConflictRemoved");
        }
        foreach (var concept in after.Report.Concepts)
        {
            if (sourceChanges.Count > 0) Seed(concept.Key, "SourceSetChanged");
            if (profiles.Count > 0) Seed(concept.Key, "ProfileChanged");
            if (familyChanged) Seed(concept.Key, "FamilyChanged");
        }
        cancellation.ThrowIfCancellationRequested();
        return new(Version, spec, beforeHeader, afterHeader, familyChanged, sourceChanges, profiles, pairs.Count, included, omissions, ambiguities,
            unmatchedB, unmatchedA, conflicts, before.Report.DependencyCycles, after.Report.DependencyCycles,
            seeds.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new DocumentReviewSeed(p.Key, p.Value.Order(StringComparer.Ordinal).ToList())).ToList(),
            omissions.Count == 0,
            "Comparación técnica de declaraciones y procedencia seleccionadas. UnknownBoth conserva desconocidos. Las correspondencias no autentican "
                + "identidad semántica. Cambios de texto, citas o hashes no equivalen a política cambiada. No se fusiona, publica o ejecuta conocimiento.");
    }
    internal static DocumentComparisonImpact Impact(DocumentComparisonReport report, DocumentProposalResult after, DocumentImpactLimits limits,
        CancellationToken cancellation)
    {
        Wire.Require(limits is not null && limits.MaxSeeds is >= 1 and <= 100 && limits.MaxVisits is >= 1 and <= 10000
            && limits.MaxEdges is >= 1 and <= 10000 && limits.MaxDepth is >= 0 and <= 100, "Presupuesto de revisión potencial fuera de rango.");
        var traces = new List<DocumentKnowledgeTrace>(); var skipped = new List<DocumentImpactSkipped>(); int visits = 0, edges = 0;
        foreach (var seed in report.ReviewSeeds)
        {
            cancellation.ThrowIfCancellationRequested();
            var reason = traces.Count == limits.MaxSeeds ? "SeedBudget" : visits == limits.MaxVisits ? "VisitBudget" : edges == limits.MaxEdges ? "EdgeBudget" : null;
            if (reason is not null) { skipped.Add(new(seed.Key, reason)); continue; }
            var trace = DocumentKnowledgeProjection.Trace(after, report.After, seed.Key, "dependents", limits.MaxDepth,
                Math.Min(100, limits.MaxVisits - visits), limits.MaxEdges - edges, cancellation);
            traces.Add(trace); visits += trace.Visits.Count; edges += trace.Edges.Count;
        }
        cancellation.ThrowIfCancellationRequested();
        return new(report, limits, traces, skipped, visits, edges, report.Complete && skipped.Count == 0 && traces.All(t => t.Complete),
            "Revisión potencial por dependencias declaradas del extremo posterior. Las semillas incluyen cambios o incertidumbres técnicas, "
                + "no efectos ejecutados, causalidad o autorización para recalcular reglas. Los presupuestos conservan fronteras y semillas omitidas.");
    }
}
