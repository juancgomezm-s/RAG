using System.Reflection;
using Rag.Core;
using Rag.Web;

if(args[0]=="pdf-binding"){await PdfBindingCases.Run(args[1]);return;}

if(args[0] is "native-pdf" or "native-pdf-host" or "native-pdf-inspect"){await PdfNativeScenario.Run(args);return;}
if(args[0]=="pdf-context"){await PdfContextCases.Run(args[1]);return;}
if(args[0]=="pdf-context-host"){await PdfContextCases.Host(args[1],int.Parse(args[2]));return;}
if(args[0]=="definition-budget-host"){await DefinitionBudgetCases.Host(args[1],int.Parse(args[2]));return;}
if(args[0]=="definition-budget"){await DefinitionBudgetCases.Run(args[1]);return;}
if(args[0]=="native-narrative-host"){await NarrativeNativeScenario.Run(args);return;}
if(args[0]=="narrative"){await NarrativeCases.Run(args[1]);return;}
if(args[0]=="native-definitions"){await NativeDefinitionCases.Run(args);return;}
if(args[0]=="entity-baseline"){await EntityScenario.Baseline(args);return;}
if(args[0] is "entity" or "entity-indexed" or "entity-host"){await EntityScenario.Run(args);return;}

if(args[0]=="host"){await SyntheticHost.Run(Path.GetFullPath(args[1]),int.Parse(args[2]));return;}
var root=Path.GetFullPath(args[0]);
if(Directory.Exists(root))throw new Exception("Use a new synthetic evidence directory");
Directory.CreateDirectory(root);
var rows=new List<object>();var failures=0;
void Check(string name,bool pass){rows.Add(new{name,pass});if(!pass)failures++;Console.WriteLine($"{(pass?"PASS":"FAIL")} {name}");File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(rows));}
var state=Path.Combine(root,"state");
foreach(var id in new[]{"water","machines"}){
    var source=Path.Combine(root,id);Directory.CreateDirectory(source);
    File.WriteAllText(Path.Combine(source,"one.md"),id=="water"
        ?"# Agua\nEl ciclo hidrológico transporta agua. La evaporación transforma el agua líquida en vapor.\n"
        :"# Engranaje\nEl engranaje transmite movimiento entre ruedas. La lubricación reduce el desgaste.\n");
    if(id=="water")File.WriteAllText(Path.Combine(source,"conflict.md"),"# Contraste ficticio\nLa evaporación tiene dos descripciones contradictorias en este ensayo. No hay una conclusión conciliada.\n");
    await new Workspace(state).SyncDocumentLibraryAsync(id,source,new Constant());
}
var profile=Path.Combine(root,"embedding.json");File.WriteAllText(profile,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",Constant.VectorSpace.Model,Constant.VectorSpace.Revision,2,VerifyModel:false)));
LocalWorkbench Work(string id,bool offline=false){var w=new LocalWorkbench(state,null,profile,null,id,false,null,null,null);typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(w,new DocumentEmbeddingConfiguration(Constant.VectorSpace,1,()=>new Constant(offline),()=>new("synthetic",Constant.VectorSpace.Model,new string('a',64),"Synthetic")));return w;}
var water=Work("water");var machines=Work("machines");
var negative=await water.ProductSearchAsync("ZZXQVP receta de tarta marciana",default);
File.WriteAllText(Path.Combine(root,"unknown.json"),Wire.Encode(negative));
Check("outside-corpus-unverified-not-answer-or-page-card",negative.Status=="UnverifiedMatches"&&negative.Citations.Count>0&&negative.Citations.All(c=>c.QueryWordMatch==false)&&negative.SourcePage is null&&negative.Answer is null);
var history=new QuerySessionStore(state);var session=history.Create("synthetic-reader","Unverified fixture");history.BeginTurn(session.Id,"synthetic-reader",false,new("request-qualification-0001","ZZXQVP receta de tarta marciana",null));history.FinishTurn(session.Id,"request-qualification-0001","Completed",negative,null);
Check("qualification-persists-across-session-reload",new QuerySessionStore(state).Get(session.Id,"synthetic-reader",false)!.Turns[0].Citations.All(c=>c.QueryWordMatch==false));
Check("legacy-citation-without-qualification-still-readable",Wire.Decode<QueryTurnCitation>("{\"resultId\":\"r\",\"id\":\"e\",\"unitPath\":\"own.md\",\"page\":null,\"text\":\"Synthetic\"}").QueryWordMatch is null);
foreach(var q in new[]{"Agua","¿Qué es el ciclo hidrológico?","evaporación","¿Qué es la evaporación?"}){
    var r=await water.ProductSearchAsync(q,default);Check("positive-"+q,r.Citations.Any(c=>c.Text.Contains(q=="Agua"?"agua":q.Contains("hidrológico")?"hidrológico":"evaporación",StringComparison.OrdinalIgnoreCase))&&r.Answer is null);
}
var partial=await water.ProductSearchAsync("evaporación ZZXQVP",default);Check("partial-words-retained-and-qualified",partial.Citations.Count>0&&partial.Status=="PartialMatches"&&partial.Answer is null);
var other=await machines.ProductSearchAsync("Engranaje",default);Check("second-library-own-positive",other.Citations.Count>0&&other.Citations.All(c=>!c.Text.Contains("hidrológico")));
var wrong=await machines.ProductSearchAsync("ZZXQVP receta de tarta marciana",default);Check("second-library-same-negative",wrong.Status=="UnverifiedMatches"&&wrong.Citations.All(c=>c.QueryWordMatch==false)&&wrong.Answer is null);
var conflict=await water.ProductSearchAsync("evaporación",default);Check("conflicting-passages-not-promoted-to-answer",conflict.Answer is null&&conflict.Citations.Any(c=>c.Text.Contains("contradictorias"))&&conflict.Citations.Any(c=>c.Text.Contains("líquida")));
var raw=await water.SearchWithSourcePagesAsync(new("ZZXQVP receta de tarta marciana","hybrid",null),default);Check("advanced-retrieval-contract-unchanged",raw.Citations.Count>0);
var off=await Work("water",true).ProductSearchAsync("ZZXQVP receta de tarta marciana",default);Check("outage-not-mislabeled-as-no-evidence",off.Reason=="InferenceUnavailable"&&off.Citations.Count==0&&off.Message.Contains("No se pudo redactar"));
var goodOff=await Work("water",true).ProductSearchAsync("evaporación",default);Check("outage-keeps-real-lexical-evidence",goodOff.Reason=="InferenceUnavailable"&&goodOff.Citations.Count>0);
var generationDown=Work("water");typeof(LocalWorkbench).GetField("_generator",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(generationDown,
    new DocumentGenerationConfiguration(_=>throw new InvalidOperationException("Synthetic generator unavailable"),()=>new("synthetic","unavailable",new string('b',64),"Synthetic")));
var noGenerator=await generationDown.ProductSearchAsync("ZZXQVP receta de tarta marciana",default);
Check("generator-outage-with-working-retriever-explicit-and-no-empty-card",noGenerator.Reason=="InferenceUnavailable"&&noGenerator.Citations.Count==0&&noGenerator.SourcePage is null&&noGenerator.Message.Contains("No se pudo redactar"));
var core=new Workspace(state);core.SetDocumentLibraryAccess("water","one.md",false);core.SetDocumentLibraryAccess("water","conflict.md",false);
var denied=await water.ProductSearchAsync("evaporación",default);Check("revoked-sources-not-recovered",denied.Citations.Count==0&&denied.SourcePage?.Citation is null);
Check("other-library-not-changed-by-revocation",(await machines.ProductSearchAsync("Engranaje",default)).Citations.Count>0);
PolicyCases.Run(Check);
DefinitionPresentationCases.Run(Check);
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=rows.Count-failures,total=rows.Count,failures,synthetic=true,noNetwork=true}));
if(failures>0)Environment.ExitCode=1;

sealed class Constant(bool fail=false):IDocumentEmbeddings{
    internal static readonly DocumentVectorSpace VectorSpace=new("synthetic-ask-relevance","fixture-1",2);
    public DocumentVectorSpace Space=>VectorSpace;
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text,CancellationToken ct)=>Task.FromResult(text.Select(_=>new double[]{1,0}).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text,CancellationToken ct)=>fail?throw new InvalidOperationException("Synthetic provider unavailable"):Task.FromResult(text.Select(_=>new double[]{1,0}).ToList());
    public void Dispose(){}
}
