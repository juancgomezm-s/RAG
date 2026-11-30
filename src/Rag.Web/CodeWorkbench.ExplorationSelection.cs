using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
 public object ExplorationSelection(string snapshotId,long generation,string kind,string? q,int offset,CodeSourceRevision? configuration)
 {
  var selected=IncludesScope(snapshotId,generation,configuration);
  Wire.Require(kind is "schemas" or "roots"&&offset is >=0 and <=1000000&&(q?.Length??0)<=160,"Tipo, filtro o página inválidos.");
  var all=selected.Snapshot.Entries.Where(e=>e.State==EntryState.Incluida&&!e.IsDirectory&&(kind=="schemas"?Path.GetExtension(e.Path).Equals(".df",StringComparison.OrdinalIgnoreCase):AblAnalyzer.Supports(e.Path))).Select(e=>e.Path).Order(StringComparer.Ordinal).ToList();
  var filtered=all.Where(p=>string.IsNullOrEmpty(q)||p.Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
  return new{snapshotId,generation,kind,query=q??"",offset,take=100,total=filtered.Count,globalTotal=all.Count,hasMore=offset+100<filtered.Count,paths=filtered.Skip(offset).Take(100)};
 }
}
