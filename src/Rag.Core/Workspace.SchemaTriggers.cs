namespace Rag.Core;

public sealed partial class Workspace
{
    public SchemaTriggerReport InspectSchemaTriggers(string sourceId, IEnumerable<string> schemaUnits,
        SchemaTriggerLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new();
        limits.Validate();
        cancellation.ThrowIfCancellationRequested();
        var paths = schemaUnits.Take(33).Order(StringComparer.Ordinal).ToList();
        Wire.Require(paths.Count is >= 1 and <= 32 && paths.Distinct(StringComparer.Ordinal).Count() == paths.Count,
            "Seleccione de 1 a 32 unidades .df distintas.");
        var input = _store.Read(state =>
        {
            SchemaSelection(state, sourceId, paths);
            var snapshot = state.Snapshots[state.Latest[sourceId]];
            return (Snapshot: snapshot, Generation: state.SourceGenerations[sourceId]);
        });
        var inventory = input.Snapshot.Entries.Where(e => !e.IsDirectory && e.State == EntryState.Incluida && e.Sha256 is not null)
            .ToDictionary(e => e.Path, StringComparer.Ordinal);
        var roots = new List<string>();
        var searchIncomplete = input.Snapshot.IsPartial;
        if (input.Snapshot.Profile.ProPath is { } proPath)
        {
            searchIncomplete |= proPath.Count > 64;
            foreach (var root in proPath.Take(64))
            {
                var normalized = root.Replace('\\', '/');
                if (normalized == "." || Paths.SafeRelative(normalized) && !normalized.Any(c => ":{}&$%*?<>|".Contains(c) || char.IsControl(c)))
                    roots.Add(normalized);
                else searchIncomplete = true;
            }
        }
        else searchIncomplete = true;

        var analyzer = new AblSchemaAnalyzer();
        var units = new List<(InventoryEntry Entry, bool Complete, List<AblDiagnostic> Diagnostics, List<SchemaTriggerObservation> Observations)>();
        var remaining = limits.MaxDeclarations;
        foreach (var path in paths)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = inventory[path];
            if (remaining == 0)
            {
                units.Add((entry, false, [new("TRIGGER_BUDGET", "Unidad omitida por el presupuesto de declaraciones.")], []));
                continue;
            }
            var observed = analyzer.ObserveTriggers(input.Snapshot, entry, limits.MaxFileBytes, remaining, cancellation);
            cancellation.ThrowIfCancellationRequested();
            units.Add((entry, observed.Complete, observed.Diagnostics, observed.Observations));
            remaining -= observed.Observations.Count;
        }
        var declarationCounts = units.SelectMany(unit => unit.Observations)
            .GroupBy(TriggerKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var output = new List<SchemaTriggerUnit>();
        foreach (var unit in units)
        {
            var findings = new List<SchemaTriggerFinding>();
            foreach (var observation in unit.Observations)
            {
                cancellation.ThrowIfCancellationRequested();
                var clause = observation.Clause;
                var (binding, candidates) = TriggerCandidates(clause.Procedure, inventory, roots, input.Snapshot.Profile.ProPath is not null);
                var extensionMissing = clause.Procedure is not null
                    && !input.Snapshot.Extensions.Contains(Path.GetExtension(clause.Procedure), StringComparer.OrdinalIgnoreCase);
                findings.Add(new(observation.Database, observation.Table, observation.Field, clause.Event, clause.OverrideDeclared,
                    clause.DeclaredCrc, observation.OwnerLocation, clause.Location, clause.Procedure, binding,
                    searchIncomplete || extensionMissing || binding == SchemaTriggerBinding.UnsupportedProcedure, candidates,
                    declarationCounts[TriggerKey(observation)]));
            }
            output.Add(new(unit.Entry.Path, unit.Entry.Sha256!, unit.Complete, unit.Diagnostics, findings));
        }
        var current = _store.Read(state => state.Latest.GetValueOrDefault(sourceId) == input.Snapshot.Id
            && state.SourceGenerations.GetValueOrDefault(sourceId) == input.Generation);
        cancellation.ThrowIfCancellationRequested();
        return new(sourceId, input.Snapshot.Id, input.Snapshot.Profile.Fingerprint, input.Generation, current, limits, output,
            "Declaraciones .df y archivos candidatos del inventario. La vigencia del esquema desplegado, la coincidencia del CRC, "
            + "el despacho y los efectos del trigger requieren evidencia aparte.");
    }

    private static string TriggerKey(SchemaTriggerObservation trigger) =>
        $"{trigger.Database}|{trigger.Table}|{trigger.Field}|{trigger.Clause.Event}";

    private static (SchemaTriggerBinding Binding, List<SchemaTriggerCandidate> Candidates) TriggerCandidates(string? procedure,
        Dictionary<string, InventoryEntry> inventory, List<string> roots, bool proPathDeclared)
    {
        if (procedure is null || Path.GetExtension(procedure).ToLowerInvariant() is not (".p" or ".r"))
            return (SchemaTriggerBinding.UnsupportedProcedure, []);
        if (!proPathDeclared) return (SchemaTriggerBinding.UnknownProPath, []);
        var candidates = roots.Select(root => root == "." ? procedure : root + "/" + procedure)
            .Distinct(StringComparer.Ordinal).Where(inventory.ContainsKey)
            .Select(path => new SchemaTriggerCandidate(path, inventory[path].Sha256!)).ToList();
        return (candidates.Count == 0 ? SchemaTriggerBinding.NoCandidateInInventory : SchemaTriggerBinding.CandidatesOnly, candidates);
    }
}
