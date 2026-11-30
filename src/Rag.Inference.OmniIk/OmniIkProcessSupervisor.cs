using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Rag.Inference.OmniIk;

public enum OmniIkOperation
{
    Embeddings,
    Generation
}

public enum OmniIkRuntimeInstanceMode
{
    CreatedByRun,
    ReusedShared
}

public enum OmniIkRuntimeProcessOwnership
{
    OwnedByRun,
    SharedRuntime
}

public sealed record OmniIkProcessRegistration(
    int ProcessId,
    long ProcessStartTimeUtcTicks,
    OmniIkRuntimeInstanceMode InstanceMode,
    OmniIkRuntimeProcessOwnership Ownership,
    string Role);

public enum OmniIkShutdownStatus
{
    Stopped,
    AlreadyStopped,
    RejectedSharedInstance,
    RejectedOtherLeases,
    RejectedIdentityChanged,
    RejectedNotOwner,
    TimedOut
}

public sealed record OmniIkRuntimeRequest
{
    public required string RuntimeManifestPath { get; init; }
    /// <summary>Trusted external SHA-256 pin for schema-v2 manifest bytes; never read from the manifest itself.</summary>
    public string? ExpectedManifestSha256 { get; init; }
    public required string ModelPath { get; init; }
    public required string ModelSha256 { get; init; }
    public required string ModelId { get; init; }
    public required string ModelRevision { get; init; }
    public OmniIkOperation Operation { get; init; } = OmniIkOperation.Embeddings;
    public int Port { get; init; } = 18084;
    public int Threads { get; init; } = 2;
    public int ContextSize { get; init; } = 512;
    public int BatchSize { get; init; } = 1;
    public int MicroBatchSize { get; init; } = 1;
    public string Pooling { get; init; } = "mean";
    public int EmbeddingNormalize { get; init; } = 2;
    /// <summary>Explicit route selected from verified bundle and device evidence; CPU is the legacy default.</summary>
    public OmniIkComputeBackend Backend { get; init; } = OmniIkComputeBackend.Cpu;
    /// <summary>Stable device identity, such as a UUID. It is never passed to the native CLI.</summary>
    public string? DeviceIdentity { get; init; }
    /// <summary>Exact backend inventory token for --device; it is distinct from the stable device identity.</summary>
    public string? NativeDeviceSelector { get; init; }
    /// <summary>Explicit positive GPU layer count for GPU requests; CPU always uses zero.</summary>
    public int GpuLayers { get; init; }
    /// <summary>Optional caller-expected hash. The supervisor always derives and verifies the effective hash.</summary>
    public string? RuntimeConfigurationSha256 { get; init; }
    /// <summary>Exact pre-spawn CUDA visibility/order environment captured by device inventory.</summary>
    public OmniIkCudaEnvironmentSnapshot? CudaEnvironmentSnapshot { get; init; }
    /// <summary>Native CUDA ordinal selected by inventory under the recorded visibility snapshot.</summary>
    public int? CudaVisibleOrdinal { get; init; }
    /// <summary>True only when UUID-to-ordinal was enumerated under the exact recorded environment snapshot.</summary>
    public bool CudaMappingVerified { get; init; }
    /// <summary>Optional expected digest of the original visibility/order snapshot.</summary>
    public string? CudaEnvironmentSnapshotSha256 { get; init; }
    /// <summary>Exact relevant HIP/ROCm or Vulkan environment captured with native device inventory.</summary>
    public OmniIkBackendEnvironmentSnapshot? DeviceEnvironmentSnapshot { get; init; }
    /// <summary>Exact ordinal selected from the matching backend inventory snapshot.</summary>
    public int? NativeDeviceOrdinal { get; init; }
    /// <summary>True only when the stable identity was mapped to the native ordinal under that snapshot.</summary>
    public bool NativeDeviceMappingVerified { get; init; }
    /// <summary>Optional expected digest of the generic backend environment snapshot.</summary>
    public string? DeviceEnvironmentSnapshotSha256 { get; init; }
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(180);
    public Action<OmniIkProcessRegistration>? ProcessStarted { get; init; }
    internal string? DiagnosticLogPath { get; init; }
    internal string? StateDirectory { get; init; }
}

public sealed partial record OmniIkRuntimeIdentity(
    string ProductLabel,
    string SourceCommit,
    string RuntimeBundleSha256,
    string ModelId,
    string ModelRevision,
    string ModelSha256,
    string ModelPath,
    OmniIkOperation Operation,
    string Device,
    int Threads,
    int ContextSize,
    int BatchSize,
    int MicroBatchSize,
    string Pooling,
    int EmbeddingNormalize,
    int Port,
    string Alias,
    int ProcessId,
    long ProcessStartTimeUtcTicks);

/// <summary>The full runtime selection is additive so the CPU lease constructor remains source-compatible.</summary>
public sealed partial record OmniIkRuntimeIdentity
{
    public OmniIkComputeBackend Backend { get; init; } = OmniIkComputeBackend.Cpu;
    public string DeviceIdentity { get; init; } = "CPU";
    public string? NativeDeviceSelector { get; init; }
    public int GpuLayers { get; init; }
    public string RuntimeConfigurationSha256 { get; init; } = "";
    /// <summary>Verified raw manifest-byte SHA-256 for v2; empty for legacy v1 identity compatibility.</summary>
    public string RuntimeManifestSha256 { get; init; } = "";
    public OmniIkCudaEnvironmentSnapshot? CudaEnvironmentSnapshot { get; init; }
    public int? CudaVisibleOrdinal { get; init; }
    public bool CudaMappingVerified { get; init; }
    public string? CudaEnvironmentSnapshotSha256 { get; init; }
    public OmniIkCudaEnvironmentSnapshot? EffectiveCudaEnvironmentSnapshot { get; init; }
    public OmniIkBackendEnvironmentSnapshot? DeviceEnvironmentSnapshot { get; init; }
    public int? NativeDeviceOrdinal { get; init; }
    public bool NativeDeviceMappingVerified { get; init; }
    public string? DeviceEnvironmentSnapshotSha256 { get; init; }
}

public sealed record OmniIkShutdownResult(
    OmniIkShutdownStatus Status,
    int ProcessId,
    int RemainingLeaseCount,
    string Reason)
{
    public bool Stopped => Status is OmniIkShutdownStatus.Stopped or OmniIkShutdownStatus.AlreadyStopped;
}

public sealed class OmniIkRuntimeConflictException : InvalidOperationException
{
    public OmniIkRuntimeConflictException(string message) : base(message) { }
    public OmniIkRuntimeConflictException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// A newly started runtime failed before the first request could be published, and the supervisor
/// verified that its owned child stopped and its startup reservation/ledger were removed.
/// This signal is never emitted for cancellation or uncertain ownership/cleanup.
/// </summary>
public sealed class OmniIkRuntimeStartupException : Exception
{
    public OmniIkRuntimeFailurePhase FailurePhase { get; }
    public bool CleanupVerified { get; }

    internal OmniIkRuntimeStartupException(
        OmniIkRuntimeFailurePhase failurePhase,
        bool cleanupVerified,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (!cleanupVerified)
        {
            throw new ArgumentException("A retry-eligible startup signal requires verified cleanup.", nameof(cleanupVerified));
        }

        if (failurePhase is not (OmniIkRuntimeFailurePhase.ProcessStart
            or OmniIkRuntimeFailurePhase.ModelLoad
            or OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse))
        {
            throw new ArgumentOutOfRangeException(nameof(failurePhase));
        }

        FailurePhase = failurePhase;
        CleanupVerified = true;
    }
}

internal sealed class OmniIkRuntimeStartupFailureSignal : Exception
{
    public OmniIkRuntimeFailurePhase FailurePhase { get; }

    public OmniIkRuntimeStartupFailureSignal(OmniIkRuntimeFailurePhase failurePhase, Exception innerException)
        : base("OmniIk failed before its first response.", innerException)
    {
        FailurePhase = failurePhase;
    }
}

public sealed class OmniIkRuntimeLease : IAsyncDisposable
{
    private readonly Func<OmniIkRuntimeLease, CancellationToken, ValueTask> _release;
    private readonly Func<OmniIkRuntimeLease, CancellationToken, ValueTask> _revalidate;
    private readonly Func<OmniIkRuntimeLease, CancellationToken, ValueTask<OmniIkShutdownResult>> _stopOwned;
    private int _disposed;

    internal OmniIkRuntimeLease(
        string leaseId,
        string ledgerPath,
        string manifestPath,
        Uri baseAddress,
        HttpClient httpClient,
        int processId,
        OmniIkRuntimeInstanceMode instanceMode,
        OmniIkRuntimeProcessOwnership ownership,
        OmniIkRuntimeIdentity identity,
        Func<OmniIkRuntimeLease, CancellationToken, ValueTask> release,
        Func<OmniIkRuntimeLease, CancellationToken, ValueTask> revalidate,
        Func<OmniIkRuntimeLease, CancellationToken, ValueTask<OmniIkShutdownResult>> stopOwned)
    {
        LeaseId = leaseId;
        LedgerPath = ledgerPath;
        ManifestPath = manifestPath;
        BaseAddress = baseAddress;
        HttpClient = httpClient;
        ProcessId = processId;
        InstanceMode = instanceMode;
        Ownership = ownership;
        Identity = identity;
        _release = release;
        _revalidate = revalidate;
        _stopOwned = stopOwned;
    }

    internal string LeaseId { get; }
    internal string LedgerPath { get; }
    internal string ManifestPath { get; }
    public Uri BaseAddress { get; }
    public HttpClient HttpClient { get; }
    public int ProcessId { get; }
    public OmniIkRuntimeInstanceMode InstanceMode { get; }
    public OmniIkRuntimeProcessOwnership Ownership { get; }
    public OmniIkRuntimeIdentity Identity { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Creates a bounded API client tied to this lease's verified per-slot context.</summary>
    public OmniIkApiClient CreateApiClient(OmniIkApiClientOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (options?.ContextTokenLimit is int suppliedContext && suppliedContext != Identity.ContextSize)
        {
            throw new ArgumentException("The API client's context limit must match this lease's verified runtime identity.", nameof(options));
        }

        var effectiveOptions = (options ?? new OmniIkApiClientOptions()) with { ContextTokenLimit = Identity.ContextSize };
        return new OmniIkApiClient(HttpClient, effectiveOptions);
    }

    /// <summary>Rechecks the exact managed process, model artifact, server identity and advertised capability.</summary>
    public ValueTask RevalidateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return _revalidate(this, cancellationToken);
    }

    /// <summary>
    /// Explicitly stops only the process created by this lease. It rejects shared/reused instances
    /// and any instance with another live lease. Ordinary disposal never stops a process.
    /// </summary>
    public ValueTask<OmniIkShutdownResult> StopOwnedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return _stopOwned(this, cancellationToken);
    }

    internal async ValueTask ReleaseCoreAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _release(this, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            HttpClient.Dispose();
        }
    }

    public ValueTask DisposeAsync() => ReleaseCoreAsync(CancellationToken.None);
}

/// <summary>
/// Owns a local llama-server child selected from a verified runtime bundle. It serializes acquisition across processes,
/// reuses only a verified ledger entry, and blocks on unknown listeners instead of duplicating them.
/// </summary>
public sealed class OmniIkRuntimeSupervisor
{
    private const int MaxBatchTokens = 1024;
    private const int MaxGpuLayers = 512;
    private static readonly string[] HipEnvironmentKeys =
    [
        "HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES", "HSA_VISIBLE_DEVICES", "CUDA_VISIBLE_DEVICES",
        "GPU_DEVICE_ORDINAL", "HSA_OVERRIDE_GFX_VERSION", "HIP_PLATFORM", "HCC_AMDGPU_TARGET"
    ];
    private static readonly string[] VulkanEnvironmentKeys =
    [
        "GGML_VK_VISIBLE_DEVICES", "VK_ICD_FILENAMES", "VK_DRIVER_FILES", "VK_INSTANCE_LAYERS",
        "VK_LAYER_PATH", "VK_ADD_LAYER_PATH", "VK_LOADER_LAYERS_ENABLE", "VK_LOADER_LAYERS_DISABLE",
        "VK_LOADER_DRIVERS_SELECT", "VK_LOADER_DRIVERS_DISABLE", "VK_LOADER_FEATURES"
    ];
    private static readonly string[] AllBackendEnvironmentKeys =
    [
        "CUDA_VISIBLE_DEVICES", "CUDA_DEVICE_ORDER", "HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES",
        "HSA_VISIBLE_DEVICES", "GPU_DEVICE_ORDINAL", "HSA_OVERRIDE_GFX_VERSION", "HIP_PLATFORM",
        "HCC_AMDGPU_TARGET", "GGML_VK_VISIBLE_DEVICES", "VK_ICD_FILENAMES", "VK_DRIVER_FILES",
        "VK_INSTANCE_LAYERS", "VK_LAYER_PATH", "VK_ADD_LAYER_PATH", "VK_LOADER_LAYERS_ENABLE",
        "VK_LOADER_LAYERS_DISABLE", "VK_LOADER_DRIVERS_SELECT", "VK_LOADER_DRIVERS_DISABLE", "VK_LOADER_FEATURES"
    ];
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LocalGates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private readonly IOmniIkRuntimeHost _host;
    private readonly IOmniIkRuntimeDependencyResolver _dependencyResolver;

    public OmniIkRuntimeSupervisor() : this(new SystemOmniIkRuntimeHost(), new SystemOmniIkRuntimeDependencyResolver()) { }

    internal OmniIkRuntimeSupervisor(
        IOmniIkRuntimeHost host,
        IOmniIkRuntimeDependencyResolver? dependencyResolver = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _dependencyResolver = dependencyResolver ?? new SystemOmniIkRuntimeDependencyResolver();
    }

    public async ValueTask<OmniIkRuntimeLease> AcquireAsync(
        OmniIkRuntimeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The checked native bundle is Windows x64 only.");
        }

