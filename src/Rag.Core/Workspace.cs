namespace Rag.Core;



public sealed partial class Workspace

{

    private static bool ManagedAbl(string kind) => kind is AblCodeSynthesisPlanKind or AblAnalyzer.ExtractKind or AblAnalyzer.GraphKind

        or AblStructureAnalyzer.ExtractKind or AblStructureAnalyzer.MapKind or AblCallAnalyzer.ExtractKind or AblCallAnalyzer.MapKind
        or AblStructureAnalyzer.LikeFieldsExtractKind or AblStructureAnalyzer.LikeFieldsMapKind or AblStructureAnalyzer.FieldLikeExtractKind or AblStructureAnalyzer.PreviousV8ExtractKind or AblStructureAnalyzer.FieldLikeMapKind or AblStructureAnalyzer.PreviousV8MapKind or AblStructureAnalyzer.PreviousV7ExtractKind or AblStructureAnalyzer.PreviousV7MapKind

        or AblStructureAnalyzer.PreviousV6ExtractKind or AblStructureAnalyzer.PreviousV5ExtractKind or AblStructureAnalyzer.PreviousV4ExtractKind or AblStructureAnalyzer.PreviousV3ExtractKind or AblStructureAnalyzer.PreviousExtractKind
        or AblStructureAnalyzer.LegacyExtractKind or AblStructureAnalyzer.LegacyMapKind or AblStructureAnalyzer.PreviousV4MapKind or AblStructureAnalyzer.PreviousV3MapKind or AblStructureAnalyzer.PreviousMapKind

        or AblValueAnalyzer.ExtractKind or AblValueAnalyzer.MapKind or AblControlAnalyzer.ExtractKind or AblControlAnalyzer.MapKind

        or AblControlAnalyzer.ObjectScopesExtractKind or AblControlAnalyzer.ObjectScopesMapKind or AblControlAnalyzer.LegacyExtractKind or AblControlAnalyzer.LegacyMapKind

        or AblSchemaAnalyzer.ExtractKind or AblSchemaAnalyzer.MapKind or AblModuleAnalyzer.ExtractKind or AblModuleAnalyzer.MapKind

        or AblSchemaAnalyzer.PreviousExtractKind or AblSchemaAnalyzer.PreviousMapKind

        or AblSchemaAnalyzer.LegacyExtractKind or AblSchemaAnalyzer.LegacyMapKind

        or AblIncludeAnalyzer.ExtractKind or AblIncludeAnalyzer.MapKind or AblDynamicAnalyzer.ExtractKind or AblDynamicAnalyzer.MapKind
        or AblDynamicAnalyzer.LegacyExtractKind or AblDynamicAnalyzer.LegacyMapKind
        or AblDynamicAnalyzer.PreviousExtractKind or AblDynamicAnalyzer.PreviousMapKind

        or AblDataAnalyzer.ExtractKind or AblDataAnalyzer.MapKind or AblExploreGraphBuilder.GraphKind or AblExploreGraphBuilder.WalkKind or AblObjectRelationMapBuilder.TaskKind or AblBufferFieldMapBuilder.TaskKind

        or AblMemberAssignmentAnalyzer.ExtractKind or AblMemberAssignmentAnalyzer.MapKind

        or AblDataAnalyzer.RecordCopyExtractKind or AblDataAnalyzer.PreCopyExtractKind or AblDataAnalyzer.TargetOnlyExtractKind or AblDataAnalyzer.PriorExtractKind or AblDataAnalyzer.PreviousExtractKind or AblDataAnalyzer.RecordCopyMapKind or AblDataAnalyzer.PreCopyMapKind or AblDataAnalyzer.TargetOnlyMapKind or AblDataAnalyzer.PriorMapKind or AblDataAnalyzer.PreviousMapKind

        or AblDataAnalyzer.LegacyExtractKind or AblDataAnalyzer.LegacyMapKind

