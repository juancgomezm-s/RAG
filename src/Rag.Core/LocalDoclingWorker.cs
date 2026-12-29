using System.ComponentModel;
using System.Diagnostics;

namespace Rag.Core;

/// <summary>Consecutive pages of a PDF, with the total number of pages of the file.</summary>
public sealed record DocumentPdfWindow(int PageCount, DocumentPdfReport Report);

/// <summary>Reads a PDF of any admitted size in windows of pages, starting at the given page.</summary>
public delegate IAsyncEnumerable<DocumentPdfWindow> DocumentPdfWindowExtractor(string path, string extractor, int fromPage,
    CancellationToken cancellation);

public static class LocalDoclingWorker
{
    private const int DocumentFailureExitCode = 3;
    private static readonly TimeSpan WindowTimeout = TimeSpan.FromSeconds(300);
    private sealed record WindowLine(int PageCount, string Extractor, string SourceSha256, List<DocumentPdfPage> Pages);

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

    /// <summary>
    /// Runs the worker once for the whole file and returns one window of pages at a time. Only one window is in memory;
    /// the time limit applies to each window, not to the file.
    /// </summary>
    public static async IAsyncEnumerable<DocumentPdfWindow> ExtractPdfWindowsAsync(string python, string worker, string pdf, int fromPage,
        bool structured, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
    {
        Wire.Require(fromPage is >= 1 and <= DocumentPdfExtraction.MaxLargePages, "Página inicial fuera del documento.");
        var start = new ProcessStartInfo
        {
            FileName = Paths.Full(python), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new System.Text.UTF8Encoding(false, true),
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var arg in new[] { "-I", "-B", Paths.Full(worker), pdf, "--window-pages",
            DocumentPdfExtraction.WindowPages.ToString(System.Globalization.CultureInfo.InvariantCulture), "--from-page",
            fromPage.ToString(System.Globalization.CultureInfo.InvariantCulture) }) start.ArgumentList.Add(arg);
        if (structured) start.ArgumentList.Add("--structured");
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        Process? launched;
        try { launched = Process.Start(start); }
        catch (Win32Exception ex) { throw new InvalidOperationException("No se pudo iniciar el intérprete Docling configurado.", ex); }
        using var process = launched ?? throw new InvalidOperationException("No se pudo iniciar Docling.");
        try
        {
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var buffer = new char[64 * 1024];
            int position = 0, length = 0;
            while (true)
            {
                string? line;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(WindowTimeout);
                    try { line = await ReadLineAsync(deadline.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        throw new DocumentUnreadableException("PDF_TIMEOUT", DocumentLargeExtraction.Reason("PDF_TIMEOUT"));
                    }
                }
                if (line is null) break;
                var window = Wire.Decode<WindowLine>(line);
                yield return new(window.PageCount, new(window.Extractor, window.SourceSha256, window.Pages));
            }
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            var diagnostic = (await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode == DocumentFailureExitCode)
            {
                var code = diagnostic is "PDF_TOO_MANY_PAGES" or "PDF_INVALID_TEXT" ? diagnostic : "PDF_UNREADABLE";
                throw new DocumentUnreadableException(code, DocumentLargeExtraction.Reason(code));
            }
            Wire.Require(process.ExitCode == 0, "Docling no completó la extracción. " + (diagnostic.Length > 2000 ? diagnostic[^2000..] : diagnostic));

            async Task<string?> ReadLineAsync(CancellationToken token)
            {
                var text = new System.Text.StringBuilder();
                while (true)
                {
                    if (position == length)
                    {
                        position = 0;
                        length = await process.StandardOutput.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                        if (length == 0) return text.Length == 0 ? null : text.ToString();
                    }
                    var end = Array.IndexOf(buffer, '\n', position, length - position);
                    text.Append(buffer, position, (end < 0 ? length : end) - position);
                    Wire.Require(text.Length <= DocumentPdfExtraction.MaxReportUtf8Bytes, "Informe Docling fuera del presupuesto UTF-8.");
                    position = end < 0 ? length : end + 1;
                    if (end >= 0) return text.ToString();
                }
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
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
