using System.Globalization;
using System.Security.Cryptography;

namespace Rag.Core;

/// <summary>
/// Deterministic, offline accumulation of connector snapshot pages. It returns a candidate for an
/// external importer; it does not alter Workspace state, authorize principals, or publish a library.
/// </summary>
public static class DocumentSnapshotCoordinator
{
    public static DocumentSnapshotCheckpoint Begin(DocumentSnapshotSourceSpec source, string watermark)
    {
        ValidateSource(source);
        Wire.Text(watermark, "watermark de snapshot");
        return Create(source, watermark, null, [], [], [], 0, 0, 0, 0, false, false);
    }

    public static DocumentSnapshotCheckpoint Resume(DocumentSnapshotCheckpoint checkpoint,
        DocumentSnapshotSourceSpec source)
    {
        ValidateSource(source);
        VerifyCheckpoint(checkpoint, source);
        Wire.Require(checkpoint.SourceId == source.SourceId && checkpoint.ConfigRevision == source.ConfigRevision
            && checkpoint.ConnectorVersion == source.ConnectorVersion
            && checkpoint.NormalizationVersion == source.NormalizationVersion,
            "El checkpoint pertenece a otra configuración o versión; inicia una reconciliación nueva.");
        Wire.Require(!checkpoint.Complete, "El snapshot ya está completo.");
        return Create(source, checkpoint.Watermark, checkpoint.NextCursor, checkpoint.ItemsByExternalId,
            checkpoint.TombstonesByExternalId, checkpoint.PageIds, checkpoint.Pages, checkpoint.Items,
            checkpoint.PayloadBytes, checkpoint.MetadataBytes, false, false);
    }

