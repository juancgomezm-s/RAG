namespace Rag.Core;

public sealed partial class Workspace
{
    private const string ProfileIncludeScope = "Proyección preprocesada candidata de macros declaradas en perfil e includes acotados; no equivale a PREPROCESS/COMPILE ni a estado AVM.";

    internal static void ValidateProfileIncludeDraft(AblProfileIncludeDraft draft, InventoryEntry unit, AnalysisProfile profile)
    {
        var byteCount = unit.Bytes ?? throw new InvalidOperationException("Unidad de includes de perfil sin tamaño verificable.");
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.ProfileFingerprint == profile.Fingerprint && draft.Markers is not null && draft.Diagnostics is not null
            && draft.Markers.Count <= draft.Limits.MaxMarkers && draft.RemainingTokens >= 0,
            "Draft de includes de perfil no coincide con perfil/límites.");
        Wire.Require(draft.ContentOffset >= 0 && draft.ContentLength >= 0 && draft.ContentOffset <= byteCount
            && draft.ContentLength <= byteCount - draft.ContentOffset
            && (!draft.ContentKnown || draft.ContentLength == byteCount - draft.ContentOffset)
            && (draft.ContentKnown || draft.ContentOffset == 0 && draft.ContentLength == 0)
            && draft.SpaceBytes is >= 0 and <= 4
            && (!draft.Complete || draft.RemainingTokens == 0 && draft.ContentKnown),
            "Rangos/encoding incompletos en draft de includes de perfil.");
        bool Valid(EvidenceLocation location) => location.ByteOffset >= draft.ContentOffset && location.ByteLength > 0
            && location.ByteLength <= draft.ContentLength && location.ByteOffset - draft.ContentOffset <= draft.ContentLength - location.ByteLength;
        var previous = draft.ContentOffset;
        foreach (var marker in draft.Markers)
        {
            Wire.Require(marker.Kind is "Include" or "OpaqueInclude" or "UnsupportedInclude" or "MacroReference"
                    or "PositionalArgument" or "EmptyReference" or "OpaqueMacro"
                && Valid(marker.Location) && marker.Location.ByteOffset >= previous && marker.Arguments is not null
                && marker.Arguments.Count <= 32,
                "Marcador de includes de perfil inválido, solapado o fuera de bytes.");
            Wire.Require(marker.Target is null || AblIncludePreprocessingAnalyzer.SafeTarget(marker.Target),
                "Target de includes de perfil fuera del inventario/subconjunto.");
            Wire.Require(marker.Kind != "Include" || marker.Target is not null, "Include seguro sin target literal.");
            Wire.Require(marker.Kind is not ("MacroReference" or "PositionalArgument") || marker.Target is null,
                "Referencia de sustitución no puede convertirse en ruta de include.");
            if (marker.Kind == "MacroReference")
                Wire.Require(marker.Name is not null && AblIncludePreprocessingAnalyzer.ParseMacro("&" + marker.Name, out _)
                    && marker.Ordinal is null, "Referencia de macro sin nombre válido.");
            if (marker.Kind == "PositionalArgument")
                Wire.Require(marker.Name is null && marker.Ordinal is >= 1 and <= 32, "Referencia posicional fuera del subconjunto.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var ordinals = new HashSet<int>();
            string? argumentMode = null;
            foreach (var argument in marker.Arguments)
            {
                Wire.Require(Valid(argument.ValueLocation) && argument.ValueLocation.ByteOffset >= marker.Location.ByteOffset
                    && argument.ValueLocation.ByteOffset + argument.ValueLocation.ByteLength <= marker.Location.ByteOffset + marker.Location.ByteLength,
                    "Argumento de include sin rango original contenido en su invocación.");
                if (argument.Kind == "Named")
                {
                    argumentMode ??= "Named";
                    Wire.Require(argumentMode == "Named" && argument.Name is { Length: > 0 and <= 128 }
                        && AblIncludePreprocessingAnalyzer.ParseMacro("&" + argument.Name, out _) && argument.Ordinal is null && names.Add(argument.Name),
                        "Argumento nombrado inválido/duplicado.");
                }
                else if (argument.Kind == "Positional")
                {
                    argumentMode ??= "Positional";
                    Wire.Require(argumentMode == "Positional" && argument.Name is null
                        && argument.Ordinal is >= 1 and <= 32 && ordinals.Add(argument.Ordinal.Value),
                        "Argumento posicional inválido/duplicado o mezclado con nombres.");
                }
                else throw new InvalidOperationException("Tipo de argumento de include de perfil no permitido.");
            }
            if (argumentMode == "Positional")
                Wire.Require(ordinals.Order().SequenceEqual(Enumerable.Range(1, ordinals.Count)),
                    "Argumentos posicionales no son contiguos/ordenados.");
            Wire.Require(marker.Kind == "Include" || marker.Arguments.Count == 0,
                "Marcador opaco no puede transportar argumentos ejecutables.");
            previous = marker.Location.ByteOffset + marker.Location.ByteLength;
        }
        Wire.Require(!draft.Markers.Any(m => m.Kind is "OpaqueInclude" or "UnsupportedInclude" or "OpaqueMacro") || draft.ContextUnknown,
            "Referencia opaca presentada con contexto conocido.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Draft parcial de includes de perfil sin diagnóstico.");
        foreach (var diagnostic in draft.Diagnostics)
            Wire.Require(diagnostic.Location is null || diagnostic.Location.ByteOffset >= 0 && diagnostic.Location.ByteLength > 0
                && diagnostic.Location.ByteLength <= byteCount && diagnostic.Location.ByteOffset <= byteCount - diagnostic.Location.ByteLength,
                "Diagnóstico de includes de perfil fuera de bytes.");
    }

