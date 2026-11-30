using System.Security.Cryptography;
using System.Text;

namespace Rag.Inference.OmniIk;

/// <summary>Compute backends understood by the isolated OmniIk route selector.</summary>
public enum OmniIkComputeBackend
{
    Cpu,
    Cuda,
    HipBlas,
    Vulkan
}

[Flags]
public enum OmniIkCpuInstructionSet
{
    None = 0,
    Avx2 = 1,
    Fma = 2,
    F16c = 4,
    ArmNeon = 8
}

/// <summary>
/// Evidence derived from a fully verified runtime bundle manifest. This is deliberately separate
/// from the current CPU-only manifest/verifier; a caller must not construct GPU evidence from a
/// device name or an unverified build folder.
/// </summary>
public sealed record OmniIkRuntimeBundleEvidence(
    string BundleSha256,
    string SourceCommit,
    bool ManifestVerified,
    IReadOnlySet<OmniIkComputeBackend> EnabledBackends,
    IReadOnlySet<int> SupportedCudaComputeCapabilities,
    OmniIkCpuInstructionSet CpuRequiredFeatures)
{
    /// <summary>Raw-byte SHA-256 of the verified v2 manifest; empty only for legacy v1.</summary>
    public string RuntimeManifestSha256 { get; init; } = string.Empty;
}

/// <summary>
/// A read-only runtime observation for one device. BackendRuntimeAvailable means the runtime/API
/// needed to execute this backend is available from verified redistributables or the host runtime;
/// it does not mean the compiler SDK is installed. SDK/toolchain presence is a build-time concern.
/// DeviceIdentity must be a stable OS/backend ID such as a CUDA UUID. DisplayName is diagnostic
/// only and never participates in selection or embedding identity.
/// </summary>
public sealed record OmniIkComputeDeviceEvidence(
    OmniIkComputeBackend Backend,
    string DeviceIdentity,
    string DisplayName,
    long FreeDeviceMemoryBytes,
    bool DriverAvailable,
    bool BackendRuntimeAvailable,
    bool ModelMetadataCompatible,
    int? CudaComputeCapability = null,
    Version? RuntimeApiVersion = null,
    bool ExperimentalBackendValidated = false,
    string? NativeDeviceSelector = null,
    int? CudaVisibleOrdinal = null,
    string? CudaEnvironmentSnapshotSha256 = null,
    bool CudaMappingVerified = false,
    int? NativeDeviceOrdinal = null,
    string? DeviceEnvironmentSnapshotSha256 = null,
    bool NativeDeviceMappingVerified = false);

/// <summary>
/// Exact CUDA visibility inputs observed before child-process creation. The WasSet flags
/// distinguish an absent variable from a present-but-empty value.
/// </summary>
public sealed record OmniIkCudaEnvironmentSnapshot(
    bool CudaVisibleDevicesWasSet,
    string? CudaVisibleDevicesValue,
    bool CudaDeviceOrderWasSet,
    string? CudaDeviceOrderValue);

/// <summary>
/// Production callers should implement this with the shared runtime-configuration fingerprint
/// helper after composing the exact backend request. The stable hardware ID is passed separately
/// for routing but is intentionally not required in the argument-only runtime digest.
/// </summary>
public delegate string OmniIkRuntimeConfigurationSha256Resolver(
    OmniIkComputeBackend backend,
    string stableDeviceIdentity,
    string? nativeDeviceSelector,
    int gpuLayers,
    OmniIkCudaEnvironmentSnapshot? effectiveCudaEnvironment,
    OmniIkBackendEnvironmentSnapshot? effectiveDeviceEnvironment);

/// <summary>
/// The pure selection input. RequiredFreeDeviceMemoryBytes must include the model allocation,
/// context/batch requirements, a scratch-buffer allowance, and a safety reserve supplied by the
/// model-specific preflight planner.
/// </summary>
public sealed record OmniIkBackendSelectionRequest(
    string ModelSha256,
    string EmbeddingConfigurationSha256,
    int RequestedGpuLayers,
    OmniIkRuntimeConfigurationSha256Resolver RuntimeConfigurationSha256Resolver,
    long RequiredFreeDeviceMemoryBytes,
    long AvailableHostMemoryBytes,
    long RequiredCpuHostMemoryBytes,
    string CpuDeviceIdentity,
    OmniIkCpuInstructionSet CpuAvailableFeatures,
    OmniIkRuntimeBundleEvidence? GpuBundle,
    OmniIkRuntimeBundleEvidence? CpuBundle,
    IReadOnlyList<OmniIkComputeDeviceEvidence> Devices,
    bool AllowExperimentalGpuBackends = false,
    OmniIkCudaEnvironmentSnapshot? CudaEnvironmentSnapshot = null,
    OmniIkBackendEnvironmentSnapshot? DeviceEnvironmentSnapshot = null);

/// <summary>
/// Model/prompting semantics for vectors. This key excludes the runtime backend/device; equality
/// alone is not proof that vectors produced by two different execution profiles are interchangeable.
/// </summary>
public sealed record OmniIkEmbeddingSpaceIdentity(
    string ModelSha256,
    string EmbeddingConfigurationSha256,
    string SpaceSha256);

/// <summary>Exact runtime provenance, used for process reuse and for parity-certificate matching.</summary>
public sealed record OmniIkExecutionIdentity(
    string ModelSha256,
    string EmbeddingConfigurationSha256,
    string RuntimeConfigurationSha256,
    OmniIkComputeBackend Backend,
    string DeviceIdentity,
    string? NativeDeviceSelector,
    OmniIkCudaEnvironmentSnapshot? CudaEnvironmentSnapshot,
    string? CudaEnvironmentSnapshotSha256,
    int? CudaVisibleOrdinal,
    bool CudaMappingVerified,
    OmniIkCudaEnvironmentSnapshot? EffectiveCudaEnvironment,
    OmniIkBackendEnvironmentSnapshot? DeviceEnvironmentSnapshot,
    string? DeviceEnvironmentSnapshotSha256,
    int? NativeDeviceOrdinal,
    bool NativeDeviceMappingVerified,
    string BundleSha256,
    string SourceCommit,
    string ExecutionIdentitySha256)
{
    /// <summary>Raw-byte SHA-256 of the verified v2 manifest; empty only for legacy v1.</summary>
    public string RuntimeManifestSha256 { get; init; } = string.Empty;
}

/// <summary>
/// A separately verified parity certificate. Production code must set ManifestVerified only after
/// verifying a durable certificate whose evidence demonstrates numerical and retrieval parity
/// within its documented tolerances. A boolean test fixture is not production evidence.
/// </summary>
public sealed record OmniIkEmbeddingCompatibilityCertificate(
    string CertificateSha256,
    string ModelSha256,
    string EmbeddingConfigurationSha256,
    string FirstRuntimeConfigurationSha256,
    string SecondRuntimeConfigurationSha256,
    string FirstExecutionIdentitySha256,
    string SecondExecutionIdentitySha256,
    string ValidationEvidenceSha256,
    string ValidationPolicyId,
    string NumericalToleranceDescription,
    string RetrievalToleranceDescription,
    bool ParityValidated,
    bool ManifestVerified);

