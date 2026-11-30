using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;
namespace Rag.Web;
internal static class BusinessPackageImport
{
    private static bool Key(string? s)=>s is{Length:>0 and <=64}&&s.All(c=>char.IsAsciiDigit(c)||char.IsAsciiLetterLower(c)||c is '-' or '_');
    private static bool Label(string? s,int max=400)=>s is{Length:>0}&&s.Length<=max&&!s.Any(char.IsControl);
    private static string Hash(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
    private static byte[] Bytes(string file){
        file=Paths.Full(file);Paths.NoLinks(file);Wire.Require(new FileInfo(file).Length is >0 and <=524288,"Paquete fuera del presupuesto de 512 KiB.");
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);Wire.Require(stream.Length is >0 and <=524288,"Paquete fuera de presupuesto.");var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);return bytes;
    }
    internal static BusinessPackageInput Read(string file)=>Parse(Bytes(file));
    private static BusinessPackageInput Parse(byte[] bytes){
        using var parsed=JsonDocument.Parse(bytes);Unique(parsed.RootElement);
        var p=Wire.Decode<BusinessPackageInput>(new UTF8Encoding(false,true).GetString(bytes));
        Wire.Require(p.Format=="rag-business-evidence-package/1"&&Key(p.Id)&&Label(p.Version,120)&&p.Classification is "SyntheticSanitized" or "Sanitized"
            &&Label(p.SanitizationDeclaration,1000)&&p.Profiles is{Count:>=1 and <=4}&&p.Sources is{Count:>=2 and <=4}&&p.Cases is{Count:>=1 and <=4},"Contrato o clasificación declarada del paquete no admitidos.");
        Wire.Require(p.Profiles.All(x=>x is not null&&Key(x.Id)&&x.Profile is not null&&x.Profile.EncodingName=="utf-8"
                &&(x.Profile.ProPath??[]).All(v=>v=="."||Paths.SafeRelative(v)))&&p.Profiles.Select(x=>x.Id).Distinct().Count()==p.Profiles.Count
            &&p.Sources.All(s=>s is not null&&Key(s.Id)&&Label(s.Title,120)&&Label(s.Version,120)&&p.Profiles.Any(v=>v.Id==s.ProfileId)&&s.Files is{Count:>=1 and <=24})
            &&p.Sources.Select(x=>x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()==p.Sources.Count
            &&p.Cases.All(x=>x is not null)&&p.Cases.Select(x=>x.Id).Distinct().Count()==p.Cases.Count,"Fuentes, perfiles o casos duplicados/inválidos.");
        long total=0;
        foreach(var s in p.Sources){
            Wire.Require(s.Files.All(f=>f is not null)&&s.Files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==s.Files.Count,"Archivo duplicado.");
            foreach(var f in s.Files){
                Wire.Require(f.Path is not null&&Paths.SafeRelative(f.Path)&&!f.Path.Contains(':')&&!f.Path.Contains('\\')
                    &&new[]{".p",".w",".i",".cls",".df",".json"}.Contains(Path.GetExtension(f.Path),StringComparer.OrdinalIgnoreCase)
                    &&f.Text is not null,"Archivo de paquete no admitido.");
                var b=Encoding.UTF8.GetBytes(f.Text!);total+=b.Length;
                Wire.Require(b.Length is >0 and <=65536&&total<=262144&&Hash(b)==f.Sha256,"Huella o presupuesto de archivo incorrectos.");
            }
        }
        foreach(var c in p.Cases){
            Wire.Require(Key(c.Id)&&Label(c.Title,120)&&Label(c.Question,1000)&&Label(c.DeclaredExplanation,2000)
                &&Label(c.MenuName,128)&&Label(c.MenuItem,128)&&Label(c.DataField,256)
                &&c.Statement is{Length:>0 and <=2000}&&c.Statement.All(v=>!char.IsControl(v)||v is '\r' or '\n' or '\t')
                &&c.Schemas is{Count:>=1 and <=4}&&c.Screen is not null,"Caso inválido.");
            var s=p.Sources.SingleOrDefault(s=>s.Id==c.SourceId);
            Wire.Require(s is not null&&s.Version==c.SourceVersion&&s.ProfileId==c.ProfileId,"Vínculo de código de otra fuente, versión o perfil.");
            foreach(var unit in c.Schemas.Append(c.MenuUnit).Append(c.FacadeUnit).Append(c.ProcedureUnit))Wire.Require(s!.Files.Any(f=>f.Path==unit),"Unidad no incluida en esa fuente.");
            var source=p.Sources.SingleOrDefault(s=>s.Id==c.Screen.SourceId);
            Wire.Require(source is not null&&source.Version==c.Screen.SourceVersion&&source.Id!=c.SourceId,"Fuente/versión de pantalla inconsistente.");
            var sf=source!.Files.SingleOrDefault(f=>f.Path==c.Screen.Unit);Wire.Require(sf is not null,"Fuente de pantalla ausente.");
            using(var screenJson=JsonDocument.Parse(sf!.Text)){Unique(screenJson.RootElement);}
            var doc=Wire.Decode<BusinessPackageScreenDocument>(sf.Text);
            Wire.Require(doc.Version=="rag-business-screen/1"&&doc.ApplicationId==c.Screen.ApplicationId&&doc.ApplicationVersion==c.Screen.ApplicationVersion
                &&doc.ScreenId==c.Screen.ScreenId&&Label(doc.ScreenName,120)&&doc.Menu==new BusinessPackageScreenTarget(c.SourceId,c.SourceVersion,c.ProfileId,c.MenuUnit,c.MenuName,c.MenuItem),"Pantalla y menú no corresponden a la misma versión declarada.");
        }
        return p;
    }
    private static void Unique(JsonElement e){if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var p in e.EnumerateObject()){Wire.Require(names.Add(p.Name),"Campos JSON duplicados.");Unique(p.Value);}}else if(e.ValueKind==JsonValueKind.Array)foreach(var v in e.EnumerateArray())Unique(v);}
    internal static BusinessPackageReceipt Import(string file,string root,string? hostState=null){
        var frozen=Bytes(file);var input=Parse(frozen);var sha=Hash(frozen);root=Paths.Full(root);Paths.NoLinks(root);
        var state=hostState is null?Path.Combine(root,"web-state"):Paths.Full(hostState);
        if(hostState is not null){Paths.NoLinks(state);Wire.Require(Directory.Exists(state)&&!Paths.Within(root,state)&&!Paths.Within(state,root),"El paquete requiere artefactos separados de un almacenamiento existente.");}
        var receipt=Path.Combine(root,"business-package-import.json");
        if(Directory.Exists(root)){
            Wire.Require(File.Exists(receipt),"Destino existente sin importación sellada; se conserva y no se reintenta.");
            var seal=receipt+".sha256";Wire.Require(File.Exists(seal)&&new FileInfo(receipt).Length<=65536&&File.ReadAllText(seal)==Hash(File.ReadAllBytes(receipt)),"El recibo de importación está incompleto o cambió; no se repara ni se republica.");
            var prior=Wire.Decode<BusinessPackageReceipt>(File.ReadAllText(receipt));
            Wire.Require(prior.Format=="business-package-import/1"&&prior.InputSha256==sha&&prior.Id==input.Id&&prior.Version==input.Version
                &&prior.State==state&&prior.Scope==Path.Combine(root,"sources")&&prior.Mounts==Path.Combine(root,"mounts.json")
                &&prior.SourceStates.All(s=>s.Value==Path.Combine(root,"analysis",s.Key))
                &&prior.Cases.All(c=>c.PackageSha256==sha&&input.Cases.Any(i=>i.Id==c.Id)),"No se sustituye un paquete por otra versión ni se reutiliza un destino alterado.");
            if(hostState is not null){
                var catalog=Path.Combine(state,"managed-code",Wire.Id(Paths.Full(prior.Scope)));
                Wire.Require(File.Exists(Path.Combine(catalog,"workspace.json")),"El host no conserva el catalogo sellado del paquete; restaure el estado compatible o importe en otra raiz nueva. No se reactiva durante replay.");
                new WorkspaceStore(catalog).Read(s=>{
                    Wire.Require(input.Sources.All(source=>s.RegisteredCodeSources?.GetValueOrDefault(source.Id) is {} registered
                        &&registered.Folder==source.Id&&registered.History.Count>0&&registered.History[0].Profile.Fingerprint==input.Profiles.Single(p=>p.Id==source.ProfileId).Profile.Fingerprint),"El catalogo del host no corresponde al paquete sellado.");
                    return true;
                });
            }
            return prior; // Replay must not re-register/reactivate sources or repeat static analysis.
        }
        Directory.CreateDirectory(root);using var owner=new FileStream(Path.Combine(root,"import-owner"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var scope=Path.Combine(root,"sources");Directory.CreateDirectory(scope);
        var states=new Dictionary<string,string>();var snapshots=new Dictionary<string,Snapshot>();
        foreach(var s in input.Sources){
            var source=Path.Combine(scope,s.Id);Directory.CreateDirectory(source);
            foreach(var f in s.Files){var target=Path.GetFullPath(Path.Combine(source,f.Path));Wire.Require(Paths.Within(target,source),"Ruta fuera de la fuente.");Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.WriteAllBytes(target,Encoding.UTF8.GetBytes(f.Text));}
            var analysis=Path.Combine(root,"analysis",s.Id);states.Add(s.Id,analysis);
            var profile=input.Profiles.Single(p=>p.Id==s.ProfileId).Profile;
            var w=new Workspace(analysis);snapshots.Add(s.Id,w.Scan(source,s.Id,profile,s.Files.Select(f=>Path.GetExtension(f.Path))).Snapshot);
            var schemas=input.Cases.Where(c=>c.SourceId==s.Id).SelectMany(c=>c.Schemas).Distinct().ToList();
            if(schemas.Count>0)w.RunData(s.Id,schemas,maxTasks:300); // C# textual analysis; never invoke an AVM.
        }
        // Validate the entire package against a private catalog before attaching
        // anything to the host. A bad case cannot leave partly registered sources.
        var validationState=hostState is null?state:Path.Combine(root,"validation-state");
        var first=input.Sources.First();new Workspace(validationState).Scan(Path.Combine(scope,first.Id),"package-shell",input.Profiles.Single(p=>p.Id==first.ProfileId).Profile);
        var managed=new ManagedCodeSources(validationState,scope,null,null,analysisStateCopies:states);
        foreach(var s in input.Sources)managed.Change(new(s.Id,s.Id,s.Title,true,input.Profiles.Single(p=>p.Id==s.ProfileId).Profile,0,Guid.NewGuid()),default);
        var cases=new List<ImportedBusinessCase>();
        foreach(var c in input.Cases){
            var w=Workspace.OpenReadOnly(states[c.SourceId]);var snap=snapshots[c.SourceId];var unit=w.DataUnits().SingleOrDefault(v=>v.Current&&v.Result.UnitPath==c.ProcedureUnit&&v.Result.Analysis.Complete)?.Result;
            Wire.Require(unit is not null,"No hay extracción completa del procedimiento de la regla.");
            var access=unit!.Analysis.Accesses.Where(a=>a.Name==c.DataField&&a.Role=="WriteField").Where(a=>w.ReadAblEvidence(c.SourceId,snap.Root,snap.Id,unit.EvidenceByItem[a.StatementId]).Text==c.Statement).ToList();
            Wire.Require(access.Count==1,"La asignación declarada no identifica una cita literal única.");
            var selection=new CodeRulePathSelection(c.SourceId,1,snap.Id,unit.Generation,snap.Profile.Fingerprint,c.MenuUnit,c.MenuItem,c.ProcedureUnit,unit.Id,access[0].Id,null,c.MenuName);
            var ss=snapshots[c.Screen.SourceId];var sw=Workspace.OpenReadOnly(states[c.Screen.SourceId]);
            var screen=new ImportedScreenBinding(new(c.Screen.SourceId,1,ss.Id,sw.InspectAblSnapshot(c.Screen.SourceId,ss.Root,ss.Id).Generation,ss.Profile.Fingerprint,c.Screen.Unit,c.Screen.ScreenId,c.Screen.ApplicationId,c.Screen.ApplicationVersion),new(c.SourceId,c.SourceVersion,c.ProfileId,c.MenuUnit,c.MenuName,c.MenuItem));
            var binding=new ImportedBusinessCase(c.Id,c.Title,c.Question,c.DeclaredExplanation,selection,c.FacadeUnit,screen,input.Id,input.Version,sha);
            var path=managed.Use(selection.SourceId,1,(wb,config)=>wb.BusinessRulePath(selection,config,null,default));
            Wire.Require(path.ResolvedMenuName==c.MenuName&&path.Stages.Any(s=>s.Relation=="Handler → "+c.FacadeUnit)
                &&path.Stages.Any(s=>s.Relation.StartsWith(c.ProcedureUnit+" → ",StringComparison.Ordinal)),"El grafo existente no acredita la cadena declarada; no se sella el paquete.");
            managed.Use(screen.Selection.SourceId,1,(wb,config)=>wb.BusinessPackageScreen(binding,config,default));cases.Add(binding);
        }
        if(hostState is not null){
            var registered=new WorkspaceStore(Path.Combine(validationState,"managed-code",Wire.Id(Paths.Full(scope)))).Read(s=>s.RegisteredCodeSources!);
            new WorkspaceStore(Path.Combine(state,"managed-code",Wire.Id(Paths.Full(scope)))).Update(s=>{
                Wire.Require(s.RegisteredCodeSources is null||s.RegisteredCodeSources.Count==0,"No se sustituye un catalogo existente.");
                s.RegisteredCodeSources=registered;return true;
            });
        }
        var mounts=Path.Combine(root,"mounts.json");File.WriteAllText(mounts,Wire.Encode(new CodeAnalysisMountConfiguration("code-analysis-mounts/1",states.Select(s=>new CodeAnalysisMount(s.Key,s.Value)).ToList())));
        var result=new BusinessPackageReceipt("business-package-import/1",sha,input.Id,input.Version,state,scope,mounts,cases,states,input.Sources.ToDictionary(s=>s.Id,s=>s.Version));
        File.WriteAllText(receipt,Wire.Encode(result));File.WriteAllText(receipt+".sha256",Hash(File.ReadAllBytes(receipt)));return result;
    }
}
