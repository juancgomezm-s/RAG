using System.Diagnostics;
namespace Rag.Core;

public sealed partial class Workspace
{
    // Test synchronization seam. No caller-supplied state or permissions.
    internal Action<bool>? DocumentLibraryAccessWaiting { get; set; }
    private FileStream OpenLibraryAccessLock(string path, bool sharedRead, bool readOnly, CancellationToken cancellation)
    {
        var clock = Stopwatch.StartNew(); var observed = false;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            Paths.NoLinks(path);
            if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("El bloqueo de biblioteca no puede ser un enlace.");
            try
            {
                // Preserve the original OS sharing protocol. A reader never
                // reads ACL/publication state until it has acquired this lock.
                if (readOnly || sharedRead && File.Exists(path))
                    return new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(5))
                    throw new IOException("La biblioteca esta ocupada por una operacion de acceso o publicacion. Intenta de nuevo en unos segundos.", ex);
                if (!observed) { observed = true; DocumentLibraryAccessWaiting?.Invoke(sharedRead); }
                if (cancellation.WaitHandle.WaitOne(10)) cancellation.ThrowIfCancellationRequested();
            }
        }
    }
}