    public static DocumentSnapshotCheckpoint Append(DocumentSnapshotCheckpoint checkpoint,
        DocumentSnapshotSourceSpec source, DocumentSnapshotPage page, CancellationToken cancellation = default)
    {
        ValidateSource(source);
        Wire.Require(page is not null, "Falta la página del snapshot.");
        VerifyCheckpoint(checkpoint, source);
        Wire.Require(!checkpoint.Complete && !checkpoint.Cancelled && checkpoint.SourceId == source.SourceId
            && checkpoint.ConfigRevision == source.ConfigRevision && checkpoint.ConnectorVersion == source.ConnectorVersion
            && checkpoint.NormalizationVersion == source.NormalizationVersion,
            "El checkpoint quedó obsoleto para esta fuente/configuración/versiones.");
        Wire.Require(page.SourceId == source.SourceId && page.ConfigRevision == source.ConfigRevision
            && page.Watermark == checkpoint.Watermark && page.ConnectorVersion == source.ConnectorVersion
            && page.NormalizationVersion == source.NormalizationVersion,
            "La página cambió de fuente, revisión, watermark o versión.");
        if (page.RequestCursor is not null) Wire.Require(page.RequestCursor.Length <= 2048, "Cursor de solicitud demasiado largo.");
        if (page.NextCursor is not null) Wire.Require(page.NextCursor.Length is > 0 and <= 2048, "Cursor siguiente inválido.");
        Wire.Require(page is not null && page.Items is not null && page.Tombstones is not null, "La página carece de colecciones válidas.");
        Wire.Require(checkpoint.Pages < source.Limits.MaxPages
            && page.Items.Count + page.Tombstones.Count <= source.Limits.MaxPageItems,
            "La página excede el límite de páginas o elementos.");
        foreach (var item in page.Items) ValidateItem(item, source.Limits);
        foreach (var tombstone in page.Tombstones) ValidateTombstone(tombstone, source.Limits);
        var pageId = PageId(page);
        if (checkpoint.PageIds.Contains(pageId, StringComparer.Ordinal)) return checkpoint;
        Wire.Require(page.RequestCursor == checkpoint.NextCursor, "Cursor inesperado; se conserva el checkpoint anterior.");

        var items = checkpoint.ItemsByExternalId.ToDictionary(x => x.ExternalId, StringComparer.Ordinal);
        var tombstones = checkpoint.TombstonesByExternalId.ToDictionary(x => x.ExternalId, StringComparer.Ordinal);
        long addedBytes = 0;
        foreach (var item in page.Items)
        {
            if (cancellation.IsCancellationRequested) return MarkCancelled(checkpoint, source);
            if (tombstones.ContainsKey(item.ExternalId)) throw new InvalidDataException("Un recurso no puede estar activo y eliminado en el mismo snapshot.");
            if (items.TryGetValue(item.ExternalId, out var old))
            {
                Wire.Require(old.ContentVersion == item.ContentVersion && old.ContentSha256 == item.ContentSha256
                    && ItemId(old) == ItemId(item), "El mismo recurso cambió dentro de un watermark; se requiere snapshot nuevo.");
                continue;
            }
            items.Add(item.ExternalId, item);
            addedBytes = checked(addedBytes + item.Payload.LongLength);
        }
        foreach (var tombstone in page.Tombstones)
        {
            if (cancellation.IsCancellationRequested) return MarkCancelled(checkpoint, source);
            if (items.ContainsKey(tombstone.ExternalId)) throw new InvalidDataException("Un recurso no puede estar activo y eliminado en el mismo snapshot.");
            if (tombstones.TryGetValue(tombstone.ExternalId, out var old))
                Wire.Require(old == tombstone, "Tombstone contradictorio para el mismo recurso.");
            else tombstones.Add(tombstone.ExternalId, tombstone);
        }
        var itemCount = items.Count + tombstones.Count;
        var byteCount = checked(checkpoint.PayloadBytes + addedBytes);
        var metadataBytes = checked(items.Values.Sum(ItemMetadataBytes) + tombstones.Values.Sum(TombstoneMetadataBytes));
        Wire.Require(itemCount <= source.Limits.MaxItems && byteCount <= source.Limits.MaxPayloadBytes
            && metadataBytes <= source.Limits.MaxMetadataBytes,
            "El snapshot excede el límite acumulado de elementos, payload o metadatos.");
        if (page.IsFinal)
            Wire.Require(page.NextCursor is null, "La página final no puede dejar cursor pendiente.");
        else
            Wire.Require(!string.IsNullOrWhiteSpace(page.NextCursor) && page.NextCursor != page.RequestCursor,
                "La página incompleta requiere un cursor siguiente distinto.");
        if (cancellation.IsCancellationRequested) return MarkCancelled(checkpoint, source);
        return Create(source, checkpoint.Watermark, page.NextCursor,
            items.Values.OrderBy(x => x.ExternalId, StringComparer.Ordinal).ToList(),
            tombstones.Values.OrderBy(x => x.ExternalId, StringComparer.Ordinal).ToList(),
            [.. checkpoint.PageIds, pageId], checkpoint.Pages + 1, itemCount, byteCount, metadataBytes, page.IsFinal, false);
    }

    public static DocumentSnapshotValidation Validate(DocumentSnapshotCheckpoint checkpoint,
        DocumentSnapshotSourceSpec source)
    {
        ValidateSource(source);
        VerifyCheckpoint(checkpoint, source);
        var diagnostics = new List<string>();
        if (checkpoint.SourceId != source.SourceId || checkpoint.ConfigRevision != source.ConfigRevision
            || checkpoint.ConnectorVersion != source.ConnectorVersion || checkpoint.NormalizationVersion != source.NormalizationVersion)
            diagnostics.Add("SourceOrConfigurationChanged");
        if (checkpoint.Cancelled) diagnostics.Add("Cancelled");
        if (!checkpoint.Complete) diagnostics.Add("EnumerationIncomplete");
        var state = diagnostics.Any(x => x == "SourceOrConfigurationChanged") ? SnapshotValidationState.Rejected
            : diagnostics.Count > 0 ? SnapshotValidationState.Partial : SnapshotValidationState.Valid;
        return new(state, diagnostics, checkpoint.Complete && state == SnapshotValidationState.Valid,
            checkpoint.ConfigRevision, checkpoint.Watermark, checkpoint.Pages,
            checkpoint.ItemsByExternalId.Count + checkpoint.TombstonesByExternalId.Count, checkpoint.PayloadBytes,
            checkpoint.MetadataBytes, checkpoint.ConnectorVersion, checkpoint.NormalizationVersion);
    }

