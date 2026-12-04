using System.Text;
using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record PortableRepositoryTree(string SourceId,string RootId,string Original,RepositorySnapshot Snapshot,string? Subfolder);
public sealed record PortableRepositoryCatalog(string RelativeState,string MetadataSha256,List<PortableRepositoryTree> Trees);
internal sealed record PortableRepositoryMount(string Format,PortableRepositoryCatalog Catalog,List<PortableCodeBinding> Roots);

/// <summary>Only verified existing worktrees supply bytes; catalog/history stay in the managed state.</summary>
public static class PortableRepositoryRecovery
{
    private const string BindingFile="portable-repository-bindings.json";
    internal const string Format="rag-portable-repository/1";
    internal static string Metadata(WorkspaceState state)=>Wire.Hash(Wire.Encode(new{state.RegisteredRepositorySources,state.RepositorySources}));
    internal static List<PortableRepositoryCatalog> Capture(string state,CancellationToken token)
    {
        var directory=Path.Combine(state,"repository-code");if(!File.Exists(Path.Combine(directory,"workspace.json")))return [];
        var catalog=WorkspaceStore.OpenReadOnly(directory).Read(s=>s);
        if((catalog.RepositorySources?.Count??0)==0&&(catalog.RegisteredRepositorySources?.Count??0)==0)return [];
        Wire.Require(catalog.RegisteredRepositorySources is{Count:>0}&&catalog.RepositorySources is{Count:>0},"El catálogo debe tener registros persistidos y publicaciones confirmadas.");
        Wire.Require(catalog.RegisteredRepositorySources.Keys.Order(StringComparer.Ordinal).SequenceEqual(catalog.RepositorySources.Keys.Order(StringComparer.Ordinal)),"Falta publicación confirmada de alguna fuente; no hay commit verificable para mapearla.");
        Wire.Require(catalog.RepositorySources.Values.All(s=>s.Preview is null),"Confirme o descarte la vista previa del repositorio antes del respaldo.");
        var analysis=new List<Snapshot>();var analysisRoot=Path.Combine(state,"repository-analysis");
        var spaces=Directory.Exists(analysisRoot)?Directory.EnumerateFiles(analysisRoot,"workspace.json",SearchOption.AllDirectories).Take(129).ToList():[];
        Wire.Require(spaces.Count<=128,"Demasiados espacios de repositorio.");
        foreach(var file in spaces)
        {
            token.ThrowIfCancellationRequested();Wire.Require(analysis.Count<=4096,"Demasiados análisis de repositorios.");
            analysis.AddRange(WorkspaceStore.OpenReadOnly(Path.GetDirectoryName(file)!).Read(s=>s.Snapshots.Values.ToList()));
        }
        var trees=new List<PortableRepositoryTree>();
        foreach(var (id,source) in catalog.RepositorySources)
        {
            Wire.Require(catalog.RegisteredRepositorySources.TryGetValue(id,out var registered)&&source.History.Count>0,"Registro o historial ausente.");
            foreach(var snapshot in source.History)
            {
                token.ThrowIfCancellationRequested();var roots=analysis.Where(s=>s.RepositorySourceId==id&&s.RepositorySnapshotId==snapshot.Id).Select(s=>s.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Wire.Require(roots.Count==1,"Falta un análisis anclado al snapshot o hay raíces ambiguas; no se reconstruye la materialización por conjetura.");
                var root=roots.SingleOrDefault()??Path.Combine(directory,"trees",id,snapshot.TreeDirectory??(snapshot.ConfigurationRevision==1?snapshot.Commit:snapshot.Id));
                root=PortableCodeRecovery.Local(root);
                // A materialization is not a Git working copy; its commit is catalog provenance.
                Wire.Require(!Directory.Exists(Path.Combine(root,".git")),"La materialización original no corresponde al contrato de árbol administrado.");
                var registration=registered!.History?.SingleOrDefault(r=>r.Number==snapshot.ConfigurationRevision)?.Registration
                    ??(snapshot.ConfigurationRevision==1?registered.Registration:throw new InvalidOperationException("Falta revisión histórica del origen."));
                trees.Add(new(id,Wire.Id("portable-root/1",root),root,snapshot,registration.Source.Subfolder));
            }
        }
        return [new("repository-code",Metadata(catalog),trees)];
    }
    internal static void Validate(List<PortableRepositoryCatalog>? catalogs,List<PortableCodeRoot> roots,List<PortableCodeSpace>? spaces=null)
    {
        if(catalogs is null)return;
        Wire.Require(catalogs.Count==1&&catalogs[0].RelativeState=="repository-code"&&catalogs[0].MetadataSha256.Length==64
            &&catalogs[0].Trees.Count is >0 and <=512,"Contrato de catálogo portable inválido.");
        foreach(var tree in catalogs[0].Trees)
        {
            Wire.Require(roots.Any(r=>r.Id==tree.RootId&&r.Original==tree.Original&&r.Commit==tree.Snapshot.Commit&&r.GitSubfolder==(tree.Subfolder??""))
                &&tree.Snapshot.ManifestSha256==Wire.Hash(Wire.Encode(tree.Snapshot.Files))
                &&(tree.Subfolder is null||Paths.SafeRelative(tree.Subfolder)),"El árbol no coincide con su commit/manifiesto.");
        }
        if(spaces is not null)Wire.Require(catalogs[0].Trees.All(t=>spaces.SelectMany(s=>s.Snapshots).Any(s=>s.RootId==t.RootId&&(t.Snapshot.ProfileId is null||s.Profile.Fingerprint==t.Snapshot.ProfileId))),"Falta el análisis compatible de un snapshot de repositorio.");
        Wire.Require(catalogs[0].Trees.Select(t=>(t.SourceId,t.Snapshot.Id)).Distinct().Count()==catalogs[0].Trees.Count,"Snapshot de repositorio duplicado.");
    }
    internal static List<string> Excluded(string state,PortableCodeInventory code,IReadOnlyList<LocalWorkspaceBackupFile> files)
    {
        var excluded=new List<string>();
        foreach(var tree in (code.Repositories??[]).SelectMany(c=>c.Trees))
        {
            if(!Paths.Within(tree.Original,state))continue;
            var prefix=Paths.Relative(state,tree.Original)+"/";
            excluded.AddRange(files.Where(f=>f.RelativePath.StartsWith(prefix,StringComparison.Ordinal)).Select(f=>f.RelativePath));
        }
        Wire.Require(!files.Any(f=>f.RelativePath.StartsWith("repository-code/trees/",StringComparison.Ordinal)&&!excluded.Contains(f.RelativePath,StringComparer.Ordinal)),
            "Hay materializaciones no publicadas o huérfanas; no se copian silenciosamente.");
        return excluded;
    }
    internal static void Install(string state,PortableCodeInventory code,List<PortableCodeBinding> roots)
    {
        foreach(var catalog in code.Repositories??[])
        {
            var dir=Path.Combine(state,catalog.RelativeState);Wire.Require(WorkspaceStore.OpenReadOnly(dir).Read(Metadata)==catalog.MetadataSha256,"Cambió el catálogo o su historial.");
            File.WriteAllText(Path.Combine(dir,BindingFile),Wire.Encode(new PortableRepositoryMount(Format,catalog,roots)),new UTF8Encoding(false));
        }
    }
    internal static bool IsMounted(string directory)=>File.Exists(Path.Combine(directory,BindingFile));
    internal static string? Resolve(string directory,string id,RepositorySnapshot snapshot)
    {
        var file=Path.Combine(directory,BindingFile);if(!File.Exists(file))return null;
        Paths.NoLinks(directory);Wire.Require((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"El montaje no puede ser un enlace.");
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);Wire.Require(stream.Length is >0 and <=1048576,"Montaje fuera de presupuesto.");
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true));var mount=Wire.Decode<PortableRepositoryMount>(reader.ReadToEnd());
        Wire.Require(mount.Format==Format,"Contrato de montaje desconocido.");Validate([mount.Catalog],mount.Roots.Select(r=>r.Root).ToList());
        var tree=mount.Catalog.Trees.SingleOrDefault(t=>t.SourceId==id&&t.Snapshot.Id==snapshot.Id);
        Wire.Require(tree is not null&&Wire.Encode(tree.Snapshot)==Wire.Encode(snapshot),"El snapshot no tiene una dependencia externa verificada; no se materializa.");
        var root=mount.Roots.Single(r=>r.Root.Id==tree.RootId);PortableCodeRecovery.VerifyBinding(root,default);
        Wire.Require(SameFiles(root.Root.Files,snapshot.Files),"La copia externa no corresponde al manifiesto del repositorio.");return root.Destination;
    }
    internal static bool SameFiles(List<PortableRootFile> files,List<RepositoryFileStamp> expected)=>files.Count==expected.Count
        &&files.All(f=>expected.Any(e=>e.Path==f.Path&&e.Bytes==f.Bytes&&e.Sha256==f.Sha256));
}
