using System.Text.Json.Nodes;
using Rag.Core;
static class RelationIntentTests
{
    // End-to-end Workspace routes with frozen source/capture evidence. No mirror
    // of RelationQuestionIntent, no generated oracle, no held-out claim.
    internal static void Run(string root,string meaning,string observed,string packet)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();var outputs=new List<object>();
        void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        var cases=JsonNode.Parse(File.ReadAllText(Path.Combine(meaning,"cases.json")))!.AsArray();
        var launch=JsonNode.Parse(File.ReadAllText(Path.Combine(observed,"launch.json")))!;var observedState=launch["analysis"]!.GetValue<string>();
        var package=JsonNode.Parse(File.ReadAllText(Path.Combine(observed,"conditioned-hypothesis.json")))!["packageId"]!.GetValue<string>();
        var ow=new Workspace(observedState);var observedBefore=File.ReadAllBytes(Path.Combine(observedState,"workspace.json"));
        var op=ow.HypothesisPackages().Single(p=>p.Result.Id==package).Result;var frozenObserved=Wire.Hash(Wire.Encode(op));
        var observedQueries=new[]{
            ("How is the Order Total calculated?",true),
            ("What comprises the Order Total?",true),
            ("¿Cómo se calcula Order Total y qué campo se acumula?",true),
            ("How is tax calculated on the Order Total?",false),
            ("How is tax on the Order Total calculated?",false),
            ("How is shipping calculated from the Order Total?",false),
            ("How is a discount on the Order Total calculated?",false),
            ("How is the Order Total calculated with tax?",false),
            ("¿Cómo se calcula el impuesto sobre Order Total?",false),
            ("¿Cómo se calcula el descuento de Order Total?",false),
            ("How is the Customer Discount calculated?",false)};
        foreach(var(q,positive)in observedQueries){var a=ow.RetrieveObservedHypothesis(package,packet,q);outputs.Add(new{route="observed",question=q,expected=positive?"Partial":"Unknown",answer=a});
            Check("observed-"+q,positive?a.State=="Partial"&&a.Citations.Count==4:a.State=="Unknown"&&a.Citations.Count==0&&a.Candidates.Count==0);}
        Check("observed-same-frozen-package-and-state-after-questions",Wire.Hash(Wire.Encode(ow.HypothesisPackages().Single(p=>p.Result.Id==package).Result))==frozenObserved&&observedBefore.SequenceEqual(File.ReadAllBytes(Path.Combine(observedState,"workspace.json"))));
        foreach(var name in new[]{"positive","tax-es","tax-en","conflict","none"}){
            var row=cases.Single(c=>c!["name"]!.GetValue<string>()==name)!;var state=row["state"]!.GetValue<string>();var w=new Workspace(state);var d=row["dossier"]!.GetValue<string>();var p=row["package"]?.GetValue<string>();var before=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
            var queries=name switch{
                "positive"=>new[]{("¿De dónde se obtiene el importe de la compra?","Partial"),("¿Cómo se calcula el importe de la compra?","Partial"),("¿Qué se acumula en el importe de la compra?","Partial"),("¿Cómo se calcula el impuesto sobre el importe de la compra?","Unknown"),("¿Cómo se calcula el descuento sobre el importe de la compra?","Unknown"),("¿Cómo se calcula el coste de envío para el importe de la compra?","Unknown"),("¿De dónde se obtiene el impuesto del importe de la compra?","Unknown"),("How is shipping calculated from the importe de la compra?","Unknown"),("¿Cómo se calcula el importe de la compra y el impuesto?","Unknown"),("¿Cómo se calcula el importe de la compra con descuento?","Unknown")},
                "tax-es"=>new[]{("¿Cómo se calcula el importe del impuesto?","Partial"),("¿Cómo se calcula el envío sobre el importe del impuesto?","Unknown")},
                "tax-en"=>new[]{("How is the Tax Total calculated?","Partial"),("How is shipping calculated on the Tax Total?","Unknown")},
                "conflict"=>new[]{("¿De dónde se obtiene el importe de la compra?","Conflict")},
                _=>new[]{("¿De dónde se obtiene el importe de la compra?","Unknown")}};
            foreach(var(q,expected)in queries){var a=w.SourceMeaning(d,p,q).Answer!;outputs.Add(new{route=name,question=q,expected,answer=a});
                Check(name+"-"+q,a.State==expected&&(expected!="Unknown"||a.Citations.Count==0&&a.Candidates.Count==0)&&(expected!="Partial"||a.Citations.Any(c=>c.Text!.Contains("LABEL"))));}
            Check(name+"-query-is-readonly",before.SequenceEqual(File.ReadAllBytes(Path.Combine(state,"workspace.json"))));
        }
        File.WriteAllText(Path.Combine(root,"outputs.json"),Wire.Encode(outputs));File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,heldOut=false,modelCalls=0,oracleInput=false,acceptedF2=false}));
    }
}
