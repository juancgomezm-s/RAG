using System.Text.Json;

namespace Rag.Core;

/// <summary>Persisted connector state. One JSON document, replaced atomically under a cross-process lock.</summary>
internal sealed class ExternalConnectorState
{
    public int Format { get; set; } = 1;
    public List<ExternalConnectorSource> Sources { get; set; } = [];
    public Dictionary<string, List<ExternalConnectorItem>> Items { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, bool> PendingPublication { get; set; } = new(StringComparer.Ordinal);
    public List<ExternalConnectorRun> Runs { get; set; } = [];
}

internal sealed class ExternalConnectorStore
{
    internal const int MaxRunsPerSource = 40;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _directory;
    private readonly string _file;
    private readonly string _lockFile;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal ExternalConnectorStore(string stateDirectory)
    {
        _directory = Path.Combine(Paths.Full(stateDirectory), "external-connectors");
        _file = Path.Combine(_directory, "connectors.json");
        _lockFile = Path.Combine(_directory, "connectors.lock");
    }

    internal string DirectoryPath => _directory;

    internal T Read<T>(Func<ExternalConnectorState, T> read) => Locked(state => (read(state), false));

    internal T Update<T>(Func<ExternalConnectorState, T> change) => Locked(state => (change(state), true));

    private T Locked<T>(Func<ExternalConnectorState, (T Result, bool Write)> action)
    {
        _gate.Wait();
        try
        {
            Directory.CreateDirectory(_directory);
            using var fileLock = AcquireFileLock();
            var state = File.Exists(_file)
                ? JsonSerializer.Deserialize<ExternalConnectorState>(File.ReadAllBytes(_file), Json) ?? new()
                : new ExternalConnectorState();
            Wire.Require(state.Format == 1, "Formato de configuración de conectores no admitido.");
            var (result, write) = action(state);
            if (write)
            {
                foreach (var group in state.Runs.GroupBy(r => r.SourceId).ToList())
                    foreach (var old in group.OrderByDescending(r => r.StartedUtc).Skip(MaxRunsPerSource).ToList())
                        state.Runs.Remove(old);
                var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Json));
                File.Move(temp, _file, overwrite: true);
            }
            return result;
        }
        finally { _gate.Release(); }
    }

    private FileStream AcquireFileLock()
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try { return new FileStream(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(50); }
        }
    }
}