    public static DocumentSnapshotProposal Propose(DocumentSnapshotCheckpoint checkpoint,
        DocumentSnapshotSourceSpec source)
    {
        var validation = Validate(checkpoint, source);
        Wire.Require(validation.CompleteEnumeration, "No se propone importación desde un snapshot parcial, cancelado u obsoleto.");
        var candidateItems = checkpoint.ItemsByExternalId.OrderBy(x => x.ExternalId, StringComparer.Ordinal)
            .Select(item => new DocumentSnapshotCandidateItem(item, SnapshotAccessDecision.Deny,
                "PrincipalAuthorizationUnavailable")).ToList();
        var id = Wire.Id("document-snapshot-proposal/1", source.SourceId, source.ConfigRevision, checkpoint.Watermark,
            source.ConnectorVersion, source.NormalizationVersion,
            Wire.Encode(candidateItems.Select(x => ItemId(x.Item)).Order(StringComparer.Ordinal)),
            Wire.Encode(checkpoint.TombstonesByExternalId.OrderBy(x => x.ExternalId, StringComparer.Ordinal)
                .ThenBy(x => x.ContentVersion, StringComparer.Ordinal)
                .ThenBy(x => x.DeletedUtc?.ToString("O", CultureInfo.InvariantCulture), StringComparer.Ordinal)));
        // Complete describes snapshot integrity only. CanPublish stays false until a separate importer
        // applies an approved identity/ACL policy and atomically integrates with the document pipeline.
        return new(id, source.SourceId, source.ConfigRevision, checkpoint.Watermark, candidateItems,
            [.. checkpoint.TombstonesByExternalId], validation, false);
    }

    private static DocumentSnapshotCheckpoint Create(DocumentSnapshotSourceSpec source, string watermark,
        string? cursor, List<DocumentSnapshotItem> items, List<DocumentSnapshotTombstone> tombstones,
        List<string> pageIds, int pages, int count, long bytes, long metadataBytes, bool complete, bool cancelled)
    {
        var id = Wire.Id("document-snapshot-checkpoint/1", source.SourceId, source.ConfigRevision, watermark,
            cursor ?? "<end>", pages.ToString(CultureInfo.InvariantCulture), count.ToString(CultureInfo.InvariantCulture),
            bytes.ToString(CultureInfo.InvariantCulture), source.ConnectorVersion, source.NormalizationVersion,
            metadataBytes.ToString(CultureInfo.InvariantCulture), Wire.Encode(items.Select(ItemId)),
            Wire.Encode(tombstones.OrderBy(x => x.ExternalId, StringComparer.Ordinal)
                .ThenBy(x => x.ContentVersion, StringComparer.Ordinal)
                .ThenBy(x => x.DeletedUtc?.ToString("O", CultureInfo.InvariantCulture), StringComparer.Ordinal)), Wire.Encode(pageIds),
            complete.ToString(), cancelled.ToString());
        return new(id, source.SourceId, source.ConfigRevision, watermark, cursor, pages, count, bytes,
            [.. items], metadataBytes, [.. tombstones], [.. pageIds], source.ConnectorVersion, source.NormalizationVersion, complete, cancelled);
    }

