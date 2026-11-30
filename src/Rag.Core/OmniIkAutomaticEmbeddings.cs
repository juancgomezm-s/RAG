using System.Text.Json;
using Rag.Inference.OmniIk;

namespace Rag.Core;

public sealed record OmniIkAutomaticEmbeddingProfile(string Provider, OmniIkEmbeddingProfile Cpu,
    long RequiredHostBytes, OmniIkAutomaticGpuProfile? Gpu = null);

public sealed record OmniIkAutomaticGpuProfile(string RuntimeManifestPath, string BundleSha256,
    int Port, int Layers, long RequiredDeviceBytes)
{
    public string? ExpectedManifestSha256 { get; init; }
}

internal sealed record OmniIkRouteObservation(long HostBytes, OmniIkCpuInstructionSet CpuFeatures,
    OmniIkRuntimeBundleEvidence? CpuBundle, OmniIkRuntimeBundleEvidence? GpuBundle,
    IReadOnlyList<OmniIkComputeDeviceEvidence> Devices, OmniIkCudaEnvironmentSnapshot? CudaEnvironment,
    string Diagnostic, OmniIkBackendEnvironmentSnapshot? DeviceEnvironment = null);

internal interface IOmniIkAutomaticHost
{
    Task<OmniIkRouteObservation> ObserveAsync(OmniIkAutomaticEmbeddingProfile profile,
        OmniIkRuntimeRequest cpu, bool probeGpu, CancellationToken cancellation);

    Task<List<double[]>> EmbedAsync(OmniIkRuntimeRequest request, OmniIkExecutionIdentity execution,
        IReadOnlyList<string> texts, int dimensions, int batchSize, bool allowReplay, CancellationToken cancellation);
}

// Only the host that verified cleanup may return this recoverable failure.
internal sealed class OmniIkDiscardedAttemptException(OmniIkRuntimeFailurePhase phase,
    bool verifiedOwnStop, int? remainingLeases, Exception cause)
    : InvalidOperationException(verifiedOwnStop && remainingLeases == 0
        ? "Se descartó el lote de GPU y se verificó el cierre de su instancia."
        : "Se descartó el lote de GPU y el cierre de la instancia quedó sin verificar.", cause)
{
    internal OmniIkRuntimeFailurePhase Phase { get; } = phase;
    internal bool CanReplay => verifiedOwnStop && remainingLeases == 0 && OmniIkBackendSelector.MayFallbackToCpu(Phase);
}

public sealed partial class DocumentInferenceProviders
{
    private IOmniIkAutomaticHost AutomaticHost { get; init; } = new WindowsOmniIkAutomaticHost();

    internal DocumentInferenceProviders(IOmniIkDocumentSessions omniIk, IOmniIkAutomaticHost automaticHost)
        : this(omniIk) => AutomaticHost = automaticHost;

    private DocumentEmbeddingConfiguration ReadAutomaticOmniIkEmbeddings(string json)
    {
        var profile = Wire.Decode<OmniIkAutomaticEmbeddingProfile>(json);
        Wire.Require(profile.Cpu is not null && profile.Cpu.Provider == "omniik" && profile.RequiredHostBytes > 0,
            "El perfil automático necesita un paquete CPU y un presupuesto de RAM.");
        ValidateOmniIkEmbeddingProfile(profile.Cpu);
        var cpu = new ConfiguredOmniIk(_omniIk, profile.Cpu.Runtime, profile.Cpu.BundleSha256,
            profile.Cpu.Precision, OmniIkOperation.Embeddings);
        Wire.Require(cpu.Request.Port != 18321, "El perfil automático requiere un puerto propio.");
        if (profile.Gpu is { } gpu)
        {
            Wire.Require(Path.IsPathFullyQualified(gpu.RuntimeManifestPath)
                && !gpu.RuntimeManifestPath.StartsWith(@"\\", StringComparison.Ordinal)
                && gpu.BundleSha256 is { Length: 64 } && gpu.BundleSha256.All(Uri.IsHexDigit)
                && OmniIkManifestPin.IsSha256(gpu.ExpectedManifestSha256)
                && gpu.Port is >= 1024 and <= 65535 and not (5079 or 18321) && gpu.Port != cpu.Request.Port
                && gpu.Layers is >= 1 and <= 512 && gpu.RequiredDeviceBytes > 0,
                "La ruta GPU requiere manifiesto local, huellas de manifiesto y paquete, puerto propio, capas y presupuesto de memoria.");
        }

        var configuration = new OmniIkAutomaticConfiguration(profile, cpu.Request, cpu.Status, AutomaticHost);
        return new(configuration.Semantics, cpu.TimeoutSeconds, () => new AutomaticOmniIkEmbeddings(configuration),
            () => configuration.Status, resolvesExecutionAtUse: true);
    }
}

