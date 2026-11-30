using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Rag.Core;

namespace Rag.Web;

internal sealed record ManagedReviewQueueCursor(string View, string? SourceFilter, string? TargetType, string SourceId,
    string? SnapshotId, long? Generation, CodeDiscoveryQueueCursor? Position, string? CatalogToken = null);
internal sealed record ManagedReviewQueueItem(string SourceId, string SourceTitle, string SnapshotId, CodeDiscoveryQueueItem Item);

internal sealed partial class ManagedCodeSources
{
    public object ReviewQueue(string view, string? sourceId, string? targetType, string? cursor, CancellationToken cancellation)
    {
        const int pageSize = 10, resultBudget = 3, sourceBudget = 8;
        Wire.Require((view is "unreviewed" or "follow-up" or "reviewed")
            && (sourceId is null || ValidKey(sourceId)) && (targetType is null or "candidate" or "openQuestion"),
            "Filtros de la cola de revisión inválidos.");
        var marker = DecodeMarker(cursor);
        Wire.Require(marker is null || marker.View == view && marker.SourceFilter == sourceId && marker.TargetType == targetType,
            "El marcador pertenece a otros filtros de revisión.");
        if (!HasCatalog()) return new { sources = Array.Empty<CodeFollowUpSource>(), items = Array.Empty<ManagedReviewQueueItem>(),
            examinedResults = 0, examinedSources = 0, partial = false, reset = marker is not null,
            resetReason = marker is null ? null : "catalog", nextCursor = (string?)null };

        return _catalog!.Read(state =>
        {
            var active = (state.RegisteredCodeSources?.Values.AsEnumerable() ?? [])
                .Where(source => source.History[^1].Active).OrderBy(source => source.Id, StringComparer.Ordinal).ToList();
            var selected = active.Where(source => sourceId is null || source.Id == sourceId).ToList();
            var catalogToken = Wire.Hash(Wire.Encode(selected.Select(source => new { source.Id, source.History[^1].Number }).ToArray()));
            string? resetReason = marker is not null && marker.CatalogToken != catalogToken ? "catalog" : null;
            var resumeMarker = resetReason is null ? marker : null;
            var sources = active.ToDictionary(source => source.Id,
                source => new CodeFollowUpSource(source.Id, source.History[^1].Title, "not-examined"), StringComparer.Ordinal);
            var items = new List<ManagedReviewQueueItem>(pageSize);
            var examinedResults = 0;
            var examinedSources = 0;
            var partial = false;
            string? nextCursor = null;
            foreach (var source in selected.Where(source => resumeMarker is null
                || StringComparer.Ordinal.Compare(source.Id, resumeMarker.SourceId) >= 0))
            {
                cancellation.ThrowIfCancellationRequested();
                if (items.Count == pageSize || examinedResults >= resultBudget || examinedSources >= sourceBudget)
                {
                    nextCursor = EncodeMarker(new(view, sourceId, targetType, source.Id, null, null, null, catalogToken));
                    break;
                }
                examinedSources++;
                var title = source.History[^1].Title;
                try
                {
                    var resume = resumeMarker?.SourceId == source.Id ? resumeMarker : null;
                    var summary = UseRegistered(source, null, (workbench, configuration) => workbench.ExplorationReviewQueue(
                        source.Id, configuration, view, targetType, resultBudget - examinedResults, pageSize - items.Count,
                        resume, cancellation));
                    sources[source.Id] = new(source.Id, title, summary.State);
                    if (summary.Reset) resetReason ??= "inventory";
                    if (summary.Page is not { } page) continue;
                    examinedResults += page.ResultsExamined;
                    partial |= page.Partial;
                    items.AddRange(page.Items.Select(item => new ManagedReviewQueueItem(source.Id, title, summary.SnapshotId!, item)));
                    if (page.HasMore)
                    {
                        nextCursor = EncodeMarker(new(view, sourceId, targetType, source.Id,
                            summary.SnapshotId, summary.Generation, page.NextCursor, catalogToken));
                        break;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    sources[source.Id] = new(source.Id, title, "unavailable");
                    partial = true;
                }
            }
            return new { sources = sources.Values.ToList(), items, examinedResults, examinedSources, partial,
                reset = resetReason is not null, resetReason, nextCursor };
        });
    }

    private static ManagedReviewQueueCursor? DecodeMarker(string? value)
    {
        if (value is null) return null;
        Wire.Require(value.Length is > 0 and <= 1500, "Marcador de revisión inválido.");
        try
        {
            var marker = Wire.Decode<ManagedReviewQueueCursor>(Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(value)));
            Wire.Require(marker is not null && ValidKey(marker.SourceId) && (marker.CatalogToken is null or { Length: 64 })
                && (marker.Position is null
                    ? marker.SnapshotId is null && marker.Generation is null
                    : marker.SnapshotId is { Length: 64 } && marker.Generation > 0),
                "Marcador de revisión inválido.");
            return marker;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new InvalidOperationException("Marcador de revisión inválido.", ex);
        }
    }

    private static string EncodeMarker(ManagedReviewQueueCursor marker) =>
        WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(Wire.Encode(marker)));
}
