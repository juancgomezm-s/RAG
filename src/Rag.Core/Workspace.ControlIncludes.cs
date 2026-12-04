using System.Text;

namespace Rag.Core;

/// <summary>
/// Read-only alignment of a profile-preprocessed virtual include location with source-local
/// control contexts. The projection is a candidate mapping, never proof of AVM execution.
/// </summary>
public sealed record AblControlIncludeInvocation(AblProfileIncludeOccurrence Occurrence, AblControlContext MarkerContext);

public sealed record AblControlIncludeContext(string Version, string ControlMapId, string IncludeMapId,
    AblProfileIncludeRoot Root, long VirtualOffset, AblProfileIncludeSegment? Segment, AblControlContext? SourceContext,
    List<AblControlIncludeInvocation> InvocationHistory, bool ContextUnknown, List<string> UnknownReasons,
    bool ExpansionVerified, string ScopeStatement);

public sealed record AblProjectedControlOrigin(string SegmentId, long VirtualOffset, long VirtualLength,
    string Kind, string? SourceUnitPath, string? SourceSha256, long? SourceByteOffset,
    string AnchorUnitPath, string AnchorSha256, long AnchorByteOffset, string? OccurrenceId,
    string? SourceEvidenceId, string EvidenceId);

public sealed record AblProjectedControlOriginSlice(long VirtualOffset, long VirtualLength, string Kind,
    string? SourceUnitPath, string? SourceSha256, long? SourceByteOffset, string AnchorUnitPath,
    long AnchorByteOffset, string? OccurrenceId, string? SourceEvidenceId, string EvidenceId);

public sealed record AblProjectedControlAnalysis(string Version, string ProfileIncludeMapId, string RootId,
    string RootPath, long VirtualLength, AblControlDraft VirtualControl, List<AblProjectedControlOrigin> Origins,
    bool ProjectionComplete, bool Complete, bool ContextUnknown, bool ExpansionVerified, string ScopeStatement)
{
    public List<AblProjectedControlOriginSlice> MapVirtualRange(long byteOffset, long byteLength)
    {
        Wire.Require(byteOffset >= 0 && byteLength >= 0 && byteOffset <= VirtualLength
            && byteLength <= VirtualLength - byteOffset, "Rango virtual fuera de la unidad proyectada.");
        if (byteLength == 0) return [];
        var end = byteOffset + byteLength;
        var slices = Origins.Where(origin => origin.VirtualOffset < end
                && origin.VirtualOffset + origin.VirtualLength > byteOffset)
            .OrderBy(origin => origin.VirtualOffset)
            .Select(origin =>
            {
                var start = Math.Max(byteOffset, origin.VirtualOffset);
                var sliceEnd = Math.Min(end, origin.VirtualOffset + origin.VirtualLength);
                long? sourceOffset = origin.SourceByteOffset is { } physical
                    ? checked(physical + start - origin.VirtualOffset) : null;
                return new AblProjectedControlOriginSlice(start, sliceEnd - start, origin.Kind,
                    origin.SourceUnitPath, origin.SourceSha256, sourceOffset, origin.AnchorUnitPath,
                    origin.AnchorByteOffset, origin.OccurrenceId, origin.SourceEvidenceId, origin.EvidenceId);
            }).ToList();
        Wire.Require(slices.Sum(slice => slice.VirtualLength) == byteLength,
            "El rango virtual no tiene procedencia completa en sus segmentos.");
        return slices;
    }
}

public sealed partial class Workspace
{
    internal const long ProjectedSourceBytesBudget = 64L * 1024 * 1024;

    internal static bool TryReserveProjectedSourceBytes(ref long totalBytes, long fileBytes, long budgetBytes)
    {
        if (totalBytes < 0 || fileBytes < 0 || budgetBytes < 0 || totalBytes > budgetBytes
            || fileBytes > budgetBytes - totalBytes) return false;
        totalBytes += fileBytes;
        return true;
    }