    public AblProfileIncludePlan PrepareIncludesProfile(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var lexical = PrepareAbl(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId
                && state.SourceGenerations.GetValueOrDefault(sourceId) == lexical.Generation,
                "Cambió la activación al preparar includes de perfil.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = lexical.UnitTaskIds.Select(id => Add(state, snapshot, AblIncludePreprocessingAnalyzer.ExtractKind,
                state.Tasks[id].UnitPath!, "Marcadores versionados de macro/include " + AblIncludePreprocessingAnalyzer.Version,
                state.Tasks[id].UnitPath, [id], 4, null).Id).ToList();
            var map = Add(state, snapshot, AblIncludePreprocessingAnalyzer.MapKind, "inventario",
                ProfileIncludeScope, null, units.Append(lexical.GraphTaskId).ToList(), 1, null);
            return new AblProfileIncludePlan(lexical, units, map.Id);
        });
    }

    public AblProfileIncludeRunReport RunIncludesProfile(string sourceId, int maxTasks = 100, AblLimits? textLimits = null,
        AblIncludeLimits? limits = null, string owner = "includes-profile-local", int leaseSeconds = 300,
        CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400,
            "Presupuesto/lease de includes de perfil inválido.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareIncludesProfile(sourceId, expectedSnapshotId, expectedGeneration); RecoverExpired(); var processed = 0; var results = new List<string>();
        var ids = plan.Lexical.UnitTaskIds.Append(plan.Lexical.GraphTaskId).Concat(plan.UnitTaskIds).Append(plan.MapTaskId)
            .ToHashSet(StringComparer.Ordinal);
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente);
            if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            var snapshot = GetSnapshot(claim.SnapshotId);
            switch (claim.Kind)
            {
                case AblAnalyzer.ExtractKind:
                    results.Add(CompleteAblUnit(claim.Id, claim.ClaimToken!, new AblAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(e => e.Path == claim.UnitPath), textLimits, cancellation)).Id); break;
                case AblAnalyzer.GraphKind:
                    if (CompleteAblGraph(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } graph) results.Add(graph.Id); break;
                case AblIncludePreprocessingAnalyzer.ExtractKind:
                    results.Add(CompleteProfileIncludes(claim.Id, claim.ClaimToken!, new AblIncludePreprocessingAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(e => e.Path == claim.UnitPath), textLimits, limits, cancellation)).Id); break;
                case AblIncludePreprocessingAnalyzer.MapKind:
                    if (CompleteProfileIncludeMap(claim.Id, claim.ClaimToken!, limits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks(); var state = tasks.Single(t => t.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        var exhausted = ProfileIncludeMaps().FirstOrDefault(m => m.Result.TaskId == plan.MapTaskId)?.Result.Projection.BudgetExhausted ?? false;
        return new(plan, processed, tasks.Count(t => plan.UnitTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta),
            state, cancellation.IsCancellationRequested, processed == maxTasks && state != "Resuelta" || exhausted, results,
            ProfileIncludeScope + " Perfil, definiciones y ramas no declaradas se conservan como desconocidas.");
    }

    internal static IEnumerable<(string Id, EvidenceLocation Location)> ProfileIncludeItems(AblProfileIncludeDraft draft)
    {
        if (draft.ContentKnown && draft.ContentLength > 0)
            yield return ("content", new(draft.ContentOffset, draft.ContentLength, null));
        foreach (var marker in draft.Markers) yield return (marker.Id, marker.Location);
    }

    public AblProfileIncludeResult CompleteProfileIncludes(string id, string token, AblProfileIncludeDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblIncludePreprocessingAnalyzer.ExtractKind);
        var lexical = state.AblUnits.Values.Single(u => task.DependsOn.Contains(u.TaskId)
            && CurrentAbl(state, u.TaskId, u.Attempt) && u.Analysis.Complete);
        var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(e => e.Path == task.UnitPath);
        ValidateProfileIncludeDraft(draft, unit, snapshot.Profile);
        var evidence = ProfileIncludeItems(draft).ToDictionary(item => item.Id, item => AddEvidenceInState(state,
            task.SnapshotId, unit.Path, item.Location, Support.Extraido,
            "Marcador o rango de bytes original para proyección de includes del perfil; sin expansión AVM.", task.Id,
            AblIncludePreprocessingAnalyzer.Version).Id, StringComparer.Ordinal);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), lexical.Id,
            AblIncludePreprocessingAnalyzer.Version, Wire.Encode(draft));
        var result = new AblProfileIncludeResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId,
            task.Generation, unit.Path, unit.Sha256!, AblIncludePreprocessingAnalyzer.Version, lexical.Id, Now, draft, evidence);
        (state.IncludeProfilePreprocessing ??= new()).Units.Add(result.Id, result);
        foreach (var diagnostic in draft.Diagnostics)
            Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + diagnostic.Code,
                diagnostic.Code + ": " + diagnostic.Message, unit.Path, [task.Id], 10, diagnostic.Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial,
            $"Marcadores perfil/includes {AblIncludePreprocessingAnalyzer.Version}: {draft.Markers.Count}; {resultId}.", evidence.Values.ToList());
        return result;
    });

    private static bool CurrentProfileInclude(WorkspaceState state, AblProfileIncludeResult result) =>
        CurrentAbl(state, result.TaskId, result.Attempt)
        && state.AblUnits.TryGetValue(result.LexicalResultId, out var input)
        && CurrentAbl(state, input.TaskId, input.Attempt);

    private static bool CurrentProfileIncludeMap(WorkspaceState state, AblProfileIncludeMap map) =>
        CurrentAbl(state, map.TaskId, map.Attempt)
        && state.IncludeProfilePreprocessing is { } includeState
        && map.UnitResultIds.All(id => includeState.Units.TryGetValue(id, out var unit) && CurrentProfileInclude(state, unit))
        && state.AblGraphs.TryGetValue(map.LexicalGraphId, out var graph)
        && CurrentAbl(state, graph.TaskId, graph.Attempt);

    public List<AblResultView<AblProfileIncludeResult>> ProfileIncludeUnits(bool all = false) =>
        _store.Read(state => (state.IncludeProfilePreprocessing is { } includeState
                ? includeState.Units.Values : Enumerable.Empty<AblProfileIncludeResult>())
            .OrderBy(u => u.UnitPath, StringComparer.Ordinal).ThenBy(u => u.CreatedUtc)
            .Select(u => new AblResultView<AblProfileIncludeResult>(u, CurrentProfileInclude(state, u)))
            .Where(u => all || u.Current).ToList());

    public List<AblResultView<AblProfileIncludeMap>> ProfileIncludeMaps(bool all = false) =>
        _store.Read(state => (state.IncludeProfilePreprocessing is { } includeState
                ? includeState.Maps.Values : Enumerable.Empty<AblProfileIncludeMap>())
            .OrderBy(m => m.CreatedUtc).Select(m => new AblResultView<AblProfileIncludeMap>(m, CurrentProfileIncludeMap(state, m)))
            .Where(m => all || m.Current).ToList());

    public AblProfileIncludeMap? CompleteProfileIncludeMap(string id, string token, AblIncludeLimits? limits = null,
        CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblIncludePreprocessingAnalyzer.MapKind);
            var includeState = state.IncludeProfilePreprocessing;
            var units = includeState?.Units.Values.Where(u => task.DependsOn.Contains(u.TaskId)
                && CurrentProfileInclude(state, u) && u.Analysis.Complete).OrderBy(u => u.UnitPath, StringComparer.Ordinal).ToList() ?? [];
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan salidas completas de marcadores de perfil/includes.");
            var graph = state.AblGraphs.Values.Single(g => task.DependsOn.Contains(g.TaskId)
                && CurrentAbl(state, g.TaskId, g.Attempt));
            var snapshot = state.Snapshots[task.SnapshotId]; return (Units: units, Graph: graph, Snapshot: snapshot);
        });
        try
        {
            var projection = AblProfileIncludeProjection.Build(input.Units, input.Graph, input.Snapshot, limits, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblIncludePreprocessingAnalyzer.MapKind);
                Wire.Require(input.Units.All(u => CurrentProfileInclude(state, u))
                    && CurrentAbl(state, input.Graph.TaskId, input.Graph.Attempt)
                    && state.Latest.GetValueOrDefault(task.SourceId) == task.SnapshotId
                    && state.SourceGenerations.GetValueOrDefault(task.SourceId) == task.Generation
                    && input.Snapshot.Profile.Fingerprint == task.ProfileId,
                    "Entradas/perfil cambiaron durante la proyección; no se publica el mapa.");
                var sourceById = input.Units.ToDictionary(u => u.Id, StringComparer.Ordinal);
                var segments = projection.Segments.Select(segment =>
                {
                    string? sourceEvidence = null;
                    if (segment.SourceLocation is { } source)
                    {
                        Wire.Require(segment.SourceUnitResultId is not null && sourceById.ContainsKey(segment.SourceUnitResultId),
                            "Tramo con bytes originales sin unidad de origen.");
                        var sourceUnit = sourceById[segment.SourceUnitResultId!];
                        sourceEvidence = AddEvidenceInState(state, task.SnapshotId, sourceUnit.UnitPath, source, Support.Extraido,
                            "Bytes originales mapeados en proyección de perfil/includes; sin significado AVM confirmado.", task.Id,
                            AblIncludePreprocessingAnalyzer.Version).Id;
                    }
                    var anchorUnit = sourceById[segment.AnchorUnitResultId];
                    var relation = AddEvidenceInState(state, task.SnapshotId, anchorUnit.UnitPath, segment.AnchorLocation,
                        Support.Inferido, "Coordenada virtual candidata " + segment.Kind + "; una sustitución de perfil no tiene rango físico propio.",
                        task.Id, AblIncludePreprocessingAnalyzer.Version);
                    return segment with { SourceEvidenceId = sourceEvidence, EvidenceId = relation.Id };
                }).ToList();
                var occurrences = projection.Occurrences.Select(occurrence =>
                {
                    var markerUnit = sourceById[occurrence.UnitResultId];
                    var marker = markerUnit.Analysis.Markers.Single(m => m.Id == occurrence.MarkerId);
                    string? targetEvidence = null;
                    if (occurrence.Binding == "IncludeArgument")
                    {
                        var segment = segments.Single(s => s.OccurrenceId == occurrence.Id && s.Kind == "ArgumentSubstitution");
                        targetEvidence = segment.SourceEvidenceId;
                    }
                    else if (occurrence.Binding == "CandidateExpanded" && occurrence.TargetUnitResultId is { } targetId
                        && sourceById[targetId].EvidenceByItem.TryGetValue("content", out var targetContent))
                        targetEvidence = targetContent;
                    var relation = AddEvidenceInState(state, task.SnapshotId, markerUnit.UnitPath, marker.Location,
                        Support.Inferido, "Invocación/sustitución " + occurrence.Binding + "; no confirma actividad en AVM.", task.Id,
                        AblIncludePreprocessingAnalyzer.Version);
                    return occurrence with { TargetEvidenceId = targetEvidence, EvidenceId = relation.Id };
                }).ToList();
                projection = projection with { Segments = segments, Occurrences = occurrences };
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    AblIncludePreprocessingAnalyzer.Version, Wire.Encode(projection));
                var result = new AblProfileIncludeMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId,
                    task.Generation, AblIncludePreprocessingAnalyzer.Version, Now, input.Graph.Id, input.Units.Select(u => u.Id).ToList(), projection, limits);
                (state.IncludeProfilePreprocessing ??= new()).Maps.Add(result.Id, result);
                foreach (var root in projection.Roots.SelectMany((r, ri) => r.Issues.Select((issue, ii) => (r, ri, issue, ii))))
                {
                    var unit = sourceById[root.issue.UnitResultId];
                    Add(state, input.Snapshot, root.issue.Code == "INCLUDES_CYCLE" ? "abl.ciclo.v1" : "abl.hueco.v1",
                        result.Id + ":" + root.ri + ":" + root.ii, root.issue.Code + ": " + root.issue.Message,
                        unit.UnitPath, [task.Id], 10, root.issue.Message);
                }
                SetAblOutcome(task, projection.Complete ? WorkState.Resuelta : WorkState.Parcial,
                    $"Proyección de perfil/includes {resultId}: {projection.Roots.Count} raíces, {segments.Count} tramos; completa en subconjunto: {projection.Complete}.",
                    segments.Select(s => s.EvidenceId).Concat(segments.Select(s => s.SourceEvidenceId).OfType<string>())
                        .Concat(occurrences.Select(o => o.EvidenceId)).ToList());
                return result;
            });
        }
        catch (OperationCanceledException)
        {
            Finish(id, token, WorkState.Parcial, "Proyección de perfil/includes cancelada; no se publica mapa."); return null;
        }
    }

    public AblProfileIncludeLocation LocateProfileInclude(string mapId, string rootPath, long virtualOffset) => _store.Read<AblProfileIncludeLocation>(state =>
    {
        var map = RequireProfileIncludeMap(state, mapId); var root = map.Projection.Roots.SingleOrDefault(r => r.UnitPath == rootPath);
        if (root is null) throw new InvalidOperationException("Raíz fuera de la proyección.");
        Wire.Require(virtualOffset >= 0
            && (virtualOffset < root.VirtualLength || virtualOffset == 0 && root.VirtualLength == 0), "Offset virtual fuera de la proyección.");
        var segments = map.Projection.Segments.Where(s => s.RootId == root.Id).ToList();
        var segment = segments.SingleOrDefault(s => virtualOffset >= s.VirtualOffset && virtualOffset < s.VirtualOffset + s.VirtualLength);
        var allOccurrences = map.Projection.Occurrences.ToDictionary(o => o.Id, StringComparer.Ordinal);
        var chain = new List<AblProfileIncludeOccurrence>(); var occurrenceId = segment?.OccurrenceId;
        while (occurrenceId is not null) { var occurrence = allOccurrences[occurrenceId]; chain.Add(occurrence); occurrenceId = occurrence.ParentId; }
        var source = segment?.SourceUnitResultId is { } unitId ? state.IncludeProfilePreprocessing!.Units[unitId] : null;
        return new AblProfileIncludeLocation(map.Id, root, virtualOffset, segment, source?.UnitPath, source?.SourceSha256,
            segment?.SourceLocation is { } range ? range.ByteOffset + virtualOffset - segment.VirtualOffset : null,
            chain, ProfileIncludeScope + " Las sustituciones de perfil se anclan al marcador y no reclaman bytes fuente.");
    });

    public AblProfileIncludeSourceQuery IncludeProfileSource(string mapId, string unitPath, long byteOffset,
        string? rootPath = null, int maxResults = 200) => _store.Read(state => IncludeProfileSourceInState(state, mapId, unitPath, byteOffset, rootPath, maxResults));

    private static AblProfileIncludeSourceQuery IncludeProfileSourceInState(WorkspaceState state, string mapId, string unitPath,
        long byteOffset, string? rootPath, int maxResults)
    {
        Wire.Require(maxResults is >= 1 and <= 10000, "Límite de resultados de procedencia inválido.");
        var map = RequireProfileIncludeMap(state, mapId); var includeState = state.IncludeProfilePreprocessing!;
        var unit = map.UnitResultIds.Select(id => includeState.Units[id]).SingleOrDefault(u => u.UnitPath == unitPath);
        Wire.Require(unit is not null, "Unidad fuera del mapa de includes de perfil.");
        var byteLength = state.Snapshots[map.SnapshotId].Entries.Single(e => e.Path == unitPath).Bytes!.Value;
        Wire.Require(byteOffset >= 0 && (byteOffset < byteLength || byteOffset == 0 && byteLength == 0), "Offset original fuera de bytes.");
        var roots = map.Projection.Roots.Where(r => rootPath is null || r.UnitPath == rootPath).ToDictionary(r => r.Id, StringComparer.Ordinal);
        Wire.Require(rootPath is null || roots.Count > 0, "Raíz fuera de la proyección.");
        var mappings = map.Projection.Segments.Where(s => roots.ContainsKey(s.RootId) && s.SourceUnitResultId == unit.Id
            && s.SourceLocation is { } location && byteOffset >= location.ByteOffset && byteOffset < location.ByteOffset + location.ByteLength)
            .Select(s => new AblProfileIncludeOrigin(roots[s.RootId].UnitPath, s.Id,
                s.VirtualOffset + byteOffset - s.SourceLocation!.ByteOffset, s.Kind, s.OccurrenceId, s.SourceEvidenceId, s.EvidenceId)).ToList();
        var markerIds = unit.Analysis.Markers.Where(m => byteOffset >= m.Location.ByteOffset && byteOffset < m.Location.ByteOffset + m.Location.ByteLength)
            .Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var invocations = map.Projection.Occurrences.Where(o => roots.ContainsKey(o.RootId) && o.UnitResultId == unit.Id && markerIds.Contains(o.MarkerId)).ToList();
        var selected = mappings.Take(maxResults).ToList(); var calls = invocations.Take(Math.Max(0, maxResults - selected.Count)).ToList();
        return new(map.Id, unitPath, byteOffset, selected, calls, map.Projection.Complete,
            selected.Count + calls.Count < mappings.Count + invocations.Count,
            ProfileIncludeScope + " Múltiples invocaciones conservan coordenadas distintas; origen de define es el perfil, no bytes ficticios.");
    }

    private static AblProfileIncludeMap RequireProfileIncludeMap(WorkspaceState state, string mapId)
    {
        Wire.Require(state.IncludeProfilePreprocessing is not null
            && state.IncludeProfilePreprocessing.Maps.ContainsKey(mapId), "Mapa de includes de perfil desconocido.");
        var map = state.IncludeProfilePreprocessing!.Maps[mapId];
        Wire.Require(CurrentProfileIncludeMap(state, map), "Mapa de includes de perfil obsoleto.");
        return map;
    }
}
