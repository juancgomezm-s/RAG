using System.Runtime.InteropServices;
using Rag.Inference.OmniIk;

namespace Rag.Core;

internal sealed record WindowsCudaObservation(OmniIkCudaEnvironmentSnapshot Environment,
    IReadOnlyList<OmniIkComputeDeviceEvidence> Devices, string Diagnostic);

internal static class WindowsCudaInventory
{
    private const int ComputeMajor = 75;
    private const int ComputeMinor = 76;
    private static readonly object Gate = new();
    private static OmniIkCudaEnvironmentSnapshot? _initializedUnder;

    internal static WindowsCudaObservation Observe(CancellationToken cancellation)
    {
        lock (Gate)
        {
            cancellation.ThrowIfCancellationRequested();
            var snapshot = Capture();
            var mask = snapshot.CudaVisibleDevicesValue?.Split(',');
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                return Reject("El inventario CUDA requiere Windows x64.");
            if (snapshot.CudaVisibleDevicesWasSet
                && (mask is null || mask.Length > 32 || mask.Any(value => !IsFullUuid(value))
                    || mask.Distinct(StringComparer.OrdinalIgnoreCase).Count() != mask.Length))
                return Reject("CUDA_VISIBLE_DEVICES no ofrece una lista verificable de UUID completos.");
            if (_initializedUnder is not null && _initializedUnder != snapshot)
                return Reject("El entorno CUDA cambió después de inicializar su inventario.");
            try
            {
                if (CuInit(0) != 0) return Reject("El controlador CUDA no inicializó su API de inventario.");
                _initializedUnder = snapshot;
                if (CuDeviceGetCount(out var count) != 0 || count is < 1 or > 32
                    || mask is not null && count != mask.Length)
                    return Reject("La enumeración CUDA no acredita dispositivos visibles bajo la máscara.");
                if (NvmlInit() != 0) return Reject("NVML no pudo comprobar la memoria libre por UUID.");
                try
                {
                    var digest = OmniIkBackendSelector.ComputeCudaEnvironmentSnapshotSha256(snapshot);
                    List<OmniIkComputeDeviceEvidence> devices = [];
                    for (var ordinal = 0; ordinal < count; ordinal++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (CuDeviceGet(out var device, ordinal) != 0 || CuDeviceGetUuid(out var raw, device) != 0)
                            return Reject("El controlador no acreditó el UUID de un ordinal CUDA visible.");
                        var uuid = "GPU-" + new Guid(raw.ToByteArray(), bigEndian: true).ToString("D");
                        if (mask is not null && !string.Equals(mask[ordinal], uuid, StringComparison.OrdinalIgnoreCase))
                            return Reject("El mapeo CUDA observado difiere del orden de UUID heredado.");
                        if (CuDeviceGetAttribute(out var major, ComputeMajor, device) != 0
                            || CuDeviceGetAttribute(out var minor, ComputeMinor, device) != 0
                            || NvmlGetHandleByUuid(uuid, out var nvml) != 0 || NvmlGetMemory(nvml, out var memory) != 0
                            || memory.Free > memory.Total || memory.Free > long.MaxValue)
                            continue;
                        var nativeOrdinal = mask is null ? 0 : ordinal;
                        devices.Add(new(OmniIkComputeBackend.Cuda, uuid, uuid, (long)memory.Free,
                            DriverAvailable: true, BackendRuntimeAvailable: false, ModelMetadataCompatible: false,
                            CudaComputeCapability: major * 10 + minor, NativeDeviceSelector: $"CUDA{nativeOrdinal}",
                            CudaVisibleOrdinal: nativeOrdinal, CudaEnvironmentSnapshotSha256: digest, CudaMappingVerified: true,
                            NativeDeviceOrdinal: nativeOrdinal, DeviceEnvironmentSnapshotSha256: digest, NativeDeviceMappingVerified: true));
                    }
                    if (snapshot != Capture()) return Reject("El entorno CUDA cambió durante el inventario.");
                    return new(snapshot, devices, devices.Count == 0
                        ? "CUDA carece de un UUID con capacidad y memoria acreditadas." : "CUDA y NVML acreditaron UUID, ordinal visible, capacidad y memoria.");
                }
                finally { _ = NvmlShutdown(); }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                return Reject("El controlador o la API CUDA/NVML de Windows no están disponibles.");
            }

            WindowsCudaObservation Reject(string reason) => new(snapshot, [], reason);
        }
    }

    private static OmniIkCudaEnvironmentSnapshot Capture()
    {
        var mask = Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES");
        var order = Environment.GetEnvironmentVariable("CUDA_DEVICE_ORDER");
        return new(mask is not null, mask, order is not null, order);
    }

    private static bool IsFullUuid(string value) => value.StartsWith("GPU-", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(value.AsSpan(4), "D", out _);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory { public ulong Total, Free, Used; }

    [DllImport("nvcuda.dll", EntryPoint = "cuInit", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CuInit(uint flags);
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetCount", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CuDeviceGetCount(out int count);
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGet", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CuDeviceGet(out int device, int ordinal);
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetUuid_v2", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CuDeviceGetUuid(out Guid uuid, int device);
    [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetAttribute", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CuDeviceGetAttribute(out int value, int attribute, int device);
    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlInit();
    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlShutdown();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByUUID", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlGetHandleByUuid([MarshalAs(UnmanagedType.LPStr)] string uuid, out IntPtr handle);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlGetMemory(IntPtr handle, out NvmlMemory memory);
}
