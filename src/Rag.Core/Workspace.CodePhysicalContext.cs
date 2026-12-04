using System.Text;
using System.Security.Cryptography;
namespace Rag.Core;
public sealed record CodePhysicalContext(string SnapshotId, long Generation, string UnitPath, string SourceSha256,
    long MatchByteOffset, int MatchByteLength, string MatchSha256, long ContextByteOffset, int ContextByteLength,
    string ContextSha256, int FirstLine, string Text, bool Truncated, bool CurrentAtCompletion, string ScopeStatement);
public sealed partial class Workspace
{
    public CodePhysicalContext ReadCodeContext(string sourceId, string snapshotId, long generation, string unitPath,
        long matchByteOffset, int matchByteLength, string matchSha256, int beforeLines = 3, int afterLines = 5, int maxChars = 1024,
        CancellationToken cancellation = default)
    {
        Wire.Require(Paths.SafeRelative(unitPath) && unitPath.Length <= 1024 && matchByteOffset >= 0 && matchByteLength is >= 1 and <= 1024
            && matchSha256.Length == 64 && matchSha256.All(char.IsAsciiHexDigit) && beforeLines is >= 0 and <= 20 && afterLines is >= 0 and <= 20
            && maxChars is >= 256 and <= 2048, "Rango o presupuesto de contexto inválido.");
        var input = _store.Read(state =>
        {
            RequireSourceActivation(state, sourceId, snapshotId, generation);var snapshot=state.Snapshots[snapshotId];
            var unit=snapshot.Entries.SingleOrDefault(e=>e.Path==unitPath&&e.State==EntryState.Incluida&&!e.IsDirectory
                &&e.Sha256 is not null&&e.Bytes is not null&&AblAnalyzer.Supports(e.Path));
            Wire.Require(unit is not null && matchByteOffset <= unit.Bytes && matchByteLength <= unit.Bytes - matchByteOffset,
                "Unidad o rango fuera del inventario ABL incluido.");return (Snapshot:snapshot,Unit:unit);
        });
        byte[]? bytes=null;
        var observation=EvidenceAuditReader.Read(input.Snapshot.ReadRoot,new(unitPath,input.Unit.Sha256!,input.Unit.Bytes!.Value,[]),
            new EvidenceAuditLimits(MaxFileBytes:1024*1024),1024*1024,cancellation,value=>bytes=value);
        Wire.Require(observation.Status==EvidenceAuditStatus.VerifiedAtRead&&bytes is not null,"No se verificó el original.");
        var start=checked((int)matchByteOffset);
        var observedMatch=Convert.ToHexString(SHA256.HashData(bytes.AsSpan(start,matchByteLength))).ToLowerInvariant();
        Wire.Require(observedMatch.Equals(matchSha256,StringComparison.OrdinalIgnoreCase),"La cita no coincide con el rango físico.");
        Wire.Require(AblAnalyzer.TryEncoding(input.Snapshot.Profile.EncodingName,out var encoding),"Codificación desconocida.");
        var bom=AblAnalyzer.Bom(bytes);
        Wire.Require((bom.Length==0||bom.CodePage==encoding.CodePage)&&start>=bom.Length,"Codificación o rango incompatible.");
        var text=encoding.GetString(bytes,bom.Length,bytes.Length-bom.Length);
        var matchStart=encoding.GetString(bytes,bom.Length,start-bom.Length).Length;
        var matchLength=encoding.GetString(bytes,start,matchByteLength).Length;
        Wire.Require(matchLength<=maxChars,"La coincidencia excede el presupuesto de contexto.");
        var lineStart=matchStart==0?0:text.LastIndexOf('\n',matchStart-1)+1;var contextStart=lineStart;
        for(var i=0;i<beforeLines&&contextStart>0;i++)contextStart=contextStart<=1?0:text.LastIndexOf('\n',contextStart-2)+1;
        var contextEnd=text.IndexOf('\n',matchStart+matchLength);if(contextEnd<0)contextEnd=text.Length;
        for(var i=0;i<afterLines&&contextEnd<text.Length;i++){var following=text.IndexOf('\n',contextEnd+1);contextEnd=following<0?text.Length:following;}
        var originalStart=contextStart;var originalEnd=contextEnd;
        if(contextEnd-contextStart>maxChars)
        {
            contextStart=Math.Max(contextStart,matchStart-(maxChars-matchLength)/2);
            if(contextStart>0&&char.IsLowSurrogate(text[contextStart]))contextStart--;
            contextEnd=Math.Min(contextEnd,contextStart+maxChars);
            if(contextEnd<text.Length&&contextEnd>contextStart&&char.IsHighSurrogate(text[contextEnd-1]))contextEnd--;
        }
        Wire.Require(contextStart<=matchStart&&contextEnd>=matchStart+matchLength,"No cabe el rango completo en el contexto.");
        var offset=bom.Length+encoding.GetByteCount(text.AsSpan(0,contextStart));var length=encoding.GetByteCount(text.AsSpan(contextStart,contextEnd-contextStart));
        cancellation.ThrowIfCancellationRequested();
        var current=_store.Read(state=>state.Latest.GetValueOrDefault(sourceId)==snapshotId&&state.SourceGenerations.GetValueOrDefault(sourceId)==generation);
        return new(snapshotId,generation,unitPath,input.Unit.Sha256!,matchByteOffset,matchByteLength,observedMatch,offset,length,
            Convert.ToHexString(SHA256.HashData(bytes.AsSpan(offset,length))).ToLowerInvariant(),text.AsSpan(0,contextStart).Count('\n')+1,
            text[contextStart..contextEnd],contextStart!=originalStart||contextEnd!=originalEnd,current,
            "Contexto físico de una cita verificada, con líneas vecinas y presupuesto explícito. No es evidencia de ejecución ni interpretación semántica.");
    }
}