        or HypothesisProjection.Kind or HypothesisProjection.ContrastKind or HypothesisEvaluationProjection.Kind or EvaluationReferenceProjection.Kind or EvaluationCampaignProjection.Kind or DiscoveryContract.Kind or EvidenceAuditProjection.Kind or PackageComparisonProjection.Kind or SchemaTypeProjection.Kind or DataLineageProjection.Kind or DataLineageProjection.TableIdentityKind or DataLineageProjection.PreviousKind or DataLineageProjection.LegacyKind or DocumentTextExtraction.Kind or DocumentContextProjection.Kind or DocumentProposalProjection.Kind or DocumentEvaluationProjection.Kind;

    private readonly WorkspaceStore _store;

    private readonly TimeProvider _clock;

    public Workspace(string stateDirectory, TimeProvider? clock = null) : this(new WorkspaceStore(stateDirectory), clock) { }

    internal Workspace(WorkspaceStore store, TimeProvider? clock)

    { _store = store; _clock = clock ?? TimeProvider.System; }

    public static Workspace OpenReadOnly(string stateDirectory) => new(WorkspaceStore.OpenReadOnly(stateDirectory), null);

    public long Initialize() => _store.Update(state => state.Revision + 1);

    private DateTimeOffset Now => _clock.GetUtcNow();



    public ScanCommit Scan(string root, string sourceId, AnalysisProfile profile,

        IEnumerable<string>? extensions = null, CancellationToken cancellation = default)

    {

        Paths.Separate(root, _store.DirectoryPath);

        var snapshot = new InventoryScanner(_clock).Scan(root, sourceId, profile, extensions, cancellation);

        return Commit(snapshot);

    }



    public ScanCommit Commit(Snapshot snapshot, string? expectedSnapshotId = null, long? expectedGeneration = null) => _store.Update(state =>

    {

        Paths.Separate(snapshot.Root, _store.DirectoryPath);

        Wire.Require(snapshot.Id == snapshot.CalculateId(), "La instantánea no conserva su identidad.");

        Snapshot? previous = state.Latest.TryGetValue(snapshot.SourceId, out var previousId) ? state.Snapshots[previousId] : null;

        RequireSourceActivation(state, snapshot.SourceId, expectedSnapshotId, expectedGeneration);

        if (previous is not null)

            Wire.Require(Paths.Full(previous.Root) == Paths.Full(snapshot.Root), "Un identificador de fuente no puede cambiar de raíz.");

        var diff = InventoryScanner.Diff(previous, snapshot);

        if (previous?.Id == snapshot.Id) return new(previous, diff, 0, 0, true);

        state.Snapshots.TryAdd(snapshot.Id, snapshot);

        snapshot = state.Snapshots[snapshot.Id];

        state.Latest[snapshot.SourceId] = snapshot.Id;

        var generation = checked(state.SourceGenerations.GetValueOrDefault(snapshot.SourceId) + 1);

        state.SourceGenerations[snapshot.SourceId] = generation;

        var invalidated = Invalidate(state, snapshot.SourceId, snapshot.Id, generation);

        var before = state.Tasks.Count;

        foreach (var unit in snapshot.Entries.Where(x => x.State == EntryState.Incluida))

            Add(state, snapshot, "inspeccion.textual", unit.Path, "Unidad incluida pendiente de revisión integral; la extracción acotada no valida reglas.", unit.Path, [], 0, null);

        foreach (var unit in snapshot.Entries.Where(x => x.State is EntryState.Inaccesible or EntryState.Inestable))

            Add(state, snapshot, "hueco.inventario", unit.Path, unit.Reason ?? "Lectura no aceptada", unit.Path, [], 10, unit.Reason ?? "Fuente inaccesible");

        foreach (var issue in snapshot.Issues)

            Add(state, snapshot, "hueco.enumeracion", issue.Path + ":" + issue.Reason, issue.Reason, null, [], 10, issue.Reason);

        var unknown = snapshot.Profile.Unknowns();

        if (unknown.Count > 0)

            Add(state, snapshot, "hueco.configuracion", "perfil", "Configuración no confirmada: " + string.Join(", ", unknown),

                null, [], 10, "Se requiere material/configuración; no se inventan valores.");

        return new ScanCommit(snapshot, diff, state.Tasks.Count - before, invalidated, false);

    });



    private static void RequireSourceActivation(WorkspaceState state, string sourceId, string? snapshotId, long? generation)