    private sealed class ProjectionReconstructionFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    public AblProjectedControlAnalysis AnalyzeProfileIncludeControl(string profileIncludeMapId, string rootPath,
        AblLimits? textLimits = null, AblControlLimits? controlLimits = null, CancellationToken cancellation = default)
        => AnalyzeProfileIncludeControlCore(profileIncludeMapId, rootPath, textLimits, controlLimits, cancellation, null);

    private AblProjectedControlAnalysis AnalyzeProfileIncludeControlCore(string profileIncludeMapId, string rootPath,
        AblLimits? textLimits, AblControlLimits? controlLimits, CancellationToken cancellation,
        Action<byte[], IReadOnlyDictionary<string, byte[]>>? reconstructed)
    {
        textLimits ??= new();
        controlLimits ??= new();
        textLimits.Validate();
        controlLimits.Validate();
        return _store.Read(state =>
        {
            var map = RequireProfileIncludeMap(state, profileIncludeMapId);
            var root = map.Projection.Roots.SingleOrDefault(item => item.UnitPath == rootPath);
            Wire.Require(root is not null, "Raíz fuera de la proyección de includes de perfil.");
            var snapshot = state.Snapshots[map.SnapshotId];
            if (!AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName, out var encoding))
                return FailedProjectedAnalysis(map, root, textLimits, controlLimits,
                    "ENCODING", "Codificación del perfil desconocida o no soportada.");
            if (root.VirtualLength > textLimits.MaxFileBytes || root.VirtualLength > int.MaxValue)
                return FailedProjectedAnalysis(map, root, textLimits, controlLimits,
                    "BYTE_BUDGET", "La raíz virtual excede el presupuesto de análisis; se omite el análisis completo.");

            var includeState = state.IncludeProfilePreprocessing!;
            var units = includeState.Units;
            var bytesByPath = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var origins = new List<AblProjectedControlOrigin>();
            using var projected = new MemoryStream(checked((int)root.VirtualLength));
            try
            {
                if (root.UnitResultId is null || !units.ContainsKey(root.UnitResultId))
                    throw new ProjectionReconstructionFailure("ROOT_SOURCE_MISSING", "La raíz no tiene resultado de includes vigente.");
                var contributingUnits = new HashSet<string>(StringComparer.Ordinal) { root.UnitResultId };
                foreach (var segment in map.Projection.Segments.Where(item => item.RootId == root.Id))
                {
                    contributingUnits.Add(segment.AnchorUnitResultId);
                    if (segment.SourceUnitResultId is { } sourceUnitId) contributingUnits.Add(sourceUnitId);
                }
                foreach (var occurrence in map.Projection.Occurrences.Where(item => item.RootId == root.Id))
                {
                    contributingUnits.Add(occurrence.UnitResultId);
                    if (occurrence.TargetUnitResultId is { } targetUnitId) contributingUnits.Add(targetUnitId);
                }
                long totalSourceBytes = 0;
                var reservedSourceHashes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var unitId in contributingUnits.Order(StringComparer.Ordinal))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!units.TryGetValue(unitId, out var sourceUnit))
                        throw new ProjectionReconstructionFailure("SOURCE_UNIT_MISSING", "La proyección refiere una unidad contribuyente inexistente.");
                    var sourceEntry = snapshot.Entries.SingleOrDefault(entry => entry.Path == sourceUnit.UnitPath);
                    if (sourceEntry is null || sourceEntry.Bytes is not { } sourceLength || sourceLength < 0
                        || sourceEntry.IsDirectory || sourceEntry.State != EntryState.Incluida
                        || sourceEntry.Sha256 != sourceUnit.SourceSha256
                        || sourceLength > sourceUnit.Analysis.TextLimits.MaxFileBytes)
                        throw new ProjectionReconstructionFailure("SOURCE_INVENTORY_MISMATCH", "La unidad contribuyente no coincide con inventario/límites.");
                    if (reservedSourceHashes.TryGetValue(sourceUnit.UnitPath, out var reservedHash))
                    {
                        if (reservedHash != sourceUnit.SourceSha256)
                            throw new ProjectionReconstructionFailure("SOURCE_IDENTITY_CONFLICT", "Una ruta contribuyente tiene hashes incompatibles.");
                        continue;
                    }
                    reservedSourceHashes.Add(sourceUnit.UnitPath, sourceUnit.SourceSha256);
                    if (!TryReserveProjectedSourceBytes(ref totalSourceBytes, sourceLength, ProjectedSourceBytesBudget))
                        throw new ProjectionReconstructionFailure("SOURCE_TOTAL_BYTE_BUDGET",
                            "Las fuentes únicas contribuyentes exceden el presupuesto agregado de 64 MiB.");
                }
                foreach (var unitId in contributingUnits.Order(StringComparer.Ordinal))
                {
                    var sourceUnit = units[unitId];
                    if (bytesByPath.ContainsKey(sourceUnit.UnitPath)) continue;
                    bytesByPath.Add(sourceUnit.UnitPath, ReadProjectedIncludeSource(snapshot, sourceUnit, cancellation));
                }
                foreach (var segment in map.Projection.Segments.Where(item => item.RootId == root.Id)
                             .OrderBy(item => item.VirtualOffset))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (segment.VirtualOffset != projected.Length || segment.VirtualLength <= 0)
                        throw new ProjectionReconstructionFailure("SEGMENT_LAYOUT_INVALID", "Los segmentos no forman una secuencia virtual contigua.");
                    if (!units.TryGetValue(segment.AnchorUnitResultId, out var anchor))
                        throw new ProjectionReconstructionFailure("ANCHOR_SOURCE_MISSING", "Un segmento carece de unidad de anclaje.");

