namespace Rag.Core;

public sealed partial class Workspace
{
    internal static void ValidateIncludeDraft(AblIncludeDraft draft, InventoryEntry unit)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Markers is not null && draft.Diagnostics is not null && draft.Markers.Count <= draft.Limits.MaxMarkers
            && draft.RemainingTokens >= 0 && (!draft.Complete || draft.RemainingTokens == 0 && draft.ContentKnown), "Salida de marcadores incompleta/fuera de contrato.");
        Wire.Require(draft.ContentOffset >= 0 && draft.ContentLength >= 0 && draft.ContentOffset <= unit.Bytes
            && draft.ContentLength <= unit.Bytes - draft.ContentOffset && (!draft.ContentKnown || draft.ContentLength == unit.Bytes - draft.ContentOffset)
            && (draft.ContentKnown || draft.ContentOffset == 0 && draft.ContentLength == 0) && draft.SpaceBytes is >= 0 and <= 2
            && (!draft.Complete || draft.SpaceBytes is 1 or 2), "Rangos/encoding de contenido no sustentados.");
        bool Valid(EvidenceLocation l) => l.ByteOffset >= draft.ContentOffset && l.ByteLength > 0 && l.ByteLength <= draft.ContentLength
            && l.ByteOffset - draft.ContentOffset <= draft.ContentLength - l.ByteLength;
        var previous = draft.ContentOffset;
        foreach (var marker in draft.Markers)
        {
            Wire.Require(marker.Kind is "Include" or "OpaqueInclude" or "Macro" or "Directive" or "ContextualString" or "UnsupportedInclude" or "EmptyReference"
                && Valid(marker.Location) && marker.Location.ByteOffset >= previous, "Marcador inválido, solapado o fuera de bytes.");
            Wire.Require(marker.Target is null || marker.Target.Length is > 0 and <= 4096 && Paths.SafeRelative(marker.Target.Replace('\\', '/'))
                && !marker.Target.Contains(':') && Path.GetExtension(marker.Target).Equals(".i", StringComparison.OrdinalIgnoreCase), "Target de include fuera del subconjunto seguro.");
            Wire.Require(marker.Kind is not ("Include" or "OpaqueInclude") || marker.Target is not null, "Include literal sin nombre.");
            previous = marker.Location.ByteOffset + marker.Location.ByteLength;
        }
        Wire.Require(!draft.Markers.Any(m => m.Kind is not ("Include" or "EmptyReference")) || draft.ContextUnknown, "Marcadores opacos presentados como contexto confirmado.");
        var items = IncludeItems(draft).ToList(); Wire.Require(items.Select(i => i.Id).Distinct().Count() == items.Count, "Marcadores/evidencias duplicados.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Marcadores parciales sin causa.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || diagnostic.Location.ByteOffset >= 0 && diagnostic.Location.ByteLength > 0
            && diagnostic.Location.ByteLength <= unit.Bytes && diagnostic.Location.ByteOffset <= unit.Bytes - diagnostic.Location.ByteLength, "Diagnóstico de includes fuera de bytes.");
    }
}

