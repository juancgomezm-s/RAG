using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Rag.Inference.OmniIk;

namespace Rag.Core;

internal sealed class WindowsOmniIkAutomaticHost(OmniIkRuntimeLifetime? lifetime = null) : IOmniIkAutomaticHost
{
    private const long MiB = 1024 * 1024;
    private const string QwenQ8 = "06507c7b42688469c4e7298b0a1e16deff06caf291cf0a5b278c308249c3e439";

    public async Task<OmniIkRouteObservation> ObserveAsync(OmniIkAutomaticEmbeddingProfile profile,
        OmniIkRuntimeRequest cpu, bool probeGpu, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var model = new FileInfo(cpu.ModelPath);
        Wire.Require(model.Exists && model.Length > 0 && profile.RequiredHostBytes >= checked(model.Length + 512 * MiB),
            "El presupuesto de RAM debe cubrir los pesos locales y al menos 512 MiB de reserva.");
        var cpuBundle = await VerifyBundleAsync(cpu.RuntimeManifestPath, profile.Cpu.BundleSha256,
            profile.Cpu.Runtime.ExpectedManifestSha256, cancellation).ConfigureAwait(false);
        Wire.Require(cpuBundle.Manifest.CpuOnly, "El perfil CPU automático requiere un paquete exclusivamente CPU.");
        var host = AvailablePhysicalBytes();
        var features = OmniIkCpuInstructionSetDetector.GetAvailable();
        var observation = new OmniIkRouteObservation(host, features,
            ExternalDependenciesAvailable(cpuBundle, "CPU") ? cpuBundle.BundleEvidence : null,
            null, [], null, "Se evaluó el presupuesto de RAM y las instrucciones CPU.");
        if (!probeGpu || profile.Gpu is not { } gpu) return observation;

        var (package, rejected) = await InspectGpuPackageAsync(gpu.RuntimeManifestPath, gpu.BundleSha256,
            gpu.ExpectedManifestSha256, cancellation)
            .ConfigureAwait(false);
        if (package is null) return observation with { Diagnostic = rejected! };
        if (GpuPackageRejection(cpuBundle.Manifest, package.Manifest) is { } incompatible)
            return observation with { Diagnostic = incompatible };
        observation = observation with { GpuBundle = package.BundleEvidence };
        const string experimental = "HIP/ROCm y Vulkan requieren evidencia real de compatibilidad y mapeo para este perfil.";
        if (!package.BundleEvidence.EnabledBackends.Contains(OmniIkComputeBackend.Cuda))
            return observation with { Diagnostic = experimental };
        if (!ExternalDependenciesAvailable(package, "CPU", "CUDA"))
            return observation with { Diagnostic = "Faltan dependencias verificables de CUDA. " + experimental };
        if (host < profile.RequiredHostBytes)
            return observation with { Diagnostic = "RAM física insuficiente para el perfil CUDA." };
        if (cpu.ModelSha256 != QwenQ8 || cpu.ContextSize > 1024 || cpu.BatchSize > 1024
            || cpu.Pooling != "last" || cpu.EmbeddingNormalize != 2 || profile.Cpu.Dimensions != 1024
            || gpu.Layers != 29 || model.Length != 639150592 || gpu.RequiredDeviceBytes < 2048 * MiB)
            return observation with { Diagnostic = "Falta acreditar el modelo, capas o presupuesto VRAM para CUDA. " + experimental };
        await using (var bytes = model.OpenRead())
        {
            var modelHash = Convert.ToHexString(await SHA256.HashDataAsync(bytes, cancellation).ConfigureAwait(false));
            Wire.Require(modelHash.Equals(QwenQ8, StringComparison.OrdinalIgnoreCase), "La huella de los pesos Qwen difiere.");
        }

        var inventory = WindowsCudaInventory.Observe(cancellation);
        return observation with { CudaEnvironment = inventory.Environment,
            Devices = inventory.Devices.Select(device => device with
                { ModelMetadataCompatible = true, BackendRuntimeAvailable = true }).ToArray(),
            Diagnostic = inventory.Diagnostic + " " + experimental };
    }

