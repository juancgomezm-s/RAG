using System.Diagnostics;
using System.Security.Cryptography;

namespace Rag.Core;

public sealed record PortableRootMapping(string Id, string Destination);
public sealed record PortableRootAccess(string Sid,int Rights);
public sealed record PortableRootFile(string Path, long Bytes, string Sha256,List<PortableRootAccess> Access);
public sealed record PortableCodeRoot(string Id, string Original, string? Commit, List<PortableRootFile> Files)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GitSubfolder {get;init;}
}
public sealed record PortableCodeSnapshot(string Id, string SourceId, string RootId, AnalysisProfile Profile);
public sealed record PortableCodeSpace(string RelativeState, List<PortableCodeSnapshot> Snapshots);
public sealed record PortableManagedScope(string Original,string RelativeState,string ConfigurationSha256);
public sealed record PortableCodeInventory(List<PortableCodeRoot> Roots, List<PortableCodeSpace> Spaces,List<PortableManagedScope> ManagedScopes)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PortableRepositoryCatalog>? Repositories {get;init;}
}
public sealed record PortableCodeBinding(PortableCodeRoot Root, string Destination);
public sealed record PortableCodeMount(string LogicalRoot, string PhysicalRoot, string AnalysisState);

/// <summary>Offline, explicit, read-only bindings. Snapshot identities and captured PROPATH never change.</summary>
public static class PortableCodeRecovery
{
    private const string Bindings = "portable-code-bindings.json", Index = "portable-code-index.json";
    private sealed record BoundSpace(string Format, PortableCodeSpace Space, List<PortableCodeBinding> Roots);
    private sealed record BoundIndex(string Format, List<string> Spaces,List<PortableManagedScope> ManagedScopes);
    internal const string Format = "rag-portable-code/1";
    internal static string Local(string path)
    {
        Wire.Require(Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\",StringComparison.Ordinal), "La raíz debe ser local y absoluta.");
        Wire.Require(!path.Split('\\','/').Any(p=>p==".."),"La raíz contiene un escape relativo; indique su ruta canónica.");
        var full=Paths.Full(path); Paths.NoLinks(full);
        Wire.Require(full!=Path.GetPathRoot(full) && new DriveInfo(Path.GetPathRoot(full)!).DriveType!=DriveType.Network,
            "Seleccione una carpeta local concreta."); return full;
    }
    private static string Hash(string file) { using var input=File.OpenRead(file); return Convert.ToHexStringLower(SHA256.HashData(input)); }
    private static string? Commit(string root)
    {
        // Never read a remote URL, credential helper, hooks, or invoke clone/fetch.
        if(!Directory.Exists(Path.Combine(root,".git"))) { Wire.Require(!File.Exists(Path.Combine(root,".git")),"Los gitfiles/worktrees requieren revisión local explícita."); return null; }
        Paths.NoLinks(Path.Combine(root,".git"));
        var info=new ProcessStartInfo("git"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"--no-optional-locks","-C",root,"rev-parse","--verify","HEAD^{commit}"})info.ArgumentList.Add(arg);
        // Ignore caller-supplied repository routing; this command only reads the declared local repository.
        info.Environment.Clear();
        foreach(var key in new[]{"SystemRoot","WINDIR","PATH","TEMP","TMP"})
            if(Environment.GetEnvironmentVariable(key) is{} value)info.Environment[key]=value;
        info.Environment["GIT_CONFIG_NOSYSTEM"]="1"; info.Environment["GIT_CONFIG_GLOBAL"]="NUL";
        using var process=Process.Start(info)!; var output=process.StandardOutput.ReadToEndAsync(); var error=process.StandardError.ReadToEndAsync();
        if(!process.WaitForExit(5000)){process.Kill(true);throw new IOException("Git no respondió dentro del plazo.");}
        var commit=output.GetAwaiter().GetResult().Trim(); _=error.GetAwaiter().GetResult();
        Wire.Require(process.ExitCode==0 && commit.Length is 40 or 64 && commit.All(Uri.IsHexDigit),"No se pudo verificar el commit local.");return commit;
    }
    private static List<PortableRootAccess> Access(string file)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Este corte requiere verificar ACL Windows.");
        var acl=System.IO.FileSystemAclExtensions.GetAccessControl(new FileInfo(file));var rights=new Dictionary<string,int>();
        foreach(System.Security.AccessControl.FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(System.Security.Principal.SecurityIdentifier)))
        {
            if(rule.PropagationFlags.HasFlag(System.Security.AccessControl.PropagationFlags.InheritOnly))continue;
            Wire.Require(rule.AccessControlType==System.Security.AccessControl.AccessControlType.Allow,"ACL con denegaciones explícitas requiere revisión local; no se transforma.");
            rights[rule.IdentityReference.Value]=rights.GetValueOrDefault(rule.IdentityReference.Value)|(int)rule.FileSystemRights;
        }
        return rights.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new PortableRootAccess(p.Key,p.Value)).ToList();
    }
    // Code roots are checked file by file with their permissions: this budget is theirs, not that of a backup.
    private const long MaxRootFileBytes=128L*1024*1024,MaxRootBytes=512L*1024*1024;
    private static List<PortableRootFile> Files(string root, CancellationToken ct,int maxFiles=4096,long maxBytes=MaxRootBytes)
    {
        Wire.Require(Directory.Exists(root),"Falta la raíz autorizada; aprovisione su copia local antes de restaurar.");
        var files=new List<PortableRootFile>();long bytes=0;var pending=new Stack<string>();pending.Push(root);var directories=0;
        while(pending.TryPop(out var folder))
        {
            Wire.Require(++directories<=8192,"La raíz excede el presupuesto de directorios.");
            var entries=Directory.EnumerateFileSystemEntries(folder).Take(8193).ToList();
            Wire.Require(entries.Count<=8192,"Demasiadas entradas en una carpeta.");
            foreach(var entry in entries.Order(StringComparer.Ordinal))
            {
            ct.ThrowIfCancellationRequested();var attributes=File.GetAttributes(entry);
            Wire.Require(!attributes.HasFlag(FileAttributes.ReparsePoint),"La raíz contiene un enlace; no se sigue.");
            if(attributes.HasFlag(FileAttributes.Directory)){if(folder==root && Path.GetFileName(entry)==".git")continue; pending.Push(entry);continue;}
            var f=new FileInfo(entry);bytes=checked(bytes+f.Length);
            Wire.Require(files.Count<maxFiles && f.Length<=MaxRootFileBytes && bytes<=maxBytes,"La raíz excede el presupuesto de verificación offline.");
            var relative=Paths.Relative(root,entry);Wire.Require(Paths.SafeRelative(relative),"Ruta fuera de la raíz.");files.Add(new(relative,f.Length,Hash(entry),Access(entry)));
            }
        }
        return files.OrderBy(f=>f.Path,StringComparer.Ordinal).ToList();
    }
    internal static PortableCodeInventory Capture(string state,CancellationToken ct)
    {
        var repositories=PortableRepositoryRecovery.Capture(state,ct);
        var spaces=new List<(string Relative,WorkspaceState State)>();
        var catalogs=new List<(string Relative,WorkspaceState State)>();
        var candidates=Directory.EnumerateFiles(state,"workspace.json",SearchOption.AllDirectories)
            .Where(f=>!repositories.SelectMany(c=>c.Trees).Any(t=>Paths.Within(f,t.Original))).Order(StringComparer.Ordinal).ToList();
        Wire.Require(candidates.Count<=128,"Demasiados espacios para recuperación portable.");
        foreach(var path in candidates)
        {
            ct.ThrowIfCancellationRequested();var dir=Path.GetDirectoryName(path)!;var rel=Paths.Relative(state,dir);
            var data=WorkspaceStore.OpenReadOnly(dir).Read(s=>s);
            Wire.Require((data.RepositorySources?.Count??0)==0&&(data.RegisteredRepositorySources?.Count??0)==0||rel=="repository-code"&&repositories.Count==1,
                "Catálogo fuera del espacio administrado portable.");
            if((data.RegisteredCodeSources?.Count??0)>0)
            { Wire.Require(rel.StartsWith("managed-code/",StringComparison.Ordinal),"Catálogo fuera del ámbito admitido.");catalogs.Add((rel,data)); }
            if(data.Snapshots.Count==0)continue;
            // Document extraction spaces are rebound by the existing library contract, never as code.
            if(dir!=state && !rel.StartsWith("code-analysis/",StringComparison.Ordinal)&&!rel.StartsWith("repository-analysis/code-analysis/",StringComparison.Ordinal))
            {
                Wire.Require(!data.Snapshots.Values.Any(s=>s.Entries.Any(e=>new[]{".p",".w",".i",".cls",".df"}.Contains(Path.GetExtension(e.Path),StringComparer.OrdinalIgnoreCase))),
                    "Análisis de código fuera de code-analysis: requiere un montaje explícito adicional.");
                continue;
            }
            Wire.Require((data.DocumentLibraries?.Count??0)==0,"Separe el análisis de código del catálogo documental antes de exportar; no se bloquean bibliotecas mixtas silenciosamente.");
            Wire.Require(data.Snapshots.Values.All(s=>!s.IsPartial&&(s.RepositorySourceId is null||repositories.SelectMany(c=>c.Trees).Any(t=>t.SourceId==s.RepositorySourceId&&t.Snapshot.Id==s.RepositorySnapshotId&&t.Original==s.Root))),"El espacio de código debe estar completo y sin catálogo materializado.");
            Wire.Require(!data.Tasks.Values.Any(t=>t.State==WorkState.EnCurso),"Detenga los productores de código antes del respaldo.");
            spaces.Add((dir==state?".":rel,data));
        }
        var originals=new List<string>();
        void Add(string root){root=Local(root);if(!originals.Contains(root,StringComparer.OrdinalIgnoreCase))originals.Add(root);}
        foreach(var space in spaces)foreach(var s in space.State.Snapshots.Values)Add(s.Root);
        foreach(var tree in repositories.SelectMany(c=>c.Trees))Add(tree.Original);
        foreach(var space in spaces)foreach(var s in space.State.Snapshots.Values)foreach(var p in s.Profile.ProPath??[])
        {
            var absolute=Path.IsPathFullyQualified(p)?Local(p):Local(Path.Combine(s.Root,p));
            Wire.Require(Path.IsPathFullyQualified(p)||absolute==s.Root||Paths.Within(absolute,s.Root),"PROPATH relativo sale de su raíz.");
            if(!originals.Any(r=>absolute==r||Paths.Within(absolute,r)))Add(absolute);
        }
        Wire.Require(originals.Count<=32,"Demasiadas raíces portables.");
        foreach(var a in originals)foreach(var b in originals.Where(b=>b!=a))Paths.Separate(a,b);
        var roots=new List<PortableCodeRoot>();
        foreach(var r in originals)
        {
            var files=Files(r,ct,4096-roots.Sum(r=>r.Files.Count),MaxRootBytes-roots.Sum(r=>r.Files.Sum(f=>f.Bytes)));
            var sameRoot=repositories.SelectMany(c=>c.Trees).Where(t=>t.Original==r).ToList();
            Wire.Require(sameRoot.Select(t=>(t.Snapshot.Commit,t.Snapshot.ManifestSha256,t.Subfolder)).Distinct().Count()<=1,"La materialización comparte identidades incompatibles.");
            var tree=sameRoot.FirstOrDefault();
            if(tree is not null)Wire.Require(PortableRepositoryRecovery.SameFiles(files,tree.Snapshot.Files),"La materialización no coincide con el manifiesto.");
            roots.Add(new(Wire.Id("portable-root/1",r),r,tree?.Snapshot.Commit??Commit(r),files){GitSubfolder=tree is null?null:tree.Subfolder??""});
        }
        Wire.Require(roots.Sum(r=>r.Files.Count)<=4096&&roots.Sum(r=>r.Files.Sum(f=>f.Bytes))<=MaxRootBytes,"Presupuesto agregado de raíces excedido.");
        foreach(var space in spaces)foreach(var s in space.State.Snapshots.Values)
        {
            var root=roots.Single(r=>r.Original==s.Root);
            Wire.Require(s.Id==s.CalculateId() && s.Entries.Where(e=>!e.IsDirectory&&e.State==EntryState.Incluida).All(e=>root.Files.Any(f=>f.Path==e.Path&&f.Bytes==e.Bytes&&f.Sha256==e.Sha256)),
                "Una revisión histórica ya no coincide con la raíz disponible; conserve una copia por revisión.");
        }
        var scopes=new List<PortableManagedScope>();
        foreach(var catalog in catalogs)
        {
            var scopeCandidates=roots.Select(r=>Path.GetDirectoryName(r.Original)!).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(scope=>catalog.Relative=="managed-code/"+Wire.Id(scope)).ToList();
            Wire.Require(scopeCandidates.Count==1,"No se puede vincular el catálogo a una raíz de código capturada.");var scope=scopeCandidates[0];
            foreach(var source in catalog.State.RegisteredCodeSources!.Values)
                Wire.Require(roots.Any(r=>r.Original==Paths.Full(Path.Combine(scope,source.Folder))) && spaces.Any(s=>s.State.Snapshots.Values.Any(x=>x.Root==Paths.Full(Path.Combine(scope,source.Folder))&&x.Profile.Fingerprint==source.History[^1].Profile.Fingerprint)),
                    "Falta raíz/análisis o cambió el perfil del catálogo; capture la revisión vigente antes de exportar.");
            scopes.Add(new(scope,catalog.Relative,Wire.Hash(Wire.Encode(catalog.State.RegisteredCodeSources))));
        }
        return new(roots,spaces.Select(s=>new PortableCodeSpace(s.Relative,s.State.Snapshots.Values.OrderBy(x=>x.Id,StringComparer.Ordinal)
            .Select(x=>new PortableCodeSnapshot(x.Id,x.SourceId,roots.Single(r=>r.Original==x.Root).Id,x.Profile)).ToList())).ToList(),scopes){Repositories=repositories.Count==0?null:repositories};
    }
    internal static void Validate(PortableCodeInventory inventory)
    {
        static bool Hash(string? s)=>s is{Length:64}&&s.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        Wire.Require(inventory is{Roots:not null,Spaces:not null,ManagedScopes:not null}&&inventory.Roots.Count is >0 and <=32
            &&inventory.Spaces.Count<=128&&(inventory.Spaces.Count>0||inventory.Repositories is{Count:>0})&&inventory.ManagedScopes.Count<=32,"Contrato de raíces incompleto.");
        Wire.Require(inventory.Roots.Select(r=>r.Id).Distinct().Count()==inventory.Roots.Count
            &&inventory.Roots.Select(r=>r.Original).Distinct(StringComparer.OrdinalIgnoreCase).Count()==inventory.Roots.Count
            &&inventory.Spaces.Select(s=>s.RelativeState).Distinct(StringComparer.OrdinalIgnoreCase).Count()==inventory.Spaces.Count,"Raíces o espacios duplicados.");
        foreach(var root in inventory.Roots)
            Wire.Require(Path.IsPathFullyQualified(root.Original)&&!root.Original.StartsWith(@"\\",StringComparison.Ordinal)
                &&root.Id==Wire.Id("portable-root/1",root.Original)&&root.Files is not null&&root.Files.Count<=4096
                &&(root.Commit is null||root.Commit.Length is 40 or 64&&root.Commit.All(Uri.IsHexDigit))
                &&root.Files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==root.Files.Count
                &&root.Files.All(f=>Paths.SafeRelative(f.Path)&&!f.Path.Contains(':')&&f.Bytes is >=0 and <=MaxRootFileBytes&&Hash(f.Sha256)
                    &&f.Access is not null&&f.Access.All(a=>a.Sid.StartsWith("S-",StringComparison.Ordinal)&&a.Sid.Length<=184)),"Recibo de raíz inválido.");
        Wire.Require(inventory.Roots.Sum(r=>r.Files.Count)<=4096&&inventory.Roots.Sum(r=>r.Files.Sum(f=>f.Bytes))<=MaxRootBytes,"Presupuesto agregado de raíces excedido.");
        foreach(var space in inventory.Spaces)
            Wire.Require((space.RelativeState=="."||Paths.SafeRelative(space.RelativeState)&&(space.RelativeState.StartsWith("code-analysis/",StringComparison.Ordinal)||space.RelativeState.StartsWith("repository-analysis/code-analysis/",StringComparison.Ordinal)))
                &&space.Snapshots is{Count:>0}&&space.Snapshots.Select(s=>s.Id).Distinct().Count()==space.Snapshots.Count
                &&space.Snapshots.All(s=>Hash(s.Id)&&s.Profile is not null&&inventory.Roots.Any(r=>r.Id==s.RootId)),"Espacio o perfil no declarado.");
        PortableRepositoryRecovery.Validate(inventory.Repositories,inventory.Roots,inventory.Spaces);
        foreach(var scope in inventory.ManagedScopes)
            Wire.Require(Path.IsPathFullyQualified(scope.Original)&&Paths.SafeRelative(scope.RelativeState)
                &&scope.RelativeState=="managed-code/"+Wire.Id(scope.Original)&&Hash(scope.ConfigurationSha256),"Ámbito portable inválido.");
    }
    internal static List<PortableCodeBinding> Bind(PortableCodeInventory inventory,IReadOnlyList<PortableRootMapping> mappings,string destination,CancellationToken ct)
    {
        Validate(inventory);
        Wire.Require(mappings.All(m=>m is not null),"Mapa de raíces nulo.");
        Wire.Require(mappings.Count==inventory.Roots.Count && mappings.Select(m=>m.Id).Distinct().Count()==mappings.Count && mappings.All(m=>inventory.Roots.Any(r=>r.Id==m.Id)),
            "Declare exactamente un mapeo por raíz del preflight; falta una raíz o hay un ID duplicado/desconocido.");
        var bindings=new List<PortableCodeBinding>();
        foreach(var root in inventory.Roots)
        {
            var target=Local(mappings.Single(m=>m.Id==root.Id).Destination);Paths.Separate(target,destination);
            foreach(var original in inventory.Roots)Paths.Separate(target,original.Original);
            foreach(var other in bindings)Paths.Separate(target,other.Destination);
            var binding=new PortableCodeBinding(root,target);Verify(binding,ct);bindings.Add(binding);
        }
        foreach(var scope in inventory.ManagedScopes)
        {
            var members=bindings.Where(b=>Paths.Within(b.Root.Original,scope.Original)).ToList();
            Wire.Require(members.Count>0 && members.All(b=>Path.GetFileName(b.Root.Original)==Path.GetFileName(b.Destination))
                && members.Select(b=>Path.GetDirectoryName(b.Destination)).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1,
                "Conserve las carpetas de las fuentes dentro de un único ámbito destino; no cambie aliases del catálogo.");
        }
        return bindings;
    }
    private static List<PortableRootFile> DeclaredFiles(string root,List<PortableRootFile> expected,CancellationToken token)
    {
        // A working copy can contain other files. They are not imported, read, or added to the analysis scope.
        var files=new List<PortableRootFile>();
        foreach(var pin in expected)
        {
            token.ThrowIfCancellationRequested();Wire.Require(Paths.SafeRelative(pin.Path)&&!pin.Path.Contains(':'),"Ruta del manifiesto inválida.");
            var file=Paths.Full(Path.Combine(root,pin.Path));Wire.Require(Paths.Within(file,root),"Escape del manifiesto.");Paths.NoLinks(Path.GetDirectoryName(file)!);
            var info=new FileInfo(file);Wire.Require(info.Exists&&(info.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0&&info.Length==pin.Bytes,"Falta o cambió un archivo del manifiesto.");
            files.Add(new(pin.Path,info.Length,Hash(file),Access(file)));
        }
        return files;
    }
    internal static void VerifyBinding(PortableCodeBinding binding,CancellationToken ct)=>Verify(binding,ct);
    private static void Verify(PortableCodeBinding binding,CancellationToken ct)
    {
        var root=Local(binding.Destination);
        Wire.Require(Directory.Exists(root),"Falta la raíz externa autorizada; reponga la copia local exacta antes de restaurar o consultar.");
        var gitRoot=root;
        if(binding.Root.GitSubfolder is {Length:>0} subfolder)
        {
            Wire.Require(Paths.SafeRelative(subfolder),"Subcarpeta Git inválida.");foreach(var part in subfolder.Split('/'))gitRoot=Path.GetDirectoryName(gitRoot)??throw new InvalidOperationException("Falta raíz Git.");
            Wire.Require(string.Equals(Paths.Full(Path.Combine(gitRoot,subfolder)),root,StringComparison.OrdinalIgnoreCase),"La subcarpeta Git no corresponde al origen.");
        }
        Wire.Require(Commit(gitRoot)==binding.Root.Commit,"El repositorio/commit del destino no coincide; no se sustituye.");
        var observed=binding.Root.GitSubfolder is null?Files(root,ct,binding.Root.Files.Count,binding.Root.Files.Sum(f=>f.Bytes)):DeclaredFiles(root,binding.Root.Files,ct);
        Wire.Require(Wire.Encode(observed)==Wire.Encode(binding.Root.Files),"La raíz destino cambió o sus huellas/ACL no coinciden; reponga la copia exacta y revise permisos localmente.");
    }
    internal static void Install(string stage,PortableCodeInventory inventory,List<PortableCodeBinding> bindings)
    {
        Validate(inventory);
        foreach(var workspace in Directory.EnumerateFiles(stage,"workspace.json",SearchOption.AllDirectories))
        {
            var dir=Path.GetDirectoryName(workspace)!;var relative=dir==stage?".":Paths.Relative(stage,dir);
            if(relative=="."||(relative.StartsWith("code-analysis/",StringComparison.Ordinal)||relative.StartsWith("repository-analysis/code-analysis/",StringComparison.Ordinal)))
                Wire.Require(WorkspaceStore.OpenReadOnly(dir).Read(s=>s.Snapshots.Count)==0||inventory.Spaces.Any(s=>s.RelativeState==relative),"Análisis sin declaración portable.");
        }
        foreach(var space in inventory.Spaces)
        {
            var dir=space.RelativeState=="."?stage:Path.Combine(stage,space.RelativeState.Replace('/',Path.DirectorySeparatorChar));
            var state=WorkspaceStore.OpenReadOnly(dir).Read(s=>s);
            Wire.Require(Matches(state,space,bindings),"El perfil, revisión o alcance del estado no coincide con el recibo.");
            File.WriteAllText(Path.Combine(dir,Bindings),Wire.Encode(new BoundSpace(Format,space,bindings)),new System.Text.UTF8Encoding(false));
        }
        foreach(var scope in inventory.ManagedScopes)
        {
            var dir=Paths.Full(Path.Combine(stage,scope.RelativeState));Wire.Require(Paths.Within(dir,stage),"Escape de catálogo.");
            Wire.Require(WorkspaceStore.OpenReadOnly(dir).Read(s=>Wire.Hash(Wire.Encode(s.RegisteredCodeSources)))==scope.ConfigurationSha256,"Cambió el catálogo o su perfil.");
        }
        PortableRepositoryRecovery.Install(stage,inventory,bindings);
        var repositorySpaces=inventory.Spaces.Where(s=>s.RelativeState.StartsWith("repository-analysis/",StringComparison.Ordinal)).Select(s=>s.RelativeState["repository-analysis/".Length..]).ToList();
        if(repositorySpaces.Count>0)File.WriteAllText(Path.Combine(stage,"repository-analysis",Index),Wire.Encode(new BoundIndex(Format,repositorySpaces,[])),new System.Text.UTF8Encoding(false));
        if(inventory.Spaces.Count>0)File.WriteAllText(Path.Combine(stage,Index),Wire.Encode(new BoundIndex(Format,inventory.Spaces.Select(s=>s.RelativeState).ToList(),inventory.ManagedScopes)),new System.Text.UTF8Encoding(false));
    }
    private static bool Matches(WorkspaceState state,PortableCodeSpace space,List<PortableCodeBinding> bindings)=>state.Snapshots.Count==space.Snapshots.Count && space.Snapshots.All(pin=>state.Snapshots.TryGetValue(pin.Id,out var snapshot)
        && snapshot.Id==snapshot.CalculateId() && snapshot.SourceId==pin.SourceId && snapshot.Root==bindings.Single(b=>b.Root.Id==pin.RootId).Root.Original
        && snapshot.Profile.Fingerprint==pin.Profile.Fingerprint);
    private static T ReadContract<T>(string file,int maxBytes)
    {
        Paths.NoLinks(Path.GetDirectoryName(file)!);
        Wire.Require(new FileInfo(file).Length is >0 && new FileInfo(file).Length<=maxBytes
            &&(File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0,"Contrato de raíces inválido o fuera de presupuesto.");
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        Wire.Require(stream.Length is >0&&stream.Length<=maxBytes,"Contrato de raíces fuera de presupuesto.");
        using var reader=new StreamReader(stream,new System.Text.UTF8Encoding(false,true));return Wire.Decode<T>(reader.ReadToEnd());
    }
    internal static bool Hydrate(string directory,WorkspaceState state)
    {
        var file=Path.Combine(directory,Bindings);if(!File.Exists(file))return false;Paths.NoLinks(file);
        var bound=ReadContract<BoundSpace>(file,1048576);
        Wire.Require(bound.Roots is not null&&bound.Space is not null,"Montaje incompleto.");
        Validate(new(bound.Roots.Select(r=>r.Root).ToList(),[bound.Space],[]));
        Wire.Require(bound.Format==Format && Matches(state,bound.Space,bound.Roots),"Perfil/revisión portable alterado; no se accede a las raíces.");
        foreach(var b in bound.Roots)Verify(b,default);
        foreach(var pin in bound.Space.Snapshots){var s=state.Snapshots[pin.Id];state.Snapshots[pin.Id]=s with{ReadRoot=bound.Roots.Single(b=>b.Root.Id==pin.RootId).Destination};}
        return true;
    }
    public static string ResolveManagedScope(string state,string supplied)
    {
        var file=Path.Combine(Paths.Full(state),Index);if(!File.Exists(file))return supplied;Paths.NoLinks(file);
        var index=Wire.Decode<BoundIndex>(File.ReadAllText(file));Wire.Require(index.Format==Format,"Índice de ámbitos desconocido.");
        foreach(var scope in index.ManagedScopes)
        {
            var logical=scope.Original;
            if(Paths.Full(supplied)==logical)return logical;
            foreach(var relative in index.Spaces)
            {
                Wire.Require(relative=="."||Paths.SafeRelative(relative),"Espacio inválido.");
                var dir=relative=="."?state:Path.Combine(state,relative);
                var matches=WorkspaceStore.OpenReadOnly(dir).Read(s=>s.Snapshots.Values.Any(s=>Paths.Within(s.Root,logical)&&Path.GetDirectoryName(s.ReadRoot)==Paths.Full(supplied)));
                if(matches)return logical;
            }
        }
        Wire.Require(index.ManagedScopes.Count==0,"Ámbito no declarado en la recuperación; indique la raíz autorizada del recibo.");return supplied;
    }
    public static string ResolveMountFromSpace(string directory,string logicalRoot)
    {
        if(!File.Exists(Path.Combine(directory,Bindings)))return logicalRoot;
        var roots=WorkspaceStore.OpenReadOnly(directory).Read(s=>s.Snapshots.Values.Where(s=>s.Root==logicalRoot).Select(s=>s.ReadRoot).Distinct().ToList());
        Wire.Require(roots.Count==1,"La raíz recuperada no corresponde al análisis.");return roots[0];
    }
    public static PortableCodeMount? ResolveMount(string state,string root)
    {
        var file=Path.Combine(Paths.Full(state),Index);if(!File.Exists(file))return null;Paths.NoLinks(file);
        Wire.Require(new FileInfo(file).Length<=65536,"Índice de raíces fuera de presupuesto.");var index=Wire.Decode<BoundIndex>(File.ReadAllText(file));Wire.Require(index.Format==Format&&index.Spaces.Count<=128,"Índice portable desconocido.");
        var matches=new List<PortableCodeMount>();
        foreach(var relative in index.Spaces)
        {
            Wire.Require(relative=="."||Paths.SafeRelative(relative),"Ruta de espacio inválida.");var dir=relative=="."?Paths.Full(state):Paths.Full(Path.Combine(state,relative));
            Wire.Require(dir==Paths.Full(state)||Paths.Within(dir,Paths.Full(state)),"Escape de espacio portable.");
            var snapshots=WorkspaceStore.OpenReadOnly(dir).Read(s=>s.Snapshots.Values.ToList());
            foreach(var s in snapshots.Where(s=>Paths.Full(root)==s.Root||Paths.Full(root)==s.ReadRoot))
                matches.Add(new(s.Root,s.ReadRoot,dir));
        }
        var unique=matches.Distinct().ToList();Wire.Require(unique.Count==1,"Raíz ausente o ambigua en el recibo; indique su mapeo autorizado.");return unique[0];
    }
}
