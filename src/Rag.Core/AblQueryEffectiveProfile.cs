using System.Text;
using System.Text.RegularExpressions;
namespace Rag.Core;

public sealed record AblQueryMapReference(string DataMapId, string TargetId, string ExpectedNativeProfileId);
public sealed record AblQueryConnection(int Ordinal, string LogicalName);
public sealed record AblQueryAlias(string Name, string LogicalName);
public sealed record AblQueryEffectiveProfile(string State, string Id, int PropathEntries, string PropathSha256,
    string CpInternal, string CpStream, List<AblQueryConnection> Connections, List<AblQueryAlias> Aliases,
    string RequestedName, string BufferDatabase, string BufferTable, string? QualifierLogicalName);
public sealed record AblQueryMapAttribution(string State, string Reason, string? LogicalDatabase = null,
    string? Table = null, string? DataMapId = null, string? TargetId = null, string? TargetEvidenceId = null,
    string Granularity = "BufferToSchemaTarget; no exact static query access asserted");

public static class AblQueryEffectiveProfiles
{
    // The hash uses captured context, never a physical database filename as database identity.
    public static AblQueryEffectiveProfile Parse(byte[] context, string trace)
    {
        Wire.Require(context.Length is >0 and <=65536,"Contexto nativo fuera de presupuesto.");
        var text=new UTF8Encoding(false,true).GetString(context);var lines=text.Replace("\r","").Split('\n').Where(x=>x.Length>0).Select(x=>x.Split('|')).ToList();
        Wire.Require(lines.Count<=200&&lines[0].Length==3&&lines[0][0]=="CONTEXT"&&lines[0][1]=="1"&&lines[0][2] is "RECORDED" or "SIMULATED","Formato de contexto no admitido.");
        string One(string key){var matches=lines.Where(x=>x[0]==key).ToList();Wire.Require(matches.Count==1&&matches[0].Length==2,"Campo de contexto ausente/duplicado.");return matches[0][1];}
        var known=new[]{"CONTEXT","NONCE","PROVERSION","PROPATH","CWD","CPINTERNAL","CPSTREAM","NUM-DBS","REQUESTED","DATABASE","ALIAS","QUALIFIER","BUFFER","BUFFER-CRC","FIELD","ROW-AVAILABLE","END-PROPATH","END-NUM-DBS","END-DATABASE","END-ALIAS","COMPLETE"}.ToHashSet(StringComparer.Ordinal);
        Wire.Require(lines.All(x=>known.Contains(x[0]))&&One("PROVERSION")=="11.7"&&One("COMPLETE")=="YES","Contexto incompleto o de otra versión.");
        var nonce=One("NONCE");Wire.Require(nonce.Length==32&&nonce.All(char.IsAsciiHexDigit),"Nonce de contexto inválido.");
        var simulated=lines[0][2]=="SIMULATED";var suffix=simulated?"-SIMULATED":"";
        var begin="RAG-QRY-CONTEXT"+suffix+"|"+nonce;var end="RAG-QRY-CONTEXT-END"+suffix+"|"+nonce;
        var traceLines=trace.Split('\n');var beginAt=Array.FindAll(traceLines,x=>x.TrimEnd('\r').EndsWith(begin,StringComparison.Ordinal));var endAt=Array.FindAll(traceLines,x=>x.TrimEnd('\r').EndsWith(end,StringComparison.Ordinal));
        var planAt=trace.IndexOf("QRYINFO        Query Plan:",StringComparison.Ordinal);var statsAt=trace.LastIndexOf("QRYINFO",StringComparison.Ordinal);
        Wire.Require(beginAt.Length==1&&endAt.Length==1&&trace.IndexOf(begin,StringComparison.Ordinal)<planAt&&trace.LastIndexOf(end,StringComparison.Ordinal)>statsAt,"Contexto de otra captura o sin marcadores de sesión completos.");
        var propath=One("PROPATH");Wire.Require(propath.Length is >0 and <=8192&&propath==One("END-PROPATH")&&One("NUM-DBS")==One("END-NUM-DBS"),"El perfil cambió durante la consulta.");
        bool Name(string s)=>s.Length is >0 and <=64&&s.All(x=>char.IsAsciiLetterOrDigit(x)||x is '_' or '-');
        var databases=lines.Where(x=>x[0]=="DATABASE").ToList();Wire.Require(databases.Count is >0 and <=8&&int.TryParse(One("NUM-DBS"),out var count)&&count==databases.Count,"Orden de conexiones incompleto.");
        var connections=new List<AblQueryConnection>();for(int i=0;i<databases.Count;i++){var row=databases[i];Wire.Require(row.Length==3&&row[1]==(i+1).ToString(System.Globalization.CultureInfo.InvariantCulture)&&Name(row[2]),"Conexión no lógica o sin ordinal.");connections.Add(new(i+1,row[2]));}
        Wire.Require(connections.Select(x=>x.LogicalName).Distinct(StringComparer.OrdinalIgnoreCase).Count()==connections.Count,"Nombres lógicos duplicados.");
        var aliases=new List<AblQueryAlias>();foreach(var row in lines.Where(x=>x[0]=="ALIAS")){Wire.Require(row.Length==3&&Name(row[1])&&connections.Any(x=>x.LogicalName.Equals(row[2],StringComparison.OrdinalIgnoreCase)),"Alias no resuelto en las conexiones capturadas.");aliases.Add(new(row[1],row[2]));}
        Wire.Require(aliases.Count<=64&&aliases.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==aliases.Count,"Alias ambiguos.");
        bool SameRows(string from,string to)=>lines.Where(x=>x[0]==from).Select(x=>string.Join('|',x.Skip(1))).SequenceEqual(lines.Where(x=>x[0]==to).Select(x=>string.Join('|',x.Skip(1))));
        Wire.Require(SameRows("DATABASE","END-DATABASE")&&SameRows("ALIAS","END-ALIAS"),"Conexiones/alias cambiaron durante la consulta.");
        var buffers=lines.Where(x=>x[0]=="BUFFER").ToList();Wire.Require(buffers.Count==1&&buffers[0].Length==4,"Buffer nativo ausente/ambiguo.");
        var buffer=buffers[0];Wire.Require(Name(buffer[1])&&Name(buffer[2])&&connections.Any(x=>x.LogicalName.Equals(buffer[1],StringComparison.OrdinalIgnoreCase)),"DBNAME/TABLE no resueltos a nombre lógico capturado.");
        var requested=One("REQUESTED");var parts=requested.Split('.');Wire.Require(parts.Length is 1 or 2&&parts.All(Name)&&parts[^1].Equals(buffer[2],StringComparison.OrdinalIgnoreCase),"Petición y buffer no coinciden.");
        string? qualifier=null;var qualifiers=lines.Where(x=>x[0]=="QUALIFIER").ToList();
        if(parts.Length==2){Wire.Require(qualifiers.Count==1&&qualifiers[0].Length==3&&qualifiers[0][1].Equals(parts[0],StringComparison.OrdinalIgnoreCase),"Falta contraste de calificador.");qualifier=qualifiers[0][2];var logical=connections.SingleOrDefault(x=>x.LogicalName.Equals(parts[0],StringComparison.OrdinalIgnoreCase))?.LogicalName??aliases.SingleOrDefault(x=>x.Name.Equals(parts[0],StringComparison.OrdinalIgnoreCase))?.LogicalName;Wire.Require(logical is not null&&logical.Equals(qualifier,StringComparison.OrdinalIgnoreCase),"Calificador/alias no corresponde al perfil.");}
        else Wire.Require(qualifiers.Count==0,"Calificador inesperado.");
        var internalCode=One("CPINTERNAL");var streamCode=One("CPSTREAM");Wire.Require(Name(internalCode)&&Name(streamCode),"Codepage no admitido.");
        var cwd=One("CWD");Wire.Require(cwd.Length is >0 and <=1024,"Falta contexto de PROPATH relativo.");
        var id=Wire.Hash(Wire.Encode(new{version="native-query-profile/1",proversion="11.7",propath,cwd,internalCode,streamCode,connections,aliases=aliases.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToList()}));
        return new(simulated?"Simulated":"CapturedForSession",id,propath.Split(',').Length,Wire.Hash(propath),internalCode,streamCode,connections,aliases,requested,buffer[1],buffer[2],qualifier);
    }
}

