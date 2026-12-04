using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Rag.Core;
namespace Rag.Web;
internal sealed partial class LocalWorkbench
{
    private static string WalkWords(string value)=>Regex.Replace(new string(value.Normalize(NormalizationForm.FormD).Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant(),@"[^\p{L}\p{N}._-]+"," ",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)).Trim();
    internal SearchResult SelectQuestionWalkthrough(string question,SearchResult result,CancellationToken token)
    {
        var visual=new List<(CitationView Citation,VisualWalkthroughManifest Manifest)>();var normal=new List<CitationView>();
        foreach(var c in result.Citations)
        {
            if(c.Page is not null||c.Csv is not null||c.Docx is not null||c.SourceSha256 is null){normal.Add(c);continue;}
            var source=ReadWalkthrough(c.ResultId,c.Id,token);if(source.Manifest is not {} manifest){normal.Add(c);continue;}visual.Add((c,manifest));
        }
        if(visual.Count==0)return result;
        // Rebuild a narrow projection: no generated answer, trace, URL or metadata from a discarded variant.
        SearchResult Project(string status,string message,List<CitationView> citations)=>new(result.Mode,status,message,null,citations);
        var q=" "+WalkWords(question)+" ";var terms=q.Split(' ',StringSplitOptions.RemoveEmptyEntries).Where(w=>w.Length>3&&w is not("como" or "para" or "puedo" or "pasos" or "version" or "muestra" or "quiero")).ToArray();
        bool Mentions(string label)=>q.Contains(" "+WalkWords(label)+" ",StringComparison.Ordinal);
        bool Relevant(VisualWalkthroughManifest m)=>terms.Any(t=>(" "+WalkWords(m.Application+" "+m.Goal+" "+m.Role+" "+string.Join(' ',m.Steps.Select(s=>s.Screen)))+" ").Contains(" "+t,StringComparison.Ordinal));
        var candidates=visual.Where(v=>Relevant(v.Manifest)).ToList();
        if(candidates.Count==0)return Project(normal.Count==0?"NoResults":"Results","No hay un recorrido pertinente verificable para esta pregunta.",normal);
        var role=Regex.Match(q,@"\brol\s+(?<value>[\p{L}\p{N}._-]+)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var version=Regex.Match(q,@"\bversion\s+(?<value>[\p{L}\p{N}._-]+)",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var flowQuestion=normal.Count==0||role.Success||version.Success||candidates.Any(v=>Mentions(v.Manifest.Application)
            ||WalkWords(v.Manifest.Goal).Split(' ',StringSplitOptions.RemoveEmptyEntries).Where(t=>t.Length>3).Take(2).Count(t=>q.Contains(" "+t,StringComparison.Ordinal))>=2);
        if(!flowQuestion)return Project("Results",result.Message,normal);
        if(role.Success)candidates=candidates.Where(v=>q.Contains(" rol "+WalkWords(v.Manifest.Role)+" ",StringComparison.Ordinal)).ToList();
        else {var roles=candidates.Where(v=>Mentions(v.Manifest.Role)).ToList();if(roles.Count>0)candidates=roles;}
        if(version.Success)candidates=candidates.Where(v=>WalkWords(v.Manifest.ApplicationVersion)==version.Groups["value"].Value).ToList();
        var apps=candidates.Where(v=>Mentions(v.Manifest.Application)).ToList();if(apps.Count>0)candidates=apps;
        if(candidates.Count==0)return Project("NoResults","No hay un recorrido verificable para el rol o versión pedidos.",[]);
        var groups=candidates.GroupBy(v=>(v.Citation.ResultId,v.Citation.UnitPath)).ToList();
        if(groups.Count!=1)return Project("Clarification","Hay más de un recorrido autorizado que coincide. Precisa la aplicación, versión o rol.",[]);
        return Project("Results","Recorrido documentado con sus citas.",groups[0].Select(v=>v.Citation with{Walkthrough=true}).ToList());
    }
}