internal sealed class OmniIkAutomaticConfiguration
{
    internal OmniIkAutomaticConfiguration(OmniIkAutomaticEmbeddingProfile profile, OmniIkRuntimeRequest cpu,
        DocumentInferenceStatus initialStatus, IOmniIkAutomaticHost host)
    {
        Profile = profile;
        Cpu = cpu;
        Host = host;
        _status = initialStatus with { Provider = "omniik-auto" };
        Semantics = new(cpu.ModelId, Wire.Id("omniik-auto-semantics/1", Wire.Encode(new
        {
            cpu.ModelSha256, cpu.ModelRevision, profile.Cpu.Precision, profile.Cpu.Dimensions,
            cpu.ContextSize, cpu.Pooling, cpu.EmbeddingNormalize,
            profile.Cpu.DocumentPrefix, profile.Cpu.QueryPrefix
        })), profile.Cpu.Dimensions);
    }

    private DocumentInferenceStatus _status;
    internal DocumentInferenceStatus Status => Volatile.Read(ref _status);
    internal OmniIkAutomaticEmbeddingProfile Profile { get; }
    internal OmniIkRuntimeRequest Cpu { get; }
    internal IOmniIkAutomaticHost Host { get; }
    internal DocumentVectorSpace Semantics { get; }

    internal void Report(string outcome, string reason, OmniIkBackendSelectionDecision? route = null)
    {
        Volatile.Write(ref _status, Status with
        {
            LastAcquisition = outcome, RoutingReason = reason, Backend = route?.Execution.Backend.ToString(),
            Device = route?.Execution.DeviceIdentity, EmbeddingSpaceSha256 = route?.EmbeddingSpace.SpaceSha256,
            VectorCompatibilitySha256 = route is null ? null : SpaceOf(route).Revision,
            ExecutionSha256 = route?.Execution.ExecutionIdentitySha256,
            RuntimeManifestSha256 = route?.Execution.RuntimeManifestSha256 is { Length: 64 } manifestSha256 ? manifestSha256 : null,
            RuntimePort = route is null ? null : route.Execution.Backend == OmniIkComputeBackend.Cpu ? Cpu.Port : Profile.Gpu!.Port
        });
    }

    internal DocumentVectorSpace SpaceOf(OmniIkBackendSelectionDecision route)
    {
        var execution = route.Execution;
        // Keep the numerical provenance, even when the same package is moved or a visibility mask changes.
        var numericSettings = Wire.Encode(new
        {
            execution.Backend, execution.SourceCommit, execution.BundleSha256,
            Gpu = execution.Backend == OmniIkComputeBackend.Cpu ? null : execution.DeviceIdentity,
            Layers = execution.Backend == OmniIkComputeBackend.Cpu ? 0 : Profile.Gpu!.Layers,
            Cpu.Threads, Cpu.BatchSize, Cpu.MicroBatchSize, Profile.Cpu.InputBatchSize
        });
        return Semantics with { Revision = Wire.Id("omniik-vector-compatibility/1",
            route.EmbeddingSpace.SpaceSha256, numericSettings) };
    }

    private string? ManifestPin(OmniIkComputeBackend backend) => backend == OmniIkComputeBackend.Cpu
        ? Cpu.ExpectedManifestSha256 : Profile.Gpu!.ExpectedManifestSha256?.ToLowerInvariant();

