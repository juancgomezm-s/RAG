using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Rag.Core;

public sealed record PortableConfiguration(string Role,string Path);
public sealed record PortableRecoveryPreview(bool Ready,string Revision,List<string> Blockers,List<string> Excluded,
    List<string> Dependencies,List<string> Libraries)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortableCodeInventory? Code { get; init; }
}
public sealed record PortableRecoveryResult(string Destination,string PackageSha256,string ReceiptSha256,
    List<PortableConfiguration> Configuration,List<string> Dependencies);

/// <summary>Explicit offline relocation of published document libraries. Never rewrites immutable snapshot identities.</summary>
public static partial class PortableWorkspaceRecovery
{
    public const string Format="rag-portable-library/1";
    private const string CodeFormat="rag-portable-library/2",RepositoryFormat="rag-portable-library/3";
    private const string Metadata="portable.json",Receipt="recovery-receipt.json";
    private const int MaxMetadataBytes=LocalWorkspaceBackup.MaxManifestBytes;
    private static readonly string[] Roles=["configuracion","politica-acceso","perfil-embeddings","perfil-generacion","conectores"];
    private sealed record Config(string Role,string Original,string Relative,string Sha256,long Bytes);
    private sealed record Library(string Id,string OriginalRoot,string Publication,string Storage,List<LibraryDocument> Documents);
    private sealed record Access(string Sid,int Rights);
    private sealed record Manifest(string Format,string StateOrigin,List<Library> Libraries,List<Config> Configuration,List<string> Excluded,List<string> Dependencies,List<Access> FileAccess,string EngineSha256,PortableCodeInventory? Code=null);
    private sealed record RestoreReceipt(string Format,string Destination,string PackageSha256,Dictionary<string,string> Files);
    private sealed record Review(PortableRecoveryPreview Preview,LocalWorkspaceBackupInspection Inspection,Manifest Manifest);
    private static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string EngineHash()=>HashFile(typeof(Workspace).Assembly.Location);
    private static string HashFile(string file){using var s=LibraryGenerationAdmission.OpenFamilyRead(file);return Convert.ToHexStringLower(SHA256.HashData(s));}
    private static string Full(string path){var p=Paths.Full(path);Wire.Require(!p.StartsWith("\\\\",StringComparison.Ordinal)&&!p.StartsWith("//",StringComparison.Ordinal),"Solo rutas físicas locales.");Paths.NoLinks(p);if(File.Exists(p))Wire.Require(!File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint),"Archivo enlazado no admitido.");return p;}
    private static string Child(string root,string relative){Wire.Require(Paths.SafeRelative(relative)&&!relative.Contains(':'),"Ruta relativa inválida.");var path=Full(Path.Combine(root,relative));Wire.Require(Paths.Within(path,root),"Ruta fuera del destino.");return path;}
    private static void Absent(string path){Wire.Require(!Directory.Exists(path)&&!File.Exists(path),"El destino ya existe; no se sustituye.");Wire.Require(Directory.Exists(Path.GetDirectoryName(path)),"Falta la carpeta padre.");}
    private static List<Access> FilePermissions(string path){
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Este corte requiere preflight de ACL Windows; otros sistemas no están acreditados.");
        var security=System.IO.FileSystemAclExtensions.GetAccessControl(new FileInfo(path));var rights=new Dictionary<string,int>();
        foreach(System.Security.AccessControl.FileSystemAccessRule rule in security.GetAccessRules(true,true,typeof(System.Security.Principal.SecurityIdentifier))){
            if(rule.PropagationFlags.HasFlag(System.Security.AccessControl.PropagationFlags.InheritOnly))continue;
            Wire.Require(rule.AccessControlType==System.Security.AccessControl.AccessControlType.Allow,"ACL con denegaciones explícitas: requiere revisión del operador, no se transforma.");
            rights[rule.IdentityReference.Value]=rights.GetValueOrDefault(rule.IdentityReference.Value)|(int)rule.FileSystemRights;
        }return rights.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new Access(p.Key,p.Value)).ToList();
    }
    private static void ParentWithinSource(string path,List<Access> permitted){
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Se requiere preflight de ACL Windows.");
        var security=System.IO.FileSystemAclExtensions.GetAccessControl(new DirectoryInfo(Path.GetDirectoryName(path)!));
        foreach(System.Security.AccessControl.FileSystemAccessRule rule in security.GetAccessRules(true,true,typeof(System.Security.Principal.SecurityIdentifier))){
            if(rule.AccessControlType!=System.Security.AccessControl.AccessControlType.Allow||!rule.InheritanceFlags.HasFlag(System.Security.AccessControl.InheritanceFlags.ObjectInherit))continue;
            var sid=rule.IdentityReference.Value;if(sid=="S-1-3-0")sid=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            var mask=(int)rule.FileSystemRights;var allow=permitted.SingleOrDefault(p=>p.Sid==sid)?.Rights??0;
            Wire.Require((mask&~allow)==0,"La carpeta de destino ampliaría permisos frente a los archivos del respaldo; requiere revisión local, no se cambian ACL automáticamente.");
        }
    }
    private static bool SecretFile(string relative)=>Regex.IsMatch(relative,@"(^|/)(service-credentials[^/]*|[^/]*(credential|secret)[^/]*|tokens?[^/]*|[^/]*\.(pfx|p12|pem|key))$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static bool HasSecret(JsonNode? node,int depth=0){
        Wire.Require(depth<=24,"JSON anidado fuera de presupuesto.");
        if(node is JsonObject obj){foreach(var(key,v)in obj){
            // The existing connector catalog uses opaque secret-ref IDs, not credential values.
            if(key=="credentialReference"&&v is JsonValue r&&r.TryGetValue<string>(out var reference)&&Regex.IsMatch(reference,@"^(secret-ref:[A-Za-z0-9][A-Za-z0-9._-]{0,127}|RAG_REPO_[A-Z0-9_]{1,71})$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))continue;
            if(v is JsonValue&&PilotContinuity.SecretFields(new JsonObject{[key]=v.DeepClone()}).Count>0)return true;
            if(HasSecret(v,depth+1))return true;
        }return false;}
        if(node is JsonArray array)return array.Any(v=>HasSecret(v,depth+1));
        if(node is JsonValue value&&value.TryGetValue<string>(out var body)){
            if(body.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)||Uri.TryCreate(body,UriKind.Absolute,out var uri)&&uri.UserInfo.Length>0)return true;
            if(body.TrimStart().StartsWith('{'))try{return HasSecret(JsonNode.Parse(body),depth+1);}catch(System.Text.Json.JsonException){}
        }return false;
    }
    private static void CheckJson(byte[] bytes){Wire.Require(!Encoding.UTF8.GetString(bytes).Contains("PRIVATE KEY",StringComparison.Ordinal),"El archivo contiene material privado.");var node=JsonNode.Parse(bytes);Wire.Require(!HasSecret(node),"Hay valores de secretos: se requiere configuración por referencias, no se exportan.");}
    private static List<(string Key,string Value)> AbsoluteValues(JsonNode? node,string path=""){
        var values=new List<(string,string)>();if(node is JsonObject obj)foreach(var (key,v) in obj)values.AddRange(AbsoluteValues(v,path+"/"+key));
        else if(node is JsonArray array)for(var i=0;i<array.Count;i++)values.AddRange(AbsoluteValues(array[i],path+"/"+i));
        else if(node is JsonValue value&&value.TryGetValue<string>(out var text)&&Path.IsPathFullyQualified(text))values.Add((path,text));return values;
    }
    // Only these mutable settings reference declared configuration files. Other absolute paths are dependencies, never string-replaced.
    private static bool Mappable(string slot)=>slot is "/identity/accessPolicy" or "/business/scopePolicy";
    public static PortableRecoveryPreview Preview(string state,IReadOnlyList<PortableConfiguration> configuration,CancellationToken ct=default)=>ReviewExport(state,configuration,ct).Preview;
    private static Review ReviewExport(string state,IReadOnlyList<PortableConfiguration> configuration,CancellationToken ct){
        state=Full(state);var inspection=LocalWorkspaceBackup.Inspect(state,ct);var blockers=inspection.Issues.Select(i=>i.Code).ToList();var excluded=inspection.Files.Where(f=>SecretFile(f.RelativePath)).Select(f=>f.RelativePath).ToList();var dependencies=new List<string>{"Runtime, pesos, endpoints y variables de entorno requieren preflight local; no se arrancan ni se copian.","Las credenciales de servicio se excluyen; no se emiten otras ni se amplían permisos.","Las rutas de instantáneas históricas conservan su identidad; no constituyen dependencias ejecutables reubicadas."};
        var configs=new List<Config>();Wire.Require(configuration.Count<=16&&configuration.Select(c=>c.Role).Distinct().Count()==configuration.Count&&configuration.All(c=>Roles.Contains(c.Role)),"Roles de configuración desconocidos o repetidos.");
        foreach(var c in configuration){ct.ThrowIfCancellationRequested();var file=Full(c.Path);Wire.Require(File.Exists(file)&&new FileInfo(file).Length<=1048576,"Falta configuración declarada o excede 1 MiB.");var bytes=File.ReadAllBytes(file);try{CheckJson(bytes);}catch(Exception e)when(e is InvalidOperationException or System.Text.Json.JsonException){blockers.Add("ConfigurationRequiresSecretReview:"+c.Role);continue;}configs.Add(new(c.Role,file,"configuration/"+c.Role+".json",Sha(bytes),bytes.Length));}
        foreach(var c in configs){foreach(var (slot,value) in AbsoluteValues(JsonNode.Parse(File.ReadAllBytes(c.Original))))if(!Mappable(slot)||!configs.Any(f=>Paths.Full(f.Original)==Paths.Full(value)))blockers.Add("ExternalConfigurationPath:"+c.Role+slot);}
        var libraries=new List<Library>();PortableCodeInventory? code=null;
        if(inspection.Ready){
            var store=WorkspaceStore.OpenReadOnly(state);store.Read(s=>{

                foreach(var l in (s.DocumentLibraries??[]).Values){if(l.Pending is not null||l.ProductPublish is{FinishedUtc:null})blockers.Add("ActivePublication:"+l.Id);if(l.IndexMigration is not null)blockers.Add("MigrationRollbackRootBound:"+l.Id);if(l.Published is null){blockers.Add("UnpublishedLibrary:"+l.Id);continue;}libraries.Add(new(l.Id,Full(l.Root),l.Published.Manifest.Id,l.Storage??"legacy",l.Published.Manifest.Documents));}return true;
            });
            foreach(var f in inspection.Files.Where(f=>!excluded.Contains(f.RelativePath))){ct.ThrowIfCancellationRequested();var path=Child(state,f.RelativePath);if(f.RelativePath.EndsWith(".json",StringComparison.OrdinalIgnoreCase)){try{CheckJson(File.ReadAllBytes(path));}catch(Exception e)when(e is InvalidOperationException or System.Text.Json.JsonException){blockers.Add("StateRequiresSecretReview:"+f.RelativePath);}}}
            foreach(var l in libraries){
                foreach(var d in l.Documents){ct.ThrowIfCancellationRequested();var source=Child(l.OriginalRoot,d.Path);if(!File.Exists(source)||new FileInfo(source).Length!=d.Bytes||HashFile(source)!=d.Sha256)blockers.Add("ManagedOriginalUnavailable:"+l.Id+"/"+d.Path);}
                if(Directory.Exists(l.OriginalRoot)){var scan=new InventoryScanner().Scan(l.OriginalRoot,"portable-review",new AnalysisProfile(),Workspace.LibraryFileExtensions,ct);if(scan.IsPartial)blockers.Add("SourceInventoryIncomplete:"+l.Id);var published=l.Documents.Select(d=>d.Path).ToHashSet(StringComparer.Ordinal);if(scan.Entries.Any(e=>e.State==EntryState.Incluida&&!published.Contains(e.Path)))blockers.Add("UnpublishedManagedFiles:"+l.Id);}
            }
            var settings=inspection.Files.SingleOrDefault(f=>f.RelativePath=="rag-settings.json");if(settings is not null){var document=JsonNode.Parse(File.ReadAllBytes(Child(state,settings.RelativePath)));foreach(var(slot,value) in AbsoluteValues(document))if(!Mappable(slot)||!configs.Any(c=>Paths.Full(c.Original)==Paths.Full(value)))blockers.Add("ExternalStateConfigurationPath:"+slot);if(document?["network"]?["enabled"]?.GetValue<bool>()==true)blockers.Add("NetworkReauthorizationRequired");if(document?["identity"]?["mode"]?.GetValue<string>()=="windows"&&document["identity"]?["accessPolicy"] is not JsonValue)blockers.Add("AccessPolicyRequired");}
            foreach(var f in inspection.Files.Where(f=>f.RelativePath=="remote-database-profiles.json")){if(AbsoluteValues(JsonNode.Parse(File.ReadAllBytes(Child(state,f.RelativePath)))).Count>0)blockers.Add("ConnectorHostPathsRequireReconfiguration");}
        }
        if(inspection.Ready)try{var captured=PortableCodeRecovery.Capture(state,ct);if(captured.Roots.Count>0)code=captured;}
        catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){blockers.Add("CodeRootsRequireReview:"+e.Message);}
        if(code is not null)try{excluded.AddRange(PortableRepositoryRecovery.Excluded(state,code,inspection.Files));}catch(InvalidOperationException e){blockers.Add("RepositoryMaterializationRequiresReview:"+e.Message);}
        if(libraries.Count==0&&code is null)blockers.Add("NoPublishedDocumentLibrariesOrCode");
        var permissionFiles=inspection.Files.Where(f=>!excluded.Contains(f.RelativePath)).Select(f=>Child(state,f.RelativePath)).Concat(configs.Select(c=>c.Original)).Concat(libraries.SelectMany(l=>l.Documents.Select(d=>Child(l.OriginalRoot,d.Path)))).Concat((code?.Roots??[]).SelectMany(r=>r.Files.Select(f=>Child(r.Original,f.Path)))).Distinct().ToList();
        Dictionary<string,int>? floor=null;foreach(var file in permissionFiles.Where(File.Exists)){var current=FilePermissions(file).ToDictionary(a=>a.Sid,a=>a.Rights);if(floor is null)floor=current;else foreach(var id in floor.Keys.ToArray())floor[id]&=current.GetValueOrDefault(id);}
        var manifest=new Manifest(code is null?Format:code.Repositories is null?CodeFormat:RepositoryFormat,state,libraries,configs,excluded,dependencies,(floor??[]).Where(p=>p.Value!=0).OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new Access(p.Key,p.Value)).ToList(),EngineHash(),code);
        if(libraries.Sum(l=>l.Documents.Count)+configs.Count+2>LocalWorkspaceBackup.MaxFiles)blockers.Add("PortableFileBudgetExceeded");
        if(inspection.TotalBytes+libraries.Sum(l=>l.Documents.Sum(d=>d.Bytes))+configs.Sum(c=>c.Bytes)>LocalWorkspaceBackup.MaxTotalBytes)blockers.Add("PortableByteBudgetExceeded");
        if(Encoding.UTF8.GetByteCount(Wire.Encode(manifest))>MaxMetadataBytes)blockers.Add("PortableManifestBudgetExceeded");
        var revision=Wire.Hash(Wire.Encode(new{manifest,inspection.Files,blockers}));return new(new(blockers.Count==0,revision,blockers,excluded,dependencies,libraries.Select(l=>l.Id).ToList()){Code=code},inspection,manifest);
    }
    public static LocalWorkspaceBackupCreateResult Create(string state,string package,IReadOnlyList<PortableConfiguration> configuration,string expectedRevision,bool offlineConfirmed,CancellationToken ct=default){
        Wire.Require(offlineConfirmed,"Confirma estado y fuentes sin escritores activos.");var reviewed=ReviewExport(state,configuration,ct);Wire.Require(reviewed.Preview.Ready&&reviewed.Preview.Revision==expectedRevision,"Preflight bloqueado u obsoleto; no se exporta.");
        package=Full(package);Paths.Separate(package,state);foreach(var l in reviewed.Manifest.Libraries)Paths.Separate(package,l.OriginalRoot);foreach(var root in reviewed.Manifest.Code?.Roots??[])Paths.Separate(package,root.Original);Absent(package);ParentWithinSource(package,reviewed.Manifest.FileAccess);
        var stage=Path.Combine(Path.GetDirectoryName(package)!,".rag-portable-export-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
        try{
            var exclude=reviewed.Manifest.Excluded.ToHashSet(StringComparer.Ordinal);var expected=reviewed.Inspection.Files.Where(f=>!exclude.Contains(f.RelativePath)).ToArray();
            LocalWorkspaceBackup.CreatePinned(state,Path.Combine(stage,"state.zip"),expected,exclude,ct);
            foreach(var l in reviewed.Manifest.Libraries)foreach(var d in l.Documents){var file=Child(stage,"sources/"+l.Id+"/"+d.Path);Directory.CreateDirectory(Path.GetDirectoryName(file)!);CopyChecked(Child(l.OriginalRoot,d.Path),file,d.Sha256,d.Bytes,ct);}
            foreach(var c in reviewed.Manifest.Configuration){var file=Child(stage,c.Relative);Directory.CreateDirectory(Path.GetDirectoryName(file)!);CopyChecked(c.Original,file,c.Sha256,c.Bytes,ct);}
            Wire.Require(ReviewExport(state,configuration,ct).Preview.Revision==expectedRevision,"El origen cambió durante la exportación.");File.WriteAllText(Path.Combine(stage,Metadata),Wire.Encode(reviewed.Manifest),new UTF8Encoding(false));return LocalWorkspaceBackup.Create(stage,package,true,ct);
        }finally{RemoveOwned(stage,".rag-portable-export-");}
    }
    private static void CopyChecked(string source,string target,string hash,long length,CancellationToken ct){ct.ThrowIfCancellationRequested();Wire.Require(new FileInfo(source).Length==length&&length<=LocalWorkspaceBackup.MaxFileBytes,"Archivo fuera de presupuesto.");using(var input=LibraryGenerationAdmission.OpenFamilyRead(source))using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)){input.CopyTo(output);output.Flush(true);}Wire.Require(new FileInfo(target).Length==length&&HashFile(target)==hash,"Los bytes cambiaron durante la copia.");File.SetLastWriteTimeUtc(target,File.GetLastWriteTimeUtc(source));ct.ThrowIfCancellationRequested();}
    private static void RemoveOwned(string path,string prefix){Wire.Require(Path.GetFileName(path).StartsWith(prefix,StringComparison.Ordinal),"Staging ajeno.");Paths.NoLinks(path);if(Directory.Exists(path))Directory.Delete(path,true);}
    private static void ValidateManifest(Manifest m){if(m.Code is not null)PortableCodeRecovery.Validate(m.Code);Wire.Require(m.EngineSha256==EngineHash(),"Usa el mismo binario Core que creó el respaldo; una versión distinta requiere validación explícita.");Wire.Require(m is{Libraries:not null,Configuration:not null,Excluded:not null,Dependencies:not null,FileAccess:not null}&&(m.Format==Format&&m.Code is null||(m.Format==CodeFormat&&m.Code?.Repositories is null||m.Format==RepositoryFormat&&m.Code?.Repositories is not null)&&m.Code is not null)&&Path.IsPathFullyQualified(m.StateOrigin)&&m.Libraries.Count<=64&&(m.Libraries.Count>0||m.Code?.Roots.Count>0)&&m.Libraries.Select(l=>l.Id).Distinct().Count()==m.Libraries.Count&&m.Libraries.All(l=>l is not null&&Workspace.ValidLibraryId(l.Id)&&Path.IsPathFullyQualified(l.OriginalRoot)&&l.Documents is not null)&&m.Configuration.Count<=16&&m.Configuration.Select(c=>c.Role).Distinct().Count()==m.Configuration.Count&&m.Configuration.All(c=>c is not null&&Roles.Contains(c.Role)&&Path.IsPathFullyQualified(c.Original)&&c.Relative=="configuration/"+c.Role+".json"),"Contrato portable desconocido.");}
    private static Manifest ReadPortable(string root){var path=Child(root,Metadata);Wire.Require(new FileInfo(path).Length<=MaxMetadataBytes,"Manifiesto portable fuera de presupuesto.");var m=Wire.Decode<Manifest>(File.ReadAllText(path));ValidateManifest(m);return m;}
    private static void ValidateOuter(LocalWorkspaceBackupVerifyResult verified,Manifest m){ValidateManifest(m);var allowed=new HashSet<string>(StringComparer.Ordinal){Metadata,"state.zip"};foreach(var c in m.Configuration)Wire.Require(allowed.Add(c.Relative),"Configuración duplicada.");foreach(var l in m.Libraries)foreach(var d in l.Documents)Wire.Require(Paths.SafeRelative(d.Path)&&allowed.Add("sources/"+l.Id+"/"+d.Path),"Ruta de original duplicada o inválida.");Wire.Require(allowed.SetEquals(verified.Files.Select(f=>f.RelativePath)),"El paquete contiene archivos no declarados.");}
    public static PortableRecoveryPreview PreviewRestore(string package,string destination,string expectedPackageSha256,CancellationToken ct=default,IReadOnlyList<PortableRootMapping>? rootMappings=null){
        package=Full(package);destination=Full(destination);var verified=LocalWorkspaceBackup.Verify(package,ct);var blockers=new List<string>();if(!verified.Valid||verified.PackageSha256!=expectedPackageSha256)blockers.Add("PackageHashMismatch");
        if(File.Exists(destination)||Directory.Exists(destination))blockers.Add("DestinationExists");if(!Directory.Exists(Path.GetDirectoryName(destination)))blockers.Add("DestinationParentMissing");
        if(blockers.Count>0)return new(false,"",blockers,[],[],[]);
        using var zip=ZipFile.OpenRead(package);var entry=zip.GetEntry("files/"+Metadata);Wire.Require(entry is{Length:>0 and <=MaxMetadataBytes},"No es un paquete portable.");using var reader=new StreamReader(entry.Open(),new UTF8Encoding(false,true));var m=Wire.Decode<Manifest>(reader.ReadToEnd());Wire.Require(m.Format is Format or CodeFormat or RepositoryFormat,"Formato portable desconocido.");ValidateOuter(verified,m);ParentWithinSource(destination,m.FileAccess);Paths.Separate(package,destination);Paths.Separate(destination,m.StateOrigin);foreach(var l in m.Libraries)Paths.Separate(destination,l.OriginalRoot);foreach(var root in m.Code?.Roots??[])Paths.Separate(destination,root.Original);
        if(m.Code is not null)try{PortableCodeRecovery.Bind(m.Code,rootMappings??[],destination,ct);}catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){blockers.Add("CodeMappingRequired:"+e.Message);}
        else Wire.Require((rootMappings?.Count??0)==0,"Este paquete no declara raíces de código.");
        return new(blockers.Count==0,Wire.Hash(verified.PackageSha256+"|"+destination+"|"+Wire.Encode(rootMappings)),blockers,m.Excluded,m.Dependencies,m.Libraries.Select(l=>l.Id).ToList()){Code=m.Code};
    }
    private static void Rebind(string root,string final,Manifest m){
        var store=new WorkspaceStore(Path.Combine(root,"state"));store.Update(s=>{
            Wire.Require(m.Code is not null||s.Snapshots.Count==0,"Raíces de código sin contrato explícito.");
            Wire.Require((s.DocumentLibraries?.Count??0)==m.Libraries.Count,"El catálogo no coincide.");
            foreach(var l in m.Libraries){
                Wire.Require(s.DocumentLibraries!.TryGetValue(l.Id,out var current)&&current.Published?.Manifest.Id==l.Publication
                    &&Wire.Encode(current.Published.Manifest.Documents)==Wire.Encode(l.Documents)
                    &&current.Pending is null&&current.ProductPublish is not{FinishedUtc:null}&&current.IndexMigration is null
                    &&(current.Root==l.OriginalRoot||current.Root==Path.Combine(root,"sources",l.Id)),"Identidad de biblioteca incompatible.");
                s.DocumentLibraries[l.Id]=current with{Root=Path.Combine(final,"sources",l.Id)};
            }return true;
        });
        var settings=Path.Combine(root,"state","rag-settings.json");if(File.Exists(settings))RebindSettings(settings,root,final,m);
        foreach(var c in m.Configuration){var path=Child(root,c.Relative);if(c.Role=="configuracion")RebindSettings(path,root,final,m);}
    }
    private static void RebindSettings(string path,string root,string final,Manifest m){var node=JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();foreach(var (group,key) in new[]{("identity","accessPolicy"),("business","scopePolicy")})if(node[group] is JsonObject part&&part[key] is JsonValue v&&v.TryGetValue<string>(out var old)&&old.Length>0){var c=m.Configuration.SingleOrDefault(c=>Paths.Full(c.Original)==Paths.Full(old)||Paths.Full(Path.Combine(root,c.Relative.Replace('/',Path.DirectorySeparatorChar)))==Paths.Full(old));Wire.Require(c is not null,"Referencia de configuración sin declaración.");part[key]=Path.Combine(final,c.Relative.Replace('/',Path.DirectorySeparatorChar));}File.WriteAllText(path,node.ToJsonString(Wire.Json),new UTF8Encoding(false));}
    public static PortableRecoveryResult Restore(string package,string destination,string expectedPackageSha256,bool offlineConfirmed,CancellationToken ct=default,IReadOnlyList<PortableRootMapping>? rootMappings=null){
        Wire.Require(offlineConfirmed,"Confirma que el destino está fuera de uso.");package=Full(package);destination=Full(destination);Absent(destination);Paths.Separate(package,destination);var verified=LocalWorkspaceBackup.Verify(package,ct);Wire.Require(verified.Valid&&verified.PackageSha256==expectedPackageSha256,"El paquete no coincide con la huella aprobada.");
        var preflight=PreviewRestore(package,destination,expectedPackageSha256,ct,rootMappings);Wire.Require(preflight.Ready,"Preflight de recuperación bloqueado: "+string.Join("; ",preflight.Blockers));
        var stage=Path.Combine(Path.GetDirectoryName(destination)!,".rag-portable-restore-"+Guid.NewGuid().ToString("N"));
        try{
            LocalWorkspaceBackup.RestoreForVerification(package,stage,ct);var m=ReadPortable(stage);ValidateOuter(verified,m);
            var codeBindings=m.Code is null?[]:PortableCodeRecovery.Bind(m.Code,rootMappings??[],destination,ct);
            Wire.Require(m.Code is not null||(rootMappings?.Count??0)==0,"El paquete no declara raíces.");ParentWithinSource(destination,m.FileAccess);Paths.Separate(destination,m.StateOrigin);foreach(var l in m.Libraries)Paths.Separate(destination,l.OriginalRoot);foreach(var root in m.Code?.Roots??[])Paths.Separate(destination,root.Original);
            var statePackage=Path.Combine(stage,"state.zip");var inner=LocalWorkspaceBackup.Verify(statePackage,ct);Wire.Require(inner.Valid,"Estado interno no verificable: "+string.Join(",",inner.Issues.Select(i=>i.Code)));Wire.Require(string.Equals(Paths.Full(inner.StateDirectory!),Paths.Full(m.StateOrigin),StringComparison.OrdinalIgnoreCase),"Origen interno incompatible.");Wire.Require(!inner.Files.Any(f=>SecretFile(f.RelativePath)),"El estado interno incluye almacenes de credenciales.");LocalWorkspaceBackup.RestoreForVerification(statePackage,Path.Combine(stage,"state"),ct);
            foreach(var f in inner.Files.Where(f=>f.RelativePath.EndsWith(".json",StringComparison.OrdinalIgnoreCase)))CheckJson(File.ReadAllBytes(Child(Path.Combine(stage,"state"),f.RelativePath)));
            foreach(var c in m.Configuration){var path=Child(stage,c.Relative);Wire.Require(new FileInfo(path).Length==c.Bytes&&HashFile(path)==c.Sha256,"Configuración dañada.");CheckJson(File.ReadAllBytes(path));}
            Rebind(stage,stage,m);var core=new Workspace(Path.Combine(stage,"state"));foreach(var l in m.Libraries){foreach(var d in l.Documents){ct.ThrowIfCancellationRequested();var f=Child(stage,"sources/"+l.Id+"/"+d.Path);Wire.Require(new FileInfo(f).Length==d.Bytes&&HashFile(f)==d.Sha256,"Original gestionado incompatible.");}Wire.Require(core.GetDocumentLibraryAdministration(l.Id)!.Library.PublishedId==l.Publication,"Publicación incompatible.");}
            Workspace.OpenReadOnly(Path.Combine(stage,"state")).VerifyPortablePublishedLibraries(ct);
            Rebind(stage,destination,m);if(m.Code is not null)PortableCodeRecovery.Install(Path.Combine(stage,"state"),m.Code,codeBindings);File.Delete(statePackage);var files=Inventory(stage);var receipt=new RestoreReceipt(Format,destination,expectedPackageSha256,files);var body=Wire.Encode(receipt);File.WriteAllText(Path.Combine(stage,Receipt),body,new UTF8Encoding(false));
            Wire.Require(LocalWorkspaceBackup.Verify(package,ct).PackageSha256==expectedPackageSha256,"El paquete cambió.");ct.ThrowIfCancellationRequested();if(m.Code is not null)PortableCodeRecovery.Bind(m.Code,rootMappings??[],destination,ct);Absent(destination);ParentWithinSource(destination,m.FileAccess);Directory.Move(stage,destination);return new(destination,expectedPackageSha256,Wire.Hash(body),m.Configuration.Select(c=>new PortableConfiguration(c.Role,Path.Combine(destination,c.Relative.Replace('/',Path.DirectorySeparatorChar)))).ToList(),m.Dependencies);
        }finally{RemoveOwned(stage,".rag-portable-restore-");}
    }
    private static Dictionary<string,string> Inventory(string root)=>Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Where(f=>!LibraryVectorBlocks.IsInside(root,f)&&!(f.EndsWith(".lock",StringComparison.OrdinalIgnoreCase)&&new FileInfo(f).Length==0)&&!string.Equals(f,Path.Combine(root,Receipt),StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToDictionary(f=>Paths.Relative(root,f),HashFile,StringComparer.Ordinal);
    public static void Rollback(string destination,string quarantine,string expectedReceiptSha256,bool offlineConfirmed){Wire.Require(offlineConfirmed,"Detén los procesos propios antes de revertir.");destination=Full(destination);quarantine=Full(quarantine);Paths.Separate(destination,quarantine);Absent(quarantine);var path=Child(destination,Receipt);var body=File.ReadAllText(path);Wire.Require(Wire.Hash(body)==expectedReceiptSha256,"Recibo incompatible.");var r=Wire.Decode<RestoreReceipt>(body);Wire.Require(r.Format==Format&&r.Destination==destination&&Wire.Encode(r.Files)==Wire.Encode(Inventory(destination)),"El destino cambió; se conserva para no perder trabajo.");Directory.Move(destination,quarantine);}
}
