namespace Rag.Core;



public sealed partial class Workspace

{

    private const string CodeDiscoveryReviewVersion = "code-discovery-review/1";



    public CodeDiscoveryReviewReport CodeDiscoveryReview(string sourceId, string root, string resultId,

        string? query = null, CodeDiscoveryReviewLimits? limits = null, CancellationToken cancellation = default,

        string? graphNodeId = null, bool canonicalDecisionProjection = false,

        string? focusedTargetType = null, string? focusedTargetId = null)

    {

        Wire.Text(sourceId, "identificador de fuente");

        Wire.Text(root, "raíz de la fuente");

        Wire.Text(resultId, "resultado de exploración");

        limits ??= new();

        limits.Validate();

        var normalizedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

        Wire.Require(normalizedQuery is null || normalizedQuery.Length <= 120 && !normalizedQuery.Any(char.IsControl),

            "El filtro debe tener hasta 120 caracteres imprimibles.");

        var queryTerms = normalizedQuery?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)

            .Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];

        Wire.Require((focusedTargetType is null) == (focusedTargetId is null), "El foco requiere tipo e identificador exactos.");

        Wire.Require(focusedTargetType is null || focusedTargetType is "candidate" or "openQuestion",

            "Tipo de foco no admitido.");

        if (focusedTargetId is not null) Wire.Text(focusedTargetId, "identificador enfocado");

        cancellation.ThrowIfCancellationRequested();



        var selected = _store.Read(state =>

        {

            cancellation.ThrowIfCancellationRequested();

            var result = RequireExploreResult(state, resultId);

            var graph = state.ExploreGraphs[result.GraphId];

            var plan = ExplorePlan(state, result.PlanId);

            var task = state.Tasks[result.TaskId];

            var snapshot = RequireAblSnapshot(state, sourceId, root, task.SnapshotId);

            var nodes = graph.Graph.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);

            Wire.Require(graphNodeId is null || nodes.ContainsKey(graphNodeId),

                "El nodo solicitado no pertenece al grafo de esta revisión.");

            var questionIds = result.Analysis.NeedIds.ToHashSet(StringComparer.Ordinal);

            var questions = graph.Graph.Needs.Where(need => questionIds.Contains(need.Id))

                .Select(need =>

                {

                    nodes.TryGetValue(need.NodeId ?? "", out var node);

                    return new CodeDiscoveryReviewQuestion(need.Id, need.Code, need.NodeId,

                        node?.UnitPath, node?.Label, need.SourceEvidenceIds.ToList());

                })

                .Where(question => (focusedTargetType is null || focusedTargetType == "openQuestion" && question.Id == focusedTargetId)

                    && MatchQuestion(question, queryTerms) is not null)

                .OrderBy(question => question.UnitPath, StringComparer.Ordinal)

                .ThenBy(question => question.Code, StringComparer.Ordinal)

                .ThenBy(question => question.Id, StringComparer.Ordinal)

                .ToList();

            var returnedQuestions = questions.Take(limits.MaxQuestions).ToList();

            var suggestionLimits = canonicalDecisionProjection || focusedTargetType is not null ? CodeDiscoveryReviewLimits.DecisionSuggestions

                : limits.Suggestions() with { MaxCandidates = normalizedQuery is null ? limits.MaxCandidates : 10000 };

            var suggestion = result.Analysis.Complete && focusedTargetType != "openQuestion"

                ? HypothesisSuggestionBuilder.Build(state, result, suggestionLimits, cancellation)

                : null;

            var matchingCandidates = suggestion?.Items

                .Where(item => focusedTargetType is null || focusedTargetType == "candidate" && item.Key == focusedTargetId)

                .Where(item => MatchCandidate(item, queryTerms) is not null)

                .ToList() ?? [];

            var returnedCandidates = matchingCandidates.Take(limits.MaxCandidates).ToList();

            var objectMap = state.ExploreObjectRelations.Values.Where(map => map.GraphId == graph.Id && CurrentObjectRelations(state, map))

                .OrderByDescending(map => map.Attempt).FirstOrDefault();

            var objectUnit = objectMap?.Units.SingleOrDefault(unit => unit.UnitPath == result.RootPath);

            var objectRelations = objectMap is null || objectUnit is null ? null : new CodeDiscoveryReviewObjectRelations(

                objectMap.Id, objectMap.GraphId, objectMap.StructureMapId, objectMap.Version, objectUnit.UnitPath, objectUnit.Complete,

                objectUnit.Class is { } declared ? new CodeDiscoveryReviewObjectClass(declared.Name, declared.BaseName,

                    declared.HeaderEvidenceId, declared.Header, declared.BaseEvidenceId, declared.BaseLocation,

                    new(declared.Resolution.Status, declared.Resolution.TargetUnitPath, declared.Resolution.CandidateUnitPaths.ToList())) : null,

                objectUnit.Sites.Select(site => new CodeDiscoveryReviewSuperSite(site.MethodName, site.CallerRoutineId, site.CallerName,

                    site.CallerEvidenceId, site.Location, site.EvidenceId, site.DispatchStatus)).ToList(), objectMap.ScopeStatement);

            var bufferMap = state.ExploreBufferFieldMaps.Values.Where(map => map.GraphId == graph.Id && CurrentExploreBufferFieldMap(state, map))

                .OrderByDescending(map => map.Attempt).FirstOrDefault();

            var bufferUnit = bufferMap?.Units.SingleOrDefault(unit => unit.UnitPath == result.RootPath);

            var bufferFields = bufferMap is null || bufferUnit is null ? null : new CodeDiscoveryReviewBufferFields(

                bufferMap.Id, bufferMap.GraphId, bufferMap.StructureMapId, bufferMap.Version, bufferUnit.UnitPath, bufferUnit.Complete,

                bufferUnit.Accesses.ToList(), bufferMap.ScopeStatement);

            var focus = focusedTargetType is null

                ? graphNodeId ?? graph.Graph.Edges.FirstOrDefault()?.From ?? graph.Graph.Nodes.FirstOrDefault()?.Id

                : null;

            var adjacent = focus is null ? [] : graph.Graph.Edges.Where(edge => edge.From == focus || edge.To == focus).ToList();

            var graphNodes = focus is null ? [] : new[] { focus }.Concat(adjacent.Select(edge => edge.From == focus ? edge.To : edge.From))

                .Concat(graph.Graph.Nodes.Select(node => node.Id)).Distinct(StringComparer.Ordinal)

                .Take(limits.MaxGraphItems).Select(id => nodes[id]).ToList();

            var graphNodeIds = graphNodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);

            var graphRelations = focus is null ? [] : adjacent.Concat(graph.Graph.Edges).DistinctBy(edge => edge.Id, StringComparer.Ordinal)

                .Where(edge => graphNodeIds.Contains(edge.From) && graphNodeIds.Contains(edge.To))

                .Take(limits.MaxGraphItems).ToList();

            var references = returnedQuestions.SelectMany(question => question.SourceEvidenceIds)

                .Concat(returnedCandidates.SelectMany(candidate => candidate.Proposal.Aspects).SelectMany(aspect => aspect.EvidenceIds))

                .Concat(graphRelations.SelectMany(edge => new[] { edge.SourceEvidenceId, edge.EvidenceId }))

                .Concat(objectRelations is null || objectUnit is null ? Enumerable.Empty<string>()

                    : AblObjectRelationEvidence.Ids(objectUnit, includeCallers: true))

                .Concat(bufferFields?.Accesses.SelectMany(access => access.Anchors.Select(anchor => anchor.EvidenceId)) ?? [])

                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

            var anchorMap = ReadableExtractedAnchorMap(state, snapshot, graph.Generation, references);

            var supportMap = references.ToDictionary(id => id, id => state.Evidence.TryGetValue(id, out var evidence) ? evidence.Support : (Support?)null,

                StringComparer.Ordinal);

            return (Snapshot: snapshot, Plan: plan, Graph: graph, Data: state.DataMaps[graph.DataMapId], Result: result,

                Questions: returnedQuestions, TotalQuestions: questions.Count, GraphNodes: graphNodes, Focus: focus,

                TotalGraphNodes: graph.Graph.Nodes.Count, GraphRelations: graphRelations, TotalGraphRelations: graph.Graph.Edges.Count,

                Candidates: returnedCandidates, TotalCandidates: matchingCandidates.Count,

                Suggestion: suggestion, ReferenceIds: references, AnchorMap: anchorMap, SupportMap: supportMap,

                ObjectRelations: objectRelations, BufferFields: bufferFields);

        });



        List<CodeDiscoveryReviewMatchTrace> matchTraces = queryTerms.Count == 0 ? [] : selected.Questions.Select(question => MatchQuestion(question, queryTerms)!)

            .Concat(selected.Candidates.Select(candidate => MatchCandidate(candidate, queryTerms)!)).ToList();

        var searchFacets = matchTraces.SelectMany(trace => trace.Terms.SelectMany(term => term.Fields).Distinct(StringComparer.Ordinal)

                .Select(field => (trace.TargetType, trace.TargetId, Field: field)))

            .GroupBy(item => item.Field, StringComparer.Ordinal)

            .Select(group => new CodeDiscoveryReviewFacet("campo", group.Key,

                group.Select(item => (item.TargetType, item.TargetId)).Distinct().Count()))

            .OrderBy(facet => facet.Value, StringComparer.Ordinal).ToList();



        var uses = new Dictionary<string, List<CodeDiscoveryReviewCitationUse>>(StringComparer.Ordinal);

        var unanchored = new HashSet<string>(StringComparer.Ordinal);

        void Use(string referencedId, string targetType, string targetId, string? aspect)

        {

            if (!selected.AnchorMap.TryGetValue(referencedId, out var anchors) || anchors.Count == 0)

            {

                unanchored.Add(referencedId);

                return;

            }

            foreach (var anchorId in anchors)

            {

                if (!uses.TryGetValue(anchorId, out var links)) uses[anchorId] = links = [];

                var use = new CodeDiscoveryReviewCitationUse(targetType, targetId, aspect,

                    anchorId == referencedId ? null : referencedId,

                    anchorId == referencedId ? null : selected.SupportMap.GetValueOrDefault(referencedId));

                if (!links.Contains(use)) links.Add(use);

            }

        }

        foreach (var question in selected.Questions)

            foreach (var evidenceId in question.SourceEvidenceIds)

                Use(evidenceId, "openQuestion", question.Id, null);

        foreach (var candidate in selected.Candidates)

            foreach (var aspect in candidate.Proposal.Aspects)

                foreach (var evidenceId in aspect.EvidenceIds)

                    Use(evidenceId, "candidate", candidate.Key, aspect.Kind);

        foreach (var relation in selected.GraphRelations)

        {

            Use(relation.SourceEvidenceId, "relation", relation.Id, null);

            Use(relation.EvidenceId, "relation", relation.Id, null);

        }

        if (selected.ObjectRelations is { } objectRelations)

        {

            if (objectRelations.Class is { } declared)

            {

                Use(declared.HeaderEvidenceId, "objectRelations", objectRelations.RootPath, "class-header");

                if (declared.BaseEvidenceId is { } baseId) Use(baseId, "objectRelations", objectRelations.RootPath, "class-base");

            }

            foreach (var site in objectRelations.SuperSites)

            {

                Use(site.CallerEvidenceId, "objectRelations", objectRelations.RootPath, "caller-header");

                Use(site.EvidenceId, "objectRelations", objectRelations.RootPath, "super-site");

            }

        }

        if (selected.BufferFields is { } bufferFields)

            foreach (var access in bufferFields.Accesses)

                foreach (var anchor in access.Anchors)

                    Use(anchor.EvidenceId, "bufferFields", access.Id, anchor.Role);



        var candidateEvidence = selected.Candidates.ToDictionary(candidate => candidate.Key,

            candidate => candidate.Proposal.Aspects.SelectMany(aspect => aspect.EvidenceIds).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        var questionEvidence = selected.Questions.ToDictionary(question => question.Id,

            question => question.SourceEvidenceIds.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        var graphRelations = selected.GraphRelations.Select(relation =>

        {

            var evidenceIds = new[] { relation.SourceEvidenceId, relation.EvidenceId }.Distinct(StringComparer.Ordinal).ToList();

            var associations = candidateEvidence.Select(pair => new CodeDiscoveryReviewEvidenceAssociation("candidate", pair.Key,

                    evidenceIds.Where(pair.Value.Contains).ToList()))

                .Concat(questionEvidence.Select(pair => new CodeDiscoveryReviewEvidenceAssociation("openQuestion", pair.Key,

                    evidenceIds.Where(pair.Value.Contains).ToList())))

                .Where(association => association.EvidenceIds.Count > 0).ToList();

            return new CodeDiscoveryReviewGraphRelation(relation.Id, relation.From, relation.To, relation.Kind,

                evidenceIds, associations);

        }).ToList();



        var focusedRelations = selected.GraphRelations.Where(edge => edge.From == selected.Focus || edge.To == selected.Focus)

            .Select(edge => edge.Id).ToHashSet(StringComparer.Ordinal);

        int CitationPriority(CodeDiscoveryReviewCitationUse use)

        {

            if (use.TargetType != "relation") return graphNodeId is null ? 0 : 1;

            if (!focusedRelations.Contains(use.TargetId)) return 2;

            return graphNodeId is null ? 1 : 0;

        }

        var evidenceIds = uses.Keys.OrderBy(id => uses[id].Min(CitationPriority)).ThenBy(id => id, StringComparer.Ordinal).ToList();

        var includedIds = evidenceIds.Take(limits.MaxEvidenceReferences).ToList();

        cancellation.ThrowIfCancellationRequested();

        var excerpts = includedIds.Count == 0

            ? new Dictionary<string, AblEvidenceExcerpt>(StringComparer.Ordinal)

            : ReadAblEvidenceBatch(sourceId, root, selected.Snapshot.Id, includedIds, cancellation)

                .ToDictionary(item => item.Evidence.Id, StringComparer.Ordinal);

        var citations = includedIds.Select(id =>

        {

            var excerpt = excerpts[id];

            return new CodeDiscoveryReviewCitation(id, excerpt.Evidence.UnitPath, excerpt.Evidence.Location,

                excerpt.Evidence.SourceSha256, excerpt.RangeSha256, excerpt.Text, true,

                uses[id].OrderBy(use => use.TargetType, StringComparer.Ordinal)

                    .ThenBy(use => use.TargetId, StringComparer.Ordinal)

                    .ThenBy(use => use.Aspect, StringComparer.Ordinal)

                    .ThenBy(use => use.ReferencedEvidenceId, StringComparer.Ordinal).ToList());

        }).ToList();

        cancellation.ThrowIfCancellationRequested();



        var suggestionReport = selected.Suggestion;

        return new CodeDiscoveryReviewReport(CodeDiscoveryReviewVersion, sourceId, selected.Snapshot.Id,

            selected.Snapshot.Profile.Fingerprint, selected.Graph.Generation, selected.Snapshot.IsPartial,

            selected.Plan.Id, selected.Plan.Direction, selected.Graph.DynamicMapId, selected.Graph.DataMapId,

            selected.Data.ControlMapId,

            selected.Graph.Id, selected.Result.Id, selected.Result.RootPath, selected.Result.Analysis.Complete,

            selected.Graph.Graph.Nodes.Count, selected.Graph.Graph.Edges.Count, selected.Graph.Graph.Needs.Count,

            normalizedQuery, queryTerms, searchFacets, matchTraces,

            selected.Focus,

            focusedTargetType is null && (selected.TotalGraphNodes > selected.GraphNodes.Count || selected.TotalGraphRelations > selected.GraphRelations.Count),

            selected.GraphNodes.Select(node => new CodeDiscoveryReviewGraphNode(node.Id, node.Kind, node.Label, node.UnitPath)).ToList(),

            graphRelations,

            suggestionReport is not null, suggestionReport?.Complete == true,

            suggestionReport?.ExaminedBindings ?? 0, suggestionReport?.RemainingBindings ?? 0,

            suggestionReport?.StopReasons ?? [], selected.TotalCandidates, selected.Candidates.Count,

            selected.TotalCandidates > selected.Candidates.Count, selected.Candidates,

            selected.TotalQuestions, selected.Questions.Count, selected.TotalQuestions > selected.Questions.Count,

            selected.Questions, selected.ReferenceIds.Count, citations.Count, evidenceIds.Count > citations.Count,

            unanchored.Order(StringComparer.Ordinal).ToList(), citations,

            "Lectura de un resultado vigente de exploración estática. Los candidatos, rutas y relaciones no son ejecución, causalidad o reglas de negocio; una condición, excepción, validez o alcance desconocidos no se rellenan. Las asociaciones de navegación usan únicamente IDs de evidencia compartidos. Las citas de bytes se limitan a anclas de extracción directa aceptadas, cotejadas contra el original al abrir este expediente; los IDs derivados se conservan como referencias y no se rotulan como citas directas. No valida OpenEdge/AVM, PROPATH efectivo ni aceptación F2.",

            selected.ObjectRelations, selected.BufferFields);

    }



    private static Dictionary<string, List<string>> ReadableExtractedAnchorMap(WorkspaceState state, Snapshot snapshot, long generation,

        IReadOnlyList<string> referencedIds)

    {

        bool IsReadable(EvidenceRecord evidence)

        {

            if (evidence.Support != Support.Extraido || evidence.Obsolete || evidence.SnapshotId != snapshot.Id

                || evidence.SourceId != snapshot.SourceId || evidence.ProfileId != snapshot.Profile.Fingerprint

                || evidence.Generation != generation || evidence.ProducerTaskId is not { } producerId

                || !state.Tasks.TryGetValue(producerId, out var producer)) return false;

            return producer.Kind is AblAnalyzer.ExtractKind or AblStructureAnalyzer.ExtractKind or AblCallAnalyzer.ExtractKind

                or AblStructureAnalyzer.PreviousV6ExtractKind or AblStructureAnalyzer.PreviousV5ExtractKind or AblStructureAnalyzer.PreviousV4ExtractKind or AblStructureAnalyzer.PreviousV3ExtractKind or AblStructureAnalyzer.PreviousExtractKind
        or AblStructureAnalyzer.LegacyExtractKind or AblSchemaAnalyzer.ExtractKind or AblSchemaAnalyzer.PreviousExtractKind or AblSchemaAnalyzer.LegacyExtractKind

                or AblControlAnalyzer.ExtractKind or AblControlAnalyzer.ObjectScopesExtractKind or AblControlAnalyzer.LegacyExtractKind

                or AblDataAnalyzer.ExtractKind or AblDataAnalyzer.RecordCopyExtractKind or AblDataAnalyzer.PreCopyExtractKind or AblDataAnalyzer.TargetOnlyExtractKind or AblDataAnalyzer.PriorExtractKind or AblDataAnalyzer.PreviousExtractKind or AblDataAnalyzer.LegacyExtractKind

                || producer.Kind == AblMemberAssignmentAnalyzer.ExtractKind && state.MemberAssignmentUnits.Values.Any(unit =>

                    unit.TaskId == producerId && unit.Attempt == evidence.ProducerAttempt && unit.SnapshotId == snapshot.Id

                    && unit.EvidenceByItem.Values.Contains(evidence.Id, StringComparer.Ordinal))

                || producer.Kind == AblObjectRelationMapBuilder.TaskKind && state.ExploreObjectRelations.Values.Any(map =>

                    map.TaskId == producerId && map.Attempt == evidence.ProducerAttempt && map.SnapshotId == snapshot.Id

                    && map.Units.Any(unit => AblObjectRelationEvidence.Ids(unit).Contains(evidence.Id, StringComparer.Ordinal)));

        }



        var anchorsByRange = state.Evidence.Values.Where(IsReadable)

            .GroupBy(evidence => (evidence.UnitPath, evidence.SourceSha256, evidence.Location))

            .ToDictionary(group => group.Key, group => group.OrderBy(evidence => evidence.Id, StringComparer.Ordinal)

                .Take(16).Select(evidence => evidence.Id).ToList());

        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var id in referencedIds)

        {

            if (!state.Evidence.TryGetValue(id, out var referenced) || referenced.SnapshotId != snapshot.Id)

            {

                result[id] = [];

                continue;

            }

            if (IsReadable(referenced))

            {

                result[id] = [referenced.Id];

                continue;

            }

            result[id] = anchorsByRange.GetValueOrDefault((referenced.UnitPath, referenced.SourceSha256, referenced.Location)) ?? [];

        }

        return result;

    }

    private static CodeDiscoveryReviewMatchTrace? MatchQuestion(CodeDiscoveryReviewQuestion question, IReadOnlyList<string> terms)

    {

        var values = new (string Field, string? Value)[] { ("pregunta", question.Code), ("ruta", question.UnitPath), ("nodo", question.NodeLabel) };

        return BuildTrace("openQuestion", question.Id, terms, values);

    }



    private static CodeDiscoveryReviewMatchTrace? MatchCandidate(HypothesisSuggestionItem candidate, IReadOnlyList<string> terms)

    {

        var values = new List<(string Field, string? Value)>

        {

            ("concepto", candidate.Proposal.Concept), ("resumen", candidate.Proposal.Summary),

            ("rol", candidate.Role), ("ruta", candidate.UnitPath)

        };

        values.AddRange(candidate.Proposal.Aliases.Select(alias => ("alias", (string?)alias)));

        values.AddRange(candidate.Proposal.Aspects.SelectMany(aspect => new (string, string?)[]

        {

            ("aspecto", aspect.Kind), ("detalle de aspecto", aspect.Proposal)

        }));

        return BuildTrace("candidate", candidate.Key, terms, values);

    }



    private static CodeDiscoveryReviewMatchTrace? BuildTrace(string targetType, string targetId,

        IReadOnlyList<string> terms, IReadOnlyList<(string Field, string? Value)> values)

    {

        var matches = terms.Select(term => new CodeDiscoveryReviewTermMatch(term,

                values.Where(item => item.Value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)

                    .Select(item => item.Field).Distinct(StringComparer.Ordinal).ToList(),

                values.Where(item => item.Value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)

                    .Select(item => item.Value!).Distinct(StringComparer.Ordinal).ToList()))

            .ToList();

        return matches.All(match => match.Fields.Count > 0)

            ? new CodeDiscoveryReviewMatchTrace(targetType, targetId, matches) : null;

    }

}


