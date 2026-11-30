namespace Rag.Core;

public sealed partial class Workspace
{
    /// <summary>Inspección textual sin persistencia, expansión de includes o ejecución.</summary>
    public AblMenuReport InspectMenuEntrypoints(string sourceId,string expectedSnapshotId,long expectedGeneration,
        IEnumerable<string> unitPaths,AblMenuLimits? limits=null,CancellationToken cancellation=default)
    {
        limits ??= new(); limits.Validate(); cancellation.ThrowIfCancellationRequested();
        var paths=unitPaths.Take(limits.MaxUnits+1).Order(StringComparer.Ordinal).ToList();
        Wire.Require(paths.Count is >0 && paths.Count<=limits.MaxUnits && paths.Distinct().Count()==paths.Count,"Selección de menú fuera de presupuesto o duplicada.");
        var snapshot=_store.Read(s=>{RequireSourceActivation(s,sourceId,expectedSnapshotId,expectedGeneration);return s.Snapshots[expectedSnapshotId];});
        var inventory=snapshot.Entries.Where(e=>!e.IsDirectory && e.State==EntryState.Incluida && e.Sha256 is not null).ToList();
        var selected=paths.Select(p=>inventory.SingleOrDefault(e=>e.Path==p && AblAnalyzer.Supports(p))).ToList();
        Wire.Require(selected.All(e=>e is not null),"Unidad de menú fuera de inventario ABL.");
        var parser=new AblMenuAnalyzer(snapshot,inventory,limits,cancellation);
        long total=0;
        foreach(var entry in selected)
        {
            cancellation.ThrowIfCancellationRequested();
            total+=entry!.Bytes ?? limits.MaxTotalBytes+1L;
            if(total>limits.MaxTotalBytes) {parser.Gaps.Add(new("TOTAL_BYTE_BUDGET",entry.Path,null,null));continue;}
            parser.Read(entry);
        }
        var current=_store.Read(s=>s.Latest.GetValueOrDefault(sourceId)==expectedSnapshotId && s.SourceGenerations.GetValueOrDefault(sourceId)==expectedGeneration);
        cancellation.ThrowIfCancellationRequested();
        return new(sourceId,snapshot.Id,snapshot.Profile.Fingerprint,expectedGeneration,AblMenuAnalyzer.Version,current,
            parser.Gaps.Count>0 || snapshot.IsPartial ? "Partial" : "CompleteLocalSubset",parser.Nodes,parser.Edges,parser.Gaps,
            "Declaraciones y aristas textuales candidatas, limitadas a unidades seleccionadas; no acredita cadena completa, ejecución, permisos, alias ni resolución efectiva. Las citas son rangos físicos de la revisión leída; no se persiste ni regenera otro análisis.");
    }
}
