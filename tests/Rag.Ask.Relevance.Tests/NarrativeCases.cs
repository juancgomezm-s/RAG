using System.Text.Json;
using Rag.Core;

internal static class NarrativeCases
{
    internal static async Task Run(string root)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        var claims=new List<DocumentAnswerClaim>{new("Aurora es una bebida de ensayo.","one","Aurora es una bebida de ensayo."),new("Aurora contiene cacao.","two","Aurora contiene cacao."),new("Aurora incluye avena.","two","Aurora incluye avena.")};
        var original=Wire.Encode(claims);var draft="{\"parts\":[{\"fact\":1,\"text\":\"Aurora es una bebida de ensayo\"},{\"fact\":2,\"text\":\"con cacao\"},{\"fact\":3,\"text\":\"y avena.\"}]}";
        const string approved="{\"accepted\":[1,2,3],\"coherent\":true}";
        async Task<(string?,int)> Try(string d,string j,int budget=8192){var calls=0;var value=await DocumentNarrative.TryCreateAsync((i,x,f,c)=>{calls++;return Task.FromResult(calls==1?d:j);},"¿Qué es Aurora?",claims,budget,default);return(value,calls);}
        var good=await Try(draft,approved);Check("model-parts-compose-natural-two-source-answer",good.Item1=="Aurora es una bebida de ensayo con cacao y avena."&&good.Item2==2);
        Check("atomic-text-quotes-citations-remain-unchanged",Wire.Encode(claims)==original);
        foreach(var bad in new[]{"{}","{\"parts\":null}",draft.Replace("\"fact\":2","\"fact\":1"),draft.Replace("\"fact\":2","\"fact\":4"),draft.Replace("\"fact\":2","\"fact\":\"2\""),draft.Replace("con cacao","con 900 mg de cacao"),draft.Replace("con cacao","con <b>cacao</b>"),draft.Replace("con cacao","con https://example.invalid"),draft.Replace("con cacao","con\\ncacao")})
        {var r=await Try(bad,approved);Check("invalid-or-new-number-draft-falls-back-"+checks.Count,r.Item1 is null&&r.Item2==1);}
        foreach(var bad in new[]{"{}","{\"accepted\":[1,2],\"coherent\":true}","{\"accepted\":[1,2,2],\"coherent\":true}","{\"accepted\":[1,2,4],\"coherent\":true}","{\"accepted\":[1,2,\"3\"],\"coherent\":true}",approved.Replace("true","false"),approved.Replace("}",",\"extra\":true}")})
        {var r=await Try(draft,bad);Check("missing-equivocation-or-malformed-review-falls-back-"+checks.Count,r.Item1 is null&&r.Item2==2);}
        var neighbor=await Try(draft.Replace("con cacao","Nubelia cura enfermedades"),"{\"accepted\":[1,3],\"coherent\":false}");Check("unsupported-neighbor-or-health-part-never-delivered",neighbor.Item1 is null);
        var run=await Try(draft.Replace("con cacao","está hecha con cacao").Replace("y avena.","lleva avena."),approved);Check("parts-without-comma-or-link-fall-back-even-if-approved",run.Item1 is null&&run.Item2==1);
        var linked=await Try(draft.Replace("con cacao","a base de cacao"),approved);Check("a-preposition-links-the-parts",linked.Item1 is not null);
        var commas=await Try(draft.Replace("ensayo\"","ensayo.\"").Replace("con cacao","Contiene cacao,").Replace("y avena.","además de avena."),approved);Check("parts-with-punctuation-are-kept",commas.Item1 is not null);
        var omission=await Try(draft.Replace("y avena.","sin avena."),"{\"accepted\":[1,2],\"coherent\":false}");Check("changed-negation-is-rejected",omission.Item1 is null);
        var budget=await Try(draft,approved,1);Check("budget-does-not-trigger-more-retrieval-or-chat",budget.Item1 is null&&budget.Item2==0);
        var limited=await DocumentNarrative.TryCreateAsync((a,b,c,d)=>throw new DocumentInferenceException("GenerationRejected","fixture","truncated"),"¿Qué es Aurora?",claims,8192,default);Check("truncated-optional-realization-preserves-fallback",limited is null);
        var identity=false;try{await DocumentNarrative.TryCreateAsync((a,b,c,d)=>throw new DocumentInferenceException("ModelIdentityRejected","fixture","identity"),"¿Qué es Aurora?",claims,8192,default);}catch(DocumentInferenceException){identity=true;}Check("identity-guard-not-swallowed",identity);
        var filter=typeof(DocumentGeneration).GetMethod("FilterSupported",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        var longQuote="Aurora contiene zinc. "+new string('x',350);
        var shortClaims=new List<DocumentAnswerClaim>{new("Aurora contiene zinc.","source",longQuote)};
        var selection=new DocumentGeneration.Selection("partial",["source"],shortClaims);
        DocumentGeneration.Selection Filter(string verdict,bool whole)=>(DocumentGeneration.Selection)filter.Invoke(null,[selection,shortClaims,verdict,whole,false,null,false])!;
        Check("short-extracted-word-still-rejected",Filter("{\"supported\":[{\"id\":1,\"evidence\":\"zinc\"}],\"coverage\":\"complete\"}",false).Claims?.Count==0);
        // The invented excerpt is never kept: only the real text with those words, for the next review to judge.
        Check("invented-ellipsis-gives-way-to-the-real-text",Filter("{\"supported\":[{\"id\":1,\"evidence\":\"Aurora ... zinc\"}],\"coverage\":\"complete\"}",false).Claims is [{Quote:"Aurora contiene zinc"}]);
        shortClaims[0]=shortClaims[0] with {Text="Aurora cura la gripe."};
        Check("invented-excerpt-without-the-words-is-rejected",Filter("{\"supported\":[{\"id\":1,\"evidence\":\"Aurora ... gripe\"}],\"coverage\":\"complete\"}",false).Claims?.Count==0);
        shortClaims[0]=shortClaims[0] with {Text="Aurora contiene zinc."};
        Check("whole-source-review-preserves-exact-original",Filter("{\"supported\":[1],\"coverage\":\"complete\"}",true).Claims?[0].Quote==longQuote);
        Check("unbound-opaque-id-not-renamed-to-retrieved-entity",DocumentQuerySupport.HasUnboundOpaqueIdentifier("¿Qué es ZZXQVP?",["Aurora es un recubrimiento."]));
        Check("known-opaque-id-has-literal-source-anchor",!DocumentQuerySupport.HasUnboundOpaqueIdentifier("¿Qué es ZZXQVP?",["ZZXQVP es una etiqueta de ensayo."]));
        Check("identifier-prefix-is-not-an-anchor",DocumentQuerySupport.HasUnboundOpaqueIdentifier("¿Qué es ABC123?",["ABC1234 es otra etiqueta."]));
        Check("ordinary-translation-route-preserved",!DocumentQuerySupport.HasUnboundOpaqueIdentifier("¿Qué es el agua?",["Water is a substance."]));
        Check("ordinary-uppercase-concept-not-treated-as-opaque",!DocumentQuerySupport.HasUnboundOpaqueIdentifier("¿Qué es AGUA?",["Water is a substance."]));
        using var cancel=new CancellationTokenSource();cancel.Cancel();var canceled=false;try{await DocumentNarrative.TryCreateAsync((a,b,c,d)=>Task.FromResult(draft),"¿Qué es Aurora?",claims,8192,cancel.Token);}catch(OperationCanceledException){canceled=true;}Check("cancellation-not-converted-to-success",canceled);
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,semanticReviewIsModelJudgment=true}));Console.WriteLine($"PASS {checks.Count} narrative controls");
    }
}
