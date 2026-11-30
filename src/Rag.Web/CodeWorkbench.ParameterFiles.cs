using Rag.Core;
namespace Rag.Web;
internal sealed record CodeParameterSelection(long ExpectedGeneration,List<string> Paths);
internal sealed partial class CodeWorkbench
{
    public object ParameterCatalog(string snapshotId,long generation,int offset,CodeSourceRevision? configuration)
    {
        var scope=IncludesScope(snapshotId,generation,configuration);
        Wire.Require(offset is >=0 and <=100000,"Paginación inválida.");
        var paths=scope.Snapshot.Entries.Where(e=>e.State==EntryState.Incluida&&!e.IsDirectory&&Path.GetExtension(e.Path).Equals(".pf",StringComparison.OrdinalIgnoreCase)).Select(e=>e.Path).Order(StringComparer.Ordinal).ToList();
        return new{snapshotId,generation,offset,total=paths.Count,paths=paths.Skip(offset).Take(100),hasMore=offset+100<paths.Count,
            scopeStatement="Solo configuración .pf incluida en inventario. No cambia perfil, ejecuta parámetros ni conecta bases de datos. Argumentos y comentarios se ocultan."};
    }
    public object InspectParameters(string snapshotId,CodeParameterSelection input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        IncludesScope(snapshotId,input.ExpectedGeneration,configuration);
        Wire.Require(input.Paths is {Count:>=1 and <=32},"Seleccione 1-32 archivos .pf.");
        var report=_workspace!.InspectParameterFiles(SourceId,input.Paths,cancellation:cancellation,expectedSnapshotId:snapshotId,expectedGeneration:input.ExpectedGeneration);
        Wire.Require(report.CurrentAtCompletion&&report.SnapshotId==snapshotId&&report.Generation==input.ExpectedGeneration,"La revisión cambió durante la inspección.");
        IncludesScope(snapshotId,input.ExpectedGeneration,configuration);return report;
    }
}