    internal async Task<(OmniIkBackendSelectionDecision Route, string Reason)> SelectAsync(
        DocumentVectorSpace? expected, bool cpuOnly, CancellationToken cancellation)
    {
        var observeGpu = !cpuOnly && Profile.Gpu is not null;
        var observation = await Host.ObserveAsync(Profile, Cpu, observeGpu && expected is null, cancellation)
            .ConfigureAwait(false);
        var input = SelectionInput(observation, observeGpu && expected is null);

        if (expected is null)
        {
            var route = OmniIkBackendSelector.Select(input);
            return (route, Reason(route));
        }

        // A published index takes precedence over the preferred device today.
        try
        {
            var cpu = OmniIkBackendSelector.Select(input with { Devices = [] });
            if (SpaceOf(cpu) == expected) return (cpu, "Se conservó la ejecución CPU que produjo el índice.");
        }
        catch (OmniIkNoCompatibleRuntimeException) { }

        if (observeGpu)
        {
            observation = await Host.ObserveAsync(Profile, Cpu, true, cancellation).ConfigureAwait(false);
            input = SelectionInput(observation, true);
            foreach (var device in input.Devices)
            {
                try
                {
                    var route = OmniIkBackendSelector.Select(input with { Devices = [device], CpuBundle = null });
                    if (SpaceOf(route) == expected) return (route, Reason(route));
                }
                catch (OmniIkNoCompatibleRuntimeException) { }
            }
        }
        throw new InvalidOperationException("La ejecución que produjo el índice no está disponible con una ruta compatible. "
            + observation.Diagnostic + " La búsqueda léxica sigue disponible.");

        string Reason(OmniIkBackendSelectionDecision decision) => string.Join(" ", new[]
        {
            observation.Diagnostic, decision.Reason,
            string.Join(" ", decision.RejectedGpuCandidates.Select(item => item.Reason).Distinct(StringComparer.Ordinal))
        }.Where(part => part.Length > 0));

        OmniIkBackendSelectionRequest SelectionInput(OmniIkRouteObservation detected, bool includeGpu) => new(
            Cpu.ModelSha256, Semantics.Revision, Profile.Gpu?.Layers ?? 0,
            (backend, device, selector, layers, cuda, environment) =>
                OmniIkRuntimeSupervisor.ComputeRuntimeConfigurationSha256(RequestFor(backend, device, selector, layers, cuda, environment)),
            Profile.Gpu?.RequiredDeviceBytes ?? 1, detected.HostBytes, Profile.RequiredHostBytes, "CPU",
            detected.CpuFeatures, detected.GpuBundle, detected.CpuBundle, includeGpu ? detected.Devices : [],
            CudaEnvironmentSnapshot: detected.CudaEnvironment, DeviceEnvironmentSnapshot: detected.DeviceEnvironment);
    }

    internal OmniIkRuntimeRequest RequestFor(OmniIkExecutionIdentity execution) =>
        RequestFor(execution.Backend,
            execution.CudaEnvironmentSnapshot is { CudaVisibleDevicesWasSet: false }
                ? execution.EffectiveCudaEnvironment!.CudaVisibleDevicesValue! : execution.DeviceIdentity,
            execution.NativeDeviceSelector,
            execution.Backend == OmniIkComputeBackend.Cpu ? 0 : Profile.Gpu!.Layers,
            execution.CudaEnvironmentSnapshot, execution.DeviceEnvironmentSnapshot) with
        {
            RuntimeConfigurationSha256 = execution.RuntimeConfigurationSha256,
            CudaEnvironmentSnapshotSha256 = execution.CudaEnvironmentSnapshotSha256,
            CudaVisibleOrdinal = execution.CudaVisibleOrdinal,
            CudaMappingVerified = execution.CudaMappingVerified,
            NativeDeviceOrdinal = execution.NativeDeviceOrdinal,
            NativeDeviceMappingVerified = execution.NativeDeviceMappingVerified,
            DeviceEnvironmentSnapshotSha256 = execution.DeviceEnvironmentSnapshotSha256
        };

