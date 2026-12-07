using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record RuleEffectPropagationLimits(int MaxSteps = 10000, int MaxTransfers = 50000, int MaxFacts = 1000, int MaxArrivals = 10000, int MaxCitations = 10000)
{
    public void Validate() => Wire.Require(MaxSteps is >= 1 and <= 10000 && MaxTransfers is >= 1 and <= 50000 && MaxFacts is >= 1 and <= 1000
        && MaxArrivals is >= 1 and <= 10000 && MaxCitations is >= 1 and <= 10000, "Presupuesto de propagación fuera de rango.");
}
public sealed record RuleGuardedEffect(string Id, string CandidateKey, string UnitPath, string Target, string SchemaObjectId,
    long AfterOffset, RuleCandidateFact Condition, RuleCandidateFact Action, RuleCandidateCitation SchemaCitation);
public sealed record RuleEffectHop(string EdgeId, string From, string To, string Kind, RuleCandidateCitation Citation);
public sealed record RuleEffectArrival(string Id, string UnitPath, string FactId, string? ParentArrivalId, string ViaEdgeId);
public sealed record RuleEffectUnit(string UnitPath, int Processed, List<string> LocalFactIds, List<string> ArrivalIds, List<string> CandidateKeys);
public sealed record RuleEffectPropagation(string Id, string Version, string SnapshotId, string ProfileId, long Generation,
    string ExploreResultId, string CandidateReportId, RuleEffectPropagationLimits Limits, string State, bool Converged,
    int Steps, int Transfers, int Revisits, List<RuleGuardedEffect> Facts, List<RuleEffectHop> Hops, List<RuleEffectArrival> Arrivals,
    List<RuleEffectUnit> Units, List<string> StopReasons, string ScopeStatement);

