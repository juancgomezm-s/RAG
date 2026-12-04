using Rag.Web;

static class PolicyCases
{
    internal static void Run(Action<string,bool> check)
    {
        CitationView Cite(string result,string id)=>new(result,id,"synthetic-source","own.md","snapshot",null,0,10,"Texto de prueba",null);
        SearchResult Sample(List<string> terms,List<string> matched)=>new("hybrid","Results","raw",null,[Cite("r1","e1")],
            RetrievalTrace:new("lexical-search"){Lexical=new("any",terms,1,false,[new("r1","e1",1,matched)])});
        var semantic=Sample(["coche"],[]) with{Answer="Un automóvil.",Status="Answered"};
        check("verified-semantic-answer-without-lexical-overlap-preserved",ReferenceEquals(semantic,LocalWorkbench.QualifyUnansweredPassages(semantic)));
        var absent=Sample(["tarta","de"],["de"]) with{Mode="lexical"};
        check("function-word-alone-not-an-anchor",LocalWorkbench.QualifyUnansweredPassages(absent).Citations.Count==0);
        var synonym=Sample(["coche"],[]);var unverified=LocalWorkbench.QualifyUnansweredPassages(synonym);
        check("semantic-only-candidate-not-silently-suppressed",unverified.Status=="UnverifiedMatches"&&unverified.Citations.Count==1&&unverified.Citations[0].QueryWordMatch==false&&unverified.Answer is null);
        foreach(var term in new[]{"Agua","evaporación","año","ano","30","XY"})
        {
            var positive=Sample([term],[term]);check("content-token-retained-"+term,ReferenceEquals(positive,LocalWorkbench.QualifyUnansweredPassages(positive)));
        }
        var shortName=Sample(["de"],["de"]);check("function-only-query-not-arbitrarily-hidden",ReferenceEquals(shortName,LocalWorkbench.QualifyUnansweredPassages(shortName)));
        var missing=absent with{RetrievalTrace=null};check("missing-trace-does-not-claim-absence",ReferenceEquals(missing,LocalWorkbench.QualifyUnansweredPassages(missing)));
        var capped=Sample(Enumerable.Range(0,16).Select(n=>"word"+n).ToList(),[]);check("capped-trace-does-not-claim-absence",ReferenceEquals(capped,LocalWorkbench.QualifyUnansweredPassages(capped)));
        var partial=Sample(["evaporación","no"],["evaporación"]);check("negation-not-discarded-as-padding",LocalWorkbench.QualifyUnansweredPassages(partial).Status=="PartialMatches");
        var mixed=Sample(["evaporación"],["evaporación"]);
        mixed=mixed with{Citations=[Cite("r1","e1"),Cite("r2","e1")],RetrievalTrace=new("lexical-search"){Lexical=new("any",["evaporación"],2,false,[new("r1","e1",1,["evaporación"]),new("r2","e1",2,[])])}};
        var selected=LocalWorkbench.QualifyUnansweredPassages(mixed);check("same-evidence-id-does-not-merge-result-scopes",selected.Citations.Count==2&&selected.Citations[0].QueryWordMatch==true&&selected.Citations[1].QueryWordMatch==false);
        var unenriched=mixed with{Citations=[Cite("r1","e1"),Cite("other","new")]};check("untraced-enrichment-preserved-conservatively",ReferenceEquals(unenriched,LocalWorkbench.QualifyUnansweredPassages(unenriched)));
        var flow=absent with{Citations=[Cite("r1","e1") with{Walkthrough=true}]};check("selected-walkthrough-not-reclassified",ReferenceEquals(flow,LocalWorkbench.QualifyUnansweredPassages(flow)));
    }
}