    private OmniIkRuntimeRequest RequestFor(OmniIkComputeBackend backend, string device, string? selector,
        int layers, OmniIkCudaEnvironmentSnapshot? cuda, OmniIkBackendEnvironmentSnapshot? environment)
    {
        var gpu = backend == OmniIkComputeBackend.Cpu ? null : Profile.Gpu;
        var ordinal = backend == OmniIkComputeBackend.Cuda && selector is { Length: > 4 }
            && int.TryParse(selector.AsSpan(4), out var parsed)
            ? parsed : (int?)null;
        var cudaDigest = cuda is null ? null : OmniIkBackendSelector.ComputeCudaEnvironmentSnapshotSha256(cuda);
        return Cpu with
        {
            RuntimeManifestPath = gpu?.RuntimeManifestPath ?? Cpu.RuntimeManifestPath, Port = gpu?.Port ?? Cpu.Port,
            ExpectedManifestSha256 = ManifestPin(backend),
            Backend = backend, DeviceIdentity = device, NativeDeviceSelector = selector, GpuLayers = layers,
            CudaEnvironmentSnapshot = cuda, CudaVisibleOrdinal = ordinal, CudaMappingVerified = ordinal.HasValue,
            CudaEnvironmentSnapshotSha256 = cudaDigest, DeviceEnvironmentSnapshotSha256 = cudaDigest,
            DeviceEnvironmentSnapshot = environment, NativeDeviceOrdinal = ordinal, NativeDeviceMappingVerified = ordinal.HasValue
        };
    }
}

internal sealed class AutomaticOmniIkEmbeddings(OmniIkAutomaticConfiguration configuration)
    : IDocumentEmbeddings, IRoutedDocumentEmbeddings
{
    public DocumentVectorSpace Space => configuration.Semantics;

    public async Task<DocumentVectorSpace> SelectSpaceAsync(DocumentVectorSpace? expected, CancellationToken cancellation)
    {
        var (route, _) = await configuration.SelectAsync(expected, cpuOnly: false, cancellation).ConfigureAwait(false);
        return configuration.SpaceOf(route);
    }

    public async Task<DocumentEmbeddingBatch> EmbedAsync(IReadOnlyList<string> texts, bool query,
        DocumentVectorSpace? expected, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(configuration.Cpu.RequestTimeout);
        try
        {
            var (route, reason) = await configuration.SelectAsync(expected, cpuOnly: false, deadline.Token).ConfigureAwait(false);
            var prefix = query ? configuration.Profile.Cpu.QueryPrefix : configuration.Profile.Cpu.DocumentPrefix;
            var input = texts.Select(text => prefix + text).ToArray();
            try
            {
                return await Attempt(route, reason, "Verified").ConfigureAwait(false);
            }
            catch (OmniIkDiscardedAttemptException ex) when (expected is null && route.Execution.Backend != OmniIkComputeBackend.Cpu
                && !deadline.IsCancellationRequested && ex.CanReplay)
            {
                // The failed attempt owns its buffer and returned no vectors. Re-check RAM and replay from the beginning.
                var (cpu, cpuReason) = await configuration.SelectAsync(null, cpuOnly: true, deadline.Token).ConfigureAwait(false);
                return await Attempt(cpu, $"Se descartó el intento GPU ({ex.Phase}). {cpuReason}", "FallbackToCpu").ConfigureAwait(false);
            }

            async Task<DocumentEmbeddingBatch> Attempt(OmniIkBackendSelectionDecision route, string reason, string outcome)
            {
                var execution = route.Execution;
                List<double[]> result = input.Length == 0 ? [] : await configuration.Host.EmbedAsync(configuration.RequestFor(execution),
                    execution, input, Space.Dimensions, configuration.Profile.Cpu.InputBatchSize,
                    allowReplay: expected is null && execution.Backend != OmniIkComputeBackend.Cpu, deadline.Token).ConfigureAwait(false);
                Wire.Require(result.Count == input.Length, "OmniIk devolvió una cantidad de vectores distinta del lote.");
                foreach (var vector in result) Workspace.ValidateHybridVector(vector, Space.Dimensions);
                deadline.Token.ThrowIfCancellationRequested();
                configuration.Report(outcome, reason, route);
                return new(configuration.SpaceOf(route), result);
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            configuration.Report("Unavailable", "Se agotó el plazo de la operación de embeddings.");
            throw new InvalidOperationException("Se agotó el plazo de la operación de embeddings.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or InvalidOperationException or OmniIkApiException or OmniIkRuntimeStartupException)
        {
            configuration.Report("Unavailable", "La ruta de embeddings no pudo verificarse.");
            throw new InvalidOperationException("OmniIk no pudo completar los embeddings con una ruta verificable. " + ex.Message, ex);
        }
    }

    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => Unbound();
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => Unbound();
    private static Task<List<double[]>> Unbound() => Task.FromException<List<double[]>>(
        new InvalidOperationException("El perfil automático requiere una operación que conserve el espacio del lote."));
    public void Dispose() { }
}