public sealed partial class WorkspaceStore
{
    private static void ValidateIncludeState(WorkspaceState state)
    {
        foreach (var (id, result) in state.IncludeUnits)
        {
            Wire.Require(id == result.Id, "Identidad de marcadores alterada."); Wire.Require(state.Tasks.TryGetValue(result.TaskId, out var task), "Marcadores sin productor.");
            Wire.Require(state.AblUnits.TryGetValue(result.LexicalResultId, out var lexical), "Marcadores sin entrada léxica.");
            Wire.Require(task.Kind == AblIncludeAnalyzer.ExtractKind && task.UnitPath == result.UnitPath && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId
                && task.Generation == result.Generation && result.Attempt >= 1 && result.Attempt <= task.Attempts && result.AdapterVersion == AblIncludeAnalyzer.Version
                && task.DependsOn.SequenceEqual(new[] { lexical.TaskId }) && lexical.SnapshotId == result.SnapshotId && lexical.ProfileId == result.ProfileId && lexical.Generation == result.Generation
                && lexical.UnitPath == result.UnitPath && lexical.SourceSha256 == result.SourceSha256 && lexical.Analysis.Complete, "Marcadores mezclan productor/entrada parcial o revisión.");
            var snapshot = state.Snapshots[result.SnapshotId]; var entry = snapshot.Entries.Single(e => e.Path == result.UnitPath); Workspace.ValidateIncludeDraft(result.Analysis, entry);
            Wire.Require(result.Analysis.ContextUnknown || snapshot.Profile.Unknowns().Count == 0, "Perfil desconocido sin contexto pendiente.");
            var width = lexical.Analysis.Encoding?.StartsWith("utf-16", StringComparison.OrdinalIgnoreCase) == true ? 2 : 1;
            Wire.Require(!result.Analysis.Complete || result.Analysis.SpaceBytes == width, "Ancho de espacio sintético no corresponde al encoding.");
            var items = Workspace.IncludeItems(result.Analysis).ToList(); Wire.Require(items.Count == result.EvidenceByItem.Count, "Evidencia de marcador adicional/faltante.");
            foreach (var item in items)
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId), "Rango/marcador sin evidencia."); Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Evidencia de marcador inexistente.");
                Wire.Require(evidence.Location == item.Location && evidence.Support == Support.Extraido && evidence.UnitPath == result.UnitPath
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == result.Attempt, "Evidencia de marcador mezcla soporte/rango/productor.");
            }
        }
        foreach (var (id, map) in state.IncludeMaps)
        {
            Wire.Require(id == map.Id, "Identidad de proyección alterada."); Wire.Require(state.Tasks.TryGetValue(map.TaskId, out var task), "Proyección sin productor.");
            Wire.Require(state.AblGraphs.TryGetValue(map.LexicalGraphId, out var lexical), "Proyección sin mapa léxico."); map.Limits.Validate();
            Wire.Require(task.Kind == AblIncludeAnalyzer.MapKind && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts && map.AdapterVersion == AblIncludeAnalyzer.Version && task.DependsOn.Contains(lexical.TaskId)
                && lexical.SnapshotId == map.SnapshotId && lexical.ProfileId == map.ProfileId && lexical.Generation == map.Generation
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count && task.DependsOn.Count == map.UnitResultIds.Count + 1, "Proyección mezcla entradas/revisión/intento.");
            var units = map.UnitResultIds.Select(unitId => state.IncludeUnits[unitId]).ToList();
            Wire.Require(units.All(u => u.Analysis.Complete && task.DependsOn.Contains(u.TaskId) && u.SnapshotId == map.SnapshotId && u.ProfileId == map.ProfileId && u.Generation == map.Generation)
                && units.Select(u => u.LexicalResultId).Order(StringComparer.Ordinal).SequenceEqual(lexical.UnitResultIds.Order(StringComparer.Ordinal)), "Proyección mezcla rangos parciales/ajenos.");
            var expected = AblIncludeProjection.Build(units, lexical, map.Limits);
            var normalized = map.Projection with { Segments = map.Projection.Segments.Select(s => s with { SourceEvidenceId = null, EvidenceId = "" }).ToList(),
                Occurrences = map.Projection.Occurrences.Select(o => o with { EvidenceId = "" }).ToList() };
            Wire.Require(Wire.Encode(expected) == Wire.Encode(normalized), "Segmentos, coordenadas, invocaciones, huecos o parcialidad de proyección alterados.");
            if (task.Attempts == map.Attempt && task.State is WorkState.Resuelta or WorkState.Parcial)
                Wire.Require(task.State == (map.Projection.Complete ? WorkState.Resuelta : WorkState.Parcial), "Estado del productor oculta proyección parcial.");
            var byUnit = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
            void Evidence(string evidenceId, string unitId, EvidenceLocation location, Support support)
            {
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Segmento/ocurrencia sin evidencia.");
                Wire.Require(evidence.Location == location && evidence.Support == support && evidence.UnitPath == byUnit[unitId].UnitPath
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == map.Attempt, "Evidencia de proyección no coincide con origen/soporte/productor.");
            }
            foreach (var segment in map.Projection.Segments)
            {
                if (segment.SourceLocation is { } source) { Wire.Require(segment.SourceEvidenceId is not null, "Rango copiado sin evidencia original."); Evidence(segment.SourceEvidenceId, segment.UnitResultId, source, Support.Extraido); }
                else Wire.Require(segment.SourceEvidenceId is null && segment.Kind == "GeneratedSpace", "Byte sintético presentado como fuente extraída.");
                Evidence(segment.EvidenceId, segment.UnitResultId, segment.AnchorLocation, Support.Inferido);
            }
            foreach (var occurrence in map.Projection.Occurrences)
                Evidence(occurrence.EvidenceId, occurrence.UnitResultId, state.Evidence[occurrence.MarkerEvidenceId].Location, Support.Inferido);
        }
    }
}
