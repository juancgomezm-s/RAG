using Rag.Core;

namespace Rag.Web;

internal sealed record CodeSourceChange(string? Id, string? Folder, string? Title, bool? Active, AnalysisProfile? Profile,
    int ExpectedRevision, Guid OperationId);
internal sealed record CodeFollowUpSource(string Id, string Title, string State);
internal sealed record CodeFollowUpRow(string SourceId, string SourceTitle, CodeDiscoveryFollowUp Item);

internal sealed partial class ManagedCodeSources
{
    private readonly string _state;
    private readonly string? _scope;
    private readonly WorkspaceStore? _catalog;
    private readonly Dictionary<string,string> _analysisStateCopies = new(StringComparer.Ordinal);
    private readonly bool _exclusiveAnalysisMounts;
    private readonly AblCodeSynthesisConfiguration? _ablCodeSynthesisConfiguration;

    public ManagedCodeSources(string state, string? scope, string? legacyCode, string? documents,
        string? analysisSourceId = null, string? analysisStateDirectory = null,
        AblCodeSynthesisConfiguration? ablCodeSynthesisConfiguration = null,
        IReadOnlyDictionary<string,string>? analysisStateCopies = null)
    {
        _state = Paths.Full(state);
        _ablCodeSynthesisConfiguration = ablCodeSynthesisConfiguration;
        _exclusiveAnalysisMounts = analysisStateCopies is not null;
        Wire.Require(analysisStateCopies is null || analysisSourceId is null && analysisStateDirectory is null,
            "No mezcle un montaje individual con la lista de montajes de lectura.");
        Wire.Require((analysisSourceId is null) == (analysisStateDirectory is null),
            "El montaje de análisis requiere fuente y copia de estado.");
        if (analysisSourceId is not null)
        {
            Wire.Require(scope is not null && ValidKey(analysisSourceId) && Path.IsPathFullyQualified(analysisStateDirectory!)
                && Directory.Exists(analysisStateDirectory), "La fuente o copia de estado de análisis no es válida.");
            AddMount(analysisSourceId,analysisStateDirectory!);
        }
        if(analysisStateCopies is not null)
        {
            Wire.Require(scope is not null && analysisStateCopies.Count is >0 and <=8,"Configure entre uno y ocho montajes de lectura con un ámbito local.");
            foreach(var mount in analysisStateCopies)AddMount(mount.Key,mount.Value);
        }
        if (scope is null) return;
        Wire.Require(Path.IsPathFullyQualified(scope) && !scope.StartsWith(@"\\", StringComparison.Ordinal),
            "Configure --managed-code-root con una carpeta local absoluta.");
        _scope = PortableCodeRecovery.ResolveManagedScope(_state, Paths.Full(scope));
        var volume = Path.GetPathRoot(_scope)!;
        Wire.Require(_scope != volume && new DriveInfo(volume).DriveType != DriveType.Network,
            "El ámbito de fuentes debe ser una carpeta concreta de una unidad local.");
        Paths.Separate(_scope, _state);
        if (legacyCode is not null) Paths.Separate(_scope, legacyCode);
        if (documents is not null) Paths.Separate(_scope, documents);
        Paths.NoLinks(Paths.Full(scope));
        Wire.Require(Directory.Exists(Paths.Full(scope)), "El ámbito de fuentes de código no existe.");
        _catalog = new WorkspaceStore(Path.Combine(_state, "managed-code", Wire.Id(_scope)));
    }

    private void AddMount(string id,string directory)
    {
        Wire.Require(ValidKey(id)&&Path.IsPathFullyQualified(directory)&&!directory.StartsWith(@"\\",StringComparison.Ordinal)
            &&Directory.Exists(directory),"Montaje de análisis local inválido.");
        directory=Paths.Full(directory);Paths.Separate(directory,_state);Paths.NoLinks(directory);
        Wire.Require(new DriveInfo(Path.GetPathRoot(directory)!).DriveType!=DriveType.Network
            &&!_analysisStateCopies.Values.Contains(directory,StringComparer.OrdinalIgnoreCase),"No comparta un análisis entre fuentes ni use una unidad de red.");
        _analysisStateCopies.Add(id,directory);
    }

    public object List()
    {
        var rows = HasCatalog() ? _catalog!.Read(state => state.RegisteredCodeSources!.Values.OrderBy(x => x.Id).ToList()) : [];
        return new { configured = _scope is not null, scope = Path.GetFileName(_scope), sources = rows.Select(SourceView).ToList() };
    }

    /// <summary>Fuentes registradas con su última revisión, para la consola de espacios.</summary>
    public IReadOnlyList<(string Id, string Title, bool Active, int Revision, DateTimeOffset UpdatedUtc)> SpaceList() => HasCatalog()
        ? _catalog!.Read(state => state.RegisteredCodeSources!.Values.OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(s => (s.Id, s.History[^1].Title, s.History[^1].Active, s.History[^1].Number, s.History[^1].AtUtc)).ToList())
        : [];

