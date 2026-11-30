using System.ComponentModel;
using System.Diagnostics;

namespace Rag.Core;

public static class LocalDoclingWorker
{
    public const string StructuredExtractor = "docling-native/2.139.0+core.2.99.0+parse.7.22.1/structured.1";

    public static async Task<DocumentPdfReport> ExtractPdfBytesAsync(string python, string worker,
        byte[] verifiedBytes, string expectedSha256, CancellationToken cancellation, bool structured = false)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(verifiedBytes);
        Wire.Require(verifiedBytes.Length is > 0 and <= 1024 * 1024,
            "El PDF debe tener entre 1 byte y 1 MiB.");
        var bytes = verifiedBytes.ToArray();
        Wire.Require(bytes.Length >= 5 && bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8),
            "Los bytes no contienen una cabecera PDF válida.");
        var actualSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        Wire.Require(expectedSha256 is { Length: 64 } &&
            expectedSha256.All(Uri.IsHexDigit) && string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase),
            "La huella SHA-256 de los bytes PDF no coincide.");

        cancellation.ThrowIfCancellationRequested();
        var tempPath = Path.Combine(Path.GetTempPath(), $"rag-pdf-preview-{Guid.NewGuid():N}.pdf");
        var writeCompleted = false;
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await stream.WriteAsync(bytes, cancellation).ConfigureAwait(false);
                await stream.FlushAsync(cancellation).ConfigureAwait(false);
            }
            writeCompleted = true;
            cancellation.ThrowIfCancellationRequested();
            return await ExtractPdfAsync(python, worker, tempPath, cancellation, structured).ConfigureAwait(false);
        }
        finally
        {
            // Preserve a partially written file as evidence if creating/writing the temporary failed.
            if (writeCompleted && File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public static async Task<DocumentPdfReport> ExtractPdfAsync(string python, string worker, string pdf,
        CancellationToken cancellation, bool structured = false)
    {
        var start = new ProcessStartInfo
        {
            FileName = Paths.Full(python), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new System.Text.UTF8Encoding(false, true)
        };
        foreach (var arg in new[] { "-I", "-B", Paths.Full(worker), pdf }) start.ArgumentList.Add(arg);
        if (structured) start.ArgumentList.Add("--structured");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(180));
        Process? launched;
        try { launched = Process.Start(start); }
        catch (Win32Exception ex) { throw new InvalidOperationException("No se pudo iniciar el intérprete Docling configurado.", ex); }
        using var process = launched ?? throw new InvalidOperationException("No se pudo iniciar Docling.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var error = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var report = await output.ConfigureAwait(false);
            var diagnostic = await error.ConfigureAwait(false);
            Wire.Require(process.ExitCode == 0, "Docling no completó la extracción. " + diagnostic.Trim());
            Wire.Require(System.Text.Encoding.UTF8.GetByteCount(report) <= DocumentPdfExtraction.MaxReportUtf8Bytes,
                "Informe Docling fuera del presupuesto UTF-8.");
            return Wire.Decode<DocumentPdfReport>(report);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            cancellation.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Se agotó el tiempo del worker Docling.");
        }
    }
}
