using Rag.Core;

namespace Rag.Web;

/// <summary>Compara citas ABL guardadas para dos árboles inmutables de repositorio, sin reanalizarlos.</summary>
internal sealed partial class CodeWorkbench
{
    private const int CitationDiffDefaultLimit = 1000;
    private const int CitationDiffMaximumLimit = 5000;
    private const int CitationDiffMaximumUnitsPerCut = 2000;
    private const int CitationDiffMaximumReferencesPerCut = 10000;

    internal static object CompareRepositoryCitations(CodeWorkbench beforeWorkbench, RepositorySnapshot beforeRepository,
        RepositoryProfileRevision beforePublishedProfile, int currentSourceRevision, int currentProfileRevision,
        CodeWorkbench afterWorkbench, RepositorySnapshot afterRepository, RepositoryProfileRevision afterPublishedProfile,
        int afterSourceRevision, int afterProfileRevision, CancellationToken cancellation,
        int limit = CitationDiffDefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(beforeWorkbench);
        ArgumentNullException.ThrowIfNull(beforeRepository);
        ArgumentNullException.ThrowIfNull(afterWorkbench);
        ArgumentNullException.ThrowIfNull(afterRepository);
        Wire.Require(limit is >= 1 and <= CitationDiffMaximumLimit, "El límite de citas debe estar entre 1 y 5000.");

        var before = ReadCut(beforeWorkbench, beforeRepository, beforePublishedProfile, currentSourceRevision,
            currentProfileRevision, cancellation);
        var after = ReadCut(afterWorkbench, afterRepository, afterPublishedProfile, afterSourceRevision,
            afterProfileRevision, cancellation);
        var rows = new List<CitationDiffItem>();
        var incomplete = !before.Complete || !after.Complete;
        var truncated = before.Truncated || after.Truncated;

        foreach (var path in before.Units.Keys.Union(after.Units.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var hasBefore = before.Units.TryGetValue(path, out var oldUnit);
            var hasAfter = after.Units.TryGetValue(path, out var newUnit);
            if (!hasBefore || !hasAfter)
            {
                var existing = hasBefore ? oldUnit! : newUnit!;
                var oppositeComplete = hasBefore ? after.Complete : before.Complete;
                foreach (var citation in existing.Citations)
                {
                    cancellation.ThrowIfCancellationRequested();
                    rows.Add(new(oppositeComplete && existing.Complete ? (hasBefore ? "Retired" : "Added") : "Unknown",
                        path, citation.Kind, citation.Target, hasBefore ? citation : null, hasAfter ? citation : null,
                        oppositeComplete && existing.Complete ? null : "La ausencia no puede concluirse: un corte o su análisis está incompleto."));
                }
                if (!oppositeComplete || !existing.Complete) incomplete = true;
                continue;
            }

            // Exact literal keys are safe matches. Duplicates of the same key are left Unknown.
            var oldGroups = oldUnit!.Citations.GroupBy(ExactKey).ToDictionary(group => group.Key, group => group.ToList());
            var newGroups = newUnit!.Citations.GroupBy(ExactKey).ToDictionary(group => group.Key, group => group.ToList());
            var matchedOld = new HashSet<Citation>();
            var matchedNew = new HashSet<Citation>();
            foreach (var key in oldGroups.Keys.Intersect(newGroups.Keys)
                         .OrderBy(key => key.Kind, StringComparer.Ordinal).ThenBy(key => key.Target, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                var olds = oldGroups[key];
                var news = newGroups[key];
                if (olds.Count != 1 || news.Count != 1)
                {
                    foreach (var citation in olds)
                    {
                        rows.Add(new("Unknown", path, citation.Kind, citation.Target, citation, null,
                            "La misma cita literal aparece varias veces; no se empareja por orden."));
                        matchedOld.Add(citation);
                    }
                    foreach (var citation in news)
                    {
                        rows.Add(new("Unknown", path, citation.Kind, citation.Target, null, citation,
                            "La misma cita literal aparece varias veces; no se empareja por orden."));
                        matchedNew.Add(citation);
                    }
                    incomplete = true;
                    continue;
                }

                var old = olds[0];
                var current = news[0];
                matchedOld.Add(old);
                matchedNew.Add(current);
                var canClassify = oldUnit.Complete && newUnit.Complete;
                rows.Add(new(canClassify ? "Unchanged" : "Unknown", path, old.Kind, old.Target, old, current,
                    canClassify ? null : "No se puede confirmar el cambio con un análisis incompleto."));
                if (!canClassify) incomplete = true;
            }

            // One unmatched citation of a kind on each side is a unique change candidate.
            // Multiple candidates remain Unknown; no ordering or semantic matching is attempted.
            var oldRemaining = oldUnit.Citations.Where(citation => !matchedOld.Contains(citation)).ToList();
            var newRemaining = newUnit.Citations.Where(citation => !matchedNew.Contains(citation)).ToList();
            foreach (var kind in oldRemaining.Select(citation => citation.Kind)
                         .Union(newRemaining.Select(citation => citation.Kind), StringComparer.Ordinal)
                         .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var olds = oldRemaining.Where(citation => citation.Kind == kind).ToList();
                var news = newRemaining.Where(citation => citation.Kind == kind).ToList();
                if (olds.Count == 1 && news.Count == 1 && oldUnit.Complete && newUnit.Complete)
                {
                    rows.Add(new("Changed", path, kind, news[0].Target, olds[0], news[0], null));
                    continue;
                }

                var ambiguous = olds.Count > 0 && news.Count > 0 && (olds.Count > 1 || news.Count > 1);
                foreach (var citation in olds)
                {
                    var absent = !ambiguous && newUnit.Complete && after.Complete;
                    rows.Add(new(absent ? "Retired" : "Unknown", path, kind, citation.Target, citation, null,
                        ambiguous ? "Hay varios candidatos textuales del mismo tipo; no se infiere una correspondencia."
                            : absent ? null : "No se puede afirmar retiro porque el análisis posterior está incompleto."));
                }
                foreach (var citation in news)
                {
                    var absent = !ambiguous && oldUnit.Complete && before.Complete;
                    rows.Add(new(absent ? "Added" : "Unknown", path, kind, citation.Target, null, citation,
                        ambiguous ? "Hay varios candidatos textuales del mismo tipo; no se infiere una correspondencia."
                            : absent ? null : "No se puede afirmar alta porque el análisis anterior está incompleto."));
                }
                if (ambiguous || olds.Count > 0 && (!newUnit.Complete || !after.Complete)
                    || news.Count > 0 && (!oldUnit.Complete || !before.Complete)) incomplete = true;
            }
        }

        var ordered = rows.OrderBy(row => row.Path, StringComparer.Ordinal).ThenBy(row => row.Kind, StringComparer.Ordinal)
            .ThenBy(row => row.Target, StringComparer.Ordinal).ThenBy(row => row.Before?.EvidenceId, StringComparer.Ordinal)
            .ThenBy(row => row.After?.EvidenceId, StringComparer.Ordinal).ToList();
        var total = ordered.Count;
        if (total > limit)
        {
            ordered = ordered.Take(limit).ToList();
            truncated = true;
        }

        return new
        {
            beforeSnapshotId = beforeRepository.Id,
            afterSnapshotId = afterRepository.Id,
            beforeAnalysisSnapshotId = before.AnalysisSnapshotId,
            afterAnalysisSnapshotId = after.AnalysisSnapshotId,
            before = new
            {
                repositorySnapshotId = before.RepositorySnapshotId, analysisSnapshotId = before.AnalysisSnapshotId,
                sourceRevision = before.SourceRevision, profileRevision = before.ProfileRevision,
                profileId = before.ProfileId, profileMatchesConfigured = before.ProfileMatchesConfigured,
                analysisCurrent = before.AnalysisCurrent, staleReason = before.StaleReason, complete = before.Complete
            },
            after = new
            {
                repositorySnapshotId = after.RepositorySnapshotId, analysisSnapshotId = after.AnalysisSnapshotId,
                sourceRevision = after.SourceRevision, profileRevision = after.ProfileRevision,
                profileId = after.ProfileId, profileMatchesConfigured = after.ProfileMatchesConfigured,
                analysisCurrent = after.AnalysisCurrent, staleReason = after.StaleReason, complete = after.Complete
            },
            beforeCommit = beforeRepository.Commit,
            afterCommit = afterRepository.Commit,
            complete = !incomplete && !truncated,
            truncated,
            limit,
            total,
            items = ordered
        };
    }

    private static CitationCut ReadCut(CodeWorkbench workbench, RepositorySnapshot repository,
        RepositoryProfileRevision publishedProfile, int currentSourceRevision, int currentProfileRevision,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        workbench.RequireAvailable();

        var profile = publishedProfile.Profile;
        var profileId = RepositorySourceCatalog.IsUnknownProfile(profile) ? null : profile.Fingerprint;
        var profileRevision = publishedProfile.Number;
        var sourceRevision = repository.ConfigurationRevision;
        var configuredProfileId = workbench._repositoryConfiguration?.RepositoryProfileId;
        var profileMatchesConfigured = profileId is not null && profileId == configuredProfileId;
        var emptyUnits = new Dictionary<string, CitationUnit>(StringComparer.Ordinal);
        if (profileId is null || !workbench.HasState())
            return new(repository.Id, repository.Commit, null, sourceRevision, profileRevision, profileId,
                profileMatchesConfigured, false, sourceRevision != currentSourceRevision ? "source-revision-changed"
                    : profileRevision != currentProfileRevision ? "profile-revision-changed"
                    : profileId is null ? "profile-unconfirmed" : "analysis-missing", false, false, emptyUnits);

        var expected = repository.Files.ToDictionary(file => file.Path, file => file, StringComparer.Ordinal);
        var candidates = workbench._store!.Read(state => state.Snapshots.Values
            .Where(snapshot => workbench.IsScoped(snapshot) && snapshot.Profile.Fingerprint == profileId
                && snapshot.RepositorySourceId == workbench._repositoryConfiguration?.RepositorySourceId
                && snapshot.RepositorySnapshotId == repository.Id
                && snapshot.RepositorySourceRevision == sourceRevision
                && snapshot.RepositoryProfileRevision == profileRevision
                && snapshot.RepositoryProfileId == profileId && snapshot.RepositoryContextValid
                && SnapshotFilesMatch(snapshot, expected))
            .OrderByDescending(snapshot => snapshot.CapturedUtc).ThenBy(snapshot => snapshot.Id)
            .Select(snapshot => snapshot.Id).Take(1).ToArray());
        var legacy = false;
        if (candidates.Length == 0 && profileRevision == 1
            && repository.ProfileRevision is null && repository.ProfileId is null)
        {
            legacy = true;
            candidates = workbench._store.Read(state => state.Snapshots.Values
                .Where(snapshot => workbench.IsScoped(snapshot) && snapshot.RepositorySourceId is null
                    && snapshot.RepositorySnapshotId is null && snapshot.RepositorySourceRevision is null
                    && snapshot.RepositoryProfileRevision is null && snapshot.RepositoryProfileId is null
                    && snapshot.Profile.Fingerprint == profileId && SnapshotFilesMatch(snapshot, expected))
                .OrderByDescending(snapshot => snapshot.CapturedUtc).ThenBy(snapshot => snapshot.Id)
                .Select(snapshot => snapshot.Id).Take(1).ToArray());
        }
        if (candidates.Length == 0)
            return new(repository.Id, repository.Commit, null, sourceRevision, profileRevision, profileId,
                profileMatchesConfigured, false, sourceRevision != currentSourceRevision ? "source-revision-changed"
                    : profileRevision != currentProfileRevision ? "profile-revision-changed"
                    : "analysis-missing", false, false, emptyUnits);
        var analysisSnapshotId = candidates[0];

        var inspected = workbench.Inspect(analysisSnapshotId);
        var snapshot = inspected.Snapshot;
        var included = snapshot.Entries.Where(entry => entry.State == EntryState.Incluida && !entry.IsDirectory)
            .ToDictionary(entry => entry.Path, entry => entry, StringComparer.Ordinal);
        var contextExact = snapshot.Profile.Fingerprint == profileId
            && (legacy ? profileRevision == 1 && snapshot.RepositorySourceId is null && snapshot.RepositorySnapshotId is null
                    && snapshot.RepositorySourceRevision is null && snapshot.RepositoryProfileRevision is null
                    && snapshot.RepositoryProfileId is null
                : snapshot.RepositorySourceId == workbench._repositoryConfiguration?.RepositorySourceId
                    && snapshot.RepositorySnapshotId == repository.Id
                    && snapshot.RepositorySourceRevision == sourceRevision
                    && snapshot.RepositoryProfileRevision == profileRevision
                    && snapshot.RepositoryProfileId == profileId);
        var cutComplete = contextExact && !snapshot.IsPartial && included.Count == expected.Count
            && expected.All(pair => included.TryGetValue(pair.Key, out var entry)
                && entry.Sha256 == pair.Value.Sha256 && entry.Bytes == pair.Value.Bytes);

        var evidence = workbench._workspace!.Evidence(includeObsolete: true)
            .Where(record => record.SnapshotId == analysisSnapshotId)
            .ToDictionary(record => record.Id, StringComparer.Ordinal);
        var unitResults = inspected.Units.GroupBy(row => row.Result.UnitPath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.Result.Attempt).First(), StringComparer.Ordinal);
        var units = new Dictionary<string, CitationUnit>(StringComparer.Ordinal);
        var pending = new List<PendingCitation>();
        var totalUnits = 0;
        var totalReferences = 0;
        var truncated = false;

        foreach (var entry in included.Values.Where(entry => AblAnalyzer.Supports(entry.Path)).OrderBy(entry => entry.Path, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            if (++totalUnits > CitationDiffMaximumUnitsPerCut)
            {
                truncated = true;
                cutComplete = false;
                break;
            }

            if (!unitResults.TryGetValue(entry.Path, out var unitView))
            {
                units[entry.Path] = new(entry.Path, false, []);
                cutComplete = false;
                continue;
            }

            var result = unitView.Result;
            var unitComplete = result.Analysis.Complete && contextExact;
            var citations = new List<Citation>();
            for (var index = 0; index < result.Analysis.References.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (++totalReferences > CitationDiffMaximumReferencesPerCut)
                {
                    truncated = true;
                    unitComplete = false;
                    cutComplete = false;
                    break;
                }

                var reference = result.Analysis.References[index];
                if (index >= result.EvidenceIds.Count || !evidence.TryGetValue(result.EvidenceIds[index], out var record)
                    || record.UnitPath != entry.Path || record.SourceSha256 != entry.Sha256
                    || record.ProfileId != profileId
                    || record.Location != reference.Location || reference.Location.ByteOffset < 0
                    || reference.Location.ByteLength is <= 0 or > 8192 || entry.Bytes is null
                    || reference.Location.ByteOffset > entry.Bytes.Value - reference.Location.ByteLength)
                {
                    unitComplete = false;
                    continue;
                }

                pending.Add(new(entry.Path, record.Id, reference.Kind.ToString(), reference.Target,
                    reference.Location, reference.ContextDependent, entry.Sha256));
            }
            if (result.Analysis.References.Count != result.EvidenceIds.Count) unitComplete = false;
            units[entry.Path] = new(entry.Path, unitComplete, citations);
            cutComplete &= unitComplete;
            if (truncated) break;
        }

        if (pending.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            // Core batches evidence verification by source unit, so each original file is read once.
            var verified = workbench._workspace!.ReadAblEvidenceBatch(workbench.SourceId, workbench._root!, analysisSnapshotId,
                    pending.Select(item => item.EvidenceId).Distinct(StringComparer.Ordinal).ToList(), cancellation)
                .ToDictionary(item => item.Evidence.Id, StringComparer.Ordinal);
            foreach (var item in pending)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!verified.TryGetValue(item.EvidenceId, out var excerpt)
                    || excerpt.Evidence.UnitPath != item.Path || excerpt.Evidence.SourceSha256 != item.SourceSha256
                    || excerpt.Evidence.ProfileId != profileId || excerpt.Evidence.Location != item.Location || excerpt.RangeSha256 is null)
                {
                    if (units.TryGetValue(item.Path, out var incompleteUnit)) incompleteUnit.Complete = false;
                    cutComplete = false;
                    continue;
                }
                units[item.Path].Citations.Add(new(item.EvidenceId, analysisSnapshotId, repository.Id,
                    item.Path, item.Kind, item.Target, item.Location, item.ContextDependent, item.SourceSha256,
                    excerpt.RangeSha256, excerpt.Text));
            }
        }

        var analysisCurrent = cutComplete && inspected.Current && sourceRevision == currentSourceRevision
            && profileRevision == currentProfileRevision && profileMatchesConfigured;
        var staleReason = sourceRevision != currentSourceRevision ? "source-revision-changed"
            : profileRevision != currentProfileRevision ? "profile-revision-changed"
            : !profileMatchesConfigured ? "profile-changed"
            : !cutComplete ? truncated ? "analysis-truncated" : "analysis-incomplete"
            : !inspected.Current ? "historical-snapshot" : null;
        return new(repository.Id, repository.Commit, analysisSnapshotId, sourceRevision, profileRevision,
            profileId, profileMatchesConfigured, analysisCurrent, staleReason, cutComplete, truncated, units);
    }