    /// <summary>Carpetas de las fuentes activas que ahora se pueden leer.</summary>
    public IEnumerable<(string Id, string Root)> ReadableFolders(Func<string, bool> selected)
    {
        foreach (var source in HasCatalog() ? _catalog!.Read(state => state.RegisteredCodeSources!.Values.Where(x => x.History[^1].Active).ToList()) : [])
        {
            if (!selected(source.Id)) continue;
            string root;
            try { root = Resolve(source.Folder); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { continue; }
            yield return (source.Id, root);
        }
    }

    public object History(string id) => Read(id, source => new { source.Id, source.Folder, revisions = source.History.AsEnumerable().Reverse() });

    public object Change(CodeSourceChange input, CancellationToken cancellation)
    {
        RequireConfigured();
        Wire.Require(ValidKey(input.Id) && ValidKey(input.Folder) && input.Title is { Length: >= 1 and <= 120 }
            && input.Title == input.Title.Trim() && input.Title.All(c => !char.IsControl(c)) && input.OperationId != Guid.Empty
            && input.Active.HasValue && input.ExpectedRevision >= 0, "Indica un identificador, carpeta, título y revisión válidos.");
        CodeWorkbench.ValidateProfile(input.Profile);
        var hash = Wire.Hash(Wire.Encode(input));
        return _catalog!.Update(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            var sources = state.RegisteredCodeSources ??= new(StringComparer.Ordinal);
            var source = sources.GetValueOrDefault(input.Id!);
            var replay = source?.History.SingleOrDefault(x => x.OperationId == input.OperationId);
            if (replay is not null)
            {
                Wire.Require(replay.RequestSha256 == hash, "El identificador de operación ya fue usado con otros datos.");
                return new { source = SourceView(source!), applied = replay.Number };
            }
            var previous = source?.History[^1];
            Wire.Require((previous?.Number ?? 0) == input.ExpectedRevision, "Cambió la configuración de la fuente. Actualiza el catálogo.");
            if (source is null)
            {
                Wire.Require(input.Active == true && sources.Count < 32 && !sources.Values.Any(x =>
                    string.Equals(x.Folder, input.Folder, StringComparison.OrdinalIgnoreCase)),
                    "El alta requiere una carpeta libre y una fuente activa. El catálogo admite 32 fuentes.");
                source = new(input.Id!, input.Folder!, []);
                sources.Add(source.Id, source);
            }
            Wire.Require(source.Folder == input.Folder && source.History.Count < 128,
                "La carpeta de una fuente es fija. El historial admite 128 revisiones por fuente.");
            if (input.Active == true) _ = Resolve(source.Folder);
            cancellation.ThrowIfCancellationRequested();
            var next = new CodeSourceRevision(input.OperationId, hash, input.ExpectedRevision + 1, DateTimeOffset.UtcNow,
                input.Title, input.Active.Value, input.Profile!);
            source.History.Add(next);
            return new { source = SourceView(source), applied = next.Number };
        });
    }

    public object ReviewFollowUps(string? sourceId, string? targetType, int offset)
    {
        const int pageSize = 30;
        Wire.Require((sourceId is null || ValidKey(sourceId)) && (targetType is null or "candidate" or "openQuestion")
            && offset >= 0 && offset % pageSize == 0, "Filtro o página de seguimiento inválidos.");
        if (!HasCatalog()) return new { sources = Array.Empty<CodeFollowUpSource>(), items = Array.Empty<CodeFollowUpRow>(),
            total = 0, offset, pageSize };
        return _catalog!.Read(state =>
        {
            var sources = new List<CodeFollowUpSource>();
            var rows = new List<CodeFollowUpRow>();
            foreach (var source in (state.RegisteredCodeSources?.Values.AsEnumerable() ?? [])
                .Where(source => source.History[^1].Active).OrderBy(source => source.Id, StringComparer.Ordinal))
            {
                var title = source.History[^1].Title;
                if (sourceId is not null && sourceId != source.Id)
                {
                    sources.Add(new(source.Id, title, "not-selected"));
                    continue;
                }
                try
                {
                    var summary = UseRegistered(source, null, (workbench, configuration) =>
                        workbench.ExplorationFollowUps(source.Id, configuration));
                    sources.Add(new(source.Id, title, summary.State));
                    rows.AddRange(summary.Items.Where(item => targetType is null || item.TargetType == targetType)
                        .Select(item => new CodeFollowUpRow(source.Id, title, item)));
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    sources.Add(new(source.Id, title, "unavailable"));
                }
            }
            var items = rows.OrderByDescending(row => row.Item.AtUtc).ThenBy(row => row.SourceId, StringComparer.Ordinal)
                .ThenBy(row => row.Item.ResultId, StringComparer.Ordinal).ThenBy(row => row.Item.TargetId, StringComparer.Ordinal)
                .Skip(offset).Take(pageSize).ToList();
            return new { sources, items, total = rows.Count, offset, pageSize };
        });
    }

