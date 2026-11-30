using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Cli;

public static partial class Program
{
    private const string SealedFixtureModel = "vectores-exportacion-ficticia:1";
    private const string SealedFixtureDigest = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
    private const int SealedFixtureDimensions = 3;
    private const string SealedFixtureMarker = "sealed-snapshot-fixture-mode.json";
    private const int SealedPackageMaxBytes = 16 * 1024 * 1024;
    private const int SealedRegistrationMaxBytes = 1024 * 1024;
    private static readonly UTF8Encoding SealedFixtureUtf8 = new(false, true);

    private static object RunSealedSnapshotFixture(string command, Arguments args, Workspace workspace, CancellationToken cancellation)
    {
        switch (command)
        {
            case "documents export pack":
            {
                args.Allow("spec", "output");
                var spec = ReadSealedInput<SealedSnapshotFixtureSpec>(args.Required("spec"));
                var packed = SealedSnapshotFixture.Pack(spec);
                var output = SafeFile(args.Required("output"));
                var bytes = JsonSerializer.SerializeToUtf8Bytes(packed, Wire.Json);
                Wire.Require(bytes.Length <= SealedPackageMaxBytes, "El paquete supera el tamaño permitido.");
                using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(bytes);
                return new { sha256 = Hash(bytes), sealSha256 = packed.SealSha256 };
            }
            case "documents export validate":
            {
                args.Allow("package", "sha256", "registration");
                var (pkg, hash) = ReadPackage(args.Required("package"), args.Required("sha256"));
                var registration = ReadSealedInput<SealedSnapshotFixtureRegistration>(args.Required("registration"), SealedRegistrationMaxBytes);
                var valid = SealedSnapshotFixture.Validate(pkg, registration);
                return new { sha256 = hash, sealSha256 = pkg.SealSha256, proposalId = valid.ProposalId, pages = valid.Checkpoint.Pages };
            }
            case "documents export preview":
            case "documents export import":
                return PreviewOrImport(command, args, workspace, cancellation);
            default: throw new InvalidOperationException("Comando de exportación ficticia desconocido.");
        }
    }

    private static object PreviewOrImport(string command, Arguments args, Workspace workspace, CancellationToken cancellation)
    {
        var importing = command.EndsWith(" import", StringComparison.Ordinal);
        if (importing) args.Allow("package", "sha256", "registration", "library", "state", "confirm");
        else args.Allow("package", "sha256", "registration", "library", "state");
        var state = Paths.Full(args.Required("state"));
        var library = args.Required("library");
        Wire.Require(library.StartsWith("fixture-", StringComparison.Ordinal) && library.Length is >= 9 and <= 64
            && library.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'),
            "La biblioteca debe ser un ID explícito fixture- válido.");
        var packagePath = SafeFile(args.Required("package"));
        var registrationPath = SafeFile(args.Required("registration"));
        Paths.Separate(state, packagePath);
        Paths.Separate(state, registrationPath);
        cancellation.ThrowIfCancellationRequested();
        var (pkg, packageHash) = ReadPackage(packagePath, args.Required("sha256"));
        var registrationBytes = ReadSealedBytes(registrationPath, SealedRegistrationMaxBytes);
        var registration = DecodeSealed<SealedSnapshotFixtureRegistration>(registrationBytes);
        var registrationHash = Hash(registrationBytes);
        var valid = SealedSnapshotFixture.Validate(pkg, registration);
        var source = registration.Source;
        var authorization = registration.Authorization;
        var binding = new FixtureStateBinding("sealed-snapshot-fixture-state/1", library, source.SourceId, registrationHash);
        using var lease = OpenFixtureState(state, workspace, binding, out var current);
        var preview = workspace.PreviewDocumentSnapshotFixture(valid.Checkpoint, source, library, authorization,
            new DocumentVectorSpace(SealedFixtureModel, SealedFixtureDigest, SealedFixtureDimensions));
        var previewHash = Wire.Id("sealed-snapshot-fixture-confirm/1", state, library, registrationHash, packageHash,
            valid.ProposalId, Wire.Encode(preview));
        if (!importing)
            return new { previewSha256 = previewHash, basePublicationId = preview.BasePublicationId,
                targetPublicationId = preview.TargetPublicationId, changes = preview.Changes };

        var confirm = args.Required("confirm");
        Wire.Require(IsHash(confirm) && confirm == previewHash, "La confirmación no coincide con la vista previa vigente.");
        cancellation.ThrowIfCancellationRequested();
        // Record both possible outcomes before handing off to the atomic library commit.
        SaveFixtureState(state, binding with { Published = current, Pending = new(valid.ProposalId, preview.TargetPublicationId) }, overwrite: true);
        using var embeddings = new OllamaDocumentEmbeddings(new("http://127.0.0.1:5139/", SealedFixtureModel,
            SealedFixtureDigest, SealedFixtureDimensions, BatchSize: 16, TimeoutSeconds: 30), new FixtureEmbeddingsHandler());
        return workspace.ImportDocumentSnapshotFixtureAsync(valid.Checkpoint, source, library, authorization, embeddings,
            preview.BasePublicationId, cancellation: cancellation, expectedPreviewAccessSha256: preview.AccessSha256)
            .GetAwaiter().GetResult();
    }

