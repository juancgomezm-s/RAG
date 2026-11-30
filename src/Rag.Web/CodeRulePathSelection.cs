namespace Rag.Web;
internal sealed record CodeRulePathSelection(string SourceId,int Configuration,string SnapshotId,long Generation,string ProfileId,
    string MenuUnit,string MenuItem,string ProcedureUnit,string DataUnitId,string DataAccessId,string? RunId=null,string? MenuName=null);