        => Wire.Require(generation is null || state.Latest.GetValueOrDefault(sourceId) == snapshotId

            && state.SourceGenerations.GetValueOrDefault(sourceId) == generation,

            "Cambió la revisión o la activación de la fuente. Actualiza la selección.");



    private int Invalidate(WorkspaceState state, string sourceId, string currentId, long generation)

    {

        var obsolete = state.Tasks.Values.Where(x => x.SourceId == sourceId && (x.SnapshotId != currentId || x.Generation != generation))

            .Select(x => x.Id).ToHashSet(StringComparer.Ordinal);

        bool changed;

        do

        {

            changed = false;

            foreach (var task in state.Tasks.Values)

                if (!obsolete.Contains(task.Id) && task.DependsOn.Any(obsolete.Contains)) { obsolete.Add(task.Id); changed = true; }

        } while (changed);

        var count = 0;

        foreach (var id in obsolete)

        {

            var task = state.Tasks[id];

            if (task.State == WorkState.Obsoleta) continue;

            var old = task.State;

            task.State = WorkState.Obsoleta;

            ClearClaim(task);

            task.History.Add(new(Now, "invalidacion", $"Estado anterior {old}; cambió revisión de fuente o dependencia."));

            count++;

        }

        foreach (var evidence in state.Evidence.Values.ToArray())

            if ((evidence.SourceId == sourceId && (evidence.SnapshotId != currentId || evidence.Generation != generation))

                || (evidence.ProducerTaskId is not null && obsolete.Contains(evidence.ProducerTaskId)))

                state.Evidence[evidence.Id] = evidence with { Obsolete = true };

        return count;

    }



    public Snapshot GetSnapshot(string id) => _store.Read(state => SnapshotById(state, id));

    public List<Snapshot> Snapshots() => _store.Read(state => state.Snapshots.Values.OrderBy(x => x.CapturedUtc).ThenBy(x => x.Id, StringComparer.Ordinal).ToList());

    public SnapshotDiff Diff(string before, string after) => _store.Read(state => InventoryScanner.Diff(SnapshotById(state, before), SnapshotById(state, after)));

    private static Snapshot SnapshotById(WorkspaceState state, string id)

        => state.Snapshots.TryGetValue(id, out var found) ? found : throw new KeyNotFoundException("Instantánea desconocida.");



    public WorkItem Enqueue(string snapshotId, string kind, string key, string reason, string? unitPath = null,

        IEnumerable<string>? dependencies = null, int priority = 0, string? blocker = null)

        => _store.Update(state =>

        {

            Wire.Require(!kind.StartsWith("abl.", StringComparison.Ordinal), "Los tipos abl.* se generan mediante analysis prepare/run.");

            return Add(state, SnapshotById(state, snapshotId), kind, key, reason, unitPath,

                dependencies?.ToList() ?? [], priority, blocker);

        });



    private WorkItem Add(WorkspaceState state, Snapshot snapshot, string kind, string key, string reason,

        string? unit, List<string> dependencies, int priority, string? blocker)

    {

        Wire.Require(state.Latest.GetValueOrDefault(snapshot.SourceId) == snapshot.Id, "No se añade trabajo a una revisión anterior.");

        Wire.Text(kind, "tipo de tarea"); Wire.Text(key, "clave"); Wire.Text(reason, "motivo");

        Wire.Require(unit is null || snapshot.Entries.Any(x => x.Path == unit), "Unidad desconocida en esta instantánea.");

        Wire.Require(dependencies.All(state.Tasks.ContainsKey), "Una dependencia no existe.");

        var generation = state.SourceGenerations[snapshot.SourceId];

        var id = Wire.Id(snapshot.SourceId, snapshot.Id, snapshot.Profile.Fingerprint,

            generation.ToString(System.Globalization.CultureInfo.InvariantCulture), kind, key, unit ?? "");

        if (state.Tasks.TryGetValue(id, out var existing))

        {

            Wire.Require(existing.Reason == reason && existing.Priority == priority && existing.IntrinsicBlocker == blocker

                && existing.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(dependencies.Distinct().Order(StringComparer.Ordinal)),

                "La clave ya existe con otro contrato; use otra clave o una modificación explícita de dependencias.");

            return existing;

        }

        var task = new WorkItem

        {

            Id = id, SourceId = snapshot.SourceId, SnapshotId = snapshot.Id, ProfileId = snapshot.Profile.Fingerprint,

            Generation = generation,

            Kind = kind, Key = key, Reason = reason, UnitPath = unit, Priority = priority,

            DependsOn = dependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),

            IntrinsicBlocker = blocker, State = blocker is null ? WorkState.Pendiente : WorkState.Bloqueada,

            CreatedUtc = Now, History = [new(Now, "creacion", reason)]

        };

