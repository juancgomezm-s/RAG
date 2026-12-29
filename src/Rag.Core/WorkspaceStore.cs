using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    public string DirectoryPath { get; }
    internal bool IsReadOnly => _readOnly;
    private string StatePath => Path.Combine(DirectoryPath, "workspace.json");
    private string InitializedPath => Path.Combine(DirectoryPath, ".workspace.initialized");
    private const long MaxStateBytes = 128L * 1024 * 1024;
    private sealed record Envelope(int FormatVersion, string Sha256, string Payload);
    private readonly bool _readOnly;
    private readonly WorkspaceCatalog _catalog;
    // State of a throwaway workspace: the serialized bytes that a file would hold.
    private sealed class Memory { internal byte[]? Payload; }
    private Memory? _memory;
    // Runs after flush and before atomic replacement; no global hook or persistence bypass.
    internal Action<string>? BeforeStateReplace { get; set; }
    // Instance-only engineering observation; no state data, persistence or public option.
    internal Action<string>? ObservePhase { get; set; }
    internal void Phase(string name) => ObservePhase?.Invoke(name);

    public WorkspaceStore(string directory) : this(directory, readOnly: false) { }

    private WorkspaceStore(string directory, bool readOnly)
    {
        DirectoryPath = Paths.Full(directory);
        Paths.NoLinks(DirectoryPath);
        _readOnly = readOnly;
        _catalog = new(DirectoryPath, readOnly);
    }

    public static WorkspaceStore OpenReadOnly(string directory) => new(directory, readOnly: true);

    /// <summary>
    /// A workspace that is discarded when its work ends. Its state is serialized and validated like any other one, but it
    /// stays in memory: writing and flushing it several times per document was most of the time of a publication.
    /// </summary>
    internal static WorkspaceStore Throwaway(string directory) => new(directory, readOnly: false) { _memory = new() };

    public T Read<T>(Func<WorkspaceState, T> action) => Access(false, action);
    public T Update<T>(Func<WorkspaceState, T> action) => Access(true, action);
    internal T Update<T>(Func<WorkspaceState, T> action, Func<T, bool> shouldSave) => Access(true, action, shouldSave);

    private T Access<T>(bool write, Func<WorkspaceState, T> action, Func<T, bool>? shouldSave = null)
    {
        Wire.Require(!write || !_readOnly, "El almacenamiento montado está en solo lectura.");
        if (_memory is not null) lock (_memory) return Run(write, action, shouldSave);
        Paths.NoLinks(DirectoryPath);
        if (!Directory.Exists(DirectoryPath))
        {
            if (!write) throw new DirectoryNotFoundException("Almacenamiento inexistente; utilice init o scan.");
            Directory.CreateDirectory(DirectoryPath);
        }
        var lockPath = Path.Combine(DirectoryPath, ".workspace.lock");
        if (_readOnly && (File.GetAttributes(lockPath) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("El archivo de bloqueo de la copia no es un archivo regular.");
        if (!_readOnly && File.Exists(lockPath) && File.GetAttributes(lockPath).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("El archivo de bloqueo no puede ser un enlace.");
        using var held = Acquire(lockPath, _readOnly);
        return Run(write, action, shouldSave);
    }

    private T Run<T>(bool write, Func<WorkspaceState, T> action, Func<T, bool>? shouldSave)
    {
        Phase("store.load.begin");
        var state = Load();
        Phase("store.load.end");
        Wire.Require(!write || !File.Exists(Path.Combine(DirectoryPath, "portable-code-bindings.json")),
            "El análisis recuperado es de solo lectura; capture un nuevo espacio para volver a analizar.");
        Phase("store.action.begin");
        var result = action(state);
        Phase("store.action.end");
        if (write && (shouldSave is null || shouldSave(result)))
        {
            state.Revision = checked(state.Revision + 1);
            SelectCatalogedLibraries(state);
            Phase("store.validation.begin");
            Validate(state);
            Phase("store.validation.end");
            Save(state);
        }
        return result;
    }

    private static FileStream Acquire(string lockPath, bool readOnly)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                return readOnly
                    ? new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read)
                    : new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (DateTime.UtcNow < deadline
                && (!readOnly || ex is not (FileNotFoundException or DirectoryNotFoundException))) { Thread.Sleep(30); }
        }
    }

    // Atomic checksummed snapshot for admission while the per-generation gate is held.
    // Does not nest the workspace lock (some callers already hold it); never used for writes.
    // Libraries kept in the catalog stay light: admission only reads their storage, generation and receipts.
    internal WorkspaceState ReadAdmissionSnapshot() => Load(shareReplacement: true);
    private WorkspaceState Load(bool shareReplacement = false)
    {
        if (_memory is not null)
        {
            if (_memory.Payload is null) return new() { CatalogHydrated = true };
            var kept = JsonSerializer.Deserialize<WorkspaceState>(_memory.Payload, Wire.Json)!;
            kept.CatalogHydrated = true;
            Validate(kept);
            return kept;
        }
        if (!File.Exists(StatePath))
        {
            if (_readOnly) throw new FileNotFoundException("Falta workspace.json en la copia de solo lectura.", StatePath);
            Wire.Require(!File.Exists(InitializedPath), "Falta workspace.json en un almacenamiento inicializado; no se reinicia silenciosamente.");
            return new() { CatalogHydrated = true };
        }
        var info = new FileInfo(StatePath);
        Wire.Require(!info.Attributes.HasFlag(FileAttributes.ReparsePoint), "El estado no puede ser un enlace.");
        Wire.Require(info.Length <= MaxStateBytes, "El estado supera el tamaño soportado por este incremento.");
        try
        {
            // Read the UTF-8 envelope directly: materializing the entire escaped JSON as
            // UTF-16 first needlessly duplicates large indexed-library manifests on every read.
            using var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.Read | (shareReplacement ? FileShare.Delete : FileShare.None));
            Wire.Require(stream.Length <= MaxStateBytes, "El estado supera el tamaño soportado por este incremento.");
            Span<byte> prefix = stackalloc byte[4];
            var count = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
            stream.Position = 0;
            // Preserve the BOM encodings accepted by the previous StreamReader-based load.
            var legacyBom = count >= 2 && (prefix[0] == 0xff && prefix[1] == 0xfe
                || prefix[0] == 0xfe && prefix[1] == 0xff)
                || count == 4 && prefix.SequenceEqual(new byte[] { 0, 0, 0xfe, 0xff });
            Phase("load.envelope.begin");
            Envelope envelope;
            if (legacyBom)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                envelope = Wire.Decode<Envelope>(reader.ReadToEnd());
            }
            else envelope = JsonSerializer.Deserialize<Envelope>(stream, Wire.Json)
                ?? throw new InvalidDataException("El documento JSON está vacío.");
            Phase("load.envelope.end");
            Wire.Require(envelope.FormatVersion == 1, "Versión de envoltura no soportada.");
            // Hash and parse the same exact UTF-8 payload. Parsing its UTF-16 string
            // instead rents another worst-case transcoding buffer for the whole manifest.
            Phase("load.payload-utf8.begin");
            var payload = Encoding.UTF8.GetBytes(envelope.Payload);
            Wire.Require(Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant() == envelope.Sha256,
                "Checksum del estado incorrecto; no se reinicia ni se recupera silenciosamente.");
            Phase("load.payload-utf8.end");
            Phase("load.deserialize.begin");
            var state = JsonSerializer.Deserialize<WorkspaceState>(payload, Wire.Json)
                ?? throw new InvalidDataException("El documento JSON está vacío.");
            Phase("load.deserialize.end");
            if (!shareReplacement)
            {
                Phase("load.catalog.begin");
                _catalog.Hydrate(state);
                state.CatalogHydrated = true;
                state.LoadedIndexedLibraries = state.DocumentLibraries?.Values.Where(Workspace.IsIndexedLibrary).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
                Phase("load.catalog.end");
            }
            Phase("load.validation.begin");
            Validate(state);
            Phase("load.validation.end");
            PortableCodeRecovery.Hydrate(DirectoryPath, state);
            return state;
        }
        catch (JsonException ex) when (ex.Path?.StartsWith("$.documentCatalog", StringComparison.Ordinal) == true)
        { throw new InvalidDataException("El catálogo de este espacio lo creó la revisión f8341b0 (document-catalog/1), que esta versión no lee. Se conserva intacto: ábrelo con esa revisión o recupera su respaldo workspace.catalog-before-*.bak.", ex); }
        catch (JsonException ex) { throw new InvalidDataException("Estado JSON inválido; se conserva el archivo para revisión.", ex); }
    }

    private void Save(WorkspaceState state)
    {
        if (_memory is not null)
        {
            Wire.Require(state.DocumentLibraries is null or { Count: 0 }, "Un espacio temporal no guarda bibliotecas.");
            _memory.Payload = JsonSerializer.SerializeToUtf8Bytes(state, Wire.Json);
            return;
        }
        // Changed rows are durable first; replacing workspace.json below is what commits them.
        Phase("save.catalog.begin");
        var catalog = _catalog.Prepare(state);
        Phase("save.catalog.end");
        Phase("save.payload.begin");
        using var payload = new StatePayload();
        SerializeState(payload, state, catalog);
        payload.Seal();
        Phase("save.payload.end");
        var temporary = Path.Combine(DirectoryPath, $".workspace-{Guid.NewGuid():N}.tmp");
        Wire.Require(Paths.Within(temporary, DirectoryPath), "Destino temporal fuera del almacenamiento.");
        var preserveTemporary = false;
        try
        {
            string expected;
            Phase("save.envelope.begin");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       65536, FileOptions.WriteThrough))
            { expected = WriteEnvelope(payload, stream); stream.Flush(flushToDisk: true); }
            Phase("save.envelope.end");
            var before = WorkspaceWriteObservation.Inspect(StatePath, false);
            BeforeStateReplace?.Invoke(temporary);
            Phase("save.replace.begin");
            try { File.Move(temporary, StatePath, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                preserveTemporary = true;
                throw WorkspaceWriteObservation.Failure(temporary, StatePath, expected, before, ex);
            }
            Phase("save.replace.end");
            _catalog.Commit(catalog);
            if (!File.Exists(InitializedPath))
            {
                using var marker = new FileStream(InitializedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                marker.Write("RAG workspace format 1"u8); marker.Flush(flushToDisk: true);
            }
        }
        finally { if (!preserveTemporary && File.Exists(temporary)) File.Delete(temporary); }
    }

    public static void Validate(WorkspaceState state)
    {
        CodeBuildJobValidation.Validate(state.CodeBuildJobs);
        ValidateDocumentLibraries(state);
        if (state.RegisteredRepositorySources is not null)
        {
            Wire.Require(state.RegisteredRepositorySources.Count <= 16, "El catálogo de repositorios supera su límite.");
            foreach (var (id, source) in state.RegisteredRepositorySources)
            {
                Wire.Require(source is not null && id == source.Id && source.RegisteredUtc != default,
                    "Registro persistido de repositorio inválido.");
                RepositorySourceCatalog.ValidateRegisteredSource(source);
            }
        }
        RepositorySourceCatalog.ValidateSourceStates(state.RepositorySources, state.RegisteredRepositorySources);
        Wire.Require(state.FormatVersion == 1 && state.Revision >= 0, "Formato de estado no soportado.");
        Wire.Require(state.Snapshots is not null && state.Latest is not null && state.SourceGenerations is not null
            && state.Tasks is not null && state.Evidence is not null && state.AblUnits is not null && state.AblGraphs is not null
            && state.StructureUnits is not null && state.StructureMaps is not null && state.CallContracts is not null && state.ContractMaps is not null
            && state.Values is not null && state.ValueMaps is not null && state.Controls is not null && state.ControlMaps is not null
            && state.Schemas is not null && state.SchemaMaps is not null && state.ModuleUnits is not null && state.ModuleMaps is not null
            && state.IncludeUnits is not null && state.IncludeMaps is not null && state.DynamicUnits is not null && state.DynamicMaps is not null
            && state.MemberAssignmentUnits is not null && state.MemberAssignmentMaps is not null && state.DataUnits is not null && state.DataMaps is not null && state.ExplorePlans is not null && state.ExploreGraphs is not null && state.ExploreResults is not null && state.ExploreObjectRelations is not null && state.ExploreBufferFieldMaps is not null
            && state.HypothesisPlans is not null && state.HypothesisPackages is not null && state.HypothesisContrastPlans is not null && state.HypothesisContrasts is not null
            && state.EvaluationProtocols is not null && state.EvaluationRuns is not null && state.EvaluationPlans is not null && state.EvaluationResults is not null
            && state.EvaluationReferences is not null && state.ReferenceEvaluationPlans is not null && state.ReferenceEvaluationResults is not null
            && state.EvaluationCampaigns is not null && state.CampaignIncidents is not null && state.CampaignSharedFileDecisions is not null && state.CampaignAssessmentPlans is not null && state.CampaignAssessmentResults is not null
            && state.DiscoveryPlans is not null && state.DiscoveryCheckpoints is not null
            && state.EvidenceAuditPlans is not null && state.EvidenceAuditResults is not null
            && state.PackageComparisonPlans is not null && state.PackageComparisonResults is not null
            && state.SchemaTypePlans is not null && state.SchemaTypeResults is not null
            && state.DataLineagePlans is not null && state.DataLineageResults is not null
            && state.DocumentCorpusPlans is not null && state.DocumentCorpusResults is not null
            && state.DocumentContextPlans is not null && state.DocumentContextResults is not null && state.TechnicalProvenance is not null
            && state.DocumentProposalPlans is not null && state.DocumentProposalResults is not null
            && state.DocumentEvaluationProtocols is not null && state.DocumentEvaluationRuns is not null
            && state.DocumentEvaluationPlans is not null && state.DocumentEvaluationResults is not null,
            "El estado contiene colecciones nulas.");
        foreach (var (id, snapshot) in state.Snapshots)
        {
            Wire.Require(id == snapshot.Id && id == snapshot.CalculateId(), "Identidad de instantánea inconsistente.");
            Wire.Require(snapshot.FormatVersion == 1 && Path.IsPathFullyQualified(snapshot.Root)
                && snapshot.RepositoryContextValid, "Instantánea inválida o con contexto de repositorio parcial.");
            Wire.Require(snapshot.Entries.Select(x => x.Path).Distinct(StringComparer.Ordinal).Count() == snapshot.Entries.Count,
                "Rutas duplicadas en instantánea.");
            foreach (var entry in snapshot.Entries)
            {
                Wire.Require(Paths.SafeRelative(entry.Path), "Ruta de unidad no válida.");
                Wire.Require(entry.State != EntryState.Incluida || (!entry.IsDirectory && entry.Bytes >= 0
                    && entry.Sha256 is { Length: 64 } && entry.Sha256.All(Uri.IsHexDigit)), "Unidad incluida sin hash/tamaño válido.");
            }
        }
        foreach (var (source, id) in state.Latest)
            Wire.Require(state.Snapshots.TryGetValue(id, out var snapshot) && snapshot.SourceId == source
                && state.SourceGenerations.GetValueOrDefault(source) > 0, "Revisión vigente inconsistente.");
        foreach (var (id, task) in state.Tasks)
        {
            Wire.Require(id == task.Id && state.Snapshots.ContainsKey(task.SnapshotId), "Tarea sin instantánea válida.");
            var snapshot = state.Snapshots[task.SnapshotId];
            Wire.Require(snapshot.SourceId == task.SourceId && snapshot.Profile.Fingerprint == task.ProfileId
                && task.Generation > 0 && task.Generation <= state.SourceGenerations.GetValueOrDefault(task.SourceId), "Tarea sin procedencia válida.");
            Wire.Require(task.Attempts >= 0 && task.MaxAttempts >= 1 && task.Attempts <= task.MaxAttempts, "Presupuesto de intentos inválido.");
            Wire.Require(task.DependsOn.Distinct(StringComparer.Ordinal).Count() == task.DependsOn.Count
                && task.DependsOn.All(state.Tasks.ContainsKey), "Dependencias inexistentes o duplicadas.");
            Wire.Require(task.UnitPath is null || snapshot!.Entries.Any(x => x.Path == task.UnitPath), "Unidad de tarea inexistente.");
            Wire.Require(task.State != WorkState.EnCurso || (task.ClaimToken is not null && task.Owner is not null && task.LeaseUntilUtc is not null),
                "Tarea en curso sin arrendamiento.");
            Wire.Require(task.EvidenceIds.All(state.Evidence.ContainsKey), "Evidencias de tarea inexistentes.");
        }
        foreach (var (id, evidence) in state.Evidence)
        {
            Wire.Require(id == evidence.Id && state.Snapshots.ContainsKey(evidence.SnapshotId), "Evidencia sin instantánea válida.");
            var snapshot = state.Snapshots[evidence.SnapshotId];
            Wire.Require(snapshot.SourceId == evidence.SourceId && snapshot.Profile.Fingerprint == evidence.ProfileId
                && evidence.Generation > 0 && evidence.Generation <= state.SourceGenerations.GetValueOrDefault(evidence.SourceId), "Evidencia sin procedencia válida.");
            var unit = snapshot!.Entries.SingleOrDefault(x => x.Path == evidence.UnitPath);
            Wire.Require(unit is not null && unit.State == EntryState.Incluida && unit.Sha256 == evidence.SourceSha256,
                "Evidencia sin unidad incluida de la revisión indicada.");
            Wire.Require(evidence.Location.Xlsx is not null
                ? evidence.ProducerTaskId is not null && DocumentTextExtraction.IsXlsx(evidence.UnitPath)
                    && evidence.Origin == DocumentXlsxExtraction.Version && evidence.Location.Csv is null && evidence.Location.Docx is null && evidence.Location.PdfPage is null
                    && evidence.Location.ByteOffset == 0 && evidence.Location.ByteLength == 0 && evidence.Location.Symbol is null
                    && DocumentXlsxValidation.IsValidLocator(evidence.Location.Xlsx)
                : evidence.Location.Csv is not null
                ? evidence.ProducerTaskId is not null && DocumentTextExtraction.IsCsv(evidence.UnitPath)
                    && evidence.Origin == DocumentCsvExtraction.Version && evidence.Location.Docx is null && evidence.Location.PdfPage is null
                    && evidence.Location.ByteOffset == 0 && evidence.Location.ByteLength == 0 && evidence.Location.Symbol is null
                    && DocumentCsvValidation.IsValidLocator(evidence.Location.Csv)
                : evidence.Location.Docx is not null
                ? evidence.ProducerTaskId is not null && DocumentTextExtraction.IsDocx(evidence.UnitPath)
                    && evidence.Origin == DocumentDocxExtraction.Version && evidence.Location.PdfPage is null && evidence.Location.Csv is null && evidence.Location.Xlsx is null
                    && evidence.Location.ByteOffset == 0 && evidence.Location.ByteLength == 0 && evidence.Location.Symbol is null
                    && DocumentDocxValidation.IsValidLocator(evidence.Location.Docx)
                : evidence.Location.PdfPage is null
                    ? evidence.Location.Csv is null && evidence.Location.Xlsx is null && evidence.Location.Docx is null && evidence.Location.ByteOffset >= 0 && evidence.Location.ByteLength > 0
                        && evidence.Location.ByteLength <= unit!.Bytes
                        && evidence.Location.ByteOffset <= unit.Bytes - evidence.Location.ByteLength
                    : evidence.Location.Csv is null && evidence.Location.Xlsx is null && evidence.Location.Docx is null && evidence.ProducerTaskId is not null
                        && DocumentPdfExtraction.ValidAnchor(evidence.Location, evidence.UnitPath, evidence.Origin),
                "Localizador fuera de la unidad.");
            Wire.Require(evidence.ProducerTaskId is null || state.Tasks.ContainsKey(evidence.ProducerTaskId), "Productor de evidencia inexistente.");
        }
        foreach (var (id, unit) in state.AblUnits)
        {
            Wire.Require(id == unit.Id && state.Tasks.ContainsKey(unit.TaskId), "Salida ABL sin tarea.");
            var task = state.Tasks[unit.TaskId];
            Wire.Require(task.Kind == AblAnalyzer.ExtractKind && task.SnapshotId == unit.SnapshotId && task.ProfileId == unit.ProfileId
                && task.Generation == unit.Generation && task.UnitPath == unit.UnitPath && unit.Attempt >= 1 && unit.Attempt <= task.Attempts
                && unit.AdapterVersion == AblAnalyzer.Version, "Salida ABL sin procedencia compatible.");
            var entry = state.Snapshots[unit.SnapshotId].Entries.Single(x => x.Path == unit.UnitPath);
            Wire.Require(entry.Sha256 == unit.SourceSha256 && unit.EvidenceIds.All(state.Evidence.ContainsKey)
                && unit.EvidenceIds.Count >= unit.Analysis.References.Count, "Salida ABL sin bytes/evidencias válidos.");
            Workspace.ValidateAblDraft(unit.Analysis, entry);
            foreach (var evidenceId in unit.EvidenceIds)
            {
                var evidence = state.Evidence[evidenceId];
                Wire.Require(evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == unit.Attempt
                    && evidence.UnitPath == unit.UnitPath, "Evidencia ABL de otro productor/intento.");
            }
        }
        foreach (var (id, graph) in state.AblGraphs)
        {
            Wire.Require(id == graph.Id && state.Tasks.ContainsKey(graph.TaskId), "Mapa ABL sin tarea.");
            var task = state.Tasks[graph.TaskId];
            Wire.Require(task.Kind == AblAnalyzer.GraphKind && task.SnapshotId == graph.SnapshotId && task.ProfileId == graph.ProfileId
                && task.Generation == graph.Generation && graph.Attempt >= 1 && graph.Attempt <= task.Attempts
                && graph.AdapterVersion == AblAnalyzer.Version && graph.UnitResultIds.All(state.AblUnits.ContainsKey), "Mapa ABL sin procedencia válida.");
            graph.Limits.Validate();
            Wire.Require(graph.Nodes.Count <= graph.Limits.MaxGraphNodes && graph.Edges.Count <= graph.Limits.MaxGraphEdges
                && graph.Nodes.Distinct(StringComparer.Ordinal).Count() == graph.Nodes.Count, "Mapa ABL fuera de presupuesto o con nodos duplicados.");
            foreach (var resultId in graph.UnitResultIds)
            {
                var unit = state.AblUnits[resultId];
                Wire.Require(unit.SnapshotId == graph.SnapshotId && unit.ProfileId == graph.ProfileId && unit.Generation == graph.Generation
                    && unit.Analysis.Complete && graph.Nodes.Contains(unit.UnitPath), "Mapa mezcla revisiones o unidades parciales.");
            }
            foreach (var edge in graph.Edges)
            {
                Wire.Require(graph.Nodes.Contains(edge.From) && (edge.To is null || graph.Nodes.Contains(edge.To))
                    && graph.UnitResultIds.Contains(edge.UnitResultId) && state.Evidence.ContainsKey(edge.EvidenceId), "Arista ABL sin referencias válidas.");
                var unit = state.AblUnits[edge.UnitResultId]; var evidence = state.Evidence[edge.EvidenceId];
                Wire.Require(unit.UnitPath == edge.From && unit.EvidenceIds.Contains(edge.EvidenceId) && evidence.Location == edge.Location,
                    "Arista ABL de otra unidad/localizador.");
            }
            Wire.Require(graph.Cycles.All(cycle => cycle.Count > 0 && cycle.All(graph.Nodes.Contains)), "Ciclo ABL sin nodos válidos.");
        }
        ValidateStructureState(state);
        ValidateCallState(state);
        ValidateValueState(state);
        ValidateControlState(state);
        ValidateSchemaState(state);
        ValidateModuleState(state);
        ValidateIncludeState(state);
        ValidateProfileIncludeState(state);
        ValidateDynamicState(state);
        ValidateDataState(state);
        ValidateMemberAssignmentState(state);
        ValidateExploreState(state);
        ValidateExploreBufferFieldState(state);
        ValidateExploreObjectRelationsState(state);
        ValidateHypothesisState(state);
        ValidateAblCodeSynthesisState(state);
        ValidateEvaluationState(state);
        ValidateEvaluationReferences(state);
        ValidateCampaignState(state);
        ValidateDiscoveryState(state);
        if (state.RuleIngestionDossiers is not null)
            foreach (var (id, dossier) in state.RuleIngestionDossiers)
            {
                Wire.Require(id == dossier.Id, "Clave de expediente de ingesta alterada.");
                RuleIngestionContract.Validate(state, dossier);
            }
        if(state.ObservedRuleAdmissions is not null)foreach(var (id,admission) in state.ObservedRuleAdmissions){Wire.Require(id==admission.Id,"Clave de registro condicionado alterada.");ObservedRuleContract.Validate(state,admission);}
        ValidateEvidenceAuditState(state);
        ValidatePackageComparisonState(state);
        ValidateSchemaTypeState(state);
        ValidateDataLineageState(state);
        ValidateDocumentState(state);
        ValidateDocumentContextState(state);
        ValidateTechnicalProvenanceState(state);
        ValidateDocumentProposalState(state);
        ValidateDocumentEvaluationState(state);
        ValidateCodeDiscoveryDecisions(state);
    }
}