    private static DocumentSnapshotCheckpoint MarkCancelled(DocumentSnapshotCheckpoint checkpoint,
        DocumentSnapshotSourceSpec source) => Create(source, checkpoint.Watermark, checkpoint.NextCursor,
        checkpoint.ItemsByExternalId, checkpoint.TombstonesByExternalId, checkpoint.PageIds, checkpoint.Pages,
        checkpoint.Items, checkpoint.PayloadBytes, checkpoint.MetadataBytes, checkpoint.Complete, true);

    private static void VerifyCheckpoint(DocumentSnapshotCheckpoint checkpoint, DocumentSnapshotSourceSpec source)
    {
        Wire.Require(checkpoint.ItemsByExternalId is not null && checkpoint.TombstonesByExternalId is not null
            && checkpoint.PageIds is not null && checkpoint.ItemsByExternalId.All(x => x is not null)
            && checkpoint.TombstonesByExternalId.All(x => x is not null)
            && checkpoint.PageIds.All(x => !string.IsNullOrWhiteSpace(x))
            && checkpoint.PageIds.Distinct(StringComparer.Ordinal).Count() == checkpoint.PageIds.Count
            && checkpoint.ItemsByExternalId.Select(x => x.ExternalId).Distinct(StringComparer.Ordinal).Count() == checkpoint.ItemsByExternalId.Count
            && checkpoint.TombstonesByExternalId.Select(x => x.ExternalId).Distinct(StringComparer.Ordinal).Count() == checkpoint.TombstonesByExternalId.Count
            && !checkpoint.ItemsByExternalId.Select(x => x.ExternalId).Intersect(checkpoint.TombstonesByExternalId.Select(x => x.ExternalId), StringComparer.Ordinal).Any(),
            "Checkpoint con identidad duplicada o contradicción entre recurso y tombstone.");
        foreach (var item in checkpoint.ItemsByExternalId) ValidateItem(item, source.Limits);
        foreach (var tombstone in checkpoint.TombstonesByExternalId) ValidateTombstone(tombstone, source.Limits);
        Wire.Require(checkpoint.Items == checkpoint.ItemsByExternalId.Count + checkpoint.TombstonesByExternalId.Count
            && checkpoint.PayloadBytes == checkpoint.ItemsByExternalId.Sum(x => (long)x.Payload.Length)
            && checkpoint.MetadataBytes == checkpoint.ItemsByExternalId.Sum(ItemMetadataBytes) + checkpoint.TombstonesByExternalId.Sum(TombstoneMetadataBytes)
            && checkpoint.Pages == checkpoint.PageIds.Count && checkpoint.Pages <= source.Limits.MaxPages
            && checkpoint.Items <= source.Limits.MaxItems && checkpoint.PayloadBytes <= source.Limits.MaxPayloadBytes
            && checkpoint.MetadataBytes <= source.Limits.MaxMetadataBytes,
            "Contadores del checkpoint inconsistentes o fuera de presupuesto.");
        Wire.Require((!checkpoint.Complete || checkpoint.Pages > 0 && checkpoint.NextCursor is null && !checkpoint.Cancelled)
            && (checkpoint.Pages == 0 || checkpoint.NextCursor is not null || checkpoint.Complete)
            && (checkpoint.NextCursor is null || checkpoint.NextCursor.Length <= 2048),
            "Estado final/cursor del checkpoint inconsistente.");
        var recordedSource = source with { SourceId = checkpoint.SourceId, ConfigRevision = checkpoint.ConfigRevision,
            ConnectorVersion = checkpoint.ConnectorVersion, NormalizationVersion = checkpoint.NormalizationVersion };
        var expected = Create(recordedSource, checkpoint.Watermark, checkpoint.NextCursor, checkpoint.ItemsByExternalId,
            checkpoint.TombstonesByExternalId, checkpoint.PageIds, checkpoint.Pages, checkpoint.Items,
            checkpoint.PayloadBytes, checkpoint.MetadataBytes, checkpoint.Complete, checkpoint.Cancelled);
        Wire.Require(checkpoint.Id == expected.Id, "Checkpoint alterado o inconsistente.");
    }

