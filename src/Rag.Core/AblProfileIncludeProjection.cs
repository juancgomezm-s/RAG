using System.Globalization;

namespace Rag.Core;

internal static class AblProfileIncludeProjection
{
    private sealed class Budget(string code, string message, string unitId, EvidenceLocation location) : Exception(message)
    { public string Code { get; } = code; public string UnitId { get; } = unitId; public EvidenceLocation Location { get; } = location; }
    private sealed record ArgumentOrigin(string SourceUnitResultId, AblProfileIncludeArgument Argument);

    internal static AblProfileIncludeProjectionDraft Build(List<AblProfileIncludeResult> units, AblGraphResult lexical,
        Snapshot snapshot, AblIncludeLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate(); var byPath = units.ToDictionary(u => u.UnitPath, StringComparer.Ordinal);
        var byId = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
        var edgeIndex = lexical.Edges.Where(e => e.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor)
            .ToLookup(e => (e.From, e.Location.ByteOffset, e.Location.ByteLength));
        var roots = new List<AblProfileIncludeRoot>(); var segments = new List<AblProfileIncludeSegment>();
        var occurrences = new List<AblProfileIncludeOccurrence>(); long totalBytes = 0; var exhausted = false;
        // Include fragments are not independent translation-unit roots: their positional/named
        // placeholders only have meaning in the call site that supplies arguments. Begin with
        // units having no resolved incoming include edge, then add deterministic roots for any
        // still-unreachable component (for example a disconnected include cycle). Never omit
        // inventory units merely because every unit in a component has an incoming edge.
        var projectionEdges = lexical.Edges
            .Where(e => (e.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor)
                && e.To is not null && byPath.ContainsKey(e.To))
            .ToList();
        var reachabilityEdges = projectionEdges.ToLookup(e => e.From, StringComparer.Ordinal);
        var includedPaths = projectionEdges.Select(e => e.To!).ToHashSet(StringComparer.Ordinal);
        var rootUnits = units.Where(u => !includedPaths.Contains(u.UnitPath)).OrderBy(u => u.UnitPath, StringComparer.Ordinal).ToList();
        var rootPaths = rootUnits.Select(u => u.UnitPath).ToHashSet(StringComparer.Ordinal);
        var supplementalRoots = new HashSet<string>(StringComparer.Ordinal);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        void MarkReachable(AblProfileIncludeResult start)
        {
            var queue = new Queue<string>(); queue.Enqueue(start.UnitPath);
            while (queue.TryDequeue(out var path))
            {
                if (!reachable.Add(path)) continue;
                foreach (var edge in reachabilityEdges[path]) queue.Enqueue(edge.To!);
            }
        }
        foreach (var rootUnit in rootUnits) MarkReachable(rootUnit);
        while (reachable.Count < units.Count)
        {
            var supplemental = units.Where(u => !reachable.Contains(u.UnitPath) && !rootPaths.Contains(u.UnitPath))
                .OrderBy(u => u.UnitPath, StringComparer.Ordinal).First();
            rootUnits.Add(supplemental); rootPaths.Add(supplemental.UnitPath); supplementalRoots.Add(supplemental.UnitPath); MarkReachable(supplemental);
        }
        foreach (var rootUnit in rootUnits)
        {
            cancellation.ThrowIfCancellationRequested(); var rootId = Wire.Id(rootUnit.Id, AblIncludePreprocessingAnalyzer.Version, "root");
            var issues = new List<AblIncludeIssue>(); long offset = 0; var truncated = false; var rootSegments = 0;
            var rootOccurrences = 0; var stack = new HashSet<string>(StringComparer.Ordinal);
            var directiveTainted = HasReachableDirective(rootUnit);
            void Issue(string code, string message, AblProfileIncludeResult unit, EvidenceLocation? location, string? occurrence = null)
                => issues.Add(new(code, message, unit.Id, location, occurrence));
            if (supplementalRoots.Contains(rootUnit.UnitPath))
                Issue("INCLUDES_UNREACHED_COMPONENT_ROOT", "Unidad agregada como raíz determinista para conservar un componente no alcanzado desde las raíces naturales; no implica que sea un punto de entrada.", rootUnit, null);
            void Segment(string? sourceUnitId, EvidenceLocation? source, AblProfileIncludeResult anchorUnit,
                EvidenceLocation anchor, string kind, long length, string? occurrence)
            {
                cancellation.ThrowIfCancellationRequested(); if (length == 0) return;
                if (segments.Count >= limits.MaxSegments) throw new Budget("INCLUDES_SEGMENT_BUDGET", "Presupuesto agregado de segmentos agotado.", anchorUnit.Id, anchor);
                if (length > limits.MaxProjectedBytes - totalBytes) throw new Budget("INCLUDES_BYTE_BUDGET", "Presupuesto agregado de bytes virtuales agotado.", anchorUnit.Id, anchor);
                segments.Add(new(Wire.Id(rootId, "segment", rootSegments.ToString(CultureInfo.InvariantCulture)), rootId,
                    rootSegments++, offset, length, kind, sourceUnitId, source, anchorUnit.Id, anchor, occurrence, null, ""));
                offset += length; totalBytes += length;
            }
            void Visit(AblProfileIncludeResult unit, string? parent, int depth, List<ArgumentOrigin> incomingArguments)
            {
                cancellation.ThrowIfCancellationRequested(); stack.Add(unit.Id);
                if (unit.Analysis.ContextUnknown || snapshot.Profile.Unknowns().Count > 0)
                    Issue("INCLUDES_PROFILE_CONTEXT_UNKNOWN", "Perfil, directiva o sustitución contiene contexto desconocido; esta raíz no se presenta como completa.", unit, null, parent);
                var cursor = unit.Analysis.ContentOffset; var end = cursor + unit.Analysis.ContentLength;
                foreach (var marker in unit.Analysis.Markers)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (marker.Location.ByteOffset < cursor || marker.Location.ByteOffset + marker.Location.ByteLength > end)
                    { Issue("INCLUDES_PROFILE_MARKER_RANGE", "Marcador fuera del tramo original; no se proyecta.", unit, marker.Location, parent); continue; }
                    var before = marker.Location.ByteOffset - cursor;
                    if (before > 0)
                    {
                        var range = new EvidenceLocation(cursor, before, null);
                        Segment(unit.Id, range, unit, range, "Source", before, parent);
                    }
                    if (occurrences.Count >= limits.MaxOccurrences)
                        throw new Budget("INCLUDES_OCCURRENCE_BUDGET", "Presupuesto agregado de ocurrencias agotado.", unit.Id, marker.Location);
                    var id = Wire.Id(rootId, "occurrence", (rootOccurrences++).ToString(CultureInfo.InvariantCulture));
                    var at = occurrences.Count; var start = offset;
                    var occurrence = new AblProfileIncludeOccurrence(id, rootId, unit.Id, marker.Id, parent, null,
                        "Unresolved", start, 0, unit.EvidenceByItem[marker.Id], null, "");
                    occurrences.Add(occurrence);
                    try
                    {
                        if (marker.Kind == "EmptyReference")
                        {
                            occurrences[at] = occurrence with { Binding = "EmptyReference" };
                        }
                        else if (marker.Kind == "Include")
                        {
                            var edges = edgeIndex[(unit.UnitPath, marker.Location.ByteOffset, marker.Location.ByteLength)];
                            var edge = edges.Count() == 1 ? edges.First() : null;
                            var target = edge?.To is not null ? byPath.GetValueOrDefault(edge.To) : null;
                            var argsAreExplicit = marker.Arguments.Count > 0;
                            var binding = target is null ? "Unsupported" : stack.Contains(target.Id) ? "Cycle"
                                : depth >= limits.MaxDepth ? "DepthBudget" : edge is null ? "Unsupported"
                                : edge.ContextDependent && !argsAreExplicit ? "ContextUnknown" : "CandidateExpanded";
                            occurrences[at] = occurrence with { TargetUnitResultId = target?.Id, Binding = binding };
                            if (binding == "CandidateExpanded")
                            {
                                var arguments = marker.Arguments.Select(a => new ArgumentOrigin(unit.Id, a)).ToList();
                                Visit(target!, id, depth + 1, arguments);
                                Segment(null, null, unit, marker.Location, "GeneratedSpace", target!.Analysis.SpaceBytes, id);
                            }
                            else
                            {
                                Issue(binding == "Cycle" ? "INCLUDES_CYCLE" : binding == "DepthBudget" ? "INCLUDES_DEPTH_BUDGET" : "INCLUDES_OPAQUE",
                                    "Inclusión no sustituida: " + binding + "; bytes originales y ancla se conservan.", unit, marker.Location, id);
                                if (binding == "DepthBudget") truncated = true;
                                Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                            }
                        }
                        else if (marker.Kind is "MacroReference" or "PositionalArgument")
                        {
                            var profileMatch = marker.Kind == "MacroReference" ? FindProfileDefine(snapshot.Profile, marker.Name) : (Found: false, Value: "", Ambiguous: false);
                            var argument = marker.Kind == "PositionalArgument"
                                ? incomingArguments.SingleOrDefault(a => a.Argument.Kind == "Positional" && a.Argument.Ordinal == marker.Ordinal)
                                : incomingArguments.SingleOrDefault(a => a.Argument.Kind == "Named" && string.Equals(a.Argument.Name, marker.Name, StringComparison.OrdinalIgnoreCase));
                            if (directiveTainted)
                            {
                                occurrences[at] = occurrence with { Binding = "DirectiveContextUnknown" };
                                Issue("INCLUDES_PROFILE_DIRECTIVE_CONTEXT_OPAQUE", "Una directiva no evaluada en una unidad alcanzable puede alterar el contexto de macros de esta raíz; no se sustituyen macros ni argumentos.", unit, marker.Location, id);
                                Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                            }
                            else if (profileMatch.Ambiguous)
                            {
                                occurrences[at] = occurrence with { Binding = "ProfileDefineAmbiguous" };
                                Issue("INCLUDES_PROFILE_DEFINE_AMBIGUOUS", "El nombre de define coincide con varias claves del perfil; no se elige una.", unit, marker.Location, id);
                                Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                            }
                            else if (profileMatch.Found && argument is not null)
                            {
                                occurrences[at] = occurrence with { Binding = "ProfileArgumentAmbiguous" };
                                Issue("INCLUDES_PROFILE_ARGUMENT_COLLISION", "El nombre coincide con un define del perfil y un argumento de include; no se asume precedencia.", unit, marker.Location, id);
                                Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                            }
                            else if (profileMatch.Found)
                            {
                                var encoding = AblIncludePreprocessingAnalyzer.EncodingFor(snapshot.Profile.EncodingName);
                                if (encoding is null || !AblIncludePreprocessingAnalyzer.SafeProfileDefine(profileMatch.Value, encoding))
                                {
                                    occurrences[at] = occurrence with { Binding = "ProfileDefineUnsupported" };
                                    Issue("INCLUDES_PROFILE_DEFINE_UNSUPPORTED", "Valor de define fuera del subconjunto de sustitución segura.", unit, marker.Location, id);
                                    Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                                }
                                else
                                {
                                    var length = encoding.GetByteCount(profileMatch.Value);
                                    occurrences[at] = occurrence with { Binding = "ProfileDefine", VirtualLength = length };
                                    Segment(null, null, unit, marker.Location, "ProfileSubstitution", length, id);
                                }
                            }
                            else
                            {
                                if (argument is not null)
                                {
                                    var sourceUnit = byId[argument.SourceUnitResultId];
                                    var length = argument.Argument.ValueLocation.ByteLength;
                                    occurrences[at] = occurrence with { TargetUnitResultId = sourceUnit.Id, Binding = "IncludeArgument", VirtualLength = length };
                                    Segment(sourceUnit.Id, argument.Argument.ValueLocation, unit, marker.Location, "ArgumentSubstitution", length, id);
                                }
                                else
                                {
                                    occurrences[at] = occurrence with { Binding = "UnknownPreprocessorName" };
                                    Issue("INCLUDES_PROFILE_UNRESOLVED", "No hay definición explícita ni argumento de include que permita resolver la referencia.", unit, marker.Location, id);
                                    Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                                }
                            }
                        }
                        else
                        {
                            occurrences[at] = occurrence with { Binding = marker.Kind };
                            Issue("INCLUDES_OPAQUE", "Forma de macro/include fuera del subconjunto soportado.", unit, marker.Location, id);
                            Segment(unit.Id, marker.Location, unit, marker.Location, "Opaque", marker.Location.ByteLength, id);
                        }
                    }
                    finally { occurrences[at] = occurrences[at] with { VirtualOffset = start, VirtualLength = offset - start }; }
                    cursor = marker.Location.ByteOffset + marker.Location.ByteLength;
                }
                if (cursor < end)
                {
                    var range = new EvidenceLocation(cursor, end - cursor, null);
                    Segment(unit.Id, range, unit, range, "Source", range.ByteLength, parent);
                }
                stack.Remove(unit.Id);
            }

            bool HasReachableDirective(AblProfileIncludeResult start)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal); var queue = new Queue<string>(); queue.Enqueue(start.UnitPath);
                while (queue.TryDequeue(out var path))
                {
                    if (!seen.Add(path)) continue;
                    if (byPath[path].Analysis.Diagnostics.Any(d => d.Code == "INCLUDES_PROFILE_DIRECTIVE_OPAQUE")) return true;
                    foreach (var edge in reachabilityEdges[path]) queue.Enqueue(edge.To!);
                }
                return false;
            }

            if (exhausted)
            {
                issues.Add(new("INCLUDES_GLOBAL_BUDGET", "Raíz pendiente por presupuesto agregado agotado antes de recorrerla.", rootUnit.Id, null, null));
                truncated = true;
            }
            else
            {
                try { Visit(rootUnit, null, 0, []); }
                catch (Budget ex)
                {
                    issues.Add(new(ex.Code, ex.Message, ex.UnitId, ex.Location, null)); exhausted = true; truncated = true;
                }
            }
            roots.Add(new(rootId, rootUnit.Id, rootUnit.UnitPath, offset, issues.Count == 0, truncated, issues));
        }
        return new(roots, segments, occurrences, roots.All(r => r.Complete), exhausted || roots.Any(r => r.Truncated));
    }

    private static (bool Found, string Value, bool Ambiguous) FindProfileDefine(AnalysisProfile profile, string? name)
    {
        if (profile.Defines is null || string.IsNullOrWhiteSpace(name)) return (false, "", false);
        var matches = profile.Defines.Where(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count switch { 0 => (false, "", false), 1 => (true, matches[0].Value, false), _ => (false, "", true) };
    }
}
