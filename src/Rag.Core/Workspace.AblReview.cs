using System.Text;



namespace Rag.Core;



public sealed record AblSnapshotView(Snapshot Snapshot, long Generation, bool Current,

    List<TaskView> Tasks, List<AblResultView<AblUnitResult>> Units, AblResultView<AblGraphResult>? Graph);



public sealed record AblEvidenceExcerpt(EvidenceRecord Evidence, string? Text, string RangeSha256)
{
    // Read-time metadata only; keep historical/export serialization unchanged.
    [System.Text.Json.Serialization.JsonIgnore] public int? StartLine { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public int? EndLine { get; init; }
}

public sealed record AblSymbolSnapshotView(Snapshot Snapshot, long Generation, bool Current,

    List<AblResultView<AblStructureResult>> Units, List<AblStructureNode> Nodes,

    AblResultView<AblStructureMap>? Map, bool CanFollowMap, List<AblCallResult> Contracts);



public sealed partial class Workspace

{

    internal const int AblEvidenceMaxRangeBytes = 8192;



    public AblSnapshotView InspectAblSnapshot(string sourceId, string root, string snapshotId) => _store.Read(state =>

    {

        var snapshot = RequireAblSnapshot(state, sourceId, root, snapshotId);

        var current = state.Latest.GetValueOrDefault(sourceId) == snapshotId;

        var generation = AblReviewGeneration(state, sourceId, snapshotId, current);

        var tasks = Views(state).Where(row => row.Task.SnapshotId == snapshotId && row.Task.Generation == generation).ToList();

        var units = state.AblUnits.Values.Where(unit => unit.SnapshotId == snapshotId && unit.Generation == generation)

            .GroupBy(unit => unit.UnitPath, StringComparer.Ordinal)

            .Select(attempts => attempts.MaxBy(unit => unit.Attempt)!)

            .Select(unit => new AblResultView<AblUnitResult>(unit, CurrentAbl(state, unit.TaskId, unit.Attempt))).ToList();

        var graph = state.AblGraphs.Values.Where(item => item.SnapshotId == snapshotId && item.Generation == generation)

            .MaxBy(item => item.Attempt);

        return new AblSnapshotView(snapshot, generation, current, tasks, units, graph is null ? null

            : new AblResultView<AblGraphResult>(graph, CurrentAbl(state, graph.TaskId, graph.Attempt)));

    });



    public AblSymbolSnapshotView InspectAblSymbols(string sourceId, string root, string snapshotId) => _store.Read(state =>

    {

        var snapshot = RequireAblSnapshot(state, sourceId, root, snapshotId);

        var current = state.Latest.GetValueOrDefault(sourceId) == snapshotId;

        var generation = AblReviewGeneration(state, sourceId, snapshotId, current);

        var map = state.StructureMaps.Values.Where(item => item.SnapshotId == snapshotId && item.Generation == generation

            && (!current || item.AdapterVersion == AblStructureAnalyzer.Version)).OrderByDescending(item => item.CreatedUtc)

            .ThenByDescending(item => item.Attempt).FirstOrDefault();

        var mapCurrent = map is not null && CurrentStructureMap(state, map);

        var canFollow = map is not null && (!current || mapCurrent);

        var units = (canFollow ? map!.UnitResultIds.Select(id => state.StructureUnits[id])

            : state.StructureUnits.Values.Where(item => item.SnapshotId == snapshotId && item.Generation == generation

                && (!current || item.AdapterVersion == AblStructureAnalyzer.Version))

                .GroupBy(item => item.UnitPath, StringComparer.Ordinal).Select(items => items.OrderByDescending(item => item.CreatedUtc)

                    .ThenByDescending(item => item.Attempt).First()))

            .Select(item => new AblResultView<AblStructureResult>(item, CurrentStructure(state, item))).ToList();

        var unitIds = units.Select(item => item.Result.Id).ToHashSet(StringComparer.Ordinal);

        var contracts = state.CallContracts.Values.Where(item => unitIds.Contains(item.StructureResultId)

            && (!current || CurrentContract(state, item))).GroupBy(item => item.StructureResultId, StringComparer.Ordinal)

            .Select(items => items.MaxBy(item => item.Attempt)!).ToList();

        return new AblSymbolSnapshotView(snapshot, generation, current, units,

            canFollow ? map!.Nodes : units.SelectMany(item => StructureNodes(item.Result)).ToList(),

            map is null ? null : new(map, mapCurrent), canFollow, contracts);

    });