public sealed record OmniIkRejectedGpuCandidate(
    OmniIkComputeBackend Backend,
    string DeviceIdentity,
    string Reason);

public sealed record OmniIkBackendSelectionDecision(
    OmniIkEmbeddingSpaceIdentity EmbeddingSpace,
    OmniIkExecutionIdentity Execution,
    string Reason,
    bool IsCpuFallback,
    IReadOnlyList<OmniIkRejectedGpuCandidate> RejectedGpuCandidates);

/// <summary>Safe stages where a failed GPU startup can be discarded before any vector is published.</summary>
public enum OmniIkRuntimeFailurePhase
{
    Preflight,
    ProcessStart,
    ModelLoad,
    ServerReadyBeforeFirstResponse,
    FirstRequestBeforePublish,
    ResponsePublished,
    ServingAfterPublish
}

public sealed class OmniIkNoCompatibleRuntimeException : InvalidOperationException
{
    public OmniIkNoCompatibleRuntimeException(string message) : base(message) { }
}

/// <summary>
/// Deterministic, side-effect-free device selection. It consumes verified build/runtime evidence;
/// it does not probe devices, launch a server, load a model, run inference, or hide a route change.
/// Runtime selection never checks for nvcc, HIP/Vulkan SDKs, or another build toolchain. A GPU
/// bundle is selectable only after its manifest and executable runtime dependencies are verified,
/// and the device observation confirms the driver/API and model-specific preflight requirements.
/// </summary>
public static class OmniIkBackendSelector
{
    private static readonly Version MinimumVulkanRuntimeVersion = new(1, 2);