        state.Tasks.Add(id, task);

        return task;

    }



    public WorkItem Depend(string id, string predecessor) => _store.Update(state =>

    {

        var task = TaskById(state, id);

        TaskById(state, predecessor);

        Wire.Require(!ManagedAbl(task.Kind), "Las dependencias del adaptador se fijan desde el inventario.");

        Wire.Require(task.State is WorkState.Pendiente or WorkState.Bloqueada, "Solo se cambian dependencias de tareas no ejecutadas.");

        if (!task.DependsOn.Contains(predecessor, StringComparer.Ordinal))

        { task.DependsOn.Add(predecessor); task.DependsOn.Sort(StringComparer.Ordinal); task.History.Add(new(Now, "dependencia", predecessor)); }

        return task;

    });



    public List<TaskView> Tasks() => _store.Read(state => Views(state));

    private List<TaskView> Views(WorkspaceState state)

    {

        var cycles = DependencyGraph.Cycles(state.Tasks).SelectMany(x => x).ToHashSet(StringComparer.Ordinal);

        return state.Tasks.Values.OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedUtc).ThenBy(x => x.Id, StringComparer.Ordinal)

            .Select(task =>

            {

                var blockers = Blockers(state, task);

                if (cycles.Contains(task.Id)) blockers.Add("ciclo de dependencias conocido");

                var effective = task.State == WorkState.Pendiente && blockers.Count != 0 ? WorkState.Bloqueada : task.State;

                if (task.State == WorkState.EnCurso && task.LeaseUntilUtc <= Now) blockers.Add("arrendamiento vencido; se conciliará al reclamar/recover");

                return new TaskView(task, effective, blockers);

            }).ToList();

    }

    private static List<string> Blockers(WorkspaceState state, WorkItem task)

    {

        var result = new List<string>();

        if (task.IntrinsicBlocker is not null) result.Add(task.IntrinsicBlocker);

        result.AddRange(task.DependsOn.Where(x => state.Tasks[x].State != WorkState.Resuelta

            && !DocumentContextAllowsPartialDependency(state, task, x)&&!ReceiverScopeAllowsPartialDependency(state,task,x)).Select(x => "dependencia no resuelta: " + x));

        if (task.Attempts >= task.MaxAttempts && task.State == WorkState.Pendiente) result.Add("presupuesto de intentos agotado");

        return result;

    }



    public WorkItem? Claim(string owner, int leaseSeconds = 300, string? kind = null, string? sourceId = null, string? taskId = null) => _store.Update(state =>

    {

        Wire.Text(owner, "propietario");

        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease fuera de 1..86400 segundos.");

        Recover(state);

        var task = state.Tasks.Values.Where(x => x.State == WorkState.Pendiente && (kind is null || x.Kind == kind)

                && (sourceId is null || x.SourceId == sourceId) && (taskId is null || x.Id == taskId)

                && x.Attempts < x.MaxAttempts && Blockers(state, x).Count == 0)

            .OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedUtc).ThenBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault();

        if (task is null) return null;

        Wire.Require(state.Latest.GetValueOrDefault(task.SourceId) == task.SnapshotId

            && state.SourceGenerations[task.SourceId] == task.Generation, "Tarea de revisión no vigente.");

        task.State = WorkState.EnCurso; task.Owner = owner; task.ClaimToken = Guid.NewGuid().ToString("N");

        task.LeaseUntilUtc = Now.AddSeconds(leaseSeconds); task.Attempts++;

        task.History.Add(new(Now, "claim", $"{owner}; intento {task.Attempts}; lease {task.LeaseUntilUtc:O}"));

        return task;

    });



    public int RecoverExpired() => _store.Update(Recover);

    private int Recover(WorkspaceState state)

    {

        var count = 0;

        foreach (var task in state.Tasks.Values.Where(x => x.State == WorkState.EnCurso && x.LeaseUntilUtc <= Now))

        {

            task.State = task.Attempts >= task.MaxAttempts ? WorkState.Fallida : WorkState.Pendiente;

            task.Result = "Arrendamiento vencido; resultado no confirmado, no se presume completado.";

            task.History.Add(new(Now, "lease-vencido", task.Result)); ClearClaim(task); count++;

        }

        return count;

    }



    public WorkItem Finish(string id, string token, WorkState outcome, string result, IEnumerable<string>? evidenceIds = null)

        => _store.Update(state =>

        {

            Wire.Require(outcome is WorkState.Resuelta or WorkState.Parcial or WorkState.Fallida or WorkState.Bloqueada or WorkState.Cancelada,

                "Resultado de tarea no permitido.");

            Wire.Text(result, "resultado/motivo");

            var task = TaskById(state, id);

            Wire.Require(!ManagedAbl(task.Kind) || outcome != WorkState.Resuelta,

                "El adaptador debe producir y registrar su salida; queue finish no resuelve análisis ABL.");

            Wire.Require(task.State == WorkState.EnCurso && task.ClaimToken == token && task.LeaseUntilUtc > Now,

                "Claim inexistente, vencido u obsoleto; no se acepta resultado.");

            var evidence = evidenceIds?.Distinct(StringComparer.Ordinal).ToList() ?? [];

            foreach (var evidenceId in evidence)

                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var record) && !record.Obsolete

                    && record.SnapshotId == task.SnapshotId && record.ProfileId == task.ProfileId, "Evidencia de otra revisión, obsoleta o inexistente.");

            task.State = outcome; task.Result = result; task.EvidenceIds = evidence;

            task.IntrinsicBlocker = outcome == WorkState.Bloqueada ? result : null;

            task.History.Add(new(Now, "resultado", outcome + ": " + result)); ClearClaim(task);

            return task;

        });



    public WorkItem Retry(string id, string reason, int additionalAttempts = 0, IEnumerable<string>? dependencies = null,

        int? expectedAttempt = null) => _store.Update(state => RetryInState(state,id,reason,additionalAttempts,dependencies,expectedAttempt));



    private WorkItem RetryInState(WorkspaceState state,string id,string reason,int additionalAttempts,IEnumerable<string>? dependencies,int? expectedAttempt)

    {

        var task = TaskById(state, id);

        Wire.Require(expectedAttempt is null || task.Attempts == expectedAttempt, "Cambió el intento de la tarea. Actualiza su estado.");

        Wire.Text(reason, "motivo de reintento");

        Wire.Require(task.State is WorkState.Parcial or WorkState.Bloqueada or WorkState.Fallida or WorkState.Cancelada or WorkState.Obsoleta,

            "La tarea no admite reintento en su estado actual.");

        Wire.Require(state.Latest.GetValueOrDefault(task.SourceId) == task.SnapshotId

            && state.SourceGenerations[task.SourceId] == task.Generation, "La tarea pertenece a una activación anterior: no se reutiliza.");

        var updatedDependencies = dependencies?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        if (updatedDependencies is not null)

        {

            Wire.Require(!ManagedAbl(task.Kind)

                || task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(updatedDependencies), "No se sustituyen dependencias del adaptador mediante retry.");

            Wire.Require(updatedDependencies.All(state.Tasks.ContainsKey), "Dependencia de reintento desconocida.");

            task.DependsOn = updatedDependencies;

        }

        Wire.Require(task.DependsOn.All(x => state.Tasks[x].State != WorkState.Obsoleta),

            "Debe sustituir explícitamente las dependencias obsoletas antes de reintentar.");

        Wire.Require(additionalAttempts is >= 0 and <= 1000, "Ampliación de intentos fuera de rango.");

        task.MaxAttempts = checked(task.MaxAttempts + additionalAttempts);

        Wire.Require(task.Attempts < task.MaxAttempts, "Presupuesto agotado; amplíelo explícitamente.");

        task.State = WorkState.Pendiente; task.IntrinsicBlocker = null;

        foreach (var evidence in state.Evidence.Values.Where(x => x.ProducerTaskId == id).ToArray())

            state.Evidence[evidence.Id] = evidence with { Obsolete = true };

        if (ManagedAbl(task.Kind))

            foreach (var diagnostic in state.Tasks.Values.Where(x => (x.Kind is "abl.hueco.v1" or "abl.ciclo.v1") && x.DependsOn.Contains(id)))

            {

                diagnostic.State = WorkState.Obsoleta; ClearClaim(diagnostic);

                diagnostic.History.Add(new(Now, "invalidacion", "Se reintenta el productor ABL; el diagnóstico previo queda histórico."));

            }

        task.Result = null; task.EvidenceIds = [];

        task.History.Add(new(Now, "reintento", reason));

        return task;

    }



    public WorkItem Cancel(string id, string reason) => _store.Update(state =>

    {

        var task = TaskById(state, id);

        Wire.Text(reason, "motivo de cancelación");

        Wire.Require(task.State is WorkState.Pendiente or WorkState.Bloqueada or WorkState.Parcial or WorkState.Fallida,

            "Para cancelar una tarea en curso debe finalizar su claim; no se modifica trabajo obsoleto o resuelto.");

        task.State = WorkState.Cancelada; task.Result = reason;

        task.History.Add(new(Now, "cancelacion", reason)); return task;

    });



    private static WorkItem TaskById(WorkspaceState state, string id)

        => state.Tasks.TryGetValue(id, out var task) ? task : throw new KeyNotFoundException("Tarea desconocida.");

    private static void ClearClaim(WorkItem task) { task.Owner = null; task.ClaimToken = null; task.LeaseUntilUtc = null; }



    public EvidenceRecord AddEvidence(string snapshotId, string unitPath, EvidenceLocation location,

        Support support, string claim, string? producerTaskId = null) => _store.Update(state =>

            AddEvidenceInState(state, snapshotId, unitPath, location, support, claim, producerTaskId,

                "declaracion-local; soporte semántico no comprobado automáticamente"));



    private EvidenceRecord AddEvidenceInState(WorkspaceState state, string snapshotId, string unitPath, EvidenceLocation location,

        Support support, string claim, string? producerTaskId, string origin)

    {

        var snapshot = SnapshotById(state, snapshotId);

        Wire.Require(state.Latest.GetValueOrDefault(snapshot.SourceId) == snapshot.Id, "No se registra evidencia nueva sobre revisión anterior.");

        Wire.Require(support is Support.Extraido or Support.Inferido,

            "Este incremento no acredita ensayos observados ni validación de negocio.");

        Wire.Text(claim, "afirmación");

        var unit = snapshot.Entries.SingleOrDefault(x => x.Path == unitPath);

        Wire.Require(unit is not null && unit.State == EntryState.Incluida && unit.Sha256 is not null, "La evidencia requiere una unidad incluida con hash.");

        Wire.Require(location.Xlsx is not null
                ? producerTaskId is not null && DocumentTextExtraction.IsXlsx(unitPath)
                    && origin == DocumentXlsxExtraction.Version && location.Csv is null && location.Docx is null && location.PdfPage is null
                    && location.ByteOffset == 0 && location.ByteLength == 0 && location.Symbol is null
                    && DocumentXlsxValidation.IsValidLocator(location.Xlsx)
                : location.Csv is not null

            ? producerTaskId is not null && DocumentTextExtraction.IsCsv(unitPath)

                && origin == DocumentCsvExtraction.Version && location.PdfPage is null && location.Docx is null

                && location.ByteOffset == 0 && location.ByteLength == 0 && location.Symbol is null

                && DocumentCsvValidation.IsValidLocator(location.Csv)

            : location.Docx is not null

                ? producerTaskId is not null && DocumentTextExtraction.IsDocx(unitPath)

                    && origin == DocumentDocxExtraction.Version && location.PdfPage is null && location.Csv is null && location.Xlsx is null

                    && location.ByteOffset == 0 && location.ByteLength == 0 && location.Symbol is null

                    && DocumentDocxValidation.IsValidLocator(location.Docx)

                : location.PdfPage is null

                    ? location.Csv is null && location.Xlsx is null && location.ByteOffset >= 0 && location.ByteLength > 0 && location.ByteLength <= unit!.Bytes

                        && location.ByteOffset <= unit.Bytes - location.ByteLength

                    : location.Csv is null && location.Xlsx is null && producerTaskId is not null && DocumentPdfExtraction.ValidAnchor(location, unitPath, origin),

            "Localizador de evidencia incompatible con la unidad.");

        int? producerAttempt = null;

        string? producerDependencies = null;

        if (producerTaskId is not null)

        {

            var task = TaskById(state, producerTaskId);

            Wire.Require(task.SnapshotId == snapshotId && task.State != WorkState.Obsoleta, "Productor de otra revisión u obsoleto.");

            Wire.Require(task.Generation == state.SourceGenerations[snapshot.SourceId], "Productor de una activación anterior.");

            producerAttempt = task.Attempts;

            producerDependencies = Wire.Hash(Wire.Encode(task.DependsOn.Order(StringComparer.Ordinal).ToArray()));

        }

        var generation = state.SourceGenerations[snapshot.SourceId];

        var id = Wire.Id(snapshot.SourceId, snapshot.Id, snapshot.Profile.Fingerprint,

            generation.ToString(System.Globalization.CultureInfo.InvariantCulture), unitPath,

            unit!.Sha256!, Wire.Encode(location), support.ToString(), claim, producerTaskId ?? "",

            producerAttempt?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", producerDependencies ?? "");

        if (state.Evidence.TryGetValue(id, out var existing)) return existing;

        var evidence = new EvidenceRecord(id, snapshot.SourceId, snapshot.Id, snapshot.Profile.Fingerprint, generation, unitPath,

            unit.Sha256!, location, support, claim, origin, Now,

            producerTaskId, producerAttempt, producerDependencies, false);

        state.Evidence.Add(id, evidence); return evidence;

    }



    public List<EvidenceRecord> Evidence(bool includeObsolete = false) => _store.Read(state => state.Evidence.Values

        .Where(x => includeObsolete || !x.Obsolete).OrderBy(x => x.Id, StringComparer.Ordinal).ToList());



    public WorkspaceReport Report() => _store.Read(state =>

    {

        var views = Views(state);

        var current = views.Where(x => x.Task.State != WorkState.Obsoleta).ToList();

        var sources = state.Latest.OrderBy(x => x.Key, StringComparer.Ordinal).Select(pair =>

        {

            var s = state.Snapshots[pair.Value];

            return (object)new { sourceId = pair.Key, snapshotId = s.Id, generation = state.SourceGenerations[pair.Key], profileId = s.Profile.Fingerprint,

                entries = s.Entries.Count, included = s.Entries.Count(x => x.State == EntryState.Incluida),

                excluded = s.Entries.Count(x => x.State == EntryState.Excluida), partialInventory = s.IsPartial,

                unknownConfiguration = s.Profile.Unknowns() };

        }).ToList();

        return new WorkspaceReport(state.Revision, state.Snapshots.Count, sources,

            views.GroupBy(x => x.EffectiveState).ToDictionary(x => x.Key, x => x.Count()),

            DependencyGraph.Cycles(state.Tasks), state.Evidence.Values.Count(x => !x.Obsolete), state.Evidence.Values.Count(x => x.Obsolete),

            state.Latest.Count > 0 && current.Count > 0 && current.All(x => x.EffectiveState == WorkState.Resuelta)

                && !state.Tasks.Values.Any(x => x.State == WorkState.Obsoleta && state.SourceGenerations[x.SourceId] == x.Generation)

                && state.Latest.Values.All(x => !state.Snapshots[x].IsPartial && state.Snapshots[x].Profile.Unknowns().Count == 0),

            "El cierre se limita a tareas conocidas de las revisiones registradas; no acredita todas las reglas, análisis ABL, ACL ni política comercial.");

    });

}


