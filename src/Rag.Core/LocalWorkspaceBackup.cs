using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Core;

/// <summary>Bounded, local-only backup of one RAG state directory. It never opens declared external dependencies.</summary>
public static class LocalWorkspaceBackup
{
    // Bloque 6: a library of any admitted size has to fit in its backup. Files are read, hashed and written as streams, so these
    // bounds only stop a damaged or hostile package; what limits a real backup is the free space.
    public const int MaxFiles = 400_000;
    public const long MaxFileBytes = 1L << 40;
    public const long MaxTotalBytes = 1L << 42;
    public const int MaxManifestBytes = 160 * 1024 * 1024;
    public const long MaxPackageBytes = 1L << 42;
    private const int MaxWorkspaceBytes = 512 * 1024 * 1024;
    /// <summary>From this size, compressing harder costs minutes and saves almost nothing: vectors hardly compress.</summary>
    private const long FastCompressionBytes = 32L * 1024 * 1024;
    private const string Format = "rag-local-workspace-backup";
    private const int FormatVersion = 1;
    private const int MaxCentralDirectoryBytes = 512 * 1024 * 1024;
    private const int MaxTreeEntries = 1_200_000;
    private static readonly JsonSerializerOptions ManifestJson = CreateManifestJson();
    private static readonly string[] ExternalDependencies =
    [
        "authorized-source-roots-and-corpora-outside-state",
        "model-weights-and-runtime-configuration-outside-state",
        "provider-credentials-and-secrets"
    ];
    private static readonly string[] Limitations =
    [
        "El ZIP no está cifrado; puede incluir citas, fragmentos, auditoría, metadatos o secretos que ya están dentro del estado local.",
        "Las huellas dan integridad interna, no autenticidad del emisor.",
        "La comprobación antes/durante/después no es un snapshot transaccional y no descarta ABA o escritores que no respeten los locks.",
        "No se incluyen ni se descubren exhaustivamente las dependencias externas.",
        "La restauración solo se publica en la ruta original registrada cuando sigue ausente; nunca sobrescribe."
    ];

    private sealed record ManifestFile(string RelativePath, long Bytes, string Sha256, DateTimeOffset LastWriteUtc);
    private sealed record Manifest(string Format, int FormatVersion, string StateDirectory,
        DateTimeOffset CreatedUtc, bool OfflineConfirmedAtCreate, int FileCount, long TotalBytes,
        List<ManifestFile> Files, List<string> LockFiles, List<string> ExternalDependencies,
        List<string> Limitations);
    private sealed record Snapshot(List<ManifestFile> Files, List<string> LockFiles, long TotalBytes);
    private sealed record CentralItem(string Name, long CompressedBytes, long ExpandedBytes, long LocalOffset,
        ushort Flags, ushort Method, uint Crc, uint ExternalAttributes);

    public static LocalWorkspaceBackupInspection Inspect(string stateDirectory,
        CancellationToken cancellationToken = default)
    {
        var state = SafeFullPath(stateDirectory, "StatePathInvalid");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureLocalPath(state, "StatePathInvalid");
            RequireNotReparse(state, "StatePathInvalid", null, allowMissing: true);
            if (!Directory.Exists(state)) throw Fail("StateNotFound", "No se encontró el directorio de estado.");
            using var locks = AcquireKnownLocks(state, cancellationToken);
            var snapshot = BuildSnapshot(state, cancellationToken);
            EnsureSameLocks(locks, snapshot);
            return new(true, state, snapshot.Files.Count, snapshot.TotalBytes,
                snapshot.Files.Select(PublicFile).ToArray(), snapshot.LockFiles.ToArray(), [],
                ExternalDependencies.ToArray(), Limitations.ToArray());
        }
        catch (OperationCanceledException) { throw; }
        catch (LocalWorkspaceBackupException ex)
        {
            return new(false, state, 0, 0, [], [], [new(ex.Code, ex.RelativePath)],
                ExternalDependencies.ToArray(), Limitations.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or OverflowException)
        {
            return new(false, state, 0, 0, [], [], [new("StatePathInvalid", null)],
                ExternalDependencies.ToArray(), Limitations.ToArray());
        }
    }

    public static LocalWorkspaceBackupCreateResult Create(string stateDirectory, string packagePath,
        bool offlineConfirmed, CancellationToken cancellationToken = default)
        => CreateCore(stateDirectory,packagePath,offlineConfirmed,null,new HashSet<string>(),cancellationToken);

    // Portable export reviews the inventory before copying. Exclusions are explicit credential stores;
    // an added/changed file cannot enter between review and the locked copy.
    internal static LocalWorkspaceBackupCreateResult CreatePinned(string stateDirectory,string packagePath,
        IReadOnlyList<LocalWorkspaceBackupFile> expected,IReadOnlySet<string> excluded,CancellationToken token)
        => CreateCore(stateDirectory,packagePath,true,expected,excluded,token);