    public static OmniIkBackendSelectionDecision Select(OmniIkBackendSelectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSha256(request.ModelSha256, nameof(request.ModelSha256));
        ValidateSha256(request.EmbeddingConfigurationSha256, nameof(request.EmbeddingConfigurationSha256));
        ArgumentNullException.ThrowIfNull(request.RuntimeConfigurationSha256Resolver);
        if (request.CudaEnvironmentSnapshot is not null && !IsCudaEnvironmentSnapshotConsistent(request.CudaEnvironmentSnapshot))
        {
            throw new ArgumentException("CUDA environment snapshot presence flags and values are inconsistent.", nameof(request.CudaEnvironmentSnapshot));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.CpuDeviceIdentity);
        ArgumentNullException.ThrowIfNull(request.Devices);

        if (request.RequiredFreeDeviceMemoryBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.RequiredFreeDeviceMemoryBytes),
                "A positive model-specific memory requirement and safety reserve are required before selecting a GPU.");
        }

        if (request.RequestedGpuLayers < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.RequestedGpuLayers), "GPU layer count cannot be negative.");
        }

        if (request.AvailableHostMemoryBytes < 0 || request.RequiredCpuHostMemoryBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.RequiredCpuHostMemoryBytes),
                "CPU fallback requires a positive model-specific physical-RAM budget and a non-negative host-memory observation.");
        }

        var rejected = new List<OmniIkRejectedGpuCandidate>();
        var ready = new List<OmniIkComputeDeviceEvidence>();
        foreach (var device in request.Devices)
        {
            if (device.Backend == OmniIkComputeBackend.Cpu)
            {
                continue;
            }

            var rejection = GetGpuRejectionReason(request, device);
            if (rejection is null)
            {
                ready.Add(device);
            }
            else
            {
                rejected.Add(new OmniIkRejectedGpuCandidate(
                    device.Backend,
                    NormalizeDeviceIdentity(device.DeviceIdentity),
                    rejection));
            }
        }

        if (ready.Count > 0)
        {
            var selected = ready
                .OrderBy(GetBackendPriority)
                .ThenByDescending(device => device.FreeDeviceMemoryBytes)
                .ThenBy(device => device.DeviceIdentity, StringComparer.OrdinalIgnoreCase)
                .First();
            var bundle = request.GpuBundle!;
            var nativeDeviceSelector = ResolveNativeDeviceSelector(request, selected);
            var effectiveCudaEnvironment = ResolveEffectiveCudaEnvironment(request, selected);
            var effectiveDeviceEnvironment = ResolveEffectiveDeviceEnvironment(request, selected);
            var (space, execution) = CreateIdentities(
                request.ModelSha256,
                request.EmbeddingConfigurationSha256,
                ResolveRuntimeConfigurationSha256(
                    request,
                    selected.Backend,
                    selected.DeviceIdentity,
                    nativeDeviceSelector,
                    request.RequestedGpuLayers,
                    effectiveCudaEnvironment,
                    effectiveDeviceEnvironment),
                selected.Backend,
                selected.DeviceIdentity,
                nativeDeviceSelector,
                bundle,
                selected.Backend == OmniIkComputeBackend.Cuda ? request.CudaEnvironmentSnapshot : null,
                selected.Backend == OmniIkComputeBackend.Cuda
                    ? request.CudaEnvironmentSnapshot!.CudaVisibleDevicesWasSet ? selected.CudaVisibleOrdinal : 0
                    : null,
                selected.Backend == OmniIkComputeBackend.Cuda
                    ? ComputeCudaEnvironmentSnapshotSha256(request.CudaEnvironmentSnapshot!)
                    : null,
                selected.Backend == OmniIkComputeBackend.Cuda,
                effectiveCudaEnvironment,
                selected.Backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan
                    ? request.DeviceEnvironmentSnapshot
                    : null,
                GetSelectedDeviceEnvironmentSnapshotSha256(request, selected),
                selected.Backend == OmniIkComputeBackend.Cuda
                    ? request.CudaEnvironmentSnapshot!.CudaVisibleDevicesWasSet ? selected.CudaVisibleOrdinal : 0
                    : selected.NativeDeviceOrdinal,
                selected.Backend == OmniIkComputeBackend.Cuda
                    ? true
                    : selected.NativeDeviceMappingVerified);
            return new OmniIkBackendSelectionDecision(
                space,
                execution,
                $"Selected verified {selected.Backend} device {NormalizeDeviceIdentity(selected.DeviceIdentity)}; ordering is backend policy, available memory, then stable device ID.",
                IsCpuFallback: false,
                rejected);
        }

        var cpuBundle = request.CpuBundle;
        if (request.AvailableHostMemoryBytes < request.RequiredCpuHostMemoryBytes)
        {
            throw new OmniIkNoCompatibleRuntimeException(
                $"No compatible verified GPU route was available, and CPU fallback is unsafe: " +
                $"the model/context requires {request.RequiredCpuHostMemoryBytes} bytes of host RAM but only {request.AvailableHostMemoryBytes} bytes are available. VRAM does not satisfy this requirement.");
        }

        if (cpuBundle is null
            || !IsBundleEvidenceValid(cpuBundle)
            || !cpuBundle.EnabledBackends.Contains(OmniIkComputeBackend.Cpu)
            || cpuBundle.CpuRequiredFeatures == OmniIkCpuInstructionSet.None
            || (request.CpuAvailableFeatures & cpuBundle.CpuRequiredFeatures) != cpuBundle.CpuRequiredFeatures)
        {
            throw new OmniIkNoCompatibleRuntimeException(
                "No verified compatible GPU route is available, and the verified CPU bundle's required instruction set is unavailable.");
        }

        var (cpuSpace, cpuExecution) = CreateIdentities(
            request.ModelSha256,
            request.EmbeddingConfigurationSha256,
            ResolveRuntimeConfigurationSha256(request, OmniIkComputeBackend.Cpu, request.CpuDeviceIdentity, null, 0, null, null),
            OmniIkComputeBackend.Cpu,
            request.CpuDeviceIdentity,
            null,
            cpuBundle,
            cudaEnvironmentSnapshot: null,
            cudaVisibleOrdinal: null,
            cudaEnvironmentSnapshotSha256: null,
            cudaMappingVerified: false,
            effectiveCudaEnvironment: null,
            deviceEnvironmentSnapshot: null,
            deviceEnvironmentSnapshotSha256: null,
            nativeDeviceOrdinal: null,
            nativeDeviceMappingVerified: false);
        return new OmniIkBackendSelectionDecision(
            cpuSpace,
            cpuExecution,
            "No compatible verified GPU route was available; selected the separately verified CPU bundle.",
            IsCpuFallback: true,
            rejected);
    }

    /// <summary>
    /// A running process may be reused only when all model/embedding/runtime configuration,
    /// backend, device, source, and bundle fields are internally coherent and yield the same hash.
    /// </summary>
    public static bool CanReuseRuntime(
        OmniIkExecutionIdentity existing,
        OmniIkExecutionIdentity requested)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(requested);
        return IsExecutionIdentityValid(existing)
            && IsExecutionIdentityValid(requested)
            && string.Equals(existing.ExecutionIdentitySha256, requested.ExecutionIdentitySha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A vector space can be reopened across different execution profiles only when a verified
    /// parity certificate covers the exact model/configuration and exact pair of execution IDs.
    /// Without that evidence, CPU/GPU (or device-to-device) mixing is rejected.
    /// </summary>
    public static bool CanReuseEmbeddingSpace(
        OmniIkBackendSelectionDecision existing,
        OmniIkBackendSelectionDecision requested,
        IReadOnlyList<OmniIkEmbeddingCompatibilityCertificate> certificates,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(certificates);

        if (!IsDecisionCoherent(existing) || !IsDecisionCoherent(requested))
        {
            reason = "A public decision record has inconsistent model/configuration fields or a stale identity hash; reuse is denied.";
            return false;
        }

        if (!string.Equals(existing.EmbeddingSpace.SpaceSha256, requested.EmbeddingSpace.SpaceSha256, StringComparison.OrdinalIgnoreCase))
        {
            reason = "The model or embedding configuration differs; the vectors belong to different spaces.";
            return false;
        }

        if (CanReuseRuntime(existing.Execution, requested.Execution))
        {
            reason = "The embedding-space key and exact execution identity match.";
            return true;
        }

        foreach (var certificate in certificates)
        {
            if (certificate is null || !IsParityCertificateValid(certificate, existing, requested))
            {
                continue;
            }

            reason = $"A verified parity certificate ({certificate.ValidationPolicyId}) covers both execution profiles and its documented tolerances.";
            return true;
        }

        reason = "Execution profiles differ and no verified numeric-and-retrieval parity certificate covers them; vector-space reuse is denied.";
        return false;
    }

    /// <summary>
    /// Runtime fallback is safe only before any vector response is published. The caller must
    /// discard all partial batch data and return the identity of the CPU route actually used.
    /// </summary>
    public static bool MayFallbackToCpu(OmniIkRuntimeFailurePhase phase) => phase is
        OmniIkRuntimeFailurePhase.Preflight or
        OmniIkRuntimeFailurePhase.ProcessStart or
        OmniIkRuntimeFailurePhase.ModelLoad or
        OmniIkRuntimeFailurePhase.ServerReadyBeforeFirstResponse or
        OmniIkRuntimeFailurePhase.FirstRequestBeforePublish;

    private static string? GetGpuRejectionReason(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device)
    {
        if (string.IsNullOrWhiteSpace(device.DeviceIdentity))
        {
            return "Stable device identity is missing.";
        }

        var bundle = request.GpuBundle;
        if (bundle is null || !IsBundleEvidenceValid(bundle))
        {
            return "No verified GPU bundle is available.";
        }

        if (!bundle.EnabledBackends.Contains(device.Backend))
        {
            return "The verified GPU bundle does not enable this backend.";
        }

        if (request.RequestedGpuLayers <= 0)
        {
            return "The requested GPU route has no layers to offload; CPU mode must be selected instead.";
        }

        var nativeRouteRejection = device.Backend == OmniIkComputeBackend.Cuda
            ? GetCudaNativeRouteRejectionReason(request, device)
            : GetExperimentalNativeRouteRejectionReason(request, device);
        if (nativeRouteRejection is not null)
        {
            return nativeRouteRejection;
        }

        var unavailableCpuFeatures = bundle.CpuRequiredFeatures & ~request.CpuAvailableFeatures;
        if (unavailableCpuFeatures != OmniIkCpuInstructionSet.None)
        {
            return $"The GPU bundle's CPU-side kernels require unavailable host instructions: {unavailableCpuFeatures}.";
        }

        if (!device.DriverAvailable)
        {
            return "The backend driver is unavailable.";
        }

        if (!device.BackendRuntimeAvailable)
        {
            return "The backend runtime/API is unavailable.";
        }

        if (!device.ModelMetadataCompatible)
        {
            return "Model/backend compatibility has not been verified from model metadata.";
        }

        if (device.FreeDeviceMemoryBytes < request.RequiredFreeDeviceMemoryBytes)
        {
            return "Available device memory is below the model-specific requirement and reserve.";
        }

        if (device.Backend == OmniIkComputeBackend.Cuda)
        {
            if (device.CudaComputeCapability is not int capability || capability < 75)
            {
                return "CUDA requires compute capability 7.5 (Turing) or newer for this fork.";
            }

            if (!bundle.SupportedCudaComputeCapabilities.Contains(capability))
            {
                return $"The verified bundle does not contain CUDA code for compute capability {capability}.";
            }
        }
        else if (device.Backend == OmniIkComputeBackend.Vulkan)
        {
            if (device.RuntimeApiVersion is null || device.RuntimeApiVersion < MinimumVulkanRuntimeVersion)
            {
                return "Vulkan runtime API 1.2 or newer is required by the fork.";
            }

            if (!request.AllowExperimentalGpuBackends || !device.ExperimentalBackendValidated)
            {
                return "Vulkan is experimental in this fork and lacks explicit model/device validation.";
            }
        }
        else if (device.Backend == OmniIkComputeBackend.HipBlas)
        {
            if (!request.AllowExperimentalGpuBackends || !device.ExperimentalBackendValidated)
            {
                return "ROCm/HIPBLAS is experimental in this fork and lacks explicit model/device validation.";
            }
        }
        else
        {
            return "Unsupported GPU backend.";
        }

        return null;
    }

    private static string? GetCudaNativeRouteRejectionReason(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device)
    {
        var snapshot = request.CudaEnvironmentSnapshot;
        if (snapshot is null)
        {
            return "CUDA_VISIBLE_DEVICES/CUDA_DEVICE_ORDER environment state was not captured; refusing to infer CUDA ordinals from NVML indices.";
        }

        if (!IsCudaUuid(device.DeviceIdentity))
        {
            return "CUDA selection requires a full stable GPU UUID; NVML or display indices are not accepted.";
        }

        if (!snapshot.CudaVisibleDevicesWasSet)
        {
            if (device.NativeDeviceSelector is not null
                && !string.Equals(device.NativeDeviceSelector, "CUDA0", StringComparison.Ordinal))
            {
                return "With no inherited CUDA_VISIBLE_DEVICES mask, only the isolated selected UUID at CUDA0 is valid.";
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(snapshot.CudaVisibleDevicesValue))
        {
            return "CUDA_VISIBLE_DEVICES is present but empty; GPU visibility must not be overridden.";
        }

        if (!device.CudaMappingVerified
            || device.CudaVisibleOrdinal is not int visibleOrdinal
            || visibleOrdinal < 0)
        {
            return "CUDA_VISIBLE_DEVICES is inherited; a CUDA UUID-to-visible-ordinal mapping under this exact environment is required.";
        }

        var expectedSnapshotSha256 = ComputeCudaEnvironmentSnapshotSha256(snapshot);
        if (!string.Equals(device.CudaEnvironmentSnapshotSha256, expectedSnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            return "CUDA device mapping was captured under a different CUDA_VISIBLE_DEVICES/CUDA_DEVICE_ORDER snapshot.";
        }

        if (!string.Equals(device.DeviceEnvironmentSnapshotSha256, expectedSnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            return "CUDA device-environment hash is absent or differs from the verified CUDA visibility snapshot.";
        }

        if (!device.NativeDeviceMappingVerified || device.NativeDeviceOrdinal != visibleOrdinal)
        {
            return "CUDA's generic backend mapping evidence does not match its verified visible ordinal.";
        }

        var expectedNativeSelector = $"CUDA{visibleOrdinal}";
        if (!string.Equals(device.NativeDeviceSelector, expectedNativeSelector, StringComparison.Ordinal))
        {
            return $"CUDA native selector must match the verified visible ordinal ({expectedNativeSelector}).";
        }

        return null;
    }

    private static string? GetExperimentalNativeRouteRejectionReason(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device)
    {
        if (!IsNativeDeviceSelectorValid(device.NativeDeviceSelector))
        {
            return "An exact backend-native device selector from verified runtime inventory is required; stable hardware IDs are not CLI selectors.";
        }

        if (!device.NativeDeviceMappingVerified
            || device.NativeDeviceOrdinal is not int ordinal
            || ordinal < 0)
        {
            return "The experimental backend has no verified stable-device-to-native-ordinal mapping under the captured device environment.";
        }

        var snapshot = request.DeviceEnvironmentSnapshot;
        if (snapshot is null)
        {
            return "The exact backend visibility environment snapshot was not captured; experimental GPU routing is disabled.";
        }

        if (!IsBackendEnvironmentSnapshotComplete(snapshot, device.Backend))
        {
            return "The backend visibility snapshot is missing an allowlisted variable or contains an unexpected variable.";
        }

        if (HasEmptyBackendVisibilityMask(snapshot, device.Backend))
        {
            return "A present-but-empty backend device mask blocks GPU routing; it is not overridden.";
        }

        if (!TryComputeDeviceEnvironmentSnapshotSha256(snapshot, out var expectedSnapshotHash))
        {
            return "The backend visibility environment snapshot is malformed or contains unsupported variables.";
        }

        if (!string.Equals(device.DeviceEnvironmentSnapshotSha256, expectedSnapshotHash, StringComparison.OrdinalIgnoreCase))
        {
            return "The native device mapping was captured under a different backend visibility environment.";
        }

        var expectedNativeSelector = device.Backend switch
        {
            OmniIkComputeBackend.HipBlas => $"ROCm{ordinal}",
            OmniIkComputeBackend.Vulkan => $"Vulkan{ordinal}",
            _ => null
        };
        if (expectedNativeSelector is null
            || !string.Equals(device.NativeDeviceSelector, expectedNativeSelector, StringComparison.Ordinal))
        {
            return $"The native device token does not match the verified visible ordinal ({expectedNativeSelector ?? "unsupported backend"}).";
        }

        return null;
    }

    private static string? GetSelectedDeviceEnvironmentSnapshotSha256(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device) => device.Backend == OmniIkComputeBackend.Cuda
            ? request.CudaEnvironmentSnapshot is null
                ? null
                : ComputeCudaEnvironmentSnapshotSha256(request.CudaEnvironmentSnapshot)
            : request.DeviceEnvironmentSnapshot is not null
                ? ComputeDeviceEnvironmentSnapshotSha256(request.DeviceEnvironmentSnapshot)
                : null;

    public static string ComputeCudaEnvironmentSnapshotSha256(OmniIkCudaEnvironmentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!IsCudaEnvironmentSnapshotConsistent(snapshot))
        {
            throw new ArgumentException("CUDA environment snapshot presence flags and values are inconsistent.", nameof(snapshot));
        }

        return OmniIkCudaEnvironmentFingerprint.ComputeSha256(snapshot);
    }

    public static string ComputeDeviceEnvironmentSnapshotSha256(OmniIkBackendEnvironmentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return OmniIkBackendEnvironmentFingerprint.ComputeSha256(snapshot);
    }

    private static bool TryComputeDeviceEnvironmentSnapshotSha256(
        OmniIkBackendEnvironmentSnapshot snapshot,
        out string hash)
    {
        try
        {
            hash = ComputeDeviceEnvironmentSnapshotSha256(snapshot);
            return IsSha256(hash);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException)
        {
            hash = string.Empty;
            return false;
        }
    }

    private static bool IsCudaEnvironmentSnapshotConsistent(OmniIkCudaEnvironmentSnapshot snapshot) =>
        snapshot.CudaVisibleDevicesWasSet == (snapshot.CudaVisibleDevicesValue is not null)
        && snapshot.CudaDeviceOrderWasSet == (snapshot.CudaDeviceOrderValue is not null);

    private static bool IsCudaUuid(string deviceIdentity) =>
        deviceIdentity.StartsWith("GPU-", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParse(deviceIdentity.AsSpan(4), out _);

    internal static string CanonicalCudaUuid(string deviceIdentity) =>
        $"GPU-{Guid.Parse(deviceIdentity.AsSpan(4)):D}";

    private static string ResolveNativeDeviceSelector(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device) => device.Backend == OmniIkComputeBackend.Cuda
            && request.CudaEnvironmentSnapshot is { CudaVisibleDevicesWasSet: false }
                ? "CUDA0"
                : device.NativeDeviceSelector!;

    private static OmniIkCudaEnvironmentSnapshot? ResolveEffectiveCudaEnvironment(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device)
    {
        if (device.Backend != OmniIkComputeBackend.Cuda)
        {
            return null;
        }

        var snapshot = request.CudaEnvironmentSnapshot!;
        return snapshot.CudaVisibleDevicesWasSet
            ? snapshot
            : snapshot with
            {
                CudaVisibleDevicesWasSet = true,
                CudaVisibleDevicesValue = CanonicalCudaUuid(device.DeviceIdentity)
            };
    }

    private static OmniIkBackendEnvironmentSnapshot? ResolveEffectiveDeviceEnvironment(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeDeviceEvidence device) => device.Backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan
            ? request.DeviceEnvironmentSnapshot
            : null;

    private static bool IsBundleEvidenceValid(OmniIkRuntimeBundleEvidence bundle) =>
        bundle.ManifestVerified
        && IsSha256(bundle.BundleSha256)
        && IsCommit(bundle.SourceCommit)
        && bundle.RuntimeManifestSha256 is not null
        && (string.IsNullOrEmpty(bundle.RuntimeManifestSha256) || IsSha256(bundle.RuntimeManifestSha256))
        && bundle.EnabledBackends is not null
        && bundle.SupportedCudaComputeCapabilities is not null;

    private static int GetBackendPriority(OmniIkComputeDeviceEvidence device) => device.Backend switch
    {
        OmniIkComputeBackend.Cuda => 0,
        OmniIkComputeBackend.HipBlas => 1,
        OmniIkComputeBackend.Vulkan => 2,
        _ => 3
    };

    private static string ResolveRuntimeConfigurationSha256(
        OmniIkBackendSelectionRequest request,
        OmniIkComputeBackend backend,
        string stableDeviceIdentity,
        string? nativeDeviceSelector,
        int gpuLayers,
        OmniIkCudaEnvironmentSnapshot? effectiveCudaEnvironment,
        OmniIkBackendEnvironmentSnapshot? effectiveDeviceEnvironment)
    {
        var fingerprint = request.RuntimeConfigurationSha256Resolver(
            backend,
            stableDeviceIdentity,
            nativeDeviceSelector,
            gpuLayers,
            effectiveCudaEnvironment,
            effectiveDeviceEnvironment);
        ValidateSha256(fingerprint, nameof(request.RuntimeConfigurationSha256Resolver));
        return fingerprint;
    }

    private static (OmniIkEmbeddingSpaceIdentity Space, OmniIkExecutionIdentity Execution) CreateIdentities(
        string modelSha256,
        string embeddingConfigurationSha256,
        string runtimeConfigurationSha256,
        OmniIkComputeBackend backend,
        string deviceIdentity,
        string? nativeDeviceSelector,
        OmniIkRuntimeBundleEvidence bundle,
        OmniIkCudaEnvironmentSnapshot? cudaEnvironmentSnapshot,
        int? cudaVisibleOrdinal,
        string? cudaEnvironmentSnapshotSha256,
        bool cudaMappingVerified,
        OmniIkCudaEnvironmentSnapshot? effectiveCudaEnvironment,
        OmniIkBackendEnvironmentSnapshot? deviceEnvironmentSnapshot,
        string? deviceEnvironmentSnapshotSha256,
        int? nativeDeviceOrdinal,
        bool nativeDeviceMappingVerified)
    {
        var model = modelSha256.ToUpperInvariant();
        var configuration = embeddingConfigurationSha256.ToUpperInvariant();
        var runtimeConfiguration = runtimeConfigurationSha256.ToUpperInvariant();
        var normalizedDeviceIdentity = NormalizeDeviceIdentity(deviceIdentity);
        var runtimeManifestSha256 = bundle.RuntimeManifestSha256.ToUpperInvariant();
        var normalizedNativeDeviceSelector = nativeDeviceSelector is null
            ? null
            : NormalizeNativeDeviceSelector(nativeDeviceSelector);
        if (backend == OmniIkComputeBackend.Cuda)
        {
            ArgumentNullException.ThrowIfNull(cudaEnvironmentSnapshot);
            ArgumentNullException.ThrowIfNull(effectiveCudaEnvironment);
            ValidateSha256(cudaEnvironmentSnapshotSha256!, nameof(cudaEnvironmentSnapshotSha256));
            if (!string.Equals(cudaEnvironmentSnapshotSha256, ComputeCudaEnvironmentSnapshotSha256(cudaEnvironmentSnapshot), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(deviceEnvironmentSnapshotSha256, cudaEnvironmentSnapshotSha256, StringComparison.OrdinalIgnoreCase)
                || deviceEnvironmentSnapshot is not null
                || nativeDeviceOrdinal != cudaVisibleOrdinal
                || nativeDeviceMappingVerified != cudaMappingVerified
                || !IsCudaExecutionEnvironmentCoherent(
                    normalizedDeviceIdentity,
                    normalizedNativeDeviceSelector,
                    cudaEnvironmentSnapshot,
                    effectiveCudaEnvironment,
                    cudaVisibleOrdinal,
                    cudaMappingVerified))
            {
                throw new ArgumentException("CUDA execution environment evidence is inconsistent.", nameof(cudaEnvironmentSnapshot));
            }
        }
        else if (cudaEnvironmentSnapshot is not null
            || cudaVisibleOrdinal is not null
            || cudaEnvironmentSnapshotSha256 is not null
            || cudaMappingVerified
            || effectiveCudaEnvironment is not null)
        {
            throw new ArgumentException("CUDA environment evidence is only valid for a CUDA execution identity.", nameof(cudaEnvironmentSnapshot));
        }

        if (backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan)
        {
            ArgumentNullException.ThrowIfNull(deviceEnvironmentSnapshot);
            ValidateSha256(deviceEnvironmentSnapshotSha256!, nameof(deviceEnvironmentSnapshotSha256));
            if (!nativeDeviceMappingVerified
                || nativeDeviceOrdinal is not int ordinal
                || ordinal < 0
                || !string.Equals(deviceEnvironmentSnapshotSha256, ComputeDeviceEnvironmentSnapshotSha256(deviceEnvironmentSnapshot), StringComparison.OrdinalIgnoreCase)
                || !IsExperimentalNativeSelector(backend, normalizedNativeDeviceSelector, ordinal))
            {
                throw new ArgumentException("Experimental backend mapping must match the captured environment and exact native ordinal.", nameof(deviceEnvironmentSnapshot));
            }
        }
        else if (deviceEnvironmentSnapshot is not null)
        {
            throw new ArgumentException("The generic backend environment snapshot is only used for ROCm/HIP and Vulkan.", nameof(deviceEnvironmentSnapshot));
        }

        if (backend == OmniIkComputeBackend.Cpu)
        {
            if (deviceEnvironmentSnapshotSha256 is not null || nativeDeviceOrdinal is not null || nativeDeviceMappingVerified)
            {
                throw new ArgumentException("CPU identities cannot carry GPU device-mapping evidence.", nameof(deviceEnvironmentSnapshotSha256));
            }
        }
        else if (backend != OmniIkComputeBackend.Cuda && (deviceEnvironmentSnapshotSha256 is null || nativeDeviceOrdinal is null || !nativeDeviceMappingVerified))
        {
            throw new ArgumentException("Experimental GPU identities require exact mapping evidence.", nameof(deviceEnvironmentSnapshotSha256));
        }
        var bundleSha256 = bundle.BundleSha256.ToUpperInvariant();
        var sourceCommit = bundle.SourceCommit.ToLowerInvariant();
        var spaceFingerprint = CreateFingerprint("omniik-embedding-space-v1", model, configuration);
        var executionFingerprint = CreateExecutionFingerprint(
            model,
            configuration,
            runtimeConfiguration,
            backend,
            normalizedDeviceIdentity,
            normalizedNativeDeviceSelector,
            cudaEnvironmentSnapshot,
            cudaEnvironmentSnapshotSha256,
            cudaVisibleOrdinal,
            cudaMappingVerified,
            effectiveCudaEnvironment,
            deviceEnvironmentSnapshot,
            deviceEnvironmentSnapshotSha256,
            nativeDeviceOrdinal,
            nativeDeviceMappingVerified,
            bundleSha256,
            sourceCommit,
            runtimeManifestSha256);
        return (
            new OmniIkEmbeddingSpaceIdentity(model, configuration, spaceFingerprint),
            new OmniIkExecutionIdentity(
                model,
                configuration,
                runtimeConfiguration,
                backend,
                normalizedDeviceIdentity,
                normalizedNativeDeviceSelector,
                cudaEnvironmentSnapshot,
                cudaEnvironmentSnapshotSha256?.ToUpperInvariant(),
                cudaVisibleOrdinal,
                cudaMappingVerified,
                effectiveCudaEnvironment,
                deviceEnvironmentSnapshot,
                deviceEnvironmentSnapshotSha256?.ToUpperInvariant(),
                nativeDeviceOrdinal,
                nativeDeviceMappingVerified,
                bundleSha256,
                sourceCommit,
                executionFingerprint)
            {
                RuntimeManifestSha256 = runtimeManifestSha256
            });
    }

    private static string CreateExecutionFingerprint(
        string modelSha256,
        string embeddingConfigurationSha256,
        string runtimeConfigurationSha256,
        OmniIkComputeBackend backend,
        string deviceIdentity,
        string? nativeDeviceSelector,
        OmniIkCudaEnvironmentSnapshot? cudaEnvironmentSnapshot,
        string? cudaEnvironmentSnapshotSha256,
        int? cudaVisibleOrdinal,
        bool cudaMappingVerified,
        OmniIkCudaEnvironmentSnapshot? effectiveCudaEnvironment,
        OmniIkBackendEnvironmentSnapshot? deviceEnvironmentSnapshot,
        string? deviceEnvironmentSnapshotSha256,
        int? nativeDeviceOrdinal,
        bool nativeDeviceMappingVerified,
        string bundleSha256,
        string sourceCommit,
        string runtimeManifestSha256)
    {
        var values = new[]
        {
            "omniik-execution-identity-v3",
            modelSha256.ToUpperInvariant(),
            embeddingConfigurationSha256.ToUpperInvariant(),
            runtimeConfigurationSha256.ToUpperInvariant(),
            backend.ToString().ToUpperInvariant(),
            NormalizeDeviceIdentity(deviceIdentity),
            NormalizeNativeDeviceSelector(nativeDeviceSelector),
            cudaEnvironmentSnapshot is null ? "NO-CUDA-SNAPSHOT" : ComputeCudaEnvironmentSnapshotSha256(cudaEnvironmentSnapshot),
            cudaEnvironmentSnapshotSha256?.ToUpperInvariant() ?? string.Empty,
            cudaVisibleOrdinal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            cudaMappingVerified ? "MAPPED" : "UNMAPPED",
            effectiveCudaEnvironment is null ? "NO-EFFECTIVE-CUDA-ENV" : ComputeCudaEnvironmentSnapshotSha256(effectiveCudaEnvironment),
            deviceEnvironmentSnapshot is null ? "NO-BACKEND-ENV" : ComputeDeviceEnvironmentSnapshotSha256(deviceEnvironmentSnapshot),
            deviceEnvironmentSnapshotSha256?.ToUpperInvariant() ?? string.Empty,
            nativeDeviceOrdinal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            nativeDeviceMappingVerified ? "MAPPED" : "UNMAPPED",
            bundleSha256.ToUpperInvariant(),
            sourceCommit.ToLowerInvariant()
        };

        // Preserve the established v3 canonical bytes for v1 manifests. V2 manifests use a new
        // domain and append their externally pinned raw-byte digest to prevent cross-manifest reuse.
        if (string.IsNullOrEmpty(runtimeManifestSha256))
        {
            return CreateFingerprint(values);
        }

        values[0] = "omniik-execution-identity-v4";
        return CreateFingerprint([.. values, runtimeManifestSha256.ToUpperInvariant()]);
    }

    private static string CreateFingerprint(params string[] values)
    {
        var canonical = string.Join(
            ';',
            values.Select(value => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static bool IsDecisionCoherent(OmniIkBackendSelectionDecision decision)
    {
        if (decision.EmbeddingSpace is null || decision.Execution is null)
        {
            return false;
        }

        var space = decision.EmbeddingSpace;
        var execution = decision.Execution;
        return IsEmbeddingSpaceIdentityValid(space)
            && IsExecutionIdentityValid(execution)
            && string.Equals(space.ModelSha256, execution.ModelSha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(space.EmbeddingConfigurationSha256, execution.EmbeddingConfigurationSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEmbeddingSpaceIdentityValid(OmniIkEmbeddingSpaceIdentity space) =>
        IsSha256(space.ModelSha256)
        && IsSha256(space.EmbeddingConfigurationSha256)
        && IsSha256(space.SpaceSha256)
        && string.Equals(
            space.SpaceSha256,
            CreateFingerprint(
                "omniik-embedding-space-v1",
                space.ModelSha256.ToUpperInvariant(),
                space.EmbeddingConfigurationSha256.ToUpperInvariant()),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsExecutionIdentityValid(OmniIkExecutionIdentity execution) =>
        IsSha256(execution.ModelSha256)
        && IsSha256(execution.EmbeddingConfigurationSha256)
        && IsSha256(execution.RuntimeConfigurationSha256)
        && IsSha256(execution.BundleSha256)
        && execution.RuntimeManifestSha256 is not null
        && (string.IsNullOrEmpty(execution.RuntimeManifestSha256) || IsSha256(execution.RuntimeManifestSha256))
        && IsCommit(execution.SourceCommit)
        && IsSha256(execution.ExecutionIdentitySha256)
        && Enum.IsDefined(typeof(OmniIkComputeBackend), execution.Backend)
        && !string.IsNullOrWhiteSpace(execution.DeviceIdentity)
        && (execution.Backend == OmniIkComputeBackend.Cpu
            ? execution.NativeDeviceSelector is null
            : IsNativeDeviceSelectorValid(execution.NativeDeviceSelector))
        && IsExecutionEnvironmentCoherent(execution)
        && string.Equals(
            execution.ExecutionIdentitySha256,
            CreateExecutionFingerprint(
                execution.ModelSha256,
                execution.EmbeddingConfigurationSha256,
                execution.RuntimeConfigurationSha256,
                execution.Backend,
                execution.DeviceIdentity,
                execution.NativeDeviceSelector,
                execution.CudaEnvironmentSnapshot,
                execution.CudaEnvironmentSnapshotSha256,
                execution.CudaVisibleOrdinal,
                execution.CudaMappingVerified,
                execution.EffectiveCudaEnvironment,
                execution.DeviceEnvironmentSnapshot,
                execution.DeviceEnvironmentSnapshotSha256,
                execution.NativeDeviceOrdinal,
                execution.NativeDeviceMappingVerified,
                execution.BundleSha256,
                execution.SourceCommit,
                execution.RuntimeManifestSha256),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsExecutionEnvironmentCoherent(OmniIkExecutionIdentity execution)
    {
        try
        {
            if (execution.Backend == OmniIkComputeBackend.Cpu)
            {
                return execution.CudaEnvironmentSnapshot is null
                    && execution.CudaEnvironmentSnapshotSha256 is null
                    && execution.CudaVisibleOrdinal is null
                    && !execution.CudaMappingVerified
                    && execution.EffectiveCudaEnvironment is null
                    && execution.DeviceEnvironmentSnapshot is null
                    && execution.DeviceEnvironmentSnapshotSha256 is null
                    && execution.NativeDeviceOrdinal is null
                    && !execution.NativeDeviceMappingVerified;
            }

            if (execution.Backend == OmniIkComputeBackend.Cuda)
            {
                return execution.CudaEnvironmentSnapshot is not null
                    && execution.EffectiveCudaEnvironment is not null
                    && execution.CudaEnvironmentSnapshotSha256 is { } cudaHash
                    && IsSha256(cudaHash)
                    && string.Equals(cudaHash, ComputeCudaEnvironmentSnapshotSha256(execution.CudaEnvironmentSnapshot), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(execution.DeviceEnvironmentSnapshotSha256, cudaHash, StringComparison.OrdinalIgnoreCase)
                    && execution.DeviceEnvironmentSnapshot is null
                    && execution.NativeDeviceOrdinal == execution.CudaVisibleOrdinal
                    && execution.NativeDeviceMappingVerified == execution.CudaMappingVerified
                    && IsCudaExecutionEnvironmentCoherent(
                        execution.DeviceIdentity,
                        execution.NativeDeviceSelector,
                        execution.CudaEnvironmentSnapshot,
                        execution.EffectiveCudaEnvironment,
                        execution.CudaVisibleOrdinal,
                        execution.CudaMappingVerified);
            }

            if (execution.Backend is OmniIkComputeBackend.HipBlas or OmniIkComputeBackend.Vulkan)
            {
                return execution.CudaEnvironmentSnapshot is null
                    && execution.CudaEnvironmentSnapshotSha256 is null
                    && execution.CudaVisibleOrdinal is null
                    && !execution.CudaMappingVerified
                    && execution.EffectiveCudaEnvironment is null
                    && execution.DeviceEnvironmentSnapshot is not null
                    && execution.DeviceEnvironmentSnapshotSha256 is { } deviceHash
                    && IsSha256(deviceHash)
                    && string.Equals(deviceHash, ComputeDeviceEnvironmentSnapshotSha256(execution.DeviceEnvironmentSnapshot), StringComparison.OrdinalIgnoreCase)
                    && IsBackendEnvironmentSnapshotComplete(execution.DeviceEnvironmentSnapshot, execution.Backend)
                    && !HasEmptyBackendVisibilityMask(execution.DeviceEnvironmentSnapshot, execution.Backend)
                    && execution.NativeDeviceOrdinal is int ordinal
                    && ordinal >= 0
                    && execution.NativeDeviceMappingVerified
                    && IsExperimentalNativeSelector(execution.Backend, execution.NativeDeviceSelector, ordinal);
            }

            return false;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static bool IsCudaExecutionEnvironmentCoherent(
        string deviceIdentity,
        string? nativeDeviceSelector,
        OmniIkCudaEnvironmentSnapshot raw,
        OmniIkCudaEnvironmentSnapshot effective,
        int? visibleOrdinal,
        bool mappingVerified)
    {
        if (!IsCudaEnvironmentSnapshotConsistent(raw)
            || !IsCudaEnvironmentSnapshotConsistent(effective)
            || !IsCudaUuid(deviceIdentity)
            || visibleOrdinal is not int ordinal
            || ordinal < 0)
        {
            return false;
        }

        if (!raw.CudaVisibleDevicesWasSet)
        {
            return mappingVerified
                && ordinal == 0
                && string.Equals(nativeDeviceSelector, "CUDA0", StringComparison.Ordinal)
                && effective.CudaVisibleDevicesWasSet
                && string.Equals(effective.CudaVisibleDevicesValue, deviceIdentity, StringComparison.OrdinalIgnoreCase)
                && effective.CudaDeviceOrderWasSet == raw.CudaDeviceOrderWasSet
                && string.Equals(effective.CudaDeviceOrderValue, raw.CudaDeviceOrderValue, StringComparison.Ordinal);
        }

        return mappingVerified
            && !string.IsNullOrWhiteSpace(raw.CudaVisibleDevicesValue)
            && raw == effective
            && string.Equals(nativeDeviceSelector, $"CUDA{ordinal}", StringComparison.Ordinal);
    }

    private static bool IsExperimentalNativeSelector(
        OmniIkComputeBackend backend,
        string? selector,
        int ordinal)
    {
        var expected = backend switch
        {
            OmniIkComputeBackend.HipBlas => $"ROCm{ordinal}",
            OmniIkComputeBackend.Vulkan => $"Vulkan{ordinal}",
            _ => null
        };
        return expected is not null && string.Equals(selector, expected, StringComparison.Ordinal);
    }

    private static bool IsBackendEnvironmentSnapshotComplete(
        OmniIkBackendEnvironmentSnapshot snapshot,
        OmniIkComputeBackend backend)
    {
        var expectedNames = backend switch
        {
            OmniIkComputeBackend.HipBlas => new[]
            {
                "HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES", "HSA_VISIBLE_DEVICES", "CUDA_VISIBLE_DEVICES",
                "GPU_DEVICE_ORDINAL", "HSA_OVERRIDE_GFX_VERSION", "HIP_PLATFORM", "HCC_AMDGPU_TARGET"
            },
            OmniIkComputeBackend.Vulkan => new[]
            {
                "GGML_VK_VISIBLE_DEVICES", "VK_ICD_FILENAMES", "VK_DRIVER_FILES", "VK_INSTANCE_LAYERS",
                "VK_LAYER_PATH", "VK_ADD_LAYER_PATH", "VK_LOADER_LAYERS_ENABLE", "VK_LOADER_LAYERS_DISABLE",
                "VK_LOADER_DRIVERS_SELECT", "VK_LOADER_DRIVERS_DISABLE", "VK_LOADER_FEATURES"
            },
            _ => Array.Empty<string>()
        };

        return expectedNames.Length > 0
            && snapshot.Variables is not null
            && snapshot.Variables.Count == expectedNames.Length
            && snapshot.Variables.All(item => item is not null && !string.IsNullOrWhiteSpace(item.Name))
            && snapshot.Variables.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(expectedNames);
    }

    private static bool HasEmptyBackendVisibilityMask(
        OmniIkBackendEnvironmentSnapshot snapshot,
        OmniIkComputeBackend backend)
    {
        var names = backend switch
        {
            OmniIkComputeBackend.HipBlas => new HashSet<string>(
                ["HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES", "HSA_VISIBLE_DEVICES", "CUDA_VISIBLE_DEVICES", "GPU_DEVICE_ORDINAL"],
                StringComparer.OrdinalIgnoreCase),
            OmniIkComputeBackend.Vulkan => new HashSet<string>(["GGML_VK_VISIBLE_DEVICES"], StringComparer.OrdinalIgnoreCase),
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        };

        return snapshot.Variables.Any(item =>
            names.Contains(item.Name)
            && item.WasSet
            && string.IsNullOrWhiteSpace(item.Value));
    }

    private static bool IsParityCertificateValid(
        OmniIkEmbeddingCompatibilityCertificate certificate,
        OmniIkBackendSelectionDecision first,
        OmniIkBackendSelectionDecision second)
    {
        if (!certificate.ManifestVerified
            || !certificate.ParityValidated
            || !IsSha256(certificate.CertificateSha256)
            || !IsSha256(certificate.ValidationEvidenceSha256)
            || !IsSha256(certificate.FirstRuntimeConfigurationSha256)
            || !IsSha256(certificate.SecondRuntimeConfigurationSha256)
            || !string.Equals(certificate.ModelSha256, first.EmbeddingSpace.ModelSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(certificate.ModelSha256, second.EmbeddingSpace.ModelSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(certificate.EmbeddingConfigurationSha256, first.EmbeddingSpace.EmbeddingConfigurationSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(certificate.EmbeddingConfigurationSha256, second.EmbeddingSpace.EmbeddingConfigurationSha256, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(certificate.ValidationPolicyId)
            || string.IsNullOrWhiteSpace(certificate.NumericalToleranceDescription)
            || string.IsNullOrWhiteSpace(certificate.RetrievalToleranceDescription))
        {
            return false;
        }

        var directPair = string.Equals(certificate.FirstRuntimeConfigurationSha256, first.Execution.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(certificate.SecondRuntimeConfigurationSha256, second.Execution.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(certificate.FirstExecutionIdentitySha256, first.Execution.ExecutionIdentitySha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(certificate.SecondExecutionIdentitySha256, second.Execution.ExecutionIdentitySha256, StringComparison.OrdinalIgnoreCase);
        var reversePair = string.Equals(certificate.FirstRuntimeConfigurationSha256, second.Execution.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(certificate.SecondRuntimeConfigurationSha256, first.Execution.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(certificate.FirstExecutionIdentitySha256, second.Execution.ExecutionIdentitySha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(certificate.SecondExecutionIdentitySha256, first.Execution.ExecutionIdentitySha256, StringComparison.OrdinalIgnoreCase);
        return directPair || reversePair;
    }

    private static string NormalizeDeviceIdentity(string deviceIdentity) => deviceIdentity.Trim().ToUpperInvariant();

    private static string NormalizeNativeDeviceSelector(string? nativeDeviceSelector)
    {
        if (nativeDeviceSelector is null)
        {
            return string.Empty;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(nativeDeviceSelector);
        if (nativeDeviceSelector.Contains(',') || nativeDeviceSelector.Contains('\r') || nativeDeviceSelector.Contains('\n'))
        {
            throw new ArgumentException("The backend-native selector must be one exact device token.", nameof(nativeDeviceSelector));
        }

        return nativeDeviceSelector.Trim();
    }

    private static bool IsNativeDeviceSelectorValid(string? nativeDeviceSelector) =>
        !string.IsNullOrWhiteSpace(nativeDeviceSelector)
        && !nativeDeviceSelector.Contains(',')
        && !nativeDeviceSelector.Contains('\r')
        && !nativeDeviceSelector.Contains('\n')
        && string.Equals(nativeDeviceSelector, nativeDeviceSelector.Trim(), StringComparison.Ordinal);

    private static void ValidateSha256(string value, string parameterName)
    {
        if (!IsSha256(value))
        {
            throw new ArgumentException("Expected a 64-character SHA-256 fingerprint.", parameterName);
        }
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static bool IsCommit(string? value) =>
        value is { Length: 40 } && value.All(Uri.IsHexDigit);
}
