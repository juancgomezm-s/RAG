using System.Text.RegularExpressions;
using Rag.Core;
namespace Rag.Web;

internal sealed record PassagePreview(string Text, bool PrefixOmitted, bool SuffixOmitted);
internal static class PassagePreviews
{
    // A literal display excerpt only: never replace the stored source, citation or model evidence.
    internal static PassagePreview? Create(string text, string question, string document)
    {
        if (Path.GetExtension(document).ToLowerInvariant() is not (".md" or ".markdown" or ".pdf")) return null;
        var start=0;var end=text.Length;
        if(!text.Contains("```",StringComparison.Ordinal) && DocumentQuerySupport.SingleContentTerm(question) is {} term)
        {
            var match=Regex.Match(text,@"\b"+Regex.Escape(term)+@"\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(match.Success)
            {
                // Explicit Markdown headings and blank paragraphs are display boundaries, not inferred product identities.
                var headings=Regex.Matches(text,@"(?m)^#{1,6}[ \t]+[^\r\n]+\r?$").Cast<Match>().ToList();
                var heading=headings.LastOrDefault(h=>h.Index<=match.Index);
                if(heading is not null){start=heading.Index;end=headings.FirstOrDefault(h=>h.Index>match.Index)?.Index??end;}
                else
                {
                    var breaks=Regex.Matches(text,@"\r?\n[ \t]*\r?\n").Cast<Match>().ToList();
                    var paragraph=breaks.LastOrDefault(b=>b.Index+b.Length<=match.Index);
                    start=paragraph is null?0:paragraph.Index+paragraph.Length;
                    var next=breaks.FirstOrDefault(b=>b.Index>match.Index);if(next is not null)end=next.Index;
                    if(match.Index-start>600){var line=text.LastIndexOf('\n',match.Index);start=line<0?start:line+1;}
                    var label=Regex.Match(text,@"(?m)^[ \t]*"+Regex.Escape(term)+@"[®™]*[ \t]*\r?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                    if(label.Success && label.Index<=match.Index && match.Index<label.Index+label.Length)
                    {
                        start=label.Index;
                        var nextLabel=Regex.Match(text[(start+label.Length)..],@"(?m)^[^\r\n]{1,100}[®™][ \t]*\r?$");
                        if(nextLabel.Success)end=Math.Min(end,start+label.Length+nextLabel.Index);
                    }
                }
            }
        }
        if(end-start>1200){end=start+1200;var last=text.LastIndexOfAny([' ','\n','\r'],end-1,end-start);if(last>start)end=last;}
        if(end>start && end<text.Length && char.IsHighSurrogate(text[end-1]) && char.IsLowSurrogate(text[end]))end--;
        var excerpt=text[start..end].Trim();
        return new(excerpt,start>0,end<text.Length);
    }
}
