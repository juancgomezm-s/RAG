namespace Rag.Core;

public sealed partial class Workspace
{
    private static List<string> SchemaSelection(WorkspaceState state, string sourceId, IEnumerable<string> schemaUnits)
    {
        Wire.Require(state.Latest.TryGetValue(sourceId, out var snapshotId), "Fuente no inventariada.");
        var paths = schemaUnits.Order(StringComparer.Ordinal).ToList();
        Wire.Require(paths.Count is >= 1 and <= 1000 && paths.Distinct(StringComparer.Ordinal).Count() == paths.Count, "Seleccione de 1 a 1000 unidades .df diferentes explícitamente.");
        var snapshot = state.Snapshots[snapshotId];
        foreach (var path in paths) Wire.Require(Paths.SafeRelative(path) && Path.GetExtension(path).Equals(".df", StringComparison.OrdinalIgnoreCase)
            && snapshot.Entries.Any(e => e.Path == path && !e.IsDirectory && e.State == EntryState.Incluida && e.Sha256 is not null), "Esquema fuera del inventario incluido/selección segura.");
        return paths;
    }
    public AblSchemaPlan PrepareSchema(string sourceId, IEnumerable<string> schemaUnits, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var paths = _store.Read(state => { RequireSourceActivation(state, sourceId, expectedSnapshotId, expectedGeneration); return SchemaSelection(state, sourceId, schemaUnits); });
        var structure = PrepareStructure(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == structure.Lexical.SnapshotId && state.SourceGenerations[sourceId] == structure.Lexical.Generation,
                "Cambió la activación al preparar esquema.");
            SchemaSelection(state, sourceId, paths); var snapshot = state.Snapshots[structure.Lexical.SnapshotId];
            var units = paths.Select(path => Add(state, snapshot, AblSchemaAnalyzer.ExtractKind, AblSchemaAnalyzer.Version + ":" + path, "Lectura .df base acotada " + AblSchemaAnalyzer.Version,
                path, [], 5, null).Id).ToList();
            var map = Add(state, snapshot, AblSchemaAnalyzer.MapKind, AblSchemaAnalyzer.Version + ":" + SchemaMapSelectionKey(paths, structure.MapTaskId), "Selección explícita .df y usos textuales; no acredita esquema desplegado.",
                null, units.Append(structure.MapTaskId).ToList(), 1, null);
            return new AblSchemaPlan(structure, paths, units, map.Id);
        });
    }
    public AblSchemaRunReport RunSchema(string sourceId, IEnumerable<string> schemaUnits, int maxTasks = 100, AblLimits? textLimits = null,
        AblStructureLimits? structureLimits = null, AblSchemaLimits? limits = null, string owner = "schema-local", int leaseSeconds = 300,
        CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); structureLimits ??= new(); limits ??= new(); textLimits.Validate(); structureLimits.Validate(); limits.Validate();
        Wire.Text(owner, "propietario"); Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto/lease inválido.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareSchema(sourceId, schemaUnits, expectedSnapshotId, expectedGeneration); RecoverExpired(); var s = plan.Structure;
        var ids = s.Lexical.UnitTaskIds.Append(s.Lexical.GraphTaskId).Concat(s.UnitTaskIds).Append(s.MapTaskId).Concat(plan.SchemaTaskIds).Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>(); var processed = 0;
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            var snapshot = GetSnapshot(claim.SnapshotId); var entry = claim.UnitPath is null ? null : snapshot.Entries.Single(e => e.Path == claim.UnitPath);
            switch (claim.Kind)
            {
                case AblAnalyzer.ExtractKind: results.Add(CompleteAblUnit(claim.Id, claim.ClaimToken!, new AblAnalyzer().Analyze(snapshot, entry!, textLimits, cancellation)).Id); break;
                case AblAnalyzer.GraphKind: if (CompleteAblGraph(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } lexical) results.Add(lexical.Id); break;
                case AblStructureAnalyzer.ExtractKind: results.Add(CompleteStructureUnit(claim.Id, claim.ClaimToken!, new AblStructureAnalyzer().Analyze(snapshot, entry!, textLimits, structureLimits, cancellation)).Id); break;
                case AblStructureAnalyzer.MapKind: if (CompleteStructureMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } structure) results.Add(structure.Id); break;
                case AblSchemaAnalyzer.ExtractKind: results.Add(CompleteSchema(claim.Id, claim.ClaimToken!, new AblSchemaAnalyzer().Analyze(snapshot, entry!, textLimits, limits, cancellation)).Id); break;
                case AblSchemaAnalyzer.MapKind: if (CompleteSchemaMap(claim.Id, claim.ClaimToken!, limits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks(); var mapState = tasks.Single(t => t.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, tasks.Count(t => plan.SchemaTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta), mapState,
            cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta", results,
            "Selección .df textual y candidatos nominales, no esquema desplegado, datos, claves de negocio o efectos ejecutados; sin aceptación F0/F1.");
    }
    internal static IEnumerable<(string Id, EvidenceLocation Location)> SchemaItems(AblSchemaDraft draft)
    {
        foreach (var obj in draft.Objects)
        {
            yield return (obj.Id, obj.Location);
            foreach (var field in obj.IndexFields) yield return (field.Id, field.Location);
        }
        foreach (var sequence in draft.Sequences ?? []) yield return (sequence.Id, sequence.Location);
        foreach (var trigger in draft.TriggerDeclarations ?? []) yield return (trigger.Id, trigger.Location);
        foreach (var declaration in draft.ValidationDeclarations ?? []) yield return (declaration.Id, declaration.Location);
    }
    public AblSchemaResult CompleteSchema(string id, string token, AblSchemaDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblSchemaAnalyzer.ExtractKind); var snapshot = state.Snapshots[task.SnapshotId];
        var unit = snapshot.Entries.Single(e => e.Path == task.UnitPath); ValidateSchemaDraft(draft, unit);
        var evidence = SchemaItems(draft).ToDictionary(item => item.Id, item => AddEvidenceInState(state, snapshot.Id, unit.Path, item.Location,
            Support.Extraido, "Definición .df textual del subconjunto; no acredita despliegue ni política de negocio.", task.Id, AblSchemaAnalyzer.Version).Id, StringComparer.Ordinal);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(draft));
        var result = new AblSchemaResult(resultId, task.Id, task.Attempts, snapshot.Id, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblSchemaAnalyzer.Version, snapshot.Profile.SchemaVersion, Now, draft, evidence); state.Schemas.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i,
            draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial, $"{AblSchemaAnalyzer.Version}: {draft.Objects.Count} objetos textuales; {resultId}.", evidence.Values.ToList()); return result;
    });
    private static bool CurrentSchema(WorkspaceState state, AblSchemaResult result) =>
        result.AdapterVersion is AblSchemaAnalyzer.Version or AblSchemaAnalyzer.HeaderPreviousVersion or AblSchemaAnalyzer.PreviousVersion
        && CurrentAbl(state, result.TaskId, result.Attempt);
    private static bool CurrentSchemaMap(WorkspaceState state, AblSchemaMap map) => CurrentAbl(state, map.TaskId, map.Attempt)
        && map.SchemaResultIds.All(id => CurrentSchema(state, state.Schemas[id]))
        && state.StructureMaps.TryGetValue(map.StructureMapId, out var s) && CurrentStructureMap(state, s)
        && s.UnitResultIds.All(id => CurrentStructure(state, state.StructureUnits[id]));
    public List<AblResultView<AblSchemaResult>> SchemaUnits(bool all = false) => _store.Read(state => state.Schemas.Values.OrderBy(r => r.UnitPath, StringComparer.Ordinal).ThenBy(r => r.CreatedUtc)
        .Select(r => new AblResultView<AblSchemaResult>(r, CurrentSchema(state, r))).Where(r => all || r.Current).ToList());
    public List<AblResultView<AblSchemaMap>> SchemaMaps(bool all = false) => _store.Read(state => state.SchemaMaps.Values.OrderBy(r => r.CreatedUtc)
        .Select(r => new AblResultView<AblSchemaMap>(r, CurrentSchemaMap(state, r))).Where(r => all || r.Current).ToList());
    internal static List<AblSchemaBinding> BuildSchemaBindings(List<AblSchemaMapObject> objects, List<AblStructureResult> units, AnalysisProfile profile,
        AblSchemaLimits limits, CancellationToken cancellation = default)
    {
        var byLocal = objects.ToDictionary(o => o.UnitResultId + ":" + o.LocalId, StringComparer.Ordinal);
        var bindings = new List<AblSchemaBinding>();
        List<AblSchemaMapObject> Tables(string name)
        {
            var parts = name.Split('.'); if (parts.Length is < 1 or > 2) return [];
            return objects.Where(o => o.Definition.Kind == "Table" && o.Definition.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)
                && (parts.Length == 1 || string.Equals(o.Definition.Database, parts[0], StringComparison.OrdinalIgnoreCase))).ToList();
        }
        foreach (var unit in units)
        {
            var declarations = unit.Analysis.Declarations;
            var items = unit.Analysis.DataReferences.Select(r => (r.Id, r.Operation, r.TargetName, r.ScopeId, r.BufferDeclarationId))
                .Concat(declarations.Where(d => d.Kind == AblDeclarationKind.Buffer).Select(d => (d.Id, "BufferDeclaration", d.TargetName, d.ScopeId, (string?)null)));
            foreach (var (itemId, operation, originalTarget, scope, bufferId) in items)
            {
                cancellation.ThrowIfCancellationRequested(); Wire.Require(bindings.Count < limits.MaxBindings, "Presupuesto de vinculaciones agotado.");
                var target = originalTarget; var candidates = new List<AblSchemaMapObject>(); var status = "Unsupported"; var reason = "Destino textual fuera del subconjunto nominal.";
                var parts = target?.Split('.') ?? [];
                var visible = declarations.Where(d => d.ScopeId == scope).ToList();
                if (scope != AblStructureAnalyzer.MainScope) visible.AddRange(declarations.Where(d => d.ScopeId == AblStructureAnalyzer.MainScope && !visible.Any(v => v.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase))));
                var named = parts.Length > 0 ? visible.Where(d => d.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).ToList() : [];
                var contextual = profile.Unknowns().Count > 0 || !unit.Analysis.LocalBindingSafe || scope is null;
                if (operation != "BufferDeclaration" && named.Count > 0 && named.Any(d => d.Kind != AblDeclarationKind.Buffer))
                { status = named.Count == 1 && parts.Length == 1 ? "LocalDeclaration" : "ContextUnknown"; reason = "Nombre local/sombreado; no se interpreta como objeto de BD."; }
                else if (target is not null)
                {
                    if (operation != "BufferDeclaration" && named.Count > 0)
                    {
                        var buffer = declarations.SingleOrDefault(d => d.Id == bufferId);
                        if (named.Count != 1 || buffer?.TargetName is null) contextual = true;
                        else { target = buffer.TargetName + (parts.Length > 1 ? "." + string.Join('.', parts.Skip(1)) : ""); parts = target.Split('.'); }
                    }
                    if (operation == "ASSIGN")
                    {
                        if (parts.Length is 2 or 3)
                        {
                            var tableIds = Tables(string.Join('.', parts[..^1])).Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
                            candidates = objects.Where(o => o.Definition.Kind == "Field" && o.Definition.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)
                                && o.Definition.ParentId is not null && tableIds.Contains(byLocal[o.UnitResultId + ":" + o.Definition.ParentId].Id)).ToList();
                            status = "Nominal";
                        }
                    }
                    else if (parts.Length is 1 or 2) { candidates = Tables(target); status = "Nominal"; }
                    if (status == "Nominal")
                    {
                        status = candidates.Count switch { 0 => "MissingInSelection", 1 => "UniqueCandidate", _ => "Ambiguous" };
                        reason = status switch { "MissingInSelection" => "Sin coincidencia exacta en la selección; no prueba ausencia en BD.",
                            "UniqueCandidate" => "Coincidencia nominal única de la selección; no valida compilación, ejecución o esquema desplegado.", _ => "Varias definiciones de la selección; no se elige por orden." };
                    }
                }
                if (contextual) { status = "ContextUnknown"; reason = "Perfil, preprocesado, ámbito o buffer no confirmado; candidatos sin resolución efectiva."; }
                bindings.Add(new(Wire.Id(unit.Id, itemId), unit.Id, itemId, operation, originalTarget, status, reason,
                    candidates.Select(o => o.Id).Order(StringComparer.Ordinal).ToList(), unit.EvidenceByItem[itemId], ""));
            }
        }
        return bindings;
    }
    public AblSchemaMap? CompleteSchemaMap(string id, string token, AblSchemaLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblSchemaAnalyzer.MapKind);
            var schemas = state.Schemas.Values.Where(r => task.DependsOn.Contains(r.TaskId) && CurrentSchema(state, r) && r.Analysis.Complete).OrderBy(r => r.UnitPath, StringComparer.Ordinal).ToList();
            var structure = state.StructureMaps.Values.Single(r => task.DependsOn.Contains(r.TaskId) && CurrentAbl(state, r.TaskId, r.Attempt));
            Wire.Require(schemas.Count == task.DependsOn.Count - 1, "Faltan entradas completas de esquema.");
            return (Schemas: schemas, Structure: structure, Units: structure.UnitResultIds.Select(unitId => state.StructureUnits[unitId]).ToList(), Snapshot: state.Snapshots[task.SnapshotId]);
        });
        if (input.Schemas.Sum(s => (long)s.Analysis.Objects.Count) > limits.MaxObjects || input.Schemas.Sum(s => s.Analysis.Objects.Sum(o => (long)o.IndexFields.Count)) > limits.MaxIndexFields
            || input.Units.Sum(u => (long)u.Analysis.DataReferences.Count + u.Analysis.Declarations.Count(d => d.Kind == AblDeclarationKind.Buffer)) > limits.MaxBindings)
        { Finish(id, token, WorkState.Parcial, "Presupuesto de objetos/campos de índice/vinculaciones del mapa agotado; entradas conservadas."); return null; }
        try
        {
            var objects = new List<AblSchemaMapObject>();
            foreach (var unit in input.Schemas) foreach (var obj in unit.Analysis.Objects)
            { cancellation.ThrowIfCancellationRequested(); objects.Add(new(Wire.Id(unit.Id, obj.Id), obj.Id, unit.Id, obj, unit.EvidenceByItem[obj.Id])); }
            var bindings = BuildSchemaBindings(objects, input.Units, input.Snapshot.Profile, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblSchemaAnalyzer.MapKind);
                Wire.Require(input.Schemas.All(s => CurrentSchema(state, s)) && CurrentAbl(state, input.Structure.TaskId, input.Structure.Attempt)
                    && input.Units.All(u => CurrentStructure(state, u)), "Entradas de esquema cambiaron durante el mapa.");
                var finalBindings = bindings.Select(b =>
                {
                    var source = state.Evidence[b.SourceEvidenceId]; var e = AddEvidenceInState(state, task.SnapshotId, source.UnitPath, source.Location, Support.Inferido,
                        "Vinculación de esquema " + b.Status + ": " + b.Id + "; candidatos " + Wire.Encode(b.CandidateIds) + "; " + b.Reason, task.Id, AblSchemaAnalyzer.Version);
                    return b with { EvidenceId = e.Id };
                }).ToList();
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(objects), Wire.Encode(finalBindings));
                var result = new AblSchemaMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblSchemaAnalyzer.Version,
                    input.Snapshot.Profile.SchemaVersion, Now, input.Schemas.Select(s => s.UnitPath).ToList(), input.Schemas.Select(s => s.Id).ToList(), input.Structure.Id, objects, finalBindings, limits);
                state.SchemaMaps.Add(result.Id, result);
                foreach (var binding in finalBindings.Where(b => b.Status != "UniqueCandidate" && b.Status != "LocalDeclaration")) Add(state, input.Snapshot, "abl.hueco.v1", result.Id + ":" + binding.Id,
                    binding.Status + ": " + binding.Reason, state.StructureUnits[binding.StructureResultId].UnitPath, [task.Id], 10, binding.Reason);
                SetAblOutcome(task, WorkState.Resuelta, $"Selección .df {result.Id}: {objects.Count} objetos, {finalBindings.Count} usos; no resolución AVM.", finalBindings.Select(b => b.EvidenceId).ToList()); return result;
            });
        }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa de esquema cancelado, sin publicación completa."); return null; }
    }
    private static AblSchemaMap RequireSchemaMap(WorkspaceState state, string mapId)
    { Wire.Require(state.SchemaMaps.TryGetValue(mapId, out var map) && CurrentSchemaMap(state, map), "Mapa de esquema desconocido/obsoleto."); return map; }
    public List<AblSchemaBinding> SchemaBindings(string mapId, string? unitPath = null) => _store.Read(state =>
    {
        var map = RequireSchemaMap(state, mapId);
        if (unitPath is not null) Wire.Require(state.StructureMaps[map.StructureMapId].UnitResultIds.Any(id => state.StructureUnits[id].UnitPath == unitPath), "Unidad fuera del mapa.");
        return map.Bindings.Where(b => unitPath is null || state.StructureUnits[b.StructureResultId].UnitPath == unitPath).ToList();
    });
    public AblSchemaLookup LookupSchema(string mapId, string kind, string name) => _store.Read<AblSchemaLookup>(state =>
    {
        Wire.Require(new[] { "Database", "Table", "Field", "Index" }.Contains(kind), "Tipo de objeto de esquema inválido."); Wire.Text(name, "nombre de objeto");
        var map = RequireSchemaMap(state, mapId); var byLocal = map.Objects.ToDictionary(o => o.UnitResultId + ":" + o.LocalId, StringComparer.Ordinal);
        string Qualified(AblSchemaMapObject obj)
        {
            var d = obj.Definition; var prefix = d.Database is null ? "" : d.Database + ".";
            return (d.Kind is "Field" or "Index" ? prefix + byLocal[obj.UnitResultId + ":" + d.ParentId].Definition.Name + "." : d.Kind == "Table" ? prefix : "") + d.Name;
        }
        var candidates = map.Objects.Where(o => o.Definition.Kind == kind && (Qualified(o).Equals(name, StringComparison.OrdinalIgnoreCase)
            || Qualified(o).EndsWith("." + name, StringComparison.OrdinalIgnoreCase))).ToList(); var ids = candidates.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return new(map.Id, kind, name, candidates, map.Bindings.Where(b => b.CandidateIds.Any(ids.Contains)).ToList(),
            "Consulta del subconjunto seleccionado; coincidencias exactas/sufijo cualificado, no descubre relaciones, datos o autorización empresarial.");
    });
}
