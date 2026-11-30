namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateProfileIncludeState(WorkspaceState state)
    {
        var includeState = state.IncludeProfilePreprocessing; if (includeState is null) return;
        Wire.Require(includeState.Units is not null && includeState.Maps is not null
            && includeState.Units.Count <= 200000 && includeState.Maps.Count <= 20000,
            "Colecciones de includes de perfil inválidas o fuera de límites.");
        foreach (var (id, result) in includeState.Units)
        {
            Wire.Require(id == result.Id && state.Tasks.ContainsKey(result.TaskId)
                && state.AblUnits.ContainsKey(result.LexicalResultId), "Resultado de includes de perfil sin productor o entrada léxica.");
            var task = state.Tasks[result.TaskId]; var lexical = state.AblUnits[result.LexicalResultId];
            Wire.Require(task.Kind == AblIncludePreprocessingAnalyzer.ExtractKind && task.UnitPath == result.UnitPath
                && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId && task.Generation == result.Generation
                && result.Attempt >= 1 && result.Attempt <= task.Attempts && result.AdapterVersion == AblIncludePreprocessingAnalyzer.Version
                && task.DependsOn.SequenceEqual(new[] { lexical.TaskId }) && lexical.SnapshotId == result.SnapshotId
                && lexical.ProfileId == result.ProfileId && lexical.Generation == result.Generation && lexical.UnitPath == result.UnitPath
                && lexical.SourceSha256 == result.SourceSha256 && lexical.Analysis.Complete,
                "Unidad de includes de perfil mezcla productor/entrada/revisión.");
            var snapshot = state.Snapshots[result.SnapshotId]; var entry = snapshot.Entries.Single(e => e.Path == result.UnitPath);
            Workspace.ValidateProfileIncludeDraft(result.Analysis, entry, snapshot.Profile);
            var width = AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName, out var encoding)
                ? encoding.CodePage is 1200 or 1201 ? 2 : 1 : 0;
            Wire.Require(result.Analysis.SpaceBytes == width, "Ancho del espacio sintético no corresponde a la codificación declarada.");
            var items = Workspace.ProfileIncludeItems(result.Analysis).ToList();
            Wire.Require(items.Count == result.EvidenceByItem.Count && items.Select(x => x.Id).Distinct().Count() == items.Count,
                "Evidencia de marcadores de perfil adicional, faltante o duplicada.");
            foreach (var item in items)
            {
                Wire.Require(result.EvidenceByItem.ContainsKey(item.Id), "Marcador de perfil sin referencia a evidencia.");
                var evidenceId = result.EvidenceByItem[item.Id];
                Wire.Require(state.Evidence.ContainsKey(evidenceId), "Marcador de perfil sin evidencia.");
                var evidence = state.Evidence[evidenceId];
                Wire.Require(evidence.Location == item.Location && evidence.Support == Support.Extraido
                    && evidence.UnitPath == result.UnitPath && evidence.SnapshotId == result.SnapshotId
                    && evidence.ProfileId == result.ProfileId && evidence.Generation == result.Generation
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == result.Attempt,
                    "Evidencia de marcador de perfil no coincide con los bytes/productor.");
            }
            var expectedId = Wire.Id(task.Id, result.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), lexical.Id,
                AblIncludePreprocessingAnalyzer.Version, Wire.Encode(result.Analysis));
            Wire.Require(id == expectedId, "Identidad de resultado de includes de perfil alterada.");
        }
        foreach (var (id, map) in includeState.Maps)
        {
            Wire.Require(id == map.Id && state.Tasks.ContainsKey(map.TaskId)
                && state.AblGraphs.ContainsKey(map.LexicalGraphId), "Mapa de includes de perfil sin productor o grafo.");
            var task = state.Tasks[map.TaskId]; var lexical = state.AblGraphs[map.LexicalGraphId];
            map.Limits.Validate();
            Wire.Require(task.Kind == AblIncludePreprocessingAnalyzer.MapKind && task.SnapshotId == map.SnapshotId
                && task.ProfileId == map.ProfileId && task.Generation == map.Generation && map.Attempt >= 1
                && map.Attempt <= task.Attempts && map.AdapterVersion == AblIncludePreprocessingAnalyzer.Version
                && task.DependsOn.Contains(lexical.TaskId) && lexical.SnapshotId == map.SnapshotId
                && lexical.ProfileId == map.ProfileId && lexical.Generation == map.Generation
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count
                && task.DependsOn.Count == map.UnitResultIds.Count + 1,
                "Mapa de includes de perfil mezcla productor/grafo/revisión.");
            Wire.Require(map.UnitResultIds.All(includeState.Units.ContainsKey), "Mapa de perfil referencia unidades inexistentes.");
            var units = map.UnitResultIds.Select(unitId => includeState.Units[unitId]).ToList();
            Wire.Require(units.All(u => u.Analysis.Complete && task.DependsOn.Contains(u.TaskId)
                && u.SnapshotId == map.SnapshotId && u.ProfileId == map.ProfileId && u.Generation == map.Generation)
                && units.Select(u => u.LexicalResultId).Order(StringComparer.Ordinal)
                    .SequenceEqual(lexical.UnitResultIds.Order(StringComparer.Ordinal)),
                "Mapa de perfil mezcla entradas parciales o ajenas.");
            var snapshot = state.Snapshots[map.SnapshotId];
            Wire.Require(snapshot.Profile.Fingerprint == map.ProfileId, "Mapa de perfil no está ligado a la huella de sus defines.");
            var expected = AblProfileIncludeProjection.Build(units, lexical, snapshot, map.Limits);
            var normalized = map.Projection with
            {
                Segments = map.Projection.Segments.Select(s => s with { SourceEvidenceId = null, EvidenceId = "" }).ToList(),
                Occurrences = map.Projection.Occurrences.Select(o => o with { TargetEvidenceId = null, EvidenceId = "" }).ToList()
            };
            Wire.Require(Wire.Encode(expected) == Wire.Encode(normalized),
                "Segmentos, sustituciones, coordenadas, invocaciones o parcialidad de includes de perfil alterados.");
            var byId = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
            void CheckEvidence(string evidenceId, string unitId, EvidenceLocation location, Support support)
            {
                Wire.Require(byId.ContainsKey(unitId) && state.Evidence.ContainsKey(evidenceId),
                    "Segmento/ocurrencia de perfil sin evidencia/unidad.");
                var unit = byId[unitId]; var evidence = state.Evidence[evidenceId];
                Wire.Require(evidence.Location == location && evidence.Support == support
                    && evidence.UnitPath == unit.UnitPath && evidence.SnapshotId == map.SnapshotId
                    && evidence.ProfileId == map.ProfileId && evidence.Generation == map.Generation
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == map.Attempt,
                    "Evidencia de proyección de perfil no coincide con rango/origen/productor.");
            }
            foreach (var segment in map.Projection.Segments)
            {
                if (segment.SourceLocation is { } source)
                {
                    Wire.Require(segment.SourceUnitResultId is not null && segment.SourceEvidenceId is not null
                        && segment.Kind is "Source" or "ArgumentSubstitution" or "Opaque",
                        "Tramo con bytes originales sin procedencia física coherente.");
                    CheckEvidence(segment.SourceEvidenceId, segment.SourceUnitResultId!, source, Support.Extraido);
                }
                else Wire.Require(segment.SourceUnitResultId is null && segment.SourceEvidenceId is null
                    && segment.Kind is "ProfileSubstitution" or "GeneratedSpace",
                    "Tramo sintético de perfil reclamó bytes originales o tipo no admitido.");
                CheckEvidence(segment.EvidenceId, segment.AnchorUnitResultId, segment.AnchorLocation, Support.Inferido);
            }
            foreach (var occurrence in map.Projection.Occurrences)
            {
                var unit = byId[occurrence.UnitResultId];
                var marker = unit.Analysis.Markers.Single(m => m.Id == occurrence.MarkerId);
                Wire.Require(state.Evidence.ContainsKey(occurrence.MarkerEvidenceId), "Ocurrencia de perfil sin evidencia original del marcador/productor de unidad.");
                var markerEvidence = state.Evidence[occurrence.MarkerEvidenceId];
                Wire.Require(markerEvidence.Location == marker.Location && markerEvidence.Support == Support.Extraido
                    && markerEvidence.UnitPath == unit.UnitPath && markerEvidence.SnapshotId == map.SnapshotId
                    && markerEvidence.ProfileId == map.ProfileId && markerEvidence.Generation == map.Generation
                    && markerEvidence.ProducerTaskId == unit.TaskId && markerEvidence.ProducerAttempt == unit.Attempt,
                    "Ocurrencia de perfil sin evidencia original del marcador/productor de unidad.");
                CheckEvidence(occurrence.EvidenceId, occurrence.UnitResultId, marker.Location, Support.Inferido);
                if (occurrence.Binding == "CandidateExpanded")
                {
                    Wire.Require(occurrence.TargetUnitResultId is not null && byId.ContainsKey(occurrence.TargetUnitResultId),
                        "Include expandido sin unidad de destino.");
                    var target = byId[occurrence.TargetUnitResultId!];
                    if (target.Analysis.ContentLength == 0)
                        Wire.Require(occurrence.TargetEvidenceId is null && !target.EvidenceByItem.ContainsKey("content"),
                            "Unidad destino vacía no puede inventar evidencia de contenido.");
                    else
                    {
                        Wire.Require(target.EvidenceByItem.ContainsKey("content"), "Include expandido sin evidencia exacta del contenido de destino.");
                        var targetEvidence = target.EvidenceByItem["content"];
                        Wire.Require(occurrence.TargetEvidenceId == targetEvidence, "Include expandido con referencia a evidencia distinta.");
                        Wire.Require(state.Evidence.ContainsKey(occurrence.TargetEvidenceId!), "Evidencia de destino de include inexistente.");
                        var targetRecord = state.Evidence[occurrence.TargetEvidenceId!];
                        Wire.Require(targetRecord.Location == new EvidenceLocation(target.Analysis.ContentOffset, target.Analysis.ContentLength, null)
                            && targetRecord.Support == Support.Extraido && targetRecord.UnitPath == target.UnitPath
                            && targetRecord.SnapshotId == map.SnapshotId && targetRecord.ProfileId == map.ProfileId
                            && targetRecord.Generation == map.Generation && targetRecord.ProducerTaskId == target.TaskId
                            && targetRecord.ProducerAttempt == target.Attempt,
                            "Evidencia del destino de include no coincide con la extracción fuente.");
                    }
                }
                else if (occurrence.Binding == "IncludeArgument")
                {
                    Wire.Require(occurrence.TargetUnitResultId is not null && occurrence.TargetEvidenceId is not null
                        && map.Projection.Segments.Any(s => s.OccurrenceId == occurrence.Id && s.Kind == "ArgumentSubstitution"
                            && s.SourceUnitResultId == occurrence.TargetUnitResultId && s.SourceEvidenceId == occurrence.TargetEvidenceId),
                        "Sustitución de argumento sin evidencia del literal origen.");
                    var argumentSegment = map.Projection.Segments.Single(s => s.OccurrenceId == occurrence.Id && s.Kind == "ArgumentSubstitution");
                    CheckEvidence(occurrence.TargetEvidenceId!, occurrence.TargetUnitResultId!, argumentSegment.SourceLocation!, Support.Extraido);
                }
                else Wire.Require(occurrence.TargetEvidenceId is null,
                    "Ocurrencia opaca/sintética no puede reclamar evidencia de destino.");
            }
            var expectedId = Wire.Id(task.Id, map.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture),
                AblIncludePreprocessingAnalyzer.Version, Wire.Encode(map.Projection));
            Wire.Require(id == expectedId, "Identidad de mapa de includes de perfil alterada.");
            if (task.Attempts == map.Attempt && task.State is WorkState.Resuelta or WorkState.Parcial)
                Wire.Require(task.State == (map.Projection.Complete ? WorkState.Resuelta : WorkState.Parcial),
                    "Estado de tarea no coincide con parcialidad del mapa de perfil.");
        }
    }
}