        var verifiedManifest = await OmniIkRuntimeManifestVerifier.LoadAndVerifyAsync(
            request.RuntimeManifestPath, cancellationToken, request.ExpectedManifestSha256)
            .ConfigureAwait(false);
        ValidateBackendRequest(request, verifiedManifest.Manifest);
        EnsureRuntimeDependenciesAvailable(request, verifiedManifest.Manifest);
        var cudaVisibleOrdinal = ValidateCudaEnvironmentSnapshot(request);
        var cudaEnvironmentSnapshotSha256 = request.CudaEnvironmentSnapshot is { } cudaSnapshot
            ? OmniIkCudaEnvironmentFingerprint.ComputeSha256(cudaSnapshot)
            : null;
        var genericDeviceEnvironmentSnapshotSha256 = ValidateDeviceEnvironmentSnapshot(request);
        if (request.CudaEnvironmentSnapshotSha256 is { } expectedCudaSnapshotHash
            && !string.Equals(expectedCudaSnapshotHash, cudaEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The declared CUDA environment snapshot hash does not match the inventory snapshot.");
        }
        var expectedDeviceEnvironmentSnapshotSha256 = request.Backend == OmniIkComputeBackend.Cuda
            ? cudaEnvironmentSnapshotSha256
            : genericDeviceEnvironmentSnapshotSha256;
        if (request.DeviceEnvironmentSnapshotSha256 is { } expectedDeviceSnapshotHash
            && !string.Equals(expectedDeviceSnapshotHash, expectedDeviceEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The declared backend device-environment hash does not match the exact inventory snapshot.");
        }
        var modelPath = Path.GetFullPath(request.ModelPath);
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("The requested model artifact is not available locally.", modelPath);
        }

        var modelHash = await HashFileAsync(modelPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(modelHash, request.ModelSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The local model artifact hash does not match the requested model identity.");
        }

        var normalizedRequest = request with
        {
            ModelPath = modelPath,
            ModelSha256 = modelHash,
            ExpectedManifestSha256 = verifiedManifest.Manifest.SchemaVersion == 2
                ? verifiedManifest.ManifestSha256
                : request.ExpectedManifestSha256,
            Pooling = request.Operation == OmniIkOperation.Embeddings ? request.Pooling : "none",
            RuntimeConfigurationSha256 = ComputeRuntimeConfigurationSha256(request),
            CudaVisibleOrdinal = cudaVisibleOrdinal,
            CudaMappingVerified = request.Backend == OmniIkComputeBackend.Cuda,
            CudaEnvironmentSnapshotSha256 = cudaEnvironmentSnapshotSha256,
            NativeDeviceOrdinal = request.Backend == OmniIkComputeBackend.Cuda ? cudaVisibleOrdinal : request.NativeDeviceOrdinal,
            NativeDeviceMappingVerified = request.Backend == OmniIkComputeBackend.Cuda || request.NativeDeviceMappingVerified,
            DeviceEnvironmentSnapshotSha256 = expectedDeviceEnvironmentSnapshotSha256
        };
        if (request.RuntimeConfigurationSha256 is { } expectedRuntimeConfiguration
            && !string.Equals(expectedRuntimeConfiguration, normalizedRequest.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The declared runtime configuration hash does not match the effective launch arguments.");
        }
        var runtimeManifestSha256 = verifiedManifest.Manifest.SchemaVersion == 2 ? verifiedManifest.ManifestSha256 : "";
        var configFingerprint = GetConfigFingerprint(verifiedManifest.BundleSha256, normalizedRequest,
            verifiedManifest.Manifest.SourceCommit, verifiedManifest.Manifest.SchemaVersion, runtimeManifestSha256);
        var stateDirectory = Path.GetFullPath(request.StateDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rag", "OmniIk", "leases"));
        Directory.CreateDirectory(stateDirectory);
        var ledgerPath = Path.Combine(stateDirectory, $"port-{request.Port}.json");
        var localGate = LocalGates.GetOrAdd(ledgerPath, static _ => new SemaphoreSlim(1, 1));
        await localGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await using var stateLock = await AcquireProcessLockAsync(Path.Combine(stateDirectory, ".supervisor.lock"), cancellationToken).ConfigureAwait(false);
            await using var processLock = await AcquireProcessLockAsync(ledgerPath + ".lock", cancellationToken).ConfigureAwait(false);

            foreach (var reservationPath in Directory.EnumerateFiles(stateDirectory, "port-*.reserved.json"))
            {
                var pendingReservation = await ReadReservationAsync(reservationPath, cancellationToken).ConfigureAwait(false);
                if (pendingReservation.Port == request.Port
                    || string.Equals(pendingReservation.ConfigFingerprint, configFingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OmniIkRuntimeConflictException("An in-progress or unverifiable process reservation matches this port/model profile. No duplicate was started.");
                }
            }

            foreach (var candidatePath in Directory.EnumerateFiles(stateDirectory, "port-*.json"))
            {
                var candidate = await ReadLedgerAsync(candidatePath, cancellationToken).ConfigureAwait(false);
                if (candidate is null || !string.Equals(candidate.ConfigFingerprint, configFingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var candidateProcess = _host.Inspect(candidate.ProcessId);
                if (candidateProcess is null || candidateProcess.HasExited)
                {
                    File.Delete(candidatePath);
                    continue;
                }

                ValidateLedgerProcess(candidate, candidateProcess, verifiedManifest);
                ValidateLedgerConfiguration(candidate, normalizedRequest, verifiedManifest);
                if (!string.Equals(candidate.Status, "Ready", StringComparison.Ordinal))
                {
                    throw new OmniIkRuntimeConflictException("A live ledger entry for this model profile is not verified ready; no duplicate was started or reused.");
                }

                var leaseId = Guid.NewGuid().ToString("N");
                candidate.Leases = RemoveDeadLeases(candidate.Leases, _host)
                    .Append(new RuntimeLeaseRecord(leaseId, Environment.ProcessId, GetCurrentProcessStartTimeTicks()))
                    .ToList();
                var reuseRequest = normalizedRequest with { Port = candidate.Port };
                try
                {
                    await WaitForReadyAsync(reuseRequest, candidate, verifiedManifest, cancellationToken).ConfigureAwait(false);
                    await WriteLedgerAsync(candidatePath, candidate, cancellationToken).ConfigureAwait(false);
                    normalizedRequest.ProcessStarted?.Invoke(new OmniIkProcessRegistration(candidate.ProcessId,
                        candidate.ProcessStartTimeUtcTicks,
                        OmniIkRuntimeInstanceMode.ReusedShared,
                        OmniIkRuntimeProcessOwnership.SharedRuntime,
                        normalizedRequest.Operation == OmniIkOperation.Embeddings ? "embedding-server" : "generation-server"));
                }
                catch
                {
                    candidate.Leases = candidate.Leases.Where(item => item.LeaseId != leaseId).ToList();
                    await WriteLedgerAsync(candidatePath, candidate, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                return CreateLease(leaseId, candidatePath, candidate, reuseRequest, verifiedManifest,
                    OmniIkRuntimeInstanceMode.ReusedShared, OmniIkRuntimeProcessOwnership.SharedRuntime);
            }

            var ledger = await ReadLedgerAsync(ledgerPath, cancellationToken).ConfigureAwait(false);
            if (ledger is not null)
            {
                var existing = _host.Inspect(ledger.ProcessId);
                if (existing is null || existing.HasExited)
                {
                    File.Delete(ledgerPath);
                    ledger = null;
                }
                else
                {
                    ValidateLedgerProcess(ledger, existing, verifiedManifest);
                    ValidateLedgerConfiguration(ledger, normalizedRequest, verifiedManifest);
                    if (!string.Equals(ledger.Status, "Ready", StringComparison.Ordinal))
                    {
                        throw new OmniIkRuntimeConflictException("A live ledger entry is not verified ready; no duplicate was started or reused.");
                    }

                    if (!string.Equals(ledger.ConfigFingerprint, configFingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new OmniIkRuntimeConflictException("A live managed OmniIk process uses a different model or runtime configuration. Stop only its verified owner or use another port.");
                    }

                    var leaseId = Guid.NewGuid().ToString("N");
                    ledger.Leases = RemoveDeadLeases(ledger.Leases, _host).Append(new RuntimeLeaseRecord(leaseId, Environment.ProcessId, GetCurrentProcessStartTimeTicks())).ToList();
                    await WaitForReadyAsync(normalizedRequest, ledger, verifiedManifest, cancellationToken).ConfigureAwait(false);
                    await WriteLedgerAsync(ledgerPath, ledger, cancellationToken).ConfigureAwait(false);
                    return CreateLease(leaseId, ledgerPath, ledger, normalizedRequest, verifiedManifest,
                        OmniIkRuntimeInstanceMode.ReusedShared, OmniIkRuntimeProcessOwnership.SharedRuntime);
                }
            }

            if (_host.IsPortInUse(request.Port))
            {
                throw new OmniIkRuntimeConflictException($"Loopback port {request.Port} already has a listener without a compatible verifiable OmniIk ledger. No duplicate was started.");
            }

            var alias = $"rag-omniik-{Guid.NewGuid():N}";
            var leaseIdForNew = Guid.NewGuid().ToString("N");
            var reservationPathForNew = Path.Combine(stateDirectory, $"port-{request.Port}.reserved.json");
            var reservation = new RuntimeReservation
            {
                ReservationVersion = 1,
                Port = request.Port,
                ConfigFingerprint = configFingerprint,
                OwnerProcessId = Environment.ProcessId,
                OwnerProcessStartTimeUtcTicks = GetCurrentProcessStartTimeTicks(),
                Status = "Starting"
            };
            await WriteReservationAsync(reservationPathForNew, reservation, createNew: true, CancellationToken.None).ConfigureAwait(false);

            OmniIkProcessSnapshot? started;
            try
            {
                started = _host.Start(verifiedManifest.ExecutablePath, verifiedManifest.RootDirectory,
                    BuildArguments(normalizedRequest, alias, normalizedRequest.DiagnosticLogPath),
                    BuildChildEnvironmentOverrides(normalizedRequest));
            }
            catch (Exception ex)
            {
                // Start can throw after the OS has created a child but before its identity is returned.
                // Keep the durable reservation so a later caller cannot silently start a duplicate.
                throw new OmniIkRuntimeConflictException("Runtime start outcome could not be verified; its reservation was retained.", ex);
            }

            if (started is null)
            {
                if (await TryRemoveNewStartupStateAsync(reservationPathForNew, reservation, ledgerPath, expectedLedger: null).ConfigureAwait(false))
                {
                    throw new OmniIkRuntimeStartupException(
                        OmniIkRuntimeFailurePhase.ProcessStart,
                        cleanupVerified: true,
                        "OmniIk did not create a child process; the startup reservation was removed.");
                }

                throw new OmniIkRuntimeConflictException("OmniIk did not return a child process and startup cleanup could not be verified; its reservation was retained.");
            }

            if (started.HasExited)
            {
                if (TryTerminateOwnProcess(started)
                    && await TryRemoveNewStartupStateAsync(reservationPathForNew, reservation, ledgerPath, expectedLedger: null, expectedChild: started).ConfigureAwait(false))
                {
                    throw new OmniIkRuntimeStartupException(
                        OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse,
                        cleanupVerified: true,
                        "The new OmniIk child exited before registration; its stop and startup-state cleanup were verified.");
                }

                throw new OmniIkRuntimeConflictException("The new OmniIk child exited before registration, but its identity or cleanup could not be verified; startup state was retained.");
            }

            reservation.ChildProcessId = started.ProcessId;
            reservation.ChildProcessStartTimeUtcTicks = started.StartTimeUtcTicks;
            reservation.ChildExecutablePath = started.ExecutablePath;
            reservation.ChildExecutableSha256 = started.ExecutableSha256;
            try
            {
                await WriteReservationAsync(reservationPathForNew, reservation, createNew: false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception reservationWriteFailure)
            {
                if (TryTerminateOwnProcess(started))
                {
                    File.Delete(reservationPathForNew);
                }

                throw new OmniIkRuntimeConflictException("Could not persist the child PID reservation; the child was stopped if its identity remained verifiable.", reservationWriteFailure);
            }

            var executableHash = verifiedManifest.Manifest.BundleFiles.Single(file =>
                string.Equals(file.RelativePath, verifiedManifest.Manifest.NativeExecutableRelativePath, StringComparison.OrdinalIgnoreCase)).Sha256;
            var newLedger = new RuntimeLedger
            {
                LedgerVersion = 1,
                ProcessId = started.ProcessId,
                ProcessStartTimeUtcTicks = started.StartTimeUtcTicks,
                ExecutablePath = verifiedManifest.ExecutablePath,
                ExecutableSha256 = executableHash,
                RuntimeBundleSha256 = verifiedManifest.BundleSha256,
                RuntimeManifestSha256 = runtimeManifestSha256,
                ConfigFingerprint = configFingerprint,
                ModelPath = normalizedRequest.ModelPath,
                ModelSha256 = normalizedRequest.ModelSha256,
                ModelId = normalizedRequest.ModelId,
                ModelRevision = normalizedRequest.ModelRevision,
                Operation = normalizedRequest.Operation,
                Port = normalizedRequest.Port,
                Threads = normalizedRequest.Threads,
                ContextSize = normalizedRequest.ContextSize,
                BatchSize = normalizedRequest.BatchSize,
                MicroBatchSize = normalizedRequest.MicroBatchSize,
                Pooling = normalizedRequest.Pooling,
                EmbeddingNormalize = normalizedRequest.EmbeddingNormalize,
                Backend = normalizedRequest.Backend,
                DeviceIdentity = NormalizeDeviceIdentity(normalizedRequest),
                NativeDeviceSelector = normalizedRequest.NativeDeviceSelector ?? "",
                GpuLayers = normalizedRequest.Backend == OmniIkComputeBackend.Cpu ? 0 : normalizedRequest.GpuLayers,
                RuntimeConfigurationSha256 = normalizedRequest.RuntimeConfigurationSha256 ?? "",
                CudaEnvironmentSnapshot = normalizedRequest.CudaEnvironmentSnapshot,
                CudaVisibleOrdinal = normalizedRequest.CudaVisibleOrdinal,
                CudaMappingVerified = normalizedRequest.CudaMappingVerified,
                CudaEnvironmentSnapshotSha256 = normalizedRequest.CudaEnvironmentSnapshotSha256 ?? "",
                EffectiveCudaEnvironmentSnapshot = GetEffectiveCudaEnvironmentSnapshot(normalizedRequest),
                DeviceEnvironmentSnapshot = normalizedRequest.DeviceEnvironmentSnapshot,
                NativeDeviceOrdinal = normalizedRequest.NativeDeviceOrdinal,
                NativeDeviceMappingVerified = normalizedRequest.NativeDeviceMappingVerified,
                DeviceEnvironmentSnapshotSha256 = normalizedRequest.DeviceEnvironmentSnapshotSha256 ?? "",
                Alias = alias,
                OwnerProcessId = Environment.ProcessId,
                OwnerProcessStartTimeUtcTicks = GetCurrentProcessStartTimeTicks(),
                CreatorLeaseId = leaseIdForNew,
                Status = "Starting",
                Leases = [new RuntimeLeaseRecord(leaseIdForNew, Environment.ProcessId, GetCurrentProcessStartTimeTicks())]
            };

            try
            {
                ValidateLedgerProcess(newLedger, started, verifiedManifest);
                await WriteLedgerAsync(ledgerPath, newLedger, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ledgerWriteFailure)
            {
                if (!TryTerminateOwnProcess(started))
                {
                    newLedger.Status = "Unverified";
                    newLedger.Leases = [];
                    try { await WriteLedgerAsync(ledgerPath, newLedger, CancellationToken.None).ConfigureAwait(false); }
                    catch { /* The reservation remains, preventing a silent duplicate. */ }
                }
                else
                {
                    File.Delete(reservationPathForNew);
                }

                throw new OmniIkRuntimeConflictException("Could not persist the runtime ownership ledger; the new child was stopped if its identity remained verifiable.", ledgerWriteFailure);
            }

            try
            {
                normalizedRequest.ProcessStarted?.Invoke(new OmniIkProcessRegistration(started.ProcessId,
                    started.StartTimeUtcTicks,
                    OmniIkRuntimeInstanceMode.CreatedByRun,
                    OmniIkRuntimeProcessOwnership.OwnedByRun,
                    normalizedRequest.Operation == OmniIkOperation.Embeddings ? "embedding-server" : "generation-server"));
                await WaitForReadyAsync(normalizedRequest, newLedger, verifiedManifest, cancellationToken,
                    normalizedRequest.DiagnosticLogPath, emitStartupFailureSignal: true).ConfigureAwait(false);
                newLedger.Status = "Ready";
                await WriteLedgerAsync(ledgerPath, newLedger, cancellationToken).ConfigureAwait(false);
                File.Delete(reservationPathForNew);
            }
            catch (Exception readinessFailure)
            {
                var startupFailure = readinessFailure as OmniIkRuntimeStartupFailureSignal;
                var stopped = TryTerminateOwnProcess(started);
                var startupStateRemoved = stopped
                    && await TryRemoveNewStartupStateAsync(reservationPathForNew, reservation, ledgerPath, newLedger, started).ConfigureAwait(false);

                if (!stopped)
                {
                    // Keep the process ledger so the next acquisition cannot silently duplicate it.
                    newLedger.Status = "Unverified";
                    newLedger.Leases = [];
                    await WriteLedgerAsync(ledgerPath, newLedger, CancellationToken.None).ConfigureAwait(false);
                }

                if (readinessFailure is not OperationCanceledException
                    && startupFailure is not null
                    && startupStateRemoved)
                {
                    throw new OmniIkRuntimeStartupException(
                        startupFailure.FailurePhase,
                        cleanupVerified: true,
                        "The new OmniIk runtime failed before its first response; process stop and startup-state cleanup were verified.",
                        startupFailure.InnerException);
                }

                var failureToRethrow = startupFailure?.InnerException ?? readinessFailure;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failureToRethrow).Throw();
                throw;
            }

            _host.ReleaseStartHandle(started.ProcessId);

            return CreateLease(leaseIdForNew, ledgerPath, newLedger, normalizedRequest, verifiedManifest,
                OmniIkRuntimeInstanceMode.CreatedByRun, OmniIkRuntimeProcessOwnership.OwnedByRun);
        }
        finally
        {
            localGate.Release();
        }
    }

    private OmniIkRuntimeLease CreateLease(
        string leaseId,
        string ledgerPath,
        RuntimeLedger ledger,
        OmniIkRuntimeRequest request,
        VerifiedOmniIkRuntimeManifest manifest,
        OmniIkRuntimeInstanceMode instanceMode,
        OmniIkRuntimeProcessOwnership ownership)
    {
        var address = new Uri($"http://127.0.0.1:{request.Port}/", UriKind.Absolute);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var httpClient = new HttpClient(handler) { BaseAddress = address, Timeout = request.RequestTimeout };
        var identity = new OmniIkRuntimeIdentity(
            manifest.Manifest.ProductLabel,
            manifest.Manifest.SourceCommit,
            manifest.BundleSha256,
            ledger.ModelId,
            ledger.ModelRevision,
            ledger.ModelSha256,
            ledger.ModelPath,
            ledger.Operation,
            ledger.Backend == OmniIkComputeBackend.Cpu
                ? "CPU"
                : $"{OmniIkRuntimeManifestVerifier.GetBackendManifestName(ledger.Backend)}:{ledger.NativeDeviceSelector}",
            ledger.Threads,
            ledger.ContextSize,
            ledger.BatchSize,
            ledger.MicroBatchSize,
            ledger.Pooling,
            ledger.EmbeddingNormalize,
            ledger.Port,
            ledger.Alias,
            ledger.ProcessId,
            ledger.ProcessStartTimeUtcTicks)
        {
            Backend = ledger.Backend,
            DeviceIdentity = string.IsNullOrWhiteSpace(ledger.DeviceIdentity) ? "CPU" : ledger.DeviceIdentity,
            NativeDeviceSelector = string.IsNullOrWhiteSpace(ledger.NativeDeviceSelector) ? null : ledger.NativeDeviceSelector,
            GpuLayers = ledger.GpuLayers,
            RuntimeConfigurationSha256 = string.IsNullOrWhiteSpace(ledger.RuntimeConfigurationSha256)
                ? ComputeRuntimeConfigurationSha256(request)
                : ledger.RuntimeConfigurationSha256,
            RuntimeManifestSha256 = ledger.RuntimeManifestSha256,
            CudaEnvironmentSnapshot = ledger.CudaEnvironmentSnapshot,
            CudaVisibleOrdinal = ledger.CudaVisibleOrdinal,
            CudaMappingVerified = ledger.CudaMappingVerified,
            CudaEnvironmentSnapshotSha256 = string.IsNullOrWhiteSpace(ledger.CudaEnvironmentSnapshotSha256)
                ? null
                : ledger.CudaEnvironmentSnapshotSha256,
            EffectiveCudaEnvironmentSnapshot = ledger.EffectiveCudaEnvironmentSnapshot,
            DeviceEnvironmentSnapshot = ledger.DeviceEnvironmentSnapshot,
            NativeDeviceOrdinal = ledger.NativeDeviceOrdinal,
            NativeDeviceMappingVerified = ledger.NativeDeviceMappingVerified,
            DeviceEnvironmentSnapshotSha256 = string.IsNullOrWhiteSpace(ledger.DeviceEnvironmentSnapshotSha256)
                ? null
                : ledger.DeviceEnvironmentSnapshotSha256
        };

        return new OmniIkRuntimeLease(
            leaseId,
            ledgerPath,
            manifest.ManifestPath,
            address,
            httpClient,
            ledger.ProcessId,
            instanceMode,
            ownership,
            identity,
            ReleaseLeaseAsync,
            (lease, token) => RevalidateLeaseAsync(lease, request, token),
            StopOwnedLeaseCoreAsync);
    }

    private async ValueTask RevalidateLeaseAsync(
        OmniIkRuntimeLease lease,
        OmniIkRuntimeRequest request,
        CancellationToken cancellationToken)
    {
        var gate = LocalGates.GetOrAdd(lease.LedgerPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stateLock = await AcquireProcessLockAsync(
                Path.Combine(Path.GetDirectoryName(lease.LedgerPath)!, ".supervisor.lock"), cancellationToken).ConfigureAwait(false);
            await using var processLock = await AcquireProcessLockAsync(lease.LedgerPath + ".lock", cancellationToken).ConfigureAwait(false);
            var currentManifest = await OmniIkRuntimeManifestVerifier.LoadAndVerifyAsync(
                lease.ManifestPath, cancellationToken, request.ExpectedManifestSha256).ConfigureAwait(false);
            if (!string.Equals(currentManifest.BundleSha256, lease.Identity.RuntimeBundleSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new OmniIkRuntimeConflictException("The verified runtime bundle changed after acquisition.");
            }

            if (currentManifest.Manifest.SchemaVersion == 2
                && !string.Equals(currentManifest.ManifestSha256, lease.Identity.RuntimeManifestSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new OmniIkRuntimeConflictException("The verified schema-v2 runtime metadata changed after acquisition.");
            }

            var currentModelHash = await HashFileAsync(lease.Identity.ModelPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(currentModelHash, lease.Identity.ModelSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new OmniIkRuntimeConflictException("The model artifact changed after runtime acquisition.");
            }

            var ledger = await ReadLedgerAsync(lease.LedgerPath, cancellationToken).ConfigureAwait(false)
                ?? throw new OmniIkRuntimeConflictException("The process ownership ledger disappeared.");
            ValidateLedgerConfiguration(ledger, RequestFromIdentity(lease.Identity, lease.ManifestPath), currentManifest);
            if (!ledger.Leases.Any(entry => entry.LeaseId == lease.LeaseId))
            {
                throw new OmniIkRuntimeConflictException("The runtime lease is no longer registered.");
            }

            var process = _host.Inspect(lease.ProcessId)
                ?? throw new OmniIkRuntimeConflictException("The managed runtime process is no longer verifiable.");
            ValidateLedgerProcess(ledger, process, currentManifest);
            var probe = await _host.ProbeAsync(lease.BaseAddress, request, ledger.Alias, cancellationToken).ConfigureAwait(false);
            if (probe.State != RuntimeProbeState.Compatible)
            {
                throw new OmniIkRuntimeConflictException(probe.Reason);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static async ValueTask ReleaseLeaseAsync(OmniIkRuntimeLease lease, CancellationToken cancellationToken)
    {
        var gate = LocalGates.GetOrAdd(lease.LedgerPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stateLock = await AcquireProcessLockAsync(
                Path.Combine(Path.GetDirectoryName(lease.LedgerPath)!, ".supervisor.lock"), cancellationToken).ConfigureAwait(false);
            await using var processLock = await AcquireProcessLockAsync(lease.LedgerPath + ".lock", cancellationToken).ConfigureAwait(false);
            var ledger = await ReadLedgerAsync(lease.LedgerPath, cancellationToken).ConfigureAwait(false);
            if (ledger is null)
            {
                return;
            }

            ledger.Leases = ledger.Leases.Where(item => item.LeaseId != lease.LeaseId).ToList();
            await WriteLedgerAsync(lease.LedgerPath, ledger, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async ValueTask<OmniIkShutdownResult> StopOwnedLeaseCoreAsync(
        OmniIkRuntimeLease lease,
        CancellationToken cancellationToken)
    {
        if (lease.InstanceMode != OmniIkRuntimeInstanceMode.CreatedByRun
            || lease.Ownership != OmniIkRuntimeProcessOwnership.OwnedByRun)
        {
            return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedSharedInstance, lease.ProcessId, 0,
                "A reused/shared runtime is never stopped by this lease.");
        }

        var gate = LocalGates.GetOrAdd(lease.LedgerPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stateLock = await AcquireProcessLockAsync(
                Path.Combine(Path.GetDirectoryName(lease.LedgerPath)!, ".supervisor.lock"), cancellationToken).ConfigureAwait(false);
            await using var processLock = await AcquireProcessLockAsync(lease.LedgerPath + ".lock", cancellationToken).ConfigureAwait(false);
            var ledger = await ReadLedgerAsync(lease.LedgerPath, cancellationToken).ConfigureAwait(false);
            if (ledger is null)
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.AlreadyStopped, lease.ProcessId, 0, "No ownership ledger remains.");
            }

            if (ledger.CreatorLeaseId != lease.LeaseId
                || ledger.OwnerProcessId != Environment.ProcessId
                || ledger.ProcessId != lease.ProcessId)
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedNotOwner, lease.ProcessId, ledger.Leases.Count,
                    "The caller does not hold the original creator lease for this process.");
            }

            ledger.Leases = RemoveDeadLeases(ledger.Leases, _host);
            if (!ledger.Leases.Any(active => active.LeaseId == lease.LeaseId))
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedNotOwner, lease.ProcessId, ledger.Leases.Count,
                    "The creator lease is no longer active.");
            }

            if (ledger.Leases.Count != 1 || ledger.Leases[0].LeaseId != lease.LeaseId)
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedOtherLeases, lease.ProcessId, ledger.Leases.Count,
                    "One or more other runtime leases are active; stopping is blocked.");
            }

            await WriteLedgerAsync(lease.LedgerPath, ledger, cancellationToken).ConfigureAwait(false);

            var manifest = await OmniIkRuntimeManifestVerifier.LoadAndVerifyAsync(
                lease.ManifestPath, cancellationToken,
                string.IsNullOrWhiteSpace(lease.Identity.RuntimeManifestSha256) ? null : lease.Identity.RuntimeManifestSha256).ConfigureAwait(false);
            if (manifest.Manifest.SchemaVersion == 2
                && !string.Equals(manifest.ManifestSha256, lease.Identity.RuntimeManifestSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedIdentityChanged, lease.ProcessId, ledger.Leases.Count,
                    "The verified schema-v2 runtime metadata no longer matches the acquired identity.");
            }
            // The ledger's process executable and hash are also compared against the acquired public identity.
            var process = _host.Inspect(lease.ProcessId);
            if (process is null || process.HasExited)
            {
                File.Delete(lease.LedgerPath);
                return new OmniIkShutdownResult(OmniIkShutdownStatus.AlreadyStopped, lease.ProcessId, 0, "The owned runtime has already exited.");
            }

            try
            {
                ValidateLedgerProcess(ledger, process, manifest);
                var request = RequestFromIdentity(lease.Identity, manifest.ManifestPath);
                ValidateBackendRequest(request, manifest.Manifest);
                EnsureRuntimeDependenciesAvailable(request, manifest.Manifest);
                ValidateLedgerConfiguration(ledger, request, manifest);
                if (process.StartTimeUtcTicks != lease.Identity.ProcessStartTimeUtcTicks
                    || ledger.OwnerProcessStartTimeUtcTicks != GetCurrentProcessStartTimeTicks()
                    || !string.Equals(ledger.ConfigFingerprint,
                        GetConfigFingerprint(manifest.BundleSha256, request, manifest.Manifest.SourceCommit,
                            manifest.Manifest.SchemaVersion, manifest.Manifest.SchemaVersion == 2 ? manifest.ManifestSha256 : ""),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedIdentityChanged, lease.ProcessId, ledger.Leases.Count,
                        "The PID, start time, executable, model, or runtime configuration no longer matches the creator lease.");
                }

                var probe = await _host.ProbeAsync(lease.BaseAddress, request, ledger.Alias, cancellationToken).ConfigureAwait(false);
                if (probe.State != RuntimeProbeState.Compatible)
                {
                    return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedIdentityChanged, lease.ProcessId, ledger.Leases.Count,
                        "The local API no longer reports the exact process/model/capability identity; no process was stopped.");
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or OmniIkRuntimeConflictException or IOException)
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedIdentityChanged, lease.ProcessId, ledger.Leases.Count,
                    "Runtime identity verification failed; no process was stopped.");
            }

            try
            {
                _host.Terminate(process);
            }
            catch (OmniIkRuntimeConflictException)
            {
                return new OmniIkShutdownResult(OmniIkShutdownStatus.RejectedIdentityChanged, lease.ProcessId, ledger.Leases.Count,
                    "The PID changed or became unverifiable at the final termination boundary; no process was stopped.");
            }
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var after = _host.Inspect(lease.ProcessId);
                if (after is null || after.HasExited)
                {
                    File.Delete(lease.LedgerPath);
                    return new OmniIkShutdownResult(OmniIkShutdownStatus.Stopped, lease.ProcessId, 0,
                        "The verified owned process exited; its ledger was removed.");
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }

            return new OmniIkShutdownResult(OmniIkShutdownStatus.TimedOut, lease.ProcessId, 1,
                "The verified owned process did not exit before the shutdown timeout.");
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task WaitForReadyAsync(
        OmniIkRuntimeRequest request,
        RuntimeLedger ledger,
        VerifiedOmniIkRuntimeManifest manifest,
        CancellationToken cancellationToken,
        string? diagnosticLogPath = null,
        bool emitStartupFailureSignal = false)
    {
        var endpoint = new Uri($"http://127.0.0.1:{request.Port}/", UriKind.Absolute);
        var deadline = DateTime.UtcNow + request.StartupTimeout;
        RuntimeProbeResult last = new(RuntimeProbeState.NotReady, "Runtime has not reported readiness.");
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var process = _host.Inspect(ledger.ProcessId);
            if (process is null)
            {
                var failure = new OmniIkRuntimeConflictException("The managed runtime process exited while waiting for readiness.");
                if (emitStartupFailureSignal)
                {
                    throw new OmniIkRuntimeStartupFailureSignal(
                        OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse, failure);
                }

                throw failure;
            }

            if (process.HasExited)
            {
                var exitCode = process.ExitCode is { } code ? $" (exit code {code})" : " (exit code unavailable)";
                var logTail = ReadDiagnosticLogTail(diagnosticLogPath);
                var output = string.Join(Environment.NewLine, new[] { process.DiagnosticText, logTail }
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
                var diagnostics = string.IsNullOrWhiteSpace(output) ? string.Empty : $" Native output/log tail: {output}";
                var failure = new OmniIkRuntimeConflictException($"The managed runtime process exited while waiting for readiness{exitCode}.{diagnostics}");
                if (emitStartupFailureSignal)
                {
                    throw new OmniIkRuntimeStartupFailureSignal(
                        OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse, failure);
                }

                throw failure;
            }

            ValidateLedgerProcess(ledger, process, manifest);
            try
            {
                last = await _host.ProbeAsync(endpoint, request, ledger.Alias, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (emitStartupFailureSignal)
            {
                throw new OmniIkRuntimeStartupFailureSignal(
                    OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse, exception);
            }

            if (last.State == RuntimeProbeState.Compatible)
            {
                return;
            }

            if (last.State == RuntimeProbeState.Incompatible)
            {
                var failure = new OmniIkRuntimeConflictException(last.Reason);
                if (emitStartupFailureSignal)
                {
                    throw new OmniIkRuntimeStartupFailureSignal(
                        OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse, failure);
                }

                throw failure;
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        var timeoutLogTail = ReadDiagnosticLogTail(diagnosticLogPath);
        var timeoutDiagnostics = string.IsNullOrWhiteSpace(timeoutLogTail) ? string.Empty : $" Native log tail: {timeoutLogTail}";
        var timeout = new TimeoutException($"OmniIk did not become ready within {request.StartupTimeout}. Last status: {last.Reason}.{timeoutDiagnostics}");
        if (emitStartupFailureSignal)
        {
            throw new OmniIkRuntimeStartupFailureSignal(
                OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse, timeout);
        }

        throw timeout;
    }

    private static async ValueTask<bool> TryRemoveNewStartupStateAsync(
        string reservationPath,
        RuntimeReservation expectedReservation,
        string ledgerPath,
        RuntimeLedger? expectedLedger,
        OmniIkProcessSnapshot? expectedChild = null)
    {
        try
        {
            if (File.Exists(ledgerPath))
            {
                if (expectedLedger is null || IsReparsePoint(ledgerPath))
                {
                    return false;
                }

                var currentLedger = await ReadLedgerAsync(ledgerPath, CancellationToken.None).ConfigureAwait(false);
                if (currentLedger is null
                    || currentLedger.ProcessId != expectedLedger.ProcessId
                    || currentLedger.ProcessStartTimeUtcTicks != expectedLedger.ProcessStartTimeUtcTicks
                    || currentLedger.Port != expectedLedger.Port
                    || currentLedger.OwnerProcessId != expectedLedger.OwnerProcessId
                    || currentLedger.OwnerProcessStartTimeUtcTicks != expectedLedger.OwnerProcessStartTimeUtcTicks
                    || currentLedger.CreatorLeaseId != expectedLedger.CreatorLeaseId
                    || !string.Equals(currentLedger.RuntimeManifestSha256, expectedLedger.RuntimeManifestSha256, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(currentLedger.ConfigFingerprint, expectedLedger.ConfigFingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                File.Delete(ledgerPath);
            }
            else if (expectedLedger is not null)
            {
                return false;
            }

            if (!File.Exists(reservationPath) || IsReparsePoint(reservationPath))
            {
                return false;
            }

            var currentReservation = await ReadReservationAsync(reservationPath, CancellationToken.None).ConfigureAwait(false);
            if (currentReservation.Port != expectedReservation.Port
                || currentReservation.OwnerProcessId != expectedReservation.OwnerProcessId
                || currentReservation.OwnerProcessStartTimeUtcTicks != expectedReservation.OwnerProcessStartTimeUtcTicks
                || !string.Equals(currentReservation.ConfigFingerprint, expectedReservation.ConfigFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (expectedChild is null)
            {
                if (currentReservation.ChildProcessId != 0)
                {
                    return false;
                }
            }
            else if (expectedReservation.ChildProcessId == 0)
            {
                // The child exited between Start and the durable child-identity update. The
                // retained Start snapshot still proves ownership; the reservation remains the
                // original empty-child reservation and is removed only after that handle verifies stop.
                if (currentReservation.ChildProcessId != 0)
                {
                    return false;
                }
            }
            else if (currentReservation.ChildProcessId != expectedChild.ProcessId
                || currentReservation.ChildProcessStartTimeUtcTicks != expectedChild.StartTimeUtcTicks
                || !PathEquals(currentReservation.ChildExecutablePath, expectedChild.ExecutablePath)
                || !string.Equals(currentReservation.ChildExecutableSha256, expectedChild.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            File.Delete(reservationPath);
            return !File.Exists(ledgerPath) && !File.Exists(reservationPath);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static async ValueTask<RuntimeLedger?> ReadLedgerAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, useAsync: true);
        return await JsonSerializer.DeserializeAsync<RuntimeLedger>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("OmniIk process ownership ledger is invalid JSON.");
    }

    private static async ValueTask<RuntimeReservation> ReadReservationAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, useAsync: true);
        return await JsonSerializer.DeserializeAsync<RuntimeReservation>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("OmniIk startup reservation is invalid JSON.");
    }

    private static async ValueTask WriteReservationAsync(
        string path,
        RuntimeReservation reservation,
        bool createNew,
        CancellationToken cancellationToken)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, reservation, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (createNew)
            {
                File.Move(tempPath, path);
            }
            else
            {
                File.Move(tempPath, path, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static async ValueTask WriteLedgerAsync(string path, RuntimeLedger ledger, CancellationToken cancellationToken)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, ledger, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private bool TryTerminateOwnProcess(OmniIkProcessSnapshot process)
    {
        try
        {
            _host.Terminate(process);
            var after = _host.Inspect(process.ProcessId);
            return after is null || after.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static async ValueTask<FileStream> AcquireProcessLockAsync(string lockPath, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous);
            }
            catch (IOException)
            {
                await Task.Delay(40, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new TimeoutException("Timed out while waiting for the OmniIk cross-process acquisition lock.");
    }

    internal static IReadOnlyList<string> BuildArguments(OmniIkRuntimeRequest request, string alias, string? diagnosticLogPath = null)
    {
        var arguments = new List<string>
        {
            "--host", "127.0.0.1",
            "--port", request.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--model", request.ModelPath,
            "--alias", alias,
            "--threads", request.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--threads-batch", request.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--ctx-size", request.ContextSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--batch-size", request.BatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--ubatch-size", request.MicroBatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        if (request.Backend != OmniIkComputeBackend.Cpu)
        {
            arguments.Add("--device");
            arguments.Add(request.NativeDeviceSelector!);
        }

        arguments.Add("--gpu-layers");
        arguments.Add((request.Backend == OmniIkComputeBackend.Cpu ? 0 : request.GpuLayers)
            .ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("--no-kv-offload");
        if (request.Backend != OmniIkComputeBackend.Cpu)
        {
            // Schema-v2 is pinned to the merged source that exposes GET /memory. Readiness
            // verification uses it to reject --device tokens silently ignored by the server.
            arguments.Add("--memory");
        }

        if (string.IsNullOrWhiteSpace(diagnosticLogPath))
        {
            arguments.Add("--log-disable");
        }
        else
        {
            var fullLogPath = Path.GetFullPath(diagnosticLogPath);
            var logDirectory = Path.GetDirectoryName(fullLogPath)
                ?? throw new ArgumentException("The runtime diagnostic log path must have a parent directory.", nameof(diagnosticLogPath));
            Directory.CreateDirectory(logDirectory);
            arguments.Add("--log-file");
            arguments.Add(fullLogPath);
        }

        if (request.Operation == OmniIkOperation.Embeddings)
        {
            arguments.Add("--embeddings");
            arguments.Add("--pooling");
            arguments.Add(request.Pooling);
            arguments.Add("--embd-normalize");
            arguments.Add(request.EmbeddingNormalize.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            // Generation is a distinct verified runtime profile: render model Jinja templates,
            // default reasoning off (per-request boolean may explicitly override it), and reject
            // rather than silently shift/truncate prompts or output when the slot context fills.
            arguments.Add("--parallel");
            arguments.Add("1");
            arguments.Add("--jinja");
            arguments.Add("--reasoning");
            arguments.Add("off");
            arguments.Add("--no-context-shift");
        }

        return arguments;
    }

    internal static string GetConfigFingerprint(
        string bundleSha256,
        OmniIkRuntimeRequest request,
        string sourceCommit,
        int manifestSchemaVersion = 1,
        string? runtimeManifestSha256 = null)
    {
        if (manifestSchemaVersion is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(manifestSchemaVersion));
        }

        if (manifestSchemaVersion == 2 && !OmniIkRuntimeManifestVerifier.IsSha256(runtimeManifestSha256, 64))
        {
            throw new InvalidDataException("A schema-v2 runtime identity requires the verified manifest-byte SHA-256.");
        }

        var legacyStable = string.Join('\n',
            bundleSha256.ToUpperInvariant(),
            Path.GetFullPath(request.ModelPath).ToUpperInvariant(),
            request.ModelSha256.ToUpperInvariant(),
            request.ModelId,
            request.ModelRevision,
            request.Operation.ToString(),
            request.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.ContextSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.BatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.MicroBatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.Operation == OmniIkOperation.Embeddings ? request.Pooling : "none",
            request.Operation == OmniIkOperation.Embeddings ? request.EmbeddingNormalize.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none",
            "127.0.0.1",
            request.Operation == OmniIkOperation.Generation
                ? "cpu-build;device-selector=omitted;gpu-layers=0;no-kv-offload;parallel=1;jinja=on;reasoning=off;context-shift=off"
                : "cpu-build;device-selector=omitted;gpu-layers=0;no-kv-offload");

        if (manifestSchemaVersion == 1 && IsLegacyCpuIdentity(request))
        {
            // Keep the v1 CPU profile's canonical bytes unchanged so existing ledgers and shared
            // leases continue to match the pinned CPU bundle.
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacyStable)));
        }

        var strictStable = string.Join('\n',
            "omniik-runtime-instance-v2",
            manifestSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            manifestSchemaVersion == 2 ? runtimeManifestSha256!.ToUpperInvariant() : "",
            sourceCommit.ToLowerInvariant(),
            legacyStable,
            request.Backend.ToString().ToUpperInvariant(),
            NormalizeDeviceIdentity(request),
            request.NativeDeviceSelector ?? "",
            request.Backend == OmniIkComputeBackend.Cpu ? "0" : request.GpuLayers.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.RuntimeConfigurationSha256 ?? "",
            request.DeviceEnvironmentSnapshotSha256 ?? request.CudaEnvironmentSnapshotSha256 ?? "",
            request.NativeDeviceOrdinal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            request.NativeDeviceMappingVerified ? "mapped" : "unmapped");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(strictStable)));
    }

    public static string ComputeRuntimeConfigurationSha256(OmniIkRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateBackendRequestShape(request);
        var arguments = BuildArguments(request, "runtime-fingerprint");
        var stable = new List<string> { "omniik-runtime-configuration-v1" };
        var skipNext = false;
        foreach (var argument in arguments)
        {
            if (skipNext)
            {
                skipNext = false;
                continue;
            }

            if (argument is "--host" or "--port" or "--model" or "--alias" or "--log-file")
            {
                skipNext = true;
                continue;
            }

            if (argument == "--log-disable")
            {
                continue;
            }

            stable.Add(argument);
        }

        if (request.Backend == OmniIkComputeBackend.Cuda)
        {
            var effectiveSnapshot = GetEffectiveCudaEnvironmentSnapshot(request)!;
            stable.Add("CUDA_VISIBLE_DEVICES");
            stable.Add(effectiveSnapshot.CudaVisibleDevicesWasSet ? effectiveSnapshot.CudaVisibleDevicesValue ?? "<null>" : "<unset>");
            stable.Add("CUDA_DEVICE_ORDER");
            stable.Add(effectiveSnapshot.CudaDeviceOrderWasSet ? effectiveSnapshot.CudaDeviceOrderValue ?? "<null>" : "<unset>");
        }
        else if (request.Backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan)
        {
            var snapshot = request.DeviceEnvironmentSnapshot!;
            stable.AddRange(OmniIkBackendEnvironmentFingerprint.GetCanonicalFields(snapshot));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', stable))));
    }

    private static void ValidateRequest(OmniIkRuntimeRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.RuntimeManifestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModelPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModelRevision);
        ValidateBackendRequestShape(request);
        if (request.ModelSha256.Length != 64 || request.ModelSha256.Any(ch => !Uri.IsHexDigit(ch)))
        {
            throw new ArgumentException("ModelSha256 must be a 64-character SHA-256 hex string.", nameof(request));
        }

        if (request.RuntimeConfigurationSha256 is { } runtimeConfigurationSha256
            && (runtimeConfigurationSha256.Length != 64 || runtimeConfigurationSha256.Any(ch => !Uri.IsHexDigit(ch))))
        {
            throw new ArgumentException("RuntimeConfigurationSha256 must be null or a 64-character SHA-256 hex string.", nameof(request));
        }

        if (request.Port is < 1024 or > 65535 || request.Port == 5079)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Use a non-privileged local port other than the protected RAG port 5079.");
        }

        if (request.Threads is < 1 or > 32 || request.ContextSize is < 128 or > 16384
            || request.BatchSize is < 1 or > MaxBatchTokens || request.MicroBatchSize is < 1 or > MaxBatchTokens
            || request.MicroBatchSize > request.BatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "CPU threads, context, and batch sizes are outside the supported bounded range.");
        }

        if (request.StartupTimeout < TimeSpan.FromSeconds(5) || request.StartupTimeout > TimeSpan.FromMinutes(5)
            || request.RequestTimeout < TimeSpan.FromSeconds(5) || request.RequestTimeout > TimeSpan.FromMinutes(15))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Startup and request timeouts must remain bounded.");
        }

        if (request.Operation == OmniIkOperation.Embeddings
            && request.Pooling is not ("mean" or "cls" or "last"))
        {
            throw new ArgumentException("Embeddings require an explicitly supported pooled output: mean, cls, or last.", nameof(request));
        }

        if (request.EmbeddingNormalize is < -1 or > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The embedding normalization value is outside the supported llama-server range.");
        }
    }

    private static void ValidateBackendRequest(OmniIkRuntimeRequest request, OmniIkRuntimeManifest manifest)
    {
        if (request.Backend == OmniIkComputeBackend.Cpu)
        {
            if (manifest.SchemaVersion == 1)
            {
                if (!manifest.CpuOnly)
                {
                    throw new InvalidDataException("The schema-v1 runtime must remain explicitly CPU-only.");
                }

                return;
            }

            if (manifest.SchemaVersion != 2
                || !manifest.EnabledBackends.Contains("CPU", StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The verified schema-v2 runtime does not enable its declared CPU backend.");
            }

            ValidateHostCpuFeatures(manifest.CpuRequiredFeatures, "schema-v2 CPU runtime");
            return;
        }

        var backendName = OmniIkRuntimeManifestVerifier.GetBackendManifestName(request.Backend);
        if (manifest.SchemaVersion != 2
            || manifest.CpuOnly
            || !manifest.EnabledBackends.Contains(backendName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The verified runtime manifest does not enable the requested {backendName} backend.");
        }

        ValidateHostCpuFeatures(manifest.CpuRequiredFeatures, "GPU bundle's retained CPU code");
    }

    private static void ValidateHostCpuFeatures(OmniIkCpuInstructionSet requiredCpuFeatures, string description)
    {
        var availableCpuFeatures = OmniIkCpuInstructionSetDetector.GetAvailable();
        if (requiredCpuFeatures == OmniIkCpuInstructionSet.None
            || (availableCpuFeatures & requiredCpuFeatures) != requiredCpuFeatures)
        {
            throw new InvalidDataException($"The {description} requires {requiredCpuFeatures}, but the host reports {availableCpuFeatures}.");
        }
    }

    private void EnsureRuntimeDependenciesAvailable(OmniIkRuntimeRequest request, OmniIkRuntimeManifest manifest)
        => EnsureRuntimeDependenciesAvailable(request, manifest, _dependencyResolver);

    internal static void EnsureRuntimeDependenciesAvailableForTesting(
        OmniIkRuntimeRequest request,
        OmniIkRuntimeManifest manifest,
        IOmniIkRuntimeDependencyResolver dependencyResolver)
        => EnsureRuntimeDependenciesAvailable(request, manifest, dependencyResolver);

    private static void EnsureRuntimeDependenciesAvailable(
        OmniIkRuntimeRequest request,
        OmniIkRuntimeManifest manifest,
        IOmniIkRuntimeDependencyResolver dependencyResolver)
    {
        if (manifest.SchemaVersion == 1)
        {
            return;
        }

        var backendNames = request.Backend == OmniIkComputeBackend.Cpu
            ? new HashSet<string>(["CPU"], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(["CPU", OmniIkRuntimeManifestVerifier.GetBackendManifestName(request.Backend)], StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in manifest.RuntimeDependencies.Where(dependency =>
                     dependency.Kind == OmniIkRuntimeDependencyKind.External
                     && backendNames.Contains(dependency.Backend)))
        {
            if (!dependencyResolver.TryResolve(dependency.Name, out var resolvedPath))
            {
                throw new InvalidDataException($"The required {dependency.Backend} runtime/driver dependency '{dependency.Name}' is not available. No native process was started.");
            }

            if (dependency.MinimumVersion is { } minimumText)
            {
                var minimumVersion = Version.Parse(minimumText);
                var actualText = System.Diagnostics.FileVersionInfo.GetVersionInfo(resolvedPath).FileVersion;
                if (!Version.TryParse(actualText, out var actualVersion) || actualVersion < minimumVersion)
                {
                    throw new InvalidDataException($"The required {dependency.Backend} runtime/driver dependency '{dependency.Name}' is older than the manifest minimum or has no verifiable file version.");
                }
            }
        }
    }

    private static void ValidateBackendRequestShape(OmniIkRuntimeRequest request)
    {
        if (!Enum.IsDefined(request.Backend))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The requested compute backend is not recognized.");
        }

        if (request.Backend == OmniIkComputeBackend.Cpu)
        {
            if (request.GpuLayers != 0 || !string.IsNullOrWhiteSpace(request.NativeDeviceSelector))
            {
                throw new ArgumentException("CPU requests require zero GPU layers and must omit the native device selector.", nameof(request));
            }

            if (request.CudaEnvironmentSnapshot is not null
                || request.CudaVisibleOrdinal is not null
                || request.CudaMappingVerified
                || request.CudaEnvironmentSnapshotSha256 is not null
                || request.DeviceEnvironmentSnapshot is not null
                || request.NativeDeviceOrdinal is not null
                || request.NativeDeviceMappingVerified
                || request.DeviceEnvironmentSnapshotSha256 is not null)
            {
                throw new ArgumentException("CPU requests cannot carry GPU device-mapping or visibility evidence.", nameof(request));
            }

            if (request.DeviceIdentity is { } cpuIdentity
                && (string.IsNullOrWhiteSpace(cpuIdentity) || cpuIdentity.Length > 256 || cpuIdentity.Any(char.IsControl)))
            {
                throw new ArgumentException("An explicit CPU device identity must be a non-empty stable identifier of at most 256 characters.", nameof(request));
            }

            return;
        }

        if (request.GpuLayers is < 1 or > MaxGpuLayers)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"GPU requests require an explicit layer count from 1 to {MaxGpuLayers}; implicit full offload is disabled.");
        }

        if (string.IsNullOrWhiteSpace(request.DeviceIdentity)
            || request.DeviceIdentity.Length > 256
            || request.DeviceIdentity.Any(char.IsControl)
            || string.Equals(request.DeviceIdentity, "CPU", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("GPU requests require a stable non-CPU device identity.", nameof(request));
        }

        var selector = request.NativeDeviceSelector;
        if (string.IsNullOrWhiteSpace(selector)
            || selector.Length > 128
            || selector.Any(char.IsControl)
            || selector.Any(char.IsWhiteSpace)
            || selector.Contains(',', StringComparison.Ordinal))
        {
            throw new ArgumentException("GPU requests require one exact native device selector token from the verified backend inventory.", nameof(request));
        }

        if (request.Backend == OmniIkComputeBackend.Cuda)
        {
            var snapshot = request.CudaEnvironmentSnapshot;
            if (snapshot is null
                || (!snapshot.CudaVisibleDevicesWasSet && snapshot.CudaVisibleDevicesValue is not null)
                || (snapshot.CudaVisibleDevicesWasSet && snapshot.CudaVisibleDevicesValue is null)
                || (!snapshot.CudaDeviceOrderWasSet && snapshot.CudaDeviceOrderValue is not null)
                || (snapshot.CudaDeviceOrderWasSet && snapshot.CudaDeviceOrderValue is null)
                || (snapshot.CudaVisibleDevicesValue?.Any(char.IsControl) ?? false)
                || (snapshot.CudaVisibleDevicesValue?.Length > 8192)
                || (snapshot.CudaDeviceOrderValue?.Any(char.IsControl) ?? false)
                || (snapshot.CudaDeviceOrderValue?.Length > 128)
                || (request.CudaEnvironmentSnapshotSha256 is { } snapshotSha256
                    && (snapshotSha256.Length != 64 || snapshotSha256.Any(ch => !Uri.IsHexDigit(ch))))
                || (request.CudaVisibleOrdinal is < 0)
                || (request.NativeDeviceOrdinal is < 0)
                || request.CudaVisibleOrdinal is null
                || request.DeviceEnvironmentSnapshot is not null
                || !request.CudaMappingVerified
                || !request.NativeDeviceMappingVerified
                || request.NativeDeviceOrdinal != request.CudaVisibleOrdinal
                || request.DeviceEnvironmentSnapshotSha256 is null
                || request.CudaEnvironmentSnapshotSha256 is null
                || !string.Equals(request.DeviceEnvironmentSnapshotSha256, request.CudaEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("CUDA requests require a coherent exact visibility snapshot and verified UUID-to-native-ordinal evidence.", nameof(request));
            }

            if (!snapshot.CudaVisibleDevicesWasSet
                && (!IsFullCudaUuid(request.DeviceIdentity!) || !string.Equals(selector, "CUDA0", StringComparison.Ordinal)))
            {
                throw new ArgumentException("When CUDA_VISIBLE_DEVICES was unset, the child may expose only the selected full GPU UUID, which must map to native selector CUDA0.", nameof(request));
            }
        }
        else
        {
            if (request.CudaEnvironmentSnapshot is not null
                || request.CudaVisibleOrdinal is not null
                || request.CudaMappingVerified
                || request.CudaEnvironmentSnapshotSha256 is not null)
            {
                throw new ArgumentException("CUDA visibility evidence is only valid for a CUDA request.", nameof(request));
            }

            if (request.Backend is not (OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan))
            {
                throw new ArgumentException("The requested GPU backend is not supported by this supervisor.", nameof(request));
            }

            if (request.NativeDeviceOrdinal is null or < 0
                || !request.NativeDeviceMappingVerified
                || request.DeviceEnvironmentSnapshot is null
                || string.IsNullOrWhiteSpace(request.DeviceEnvironmentSnapshotSha256)
                || request.DeviceEnvironmentSnapshotSha256.Length != 64
                || request.DeviceEnvironmentSnapshotSha256.Any(ch => !Uri.IsHexDigit(ch)))
            {
                throw new ArgumentException("ROCm/HIP and Vulkan require exact backend-environment snapshots and verified stable-device-to-native-ordinal evidence.", nameof(request));
            }
        }
    }

    private static string? ValidateDeviceEnvironmentSnapshot(OmniIkRuntimeRequest request)
    {
        if (request.Backend is OmniIkComputeBackend.Cpu)
        {
            return null;
        }

        if (request.Backend == OmniIkComputeBackend.Cuda)
        {
            if (request.DeviceEnvironmentSnapshot is not null)
            {
                throw new InvalidDataException("CUDA uses its dedicated visibility/order snapshot; a generic device-environment snapshot is not accepted.");
            }

            var hash = OmniIkCudaEnvironmentFingerprint.ComputeSha256(request.CudaEnvironmentSnapshot!);
            if (!string.Equals(hash, request.DeviceEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The generic CUDA mapping hash must equal the dedicated CUDA visibility snapshot hash.");
            }

            return null;
        }

        var snapshot = request.DeviceEnvironmentSnapshot
            ?? throw new InvalidDataException("The backend device-environment snapshot is required before a HIP/Vulkan process can start.");
        var expectedKeys = request.Backend == OmniIkComputeBackend.HipBlas ? HipEnvironmentKeys : VulkanEnvironmentKeys;
        _ = OmniIkBackendEnvironmentFingerprint.GetCanonicalFields(snapshot);
        if (snapshot.Variables.Count != expectedKeys.Length
            || !expectedKeys.Order(StringComparer.Ordinal).SequenceEqual(
                snapshot.Variables.Select(item => item.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            throw new InvalidDataException("The backend environment snapshot must include every allowlisted variable exactly once, including variables that were unset.");
        }

        foreach (var item in snapshot.Variables)
        {
            if ((item.WasSet != (item.Value is not null))
                || (item.Value?.Length > 8192)
                || (item.Value?.Any(char.IsControl) ?? false))
            {
                throw new InvalidDataException("The backend environment snapshot has inconsistent presence, an overlong value, or control characters.");
            }

            var actualValue = Environment.GetEnvironmentVariable(item.Name);
            if ((actualValue is not null) != item.WasSet || !string.Equals(actualValue, item.Value, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"The current {item.Name} value differs from the device-inventory environment snapshot; no GPU process was started.");
            }
        }

        var disabledMask = request.Backend == OmniIkComputeBackend.HipBlas
            ? new[] { "HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES", "HSA_VISIBLE_DEVICES", "CUDA_VISIBLE_DEVICES", "GPU_DEVICE_ORDINAL" }
            : new[] { "GGML_VK_VISIBLE_DEVICES" };
        if (snapshot.Variables.Any(item => disabledMask.Contains(item.Name, StringComparer.Ordinal)
                && item.WasSet && string.IsNullOrWhiteSpace(item.Value)))
        {
            throw new InvalidDataException("The captured backend visibility mask is present but empty, so no selected GPU is visible.");
        }

        var ordinal = request.NativeDeviceOrdinal!.Value;
        var requiredNativeSelector = request.Backend == OmniIkComputeBackend.HipBlas ? $"ROCm{ordinal}" : $"Vulkan{ordinal}";
        if (!request.NativeDeviceMappingVerified
            || !string.Equals(request.NativeDeviceSelector, requiredNativeSelector, StringComparison.Ordinal)
            || !string.Equals(request.DeviceEnvironmentSnapshotSha256, OmniIkBackendEnvironmentFingerprint.ComputeSha256(snapshot), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The native selector, ordinal, and stable-device mapping do not match the exact backend environment snapshot.");
        }

        return OmniIkBackendEnvironmentFingerprint.ComputeSha256(snapshot);
    }

    private static int? ValidateCudaEnvironmentSnapshot(OmniIkRuntimeRequest request)
    {
        if (request.Backend != OmniIkComputeBackend.Cuda)
        {
            return null;
        }

        var snapshot = request.CudaEnvironmentSnapshot!;
        var actualVisibleDevices = Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES");
        var actualDeviceOrder = Environment.GetEnvironmentVariable("CUDA_DEVICE_ORDER");
        if ((actualVisibleDevices is not null) != snapshot.CudaVisibleDevicesWasSet
            || !string.Equals(actualVisibleDevices, snapshot.CudaVisibleDevicesValue, StringComparison.Ordinal)
            || (actualDeviceOrder is not null) != snapshot.CudaDeviceOrderWasSet
            || !string.Equals(actualDeviceOrder, snapshot.CudaDeviceOrderValue, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The CUDA visibility/order environment changed since device inventory; no GPU process was started.");
        }

        if (snapshot.CudaVisibleDevicesWasSet && string.IsNullOrEmpty(snapshot.CudaVisibleDevicesValue))
        {
            throw new InvalidDataException("CUDA_VISIBLE_DEVICES is present but empty, so no CUDA device is visible. No process was started.");
        }

        var actualSnapshotSha256 = OmniIkCudaEnvironmentFingerprint.ComputeSha256(snapshot);
        if (request.CudaEnvironmentSnapshotSha256 is { } expectedSnapshotSha256
            && !string.Equals(actualSnapshotSha256, expectedSnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The CUDA inventory mapping hash does not match the exact inherited visibility/order snapshot.");
        }

        if (!snapshot.CudaVisibleDevicesWasSet)
        {
            if (!IsFullCudaUuid(request.DeviceIdentity)
                || !string.Equals(request.NativeDeviceSelector, "CUDA0", StringComparison.Ordinal)
                || request.CudaVisibleOrdinal is { } explicitOrdinal && explicitOrdinal != 0)
            {
                throw new InvalidDataException("With no inherited CUDA mask, the child UUID mask must map the selected full UUID to native CUDA0.");
            }

            return 0;
        }

        var visibleTokens = snapshot.CudaVisibleDevicesValue!.Split(',');
        if (visibleTokens.Any(token => string.IsNullOrWhiteSpace(token)
                || !string.Equals(token, token.Trim(), StringComparison.Ordinal)
                || token.Equals("-1", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("CUDA_VISIBLE_DEVICES contains an empty, padded, or explicit no-device token; a GPU mapping cannot be established safely.");
        }

        var uuidTokens = visibleTokens.Where(token => token.StartsWith("GPU-", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (uuidTokens.Length > 0)
        {
            if (uuidTokens.Length != visibleTokens.Length || uuidTokens.Any(token => !IsFullCudaUuid(token)))
            {
                throw new InvalidDataException("CUDA_VISIBLE_DEVICES mixes or abbreviates GPU UUIDs; the selected UUID-to-ordinal mapping cannot be proven safely.");
            }

            var visibleOrdinal = Array.FindIndex(uuidTokens,
                uuid => uuid.Equals(request.DeviceIdentity, StringComparison.OrdinalIgnoreCase));
            if (visibleOrdinal < 0
                || !string.Equals(request.NativeDeviceSelector, $"CUDA{visibleOrdinal}", StringComparison.Ordinal)
                || (request.CudaVisibleOrdinal is { } explicitOrdinal && explicitOrdinal != visibleOrdinal))
            {
                throw new InvalidDataException("The selected CUDA UUID is outside the inherited mask or does not map to the requested visible CUDA ordinal.");
            }

            return visibleOrdinal;
        }

        if (!request.CudaMappingVerified
            || request.CudaVisibleOrdinal is not { } inventoryOrdinal
            || inventoryOrdinal < 0
            || !string.Equals(request.NativeDeviceSelector, $"CUDA{inventoryOrdinal}", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(request.CudaEnvironmentSnapshotSha256)
            || !string.Equals(actualSnapshotSha256, request.CudaEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("A CUDA mask that does not enumerate full GPU UUIDs requires an inventory-verified UUID-to-ordinal mapping under the exact inherited environment snapshot.");
        }

        return inventoryOrdinal;
    }

    private static bool IsFullCudaUuid(string? value)
    {
        if (value is null || !value.StartsWith("GPU-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var uuid = value.AsSpan(4);
        if (uuid.Length != 36 || uuid[8] != '-' || uuid[13] != '-' || uuid[18] != '-' || uuid[23] != '-')
        {
            return false;
        }

        for (var index = 0; index < uuid.Length; index++)
        {
            if (index is 8 or 13 or 18 or 23)
            {
                continue;
            }

            if (!Uri.IsHexDigit(uuid[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static OmniIkCudaEnvironmentSnapshot? GetEffectiveCudaEnvironmentSnapshot(OmniIkRuntimeRequest request)
    {
        if (request.Backend != OmniIkComputeBackend.Cuda || request.CudaEnvironmentSnapshot is not { } snapshot)
        {
            return null;
        }

        return snapshot.CudaVisibleDevicesWasSet
            ? snapshot
            : snapshot with
            {
                CudaVisibleDevicesWasSet = true,
                CudaVisibleDevicesValue = OmniIkBackendSelector.CanonicalCudaUuid(request.DeviceIdentity!)
            };
    }

    internal static IReadOnlyDictionary<string, string?> GetChildEnvironmentOverridesForTesting(OmniIkRuntimeRequest request) =>
        BuildChildEnvironmentOverrides(request);

    private static IReadOnlyDictionary<string, string?> BuildChildEnvironmentOverrides(OmniIkRuntimeRequest request)
    {
        var overrides = AllBackendEnvironmentKeys.ToDictionary(key => key, _ => (string?)null, StringComparer.OrdinalIgnoreCase);
        if (request.Backend == OmniIkComputeBackend.Cuda)
        {
            var snapshot = GetEffectiveCudaEnvironmentSnapshot(request)!;
            overrides["CUDA_VISIBLE_DEVICES"] = snapshot.CudaVisibleDevicesWasSet ? snapshot.CudaVisibleDevicesValue : null;
            overrides["CUDA_DEVICE_ORDER"] = snapshot.CudaDeviceOrderWasSet ? snapshot.CudaDeviceOrderValue : null;
        }
        else if (request.Backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan)
        {
            foreach (var item in request.DeviceEnvironmentSnapshot!.Variables)
            {
                overrides[item.Name] = item.WasSet ? item.Value : null;
            }
        }

        return overrides;
    }

    private static string NormalizeDeviceIdentity(OmniIkRuntimeRequest request) =>
        request.Backend == OmniIkComputeBackend.Cpu
            ? string.IsNullOrWhiteSpace(request.DeviceIdentity) ? "CPU" : request.DeviceIdentity.Trim().ToUpperInvariant()
            : request.DeviceIdentity!.Trim().ToUpperInvariant();

    private static bool IsLegacyCpuIdentity(OmniIkRuntimeRequest request) =>
        request.Backend == OmniIkComputeBackend.Cpu
        && request.GpuLayers == 0
        && string.IsNullOrWhiteSpace(request.NativeDeviceSelector)
        && (string.IsNullOrWhiteSpace(request.DeviceIdentity)
            || request.DeviceIdentity.Equals("CPU", StringComparison.OrdinalIgnoreCase));

    private static void ValidateLedgerProcess(RuntimeLedger ledger, OmniIkProcessSnapshot process, VerifiedOmniIkRuntimeManifest manifest)
    {
        if (process.HasExited
            || process.ProcessId != ledger.ProcessId
            || process.StartTimeUtcTicks != ledger.ProcessStartTimeUtcTicks
            || !PathEquals(process.ExecutablePath, ledger.ExecutablePath)
            || !PathEquals(ledger.ExecutablePath, manifest.ExecutablePath)
            || !string.Equals(process.ExecutableSha256, ledger.ExecutableSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(ledger.RuntimeBundleSha256, manifest.BundleSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new OmniIkRuntimeConflictException("The live process no longer matches its ownership ledger and verified runtime bundle.");
        }

        if (manifest.Manifest.SchemaVersion == 2
            && !string.Equals(ledger.RuntimeManifestSha256, manifest.ManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new OmniIkRuntimeConflictException("The live process ledger does not match the verified schema-v2 manifest metadata.");
        }
    }

    private static void ValidateLedgerConfiguration(
        RuntimeLedger ledger,
        OmniIkRuntimeRequest request,
        VerifiedOmniIkRuntimeManifest manifest)
    {
        if (!string.Equals(ledger.ConfigFingerprint,
                GetConfigFingerprint(manifest.BundleSha256, request, manifest.Manifest.SourceCommit,
                    manifest.Manifest.SchemaVersion, manifest.Manifest.SchemaVersion == 2 ? manifest.ManifestSha256 : ""),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new OmniIkRuntimeConflictException("The process ledger does not match the requested backend/device/runtime configuration.");
        }

        if (ledger.Backend != request.Backend)
        {
            throw new OmniIkRuntimeConflictException("The process ledger backend does not match the requested backend.");
        }

        if (request.Backend != OmniIkComputeBackend.Cpu)
        {
            if (!string.Equals(ledger.DeviceIdentity, NormalizeDeviceIdentity(request), StringComparison.Ordinal)
                || !string.Equals(ledger.NativeDeviceSelector, request.NativeDeviceSelector, StringComparison.Ordinal)
                || ledger.GpuLayers != request.GpuLayers
                || !string.Equals(ledger.RuntimeConfigurationSha256, request.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase)
                || ledger.NativeDeviceOrdinal != request.NativeDeviceOrdinal
                || !ledger.NativeDeviceMappingVerified
                || !string.Equals(ledger.DeviceEnvironmentSnapshotSha256, request.DeviceEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new OmniIkRuntimeConflictException("The process ledger GPU device or effective runtime configuration changed.");
            }

            if (request.Backend == OmniIkComputeBackend.Cuda
                && (!Equals(ledger.CudaEnvironmentSnapshot, request.CudaEnvironmentSnapshot)
                    || ledger.CudaVisibleOrdinal != request.CudaVisibleOrdinal
                    || !ledger.CudaMappingVerified
                    || ledger.DeviceEnvironmentSnapshot is not null
                    || !string.Equals(ledger.CudaEnvironmentSnapshotSha256, request.CudaEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase)
                    || !Equals(ledger.EffectiveCudaEnvironmentSnapshot, GetEffectiveCudaEnvironmentSnapshot(request))))
            {
                throw new OmniIkRuntimeConflictException("The process ledger CUDA visibility/order snapshot changed.");
            }

            if (request.Backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan)
            {
                var ledgerSnapshotHash = ledger.DeviceEnvironmentSnapshot is { } ledgerSnapshot
                    ? OmniIkBackendEnvironmentFingerprint.ComputeSha256(ledgerSnapshot)
                    : null;
                if (ledger.CudaEnvironmentSnapshot is not null
                    || ledger.EffectiveCudaEnvironmentSnapshot is not null
                    || !string.IsNullOrWhiteSpace(ledger.CudaEnvironmentSnapshotSha256)
                    || !string.Equals(ledgerSnapshotHash, request.DeviceEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(ledgerSnapshotHash, ledger.DeviceEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OmniIkRuntimeConflictException("The process ledger backend visibility snapshot changed or is internally inconsistent.");
                }
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(ledger.NativeDeviceSelector)
                || ledger.GpuLayers != 0
                || ledger.CudaEnvironmentSnapshot is not null
                || ledger.EffectiveCudaEnvironmentSnapshot is not null
                || ledger.CudaVisibleOrdinal is not null
                || ledger.CudaMappingVerified
                || !string.IsNullOrWhiteSpace(ledger.CudaEnvironmentSnapshotSha256)
                || ledger.DeviceEnvironmentSnapshot is not null
                || ledger.NativeDeviceOrdinal is not null
                || ledger.NativeDeviceMappingVerified
                || !string.IsNullOrWhiteSpace(ledger.DeviceEnvironmentSnapshotSha256))
            {
                throw new OmniIkRuntimeConflictException("The CPU process ledger contains unexpected GPU device or environment evidence.");
            }

            if (!string.IsNullOrWhiteSpace(request.DeviceIdentity)
                && !string.IsNullOrWhiteSpace(ledger.DeviceIdentity)
                && !string.Equals(ledger.DeviceIdentity, NormalizeDeviceIdentity(request), StringComparison.Ordinal))
            {
                throw new OmniIkRuntimeConflictException("The process ledger CPU device identity does not match the requested CPU device.");
            }
        }
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd('\\', '/'), Path.GetFullPath(right).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        if (OmniIkModelPins.Enabled)
        {
            return await OmniIkModelPins.HashAsync(path, cancellationToken).ConfigureAwait(false);
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static long GetCurrentProcessStartTimeTicks() => Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;

    private static List<RuntimeLeaseRecord> RemoveDeadLeases(IEnumerable<RuntimeLeaseRecord> leases, IOmniIkRuntimeHost host) =>
        leases.Where(lease =>
        {
            var process = host.Inspect(lease.OwnerProcessId);
            return process is not null && !process.HasExited && process.StartTimeUtcTicks == lease.OwnerProcessStartTimeUtcTicks;
        }).ToList();

    private static OmniIkRuntimeRequest RequestFromIdentity(OmniIkRuntimeIdentity identity, string manifestPath) => new()
    {
        RuntimeManifestPath = manifestPath,
        ExpectedManifestSha256 = string.IsNullOrWhiteSpace(identity.RuntimeManifestSha256)
            ? null
            : identity.RuntimeManifestSha256,
        ModelPath = identity.ModelPath,
        ModelSha256 = identity.ModelSha256,
        ModelId = identity.ModelId,
        ModelRevision = identity.ModelRevision,
        Operation = identity.Operation,
        Port = identity.Port,
        Threads = identity.Threads,
        ContextSize = identity.ContextSize,
        BatchSize = identity.BatchSize,
        MicroBatchSize = identity.MicroBatchSize,
        Pooling = identity.Pooling,
        EmbeddingNormalize = identity.EmbeddingNormalize,
        Backend = identity.Backend,
        DeviceIdentity = string.Equals(identity.DeviceIdentity, "CPU", StringComparison.OrdinalIgnoreCase) ? null : identity.DeviceIdentity,
        NativeDeviceSelector = identity.NativeDeviceSelector,
        GpuLayers = identity.GpuLayers,
        RuntimeConfigurationSha256 = identity.RuntimeConfigurationSha256,
        CudaEnvironmentSnapshot = identity.CudaEnvironmentSnapshot,
        CudaVisibleOrdinal = identity.CudaVisibleOrdinal,
        CudaMappingVerified = identity.CudaMappingVerified,
        CudaEnvironmentSnapshotSha256 = identity.CudaEnvironmentSnapshotSha256,
        DeviceEnvironmentSnapshot = identity.DeviceEnvironmentSnapshot,
        NativeDeviceOrdinal = identity.NativeDeviceOrdinal,
        NativeDeviceMappingVerified = identity.NativeDeviceMappingVerified,
        DeviceEnvironmentSnapshotSha256 = identity.DeviceEnvironmentSnapshotSha256
    };

    internal static IReadOnlyList<string> GetLaunchArgumentsForTesting(OmniIkRuntimeRequest request, string alias, string? diagnosticLogPath = null) =>
        BuildArguments(request, alias, diagnosticLogPath).ToArray();

    private static string? ReadDiagnosticLogTail(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            const int maximumBytes = 8 * 1024;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > maximumBytes)
            {
                stream.Seek(-maximumBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal enum RuntimeProbeState
{
    NotReady,
    Compatible,
    Incompatible
}

internal sealed record RuntimeProbeResult(RuntimeProbeState State, string Reason);

internal sealed record OmniIkProcessSnapshot(
    int ProcessId,
    long StartTimeUtcTicks,
    string ExecutablePath,
    string ExecutableSha256,
    bool HasExited,
    int? ExitCode = null,
    string? DiagnosticText = null)
{
    // Present only for the child returned directly by Process.Start. Never serialized to the ledger.
    internal Process? StartedProcessHandle { get; init; }
}

internal interface IOmniIkRuntimeHost
{
    bool IsPortInUse(int port);
    OmniIkProcessSnapshot? Start(
        string executablePath,
        string workingDirectory,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string?> environmentOverrides);
    OmniIkProcessSnapshot? Inspect(int processId);
    void ReleaseStartHandle(int processId);
    void Terminate(OmniIkProcessSnapshot process);
    ValueTask<RuntimeProbeResult> ProbeAsync(Uri address, OmniIkRuntimeRequest request, string alias, CancellationToken cancellationToken);
}

internal sealed class SystemOmniIkRuntimeHost : IOmniIkRuntimeHost
{
    private static readonly JsonDocumentOptions JsonDocumentOptions = new() { MaxDepth = 32 };
    private readonly ConcurrentDictionary<int, Process> _startedProcesses = new();
    private readonly ConcurrentDictionary<int, string> _startedExecutablePaths = new();
    private readonly ConcurrentDictionary<int, RuntimeProcessDiagnostics> _startedDiagnostics = new();

    public bool IsPortInUse(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start();
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
        finally
        {
            listener.Stop();
        }
    }

    public OmniIkProcessSnapshot? Start(
        string executablePath,
        string workingDirectory,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string?> environmentOverrides)
    {
        var fullExecutablePath = Path.GetFullPath(executablePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = fullExecutablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        ApplyChildEnvironmentOverrides(startInfo.Environment, environmentOverrides);

        var process = Process.Start(startInfo);
        if (process is null)
        {
            return null;
        }

        _startedProcesses[process.Id] = process;
        _startedExecutablePaths[process.Id] = fullExecutablePath;
        var diagnostics = new RuntimeProcessDiagnostics();
        _startedDiagnostics[process.Id] = diagnostics;
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                diagnostics.Append("stdout: " + eventArgs.Data);
            }
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is not null)
            {
                diagnostics.Append("stderr: " + eventArgs.Data);
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        long startTimeUtcTicks;
        try { startTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { startTimeUtcTicks = 0; }
        string executableHash;
        try { executableHash = HashFileSync(fullExecutablePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { executableHash = ""; }
        bool exited;
        try { exited = process.HasExited; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { exited = false; }
        var exitCode = TryGetExitCode(process, exited);
        var diagnosticText = exited ? diagnostics.ReadAfterExit(process) : null;

        // Keep the Process object and its OS handle. If subsequent metadata/readiness checks fail,
        // cleanup can still target this exact child rather than resolving its PID again.
        return new OmniIkProcessSnapshot(process.Id, startTimeUtcTicks, fullExecutablePath, executableHash, exited, exitCode, diagnosticText)
        {
            StartedProcessHandle = process
        };
    }

    internal static void ApplyChildEnvironmentOverrides(
        IDictionary<string, string?> targetEnvironment,
        IReadOnlyDictionary<string, string?> environmentOverrides)
    {
        foreach (var key in targetEnvironment.Keys
                     .Where(key => key.StartsWith("LLAMA_ARG_", StringComparison.OrdinalIgnoreCase))
                     .ToArray())
        {
            targetEnvironment.Remove(key);
        }

        foreach (var (key, value) in environmentOverrides)
        {
            if (value is null)
            {
                targetEnvironment.Remove(key);
            }
            else
            {
                targetEnvironment[key] = value;
            }
        }
    }

    public OmniIkProcessSnapshot? Inspect(int processId)
    {
        if (_startedProcesses.TryGetValue(processId, out var ownedProcess))
        {
            try
            {
                if (ownedProcess.HasExited)
                {
                    var exitCode = TryGetExitCode(ownedProcess, hasExited: true);
                    var diagnosticText = _startedDiagnostics.TryGetValue(processId, out var diagnostics)
                        ? diagnostics.ReadAfterExit(ownedProcess)
                        : null;
                    return new OmniIkProcessSnapshot(processId, 0, _startedExecutablePaths[processId], "", true, exitCode, diagnosticText)
                    {
                        StartedProcessHandle = ownedProcess
                    };
                }

                var path = _startedExecutablePaths[processId];
                return new OmniIkProcessSnapshot(processId, ownedProcess.StartTime.ToUniversalTime().Ticks, path, HashFileSync(path), false)
                {
                    StartedProcessHandle = ownedProcess
                };
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                throw new OmniIkRuntimeConflictException("Could not verify the retained handle for the process created by this supervisor.", ex);
            }
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                return new OmniIkProcessSnapshot(processId, 0, "", "", true);
            }

            var executablePath = RequireProcessImagePathForVerification(process.MainModule?.FileName, processId);

            var startTicks = process.StartTime.ToUniversalTime().Ticks;
            var hash = HashFileSync(executablePath);
            return new OmniIkProcessSnapshot(processId, startTicks, Path.GetFullPath(executablePath), hash, false);
        }
        catch (ArgumentException)
        {
            // Process.GetProcessById definitively reports an absent PID with ArgumentException.
            return null;
        }
        catch (InvalidOperationException ex)
        {
            throw new OmniIkRuntimeConflictException("The process state changed while its identity was being inspected; ownership is unverified.", ex);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new OmniIkRuntimeConflictException("Process metadata access was denied; ownership is unverified.", ex);
        }
    }

    public void ReleaseStartHandle(int processId)
    {
        if (_startedProcesses.TryRemove(processId, out var process))
        {
            process.Dispose();
        }

        _startedExecutablePaths.TryRemove(processId, out _);
        _startedDiagnostics.TryRemove(processId, out _);
    }

    public void Terminate(OmniIkProcessSnapshot process)
    {
        var ownedHandle = process.StartedProcessHandle;
        if (ownedHandle is null && _startedProcesses.TryGetValue(process.ProcessId, out var retained))
        {
            ownedHandle = retained;
        }

        if (ownedHandle is not null)
        {
            TerminateRetainedChild(process, ownedHandle);
            ReleaseStartHandle(process.ProcessId);
            return;
        }

        SafeProcessHandle handle;
        try
        {
            handle = NativeMethods.OpenProcess(
                NativeMethods.ProcessTerminate | NativeMethods.ProcessQueryLimitedInformation | NativeMethods.Synchronize,
                inheritHandle: false,
                process.ProcessId);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new OmniIkRuntimeConflictException("Could not open a stable Windows process handle; termination was refused.", ex);
        }

        using (handle)
        {
            if (handle.IsInvalid || handle.IsClosed)
            {
                var lastError = Marshal.GetLastPInvokeError();
                if (lastError == 87) // ERROR_INVALID_PARAMETER: the PID no longer exists.
                {
                    return;
                }

                throw new OmniIkRuntimeConflictException($"Could not open the process handle with query and terminate rights (Win32 {lastError}).");
            }

            try
            {
                // OpenProcess returns a handle bound to this process object. Every identity check and
                // TerminateProcess below uses that same retained handle, so PID reuse cannot redirect it.
                if (!NativeMethods.GetProcessTimes(handle, out var creationTime, out _, out _, out _))
                {
                    throw new OmniIkRuntimeConflictException("Could not read the process creation time; termination was refused.");
                }

                var creationFileTime = ((long)creationTime.dwHighDateTime << 32) | (uint)creationTime.dwLowDateTime;
                var currentStart = DateTime.FromFileTimeUtc(creationFileTime).Ticks;
                var currentPath = new StringBuilder(32768);
                var pathLength = (uint)currentPath.Capacity;
                if (!NativeMethods.QueryFullProcessImageName(handle, 0, currentPath, ref pathLength))
                {
                    throw new OmniIkRuntimeConflictException("Could not read the process image path; termination was refused.");
                }

                var imagePath = currentPath.ToString();
                if (string.IsNullOrWhiteSpace(imagePath)
                    || currentStart != process.StartTimeUtcTicks
                    || !PathEquals(imagePath, process.ExecutablePath)
                    || !string.Equals(HashFileSync(imagePath), process.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OmniIkRuntimeConflictException("The PID no longer identifies the verified owned runtime; termination was refused.");
                }

                if (!NativeMethods.GetExitCodeProcess(handle, out var exitCode))
                {
                    throw new OmniIkRuntimeConflictException("Could not determine whether the verified process is still running.");
                }

                if (exitCode == NativeMethods.StillActive)
                {
                    if (!NativeMethods.TerminateProcess(handle, 1))
                    {
                        throw new OmniIkRuntimeConflictException("Windows refused termination of the verified owned process.");
                    }

                    _ = NativeMethods.WaitForSingleObject(handle, 10_000);
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new OmniIkRuntimeConflictException("The owned process could not be revalidated immediately before termination.", ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new OmniIkRuntimeConflictException("Could not hash the process image for final ownership validation.", ex);
            }
        }
    }

    private static void TerminateRetainedChild(OmniIkProcessSnapshot expected, Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            if (expected.StartTimeUtcTicks > 0 && process.StartTime.ToUniversalTime().Ticks != expected.StartTimeUtcTicks)
            {
                throw new OmniIkRuntimeConflictException("The retained process handle no longer matches the child start time.");
            }

            var expectedPath = Path.GetFullPath(expected.ExecutablePath);
            var actualPath = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(actualPath) && !PathEquals(actualPath, expectedPath))
            {
                throw new OmniIkRuntimeConflictException("The retained process handle reports a different executable path.");
            }

            if (!string.IsNullOrWhiteSpace(expected.ExecutableSha256)
                && !string.Equals(HashFileSync(expectedPath), expected.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new OmniIkRuntimeConflictException("The retained child executable hash changed before cleanup.");
            }

            var handle = process.SafeHandle;
            if (handle.IsClosed || handle.IsInvalid || !NativeMethods.TerminateProcess(handle, 1))
            {
                throw new OmniIkRuntimeConflictException("The retained child handle could not terminate the exact process it created.");
            }

            _ = NativeMethods.WaitForSingleObject(handle, 10_000);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new OmniIkRuntimeConflictException("The retained child process could not be revalidated before cleanup.", ex);
        }
        catch (IOException ex)
        {
            throw new OmniIkRuntimeConflictException("The retained child executable could not be verified before cleanup.", ex);
        }
    }

    public async ValueTask<RuntimeProbeResult> ProbeAsync(Uri address, OmniIkRuntimeRequest request, string alias, CancellationToken cancellationToken)
    {
        if (!address.IsLoopback || address.Host != "127.0.0.1")
        {
            return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Runtime endpoint is not the required IPv4 loopback address.");
        }

        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) };
        using var client = new HttpClient(handler) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            using var healthResponse = await client.GetAsync("health", cancellationToken).ConfigureAwait(false);
            if (healthResponse.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
            {
                return new RuntimeProbeResult(RuntimeProbeState.NotReady, "Server health endpoint reports it is still loading.");
            }

            if (!healthResponse.IsSuccessStatusCode)
            {
                return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Server does not expose the expected /health route.");
            }

            using var health = await ReadJsonAsync(healthResponse, cancellationToken).ConfigureAwait(false);
            if (!health.RootElement.TryGetProperty("status", out var status) || status.GetString() != "ok")
            {
                return new RuntimeProbeResult(RuntimeProbeState.NotReady, "Server health endpoint is not ready.");
            }

            using var propsResponse = await client.GetAsync("props", cancellationToken).ConfigureAwait(false);
            if (!propsResponse.IsSuccessStatusCode)
            {
                return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Server does not expose the expected /props route.");
            }

            using var props = await ReadJsonAsync(propsResponse, cancellationToken).ConfigureAwait(false);
            var root = props.RootElement;
            var actualModelPath = ReadString(root, "model_path");
            var actualAlias = ReadString(root, "model_alias");
            var context = root.TryGetProperty("n_ctx", out var nctx) && nctx.TryGetInt32(out var parsedContext) ? parsedContext : -1;
            if (!PathsEqual(actualModelPath, request.ModelPath) || actualAlias != alias || context != request.ContextSize)
            {
                return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Server /props identity does not match the ledger model, alias, or context.");
            }

            if (request.Operation == OmniIkOperation.Generation)
            {
                var slots = root.TryGetProperty("total_slots", out var totalSlots) && totalSlots.TryGetInt32(out var parsedSlots)
                    ? parsedSlots
                    : -1;
                var chatTemplate = ReadString(root, "chat_template");
                if (slots != 1 || string.IsNullOrWhiteSpace(chatTemplate))
                {
                    return new RuntimeProbeResult(RuntimeProbeState.Incompatible,
                        "Generation requires the verified single-slot Jinja chat-template profile.");
                }
            }

            using var modelsResponse = await client.GetAsync("v1/models", cancellationToken).ConfigureAwait(false);
            if (!modelsResponse.IsSuccessStatusCode)
            {
                return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Server does not expose the expected /v1/models route.");
            }

            using var models = await ReadJsonAsync(modelsResponse, cancellationToken).ConfigureAwait(false);
            if (!models.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array
                || data.GetArrayLength() == 0
                || ReadString(data[0], "id") != alias)
            {
                return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Server model listing does not report this ledger's alias.");
            }

            if (request.Backend != OmniIkComputeBackend.Cpu)
            {
                using var memoryResponse = await client.GetAsync("memory", cancellationToken).ConfigureAwait(false);
                if (!memoryResponse.IsSuccessStatusCode)
                {
                    return new RuntimeProbeResult(RuntimeProbeState.Incompatible,
                        "GPU readiness requires the pinned server's /memory evidence; no GPU lease is granted without it.");
                }

                var memoryBody = await ReadBodyAsync(memoryResponse, cancellationToken).ConfigureAwait(false);
                if (!HasDeviceMemoryEvidence(memoryBody, request.NativeDeviceSelector!))
                {
                    return new RuntimeProbeResult(RuntimeProbeState.Incompatible,
                        "The server did not report positive model-weight bytes on the exact requested native device token.");
                }
            }

            if (request.Operation == OmniIkOperation.Embeddings)
            {
                using var probeContent = new StringContent("{}", Encoding.UTF8, "application/json");
                using var capabilityResponse = await client.PostAsync("v1/embeddings", probeContent, cancellationToken).ConfigureAwait(false);
                var body = await ReadBodyAsync(capabilityResponse, cancellationToken).ConfigureAwait(false);
                if (body.Contains("does not support embeddings", StringComparison.OrdinalIgnoreCase))
                {
                    return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Server reports embeddings are disabled.");
                }

                if ((int)capabilityResponse.StatusCode is 404 or 405
                    || !body.Contains("input", StringComparison.OrdinalIgnoreCase)
                    || capabilityResponse.IsSuccessStatusCode)
                {
                    return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Embedding capability probe did not produce the expected pre-inference validation response.");
                }
            }
            else
            {
                using var probeContent = new StringContent("{}", Encoding.UTF8, "application/json");
                using var capabilityResponse = await client.PostAsync("v1/chat/completions", probeContent, cancellationToken).ConfigureAwait(false);
                var body = await ReadBodyAsync(capabilityResponse, cancellationToken).ConfigureAwait(false);
                if ((int)capabilityResponse.StatusCode is 404 or 405
                    || !body.Contains("messages", StringComparison.OrdinalIgnoreCase)
                    || capabilityResponse.IsSuccessStatusCode)
                {
                    return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Chat capability probe did not produce the expected pre-inference validation response.");
                }
            }

            return new RuntimeProbeResult(RuntimeProbeState.Compatible, "Health, model identity, alias and requested API capability verified.");
        }
        catch (HttpRequestException ex)
        {
            return new RuntimeProbeResult(RuntimeProbeState.NotReady, $"Loopback endpoint is not responding yet: {ex.GetType().Name}.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new RuntimeProbeResult(RuntimeProbeState.NotReady, "Loopback readiness probe timed out.");
        }
        catch (JsonException)
        {
            return new RuntimeProbeResult(RuntimeProbeState.Incompatible, "Runtime probe received malformed JSON.");
        }
    }

    private static async ValueTask<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(body, JsonDocumentOptions);
    }

    private static async ValueTask<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                break;
            }

            if (memory.Length + count > 1024 * 1024)
            {
                throw new JsonException("Readiness response exceeded the 1 MiB cap.");
            }

            memory.Write(buffer, 0, count);
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    internal static bool HasDeviceMemoryEvidence(string json, string exactNativeDeviceSelector)
    {
        if (string.IsNullOrWhiteSpace(exactNativeDeviceSelector) || exactNativeDeviceSelector.Length > 128)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonDocumentOptions);
            var root = document.RootElement;
            if (!root.TryGetProperty("n_layer", out var layers)
                || !layers.TryGetInt32(out var layerCount)
                || layerCount < 1
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var row in data.EnumerateArray())
            {
                if (!row.TryGetProperty("name", out var name)
                    || name.ValueKind != JsonValueKind.String
                    || !string.Equals(name.GetString(), exactNativeDeviceSelector, StringComparison.Ordinal))
                {
                    continue;
                }

                return TryReadNonNegativeInt64(row, "model", out var modelBytes)
                    && modelBytes > 0
                    && TryReadNonNegativeInt64(row, "total", out var totalBytes)
                    && totalBytes > 0
                    && TryReadNonNegativeInt64(row, "free", out var freeBytes)
                    && freeBytes <= totalBytes;
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadNonNegativeInt64(JsonElement element, string name, out long value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out value)
            && value >= 0;
    }

    private static bool PathsEqual(string actual, string expected)
    {
        if (string.IsNullOrWhiteSpace(actual))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(actual).TrimEnd('\\', '/'), Path.GetFullPath(expected).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static string HashFileSync(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static int? TryGetExitCode(Process process, bool hasExited)
    {
        if (!hasExited)
        {
            return null;
        }

        try
        {
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private sealed class RuntimeProcessDiagnostics
    {
        private const int MaximumCharacters = 8 * 1024;
        private readonly object _gate = new();
        private readonly StringBuilder _buffer = new();

        public void Append(string line)
        {
            lock (_gate)
            {
                if (_buffer.Length > 0)
                {
                    _buffer.AppendLine();
                }

                _buffer.Append(line);
                if (_buffer.Length > MaximumCharacters)
                {
                    _buffer.Remove(0, _buffer.Length - MaximumCharacters);
                }
            }
        }

        public string? ReadAfterExit(Process process)
        {
            try
            {
                _ = process.WaitForExit(1000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Diagnostics are best effort; process identity and shutdown safety do not depend on them.
            }

            lock (_gate)
            {
                return _buffer.Length == 0 ? null : _buffer.ToString();
            }
        }
    }

    private static bool PathEquals(string left, string right) => string.Equals(
        Path.GetFullPath(left).TrimEnd('\\', '/'),
        Path.GetFullPath(right).TrimEnd('\\', '/'),
        StringComparison.OrdinalIgnoreCase);

    internal static string RequireProcessImagePathForVerification(string? executablePath, int processId) =>
        !string.IsNullOrWhiteSpace(executablePath)
            ? Path.GetFullPath(executablePath)
            : throw new OmniIkRuntimeConflictException($"The image path for live PID {processId} could not be read; it is not safe to treat it as absent.");

    private static class NativeMethods
    {
        internal const uint ProcessTerminate = 0x0001;
        internal const uint ProcessQueryLimitedInformation = 0x1000;
        internal const uint Synchronize = 0x00100000;
        internal const uint StillActive = 259;

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetProcessTimes(SafeProcessHandle process, out System.Runtime.InteropServices.ComTypes.FILETIME creationTime,
            out System.Runtime.InteropServices.ComTypes.FILETIME exitTime, out System.Runtime.InteropServices.ComTypes.FILETIME kernelTime,
            out System.Runtime.InteropServices.ComTypes.FILETIME userTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder imageName, ref uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    }
}

internal sealed class RuntimeLedger
{
    public int LedgerVersion { get; set; }
    public int ProcessId { get; set; }
    public long ProcessStartTimeUtcTicks { get; set; }
    public string ExecutablePath { get; set; } = "";
    public string ExecutableSha256 { get; set; } = "";
    public string RuntimeBundleSha256 { get; set; } = "";
    public string RuntimeManifestSha256 { get; set; } = "";
    public string ConfigFingerprint { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public string ModelSha256 { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string ModelRevision { get; set; } = "";
    public OmniIkOperation Operation { get; set; }
    public int Port { get; set; }
    public int Threads { get; set; }
    public int ContextSize { get; set; }
    public int BatchSize { get; set; }
    public int MicroBatchSize { get; set; }
    public string Pooling { get; set; } = "";
    public int EmbeddingNormalize { get; set; }
    public OmniIkComputeBackend Backend { get; set; }
    public string DeviceIdentity { get; set; } = "";
    public string NativeDeviceSelector { get; set; } = "";
    public int GpuLayers { get; set; }
    public string RuntimeConfigurationSha256 { get; set; } = "";
    public OmniIkCudaEnvironmentSnapshot? CudaEnvironmentSnapshot { get; set; }
    public int? CudaVisibleOrdinal { get; set; }
    public bool CudaMappingVerified { get; set; }
    public string CudaEnvironmentSnapshotSha256 { get; set; } = "";
    public OmniIkCudaEnvironmentSnapshot? EffectiveCudaEnvironmentSnapshot { get; set; }
    public OmniIkBackendEnvironmentSnapshot? DeviceEnvironmentSnapshot { get; set; }
    public int? NativeDeviceOrdinal { get; set; }
    public bool NativeDeviceMappingVerified { get; set; }
    public string DeviceEnvironmentSnapshotSha256 { get; set; } = "";
    public string Alias { get; set; } = "";
    public int OwnerProcessId { get; set; }
    public long OwnerProcessStartTimeUtcTicks { get; set; }
    public string CreatorLeaseId { get; set; } = "";
    public string Status { get; set; } = "";
    public List<RuntimeLeaseRecord> Leases { get; set; } = [];
}

internal sealed class RuntimeReservation
{
    public int ReservationVersion { get; set; }
    public int Port { get; set; }
    public string ConfigFingerprint { get; set; } = "";
    public int OwnerProcessId { get; set; }
    public long OwnerProcessStartTimeUtcTicks { get; set; }
    public int ChildProcessId { get; set; }
    public long ChildProcessStartTimeUtcTicks { get; set; }
    public string ChildExecutablePath { get; set; } = "";
    public string ChildExecutableSha256 { get; set; } = "";
    public string Status { get; set; } = "";
}

internal sealed record RuntimeLeaseRecord(string LeaseId, int OwnerProcessId, long OwnerProcessStartTimeUtcTicks);

internal static class OmniIkRuntimeTestAccess
{
    internal static RuntimeLedger NewLedger() => new();
    internal static string ComputeConfigFingerprint(
        string bundleSha256,
        OmniIkRuntimeRequest request,
        string sourceCommit,
        int manifestSchemaVersion = 1,
        string? runtimeManifestSha256 = null) =>
        OmniIkRuntimeSupervisor.GetConfigFingerprint(
            bundleSha256, request, sourceCommit, manifestSchemaVersion, runtimeManifestSha256);
    internal static IReadOnlyDictionary<string, string?> BuildChildEnvironmentOverrides(OmniIkRuntimeRequest request) =>
        OmniIkRuntimeSupervisor.GetChildEnvironmentOverridesForTesting(request);
    internal static void VerifyRuntimeDependencies(
        OmniIkRuntimeRequest request,
        OmniIkRuntimeManifest manifest,
        IOmniIkRuntimeDependencyResolver resolver) =>
        OmniIkRuntimeSupervisor.EnsureRuntimeDependenciesAvailableForTesting(request, manifest, resolver);
    internal static void ApplyChildEnvironmentOverrides(
        IDictionary<string, string?> targetEnvironment,
        IReadOnlyDictionary<string, string?> environmentOverrides) =>
        SystemOmniIkRuntimeHost.ApplyChildEnvironmentOverrides(targetEnvironment, environmentOverrides);
}

public static class OmniIkRuntimeConfigurationFingerprint
{
    public static string ComputeSha256(OmniIkRuntimeRequest request) =>
        OmniIkRuntimeSupervisor.ComputeRuntimeConfigurationSha256(request);
}

public static class OmniIkCudaEnvironmentFingerprint
{
    public static string ComputeSha256(OmniIkCudaEnvironmentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var fields = new string?[]
        {
            "omniik-cuda-environment-snapshot-v1",
            snapshot.CudaVisibleDevicesWasSet ? "present" : "unset",
            snapshot.CudaVisibleDevicesValue,
            snapshot.CudaDeviceOrderWasSet ? "present" : "unset",
            snapshot.CudaDeviceOrderValue
        };
        var canonical = string.Join('\n', fields.Select(field =>
            field is null ? "-1:" : field.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + field));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

public static class OmniIkBackendEnvironmentFingerprint
{
    public static string ComputeSha256(OmniIkBackendEnvironmentSnapshot snapshot)
    {
        var canonical = string.Join('\n', GetCanonicalFields(snapshot).Select(field =>
            field.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + field));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal static IReadOnlyList<string> GetCanonicalFields(OmniIkBackendEnvironmentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Variables is null || snapshot.Variables.Count is < 1 or > 32)
        {
            throw new ArgumentException("Backend environment snapshots must contain between one and 32 variables.", nameof(snapshot));
        }

        var variables = snapshot.Variables.OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fields = new List<string> { "omniik-backend-environment-snapshot-v1" };
        foreach (var item in variables)
        {
            if (item is null
                || string.IsNullOrWhiteSpace(item.Name)
                || item.Name.Length > 128
                || item.Name.Any(char.IsControl)
                || !names.Add(item.Name)
                || item.WasSet != (item.Value is not null)
                || (item.Value?.Length > 8192)
                || (item.Value?.Any(char.IsControl) ?? false))
            {
                throw new ArgumentException("Backend environment snapshots cannot contain duplicate/invalid names, inconsistent presence flags, or unbounded values.", nameof(snapshot));
            }

            fields.Add(item.Name);
            fields.Add(item.WasSet ? "present" : "unset");
            fields.Add(item.Value ?? "<null>");
        }

        return fields;
    }
}
