using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Rag.Inference.OmniIk;

public sealed record OmniIkRuntimeManifest
{
    public int SchemaVersion { get; init; }
    public string ProductLabel { get; init; } = "";
    public string SourceRepositoryAlias { get; init; } = "";
    public string SourceRef { get; init; } = "";
    public string SourceCommit { get; init; } = "";
    public string SourceArchiveSha256 { get; init; } = "";
    public string SourceLicense { get; init; } = "";
    public int SourceTreeMaterializedSymlinksAsCopies { get; init; }
    public bool CpuOnly { get; init; }
    public string[] EnabledBackends { get; init; } = [];
    public string[] DisabledBackends { get; init; } = [];
    public string BuildProfile { get; init; } = "";
    public string NativeExecutableRelativePath { get; init; } = "";
    public string BundleSha256 { get; init; } = "";
    public RuntimeBundleFile[] BundleFiles { get; init; } = [];
    public string[] ExternalCpuDependencies { get; init; } = [];
    /// <summary>CPU ISA required by native kernels in this bundle. Required by schema v2.</summary>
    public OmniIkCpuInstructionSet CpuRequiredFeatures { get; init; }
    /// <summary>CUDA SM capabilities compiled into a schema-v2 bundle; empty for other backends.</summary>
    public int[] SupportedCudaComputeCapabilities { get; init; } = [];
    /// <summary>Hashed in-bundle files and declared external driver/runtime files required at launch.</summary>
    public OmniIkRuntimeDependency[] RuntimeDependencies { get; init; } = [];
}

public sealed record RuntimeBundleFile
{
    public string RelativePath { get; init; } = "";
    public string Sha256 { get; init; } = "";
}

public enum OmniIkRuntimeDependencyKind
{
    Bundled,
    External
}

/// <summary>Runtime CPU feature detection for the host code retained in every verified GPU bundle.</summary>
public static class OmniIkCpuInstructionSetDetector
{
    public static OmniIkCpuInstructionSet GetAvailable()
    {
        var features = OmniIkCpuInstructionSet.None;
        if (Avx2.IsSupported) features |= OmniIkCpuInstructionSet.Avx2;
        if (Fma.IsSupported) features |= OmniIkCpuInstructionSet.Fma;
        if (F16cIsSupported()) features |= OmniIkCpuInstructionSet.F16c;
        if (AdvSimd.IsSupported) features |= OmniIkCpuInstructionSet.ArmNeon;
        return features;
    }

    private static bool F16cIsSupported()
    {
        // .NET exposes AVX but no dedicated F16C intrinsic class. CPUID leaf 1 ECX bit 29
        // reports F16C; Avx.IsSupported additionally confirms OSXSAVE/XCR0 AVX state support.
        if (!X86Base.IsSupported || !Avx.IsSupported)
        {
            return false;
        }

        var (_, _, ecx, _) = X86Base.CpuId(1, 0);
        return (ecx & (1 << 29)) != 0;
    }
}

/// <summary>
/// A native dependency declared by a version-2 bundle. Bundled dependencies point to a file in
/// BundleFiles; external dependencies name a platform runtime/driver that must already be present.
/// SDKs are never required by this runtime contract.
/// </summary>
public sealed record OmniIkRuntimeDependency
{
    public string Backend { get; init; } = "";
    public OmniIkRuntimeDependencyKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string? RelativePath { get; init; }
    public string? Sha256 { get; init; }
    public string? MinimumVersion { get; init; }
}

public sealed record VerifiedOmniIkRuntimeManifest(
    string ManifestPath,
    string RootDirectory,
    string ExecutablePath,
    string BundleSha256,
    OmniIkRuntimeManifest Manifest)
{
    /// <summary>SHA-256 of the exact stable bytes read from the manifest JSON file.</summary>
    public string ManifestSha256 { get; init; } = "";

    /// <summary>Typed, verified backend/ISA evidence derived from the manifest and file hashes.</summary>
    public OmniIkRuntimeBundleEvidence BundleEvidence { get; init; } = null!;
}

