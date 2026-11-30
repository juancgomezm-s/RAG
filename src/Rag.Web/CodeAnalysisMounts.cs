using Rag.Core;
namespace Rag.Web;
internal sealed record CodeAnalysisMount(string SourceId,string Directory);
internal sealed record CodeAnalysisMountConfiguration(string Version,List<CodeAnalysisMount> Mounts);
internal static class CodeAnalysisMounts
{
    public static IReadOnlyDictionary<string,string>? Load(string? file)
    {
        if(file is null)return null;
        file=Paths.Full(file);Paths.NoLinks(file);
        Wire.Require(new FileInfo(file).Length is >0 and <=16384,"Configuración de montajes fuera de presupuesto.");
        var config=Wire.Decode<CodeAnalysisMountConfiguration>(File.ReadAllText(file));
        Wire.Require(config.Version=="code-analysis-mounts/1"&&config.Mounts is {Count:>0 and <=8}
            &&config.Mounts.All(m=>m.SourceId is not null&&m.Directory is not null)
            &&config.Mounts.Select(m=>m.SourceId).Distinct(StringComparer.Ordinal).Count()==config.Mounts.Count,"Configuración de montajes inválida o duplicada.");
        return config.Mounts.ToDictionary(m=>m.SourceId,m=>m.Directory,StringComparer.Ordinal);
    }
}
