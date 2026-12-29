namespace Rag.Core;

internal static partial class LibraryGenerationAdmission
{
    private static readonly AsyncLocal<Action<string>?> FileOpened = new();
    internal static IDisposable ObserveFileRead(Action<string> action)
    { var prior = FileOpened.Value; FileOpened.Value = action; return new Observation(() => FileOpened.Value = prior); }

    // Exact managed names only. Original indexes, legacy paths and external tools are
    // not made eligible by this helper. Backup siblings belong to the same admission.
    private static string? FileFamily(string path)
    {
        path = Paths.Full(path);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { path = path[..^suffix.Length]; break; }
        const string before = ".before.sqlite";
        if (path.EndsWith(".sqlite" + before, StringComparison.OrdinalIgnoreCase)) path = path[..^before.Length];
        return Location(path) is not null ? path : null;
    }

    /// <summary>Its opens are admitted one at a time: a second concurrent one of the same generation is refused, not queued.</summary>
    internal static bool IsManagedFile(string path) => FileFamily(path) is not null;

    // Lock order: caller's workspace/library guards (if any), admission gate,
    // lock-free validated state/binding, shared tenure; then the OS file handle.
    // All coordination opens fail immediately if busy; no retry or lock wait.
    internal static FileStream OpenFamilyRead(string path, FileShare share = FileShare.Read,
        int bufferSize = 65536, FileOptions options = FileOptions.SequentialScan)
    {
        var family = FileFamily(path); IDisposable? tenure = null; FileStream? stream = null;
        try
        {
            if (family is not null)
            {
                Paths.NoLinks(path);
                // File inspection/copy names an exact known generation. It need not
                // be selected, but cannot invent identity or bypass a durable closure.
                tenure = Enter(family, PinIfPresent(family), selected: false);
            }
            stream = new FamilyStream(path, share, bufferSize, options, tenure);
            if (tenure is not null) FileOpened.Value?.Invoke(Paths.Full(path)); // Scoped fixture only.
            return stream;
        }
        catch { if (stream is not null) stream.Dispose(); else tenure?.Dispose(); throw; }
    }

    private sealed class FamilyStream(string path, FileShare share, int bufferSize, FileOptions options, IDisposable? tenure)
        : FileStream(path, FileMode.Open, FileAccess.Read, share, bufferSize, options)
    {
        private IDisposable? _tenure = tenure;
        private void Release() => Interlocked.Exchange(ref _tenure, null)?.Dispose();
        protected override void Dispose(bool disposing)
        { try { base.Dispose(disposing); } finally { if (disposing) Release(); } }
        public override async ValueTask DisposeAsync()
        { try { await base.DisposeAsync().ConfigureAwait(false); } finally { Release(); } }
    }
}
