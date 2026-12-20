namespace Rag.Core;

public sealed partial class Workspace
{
    /// <summary>F7-H6: freezes a completed extraction of this workspace as a self-contained version bundle.</summary>
    internal LibraryVersionBundle ReadLibraryVersionBundle(string versionId, string resultId) => _store.Read(state =>
    {
        var result = RequireDocumentResult(state, resultId);
        var plan = state.DocumentCorpusPlans[result.PlanId];
        var snapshot = state.Snapshots[plan.SnapshotId];
        var resource = result.Resources.Single();
        var evidence = resource.Segments.Select(segment => state.Evidence[segment.EvidenceId]).ToList();
        var bundle = new LibraryVersionBundle(versionId, result, plan, snapshot, evidence);
        LibraryIndexStore.ValidateBundle(bundle);
        return bundle;
    });

    /// <summary>
    /// F7-H6: extracts one text-like document (TXT, MD, CSV, DOCX) in a throwaway workspace and returns its bundle.
    /// Nothing accumulates in a shared workspace.json; the folder is deleted afterwards.
    /// </summary>
    internal static LibraryVersionBundle ExtractLibraryVersion(string scratchRoot, string versionId, string fileName, byte[] bytes,
        int maxSegments, TimeProvider? clock = null, CancellationToken cancellation = default)
    {
        Wire.Require(LibraryDigest(versionId) && Path.GetFileName(fileName) == fileName
            && LibraryExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant()) && !DocumentPdfExtraction.IsPdf(fileName)
            && bytes.Length is > 0 and <= LibraryMaximumBytes, "Documento no admitido para extracción aislada.");
        var root = Path.Combine(Paths.Full(scratchRoot), versionId + "-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "original");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, fileName), bytes);
            var staging = new Workspace(Path.Combine(root, "state"), clock);
            var extension = Path.GetExtension(fileName);
            var docx = DocumentTextExtraction.IsDocx(fileName);
            var csv = DocumentTextExtraction.IsCsv(fileName);
            var xlsx = DocumentTextExtraction.IsXlsx(fileName);
            var spec = new DocumentCorpusSpec(versionId, [fileName], MaxFileBytes: LibraryMaximumBytes, MaxSegments: maxSegments)
            {
                DocxExtractor = docx ? DocumentDocxExtraction.Extractor : null,
                CsvExtractor = csv ? DocumentCsvExtraction.Extractor : null,
                XlsxExtractor = xlsx ? DocumentXlsxExtraction.Extractor : null
            };
            staging.Scan(folder, versionId, LibraryProfile, [extension], cancellation);
            var plan = staging.PrepareDocuments(versionId, spec);
            var run = staging.RunDocuments(plan.Id, leaseSeconds: 30, cancellation: cancellation);
            Wire.Require(run.TaskState == nameof(WorkState.Resuelta) && run.ResultId is not null,
                "El documento no produjo una ingesta completa.");
            return staging.ReadLibraryVersionBundle(versionId, run.ResultId);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>F7-H6: a minimal in-memory state holding only the given versions, for the legacy context projection.</summary>
    internal static WorkspaceState LibraryIndexState(IEnumerable<LibraryVersionBundle> bundles)
    {
        var state = new WorkspaceState();
        foreach (var bundle in bundles)
        {
            state.DocumentCorpusResults[bundle.Result.Id] = bundle.Result;
            state.DocumentCorpusPlans[bundle.Plan.Id] = bundle.Plan;
            state.Snapshots[bundle.Snapshot.Id] = bundle.Snapshot;
            foreach (var evidence in bundle.Evidence) state.Evidence[evidence.Id] = evidence;
        }
        return state;
    }
}
