using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

public sealed record SealedSnapshotFixtureSpec(string FixtureDatasetId, DocumentSnapshotSourceSpec Source,
    List<DocumentSnapshotPage> Pages);

public sealed record SealedSnapshotFixtureRegistration(DocumentSnapshotSourceSpec Source,
    SnapshotFixtureImportAuthorization Authorization);

public sealed record SealedSnapshotFixturePackage(string Format, SealedSnapshotFixtureSpec Export,
    string SealSha256);

public sealed record ValidatedSealedSnapshotFixture(DocumentSnapshotCheckpoint Checkpoint, string ProposalId);

/// <summary>Offline, deterministic sealing and validation for explicitly fictional text fixtures.</summary>
public static class SealedSnapshotFixture
{
    public const string Format = "sealed-snapshot-fixture/1";
    private const int MaxPages = 128;
    private const int MaxResources = 8;
    private const int MaxResourceBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static SealedSnapshotFixturePackage Pack(SealedSnapshotFixtureSpec spec)
    {
        _ = ValidateExport(spec);
        return new(Format, spec, Wire.Hash(Wire.Encode(new { Format, Export = spec })));
    }

    public static ValidatedSealedSnapshotFixture Validate(SealedSnapshotFixturePackage package,
        SealedSnapshotFixtureRegistration registration)
    {
        Wire.Require(package is not null && package.Format == Format && package.Export is not null,
            "Formato o contenido del paquete sellado inválido.");
        Wire.Require(IsDigest(package.SealSha256)
            && package.SealSha256 == Wire.Hash(Wire.Encode(new { Format = package.Format, Export = package.Export })),
            "El sello SHA-256 del paquete no coincide.");
        Wire.Require(registration is not null && registration.Source is not null
            && registration.Authorization is not null, "Falta el registro externo del fixture.");
        Workspace.ValidateFixtureAuthorization(registration.Authorization);
        Wire.Require(Wire.Encode(package.Export.Source) == Wire.Encode(registration.Source),
            "La fuente del paquete no coincide exactamente con el registro externo.");
        Wire.Require(registration.Authorization.FixtureDatasetId == package.Export.FixtureDatasetId,
            "El registro no declara explícitamente el mismo dataset ficticio.");
        return ValidateExport(package.Export);
    }

    private static ValidatedSealedSnapshotFixture ValidateExport(SealedSnapshotFixtureSpec spec)
    {
        Wire.Require(spec is not null && spec.FixtureDatasetId is { Length: >= 8 and <= 128 }
            && spec.FixtureDatasetId.StartsWith("fixture-", StringComparison.Ordinal)
            && spec.Source is not null && spec.Source.SourceId is { } sourceId
            && sourceId.StartsWith("fixture-", StringComparison.Ordinal)
            && spec.Pages is { Count: >= 1 and <= MaxPages } && spec.Pages.All(page => page is not null),
            "Dataset, source o páginas del fixture inválidos.");
        var source = spec.Source;
        Wire.Require(source.Credential is null, "Un fixture sellado no puede contener referencias de credenciales.");
        Wire.Require(source.Kind switch
        {
            SnapshotConnectorKind.ApprovedDatabaseView =>
                (source.ApprovedQueryId is null) != (source.ApprovedViewId is null)
                && (source.Parameters?.Count ?? 0) <= 128,
            SnapshotConnectorKind.TypedThirdParty => source.ApprovedQueryId is null
                && source.ApprovedViewId is null && (source.Parameters?.Count ?? 0) <= 128,
            _ => false
        }, "El fixture solo admite queryId/viewId opacos o conector tipado, sin SQL ni credenciales.");

        var resourceCount = spec.Pages.Sum(p => (p?.Items?.Count ?? 0) + (p?.Tombstones?.Count ?? 0));
        Wire.Require(resourceCount <= MaxResources, "El fixture supera ocho recursos.");
        foreach (var item in spec.Pages.SelectMany(p => p?.Items ?? []))
        {
            Wire.Require(item is not null && item.Payload is { Length: > 0 and <= MaxResourceBytes },
                "Cada recurso de texto debe ocupar como máximo 1 MiB.");
            Wire.Require(item.ContentType is "text/plain" or "text/markdown" or "text/csv",
                "Este formato admite recursos TXT, Markdown y CSV.");
            if (item.ContentType == "text/csv")
            {
                DocumentCsvValidation.RequireValidContent(item.Payload, default);
                continue;
            }
            try
            {
                var text = StrictUtf8.GetString(item.Payload);
                Wire.Require(!text.Contains('\0'), "El recurso UTF-8 contiene caracteres nulos.");
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException("El recurso del fixture no es UTF-8 válido.", ex);
            }
        }

        var checkpoint = DocumentSnapshotCoordinator.Begin(source, spec.Pages[0].Watermark);
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < spec.Pages.Count; i++)
        {
            var page = spec.Pages[i];
            Wire.Require(page.IsFinal == (i == spec.Pages.Count - 1), "La última página debe ser el único final.");
            Wire.Require(page.RequestCursor is null || seenCursors.Add(page.RequestCursor), "La secuencia repite un cursor.");
            checkpoint = DocumentSnapshotCoordinator.Append(checkpoint, source, page);
            Wire.Require(checkpoint.Pages == i + 1, "La secuencia repite una página.");
        }
        var proposal = DocumentSnapshotCoordinator.Propose(checkpoint, source);
        return new(checkpoint, proposal.Id);
    }

    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
