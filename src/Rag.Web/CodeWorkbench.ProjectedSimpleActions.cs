using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
 public AblProjectedSimpleActionsReport ProjectedSimpleActions(string snapshotId,long generation,string mapId,string rootPath,CodeSourceRevision? configuration,CancellationToken cancellation,string? analysisVersion=null)
 {
  IncludesScope(snapshotId,generation,configuration);IncludesMap(snapshotId,generation,mapId);
  Wire.Require(!string.IsNullOrWhiteSpace(rootPath)&&rootPath.Length<=1024,"Selecciona una raiz de includes.");
  Wire.Require(analysisVersion is null or "3" or "4","Versión de análisis desconocida.");
  var result=analysisVersion=="4"?_workspace!.ReadProjectedSimpleActionsV4(mapId,rootPath,cancellation):_workspace!.ReadProjectedSimpleActions(mapId,rootPath,cancellation);
  Wire.Require(result.SnapshotId==snapshotId&&result.Generation==generation,"Proyeccion distinta de la revision seleccionada.");return result;
 }
}
