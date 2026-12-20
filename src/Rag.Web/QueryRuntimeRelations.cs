using System.Security.Cryptography;
using System.Text;
using Rag.Core;
namespace Rag.Web;

// Operator-owned opt-in configuration. No client path, run selector or semantic alias.
internal sealed record QueryRuntimeEntry(string Id,string SourceId,int Configuration,string SnapshotId,long Generation,
    string ProfileId,string DossierId,string AdmissionId,string PackageId,string PacketSha256,List<string> RunIds);
internal sealed record QueryRuntimeConfiguration(string Version,List<QueryRuntimeEntry> Entries);
internal sealed record QueryRuntimePin(string CatalogSha256,string BindingId,string ProjectionSha256);
internal sealed record QueryRuntimeProjection(ObservedHypothesisAnswer Proposal,List<AblRuntimeReport> Reports,
    string Status,string Message,string? Text);
internal sealed class QueryRuntimeRelations
{
    readonly string _file,_packet,_sha;readonly QueryRuntimeConfiguration _configuration;
    QueryRuntimeRelations(string file,string packet,string sha,QueryRuntimeConfiguration configuration){_file=file;_packet=packet;_sha=sha;_configuration=configuration;}
    static byte[] Bytes(string file){Wire.Require(Path.IsPathFullyQualified(file)&&!file.StartsWith(@"\\",StringComparison.Ordinal)&&new DriveInfo(Path.GetPathRoot(file)!).DriveType!=DriveType.Network,"Sólo paquetes locales del host.");Paths.NoLinks(file);using var s=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);Wire.Require(s.Length is >0 and <=65536,"Paquete de consulta runtime fuera de límite.");var bytes=new byte[(int)s.Length];s.ReadExactly(bytes);return bytes;}
    static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static bool Hash(string value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    internal static QueryRuntimeRelations? Load(string? file,string? packet)
    {
        if(file is null)return null;Wire.Require(packet is not null,"La consulta runtime requiere --code-runtime-observations /3 explícito.");
        file=Paths.Full(file);packet=Paths.Full(packet!);var bytes=Bytes(file);var config=Wire.Decode<QueryRuntimeConfiguration>(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
        Wire.Require(config.Version=="query-runtime-relations/1"&&config.Entries is {Count:>0 and <=8},"Configuración de consulta runtime no admitida.");
        var packetSha=Sha(Bytes(packet));
        Wire.Require(config.Entries.Select(e=>e.Id).Distinct().Count()==config.Entries.Count,"Ámbitos runtime duplicados.");
        foreach(var e in config.Entries)Wire.Require(Hash(e.Id)&&e.SourceId is {Length:>0 and <=64}&&e.SourceId.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')
            &&e.Configuration>0&&e.Generation>0&&new[]{e.SnapshotId,e.ProfileId,e.DossierId,e.AdmissionId,e.PackageId,e.PacketSha256}.All(Hash)&&e.PacketSha256==packetSha
            &&e.RunIds is {Count:>0 and <=8}&&e.RunIds.Distinct(StringComparer.Ordinal).Count()==e.RunIds.Count
            &&e.RunIds.All(r=>r is {Length:>0 and <=64}&&r.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')),"Ámbito de consulta runtime incompleto o no fijado.");
        return new(file,packet,Sha(bytes),config);
    }
    void CheckPins(QueryRuntimeEntry e){Wire.Require(Sha(Bytes(_file))==_sha&&Sha(Bytes(_packet))==e.PacketSha256,"La habilitación o captura runtime cambió; requiere revisión del host.");}
    internal SearchResult? Search(string question,ManagedCodeSources sources,Func<string,bool> canRead,CancellationToken ct)
    {
        var matches=new List<(QueryRuntimeEntry Entry,QueryRuntimeProjection Projection)>();
        foreach(var e in _configuration.Entries){ct.ThrowIfCancellationRequested();if(!canRead(e.SourceId))continue;
            try{CheckPins(e);var p=sources.Use(e.SourceId,e.Configuration,(w,c)=>w.QueryRuntimeProjection(e,_packet,question,c,ct));if(p is not null)matches.Add((e,p));}
            catch(Exception error)when(CodeRelationQueries.Unavailable(error)){return Closed("No se puede verificar el expediente runtime habilitado. No se entrega una relación ni un valor.");}
        }
        if(matches.Count==0)return null;
        if(matches.Count!=1)return Closed("Hay varios expedientes runtime habilitados que responden al concepto; no se elige una ejecución.");
        var (entry,projection)=matches[0];var pin=Pin(entry,question,projection);
        if(!Verify(pin,null,sources,canRead,ct))return Closed("La evidencia o el acceso runtime cambió antes de entregar la respuesta.");
        var citations=projection.Text is null?[]:projection.Proposal.Citations.Select(c=>new CitationView(entry.PackageId,c.EvidenceId,entry.SourceId,c.UnitPath,entry.SnapshotId,null,c.ByteOffset,c.ByteLength,c.Text!,null){SourceSha256=c.SourceSha256,Code=pin}).ToList();
        return new("code-runtime",projection.Status,projection.Message,null,citations,Answer:projection.Text,Reason:"HostEnabledRuntimeRelation"){CodeContext=pin};
    }
    static SearchResult Closed(string message)=>new("code-runtime","EvidenceOnly",message,null,[],Reason:"RuntimeUnconfirmed");
    QueryCodeEvidence Pin(QueryRuntimeEntry e,string question,QueryRuntimeProjection p)=>new(e.SourceId,e.Configuration,e.SnapshotId,e.Generation,e.ProfileId,e.DossierId,e.PackageId,question,Wire.Hash(Wire.Encode(p.Proposal))){Runtime=new(_sha,e.Id,Wire.Hash(Wire.Encode(p)))};
    internal bool Verify(QueryCodeEvidence pin,QueryTurnCitation? citation,ManagedCodeSources sources,Func<string,bool> canRead,CancellationToken ct)
        => ReadVerified(pin,sources,canRead,ct) is {} p&&(citation is null||CitationMatches(pin,citation,p));
    static bool CitationMatches(QueryCodeEvidence pin,QueryTurnCitation citation,QueryRuntimeProjection p)=>p.Text is not null
        &&citation.Code==pin&&citation.SourcePage is null&&!citation.Walkthrough&&citation.Page is null
        &&p.Proposal.Citations.Any(c=>c.EvidenceId==citation.Id&&c.UnitPath==citation.UnitPath&&c.SourceSha256==citation.SourceSha256
            &&citation.ContentVersionId==pin.SnapshotId&&citation.ResultId==pin.PackageId&&c.Text is not null&&c.Text.StartsWith(citation.Text,StringComparison.Ordinal));
    internal bool VerifyTurn(QueryTurn turn,ManagedCodeSources sources,Func<string,bool> canRead,CancellationToken ct)
    {
        if(turn.CodeContext is not {} pin||turn.State!="Completed"||turn.Question!=pin.Question
            ||turn.Citations.Select(c=>c.Id).Distinct().Count()!=turn.Citations.Count||ReadVerified(pin,sources,canRead,ct) is not {} p)return false;
        // All citations and even a citeless negative belong to this one fresh proof.
        return turn.Answer==p.Text&&turn.Message==p.Message&&turn.Status==p.Status
            &&turn.Citations.Count==(p.Text is null?0:p.Proposal.Citations.Count)
            &&turn.Citations.All(c=>CitationMatches(pin,c,p))&&canRead(pin.SourceId);
    }
    QueryRuntimeProjection? ReadVerified(QueryCodeEvidence pin,ManagedCodeSources sources,Func<string,bool> canRead,CancellationToken ct)
    {
        if(pin.Runtime is not {} runtime||runtime.CatalogSha256!=_sha||!canRead(pin.SourceId))return null;
        try{
            var e=_configuration.Entries.SingleOrDefault(e=>e.Id==runtime.BindingId);if(e is null)return null;CheckPins(e);
            var projection=sources.Use(e.SourceId,e.Configuration,(w,c)=>w.QueryRuntimeProjection(e,_packet,pin.Question,c,ct));
            if(projection is null||Wire.Encode(Pin(e,pin.Question,projection))!=Wire.Encode(pin))return null;
            CheckPins(e);return canRead(pin.SourceId)?projection:null;
        }catch(Exception error)when(CodeRelationQueries.Unavailable(error)){return null;}
    }
}
internal sealed partial class CodeWorkbench
{
    internal QueryRuntimeProjection? QueryRuntimeProjection(QueryRuntimeEntry entry,string packet,string question,CodeSourceRevision configuration,CancellationToken ct)
    {
        var selected=LineageScope(entry.SnapshotId,entry.Generation,configuration);Wire.Require(selected.Snapshot.Profile.Fingerprint==entry.ProfileId,"Perfil runtime cambiado.");
        var d=_workspace!.ReadRuleIngestion(entry.DossierId);Wire.Require(d.SnapshotId==entry.SnapshotId&&d.ProfileId==entry.ProfileId&&d.Generation==entry.Generation,"Expediente runtime de otro ámbito.");
        var packages=_workspace.ObservedHypotheses(entry.AdmissionId);var package=packages.SingleOrDefault(p=>p.Id==entry.PackageId);Wire.Require(package is not null,"Falta paquete runtime congelado y vigente.");
        if(!package!.Model.Candidates.Any(c=>c.Aliases.Append(c.Concept).Any(a=>CodeRelationQueries.Mentions(question,a))))return null;
        var context=_workspace.ReadObservedHypothesisContext(entry.PackageId,packet,question,ct);var admission=context.Admission;
        Wire.Require(admission.Id==entry.AdmissionId&&admission.DossierId==entry.DossierId&&admission.PacketSha256==entry.PacketSha256,"Registro runtime de otro paquete.");
        var proposal=context.Answer;
        if(proposal.State!="Partial"||proposal.Candidates.Count!=1)return new(proposal,[],"EvidenceOnly","No hay una relación runtime unívoca respaldada para esa pregunta; no se calcula ningún valor.",null);
        var candidate=proposal.Candidates.Single();var admitted=admission.Candidates.SingleOrDefault(c=>c.Key==candidate.Key);Wire.Require(admitted is not null,"Relación sin candidato admitido.");
        var reports=new List<AblRuntimeReport>();foreach(var run in entry.RunIds.Order(StringComparer.Ordinal)){
            ct.ThrowIfCancellationRequested();var report=AblRuntimeObservations.Read(packet,selected.Snapshot,entry.Generation,run,_workspace);
            Wire.Require(report.SelectedRunId==run&&report.Runs.Count==1&&report.Runs[0].Id==run&&report.Dossier?.DossierId==entry.DossierId&&report.ProfileId==entry.ProfileId,"Captura o sesión runtime no acreditada.");reports.Add(report);
        }
        var effect=candidate.Fields.Single(f=>f.Kind=="Effect").Proposal;Wire.Require(!string.IsNullOrWhiteSpace(effect)&&proposal.Citations.Count is >0 and <=12&&proposal.Citations.All(c=>c.Text is not null),"Relación sin evidencia completa.");
        QueryRuntimeProjection RelationOnly()=>new(proposal,reports,"ProposedRelation","Relación fuente propuesta; ejecución ambigua. Explicación determinista, sin generación.",
            $"La fuente propone para «{candidate.Concept}»: {effect}. Hay varias ejecuciones o instancias posibles en el ámbito habilitado; no se elige la primera ni se atribuye esta relación a un pedido. El significado comercial y su validez general no están aprobados.");
        if(reports.Count!=1||reports[0].Runs[0].Calls.Count>1)return RelationOnly();
        var calls=reports[0].Runs[0].Calls;
        if(calls.Count!=1||calls[0].Instance is null||!calls[0].ReturnObserved)return new(proposal,reports,"EvidenceOnly","No hay una invocación completa y unívoca admitida en esta captura; no se puede afirmar un total, ni siquiera cero.",null);
        var call=calls[0];var instance=call.Instance!;var callbacks=instance.Callbacks;
        if(callbacks is {Count:0})return new(proposal,reports,"EvidenceOnly","En la captura de laboratorio habilitada no hay callback de acumulación observado en este padre. No se puede afirmar un total, ni siquiera cero, ni ausencia global.",null);
        if(callbacks is not {Count:1})return RelationOnly();
        var callback=callbacks.Single();var explanation=callback.Explanation;
        Wire.Require(explanation is {Claims.Count:4}&&explanation.State=="ObservedOnly; not a general rule"
            &&admitted!.Activations.Any(a=>a.SessionId==reports[0].Runs[0].Id&&a.ExecutionId==instance.ExecutionId&&a.ReceiverInstance==instance.ReceiverInstance&&a.DatasetInstance==instance.DatasetInstance
                &&a.EntryTraceLine==callback.NativeEntryTraceLine&&a.ReturnTraceLine==callback.NativeReturnTraceLine&&a.TraceSha256==call.TraceSha256),"La activación no pertenece a esa sesión, instancia o cláusula.");
        _=LineageScope(entry.SnapshotId,entry.Generation,configuration);
        return new(proposal,reports,"ObservedRelation","Explicación determinista de una captura de laboratorio; sin generación del modelo.",
            $"En la única captura habilitada para la relación de código «{candidate.Concept}» (nombre fuente, sin significado comercial aprobado), {string.Join(' ',explanation!.Claims.Select(c=>c.Text))} Esto describe sólo esa ejecución instrumentada: el mapa no prueba lectura física, no se calcula un importe para tu pregunta ni se infieren otros pedidos o caminos.");
    }
}