public sealed partial class Workspace
{
    public AblQueryMapAttribution AttributeQueryBuffer(Snapshot snapshot,long generation,AblQueryAnchor anchor,
        AblQueryMapReference? reference,AblQueryEffectiveProfile profile)=>_store.Read<AblQueryMapAttribution>(state=>
    {
        if(reference is null)return new("Unattributed","No se aportó vínculo explícito al mapa de datos.");
        if(reference.ExpectedNativeProfileId!=profile.Id)return new("Conflict","El vínculo pertenece a otro perfil nativo.");
        if(profile.QualifierLogicalName is {} qualifier&&!qualifier.Equals(profile.BufferDatabase,StringComparison.OrdinalIgnoreCase))return new("Conflict","El buffer contradice la resolución del calificador/alias.");
        AblDataMap map;try{map=RequireDataMap(state,reference.DataMapId);}catch(InvalidOperationException){return new("Unattributed","Mapa no disponible o no vigente.");}
        if(map.SnapshotId!=snapshot.Id||map.Generation!=generation||map.ProfileId!=snapshot.Profile.Fingerprint)return new("Conflict","Mapa de otra revisión, generación o perfil de inventario.");
        if(!map.UnitResultIds.Any(id=>state.DataUnits.TryGetValue(id,out var u)&&u.UnitPath==anchor.UnitPath&&u.SourceSha256==snapshot.Entries.Single(e=>e.Path==anchor.UnitPath).Sha256))return new("Unattributed","La fuente de la consulta no está acreditada en el mapa.");
        var schema=state.SchemaMaps[map.SchemaMapId];var target=schema.Objects.SingleOrDefault(x=>x.Id==reference.TargetId);
        if(target is null||target.Definition.Kind!="Table")return new("Unattributed","No se seleccionó una tabla exacta del mapa.");
        if(target.Definition.Database is null||!target.Definition.Database.Equals(profile.BufferDatabase,StringComparison.OrdinalIgnoreCase)||!target.Definition.Name.Equals(profile.BufferTable,StringComparison.OrdinalIgnoreCase))return new("Conflict","La identidad lógica de la tabla del mapa contradice DBNAME/TABLE; no se elige por nombre de tabla.");
        return new(profile.State=="Simulated"?"SimulatedLink":"NativeBufferLinked","Vínculo de buffer a tabla exacta de esquema; no acredita un acceso estático ni una escritura.",target.Definition.Database,target.Definition.Name,map.Id,target.Id,target.EvidenceId);
    });
}
