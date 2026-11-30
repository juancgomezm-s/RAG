namespace Rag.Core;

public sealed record SnapshotFixtureChange(string ExternalId, string Label, string Action, string Access);
public sealed record DocumentSnapshotFixturePreview(string? BasePublicationId, string AccessSha256,
    string TargetPublicationId, List<SnapshotFixtureChange> Changes);

public sealed partial class Workspace
{
    public DocumentSnapshotFixturePreview PreviewDocumentSnapshotFixture(DocumentSnapshotCheckpoint checkpoint,
        DocumentSnapshotSourceSpec source, string libraryId, SnapshotFixtureImportAuthorization authorization, DocumentVectorSpace space)
    {
        Wire.Require(ValidLibraryId(libraryId) && space is not null, "Biblioteca o espacio vectorial inválido.");
        ValidateFixtureAuthorization(authorization);
        var proposal = RequireSnapshotFixtureProposal(checkpoint, source);
        var allowedPrincipals = authorization.AuthorizedReadPrincipalReferences.ToHashSet(StringComparer.Ordinal);
        return _store.Read(state =>
        {
            var library = state.DocumentLibraries?.GetValueOrDefault(libraryId);
            Wire.Require(library is null || library.Maintenance is null && Paths.Within(library.Root, SnapshotImportSourceRoot(source.SourceId)),
                "La biblioteca pertenece a otra fuente o tiene mantenimiento de rutas activo.");
            var ingestionBudget = library is null ? null : StoredContentIngestionBudget(IngestionBudgetFor(library));
            var previous = (library?.Published?.Manifest.Documents ?? []).ToDictionary(document => document.ResourceId, StringComparer.Ordinal);
            var revoked = (library?.Revoked ?? []).ToHashSet(StringComparer.Ordinal);
            var observed = new HashSet<string>(StringComparer.Ordinal);
            var documents = new List<LibraryDocument>();
            var changes = new List<SnapshotFixtureChange>();
            foreach (var candidate in proposal.Items.OrderBy(candidate => candidate.Item.ExternalId, StringComparer.Ordinal))
            {
                var item = candidate.Item;
                var resource = LibraryResourceId(libraryId, SnapshotFixtureIdentityPath(item.ExternalId));
                observed.Add(resource);
                if (!SnapshotFixtureReadAllowed(item, allowedPrincipals))
                {
                    changes.Add(new(item.ExternalId, item.DisplayName, "Denegado", "Denegado"));
                    continue;
                }

                var document = SnapshotLibraryDocument(libraryId, item, ingestionBudget);
                documents.Add(document);
                var action = !previous.TryGetValue(resource, out var old) ? "Alta"
                    : old.VersionId == document.VersionId ? "SinCambio" : "Cambio";
                changes.Add(new(item.ExternalId, item.DisplayName, action, revoked.Contains(resource) ? "Revocado" : "Permitido"));
            }
            RequireSnapshotFixtureRevocations(revoked, previous.Keys.ToHashSet(StringComparer.Ordinal), documents);
            foreach (var removed in proposal.Tombstones.OrderBy(item => item.ExternalId, StringComparer.Ordinal))
            {
                observed.Add(LibraryResourceId(libraryId, SnapshotFixtureIdentityPath(removed.ExternalId)));
                changes.Add(new(removed.ExternalId, removed.ExternalId, "Retirada", "Denegado"));
            }
            foreach (var removed in previous.Values.Where(document => !observed.Contains(document.ResourceId))
                .OrderBy(document => document.ResourceId, StringComparer.Ordinal))
                changes.Add(new(removed.ResourceId, Path.GetFileName(removed.Path), "Retirada", "Denegado"));
            return new DocumentSnapshotFixturePreview(library?.Published?.Manifest.Id, SnapshotFixtureAccessSha256(library),
                LibraryManifestId(libraryId, space, documents, ingestionBudget), changes);
        });
    }

    public bool IsDocumentSnapshotFixturePublished(string sourceId, string libraryId, string proposalId, string targetPublicationId)
    {
        Wire.Require(ValidLibraryId(libraryId) && LibraryDigest(proposalId) && LibraryDigest(targetPublicationId),
            "Identificadores de publicación ficticia inválidos.");
        var expectedRoot = Paths.Full(Path.Combine(SnapshotImportSourceRoot(sourceId), proposalId));
        return _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId) is { } library
            && library.Published?.Manifest.Id == targetPublicationId && Paths.Within(library.Root, expectedRoot)
            && Paths.Within(expectedRoot, library.Root));
    }

    private static DocumentSnapshotProposal RequireSnapshotFixtureProposal(DocumentSnapshotCheckpoint checkpoint, DocumentSnapshotSourceSpec source)
    {
        var proposal = DocumentSnapshotCoordinator.Propose(checkpoint, source);
        Wire.Require(proposal.Validation.State == SnapshotValidationState.Valid && proposal.Validation.CompleteEnumeration
            && checkpoint.Complete && !checkpoint.Cancelled && proposal.Items.Count <= LibraryMaximumDocuments
            && proposal.Validation.PayloadBytes <= LibraryMaximumDocuments * (long)LibraryMaximumBytes,
            "Solo se admite un snapshot final válido dentro de los límites de la biblioteca.");
        Wire.Require(proposal.Items.All(item => item.Item.Payload.Length <= LibraryMaximumBytes),
            "Un elemento excede el límite local de 1 MiB.");
        return proposal;
    }

    private static bool SnapshotFixtureReadAllowed(DocumentSnapshotItem item, HashSet<string> allowedPrincipals) =>
        item.Acl.State == SnapshotAclState.Present && item.Acl.Grants.Any(grant =>
            allowedPrincipals.Contains(grant.PrincipalReference) && grant.Permissions.Contains("read", StringComparer.Ordinal));

    private static void RequireSnapshotFixtureRevocations(HashSet<string> revoked, HashSet<string> previous,
        IEnumerable<LibraryDocument> incoming) => Wire.Require(revoked.Count == 0 || incoming.All(document =>
            previous.Contains(document.ResourceId) || revoked.Contains(document.ResourceId)),
            "Hay revocaciones vigentes y recursos de identidad nueva; confirme altas/reconciliación antes de reingestar.");

    private static string SnapshotFixtureAccessSha256(DocumentLibraryState? library) =>
        Wire.Id("snapshot-fixture-access/1", library?.Published?.Manifest.Id ?? "", library?.Root ?? "",
            Wire.Encode((library?.Revoked ?? []).Order(StringComparer.Ordinal)));

    private static string SnapshotFixtureIdentityPath(string externalId)
    {
        var hash = Wire.Hash(externalId);
        return "items/" + hash[..2] + "/" + hash + ".txt";
    }
}
