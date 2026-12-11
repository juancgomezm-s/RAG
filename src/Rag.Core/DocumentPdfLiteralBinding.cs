using System.Text;
namespace Rag.Core;

// A small controlled-language projection, not a general NLP entailment engine. It never
// publishes a fact: the ordinary source and question-aware semantic reviews remain required.
internal static class DocumentPdfLiteralBinding
{
    internal const string Version="pdf-literal-carrier/1";
    internal sealed record Span(int Utf8Start,int Utf8Length);
    internal sealed record Binding(string EvidenceId,string SnapshotId,string SourceSha256,int Page,
        string Subject,string Property,string Value,Span Clause,Span SubjectSpan,Span PredicateSpan,Span ValueSpan,List<Span> AliasClauses);
    internal sealed record Result(bool Applicable,bool Bound,string State,string? Quote,Binding? Evidence);
    sealed record Fact(List<string> Subjects,string Property,string Value,bool Positive,bool Exclusive,int Start,int Length,
        List<(int Start,int Length)> Names,(int Start,int Length) Predicate,(int Start,int Length) Object);
    sealed record Alias(string Left,string Right,int Start,int Length);
    static readonly StringComparison Comparison=StringComparison.OrdinalIgnoreCase;
    static string Canonical(string s)=>string.Join(' ',s.Normalize(NormalizationForm.FormC).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    static bool Equal(string a,string b)=>string.Equals(Canonical(a),Canonical(b),Comparison);
    static bool Name(string s)=>s.Length is >=1 and <=100 && s.Any(char.IsLetter)
        && s.All(c=>char.IsLetterOrDigit(c)||c is ' ' or '-' or '®' or '™')
        && !s.Split(' ').Any(w=>new[]{"si","cuando","excepto","salvo","según","o","no","solo","sólo"}.Contains(w,StringComparer.OrdinalIgnoreCase));
    static string TrimSentence(string s)=>s.Trim().TrimEnd('.').TrimEnd();
    static Fact? Parse(string text,int offset)
    {
        var clean=TrimSentence(text);var baseOffset=offset+text.IndexOf(clean,StringComparison.Ordinal);
        var exclusive=false;
        foreach(var prefix in new[]{"Sólo ","Solo "})if(clean.StartsWith(prefix,Comparison)){exclusive=true;baseOffset+=prefix.Length;clean=clean[prefix.Length..];break;}
        var verb="";var at=-1;var plural=false;var positive=true;var property="contains";
        foreach(var op in new[]{(" no contiene ",false,false,"contains"),(" contiene ",false,true,"contains"),(" contienen ",true,true,"contains"),
            (" comparten el ingrediente ",true,true,"contains"),(" se presenta en ",false,true,"form"),(" se presentan en ",true,true,"form")})
        {var found=clean.IndexOf(op.Item1,Comparison);if(found>=0){verb=op.Item1;at=found;plural=op.Item2;positive=op.Item3;property=op.Item4;break;}}
        if(at<0)return null;
        var left=clean[..at];var value=clean[(at+verb.Length)..];
        if(value.Length is <1 or >160 || value.Any(c=>c is '.' or ';' or ':' or '?' or '!' or '\n')
            || value.Contains(" mientras ",Comparison)||value.Contains(" pero ",Comparison)||value.Contains(" si ",Comparison))return null;
        var names=plural?left.Split(" y ",StringSplitOptions.None).ToList():[left];
        if(names.Count is <1 or >2||plural&&names.Count!=2||names.Any(n=>!Name(n))||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Count)return null;
        var positions=new List<(int Start,int Length)>();var search=0;
        foreach(var n in names){var p=left.IndexOf(n,search,StringComparison.Ordinal);positions.Add((baseOffset+p,n.Length));search=p+n.Length;}
        return new(names,property,value,positive,exclusive,offset,text.Length,positions,(baseOffset+at+1,verb.Length-2),(baseOffset+at+verb.Length,value.Length));
    }
    internal static string Stamp(DocumentContextCitation c)=>Wire.Id(Version,c.Corpus.ResultId,c.Corpus.SnapshotId,c.Corpus.ProfileId,c.Corpus.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture),
        c.Fragment.ResourceId,c.Fragment.Segment.Id,c.Fragment.Segment.Sha256,c.Evidence.Id,c.Evidence.SnapshotId,c.Evidence.ProfileId,c.Evidence.SourceSha256,Wire.Encode(c.SourcePdfPage),Wire.Encode(c.Fragment.Segment.PdfStructure));
    internal static Result Resolve(DocumentAnswerClaim claim,DocumentContextCitation citation)
    {
        var requested=Parse(claim.Text,0);
        if(requested is {Property:not "contains"})return new(false,false,"NotApplicable",null,null);
        if(requested is null)
        {
            // Do not split a compound generated assertion into a fact the source never stated.
            var looksLike=claim.Text.Contains(" contiene ",Comparison)||claim.Text.Contains(" contienen ",Comparison);
            return new(looksLike&&citation.Evidence.Location.PdfPage.HasValue,false,"UnsupportedClaim",null,null);
        }
        if(citation.Evidence.Location.PdfPage is not {} page)return new(false,false,"NotPdf",null,null);
        if(citation.SourcePdfPage is not {} original)return new(true,false,"UnknownStructure",null,null);
        if(citation.PdfSourceStamp!=Stamp(citation))return new(true,false,"StaleSource",null,null);
        var segment=citation.Fragment.Segment;var source=segment.Text;var bytes=Encoding.UTF8.GetBytes(source);
        if(segment.PdfStructure is not {} structure||structure.PageTextUtf8Start!=0||original.Blocks.Count==0
            ||original.Blocks[^1].TextUtf8Start+original.Blocks[^1].TextUtf8Length!=bytes.Length
            ||structure.Blocks.Count!=original.Blocks.Count||original.Page!=page||Wire.Hash(source)!=segment.Sha256
            ||!structure.Blocks.Zip(original.Blocks).All(x=>x.First.Order==x.Second.Order&&x.First.Kind==x.Second.Kind
                &&x.First.TextUtf8Start==x.Second.TextUtf8Start&&x.First.TextUtf8Length==x.Second.TextUtf8Length))
            return new(true,false,"IncompletePage",null,null);
        var facts=new List<Fact>();var aliases=new List<Alias>();var labels=new List<string>();
        // Only complete native blocks are considered; a wrapped/unknown clause is not completed.
        foreach(var block in structure.Blocks)
        {
            if(block.TextUtf8Start<0||block.TextUtf8Length<=0||block.TextUtf8Start+block.TextUtf8Length>bytes.Length)return Unknown("InvalidSpan");
            var text=Encoding.UTF8.GetString(bytes,block.TextUtf8Start,block.TextUtf8Length);
            var charBase=Encoding.UTF8.GetString(bytes,0,block.TextUtf8Start).Length;
            var part=0;
            for(var n=0;n<=text.Length;n++)
            {
                if(n<text.Length&&text[n]!=';'&&!(text[n]=='.'&&(n+1==text.Length||text[n+1]==' ')))continue;
                var end=n<text.Length&&text[n]=='.'?n+1:n;var raw=text[part..end];var trimmed=raw.Trim();
                if(trimmed.Length>0)
                {
                    var start=charBase+part+raw.IndexOf(trimmed,StringComparison.Ordinal);var fact=Parse(trimmed,start);
                    if(fact is not null)facts.Add(fact);
                    else
                    {
                        var alias=false;
                        foreach(var marker in new[]{" es el nombre abreviado de "," también se comercializa con el nombre "})
                        {
                            var value=TrimSentence(trimmed);var at=value.IndexOf(marker,Comparison);
                            if(at>0&&Name(value[..at])&&Name(value[(at+marker.Length)..])){aliases.Add(new(value[..at],value[(at+marker.Length)..],start,trimmed.Length));alias=true;break;}
                        }
                        if(!alias)
                        {
                            // A label is allowed only if another explicit clause names it; no property is inherited from it.
                            if(Name(trimmed))labels.Add(trimmed);
                            else return Unknown("OpenClause");
                        }
                    }
                }
                part=n+1;
            }
        }
        var known=facts.SelectMany(f=>f.Subjects).Concat(aliases.SelectMany(a=>new[]{a.Left,a.Right})).ToList();
        if(labels.Any(l=>!known.Any(k=>Equal(k,l))))return Unknown("UnknownLabel");
        var target=requested.Subjects.Count==1?requested.Subjects[0]:null;if(target is null||requested.Exclusive)return Unknown("UnsupportedClaimScope");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Canonical(target)};var usedAliases=new List<Alias>();
        foreach(var a in aliases){if(Equal(a.Left,target)||Equal(a.Right,target)){names.Add(Canonical(a.Left));names.Add(Canonical(a.Right));usedAliases.Add(a);}}
        var matches=facts.Where(f=>f.Property==requested.Property&&Equal(f.Value,requested.Value)&&f.Positive==requested.Positive&&f.Subjects.Any(n=>names.Contains(Canonical(n)))).ToList();
        if(matches.Count!=1)return Unknown(matches.Count==0?"NoCarrier":"AmbiguousCarrier");
        var match=matches[0];
        if(facts.Any(f=>f.Property==match.Property&&Equal(f.Value,match.Value)
            &&(f.Exclusive&&!f.Subjects.Any(n=>names.Contains(Canonical(n)))
                ||f.Positive!=match.Positive&&f.Subjects.Any(n=>names.Contains(Canonical(n))))))return Unknown("ConflictingScope");
        var chosen=match.Subjects.FindIndex(n=>names.Contains(Canonical(n)));var nativeName=match.Names[chosen];
        var aliasNeeded=!Equal(match.Subjects[chosen],target);var relevantAliases=aliasNeeded?usedAliases.Where(a=>Equal(a.Left,match.Subjects[chosen])||Equal(a.Right,match.Subjects[chosen])).ToList():[];
        if(aliasNeeded&&relevantAliases.Count!=1)return Unknown("UnknownAlias");
        var begin=relevantAliases.Select(a=>a.Start).Append(match.Start).Min();var endQuote=relevantAliases.Select(a=>a.Start+a.Length).Append(match.Start+match.Length).Max();
        var quote=source[begin..endQuote];
        // Require the selected quote to have been sent as part of this source passage (whitespace aside).
        if(!Canonical(claim.Quote).Contains(Canonical(quote),StringComparison.Ordinal))return Unknown("OutsidePreparedPassage");
        Span Position(int start,int length)=>new(Encoding.UTF8.GetByteCount(source[..start]),Encoding.UTF8.GetByteCount(source.Substring(start,length)));
        var binding=new Binding(citation.Evidence.Id,citation.Evidence.SnapshotId,citation.Evidence.SourceSha256,page,target,"contains",requested.Value,
            Position(match.Start,match.Length),Position(nativeName.Start,nativeName.Length),Position(match.Predicate.Start,match.Predicate.Length),Position(match.Object.Start,match.Object.Length),
            relevantAliases.Select(a=>Position(a.Start,a.Length)).ToList());
        return new(true,true,"Bound",quote,binding);
        Result Unknown(string state)=>new(true,false,state,null,null);
    }
}