    public T Use<T>(string id, int? expected, Func<CodeWorkbench, CodeSourceRevision, T> action) =>
        Read(id, source => UseRegistered(source, expected, action));

    public async Task<T> UseAsync<T>(string id, int? expected,
        Func<CodeWorkbench, CodeSourceRevision, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        // Capture the authorized workbench and immutable revision under the catalog read lock,
        // but do not invoke or await the potentially long-running operation while holding it.
        var captured = Read(id, source =>
        {
            var current = source.History[^1];
            Wire.Require(current.Active, "La fuente de c\u00f3digo est\u00e1 retirada.");
            Wire.Require(!expected.HasValue || expected == current.Number,
                "Cambi\u00f3 la configuraci\u00f3n de la fuente. Actualiza la revisi\u00f3n.");
            var root = Resolve(source.Folder);
            var mountedReadOnlyCopy = _analysisStateCopies.TryGetValue(source.Id,out var analysisDirectory);
            Wire.Require(!_exclusiveAnalysisMounts||mountedReadOnlyCopy,"La fuente no tiene un montaje de lectura configurado.");
            var workbench = mountedReadOnlyCopy
                ? new CodeWorkbench(_state, root, analysisStateDirectory: analysisDirectory,
                    sourceId: source.Id, readOnlyAnalysis: true)
                : new CodeWorkbench(_state, root, ablCodeSynthesisConfiguration: _ablCodeSynthesisConfiguration);
            return (Workbench: workbench, Configuration: current);
        });

        var result = await action(captured.Workbench, captured.Configuration).ConfigureAwait(false);
        var latest = Read(id, source => source.History[^1]);
        Wire.Require(latest.Active && latest.Number == captured.Configuration.Number
            && latest.OperationId == captured.Configuration.OperationId,
            "La configuraci\u00f3n de la fuente cambi\u00f3 o se retir\u00f3 durante la operaci\u00f3n. Consulta el estado actual.");
        return result;
    }

    private T UseRegistered<T>(RegisteredCodeSource source, int? expected, Func<CodeWorkbench, CodeSourceRevision, T> action)
    {
        var current = source.History[^1];
        Wire.Require(current.Active, "La fuente de código está retirada. Consulta su historial en Fuentes.");
        Wire.Require(!expected.HasValue || expected == current.Number, "Cambió la configuración de la fuente. Actualiza la revisión.");
        var root = Resolve(source.Folder);
        var mountedReadOnlyCopy = _analysisStateCopies.TryGetValue(source.Id,out var analysisDirectory);
        Wire.Require(!_exclusiveAnalysisMounts||mountedReadOnlyCopy,"La fuente no tiene un montaje de lectura configurado.");
        var workbench = mountedReadOnlyCopy
            ? new CodeWorkbench(_state, root, analysisStateDirectory: analysisDirectory,
                sourceId: source.Id, readOnlyAnalysis: true)
            : new CodeWorkbench(_state, root, ablCodeSynthesisConfiguration: _ablCodeSynthesisConfiguration);
        return action(workbench, current);
    }

    private T Read<T>(string id, Func<RegisteredCodeSource, T> read)
    {
        RequireConfigured();
        Wire.Require(ValidKey(id) && HasCatalog(), "Fuente de código desconocida.");
        return _catalog!.Read(state =>
        {
            var source = state.RegisteredCodeSources?.GetValueOrDefault(id);
            Wire.Require(source is not null, "Fuente de código desconocida.");
            return read(source);
        });
    }

    private string Resolve(string folder)
    {
        Wire.Require(ValidKey(folder), "La carpeta debe ser un nombre de primer nivel del ámbito autorizado.");
        var logical = Paths.Full(Path.Combine(_scope!, folder));
        var root = PortableCodeRecovery.ResolveMount(_state, logical)?.PhysicalRoot ?? logical;
        Paths.NoLinks(root);
        Wire.Require(Paths.Within(logical, _scope!) && Directory.Exists(root), "La carpeta autorizada no está disponible.");
        return root;
    }

    private void RequireConfigured() => Wire.Require(_catalog is not null, "El catálogo no tiene un ámbito de código autorizado.");
    private bool HasCatalog() => _catalog is not null && (File.Exists(Path.Combine(_catalog.DirectoryPath, "workspace.json"))
        || File.Exists(Path.Combine(_catalog.DirectoryPath, ".workspace.initialized")));

    private static object SourceView(RegisteredCodeSource source)
    {
        var current = source.History[^1];
        return new { source.Id, source.Folder, current.Title, current.Active, current.Profile, revision = current.Number, current.AtUtc };
    }

    private static bool ValidKey(string? value) => value is { Length: >= 1 and <= 64 }
        && char.IsAsciiLetterOrDigit(value[0]) && value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');
}