public static class OmniIkRuntimeManifestVerifier
{
    /// <summary>Legacy CPU manifest v1 source pin.</summary>
    public const string SupportedSourceCommit = "cd07c7dcf9c9650d5fbb6d85ab12d807bdf09f59";
    public const string SupportedSourceArchiveSha256 = "1870324C4CF77284CE73C7085A2445A5652DEEECB4B45EF4E8822693F937557C";
    public const string SupportedBundleSha256 = "0AB84D41571A42911379A512159668D85DC16445B251AD512D2B6C1278FD59B0";
    /// <summary>Exact reviewed OmniIk source commit targeted by schema-v2 CPU or GPU bundles.</summary>
    public const string SupportedV2SourceCommit = "c95aef1593cd84eb765f65a30d09e5353ba8558c";
    public const string SupportedV2SourceArchiveSha256 = "FAB509B076313AD657453B0B7998BFBAC08D02BE7C6FB010389831E80700B146";
    /// <summary>Compatibility alias for callers that previously named schema-v2 provenance as GPU-only.</summary>
    public const string SupportedGpuSourceCommit = SupportedV2SourceCommit;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static async ValueTask<VerifiedOmniIkRuntimeManifest> LoadAndVerifyAsync(
        string manifestPath,
        CancellationToken cancellationToken = default)
        => await LoadAndVerifyAsync(manifestPath, cancellationToken, expectedManifestSha256: null).ConfigureAwait(false);

