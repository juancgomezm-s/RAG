using System.Globalization;

namespace Rag.Core;

internal static class AblIncludeProjection
{
    private sealed class Budget(string code, string message, string unitId, EvidenceLocation location) : Exception(message)
    { public string Code { get; } = code; public string UnitId { get; } = unitId; public EvidenceLocation Location { get; } = location; }
    internal static AblIncludeProjectionDraft Build(List<AblIncludeResult> units, AblGraphResult lexical, AblIncludeLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate(); var byPath = units.ToDictionary(u => u.UnitPath, StringComparer.Ordinal);
        var edgeIndex = lexical.Edges.Where(e => e.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor)
            .ToLookup(e => (e.From, e.Location.ByteOffset, e.Location.ByteLength));
        var roots = new List<AblIncludeRoot>(); var segments = new List<AblIncludeSegment>(); var occurrences = new List<AblIncludeOccurrence>();
        long totalBytes = 0; var exhausted = false;
        foreach (var rootUnit in units)
        {
            cancellation.ThrowIfCancellationRequested(); var rootId = Wire.Id(rootUnit.Id, "projection-root"); var issues = new List<AblIncludeIssue>();
            long offset = 0; var truncated = false; var tainted = false; var rootSegments = 0; var rootOccurrences = 0; var stack = new HashSet<string>(StringComparer.Ordinal);
            void Issue(string code, string message, AblIncludeResult unit, EvidenceLocation? location, string? occurrence = null)
            { issues.Add(new(code, message, unit.Id, location, occurrence)); tainted = true; }
            void Segment(AblIncludeResult unit, EvidenceLocation anchor, EvidenceLocation? source, string kind, long length, string? occurrence)
            {
                cancellation.ThrowIfCancellationRequested(); if (length == 0) return;
                if (segments.Count >= limits.MaxSegments) throw new Budget("INCLUDES_SEGMENT_BUDGET", "Presupuesto agregado de segmentos agotado.", unit.Id, anchor);
                if (length > limits.MaxProjectedBytes - totalBytes) throw new Budget("INCLUDES_BYTE_BUDGET", "Presupuesto agregado de bytes virtuales agotado.", unit.Id, anchor);
                segments.Add(new(Wire.Id(rootId, "segment", rootSegments.ToString(CultureInfo.InvariantCulture)), rootId, rootSegments++, offset, length, kind,
                    unit.Id, source, anchor, occurrence, null, "")); offset += length; totalBytes += length;
            }
            void Visit(AblIncludeResult unit, string? parent, int depth)
            {
                cancellation.ThrowIfCancellationRequested(); stack.Add(unit.Id);
                if (unit.Analysis.ContextUnknown) Issue("INCLUDES_CONTEXT_UNKNOWN", "Contexto de unidad no confirmado; referencias no sustituidas como activas.", unit, null, parent);
                var cursor = unit.Analysis.ContentOffset; var end = cursor + unit.Analysis.ContentLength;
                foreach (var marker in unit.Analysis.Markers)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var before = marker.Location.ByteOffset - cursor;
                    if (before > 0) { var range = new EvidenceLocation(cursor, before, null); Segment(unit, range, range, "Source", before, parent); }
                    if (occurrences.Count >= limits.MaxOccurrences) throw new Budget("INCLUDES_OCCURRENCE_BUDGET", "Presupuesto agregado de ocurrencias agotado.", unit.Id, marker.Location);
                    var id = Wire.Id(rootId, "occurrence", (rootOccurrences++).ToString(CultureInfo.InvariantCulture));
                    var edges = edgeIndex[(unit.UnitPath, marker.Location.ByteOffset, marker.Location.ByteLength)]; var edge = edges.Count() == 1 ? edges.First() : null;
                    var target = edge?.To is not null ? byPath.GetValueOrDefault(edge.To) : null;
                    var binding = unit.Analysis.ContextUnknown || tainted ? "ContextUnknown" : marker.Kind == "EmptyReference" ? "EmptyReference"
                        : marker.Kind != "Include" ? marker.Kind : edge is null ? "Unsupported" : edge.Binding != AblBinding.CandidateInInventory ? edge.Binding.ToString()
                        : edge.ContextDependent ? "ContextUnknown" : target is null ? "Unsupported" : stack.Contains(target.Id) ? "Cycle"
                        : depth >= limits.MaxDepth ? "DepthBudget" : "CandidateExpanded";
                    var at = occurrences.Count; var start = offset;
                    occurrences.Add(new(id, rootId, unit.Id, marker.Id, parent, target?.Id, binding, start, 0,
                        unit.EvidenceByItem[marker.Id], target?.EvidenceByItem.GetValueOrDefault("content"), ""));
                    try
                    {
                        if (binding == "CandidateExpanded")
                        {
                            Visit(target!, id, depth + 1);
                            Segment(unit, marker.Location, null, "GeneratedSpace", unit.Analysis.SpaceBytes, id);
                        }
                        else if (binding != "EmptyReference")
                        {
                            Issue(binding == "Cycle" ? "INCLUDES_CYCLE" : binding == "DepthBudget" ? "INCLUDES_DEPTH_BUDGET" : "INCLUDES_OPAQUE",
                                "Referencia no sustituida: " + binding + "; rango original conservado, sin expansión completa.", unit, marker.Location, id);
                            if (binding == "DepthBudget") truncated = true;
                            Segment(unit, marker.Location, marker.Location, "Opaque", marker.Location.ByteLength, id);
                        }
                    }
                    finally { occurrences[at] = occurrences[at] with { VirtualLength = offset - start }; }
                    cursor = marker.Location.ByteOffset + marker.Location.ByteLength;
                }
                if (cursor < end) { var range = new EvidenceLocation(cursor, end - cursor, null); Segment(unit, range, range, "Source", range.ByteLength, parent); }
                stack.Remove(unit.Id);
            }
            if (exhausted)
            { issues.Add(new("INCLUDES_GLOBAL_BUDGET", "Raíz pendiente por presupuesto agregado agotado antes de recorrerla.", rootUnit.Id, null, null)); truncated = true; }
            else
            {
                try { Visit(rootUnit, null, 0); }
                catch (Budget ex) { issues.Add(new(ex.Code, ex.Message, ex.UnitId, ex.Location, null)); exhausted = true; truncated = true; }
            }
            roots.Add(new(rootId, rootUnit.Id, rootUnit.UnitPath, offset, issues.Count == 0, truncated, issues));
        }
        return new(roots, segments, occurrences, roots.All(r => r.Complete), exhausted || roots.Any(r => r.Truncated));
    }
}