    private static bool SnapshotFilesMatch(Snapshot snapshot, IReadOnlyDictionary<string, RepositoryFileStamp> expected)
    {
        var included = snapshot.Entries.Where(entry => entry.State == EntryState.Incluida && !entry.IsDirectory).ToList();
        return included.Count == expected.Count && expected.All(pair => included.Any(entry => entry.Path == pair.Key
            && entry.Sha256 == pair.Value.Sha256 && entry.Bytes == pair.Value.Bytes));
    }

    private static CitationKey ExactKey(Citation citation) => new(citation.Kind, citation.Target, citation.ContextDependent,
        citation.Location, citation.RangeSha256, citation.Text);

    private sealed record CitationCut(string RepositorySnapshotId, string Commit, string? AnalysisSnapshotId,
        int SourceRevision, int ProfileRevision, string? ProfileId, bool ProfileMatchesConfigured,
        bool AnalysisCurrent, string? StaleReason, bool Complete, bool Truncated, Dictionary<string, CitationUnit> Units);
    private sealed class CitationUnit(string path, bool complete, List<Citation> citations)
    {
        public string Path { get; } = path;
        public bool Complete { get; set; } = complete;
        public List<Citation> Citations { get; } = citations;
    }
    private sealed record Citation(string EvidenceId, string SnapshotId, string RepositorySnapshotId, string UnitPath,
        string Kind, string? Target, EvidenceLocation Location, bool ContextDependent, string? SourceSha256,
        string? RangeSha256, string? Text);
    private sealed record PendingCitation(string Path, string EvidenceId, string Kind, string? Target,
        EvidenceLocation Location, bool ContextDependent, string? SourceSha256);
    private sealed record CitationKey(string Kind, string? Target, bool ContextDependent, EvidenceLocation Location,
        string? RangeSha256, string? Text);
    private sealed record CitationDiffItem(string Status, string Path, string Kind, string? Target,
        Citation? Before, Citation? After, string? Note);
}
