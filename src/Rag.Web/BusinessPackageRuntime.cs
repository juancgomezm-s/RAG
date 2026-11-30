using System.Text;
using System.Text.Json;
using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    internal CodeScreenEvidence BusinessPackageScreen(ImportedBusinessCase binding,CodeSourceRevision configuration,CancellationToken token){
        var s=binding.Screen.Selection;var selected=LineageScope(s.SnapshotId,s.Generation,configuration);
        Wire.Require(selected.Snapshot.Profile.Fingerprint==s.ProfileId&&!selected.Snapshot.IsPartial,"Evidencia no disponible.");
        var bytes=ReadPinnedBusinessSource(selected.Snapshot,s.UnitPath,token);var text=new UTF8Encoding(false,true).GetString(bytes);
        var d=Wire.Decode<BusinessPackageScreenDocument>(text);
        Wire.Require(d.Version=="rag-business-screen/1"&&d.Menu==binding.Screen.Target&&d.ApplicationId==s.ApplicationId
            &&d.ApplicationVersion==s.ApplicationVersion&&d.ScreenId==s.ScreenId,"Evidencia no disponible.");
        LineageScope(s.SnapshotId,s.Generation,configuration);
        return new(Wire.Id("business-package-screen/1",Wire.Encode(s),Wire.Encode(binding.Screen.Target)),s.SourceId,s.SnapshotId,s.Generation,s.ProfileId,
            s.UnitPath,d.ApplicationId,d.ApplicationVersion,d.ScreenId,d.ScreenName,d.Menu.MenuName,text,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),bytes.Length);
    }
}
internal sealed class BusinessPackageRuntime(BusinessPackageReceipt receipt,ManagedCodeSources sources)
{
    internal object Catalog(string source,string snapshot,CancellationToken token,Func<string,bool>? canRead=null){
        Wire.Require(canRead?.Invoke(source)??true,"Evidencia no disponible.");
        var cases=new List<object>();
        foreach(var c in receipt.Cases.Where(c=>c.Path.SourceId==source&&c.Path.SnapshotId==snapshot)){
            try{sources.Use(source,c.Path.Configuration,(w,config)=>w.BusinessRulePath(c.Path,config,null,token));
                cases.Add(new{c.Id,c.Title,c.Question,paths=new[]{c.Path.MenuUnit,c.FacadeUnit,c.Path.ProcedureUnit}.Distinct().ToArray(),c.PackageVersion,c.PackageSha256});}
            catch(Exception e) when(e is InvalidOperationException or IOException or UnauthorizedAccessException){ }
        }
        return new{version="business-package-cases/1",cases};
    }
    private ImportedBusinessCase Select(string id,string source,string snapshot,long generation){
        var c=receipt.Cases.SingleOrDefault(c=>c.Id==id&&c.Path.SourceId==source&&c.Path.SnapshotId==snapshot&&c.Path.Generation==generation);
        Wire.Require(c is not null,"Caso no disponible para la revisión/perfil seleccionado.");return c!;
    }
    private CodeRulePathReport Path(ImportedBusinessCase c,CancellationToken t)=>sources.Use(c.Path.SourceId,c.Path.Configuration,(w,config)=>w.BusinessRulePath(c.Path,config,null,t));
    internal object Answer(string id,string source,string snapshot,CodeMenuBusinessQuery input,CancellationToken token,Func<string,bool>? canRead=null){
        Wire.Require(canRead?.Invoke(source)??true,"Evidencia no disponible.");
        var c=Select(id,source,snapshot,input.ExpectedGeneration);
        string N(string s)=>string.Join(' ',s.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        if(N(input.Question)!=N(c.Question))return new{state="Abstained",message="La pregunta no corresponde al caso declarado; no se atribuye la regla.",traceState="NoObservedTrace"};
        var path=Path(c,token);CodeScreenEvidence? screen=null;string screenState="Unavailable";
        try{var s=c.Screen.Selection;Wire.Require(canRead?.Invoke(s.SourceId)??true,"Evidencia no disponible.");screen=sources.Use(s.SourceId,s.Configuration,(w,config)=>w.BusinessPackageScreen(c,config,token));screenState="DeclaredStatic";}
        catch(Exception e) when(e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException){ }
        Path(c,token); // Recheck code permission/revision after independently reading the screen.
        return new{state="DeclaredStaticEvidence",c.Id,c.Title,declaredExplanation=c.DeclaredExplanation,
            qualification="Explicación declarada por el paquete; cita literal de asignación y recorrido estático verificados. Sin dictamen semántico independiente ni cifra operativa.",
            c.PackageId,c.PackageVersion,c.PackageSha256,traceState="NoObservedTrace",traceMessage="Sin traza observada compatible; ninguna llamada se afirma ejecutada.",
            path,screenState,screen,screenEvidenceUrl=screen is null?null:$"/api/managed-code/{Uri.EscapeDataString(c.Path.SourceId)}/business-packages/{Uri.EscapeDataString(c.Id)}/screen?package={c.PackageSha256}",
            captureState="NoAuthorizedCaptureProvided"};
    }
    internal object Screen(string id,string package,CancellationToken token,Func<string,bool>? canRead=null,string? source=null){
        Wire.Require(package==receipt.InputSha256,"Evidencia no disponible.");var c=receipt.Cases.SingleOrDefault(c=>c.Id==id);Wire.Require(c is not null,"Evidencia no disponible.");
        Wire.Require((source is null||source==c!.Path.SourceId)&&(canRead?.Invoke(c!.Path.SourceId)??true)&&(canRead?.Invoke(c!.Screen.Selection.SourceId)??true),"Evidencia no disponible.");
        Path(c!,token);var s=c!.Screen.Selection;
        var screen=sources.Use(s.SourceId,s.Configuration,(w,config)=>w.BusinessPackageScreen(c,config,token));Path(c,token);return screen;
    }
}