                    byte[] chunk;
                    string? sourcePath = null;
                    string? sourceSha = null;
                    long? sourceOffset = null;
                    if (segment.SourceUnitResultId is { } sourceUnitId && segment.SourceLocation is { } sourceLocation)
                    {
                        if (!units.TryGetValue(sourceUnitId, out var sourceUnit))
                            throw new ProjectionReconstructionFailure("SOURCE_UNIT_MISSING", "Un segmento refiere una unidad fuente inexistente.");
                        if (!bytesByPath.TryGetValue(sourceUnit.UnitPath, out var sourceBytes))
                            throw new ProjectionReconstructionFailure("SOURCE_BYTES_MISSING", "Faltan bytes verificados de la unidad contribuyente.");
                        if (sourceLocation.ByteOffset < 0 || sourceLocation.ByteLength != segment.VirtualLength
                            || sourceLocation.ByteLength > sourceBytes.LongLength
                            || sourceLocation.ByteOffset > sourceBytes.LongLength - sourceLocation.ByteLength)
                            throw new ProjectionReconstructionFailure("SOURCE_RANGE_INVALID", "El segmento físico no coincide con sus bytes de origen.");
                        chunk = sourceBytes.AsSpan(checked((int)sourceLocation.ByteOffset), checked((int)sourceLocation.ByteLength)).ToArray();
                        sourcePath = sourceUnit.UnitPath;
                        sourceSha = sourceUnit.SourceSha256;
                        sourceOffset = sourceLocation.ByteOffset;
                    }
                    else
                    {
                        chunk = segment.Kind switch
                        {
                            "ProfileSubstitution" => ProfileSubstitutionBytes(map, segment, units, snapshot.Profile, encoding),
                            "GeneratedSpace" => GeneratedSpaceBytes(map, segment, units, encoding),
                            _ => throw new ProjectionReconstructionFailure("SEGMENT_BYTES_UNAVAILABLE",
                                "Segmento sin bytes físicos ni una sustitución del perfil reconstruible.")
                        };
                    }
                    if (chunk.LongLength != segment.VirtualLength)
                        throw new ProjectionReconstructionFailure("SEGMENT_LENGTH_MISMATCH", "La reconstrucción no coincide con la longitud virtual registrada.");
                    projected.Write(chunk);
                    origins.Add(new(segment.Id, segment.VirtualOffset, segment.VirtualLength, segment.Kind,
                        sourcePath, sourceSha, sourceOffset, anchor.UnitPath, anchor.SourceSha256,
                        segment.AnchorLocation.ByteOffset, segment.OccurrenceId, segment.SourceEvidenceId, segment.EvidenceId));
                }
                if (projected.Length != root.VirtualLength)
                    throw new ProjectionReconstructionFailure("ROOT_LENGTH_MISMATCH", "La secuencia reconstruida no coincide con la longitud virtual de la raíz.");
            }
            catch (OperationCanceledException)
            {
                return FailedProjectedAnalysis(map, root, textLimits, controlLimits, "CANCELLED", "Reconstrucción de la raíz virtual cancelada.");
            }
            catch (ProjectionReconstructionFailure ex)
            {
                return FailedProjectedAnalysis(map, root, textLimits, controlLimits, ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                return FailedProjectedAnalysis(map, root, textLimits, controlLimits, "SOURCE_READ_UNVERIFIED",
                    "No se pudo verificar/reconstruir una fuente de la proyección: " + ex.GetType().Name + ".");
            }

            var projectionComplete = root.Complete && !root.Truncated && root.Issues.Count == 0;
            var projectedBytes = projected.ToArray();
            reconstructed?.Invoke(projectedBytes, bytesByPath);
            var control = new AblControlAnalyzer().AnalyzeProjected(projectedBytes, encoding.WebName,
                snapshot.Profile, textLimits, controlLimits, cancellation);
            var diagnostics = control.Diagnostics.ToList();
            if (!projectionComplete)
                diagnostics.Add(new("PROJECTED_INCLUDE_INCOMPLETE", "La raíz de includes conserva parcialidad/desconocidos; el análisis virtual no se presenta como completo."));
            diagnostics.Add(new("EFFECTIVE_EXPANSION_UNVERIFIED", "El mapa es una proyección candidata; no acredita expansión efectiva del preprocesador/AVM."));
            if (root.Issues.Count > 0)
                diagnostics.AddRange(root.Issues.Select(issue => new AblDiagnostic(issue.Code, issue.Message)));
            control = control with
            {
                Complete = control.Complete && projectionComplete,
                ContextUnknown = true,
                Diagnostics = diagnostics.Distinct().ToList()
            };
            return new("abl-control-projected-profile/1", map.Id, root.Id, root.UnitPath, root.VirtualLength,
                control, origins, projectionComplete, control.Complete, control.ContextUnknown, false,
                "Control textual analizado sobre bytes virtuales reconstruidos desde segmentos perfilados y su mapa de procedencia. "
                + "Los offsets del AST son virtuales; las citas físicas se obtienen por fragmentos mediante MapVirtualRange. "
                + "No se crea fuente/evidencia persistida y no se demuestra PREPROCESS/COMPILE AVM ni ejecución.");
        });
    }

    private static AblProjectedControlAnalysis FailedProjectedAnalysis(AblProfileIncludeMap map,
        AblProfileIncludeRoot root, AblLimits textLimits, AblControlLimits controlLimits, string code, string message)
    {
        var draft = new AblControlDraft(false, true, 0, [], [], [new(code, message)], textLimits, controlLimits);
        return new("abl-control-projected-profile/1", map.Id, root.Id, root.UnitPath, root.VirtualLength,
            draft, [], false, false, true, false,
            "No se analizó la raíz: no pudo reconstruirse con bytes/procedencia exactos; no se crea fuente/evidencia y no se afirma expansión AVM.");
    }


    private static byte[] ReadProjectedIncludeSource(Snapshot snapshot, AblProfileIncludeResult unit,
        CancellationToken cancellation)
    {
        var entry = snapshot.Entries.SingleOrDefault(item => item.Path == unit.UnitPath);
        if (entry is null || entry.IsDirectory || entry.State != EntryState.Incluida || entry.Bytes is null
            || entry.Sha256 is null || entry.Sha256 != unit.SourceSha256)
            throw new ProjectionReconstructionFailure("SOURCE_INVENTORY_MISMATCH", "La unidad fuente no coincide con el inventario/hash seleccionado.");
        if (entry.Bytes > unit.Analysis.TextLimits.MaxFileBytes || entry.Bytes > int.MaxValue)
            throw new ProjectionReconstructionFailure("SOURCE_BYTE_BUDGET", "La unidad fuente excede el presupuesto con el que se extrajo.");
        Paths.NoLinks(snapshot.Root);
        var path = Paths.Full(Path.Combine(snapshot.Root, unit.UnitPath));
        if (!Paths.Within(path, snapshot.Root) || !Paths.SafeRelative(unit.UnitPath))
            throw new ProjectionReconstructionFailure("SOURCE_PATH_INVALID", "Ruta fuente fuera del snapshot.");
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new ProjectionReconstructionFailure("SOURCE_LINK", "La fuente enlazada no se usa para reconstruir la proyección.");
        var before = new FileInfo(path);
        var length = before.Length;
        var modified = before.LastWriteTimeUtc;
        if (length != entry.Bytes) throw new ProjectionReconstructionFailure("SOURCE_SIZE_CHANGED", "El tamaño fuente cambió desde el inventario.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[checked((int)length)];
        var read = 0;
        while (read < bytes.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var count = stream.Read(bytes, read, bytes.Length - read);
            if (count == 0) break;
            read += count;
        }
        if (read != bytes.Length)
            throw new ProjectionReconstructionFailure("SOURCE_SHRANK", "La fuente se redujo durante la lectura.");
        if (stream.ReadByte() != -1)
            throw new ProjectionReconstructionFailure("SOURCE_GREW", "La fuente creció durante la lectura.");
        var after = new FileInfo(path);
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        var finalAttributes = File.GetAttributes(path);
        if ((finalAttributes & FileAttributes.ReparsePoint) != 0)
            throw new ProjectionReconstructionFailure("SOURCE_LINK", "La ruta fuente pasó a ser enlazada durante la lectura.");
        if (bytes.LongLength != entry.Bytes || after.Length != length || after.LastWriteTimeUtc != modified
            || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant() != unit.SourceSha256)
            throw new ProjectionReconstructionFailure("SOURCE_HASH_CHANGED", "Bytes fuente distintos/inestables; proyección no reconstruida.");
        return bytes;
    }

    private static byte[] ProfileSubstitutionBytes(AblProfileIncludeMap map, AblProfileIncludeSegment segment,
        Dictionary<string, AblProfileIncludeResult> units, AnalysisProfile profile, System.Text.Encoding encoding)
    {
        if (segment.OccurrenceId is null) throw new ProjectionReconstructionFailure("PROFILE_SUBSTITUTION_ORIGIN_MISSING", "Sustitución de perfil sin ocurrencia.");
        var occurrence = map.Projection.Occurrences.SingleOrDefault(item => item.Id == segment.OccurrenceId);
        if (occurrence is null || occurrence.Binding != "ProfileDefine"
            || !units.TryGetValue(occurrence.UnitResultId, out var unit))
            throw new ProjectionReconstructionFailure("PROFILE_SUBSTITUTION_UNRESOLVED", "La sustitución no tiene un define exacto del perfil.");
        var marker = unit.Analysis.Markers.SingleOrDefault(item => item.Id == occurrence.MarkerId);
        if (marker is null || marker.Kind != "MacroReference" || string.IsNullOrWhiteSpace(marker.Name)
            || profile.Defines is null)
            throw new ProjectionReconstructionFailure("PROFILE_SUBSTITUTION_MARKER_INVALID", "La sustitución carece de marcador de macro perfil verificable.");
        var matches = profile.Defines.Where(pair => string.Equals(pair.Key, marker.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count != 1 || !AblIncludePreprocessingAnalyzer.SafeProfileDefine(matches[0].Value, encoding))
            throw new ProjectionReconstructionFailure("PROFILE_SUBSTITUTION_VALUE_UNSAFE", "Valor de define ambiguo/no soportado para reconstrucción exacta.");
        var bytes = encoding.GetBytes(matches[0].Value);
        if (bytes.LongLength != segment.VirtualLength)
            throw new ProjectionReconstructionFailure("PROFILE_SUBSTITUTION_LENGTH_MISMATCH", "El define reconstruido no coincide con la longitud virtual registrada.");
        return bytes;
    }

    private static byte[] GeneratedSpaceBytes(AblProfileIncludeMap map, AblProfileIncludeSegment segment,
        Dictionary<string, AblProfileIncludeResult> units, System.Text.Encoding encoding)
    {
        if (segment.OccurrenceId is null) throw new ProjectionReconstructionFailure("GENERATED_SPACE_ORIGIN_MISSING", "Espacio generado sin ocurrencia.");
        var occurrence = map.Projection.Occurrences.SingleOrDefault(item => item.Id == segment.OccurrenceId);
        if (occurrence is null || occurrence.Binding != "CandidateExpanded" || occurrence.TargetUnitResultId is null
            || !units.TryGetValue(occurrence.TargetUnitResultId, out var target))
            throw new ProjectionReconstructionFailure("GENERATED_SPACE_TARGET_UNKNOWN", "Espacio generado sin destino incluido exacto.");
        var space = encoding.GetBytes(" ");
        if (space.Length != target.Analysis.SpaceBytes || segment.VirtualLength != target.Analysis.SpaceBytes)
            throw new ProjectionReconstructionFailure("GENERATED_SPACE_ENCODING_MISMATCH", "Espacio generado no coincide con ancho de codificación registrado.");
        return space;
    }

    public AblControlIncludeContext ControlProfileIncludeContext(string controlMapId, string profileIncludeMapId,
        string rootPath, long virtualOffset, int maxParents = 128) => _store.Read<AblControlIncludeContext>(state =>
    {
        Wire.Require(state.ControlMaps.TryGetValue(controlMapId, out var control) && CurrentControlMap(state, control),
            "Mapa de control desconocido/obsoleto.");
        var include = RequireProfileIncludeMap(state, profileIncludeMapId);
        Wire.Require(control.SnapshotId == include.SnapshotId && control.ProfileId == include.ProfileId
            && control.Generation == include.Generation,
            "Los mapas de control/includes deben compartir activación, snapshot y perfil exactos.");
        Wire.Require(maxParents is >= 1 and <= 512, "Profundidad de contexto inválida.");

        var root = include.Projection.Roots.SingleOrDefault(item => item.UnitPath == rootPath);
        Wire.Require(root is not null && include.UnitResultIds.Contains(root.UnitResultId, StringComparer.Ordinal),
            "Raíz fuera de la proyección de includes de perfil.");
        Wire.Require(virtualOffset >= 0 && (virtualOffset < root.VirtualLength
            || virtualOffset == 0 && root.VirtualLength == 0), "Offset virtual fuera de la raíz.");

        var controlUnits = control.UnitResultIds.Select(id => state.Controls[id])
            .Where(unit => unit.SnapshotId == control.SnapshotId && unit.ProfileId == control.ProfileId
                && unit.Generation == control.Generation)
            .ToDictionary(unit => unit.UnitPath, StringComparer.Ordinal);
        var profileIncludeState = state.IncludeProfilePreprocessing;
        Wire.Require(profileIncludeState is not null, "Estado de includes de perfil inexistente.");
        AblControlContext SourceContext(string unitResultId, long offset)
        {
            Wire.Require(profileIncludeState!.Units.TryGetValue(unitResultId, out var includeUnit)
                && includeUnit.SnapshotId == control.SnapshotId && includeUnit.ProfileId == control.ProfileId
                && includeUnit.Generation == control.Generation,
                "Unidad de origen fuera de la activación de includes de perfil.");
            Wire.Require(controlUnits.TryGetValue(includeUnit.UnitPath, out var controlUnit)
                && controlUnit.SourceSha256 == includeUnit.SourceSha256,
                "No existe resultado de control con los mismos bytes de origen.");
            Wire.Require(offset >= 0 && offset < state.Snapshots[include.SnapshotId].Entries
                .Single(entry => entry.Path == includeUnit.UnitPath).Bytes,
                "Offset físico fuera de los bytes originales.");
            return ControlContextInState(state, control.Id, includeUnit.UnitPath, offset, maxParents);
        }

        var segment = include.Projection.Segments.SingleOrDefault(item => item.RootId == root.Id
            && virtualOffset >= item.VirtualOffset && virtualOffset < item.VirtualOffset + item.VirtualLength);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        // The profile projection is not an observed AVM preprocessing result.
        unknown.Add("EFFECTIVE_EXPANSION_UNVERIFIED");
        if (!include.Projection.Complete || !root.Complete) unknown.Add("INCLUDE_PROJECTION_INCOMPLETE");
        if (include.Projection.BudgetExhausted || root.Truncated) unknown.Add("INCLUDE_PROJECTION_TRUNCATED");
        if (segment is null) unknown.Add("VIRTUAL_LOCATION_UNMAPPED");

        var occurrenceIndex = include.Projection.Occurrences.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var chain = new List<AblProfileIncludeOccurrence>();
        var occurrenceId = segment?.OccurrenceId;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (occurrenceId is not null)
        {
            if (!seen.Add(occurrenceId) || !occurrenceIndex.TryGetValue(occurrenceId, out var occurrence)
                || occurrence.RootId != root.Id)
                throw new InvalidOperationException("Cadena de invocaciones de include cíclica o ajena a la raíz.");
            chain.Add(occurrence);
            if (occurrence.Binding is not ("CandidateExpanded" or "ProfileDefine" or "IncludeArgument" or "EmptyReference"))
                unknown.Add("INCLUDE_BINDING_" + occurrence.Binding);
            occurrenceId = occurrence.ParentId;
        }
        chain.Reverse();

        var invocationHistory = new List<AblControlIncludeInvocation>();
        foreach (var occurrence in chain)
        {
            if (!profileIncludeState!.Units.TryGetValue(occurrence.UnitResultId, out var markerUnit))
                throw new InvalidOperationException("Invocación sin unidad de origen.");
            var marker = markerUnit.Analysis.Markers.SingleOrDefault(item => item.Id == occurrence.MarkerId);
            if (marker is null) throw new InvalidOperationException("Invocación sin marcador de origen.");
            var markerContext = SourceContext(markerUnit.Id, marker.Location.ByteOffset);
            invocationHistory.Add(new(occurrence, markerContext));
            if (markerContext.ContextUnknown) unknown.Add("INCLUDE_MARKER_CONTEXT_UNKNOWN");
            if (markerContext.Truncated) unknown.Add("INCLUDE_MARKER_CONTEXT_TRUNCATED");
        }

        AblControlContext? sourceContext = null;
        if (segment is { SourceUnitResultId: { } sourceUnitId, SourceLocation: { } sourceRange }
            && segment.Kind is not ("GeneratedSpace" or "ProfileSubstitution"))
        {
            Wire.Require(sourceRange.ByteLength == segment.VirtualLength,
                "El segmento físico no conserva la longitud virtual exacta.");
            var sourceOffset = checked(sourceRange.ByteOffset + virtualOffset - segment.VirtualOffset);
            sourceContext = SourceContext(sourceUnitId, sourceOffset);
            if (sourceContext.ContextUnknown) unknown.Add("SOURCE_CONTROL_CONTEXT_UNKNOWN");
            if (sourceContext.Truncated) unknown.Add("SOURCE_CONTROL_CONTEXT_TRUNCATED");
            if (segment.Kind == "Opaque") unknown.Add("OPAQUE_INCLUDE_SEGMENT");
        }
        else if (segment is not null)
            unknown.Add(segment.Kind == "ProfileSubstitution"
                ? "PROFILE_SUBSTITUTION_HAS_NO_SOURCE_BYTES" : "GENERATED_SPACE_HAS_NO_SOURCE_BYTES");

        return new("abl-control-include-context/1", control.Id, include.Id, root, virtualOffset, segment,
            sourceContext, invocationHistory, unknown.Count > 0, unknown.ToList(), false,
            "Alineación candidata de contextos locales de control con una proyección de includes del perfil y su historial de invocaciones. "
            + "No demuestra expansión efectiva, semántica AVM ni ejecución; las capas de control no se fusionan.");
    });
}