    private static LocalWorkspaceBackupCreateResult CreateCore(string stateDirectory,string packagePath,
        bool offlineConfirmed,IReadOnlyList<LocalWorkspaceBackupFile>? expected,IReadOnlySet<string> excluded,CancellationToken cancellationToken)
    {
        if (!offlineConfirmed) throw Fail("OfflineConfirmationRequired", "Declare que el estado está fuera de uso antes de crear el respaldo.");
        var state = SafeFullPath(stateDirectory, "StatePathInvalid");
        EnsureLocalPath(state, "StatePathInvalid");
        var package = SafeFullPath(packagePath, "PackagePathInvalid");
        EnsureLocalPath(package, "PackagePathInvalid");
        EnsureOutside(package, state, "PackagePathInvalid");
        var parent = Path.GetDirectoryName(package);
        if (parent is null || !Directory.Exists(parent)) throw Fail("PackagePathInvalid", "La carpeta del paquete debe existir.");
        RequireSafeAncestors(parent, "PackagePathInvalid");
        if (File.Exists(package) || Directory.Exists(package)) throw Fail("PackageExists", "El destino del paquete ya existe.", artifactPath: package);
        RequireNotReparse(package, "PackageExists", null, allowMissing: true);
        if (!Directory.Exists(state)) throw Fail("StateNotFound", "No se encontró el directorio de estado.");
        RequireSafeAncestors(state, "StatePathInvalid");
        var temp = package + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var locks = AcquireKnownLocks(state, cancellationToken);
            var fullBefore = BuildSnapshot(state, cancellationToken);
            EnsureSameLocks(locks, fullBefore);
            var included=fullBefore.Files.Where(f=>!excluded.Contains(f.RelativePath)).ToList();
            if(expected is not null&&!included.Select(PublicFile).SequenceEqual(expected))
                throw Fail("StateChanged","El inventario revisado cambió antes de la copia.");
            var before=fullBefore with{Files=included,TotalBytes=included.Sum(f=>f.Bytes)};
            var created = DateTimeOffset.UtcNow;
            var manifest = ToManifest(state, before, created, offlineConfirmed);
            var manifestBytes = Encoding.UTF8.GetBytes(Wire.Encode(manifest));
            if (manifestBytes.Length > MaxManifestBytes) throw Fail("ManifestLimit", "El manifiesto excede el tamaño permitido.");
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
                {
                    var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                    using (var output = manifestEntry.Open()) output.Write(manifestBytes);
                    foreach (var (item, content) in ReadAhead(state, before.Files, cancellationToken))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = zip.CreateEntry("files/" + item.RelativePath, item.Bytes >= FastCompressionBytes ? CompressionLevel.Fastest : CompressionLevel.Optimal);
                        using Stream input = content is null ? OpenRegularRead(state, item.RelativePath) : new MemoryStream(content, writable: false);
                        using var output = entry.Open();
                        var observed = CopyAndHash(input, output, item.Bytes, cancellationToken);
                        if (observed.Bytes != item.Bytes || !FixedEquals(observed.Sha256, item.Sha256))
                            throw Fail("StateChanged", "El estado cambió durante la copia.", item.RelativePath);
                        var info = new FileInfo(CombineRelative(state, item.RelativePath));
                        if (info.LastWriteTimeUtc != item.LastWriteUtc.UtcDateTime)
                            throw Fail("StateChanged", "La fecha del archivo cambió durante la copia.", item.RelativePath);
                    }
                }
                file.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var after = BuildSnapshot(state, cancellationToken);
            EnsureSameLocks(locks, after);
            if (!SnapshotsEqual(fullBefore, after)) throw Fail("StateChanged", "El inventario cambió durante la copia.");
            var verified = VerifyPackage(temp, cancellationToken);
            if (!verified.Result.Valid) throw Fail("PackageInvalid", "El paquete creado no superó su verificación interna.", artifactPath: temp);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(package) || Directory.Exists(package)) throw Fail("PackageExists", "El destino del paquete apareció durante la operación.", artifactPath: package);
            RequireNotReparse(package, "PackageExists", null, allowMissing: true);
            RequireSafeAncestors(parent, "PackagePathInvalid");
            File.Move(temp, package, overwrite: false);
            return new(package, verified.Result.PackageSha256!, verified.ManifestSha256!, state, created,
                before.Files.Count, before.TotalBytes, before.LockFiles.Count, offlineConfirmed,
                ExternalDependencies.ToArray(), Limitations.ToArray());
        }
        catch (OperationCanceledException) { throw; }
    }

    public static LocalWorkspaceBackupVerifyResult Verify(string packagePath,
        CancellationToken cancellationToken = default) => Verify(packagePath, MaxTotalBytes, cancellationToken);

    /// <summary>Rejects a package whose content is larger than <paramref name="maximumContent"/> before expanding it.</summary>
    public static LocalWorkspaceBackupVerifyResult Verify(string packagePath, long maximumContent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? path = null;
        try
        {
            path = SafeFullPath(packagePath, "PackagePathInvalid");
            EnsureLocalPath(path, "PackagePathInvalid");
            RequireSafeFile(path, "PackagePathInvalid");
            return VerifyPackage(path, cancellationToken, maximumContent).Result;
        }
        catch (OperationCanceledException) { throw; }
        catch (LocalWorkspaceBackupException ex)
        {
            return InvalidVerify([new(ex.Code, ex.RelativePath)], null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or OverflowException)
        {
            return InvalidVerify([new("PackageInvalid", null)], null);
        }
    }

    public static LocalWorkspaceBackupRestoreResult Restore(string packagePath, string targetDirectory,
        bool offlineConfirmed, CancellationToken cancellationToken = default) =>
        RestoreCore(packagePath, targetDirectory, offlineConfirmed, verification: false, cancellationToken);

    /// <summary>
    /// F6-H1 (EVA-008): restaura en un destino controlado distinto del original para contrastarlo antes de aceptar. Nunca
    /// publica en la ruta original ni dentro de ella, así que el servicio y su punto de retorno se conservan.
    /// </summary>
    public static LocalWorkspaceBackupRestoreResult RestoreForVerification(string packagePath, string verificationDirectory,
        CancellationToken cancellationToken = default) =>
        RestoreCore(packagePath, verificationDirectory, offlineConfirmed: true, verification: true, cancellationToken);

    private static LocalWorkspaceBackupRestoreResult RestoreCore(string packagePath, string targetDirectory,
        bool offlineConfirmed, bool verification, CancellationToken cancellationToken)
    {
        if (!offlineConfirmed) throw Fail("OfflineConfirmationRequired", "Declare que no hay escritores activos antes de restaurar.");
        var package = SafeFullPath(packagePath, "PackagePathInvalid");
        var verified = Verify(package, cancellationToken);
        if (!verified.Valid || verified.StateDirectory is null || verified.CreatedUtc is null)
            throw Fail("PackageInvalid", "El paquete no es válido para restauración.", artifactPath: package);
        var target = SafeFullPath(targetDirectory, "RestoreTargetMismatch");
        var original = SafeFullPath(verified.StateDirectory, "ManifestInvalid");
        if (verification)
        {
            EnsureLocalPath(target, "RestoreTargetMismatch");
            if (PathComparer.Equals(target, original)) throw Fail("RestoreTargetMismatch", "La verificación nunca restaura sobre la ruta original.");
            EnsureOutside(target, original, "RestoreTargetMismatch");
            EnsureOutside(original, target, "RestoreTargetMismatch");
        }
        else if (!PathComparer.Equals(target, original))
            throw Fail("RestoreTargetMismatch", "La restauración solo se permite en la ruta original registrada.");
        if (File.Exists(target) || Directory.Exists(target)) throw Fail("RestoreTargetExists", "El destino ya existe; no se sobrescribe.", artifactPath: target);
        RequireNotReparse(target, "RestoreTargetExists", null, allowMissing: true);
        var parent = Path.GetDirectoryName(target);
        if (parent is null || !Directory.Exists(parent)) throw Fail("RestoreParentMissing", "La carpeta padre del destino debe existir.");
        RequireSafeAncestors(parent, "RestoreParentMissing");
        var stage = Path.Combine(parent, ".rag-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var packageCheck = VerifyPackage(package, cancellationToken);
            if (!packageCheck.Result.Valid || !FixedEquals(packageCheck.Result.PackageSha256!, verified.PackageSha256!))
                throw Fail("PackageInvalid", "El paquete cambió después de su verificación inicial.", artifactPath: package);
            if (File.Exists(target) || Directory.Exists(target)) throw Fail("RestoreTargetExists", "El destino apareció durante la operación.", artifactPath: target);
            RequireNotReparse(target, "RestoreTargetExists", null, allowMissing: true);
            RequireNotReparse(stage, "RestoreTargetExists", null, allowMissing: true);
            if (File.Exists(stage) || Directory.Exists(stage)) throw Fail("RestoreTargetExists", "El staging exclusivo ya existe.", artifactPath: stage);
            Directory.CreateDirectory(stage);
            if (Directory.EnumerateFileSystemEntries(stage).Any())
                throw Fail("RestoreTargetExists", "El staging exclusivo no está vacío.", artifactPath: stage);
            RequireSafeDirectory(stage, "ReparsePoint");
            var manifest = packageCheck.Manifest!;
            using (var packageStream = OpenPackage(package))
            using (var zip = new ZipArchive(packageStream, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8))
            {
                var entries = zip.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
                foreach (var item in manifest.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relative = item.RelativePath;
                    var outputPath = CombineRelative(stage, relative);
                    EnsureStageParents(stage, relative);
                    var entry = entries["files/" + relative];
                    using var input = entry.Open();
                    (long Bytes, string Sha256) observed;
                    using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
                    {
                        observed = CopyAndHash(input, output, item.Bytes, cancellationToken);
                        output.Flush(flushToDisk: true);
                    }
                    if (observed.Bytes != item.Bytes || !FixedEquals(observed.Sha256, item.Sha256))
                        throw Fail("HashMismatch", "Un archivo extraído no coincide con el manifiesto.", relative, outputPath);
                    File.SetLastWriteTimeUtc(outputPath, item.LastWriteUtc.UtcDateTime);
                    if (File.GetLastWriteTimeUtc(outputPath) != item.LastWriteUtc.UtcDateTime)
                        throw Fail("StateChanged", "No se pudo preservar la fecha de modificación del archivo.", relative, outputPath);
                }
            }
            foreach (var lockPath in manifest.LockFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var outputPath = CombineRelative(stage, lockPath);
                EnsureStageParents(stage, lockPath);
                using var placeholder = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough);
                placeholder.Flush(flushToDisk: true);
            }
            var staged = BuildSnapshot(stage, cancellationToken);
            if (staged.Files.Count != manifest.Files.Count || staged.TotalBytes != manifest.TotalBytes
                || !manifest.Files.SequenceEqual(staged.Files))
                throw Fail("HashMismatch", "El staging restaurado no coincide con el manifiesto.", artifactPath: stage);
            var finalCheck = VerifyPackage(package, cancellationToken);
            if (!finalCheck.Result.Valid || !FixedEquals(finalCheck.Result.PackageSha256!, verified.PackageSha256!))
                throw Fail("PackageInvalid", "El paquete cambió durante la restauración.", artifactPath: package);
            cancellationToken.ThrowIfCancellationRequested();
            RequireSafeAncestors(parent, "RestoreParentMissing");
            if (File.Exists(target) || Directory.Exists(target)) throw Fail("RestoreTargetExists", "El destino apareció durante la operación.", artifactPath: target);
            RequireNotReparse(target, "RestoreTargetExists", null, allowMissing: true);
            Directory.Move(stage, target);
            return new(target, verified.PackageSha256!, verified.ManifestSha256!, verified.CreatedUtc.Value,
                manifest.Files.Count, manifest.TotalBytes, manifest.LockFiles.Count, offlineConfirmed, Limitations.ToArray());
        }
        catch (OperationCanceledException) { throw; }
    }

    private static (LocalWorkspaceBackupVerifyResult Result, Manifest? Manifest, string? ManifestSha256)
        VerifyPackage(string path, CancellationToken cancellationToken, long maximumContent = MaxTotalBytes)
    {
        RequireSafeFile(path, "PackagePathInvalid");
        var packageInfo = new FileInfo(path);
        if (packageInfo.Length is < 22 or > MaxPackageBytes) return (InvalidVerify([new("PackageInvalid", null)], null), null, null);
        var packageHash = HashFile(path, MaxPackageBytes, cancellationToken).Sha256;
        try
        {
            var central = ReadCentralDirectory(path, cancellationToken);
            using var stream = OpenPackage(path);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8);
            if (zip.Entries.Count != central.Count || zip.Entries.Count is < 1 or > MaxFiles + 1)
                throw Fail("ArchiveEntryUnexpected", "El número de entradas ZIP no coincide con el límite.");
            var entryByName = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            for (var i = 0; i < central.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var meta = central[i];
                var entry = zip.Entries[i];
                if (!StringComparer.Ordinal.Equals(meta.Name, entry.FullName) || !entryByName.TryAdd(entry.FullName, entry))
                    throw Fail("DuplicatePath", "El directorio central contiene nombres duplicados o inconsistentes.");
                if ((meta.Flags & 0x0001) != 0 || (meta.Flags & 0x0040) != 0 || meta.Method is not (0 or 8))
                    throw Fail("UnsupportedEntry", "La entrada ZIP está cifrada o usa un método no admitido.", entry.FullName);
                if (entry.Length != meta.ExpandedBytes || entry.CompressedLength != meta.CompressedBytes)
                    throw Fail("PackageInvalid", "Los tamaños ZIP son inconsistentes.", entry.FullName);
                if ((meta.ExternalAttributes & (uint)FileAttributes.ReparsePoint) != 0 || IsUnsafeUnixType(meta.ExternalAttributes))
                    throw Fail("ReparsePoint", "El ZIP contiene un link o tipo de archivo especial.", entry.FullName);
                if (entry.FullName.EndsWith('/') || (meta.ExternalAttributes & (uint)FileAttributes.Directory) != 0)
                    throw Fail("UnsupportedEntry", "No se permiten entradas de directorio en el paquete.", entry.FullName);
                if (entry.FullName != "manifest.json" && !entry.FullName.StartsWith("files/", StringComparison.Ordinal))
                    throw Fail("ArchiveEntryUnexpected", "El ZIP contiene una entrada inesperada.", entry.FullName);
                if (entry.FullName.StartsWith("files/", StringComparison.Ordinal) && !SafeRelative(entry.FullName[6..]))
                    throw Fail("UnsafePath", "El ZIP contiene una ruta insegura.", entry.FullName);
            }
            if (!entryByName.TryGetValue("manifest.json", out var manifestEntry) || manifestEntry.Length > MaxManifestBytes)
                throw Fail("ManifestLimit", "Falta manifest.json o excede el límite.");
            byte[] manifestBytes;
            using (var input = manifestEntry.Open()) manifestBytes = ReadBounded(input, MaxManifestBytes, cancellationToken);
            var manifestSha = Sha(manifestBytes);
            RejectDuplicateJsonProperties(manifestBytes);
            var manifest = JsonSerializer.Deserialize<Manifest>(manifestBytes, ManifestJson)
                ?? throw Fail("ManifestInvalid", "El manifiesto está vacío.");
            ValidateManifest(manifest);
            if (manifest.TotalBytes > maximumContent) throw Fail("TotalSizeLimit", "El contenido del paquete supera el máximo de esta verificación.");
            if (manifest.Files.Count + 1 != entryByName.Count)
                throw Fail("ArchiveEntryUnexpected", "El número de archivos ZIP no coincide con el manifiesto.");
            var expectedNames = manifest.Files.Select(f => "files/" + f.RelativePath).ToHashSet(StringComparer.Ordinal);
            foreach (var name in entryByName.Keys.Where(x => x != "manifest.json"))
                if (!expectedNames.Contains(name)) throw Fail("ArchiveEntryUnexpected", "El ZIP contiene una ruta ausente del manifiesto.", name);
            ValidatePathCollisions(manifest.Files.Select(x => x.RelativePath));
            foreach (var item in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entryByName.TryGetValue("files/" + item.RelativePath, out var entry))
                    throw Fail("ArchiveEntryUnexpected", "Falta un archivo declarado en el manifiesto.", item.RelativePath);
                using var input = entry.Open();
                var observed = HashStream(input, item.Bytes, cancellationToken);
                if (observed.Bytes != item.Bytes || !FixedEquals(observed.Sha256, item.Sha256))
                    throw Fail("HashMismatch", "La huella del archivo no coincide con el manifiesto.", item.RelativePath);
            }
            ValidateWorkspaceFromArchive(manifest, entryByName, cancellationToken);
            var finalPackageHash = HashFile(path, MaxPackageBytes, cancellationToken).Sha256;
            if (!FixedEquals(packageHash, finalPackageHash))
                throw Fail("PackageInvalid", "El paquete cambió durante su verificación.");
            var result = new LocalWorkspaceBackupVerifyResult(true, packageHash, manifestSha, manifest.StateDirectory,
                manifest.CreatedUtc, manifest.FileCount, manifest.TotalBytes, manifest.LockFiles.Count,
                manifest.OfflineConfirmedAtCreate, manifest.Files.Select(PublicFile).ToArray(),
                manifest.LockFiles.ToArray(), [], manifest.ExternalDependencies.ToArray(), manifest.Limitations.ToArray());
            return (result, manifest, manifestSha);
        }
        catch (OperationCanceledException) { throw; }
        catch (LocalWorkspaceBackupException ex)
        {
            return (InvalidVerify([new(ex.Code, ex.RelativePath)], packageHash), null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or NotSupportedException or OverflowException or InvalidOperationException)
        {
            return (InvalidVerify([new("PackageInvalid", null)], packageHash), null, null);
        }
    }

    private static void ValidateManifest(Manifest manifest)
    {
        if (manifest.Format != Format || manifest.FormatVersion != FormatVersion || manifest.Files is null
            || manifest.LockFiles is null || manifest.ExternalDependencies is null || manifest.Limitations is null)
            throw Fail("ManifestInvalid", "El formato del manifiesto no es compatible.");
        var state = SafeFullPath(manifest.StateDirectory, "ManifestInvalid");
        EnsureLocalPath(state, "ManifestInvalid");
        if (!PathComparer.Equals(state, manifest.StateDirectory.Replace('/', Path.DirectorySeparatorChar)))
            throw Fail("ManifestInvalid", "La ruta registrada no está normalizada.");
        if (manifest.CreatedUtc == default || !manifest.OfflineConfirmedAtCreate || manifest.FileCount != manifest.Files.Count
            || manifest.FileCount is < 0 or > MaxFiles || manifest.TotalBytes is < 0 or > MaxTotalBytes)
            throw Fail("ManifestInvalid", "Los conteos o la declaración offline del manifiesto no son válidos.");
        long total = 0;
        string? previous = null;
        foreach (var item in manifest.Files)
        {
            if (item is null || !SafeRelative(item.RelativePath))
                throw Fail("ManifestInvalid", "El manifiesto contiene una ruta de archivo inválida.", item?.RelativePath);
            ValidateNoUnresolvedArtifact(item.RelativePath);
            if (item.Bytes < 0 || item.Bytes > MaxFileBytes
                || !IsSha256(item.Sha256) || item.LastWriteUtc == default)
                throw Fail("ManifestInvalid", "El manifiesto contiene un archivo inválido.", item?.RelativePath);
            if (previous is not null && StringComparer.Ordinal.Compare(previous, item.RelativePath) >= 0)
                throw Fail("ManifestInvalid", "La lista de archivos debe estar ordenada y sin duplicados.", item.RelativePath);
            previous = item.RelativePath;
            total = checked(total + item.Bytes);
        }
        if (total != manifest.TotalBytes) throw Fail("ManifestInvalid", "El total de bytes no coincide con la lista.");
        if (manifest.LockFiles.Count > MaxFiles || manifest.LockFiles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.LockFiles.Count)
            throw Fail("ManifestInvalid", "La lista de locks es duplicada o demasiado grande.");
        foreach (var lockPath in manifest.LockFiles)
            if (string.IsNullOrWhiteSpace(lockPath) || !SafeRelative(lockPath) || !IsKnownLockPath(lockPath))
                throw Fail("ManifestInvalid", "El manifiesto declara un lock desconocido.", lockPath);
        if (!manifest.ExternalDependencies.SequenceEqual(ExternalDependencies, StringComparer.Ordinal)
            || !manifest.Limitations.SequenceEqual(Limitations, StringComparer.Ordinal))
            throw Fail("ManifestInvalid", "El manifiesto modifica las advertencias de dependencia o límites.");
        ValidateRequiredLockCoverage(manifest);
        ValidatePathCollisions(manifest.Files.Select(x => x.RelativePath).Concat(manifest.LockFiles));
        if (manifest.Files.Any(x => x.RelativePath.Equals(".workspace.initialized", StringComparison.OrdinalIgnoreCase))
            && !manifest.Files.Any(x => x.RelativePath.Equals("workspace.json", StringComparison.OrdinalIgnoreCase)))
            throw Fail("WorkspaceStateInvalid", "El manifiesto conserva marcador de estado inicializado pero falta workspace.json.", "workspace.json");
    }

    private static Snapshot BuildSnapshot(string root, CancellationToken cancellationToken)
    {
        RequireSafeAncestors(root, "StatePathInvalid");
        RequireSafeDirectory(root, "StatePathInvalid");
        var entries = new List<string>();
        Walk(root, "", entries, cancellationToken);
        var lockPaths = entries.Where(IsKnownLockPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AddRequiredLockPlaceholders(root, entries, lockPaths);
        foreach (var lockPath in lockPaths)
        {
            var absolute = CombineRelative(root, lockPath);
            if (File.Exists(absolute))
            {
                RequireRegularFile(absolute, lockPath);
                if (new FileInfo(absolute).Length != 0) throw Fail("UnsupportedEntry", "El archivo de lock no está vacío; se conserva y se bloquea el respaldo.", lockPath);
            }
        }
        var included = entries.Where(x => !lockPaths.Contains(x)).Order(StringComparer.Ordinal).ToArray();
        if (included.Length > MaxFiles) throw Fail("FileCountLimit", "El estado supera el número de archivos permitido.", included[MaxFiles]);
        var files = InspectFiles(root, included, cancellationToken);
        long total = 0;
        foreach (var file in files)
            if ((total = checked(total + file.Bytes)) > MaxTotalBytes) throw Fail("TotalSizeLimit", "El estado supera el total de bytes permitido.", file.RelativePath);
        if (entries.Contains(".workspace.initialized", StringComparer.OrdinalIgnoreCase)
            && !entries.Contains("workspace.json", StringComparer.OrdinalIgnoreCase))
            throw Fail("WorkspaceStateInvalid", "Falta workspace.json en un estado previamente inicializado.");
        ValidateWorkspaceIfPresent(root, cancellationToken);
        ValidatePathCollisions(files.Select(x => x.RelativePath).Concat(lockPaths));
        return new(files, lockPaths.OrderBy(x => x, StringComparer.Ordinal).ToList(), total);
    }

    private const int ReadAheadBytes = 1024 * 1024, ReadAheadFiles = 64;

    private static List<ManifestFile> InspectFiles(string root, string[] paths, CancellationToken cancellationToken)
    {
        var files = new ManifestFile[paths.Length];
        // The files of one index generation share an admission that refuses instead of waiting: one at a time.
        var shared = Enumerable.Range(0, paths.Length).Where(i => LibraryGenerationAdmission.IsManagedFile(Path.Combine(root, paths[i]))).ToHashSet();
        foreach (var i in shared) Inspect(i);
        FileReaders.InParallel(paths.Length, cancellationToken, i => { if (!shared.Contains(i)) Inspect(i); });
        return [.. files];

        void Inspect(int i)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = paths[i];
            ValidateNoUnresolvedArtifact(relative);
            var absolute = CombineRelative(root, relative);
            RequireRegularFile(absolute, relative);
            var info = new FileInfo(absolute);
            if (info.Length > MaxFileBytes) throw Fail("FileSizeLimit", "Un archivo supera el límite por archivo.", relative);
            var hashed = HashFile(absolute, MaxFileBytes, cancellationToken);
            var after = new FileInfo(absolute);
            if (hashed.Bytes != info.Length || after.Length != info.Length || after.LastWriteTimeUtc != info.LastWriteTimeUtc)
                throw Fail("StateChanged", "Un archivo cambió durante el inventario.", relative);
            files[i] = new(relative, hashed.Bytes, hashed.Sha256, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
        }
    }

    /// <summary>The files in their order, with the content of the small ones already read.</summary>
    private static IEnumerable<(ManifestFile File, byte[]? Content)> ReadAhead(string root, List<ManifestFile> files, CancellationToken cancellationToken)
    {
        foreach (var chunk in files.Chunk(ReadAheadFiles))
        {
            var contents = new byte[]?[chunk.Length];
            FileReaders.InParallel(chunk.Length, cancellationToken, i =>
            {
                if (chunk[i].Bytes > ReadAheadBytes || LibraryGenerationAdmission.IsManagedFile(Path.Combine(root, chunk[i].RelativePath))) return;
                using var input = OpenRegularRead(root, chunk[i].RelativePath);
                contents[i] = ReadBounded(input, ReadAheadBytes + 1, cancellationToken, "StateChanged");
            });
            for (var i = 0; i < chunk.Length; i++) yield return (chunk[i], contents[i]);
        }
    }

    private static void Walk(string root, string relativeDirectory, List<string> files, CancellationToken cancellationToken)
    {
        var visited = 0;
        WalkTree(root, relativeDirectory, files, cancellationToken, ref visited);
    }

    private static void WalkTree(string root, string relativeDirectory, List<string> files, CancellationToken cancellationToken, ref int visited)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = relativeDirectory.Length == 0 ? root : CombineRelative(root, relativeDirectory);
        RequireSafeDirectory(directory, "ReparsePoint", relativeDirectory);
        foreach (var child in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++visited > MaxTreeEntries) throw Fail("FileCountLimit", "El estado supera el límite total de entradas y directorios inspeccionables.");
            var name = Path.GetFileName(child);
            var relative = relativeDirectory.Length == 0 ? name : relativeDirectory + "/" + name;
            if (!SafeRelative(relative)) throw Fail("UnsafePath", "El estado contiene un nombre de archivo no portable.", relative);
            ValidateNoUnresolvedArtifact(relative);
            var attributes = ReadAttributes(child, relative);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw Fail("ReparsePoint", "No se siguen links ni puntos de reanálisis.", relative);
            // Copies of vectors that the index already holds: they are built again when they are missing.
            if (LibraryVectorBlocks.IsFolder(relative)) continue;
            if ((attributes & FileAttributes.Directory) != 0) WalkTree(root, relative, files, cancellationToken, ref visited);
            else
            {
                if (files.Count >= MaxFiles + 256) throw Fail("FileCountLimit", "El estado excede el límite de entradas inspeccionables.", relative);
                files.Add(relative);
            }
        }
    }

    private static void ValidateNoUnresolvedArtifact(string relative)
    {
        var name = Path.GetFileName(relative);
        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".pending", StringComparison.OrdinalIgnoreCase)
            || name.Equals(WorkspaceCatalog.FileName + "-journal", StringComparison.OrdinalIgnoreCase)
            || relative.Split('/').Any(x => x.EndsWith(".staging", StringComparison.OrdinalIgnoreCase)))
            throw Fail("UnresolvedTemporary", "Un temporal o marcador pendiente impide un respaldo coherente.", relative);
        if (relative.StartsWith("remote-read-audit-archives/", StringComparison.OrdinalIgnoreCase)
            && (name.Equals("transaction.json", StringComparison.OrdinalIgnoreCase)
                || name.Equals("transaction.pending", StringComparison.OrdinalIgnoreCase)
                || name.Equals("index.pending", StringComparison.OrdinalIgnoreCase)))
            throw Fail("UnresolvedTemporary", "Una transacción de archivo F5 no está resuelta.", relative);
    }

    private static void ValidateWorkspaceIfPresent(string root, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(root, "workspace.json");
        if (!File.Exists(path)) return;
        try
        {
            using var input = OpenRegularRead(root, "workspace.json");
            var bytes = ReadBounded(input, MaxWorkspaceBytes, cancellationToken, "WorkspaceStateInvalid");
            // The pointer and its catalog rows are one state: a copy with only one of them is not a backup.
            WorkspaceCatalog.Verify(root, ValidateWorkspaceBytes(bytes));
        }
        catch (LocalWorkspaceBackupException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new LocalWorkspaceBackupException("WorkspaceStateInvalid", "workspace.json no superó la validación sin mutaciones.", "workspace.json", innerException: ex);
        }
    }

    private sealed record WorkspaceEnvelope(int FormatVersion, string Sha256, string Payload);

    private static void ValidateWorkspaceFromArchive(Manifest manifest, IReadOnlyDictionary<string, ZipArchiveEntry> entries,
        CancellationToken cancellationToken)
    {
        var item = manifest.Files.FirstOrDefault(x => x.RelativePath.Equals("workspace.json", StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            if (manifest.Files.Any(x => x.RelativePath.Equals(".workspace.initialized", StringComparison.OrdinalIgnoreCase)))
                throw Fail("WorkspaceStateInvalid", "El paquete declara estado inicializado sin workspace.json.", "workspace.json");
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var input = entries.First(x => x.Key.Equals("files/" + item.RelativePath, StringComparison.OrdinalIgnoreCase)).Value.Open();
        var bytes = ReadBounded(input, MaxWorkspaceBytes, cancellationToken, "WorkspaceStateInvalid");
        var state = ValidateWorkspaceBytes(bytes);
        if (state.DocumentCatalog is { Count: > 0 } && !manifest.Files.Any(x => x.RelativePath.Equals(WorkspaceCatalog.FileName, StringComparison.OrdinalIgnoreCase)))
            throw Fail("WorkspaceStateInvalid", "El paquete no incluye el catálogo documental que nombra workspace.json.", WorkspaceCatalog.FileName);
    }

    private static WorkspaceState ValidateWorkspaceBytes(byte[] bytes)
    {
        try
        {
            var envelope = Wire.Decode<WorkspaceEnvelope>(Encoding.UTF8.GetString(bytes));
            if (envelope.FormatVersion != 1 || !FixedEquals(Wire.Hash(envelope.Payload), envelope.Sha256))
                throw Fail("WorkspaceStateInvalid", "La envoltura/checksum de workspace.json no es válida.", "workspace.json");
            var state = Wire.Decode<WorkspaceState>(envelope.Payload);
            WorkspaceStore.Validate(state);
            return state;
        }
        catch (LocalWorkspaceBackupException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        { throw new LocalWorkspaceBackupException("WorkspaceStateInvalid", "workspace.json no superó la validación.", "workspace.json", innerException: ex); }
    }

    private static void AddRequiredLockPlaceholders(string root, List<string> entries, HashSet<string> locks)
    {
        bool ExistsDirectory(string rel) => entries.Any(x => x.StartsWith(rel.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase));
        bool ExistsFile(string rel) => entries.Contains(rel, StringComparer.OrdinalIgnoreCase);
        if (ExistsFile("workspace.json")) locks.Add(".workspace.lock");
        if (ExistsDirectory("document-library")) { locks.Add("document-library/sync.lock"); locks.Add("document-library/access.lock"); }
        if (ExistsDirectory("document-library/state") && ExistsFile("document-library/state/workspace.json"))
            locks.Add("document-library/state/.workspace.lock");
        if (ExistsFile("remote-read-audit.json")) locks.Add("remote-read-audit.json.lock");
        if (ExistsFile("editorial-publications.json")) locks.Add("editorial-publications.json.lock");
        if (ExistsFile("remote-database-profiles.json")) locks.Add("remote-database-profiles.json.lock");
        if (ExistsFile("remote-catalog-publication-state.json")) locks.Add("remote-catalog-publication-state.json.lock");
        if (ExistsDirectory("code-upload-store")) locks.Add("code-upload-store/.catalog.lock");
    }

    private static void ValidateRequiredLockCoverage(Manifest manifest)
    {
        var files = manifest.Files.Select(x => x.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var locks = manifest.LockFiles.ToHashSet(StringComparer.Ordinal);
        void Require(string path)
        {
            if (!locks.Contains(path)) throw Fail("ManifestInvalid", "Falta un placeholder de lock requerido para el estado restaurable.", path);
        }
        if (files.Contains("workspace.json")) Require(".workspace.lock");
        if (files.Any(x => x.StartsWith("document-library/", StringComparison.OrdinalIgnoreCase)))
        {
            Require("document-library/sync.lock");
            Require("document-library/access.lock");
        }
        if (files.Contains("document-library/state/workspace.json")) Require("document-library/state/.workspace.lock");
        if (files.Contains("remote-read-audit.json")) Require("remote-read-audit.json.lock");
        if (files.Contains("editorial-publications.json")) Require("editorial-publications.json.lock");
        if (files.Contains("remote-database-profiles.json")) Require("remote-database-profiles.json.lock");
        if (files.Contains("remote-catalog-publication-state.json")) Require("remote-catalog-publication-state.json.lock");
        if (files.Any(x => x.StartsWith("code-upload-store/", StringComparison.OrdinalIgnoreCase))) Require("code-upload-store/.catalog.lock");
    }

    private static void RejectDuplicateJsonProperties(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
            var rootNames = new HashSet<string>(["format", "formatVersion", "stateDirectory", "createdUtc",
                "offlineConfirmedAtCreate", "fileCount", "totalBytes", "files", "lockFiles", "externalDependencies", "limitations"], StringComparer.Ordinal);
            RequireExactObject(document.RootElement, rootNames);
            var fileNames = new HashSet<string>(["relativePath", "bytes", "sha256", "lastWriteUtc"], StringComparer.Ordinal);
            var files = document.RootElement.GetProperty("files");
            if (files.ValueKind != JsonValueKind.Array) throw Fail("ManifestInvalid", "La lista files del manifiesto no es un arreglo.");
            foreach (var file in files.EnumerateArray()) RequireExactObject(file, fileNames);
            Visit(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new LocalWorkspaceBackupException("ManifestInvalid", "El manifiesto JSON no es válido.", innerException: ex);
        }

        static void Visit(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!names.Add(property.Name)) throw Fail("ManifestInvalid", "El JSON contiene claves duplicadas.");
                    Visit(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Visit(item);
            }
        }

        static void RequireExactObject(JsonElement element, HashSet<string> allowed)
        {
            if (element.ValueKind != JsonValueKind.Object) throw Fail("ManifestInvalid", "Una sección del manifiesto no es un objeto.");
            var names = element.EnumerateObject().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            if (names.Count != allowed.Count || !names.SetEquals(allowed))
                throw Fail("ManifestInvalid", "El manifiesto contiene campos faltantes o no reconocidos.");
        }
    }

    private sealed class LockLease : IDisposable
    {
        private readonly List<FileStream> _streams;
        public IReadOnlyList<string> Paths { get; }
        public LockLease(List<FileStream> streams, List<string> paths) { _streams = streams; Paths = paths; }
        public void Dispose() { for (var i = _streams.Count - 1; i >= 0; i--) _streams[i].Dispose(); }
    }

    private static LockLease AcquireKnownLocks(string root, CancellationToken cancellationToken)
    {
        RequireSafeAncestors(root, "StatePathInvalid");
        var all = new List<string>();
        Walk(root, "", all, cancellationToken);
        var paths = all.Where(IsKnownLockPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AddRequiredLockPlaceholders(root, all, paths);
        var streams = new List<FileStream>();
        try
        {
            foreach (var relative in paths.OrderBy(x => x, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = CombineRelative(root, relative);
                if (!File.Exists(path))
                    throw Fail("LockBusy", "Falta un archivo de lock conocido; no se puede excluir una escritura concurrente.", relative);
                RequireRegularFile(path, relative);
                if (new FileInfo(path).Length != 0)
                    throw Fail("UnsupportedEntry", "El archivo de lock no está vacío; no se omite contenido.", relative);
                FileStream held;
                try
                {
                    held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.None);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { throw new LocalWorkspaceBackupException("LockBusy", "Un lock local está ocupado o inaccesible.", relative, innerException: ex); }
                try
                {
                    if (held.Length != 0) { held.Dispose(); throw Fail("UnsupportedEntry", "El lock local no está vacío.", relative); }
                    RequireRegularFile(path, relative);
                    streams.Add(held);
                }
                catch { held.Dispose(); throw; }
            }
            var rechecked = new List<string>();
            Walk(root, "", rechecked, cancellationToken);
            var recheckedLocks = rechecked.Where(IsKnownLockPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            AddRequiredLockPlaceholders(root, rechecked, recheckedLocks);
            if (!paths.SetEquals(recheckedLocks)) throw Fail("LockBusy", "El inventario de locks cambió durante su adquisición.");
            return new(streams, paths.OrderBy(x => x, StringComparer.Ordinal).ToList());
        }
        catch { for (var i = streams.Count - 1; i >= 0; i--) streams[i].Dispose(); throw; }
    }

    private static void EnsureSameLocks(LockLease lease, Snapshot snapshot)
    {
        if (!lease.Paths.SequenceEqual(snapshot.LockFiles, StringComparer.Ordinal))
            throw Fail("LockBusy", "El conjunto de locks cambió durante la operación.");
    }

    private static bool IsKnownLockPath(string relative)
    {
        var p = relative.Replace('\\', '/');
        if (p is ".workspace.lock" or "document-library/sync.lock" or "document-library/access.lock"
            or "document-library/state/.workspace.lock" or "code-upload-store/.catalog.lock"
            or "remote-read-audit.json.lock" or "editorial-publications.json.lock"
            or "remote-database-profiles.json.lock" or "remote-catalog-publication-state.json.lock"
            or ".supervisor.lock" or ".model.gguf.import.lock" or "snapshot-fixture.lock" or "sealed-snapshot-fixture.lock") return true;
        if (p.StartsWith("source-locks/", StringComparison.Ordinal) && p.EndsWith(".lock", StringComparison.Ordinal))
            return p.Count(c => c == '/') == 1 && SafeLockStem(Path.GetFileNameWithoutExtension(p));
        var name = Path.GetFileName(p);
        if (name.StartsWith("port-", StringComparison.Ordinal) && name.EndsWith(".json.lock", StringComparison.Ordinal))
        {
            var number = name[5..^10];
            return int.TryParse(number, out var port) && port is >= 1 and <= 65535;
        }
        return false;
    }

    private static bool SafeLockStem(string stem) => stem.Length is > 0 and <= 128 && stem.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static LocalWorkspaceBackupVerifyResult InvalidVerify(IReadOnlyList<LocalWorkspaceBackupIssue> issues, string? packageSha)
        => new(false, packageSha, null, null, null, 0, 0, 0, false, [], [], issues,
            ExternalDependencies.ToArray(), Limitations.ToArray());

    private static Manifest ToManifest(string state, Snapshot snapshot, DateTimeOffset created, bool offline)
        => new(Format, FormatVersion, state.Replace('\\', '/'), created, offline,
            snapshot.Files.Count, snapshot.TotalBytes, snapshot.Files.OrderBy(x => x.RelativePath, StringComparer.Ordinal).ToList(),
            snapshot.LockFiles.OrderBy(x => x, StringComparer.Ordinal).ToList(), ExternalDependencies.ToList(), Limitations.ToList());

    private static LocalWorkspaceBackupFile PublicFile(ManifestFile item) => new(item.RelativePath, item.Bytes, item.Sha256);

    private static bool SnapshotsEqual(Snapshot a, Snapshot b)
        => a.TotalBytes == b.TotalBytes && a.LockFiles.SequenceEqual(b.LockFiles, StringComparer.Ordinal)
           && a.Files.SequenceEqual(b.Files);

    private static (long Bytes, string Sha256) CopyAndHash(Stream input, Stream output, long limit, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total = checked(total + read);
            if (total > limit) throw Fail("FileSizeLimit", "El archivo excedió su límite durante lectura.");
            hash.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
        }
        return (total, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    private static (long Bytes, string Sha256) HashStream(Stream input, long limit, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total = checked(total + read);
            if (total > limit) throw Fail("FileSizeLimit", "El contenido expandido excede su límite.");
            hash.AppendData(buffer, 0, read);
        }
        return (total, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    private static byte[] ReadBounded(Stream input, int limit, CancellationToken cancellationToken, string limitCode = "ManifestLimit")
    {
        using var output = new MemoryStream(Math.Min(limit, 65536));
        var buffer = new byte[32768];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) return output.ToArray();
            if (output.Length + read > limit) throw Fail(limitCode, "El contenido excede el límite permitido.");
            output.Write(buffer, 0, read);
        }
    }

    private static (long Bytes, string Sha256) HashFile(string path, long maxBytes, CancellationToken cancellationToken)
    {
        using var stream = OpenCoordinatedRead(path);
        return HashStream(stream, maxBytes, cancellationToken);
    }

    private static FileStream OpenRegularRead(string root, string relative)
    {
        var path = CombineRelative(root, relative);
        RequireRegularFile(path, relative);
        return OpenCoordinatedRead(path);
    }

    private static FileStream OpenPackage(string path)
    {
        RequireSafeFile(path, "PackagePathInvalid");
        return OpenCoordinatedRead(path);
    }

    private static FileStream OpenCoordinatedRead(string path)
    {
        try { return LibraryGenerationAdmission.OpenFamilyRead(path); }
        catch (InvalidOperationException ex)
        { throw new LocalWorkspaceBackupException("GenerationAdmissionDenied", "Una generación no admite acceso de archivos; conserva el estado y revisa su barrera/identidad.", innerException: ex); }
    }

    private static List<CentralItem> ReadCentralDirectory(string path, CancellationToken cancellationToken)
    {
        using var stream = OpenPackage(path);
        var length = stream.Length;
        var tailLength = (int)Math.Min(length, 22L + ushort.MaxValue);
        var tail = new byte[tailLength];
        stream.Position = length - tailLength;
        ReadExactly(stream, tail);
        var eocd = -1;
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != 0x06054b50) continue;
            var comment = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
            if (i + 22 + comment == tail.Length) { eocd = i; break; }
        }
        if (eocd < 0) throw Fail("PackageInvalid", "No se encontró el final del ZIP.");
        var end = tail.AsSpan(eocd);
        var disk = BinaryPrimitives.ReadUInt16LittleEndian(end[4..]);
        var centralDisk = BinaryPrimitives.ReadUInt16LittleEndian(end[6..]);
        var diskCount = BinaryPrimitives.ReadUInt16LittleEndian(end[8..]);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        long centralBytes = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        long centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        var directoryEnd = length - tailLength + eocd;
        if (disk != 0 || centralDisk != 0 || diskCount != count) throw Fail("UnsupportedEntry", "No se admite un ZIP dividido.");
        if (count == ushort.MaxValue || centralBytes == uint.MaxValue || centralOffset == uint.MaxValue)
            (count, centralBytes, centralOffset, directoryEnd) = ReadZip64End(stream, directoryEnd);
        if (count is < 1 or > MaxFiles + 1 || centralBytes is < 0 or > MaxCentralDirectoryBytes || centralOffset < 0 || centralOffset + centralBytes != directoryEnd)
            throw Fail("UnsupportedEntry", "El directorio central del ZIP está fuera de límites.");
        var central = new byte[(int)centralBytes];
        stream.Position = centralOffset;
        ReadExactly(stream, central);
        var result = new List<CentralItem>((int)count);
        var cursor = 0;
        var utf8 = new UTF8Encoding(false, true);
        while (cursor < central.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cursor + 46 > central.Length || BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(cursor, 4)) != 0x02014b50)
                throw Fail("PackageInvalid", "Una entrada del directorio central está truncada.");
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(cursor + 8, 2));
            var method = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(cursor + 10, 2));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(cursor + 16, 4));
            long compressed = BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(cursor + 20, 4));
            long expanded = BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(cursor + 24, 4));
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(cursor + 28, 2));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(cursor + 30, 2));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(cursor + 32, 2));
            var diskStart = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(cursor + 34, 2));
            var external = BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(cursor + 38, 4));
            long localOffset = BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(cursor + 42, 4));
            var recordSize = checked(46 + nameLength + extraLength + commentLength);
            if (cursor + recordSize > central.Length || diskStart != 0)
                throw Fail("UnsupportedEntry", "No se admite una entrada truncada o multidisco.");
            var name = utf8.GetString(central, cursor + 46, nameLength);
            ReadZip64Extra(central.AsSpan(cursor + 46 + nameLength, extraLength), ref expanded, ref compressed, ref localOffset);
            result.Add(new(name, compressed, expanded, localOffset, flags, method, crc, external));
            cursor += recordSize;
        }
        if (cursor != central.Length || result.Count != count) throw Fail("PackageInvalid", "Conteo/longitud del directorio central inconsistentes.");
        foreach (var item in result)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.LocalOffset >= centralOffset) throw Fail("PackageInvalid", "Una cabecera local apunta dentro del directorio central.");
            stream.Position = item.LocalOffset;
            var local = new byte[30];
            ReadExactly(stream, local);
            if (BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034b50)
                throw Fail("PackageInvalid", "Una cabecera local ZIP no es válida.");
            var localFlags = BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(6, 2));
            var localMethod = BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(8, 2));
            var localCrc = BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(14, 4));
            long localCompressed = BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(18, 4));
            long localExpanded = BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(22, 4));
            var localNameLength = BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(26, 2));
            var localExtraLength = BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(28, 2));
            if (localFlags != item.Flags || localMethod != item.Method || (localFlags & 0x0041) != 0)
                throw Fail("UnsupportedEntry", "La cabecera local usa flags o método ZIP no admitidos.");
            var localName = new byte[localNameLength];
            ReadExactly(stream, localName);
            if (!StringComparer.Ordinal.Equals(utf8.GetString(localName), item.Name))
                throw Fail("PackageInvalid", "Los nombres de cabecera local y directorio central no coinciden.");
            var localExtras = new byte[localExtraLength];
            ReadExactly(stream, localExtras);
            // An entry over 4 GiB written as it is read leaves its sizes after the content (flag 8); the central directory has them.
            var trailing = (localFlags & 0x0008) != 0; long noOffset = 0;
            if (!trailing) ReadZip64Extra(localExtras, ref localExpanded, ref localCompressed, ref noOffset);
            if (!trailing && (localCrc != item.Crc || localCompressed != item.CompressedBytes || localExpanded != item.ExpandedBytes))
                throw Fail("PackageInvalid", "Los tamaños/CRC de cabecera local y directorio central no coinciden.");
            var dataEnd = checked(stream.Position + item.CompressedBytes);
            if (dataEnd > centralOffset) throw Fail("PackageInvalid", "El contenido ZIP se superpone al directorio central.");
        }
        return result;
    }

    /// <summary>The totals of a ZIP with more than 65,534 entries or 4 GiB, which do not fit in its classic end record.</summary>
    private static (long Count, long Bytes, long Offset, long End) ReadZip64End(FileStream stream, long classicEnd)
    {
        var locator = new byte[20];
        if (classicEnd < 20 + 56) throw Fail("PackageInvalid", "Falta el final ZIP64 del paquete.");
        stream.Position = classicEnd - 20;
        ReadExactly(stream, locator);
        var recordOffset = BinaryPrimitives.ReadInt64LittleEndian(locator.AsSpan(8));
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != 0x07064b50 || BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(4)) != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(16)) != 1 || recordOffset != classicEnd - 20 - 56)
            throw Fail("PackageInvalid", "El final ZIP64 del paquete no es válido.");
        var record = new byte[56];
        stream.Position = recordOffset;
        ReadExactly(stream, record);
        var count = BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(32));
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50 || BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(4)) != 44
            || BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(16)) != 0 || BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(20)) != 0
            || BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(24)) != count)
            throw Fail("PackageInvalid", "El final ZIP64 del paquete no es válido.");
        return (count, BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(40)), BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(48)), recordOffset);
    }

    /// <summary>Replaces the sizes that the header declares as "in the ZIP64 field". That field without any of them is rejected.</summary>
    private static void ReadZip64Extra(ReadOnlySpan<byte> extras, ref long expanded, ref long compressed, ref long offset)
    {
        var pending = expanded == uint.MaxValue || compressed == uint.MaxValue || offset == uint.MaxValue;
        var cursor = 0;
        while (cursor < extras.Length)
        {
            if (cursor + 4 > extras.Length) throw Fail("PackageInvalid", "Campo extra ZIP truncado.");
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extras[cursor..]);
            var len = BinaryPrimitives.ReadUInt16LittleEndian(extras[(cursor + 2)..]);
            if (cursor + 4 + len > extras.Length) throw Fail("PackageInvalid", "Campo extra ZIP fuera de límites.");
            if (id == 0x0001)
            {
                if (!pending) throw Fail("UnsupportedEntry", "El ZIP repite tamaños ZIP64 que no necesita.");
                var values = extras.Slice(cursor + 4, len);
                expanded = Next(ref values, expanded); compressed = Next(ref values, compressed); offset = Next(ref values, offset);
                if (values.Length != 0) throw Fail("PackageInvalid", "El campo ZIP64 tiene datos de más.");
                pending = false;
            }
            cursor += 4 + len;
        }
        if (pending) throw Fail("PackageInvalid", "Falta el campo ZIP64 de una entrada.");

        static long Next(ref ReadOnlySpan<byte> values, long declared)
        {
            if (declared != uint.MaxValue) return declared;
            if (values.Length < 8) throw Fail("PackageInvalid", "El campo ZIP64 está truncado.");
            var value = BinaryPrimitives.ReadInt64LittleEndian(values);
            if (value < 0) throw Fail("PackageInvalid", "El campo ZIP64 no es válido.");
            values = values[8..];
            return value;
        }
    }

    private static void ReadExactly(Stream stream, byte[] bytes)
    {
        var cursor = 0;
        while (cursor < bytes.Length)
        {
            var read = stream.Read(bytes, cursor, bytes.Length - cursor);
            if (read == 0) throw Fail("PackageInvalid", "El ZIP está truncado.");
            cursor += read;
        }
    }

    private static bool IsUnsafeUnixType(uint externalAttributes)
    {
        var type = (externalAttributes >> 16) & 0xF000;
        return type != 0 && type != 0x8000 && type != 0x4000;
    }

    private static void ValidatePathCollisions(IEnumerable<string> paths)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = paths.ToArray();
        foreach (var path in items)
        {
            if (!set.Add(path)) throw Fail("DuplicatePath", "El manifiesto contiene rutas duplicadas por casing.", path);
        }
        foreach (var path in items)
        {
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var prefix = string.Join('/', parts.Take(i));
                if (set.Contains(prefix)) throw Fail("DuplicatePath", "Existe colisión entre archivo y directorio.", path);
            }
        }
    }

    private static bool SafeRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.Contains('\\') || path.StartsWith('/')
            || Path.IsPathRooted(path) || path.Contains(':') || !path.IsNormalized(NormalizationForm.FormC)) return false;
        foreach (var part in path.Split('/'))
        {
            if (part.Length is 0 or > 255 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
                || part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c))) return false;
            var stem = part.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" || stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] is >= '1' and <= '9') return false;
        }
        return true;
    }

    private static string SafeFullPath(string path, string code)
    {
        if (string.IsNullOrWhiteSpace(path)) throw Fail(code, "Falta la ruta local requerida.");
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            return root is not null && PathComparer.Equals(full, root)
                ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new LocalWorkspaceBackupException(code, "La ruta local no es válida.", innerException: ex); }
    }

    private static void EnsureLocalPath(string path, string code)
    {
        if (path.StartsWith("\\\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith("\\?\\", StringComparison.Ordinal) || path.StartsWith("\\.\\", StringComparison.Ordinal))
            throw Fail(code, "Solo se admiten rutas locales sin prefijos de dispositivo/red.");
        var root = Path.GetPathRoot(path) ?? "";
        if (path[root.Length..].Contains(':')) throw Fail(code, "No se admiten rutas con ADS/streams alternos.");
    }

    private static void EnsureOutside(string path, string root, string code)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative == "." || !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw Fail(code, "El paquete y su temporal deben quedar fuera del directorio de estado.");
    }

    private static void RequireSafeAncestors(string path, string code)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            RequireNotReparse(current, code, null, allowMissing: false);
            var parent = Path.GetDirectoryName(current);
            if (parent == current || parent is null) break;
            current = parent;
        }
    }

    private static void RequireSafeDirectory(string path, string code, string? relative = null)
    {
        RequireNotReparse(path, code, relative, allowMissing: false);
        var attributes = ReadAttributes(path, relative);
        if ((attributes & FileAttributes.Directory) == 0) throw Fail(code, "Se esperaba un directorio regular.", relative);
    }

    private static void RequireSafeFile(string path, string code)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is not null) RequireSafeAncestors(parent, code);
        RequireNotReparse(path, code, null, allowMissing: false);
        var attributes = ReadAttributes(path, null);
        if ((attributes & FileAttributes.Directory) != 0) throw Fail(code, "Se esperaba un archivo regular.");
    }

    private static void RequireRegularFile(string path, string? relative)
    {
        RequireNotReparse(path, "ReparsePoint", relative, allowMissing: false);
        var attributes = ReadAttributes(path, relative);
        if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw Fail("UnsupportedEntry", "Solo se respaldan archivos regulares.", relative);
    }

    private static void RequireNotReparse(string path, string code, string? relative, bool allowMissing)
    {
        var missing = false;
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0) throw Fail("ReparsePoint", "No se admiten links ni puntos de reanálisis.", relative);
        }
        catch (FileNotFoundException) { missing = true; }
        catch (DirectoryNotFoundException) { missing = true; }
        // LinkTarget catches dangling symbolic links even where File.GetAttributes reports missing.
        var file = new FileInfo(path);
        var directory = new DirectoryInfo(path);
        try
        {
            if (file.LinkTarget is not null || directory.LinkTarget is not null)
                throw Fail("ReparsePoint", "No se admiten links ni puntos de reanálisis.", relative);
        }
        catch (PlatformNotSupportedException) { }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        if (missing && !allowMissing) throw Fail(code, "No se encontró la ruta requerida.", relative);
    }

    private static FileAttributes ReadAttributes(string path, string? relative)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { throw new LocalWorkspaceBackupException("StateChanged", "La ruta desapareció durante la operación.", relative, innerException: ex); }
    }

    private static string CombineRelative(string root, string relative)
    {
        if (!SafeRelative(relative)) throw Fail("UnsafePath", "Ruta relativa insegura.", relative);
        var combined = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(prefix, PathComparison) && !PathComparer.Equals(combined, root))
            throw Fail("UnsafePath", "La ruta sale del directorio permitido.", relative);
        return combined;
    }

    private static void EnsureStageParents(string root, string relative)
    {
        var parts = relative.Split('/');
        var current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            current = Path.Combine(current, parts[i]);
            if (File.Exists(current)) throw Fail("UnsafePath", "Un archivo colisiona con un directorio de extracción.", relative);
            if (!Directory.Exists(current)) Directory.CreateDirectory(current);
            RequireSafeDirectory(current, "ReparsePoint", relative);
        }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static JsonSerializerOptions CreateManifestJson()
        => new(Wire.Json) { RespectRequiredConstructorParameters = true };
    private static bool FixedEquals(string? a, string? b)
    {
        if (!IsSha256(a) || !IsSha256(b)) return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(a!), Convert.FromHexString(b!));
    }

    private static LocalWorkspaceBackupException Fail(string code, string message, string? relativePath = null, string? artifactPath = null)
        => new(code, message, relativePath, artifactPath);

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
