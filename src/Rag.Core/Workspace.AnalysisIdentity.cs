namespace Rag.Core;

public sealed partial class Workspace
{
    // New upstream producers get new identities; completed historical contracts
    // retain their original dependencies and evidence.
    internal static string AnalysisDependencyKey(IEnumerable<string> producers) =>
        Wire.Id("analysis-dependencies/1", Wire.Encode(producers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));

    internal static bool DependencyIdentity(WorkItem task, IEnumerable<string> expected, bool legacy, string legacyKey)
    {
        var producers = expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(producers)
            && task.Key == (legacy ? legacyKey : AnalysisDependencyKey(producers));
    }

    internal static string SchemaMapSelectionKey(IEnumerable<string> paths, string structureTaskId) =>
        Wire.Id("structure-analysis", structureTaskId, Wire.Hash(Wire.Encode(paths)));
}