    /// <summary>
    /// Loads a manifest while checking an optional externally pinned SHA-256. Schema v2 requires
    /// this pin; it is compared with the exact bytes parsed below and is never read from the JSON.
    /// </summary>
    public static async ValueTask<VerifiedOmniIkRuntimeManifest> LoadAndVerifyAsync(
        string manifestPath,
        CancellationToken cancellationToken,
        string? expectedManifestSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        var fullManifestPath = Path.GetFullPath(manifestPath);
        RejectReparsePoints(fullManifestPath);
        await using var stream = new FileStream(fullManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        using var manifestBuffer = new MemoryStream();
        await stream.CopyToAsync(manifestBuffer, cancellationToken).ConfigureAwait(false);
        var manifestBytes = manifestBuffer.ToArray();
        var manifestSha256 = Convert.ToHexString(SHA256.HashData(manifestBytes));
        var manifest = JsonSerializer.Deserialize<OmniIkRuntimeManifest>(manifestBytes, JsonOptions)
            ?? throw new InvalidDataException("OmniIk runtime manifest is empty or invalid JSON.");

        ValidateManifestCollections(manifest);

        if (manifest.SchemaVersion is not (1 or 2))
        {
            throw new InvalidDataException($"Unsupported OmniIk runtime manifest schema: {manifest.SchemaVersion}.");
        }

        if (expectedManifestSha256 is not null && !IsSha256(expectedManifestSha256, 64))
        {
            throw new InvalidDataException("The externally configured runtime manifest SHA-256 is invalid.");
        }

        if (manifest.SchemaVersion == 2 && expectedManifestSha256 is null)
        {
            throw new InvalidDataException("A schema-v2 runtime manifest requires an externally configured SHA-256 pin.");
        }

        if (expectedManifestSha256 is not null
            && !string.Equals(manifestSha256, expectedManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The exact runtime manifest bytes do not match the external SHA-256 pin.");
        }

        if (manifest.SchemaVersion == 1)
        {
            ValidateCpuV1Manifest(manifest);
        }
        else
        {
            ValidateV2Manifest(manifest);
        }

        if (!IsSha256(manifest.SourceCommit, 40)
            || !IsSha256(manifest.SourceArchiveSha256, 64)
            || !IsSha256(manifest.BundleSha256, 64)
            || !string.Equals(manifest.SourceLicense, "MIT", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The source provenance, archive hash, bundle hash, or license in the runtime manifest is invalid.");
        }

        if ((manifest.SchemaVersion == 1
                && (!string.Equals(manifest.SourceCommit, SupportedSourceCommit, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(manifest.BundleSha256, SupportedBundleSha256, StringComparison.OrdinalIgnoreCase)))
            || (manifest.SchemaVersion == 2
                && (!string.Equals(manifest.SourceCommit, SupportedV2SourceCommit, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(manifest.SourceArchiveSha256, SupportedV2SourceArchiveSha256, StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidDataException(manifest.SchemaVersion == 1
                ? "Runtime provenance is not pinned to the reviewed OmniIk/OmniLlama source commit and CPU bundle."
                : "Runtime provenance is not pinned to the reviewed exact schema-v2 OmniIk source commit and archive.");
        }

        if (manifest.BundleFiles.Length == 0)
        {
            throw new InvalidDataException("The runtime manifest contains no files to verify.");
        }

        var rootDirectory = Path.GetDirectoryName(fullManifestPath)!;
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canonical = new StringBuilder().Append(manifest.SourceCommit).Append('\n');
        foreach (var file in manifest.BundleFiles.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            if (file is null
                || string.IsNullOrWhiteSpace(file.RelativePath)
                || !IsSha256(file.Sha256, 64)
                || !seenPaths.Add(file.RelativePath))
            {
                throw new InvalidDataException("The runtime manifest contains a duplicate path or invalid file hash.");
            }

            var fullPath = ResolveInsideRoot(rootDirectory, file.RelativePath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException($"Runtime bundle file is missing: {file.RelativePath}", fullPath);
            }

            string actualHash;
            if (OmniIkModelPins.Enabled)
            {
                // Long-running hosts keep verified bundle files pinned read-only, like model weights.
                actualHash = await OmniIkModelPins.HashAsync(fullPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
                actualHash = Convert.ToHexString(await SHA256.HashDataAsync(fileStream, cancellationToken));
            }
            if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Runtime bundle hash mismatch for {file.RelativePath}.");
            }

            canonical.Append(file.RelativePath.Replace('\\', '/'))
                .Append('=')
                .Append(file.Sha256.ToUpperInvariant())
                .Append('\n');
        }

        var calculatedBundleHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
        if (!string.Equals(calculatedBundleHash, manifest.BundleSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Runtime bundle fingerprint does not match its file list.");
        }

        var executablePath = ResolveInsideRoot(rootDirectory, manifest.NativeExecutableRelativePath);
        if (!seenPaths.Contains(manifest.NativeExecutableRelativePath)
            || !File.Exists(executablePath))
        {
            throw new InvalidDataException("The manifest executable is not included in the verified bundle.");
        }

        var verified = new VerifiedOmniIkRuntimeManifest(
            fullManifestPath,
            rootDirectory,
            executablePath,
            calculatedBundleHash,
            manifest)
        {
            ManifestSha256 = manifestSha256
        };
        return verified with
        {
            BundleEvidence = CreateBundleEvidence(manifest, calculatedBundleHash, manifestSha256)
        };
    }

    public static OmniIkRuntimeBundleEvidence CreateBundleEvidence(
        OmniIkRuntimeManifest manifest,
        string verifiedBundleSha256,
        string? verifiedManifestSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(verifiedBundleSha256);
        if (manifest.SchemaVersion == 2 && !IsSha256(verifiedManifestSha256, 64))
        {
            throw new InvalidDataException("Schema-v2 bundle evidence requires the externally pinned exact manifest-byte hash.");
        }

        var enabledBackends = manifest.SchemaVersion == 1
            ? new HashSet<OmniIkComputeBackend> { OmniIkComputeBackend.Cpu }
            : manifest.EnabledBackends
                .Where(IsComputeBackend)
                .Select(ParseComputeBackend)
                .ToHashSet();
        var cpuFeatures = manifest.SchemaVersion == 1
            ? OmniIkCpuInstructionSet.Avx2
            : manifest.CpuRequiredFeatures;
        return new OmniIkRuntimeBundleEvidence(
            verifiedBundleSha256,
            manifest.SourceCommit,
            ManifestVerified: true,
            enabledBackends,
            manifest.SupportedCudaComputeCapabilities.ToHashSet(),
            cpuFeatures)
        {
            RuntimeManifestSha256 = manifest.SchemaVersion == 2 ? verifiedManifestSha256! : ""
        };
    }

    public static string GetBackendManifestName(OmniIkComputeBackend backend) => backend switch
    {
        OmniIkComputeBackend.Cpu => "CPU",
        OmniIkComputeBackend.Cuda => "CUDA",
        OmniIkComputeBackend.HipBlas => "HIP",
        OmniIkComputeBackend.Vulkan => "VULKAN",
        _ => throw new ArgumentOutOfRangeException(nameof(backend))
    };

    private static void ValidateCpuV1Manifest(OmniIkRuntimeManifest manifest)
    {
        if (!manifest.CpuOnly || manifest.EnabledBackends.Any(IsGpuOrRemoteBackend))
        {
            throw new InvalidDataException("The runtime manifest is not verifiably CPU-only.");
        }

        if (!manifest.EnabledBackends.Contains("CPU", StringComparer.OrdinalIgnoreCase)
            || manifest.EnabledBackends.Any(backend => !backend.Equals("CPU", StringComparison.OrdinalIgnoreCase)
                && !backend.Equals("OPENMP", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("The schema-v1 runtime manifest has an unsupported enabled backend.");
        }

        if (!manifest.DisabledBackends.Contains("CUDA", StringComparer.OrdinalIgnoreCase)
            || !manifest.DisabledBackends.Contains("VULKAN", StringComparer.OrdinalIgnoreCase)
            || !manifest.DisabledBackends.Contains("HIP", StringComparer.OrdinalIgnoreCase)
            || !manifest.DisabledBackends.Contains("SYCL", StringComparer.OrdinalIgnoreCase)
            || !manifest.DisabledBackends.Contains("METAL", StringComparer.OrdinalIgnoreCase)
            || !manifest.DisabledBackends.Contains("RPC", StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The runtime manifest does not attest that every GPU/RPC backend was disabled.");
        }
    }

    private static void ValidateV2Manifest(OmniIkRuntimeManifest manifest)
    {
        if (!manifest.EnabledBackends.Contains("CPU", StringComparer.OrdinalIgnoreCase)
            || manifest.CpuRequiredFeatures == OmniIkCpuInstructionSet.None)
        {
            throw new InvalidDataException("A schema-v2 bundle must attest its CPU backend and required host instruction set.");
        }

        var enabled = new HashSet<OmniIkComputeBackend>();
        foreach (var name in manifest.EnabledBackends.Where(IsComputeBackend))
        {
            if (!enabled.Add(ParseComputeBackend(name)))
            {
                throw new InvalidDataException("The schema-v2 manifest contains duplicate backend names.");
            }
        }

        var hasGpuBackend = enabled.Any(backend => backend != OmniIkComputeBackend.Cpu);
        if (enabled.Any(backend => backend is not (OmniIkComputeBackend.Cpu or OmniIkComputeBackend.Cuda or OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan))
            || (manifest.CpuOnly && hasGpuBackend)
            || (!manifest.CpuOnly && !hasGpuBackend)
            || manifest.EnabledBackends.Any(name => !IsComputeBackend(name) && !string.Equals(name, "OPENMP", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("The schema-v2 manifest's enabled backends do not match its CPU-only/GPU attestation.");
        }

        if (manifest.CpuOnly)
        {
            foreach (var backend in new[] { "CUDA", "HIP", "VULKAN", "SYCL", "METAL", "RPC" })
            {
                if (!manifest.DisabledBackends.Contains(backend, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"The schema-v2 CPU-only manifest does not attest that {backend} is disabled.");
                }
            }

            if (manifest.SupportedCudaComputeCapabilities.Length != 0)
            {
                throw new InvalidDataException("A schema-v2 CPU-only bundle cannot advertise CUDA compute capabilities.");
            }
        }

        if (manifest.EnabledBackends.Intersect(manifest.DisabledBackends, StringComparer.OrdinalIgnoreCase).Any())
        {
            throw new InvalidDataException("The schema-v2 manifest lists a backend as both enabled and disabled.");
        }

        if (manifest.SupportedCudaComputeCapabilities.Any(capability => capability is < 30 or > 200)
            || manifest.SupportedCudaComputeCapabilities.Distinct().Count() != manifest.SupportedCudaComputeCapabilities.Length)
        {
            throw new InvalidDataException("The CUDA compute capability list is invalid or duplicated.");
        }

        if (enabled.Contains(OmniIkComputeBackend.Cuda) != (manifest.SupportedCudaComputeCapabilities.Length > 0))
        {
            throw new InvalidDataException("The CUDA compute capability declaration does not match the enabled CUDA backend.");
        }

        var dependencies = manifest.RuntimeDependencies ?? [];
        var seenDependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in dependencies)
        {
            if (dependency is null
                || !IsComputeBackend(dependency.Backend)
                || !enabled.Contains(ParseComputeBackend(dependency.Backend))
                || string.IsNullOrWhiteSpace(dependency.Name)
                || !seenDependencies.Add($"{dependency.Backend}|{dependency.Kind}|{dependency.Name}|{dependency.RelativePath}"))
            {
                throw new InvalidDataException("The schema-v2 manifest contains an invalid or duplicate runtime dependency.");
            }

            if (dependency.MinimumVersion is { } versionText && !Version.TryParse(versionText, out _))
            {
                throw new InvalidDataException("The schema-v2 manifest contains an invalid minimum dependency version.");
            }

            if (dependency.Kind == OmniIkRuntimeDependencyKind.Bundled)
            {
                if (string.IsNullOrWhiteSpace(dependency.RelativePath)
                    || !IsSha256(dependency.Sha256 ?? "", 64)
                    || !manifest.BundleFiles.Any(file =>
                        string.Equals(file.RelativePath, dependency.RelativePath, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(file.Sha256, dependency.Sha256, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidDataException("A bundled runtime dependency must reference a file and matching hash in the verified bundle.");
                }
            }
            else if (dependency.Kind == OmniIkRuntimeDependencyKind.External)
            {
                if (dependency.Name.IndexOfAny(['\\', '/', ':']) >= 0
                    || !dependency.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    || dependency.RelativePath is not null
                    || dependency.Sha256 is not null
                    || dependency.MinimumVersion is null)
                {
                    throw new InvalidDataException("An external runtime dependency must be a version-pinned DLL basename and cannot declare an in-bundle path or hash.");
                }
            }
            else
            {
                throw new InvalidDataException("The schema-v2 manifest contains an unknown runtime dependency kind.");
            }
        }

        foreach (var backend in enabled.Where(backend => backend != OmniIkComputeBackend.Cpu))
        {
            var backendName = GetBackendManifestName(backend);
            if (!dependencies.Any(dependency => dependency.Kind == OmniIkRuntimeDependencyKind.External
                    && dependency.Backend.Equals(backendName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException($"The schema-v2 manifest does not declare an external driver/runtime dependency for {backendName}.");
            }
        }
    }

    private static bool IsComputeBackend(string? backend) =>
        string.Equals(backend, "CPU", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "CUDA", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "HIP", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "VULKAN", StringComparison.OrdinalIgnoreCase);

    private static OmniIkComputeBackend ParseComputeBackend(string backend) => backend.ToUpperInvariant() switch
    {
        "CPU" => OmniIkComputeBackend.Cpu,
        "CUDA" => OmniIkComputeBackend.Cuda,
        "HIP" => OmniIkComputeBackend.HipBlas,
        "VULKAN" => OmniIkComputeBackend.Vulkan,
        _ => throw new InvalidDataException($"Unsupported OmniIk compute backend: {backend}.")
    };

    internal static string ResolveInsideRoot(string rootDirectory, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (Path.IsPathRooted(relativePath))
        {
            throw new InvalidDataException("Runtime manifest file paths must be relative.");
        }

        var root = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Runtime manifest file path escapes its root directory.");
        }

        RejectReparsePoints(rootDirectory);
        RejectReparsePoints(candidate);

        return candidate;
    }

    private static void RejectReparsePoints(string absolutePath)
    {
        var fullPath = Path.GetFullPath(absolutePath);
        var pathRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(pathRoot))
        {
            throw new InvalidDataException("Runtime path has no filesystem root.");
        }

        var current = pathRoot;
        foreach (var segment in fullPath[pathRoot.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                continue;
            }

            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"Runtime bundle path contains a symbolic link, junction, or other reparse point: {current}");
            }
        }
    }

    internal static bool IsSha256(string? value, int length) =>
        value is not null && value.Length == length && value.All(Uri.IsHexDigit);

    private static void ValidateManifestCollections(OmniIkRuntimeManifest manifest)
    {
        if (manifest.EnabledBackends is null
            || manifest.DisabledBackends is null
            || manifest.BundleFiles is null
            || manifest.ExternalCpuDependencies is null
            || manifest.SupportedCudaComputeCapabilities is null
            || manifest.RuntimeDependencies is null
            || manifest.BundleFiles.Any(file => file is null)
            || manifest.RuntimeDependencies.Any(dependency => dependency is null))
        {
            throw new InvalidDataException("The runtime manifest contains missing or null required collections/items.");
        }

        if (manifest.SchemaVersion == 2)
        {
            const OmniIkCpuInstructionSet knownCpuFeatures = OmniIkCpuInstructionSet.Avx2
                | OmniIkCpuInstructionSet.Fma
                | OmniIkCpuInstructionSet.F16c
                | OmniIkCpuInstructionSet.ArmNeon;
            if ((manifest.CpuRequiredFeatures & ~knownCpuFeatures) != 0)
            {
                throw new InvalidDataException("The schema-v2 manifest contains unknown required CPU instruction-set flags.");
            }
        }
    }

    private static bool IsGpuOrRemoteBackend(string? backend) =>
        string.Equals(backend, "CUDA", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "VULKAN", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "HIP", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "SYCL", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "METAL", StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, "RPC", StringComparison.OrdinalIgnoreCase);
}

internal interface IOmniIkRuntimeDependencyResolver
{
    bool TryResolve(string fileName, out string fullPath);
}

/// <summary>Checks only already-installed runtime files; it does not install or require an SDK.</summary>
internal sealed class SystemOmniIkRuntimeDependencyResolver : IOmniIkRuntimeDependencyResolver
{
    public bool TryResolve(string fileName, out string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var directories = new List<string>();
        var systemDirectory = Environment.SystemDirectory;
        if (!string.IsNullOrWhiteSpace(systemDirectory))
        {
            directories.Add(systemDirectory);
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            directories.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(Path.IsPathFullyQualified));
        }

        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                fullPath = Path.GetFullPath(candidate);
                return true;
            }
        }

        fullPath = "";
        return false;
    }
}