    public AblEvidenceExcerpt ReadAblEvidence(string sourceId, string root, string snapshotId, string evidenceId,

        CancellationToken cancellation = default) => ReadAblEvidenceBatch(sourceId, root, snapshotId, [evidenceId], cancellation)[0];



    public IReadOnlyList<AblEvidenceExcerpt> ReadAblEvidenceBatch(string sourceId, string root, string snapshotId,

        IReadOnlyList<string> evidenceIds, CancellationToken cancellation = default) => _store.Read(state =>

    {

        cancellation.ThrowIfCancellationRequested();

        Wire.Require(evidenceIds.Count <= 10000 && evidenceIds.Distinct(StringComparer.Ordinal).Count() == evidenceIds.Count,

            "El lote de evidencias supera el límite o contiene identificadores repetidos.");

        var snapshot = RequireAblSnapshot(state, sourceId, root, snapshotId);

        var records = new List<EvidenceRecord>(evidenceIds.Count);

        foreach (var id in evidenceIds)

        {

            cancellation.ThrowIfCancellationRequested();

            // This producer is an immutable registered admission, not an extraction WorkItem.
            // Only its exact static source clauses are readable here; runtime claims still
            // require ReadObservedRules and fresh host-configured capture validation.
            if(state.Evidence.TryGetValue(id,out var admitted)&&admitted.Origin==ObservedRuleContract.Version)
            {
                Wire.Require(admitted.SnapshotId==snapshotId&&admitted.Support==Support.Extraido&&admitted.ProducerTaskId is null
                    &&admitted.Location.PdfPage is null&&admitted.Location.Docx is null&&admitted.Location.Csv is null && admitted.Location.Xlsx is null
                    &&state.ObservedRuleAdmissions is not null&&state.ObservedRuleAdmissions.Values.Any(a=>a.SnapshotId==snapshotId
                        &&a.ProfileId==admitted.ProfileId&&a.Generation==admitted.Generation
                        &&a.Candidates.SelectMany(ObservedRuleContract.Citations).Any(c=>c.EvidenceId==id&&c.SourceSha256==admitted.SourceSha256
                            &&c.UnitPath==admitted.UnitPath&&c.ByteOffset==admitted.Location.ByteOffset&&c.ByteLength==admitted.Location.ByteLength)),
                    "La cláusula no tiene un registro condicionado exacto; no se acepta evidencia local arbitraria.");
                records.Add(admitted);continue;
            }

            Wire.Require(state.Evidence.TryGetValue(id, out var record) && record.SnapshotId == snapshotId

                && record.ProducerTaskId is { } producer && state.Tasks.TryGetValue(producer, out var task)

                && task.Kind is AblAnalyzer.ExtractKind or AblStructureAnalyzer.ExtractKind or AblCallAnalyzer.ExtractKind

                    or AblStructureAnalyzer.PreviousV6ExtractKind or AblStructureAnalyzer.PreviousV5ExtractKind or AblStructureAnalyzer.PreviousV4ExtractKind or AblStructureAnalyzer.PreviousV3ExtractKind or AblStructureAnalyzer.PreviousExtractKind
        or AblStructureAnalyzer.LegacyExtractKind

                    or AblDynamicAnalyzer.ExtractKind or AblDynamicAnalyzer.LegacyExtractKind or AblDynamicAnalyzer.PreviousExtractKind or AblValueAnalyzer.ExtractKind

                    or AblIncludePreprocessingAnalyzer.ExtractKind or AblIncludePreprocessingAnalyzer.MapKind

                    or AblSchemaAnalyzer.ExtractKind or AblSchemaAnalyzer.PreviousExtractKind or AblSchemaAnalyzer.LegacyExtractKind

                    or AblControlAnalyzer.ExtractKind or AblControlAnalyzer.ObjectScopesExtractKind or AblControlAnalyzer.LegacyExtractKind

                or AblMemberAssignmentAnalyzer.ExtractKind or AblDataAnalyzer.ExtractKind or AblDataAnalyzer.RecordCopyExtractKind or AblDataAnalyzer.PreCopyExtractKind or AblDataAnalyzer.TargetOnlyExtractKind or AblDataAnalyzer.PriorExtractKind or AblDataAnalyzer.PreviousExtractKind or AblDataAnalyzer.LegacyExtractKind or AblObjectRelationMapBuilder.TaskKind or AblBufferFieldMapBuilder.TaskKind

                && record.Location.PdfPage is null, "La evidencia no pertenece al análisis de código o esquema de esa revisión.");

            var producerTask = state.Tasks[record.ProducerTaskId!];

            if (producerTask.Kind is AblDynamicAnalyzer.ExtractKind or AblDynamicAnalyzer.LegacyExtractKind or AblDynamicAnalyzer.PreviousExtractKind)

                Wire.Require(record.Support == Support.Extraido && state.DynamicUnits.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId

                    && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita dinamica requiere un rango extraido de un resultado persistido exacto.");

            if (producerTask.Kind == AblValueAnalyzer.ExtractKind)

                Wire.Require(record.Support == Support.Extraido && state.Values.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId

                    && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita simbolica requiere un rango extraido de un resultado persistido exacto.");

            if (producerTask.Kind is AblSchemaAnalyzer.ExtractKind or AblSchemaAnalyzer.PreviousExtractKind or AblSchemaAnalyzer.LegacyExtractKind)

                Wire.Require(state.Schemas.Values.Any(result => result.TaskId == producerTask.Id && result.Attempt == record.ProducerAttempt

                    && result.SnapshotId == snapshotId && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita no está respaldada por un resultado persistido del esquema seleccionado.");

            if (producerTask.Kind is AblControlAnalyzer.ExtractKind or AblControlAnalyzer.ObjectScopesExtractKind or AblControlAnalyzer.LegacyExtractKind)

                Wire.Require(record.Support == Support.Extraido && state.Controls.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita de control requiere un rango extraído de un resultado persistido.");

            if (producerTask.Kind is AblDataAnalyzer.ExtractKind or AblDataAnalyzer.RecordCopyExtractKind or AblDataAnalyzer.PreCopyExtractKind or AblDataAnalyzer.TargetOnlyExtractKind or AblDataAnalyzer.PriorExtractKind or AblDataAnalyzer.PreviousExtractKind or AblDataAnalyzer.LegacyExtractKind)

                Wire.Require(record.Support == Support.Extraido && state.DataUnits.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita de datos requiere un rango extraído de un resultado persistido.");

            if (producerTask.Kind == AblMemberAssignmentAnalyzer.ExtractKind)

                Wire.Require(record.Support == Support.Extraido && state.MemberAssignmentUnits.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId

                    && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita de asignacion a miembro requiere un rango extraido de un resultado persistido exacto.");

            if (producerTask.Kind == AblObjectRelationMapBuilder.TaskKind)

                Wire.Require(record.Support == Support.Extraido && state.ExploreObjectRelations.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId

                    && result.Units.Any(unit => AblObjectRelationEvidence.Ids(unit).Contains(id, StringComparer.Ordinal))),

                    "La cita OO requiere un rango extraído de un mapa OO persistido exacto.");

            if (producerTask.Kind == AblBufferFieldMapBuilder.TaskKind)

                Wire.Require(record.Support == Support.Extraido && state.ExploreBufferFieldMaps.Values.Any(result => result.TaskId == producerTask.Id

                    && result.Attempt == record.ProducerAttempt && result.SnapshotId == snapshotId

                    && result.Units.Any(unit => unit.Accesses.Any(access => access.Anchors.Any(anchor => anchor.EvidenceId == id)))),

                    "La cita BUFFER-FIELD requiere un rango extraído de un mapa persistido exacto.");

            if (producerTask.Kind == AblIncludePreprocessingAnalyzer.ExtractKind)

                Wire.Require(record.Support == Support.Extraido && state.IncludeProfilePreprocessing is { } includes

                    && includes.Units.Values.Any(result => result.TaskId == producerTask.Id && result.Attempt == record.ProducerAttempt

                        && result.SnapshotId == snapshotId && result.EvidenceByItem.Values.Contains(id, StringComparer.Ordinal)),

                    "La cita de include requiere bytes extraídos de una unidad persistida exacta.");

            if (producerTask.Kind == AblIncludePreprocessingAnalyzer.MapKind)

                Wire.Require(record.Support == Support.Extraido && state.IncludeProfilePreprocessing is { } projections

                    && projections.Maps.Values.Any(result => result.TaskId == producerTask.Id && result.Attempt == record.ProducerAttempt

                        && result.SnapshotId == snapshotId && result.Projection.Segments.Any(segment => segment.SourceEvidenceId == id)),

                    "La cita de proyección requiere bytes originales; una relación virtual no es una cita física.");

            records.Add(record);

        }



        var limits = new EvidenceAuditLimits();

        var remaining = limits.MaxTotalBytes;

        var encodingKnown = AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName, out var encoding);

        var excerpts = new Dictionary<string, AblEvidenceExcerpt>(StringComparer.Ordinal);

        foreach (var group in records.GroupBy(record => record.UnitPath, StringComparer.Ordinal))

        {

            cancellation.ThrowIfCancellationRequested();

            var unit = snapshot.Entries.Single(entry => entry.Path == group.Key);

            var sourceSha256 = group.First().SourceSha256;

            Wire.Require(unit.State == EntryState.Incluida && unit.Bytes.HasValue && group.All(record =>

                record.SourceSha256 == sourceSha256 && record.Location.ByteLength is > 0 and <= AblEvidenceMaxRangeBytes),

                "La evidencia supera el presupuesto de vista previa.");

            var anchors = group.Select(record => new EvidenceAuditAnchor(record.Id, record.Location, record.Support)).ToList();

            byte[]? verified = null;

            var observation = EvidenceAuditReader.Read(snapshot.ReadRoot, new(unit.Path, sourceSha256, unit.Bytes.Value, anchors),

                limits, remaining, cancellation, bytes => verified = bytes);

            cancellation.ThrowIfCancellationRequested();

            Wire.Require(observation.Status == EvidenceAuditStatus.VerifiedAtRead && verified is not null,

                "No se pudo verificar el original: " + observation.Status + ".");

            remaining -= observation.BytesRead;

            var hashes = observation.Ranges.ToDictionary(range => range.EvidenceId, range => range.Sha256, StringComparer.Ordinal);
            var lineStarts = VerifiedLineStarts(verified, encodingKnown && (encoding.IsSingleByte || encoding.CodePage == 65001));

            foreach (var record in group)

            {

                cancellation.ThrowIfCancellationRequested();

                string? text = null;

                if (encodingKnown)

                {

                    try { text = encoding.GetString(verified, checked((int)record.Location.ByteOffset), checked((int)record.Location.ByteLength)); }

                    catch (DecoderFallbackException) { }

                }

                excerpts.Add(record.Id, new(record, text, hashes[record.Id]) {
                    StartLine = VerifiedLineAt(lineStarts, record.Location.ByteOffset),
                    EndLine = VerifiedLineAt(lineStarts, record.Location.ByteOffset + record.Location.ByteLength - 1)
                });

            }

        }

        cancellation.ThrowIfCancellationRequested();

        return (IReadOnlyList<AblEvidenceExcerpt>)evidenceIds.Select(id => excerpts[id]).ToList();

    });



    private static long AblReviewGeneration(WorkspaceState state, string sourceId, string snapshotId, bool current) =>

        current ? state.SourceGenerations[sourceId] : state.Tasks.Values.Where(task => task.SnapshotId == snapshotId)

            .Select(task => task.Generation).DefaultIfEmpty().Max();



    private static Snapshot RequireAblSnapshot(WorkspaceState state, string sourceId, string root, string snapshotId)

    {

        Wire.Require(state.Snapshots.TryGetValue(snapshotId, out var snapshot) && snapshot.SourceId == sourceId

            && snapshot.Root == Paths.Full(root), "La revisión no pertenece a la carpeta de código autorizada.");

        return snapshot;

    }

}