    private sealed record FixturePublication(string ProposalId, string PublicationId);
    private sealed record FixtureStateBinding(string Format, string Library, string SourceId, string RegistrationSha256,
        FixturePublication? Published = null, FixturePublication? Pending = null);

    private static FileStream OpenFixtureState(string state, Workspace workspace, FixtureStateBinding binding, out FixturePublication? current)
    {
        Paths.NoLinks(state);
        Directory.CreateDirectory(state);
        Paths.NoLinks(state);
        var marker = SafeFile(Path.Combine(state, SealedFixtureMarker));
        var lockPath = SafeFile(Path.Combine(state, "sealed-snapshot-fixture.lock"));
        Wire.Require(File.Exists(marker) || Directory.EnumerateFileSystemEntries(state).All(path => path == lockPath),
            "Solo se admite un estado nuevo/vacío para la importación ficticia.");
        var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (!File.Exists(marker))
            {
                Wire.Require(Directory.EnumerateFileSystemEntries(state).All(path => path == lockPath),
                    "Solo se admite un estado nuevo/vacío para la importación ficticia.");
                SaveFixtureState(state, binding, overwrite: false);
            }
            var recorded = ReadSealedInput<FixtureStateBinding>(marker, 4096);
            Wire.Require(recorded with { Published = null, Pending = null } == binding,
                "El marcador no corresponde al registro y biblioteca de ensayo.");
            var snapshot = new WorkspaceStore(state).Read(s =>
            {
                Wire.Require(s.Snapshots.Count == 0 && (s.RegisteredCodeSources?.Count ?? 0) == 0,
                    "El estado contiene snapshots o fuentes registradas fuera de esta importación.");
                Wire.Require(s.DocumentLibraries is null || s.DocumentLibraries.Keys.All(x => x == binding.Library),
                    "El estado contiene otra biblioteca.");
                return s.DocumentLibraries?.GetValueOrDefault(binding.Library);
            });
            current = null;
            if (snapshot is not null)
            {
                var published = snapshot.Published?.Manifest.Id;
                Wire.Require(IsHash(published) && snapshot.Pending is null && snapshot.Maintenance is null,
                    "La biblioteca existente no pertenece al importador aislado.");
                current = new[] { recorded.Pending, recorded.Published }.FirstOrDefault(candidate =>
                    candidate is not null && candidate.PublicationId == published && IsHash(candidate.ProposalId)
                    && workspace.IsDocumentSnapshotFixturePublished(binding.SourceId, binding.Library, candidate.ProposalId, candidate.PublicationId));
                Wire.Require(current is not null, "La biblioteca existente no corresponde a una publicación confirmada de este ensayo.");
            }
            else Wire.Require(recorded.Published is null, "El estado perdió la publicación anterior del ensayo.");
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    private static void SaveFixtureState(string state, FixtureStateBinding binding, bool overwrite)
    {
        var temporary = Path.Combine(state, $".sealed-fixture-{Guid.NewGuid():N}.tmp");
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, binding, Wire.Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, SafeFile(Path.Combine(state, SealedFixtureMarker)), overwrite);
    }

    private static byte[] ReadSealedBytes(string path, int limit)
    {
        using var stream = new FileStream(SafeFile(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        Wire.Require(stream.Length is > 0 && stream.Length <= limit,
            "Archivo ausente, enlazado, vacío o fuera del límite.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        Wire.Require(stream.ReadByte() == -1, "El archivo cambió durante la lectura.");
        return bytes;
    }

    private static T DecodeSealed<T>(byte[] bytes)
    {
        var payload = bytes.AsSpan();
        if (payload.StartsWith("\uFEFF"u8)) payload = payload[3..];
        return Wire.Decode<T>(SealedFixtureUtf8.GetString(payload));
    }

    private static T ReadSealedInput<T>(string path, int limit = SealedPackageMaxBytes) =>
        DecodeSealed<T>(ReadSealedBytes(path, limit));

    private static (SealedSnapshotFixturePackage Package, string Hash) ReadPackage(string path, string expected)
    {
        var bytes = ReadSealedBytes(path, SealedPackageMaxBytes);
        var hash = Hash(bytes);
        Wire.Require(IsHash(expected) && hash == expected, "La huella del paquete no coincide.");
        return (DecodeSealed<SealedSnapshotFixturePackage>(bytes), hash);
    }

    private static string SafeFile(string path)
    {
        var full = Paths.Full(path);
        Paths.NoLinks(Path.GetDirectoryName(full)!);
        if (File.Exists(full)) Wire.Require(!File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint), "No se admiten archivos enlazados.");
        return full;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private sealed class FixtureEmbeddingsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/api/tags")
                return Json(new { models = new[] { new { model = SealedFixtureModel, digest = SealedFixtureDigest, remote_model = (string?)null, remote_host = (string?)null } } });
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/api/embed")
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult());
                var vectors = body.RootElement.GetProperty("input").EnumerateArray().Select(x =>
                {
                    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(x.GetString() ?? ""));
                    return Enumerable.Range(0, SealedFixtureDimensions).Select(i => hash[i] / 255d + .01).ToArray();
                }).ToArray();
                return Json(new { model = SealedFixtureModel, embeddings = vectors });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(object value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(Wire.Encode(value), Encoding.UTF8, "application/json") });
    }
}