    public async Task<List<double[]>> EmbedAsync(OmniIkRuntimeRequest request, OmniIkExecutionIdentity execution,
        IReadOnlyList<string> texts, int dimensions, int batchSize, bool allowReplay, CancellationToken cancellation)
    {
        // Keep the manifest stable between verification and acquisition.
        using var manifest = new FileStream(request.RuntimeManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var verified = await OmniIkManifestPin.VerifyAsync(manifest, execution.BundleSha256, request.ExpectedManifestSha256, cancellation)
            .ConfigureAwait(false);
        Wire.Require(string.Equals(verified.BundleEvidence.RuntimeManifestSha256, execution.RuntimeManifestSha256,
            StringComparison.OrdinalIgnoreCase), "El manifiesto verificado difiere del que seleccionó la ruta.");
        var owner = lifetime ?? new OmniIkRuntimeLifetime();
        try
        {
            return await owner.RunWithRetirementAsync(request, RunBatchAsync,
                error => allowReplay && execution.Backend != OmniIkComputeBackend.Cpu && IsRecoverableRequestFailure(error),
                cancellation).ConfigureAwait(false);
        }
        catch (OmniIkRuntimeAttemptRetiredException ex)
        {
            throw new OmniIkDiscardedAttemptException(OmniIkRuntimeFailurePhase.FirstRequestBeforePublish,
                verifiedOwnStop: true, remainingLeases: 0, ex);
        }
        catch (OmniIkRuntimeStartupException ex) when (allowReplay && execution.Backend != OmniIkComputeBackend.Cpu
            && ex.CleanupVerified && !cancellation.IsCancellationRequested && OmniIkBackendSelector.MayFallbackToCpu(ex.FailurePhase))
        {
            throw new OmniIkDiscardedAttemptException(ex.FailurePhase, verifiedOwnStop: true, remainingLeases: 0, ex);
        }
        finally
        {
            if (lifetime is null) await owner.ShutdownAsync(CancellationToken.None).ConfigureAwait(false);
        }

        async Task<List<double[]>> RunBatchAsync(OmniIkRuntimeLease lease, CancellationToken token)
        {
            var actual = lease.Identity;
            Wire.Require(actual.Backend == execution.Backend && actual.Operation == OmniIkOperation.Embeddings
                && actual.DeviceIdentity.Equals(execution.DeviceIdentity, StringComparison.OrdinalIgnoreCase)
                && actual.RuntimeBundleSha256.Equals(execution.BundleSha256, StringComparison.OrdinalIgnoreCase)
                && string.Equals(actual.RuntimeManifestSha256, execution.RuntimeManifestSha256, StringComparison.OrdinalIgnoreCase)
                && actual.RuntimeConfigurationSha256.Equals(execution.RuntimeConfigurationSha256, StringComparison.OrdinalIgnoreCase)
                && actual.SourceCommit.Equals(execution.SourceCommit, StringComparison.OrdinalIgnoreCase)
                && actual.ModelSha256.Equals(execution.ModelSha256, StringComparison.OrdinalIgnoreCase)
                && actual.ModelId == request.ModelId && actual.ModelRevision == request.ModelRevision
                && actual.GpuLayers == request.GpuLayers && actual.NativeDeviceSelector == execution.NativeDeviceSelector
                && actual.CudaEnvironmentSnapshot == execution.CudaEnvironmentSnapshot
                && actual.EffectiveCudaEnvironmentSnapshot == execution.EffectiveCudaEnvironment,
                "La instancia adquirida difiere de la identidad de ejecución seleccionada.");
            var client = lease.CreateApiClient(new OmniIkApiClientOptions { RequestTimeout = request.RequestTimeout });
            var vectors = new List<double[]>(texts.Count);
            foreach (var batch in texts.Chunk(batchSize))
            {
                token.ThrowIfCancellationRequested();
                var reply = await client.EmbedAsync(new(actual.Alias, batch), token).ConfigureAwait(false);
                Wire.Require(reply.Dimensions == dimensions && reply.Embeddings.Count == batch.Length,
                    "OmniIk devolvió una forma de lote incompatible.");
                foreach (var vector in reply.Embeddings)
                {
                    var values = Array.ConvertAll(vector.Values.ToArray(), value => (double)value);
                    Workspace.ValidateHybridVector(values, dimensions);
                    vectors.Add(values);
                }
            }
            await lease.RevalidateAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return vectors;
        }
    }

    private static bool IsRecoverableRequestFailure(Exception ex) => ex is OmniIkApiTransportException
        or OmniIkApiHttpException { StatusCode: HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable };

    internal static string? GpuPackageRejection(OmniIkRuntimeManifest cpu, OmniIkRuntimeManifest candidate)
    {
        if (candidate.CpuOnly)
            return "Se rechazó el paquete GPU configurado porque el manifiesto verificado declara exclusivamente CPU.";
        if (!string.Equals(candidate.SourceCommit, cpu.SourceCommit, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(candidate.SourceArchiveSha256, cpu.SourceArchiveSha256, StringComparison.OrdinalIgnoreCase))
            return "Se rechazó el paquete GPU configurado porque su commit o archivo de fuente difiere del paquete CPU.";
        return null;
    }

    internal static async Task<(VerifiedOmniIkRuntimeManifest? Package, string? Rejection)> InspectGpuPackageAsync(
        string path, string expected, string? expectedManifestSha256, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        try
        {
            return (await VerifyBundleAsync(path, expected, expectedManifestSha256, cancellation).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            cancellation.ThrowIfCancellationRequested();
            var reason = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "falta el manifiesto o un archivo requerido",
                JsonException or InvalidDataException => "el manifiesto, el contenido o la huella son inválidos",
                _ => "el manifiesto o un archivo requerido no se puede leer"
            };
            return (null, $"Se rechazó el paquete GPU configurado porque {reason}.");
        }
    }

    private static async Task<VerifiedOmniIkRuntimeManifest> VerifyBundleAsync(string path, string expected,
        string? expectedManifestSha256, CancellationToken cancellation)
    {
        await using var manifest = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await OmniIkManifestPin.VerifyAsync(manifest, expected, expectedManifestSha256, cancellation).ConfigureAwait(false);
    }

    private static bool ExternalDependenciesAvailable(VerifiedOmniIkRuntimeManifest bundle, params string[] backends)
    {
        var external = bundle.Manifest.RuntimeDependencies.Where(dependency =>
            dependency.Kind == OmniIkRuntimeDependencyKind.External && backends.Contains(dependency.Backend, StringComparer.OrdinalIgnoreCase));
        var declared = external.Select(dependency => dependency.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (backends.Contains("CUDA", StringComparer.Ordinal) && !declared.Contains("nvcuda.dll")) return false;
        // The independently supported legacy manifest already attests these installed prerequisites.
        if (bundle.Manifest.SchemaVersion == 1)
            return new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll" }
                .All(name => File.Exists(Path.Combine(Environment.SystemDirectory, name)));
        return external.All(dependency =>
        {
            var path = Path.Combine(Environment.SystemDirectory, dependency.Name);
            return File.Exists(path)
                && Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var version)
                && Version.TryParse(dependency.MinimumVersion, out var minimum) && version >= minimum;
        });
    }

    internal static long AvailablePhysicalBytes()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) && status.AvailablePhysical <= long.MaxValue ? (long)status.AvailablePhysical : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