/// <summary>Finite monotone may-context domain. No value evaluation, kill/alias inference, runtime or business rule claim.</summary>
internal static class RuleEffectPropagationBuilder
{
    internal const string Version = "rule-guarded-effects/1";
    internal const string Scope = "Punto fijo acotado de contextos potenciales de asignaciones nominales de campo con guarda textual, por RUN literal candidato. "
        + "Un efecto local sólo entra en llamadas textualmente posteriores; un contexto de entrada puede viajar por llamadas candidatas. "
        + "No prueba retorno, ejecución, identidad de buffers entre módulos, valor, verdad de guardas, excepción, orden efectivo ni regla de negocio. "
        + "No es convergencia semántica general del ABL; otras clases y fronteras quedan Unknown.";
    private static RuleCandidateCitation Citation(WorkspaceState state, string id)
    {
        var e = state.Evidence[id]; return new(id, e.UnitPath, e.SourceSha256, e.Location.ByteOffset, e.Location.ByteLength, "", null);
    }
    internal static RuleEffectPropagation Build(WorkspaceState state, RuleCandidateReport report, RuleEffectPropagationLimits limits,
        CancellationToken cancellation = default, Action<int>? afterStep = null, bool reverseOrder = false, int? cancelAfterSteps = null, string? readStop = null)
    {
        limits.Validate(); var explore = state.ExploreResults[report.ExploreResultId]; var graph = state.ExploreGraphs[explore.GraphId];
        Wire.Require(graph.SnapshotId == report.SnapshotId && graph.ProfileId == report.ProfileId && graph.Generation == report.Generation, "Propagación de otro perfil/revisión.");
        var snapshot = state.Snapshots[report.SnapshotId]; var data = state.DataMaps[report.DataMapId]; var schema = state.SchemaMaps[data.SchemaMapId];
        var visited = explore.Analysis.Visits.Select(v => v.NodeId).ToHashSet(StringComparer.Ordinal);
        var units = graph.Graph.Nodes.Where(n => n.Kind == "Unit" && visited.Contains(n.Id)).ToDictionary(n => n.Id);
        var paths = units.Values.Select(n => n.UnitPath).ToHashSet(StringComparer.Ordinal); var reasons = new List<string>();
        if (!report.Complete || !explore.Analysis.Complete) reasons.Add("INCOMPLETE_INPUT");
        var pinned = schema.SchemaResultIds.Count == 1 && string.Equals(state.Schemas[schema.SchemaResultIds[0]].SourceSha256,snapshot.Profile.SchemaVersion,StringComparison.OrdinalIgnoreCase);
        if (!pinned) reasons.Add("SCHEMA_NOT_EXACTLY_PINNED");
        if (snapshot.Profile.Unknowns().Count != 0) reasons.Add("PROFILE_UNKNOWN");
        var facts = new List<RuleGuardedEffect>(); var seedCitations = new HashSet<string>(StringComparer.Ordinal);
        if (pinned && snapshot.Profile.Unknowns().Count == 0)
        foreach (var candidate in report.Candidates.OrderBy(c => c.UnitPath, StringComparer.Ordinal).ThenBy(c => c.Key, StringComparer.Ordinal))
        {
            if (candidate.DataBindingId is null || candidate.Guards.Count == 0 || candidate.Condition.Citations.Count == 0) continue;
            var b = data.Graph.Bindings.Single(x => x.Id == candidate.DataBindingId); var u = state.DataUnits[b.UnitResultId];
            var statement = u.Analysis.Statements.Single(s => s.Id == b.StatementId);
            if (statement.Operation != "Assign" || statement.FormUnknown || b.Role != "WriteField" || b.Status != "NominalCandidate" || b.CandidateIds.Count != 1) continue;
            var target = schema.Objects.SingleOrDefault(o => o.Id == b.CandidateIds[0] && o.Definition.Kind == "Field"); if (target is null) continue;
            if (!RuleCandidateBuilder.CanCite(state,snapshot,target.EvidenceId,historical:true) || candidate.Action.Citations.Concat(candidate.Condition.Citations).Any(c => c.Text is null || c.RangeSha256.Length != 64)) { reasons.Add("ORIGINAL_CITATIONS_UNAVAILABLE"); continue; }
            if (facts.Count >= limits.MaxFacts) { reasons.Add("FACT_BUDGET"); break; }
            var ids = candidate.Condition.Citations.Concat(candidate.Action.Citations).Select(c => c.EvidenceId).Append(target.EvidenceId).ToHashSet(StringComparer.Ordinal);
            if (seedCitations.Union(ids).Count() > limits.MaxCitations) { reasons.Add("CITATION_BUDGET"); break; }
            seedCitations.UnionWith(ids);
            facts.Add(new(Wire.Id(Version, candidate.Key), candidate.Key, u.UnitPath, b.Name!, target.Id,
                statement.Location.ByteOffset + statement.Location.ByteLength, candidate.Condition, candidate.Action, Citation(state, target.EvidenceId)));
        }
        var uncertainCalls = graph.Graph.Needs.Where(n => n.Code.StartsWith("LEXICAL_",StringComparison.Ordinal)).SelectMany(n=>n.SourceEvidenceIds).ToHashSet(StringComparer.Ordinal);
        var edges = graph.Graph.Edges.Where(e => units.ContainsKey(e.From) && units.ContainsKey(e.To) && e.Kind == "CallCandidate" && !uncertainCalls.Contains(e.SourceEvidenceId))
            .Where(e => RuleCandidateBuilder.CanCite(state, snapshot, e.SourceEvidenceId, historical: true))
            .OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        if (graph.Graph.Edges.Any(e => units.ContainsKey(e.From) && e.Kind is "IncludeCandidate" or "DynamicTargetCandidate")
            || graph.Graph.Needs.Any(n => n.NodeId is { } id && units.ContainsKey(id) && (n.Code.StartsWith("LEXICAL_", StringComparison.Ordinal)||n.Code.StartsWith("DYNAMIC_",StringComparison.Ordinal)))) reasons.Add("UNSUPPORTED_CALL_BOUNDARY");
        var adjacency = units.Keys.ToDictionary(id => id, id => edges.Where(e => e.From == id).ToList());
        var incoming = units.Keys.ToDictionary(id => id, _ => new Dictionary<string, RuleEffectArrival>(StringComparer.Ordinal));
        var byPath = facts.GroupBy(f => f.UnitPath).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var nodes = units.Values.OrderBy(n => n.UnitPath == explore.RootPath ? 0 : 1).ThenBy(n => n.UnitPath, StringComparer.Ordinal).ToList();
        if (reverseOrder && nodes.Count > 1) nodes = [nodes[0], .. nodes.Skip(1).Reverse()];
        var queue = new Queue<string>(nodes.Select(n => n.Id)); var scheduled = queue.ToHashSet(StringComparer.Ordinal);
        var processed = units.Keys.ToDictionary(id => id, _ => 0); var hops = new Dictionary<string, RuleEffectHop>(); var arrivals = new List<RuleEffectArrival>();
        var citations = facts.SelectMany(f => f.Condition.Citations.Concat(f.Action.Citations).Append(f.SchemaCitation)).Select(c => c.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var steps = 0; var transfers = 0; var stop = citations.Count > limits.MaxCitations;
        if (stop) reasons.Add("CITATION_BUDGET");
        while (queue.Count > 0 && !stop)
        {
            if (cancellation.IsCancellationRequested || cancelAfterSteps == steps) { reasons.Add("CANCELLED"); break; }
            if (steps >= limits.MaxSteps) { reasons.Add("STEP_BUDGET"); break; }
            var id = queue.Dequeue(); scheduled.Remove(id); processed[id]++; steps++;
            var local = byPath.GetValueOrDefault(units[id].UnitPath) ?? [];
            foreach (var edge in adjacency[id])
            {
                var call = state.Evidence[edge.SourceEvidenceId];
                var values = incoming[id].Select(x => (FactId: x.Key, Parent: (string?)x.Value.Id)).ToDictionary(x => x.FactId, x => x.Parent, StringComparer.Ordinal);
                foreach (var fact in local.Where(f => f.AfterOffset <= call.Location.ByteOffset)) values[fact.Id] = null;
                foreach (var value in values.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    if (transfers >= limits.MaxTransfers) { reasons.Add("TRANSFER_BUDGET"); stop = true; break; }
                    transfers++;
                    if (incoming[edge.To].ContainsKey(value.Key)) continue;
                    if (arrivals.Count >= limits.MaxArrivals) { reasons.Add("ARRIVAL_BUDGET"); stop = true; break; }
                    if (!citations.Contains(edge.SourceEvidenceId) && citations.Count >= limits.MaxCitations) { reasons.Add("CITATION_BUDGET"); stop = true; break; }
                    citations.Add(edge.SourceEvidenceId);
                    var a = new RuleEffectArrival(Wire.Id(Version, units[edge.To].UnitPath, value.Key), units[edge.To].UnitPath, value.Key, value.Value, edge.Id);
                    incoming[edge.To].Add(value.Key, a); arrivals.Add(a);
                    hops.TryAdd(edge.Id, new(edge.Id, units[edge.From].UnitPath, units[edge.To].UnitPath, edge.Kind, Citation(state, edge.SourceEvidenceId)));
                    if (scheduled.Add(edge.To)) queue.Enqueue(edge.To);
                }
                if (stop) break;
            }
            afterStep?.Invoke(steps);
        }
        if (cancellation.IsCancellationRequested || cancelAfterSteps == steps) reasons.Add("CANCELLED");
        if (readStop is not null) { reasons.Add(readStop); if (readStop == "READ_CANCELLED") reasons.Add("CANCELLED"); }
        reasons = reasons.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var status = reasons.Contains("CANCELLED") ? "Cancelled" : queue.Count == 0 && !stop && reasons.Count == 0 ? "ConvergedInScope" : "Partial";
        var result = new RuleEffectPropagation("", Version, report.SnapshotId, report.ProfileId, report.Generation, explore.Id, report.Id, limits, status,
            status == "ConvergedInScope", steps, transfers, processed.Values.Sum(n => Math.Max(0, n - 1)), facts,
            hops.Values.OrderBy(h => h.EdgeId, StringComparer.Ordinal).ToList(), arrivals,
            nodes.OrderBy(n => n.UnitPath, StringComparer.Ordinal).Select(n => new RuleEffectUnit(n.UnitPath, processed[n.Id], (byPath.GetValueOrDefault(n.UnitPath) ?? []).Select(f => f.Id).ToList(),
                incoming[n.Id].Values.Select(a => a.Id).Order(StringComparer.Ordinal).ToList(), report.Candidates.Where(c => c.UnitPath == n.UnitPath).Select(c => c.Key).Order(StringComparer.Ordinal).ToList())).ToList(), reasons, Scope);
        return Seal(result);
    }
    internal static RuleEffectPropagation Seal(RuleEffectPropagation report) => report with { Id = Wire.Hash(Wire.Encode(report with { Id = "" })) };
    internal static IEnumerable<RuleCandidateCitation> Citations(RuleEffectPropagation p) => p.Facts.SelectMany(f => f.Condition.Citations.Concat(f.Action.Citations).Append(f.SchemaCitation)).Concat(p.Hops.Select(h => h.Citation));
    internal static RuleEffectPropagation Attach(RuleEffectPropagation p, IReadOnlyDictionary<string, AblEvidenceExcerpt> excerpts)
    {
        RuleCandidateCitation Cite(RuleCandidateCitation c) => excerpts.TryGetValue(c.EvidenceId, out var e) ? c with { RangeSha256 = e.RangeSha256, Text = e.Text } : c;
        return Seal(p with { Facts = p.Facts.Select(f => f with { Condition = f.Condition with { Citations = f.Condition.Citations.Select(Cite).ToList() }, Action = f.Action with { Citations = f.Action.Citations.Select(Cite).ToList() }, SchemaCitation = Cite(f.SchemaCitation) }).ToList(),
            Hops = p.Hops.Select(h => h with { Citation = Cite(h.Citation) }).ToList() });
    }
    internal static void Validate(WorkspaceState state, RuleCandidateReport report, RuleEffectPropagation p)
    {
        Wire.Require(p.Version == Version && p.Id == Seal(p).Id && p.CandidateReportId == report.Id, "Sello/contrato de propagación alterado.");
        var readStops = p.StopReasons.Where(x => x.StartsWith("READ_", StringComparison.Ordinal)).ToList();
        Wire.Require(readStops.Count <= 1 && readStops.All(x => x is "READ_FAILED" or "READ_CANCELLED" or "READ_BUDGET"), "Motivo de lectura desconocido.");
        var expected = Build(state, report, p.Limits, cancelAfterSteps: p.State == "Cancelled" ? p.Steps : null, readStop: readStops.SingleOrDefault());
        RuleCandidateCitation Bare(RuleCandidateCitation c) => c with { Text = null, RangeSha256 = "" };
        RuleEffectPropagation Strip(RuleEffectPropagation r) => r with { Id = "", Facts = r.Facts.Select(f => f with { Condition = f.Condition with { Citations = f.Condition.Citations.Select(Bare).ToList() }, Action = f.Action with { Citations = f.Action.Citations.Select(Bare).ToList() }, SchemaCitation = Bare(f.SchemaCitation) }).ToList(), Hops = r.Hops.Select(h => h with { Citation = Bare(h.Citation) }).ToList() };
        Wire.Require(Wire.Encode(Strip(p)) == Wire.Encode(Strip(expected)), "Propagación no reproduce su dominio, límites o procedencia.");
        foreach (var c in Citations(p))
        {
            Wire.Require(state.Evidence.TryGetValue(c.EvidenceId, out var e) && e.SnapshotId == p.SnapshotId && c.UnitPath == e.UnitPath && c.SourceSha256 == e.SourceSha256
                && c.ByteOffset == e.Location.ByteOffset && c.ByteLength == e.Location.ByteLength, "Cita de propagación de otra fuente/revisión.");
            Wire.Require(p.State != "ConvergedInScope" || c.Text is not null && c.RangeSha256.Length == 64, "Convergencia sin cita original verificada.");
        }
    }
}