    private static void ValidateSource(DocumentSnapshotSourceSpec source)
    {
        Wire.Require(source is not null, "Falta definición de fuente.");
        Wire.Text(source.SourceId, "sourceId"); Wire.Text(source.ConfigRevision, "configRevision");
        Wire.Text(source.ConnectorVersion, "versión de conector"); Wire.Text(source.NormalizationVersion, "versión de normalización");
        Wire.Require(source.Limits is not null && source.Limits.MaxPages is >= 1 and <= 10000
            && source.Limits.MaxItems is >= 1 and <= 1000000 && source.Limits.MaxPayloadBytes is >= 1 and <= 1073741824
            && source.Limits.MaxPageItems is >= 1 and <= 10000 && source.Limits.MaxItemBytes is >= 1
            && source.Limits.MaxItemBytes <= source.Limits.MaxPayloadBytes
            && source.Limits.MaxItemMetadataBytes is >= 1 and <= 1048576
            && source.Limits.MaxMetadataBytes is >= 1 and <= 1073741824
            && source.Limits.MaxItemMetadataBytes <= source.Limits.MaxMetadataBytes, "Límites de snapshot inválidos.");
        if (source.Credential is { } credential)
            Wire.Require(credential.Scheme is "secret" or "vault" or "env"
                && !string.IsNullOrWhiteSpace(credential.Reference) && credential.Reference.Length <= 512,
                "La credencial debe ser una referencia opaca secret://, vault:// o env://.");
        if (source.Kind == SnapshotConnectorKind.ApprovedDatabaseView)
        {
            Wire.Require(!string.IsNullOrWhiteSpace(source.ApprovedQueryId) ^ !string.IsNullOrWhiteSpace(source.ApprovedViewId),
                "La fuente de BD requiere exactamente un queryId o viewId aprobado; no admite SQL libre.");
            var approvedId = source.ApprovedQueryId ?? source.ApprovedViewId!;
            Wire.Require(approvedId.Length <= 128 && approvedId.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':'),
                "El identificador aprobado debe ser un ID opaco, no una consulta textual.");
            Wire.Require(source.Parameters is not null && source.Parameters.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == source.Parameters.Count,
                "Los parámetros tipados deben tener nombres únicos.");
        }
        else Wire.Require(source.Kind == SnapshotConnectorKind.TypedThirdParty, "Tipo de conector no admitido.");
        foreach (var parameter in source.Parameters ?? []) ValidateParameter(parameter);
    }

    private static void ValidateParameter(SnapshotTypedParameter parameter)
    {
        Wire.Require(parameter is not null && parameter.Name is { Length: >= 1 and <= 128 } && parameter.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && parameter.Value is not null && parameter.Value.Length <= 4096, "Parámetro tipado inválido.");
        var valid = parameter.Type switch
        {
            SnapshotParameterType.String => true,
            SnapshotParameterType.Integer => long.TryParse(parameter.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            SnapshotParameterType.Decimal => decimal.TryParse(parameter.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
            SnapshotParameterType.Boolean => bool.TryParse(parameter.Value, out _),
            SnapshotParameterType.Date => DateOnly.TryParseExact(parameter.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            SnapshotParameterType.DateTimeOffset => DateTimeOffset.TryParse(parameter.Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            _ => false
        };
        Wire.Require(valid, "El valor no coincide con el tipo del parámetro.");
    }

    private static void ValidateItem(DocumentSnapshotItem item, DocumentSnapshotLimits limits)
    {
        Wire.Require(item is not null, "Elemento de snapshot nulo.");
        Wire.Text(item.ExternalId, "externalResourceId"); Wire.Text(item.ContentVersion, "contentVersion");
        Wire.Text(item.DisplayName, "displayName"); Wire.Text(item.ContentType, "contentType");
        Wire.Require(item.Payload is { Length: > 0 } && item.Payload.Length <= limits.MaxItemBytes
            && IsDigest(item.ContentSha256) && Convert.ToHexStringLower(SHA256.HashData(item.Payload)) == item.ContentSha256,
            "Payload vacío, fuera de límite o hash SHA-256 incorrecto.");
        Wire.Require(item.Acl is not null && Enum.IsDefined(item.Acl.State)
            && item.Acl.Grants is { Count: <= 4096 },
            "ACL ausente o mal formada; acceso denegado.");
        if (item.Acl.State != SnapshotAclState.Present)
            Wire.Require(item.Acl.Grants.Count == 0, "ACL desconocida/mal formada no puede incluir grants.");
        foreach (var grant in item.Acl.Grants)
            Wire.Require(!string.IsNullOrWhiteSpace(grant.PrincipalReference) && grant.PrincipalReference.Length <= 512
                && grant.Permissions is { Count: >= 1 and <= 32 }
                && grant.Permissions.All(p => p is "read" or "write" or "manage"), "Grant ACL inválido.");
        if (item.CanonicalResourceKey is not null) Wire.Require(item.CanonicalResourceKey.Length <= 512, "Clave canónica demasiado larga.");
        Wire.Require(ItemMetadataBytes(item) <= limits.MaxItemMetadataBytes,
            "Metadatos de recurso fuera del límite individual.");
    }

    private static void ValidateTombstone(DocumentSnapshotTombstone item, DocumentSnapshotLimits limits) =>
        Wire.Require(item is not null && !string.IsNullOrWhiteSpace(item.ExternalId) && item.ExternalId.Length <= 8192
            && !string.IsNullOrWhiteSpace(item.ContentVersion) && item.ContentVersion.Length <= 8192
            && TombstoneMetadataBytes(item) <= limits.MaxItemMetadataBytes,
            "Tombstone sin identidad/versión explícita o fuera del límite individual de metadatos.");

    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string ItemId(DocumentSnapshotItem item) => Wire.Id(item.ExternalId, item.ContentVersion,
        item.ContentSha256, item.DisplayName, item.ModifiedUtc?.ToString("O", CultureInfo.InvariantCulture) ?? "",
        item.ContentType, item.Acl.State.ToString(), Wire.Encode(ItemAcl(item.Acl)), item.CanonicalResourceKey ?? "");
    private static long ItemMetadataBytes(DocumentSnapshotItem item) =>
        System.Text.Encoding.UTF8.GetByteCount(Wire.Encode(new { item.ExternalId, item.DisplayName, item.ContentVersion,
            item.ContentSha256, item.ContentType, item.ModifiedUtc, item.CanonicalResourceKey, Acl = ItemAcl(item.Acl) }));
    private static object ItemAcl(SnapshotAcl acl) => new
    {
        acl.State,
        Grants = acl.Grants.GroupBy(x => x.PrincipalReference, StringComparer.Ordinal).OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(group => new
            {
                PrincipalReference = group.Key,
                Permissions = group.SelectMany(x => x.Permissions).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            })
    };
    private static long TombstoneMetadataBytes(DocumentSnapshotTombstone tombstone) =>
        System.Text.Encoding.UTF8.GetByteCount(Wire.Encode(tombstone));
    private static string PageId(DocumentSnapshotPage page) => Wire.Id("snapshot-page/1", page.SourceId, page.ConfigRevision,
        page.Watermark, page.RequestCursor ?? "<start>", page.NextCursor ?? "<end>", page.IsFinal.ToString(),
        Wire.Encode(page.Items.Select(ItemId).Order(StringComparer.Ordinal)),
        Wire.Encode(page.Tombstones.OrderBy(x => x.ExternalId, StringComparer.Ordinal)
            .ThenBy(x => x.ContentVersion, StringComparer.Ordinal)
            .ThenBy(x => x.DeletedUtc?.ToString("O", CultureInfo.InvariantCulture), StringComparer.Ordinal)));
}
