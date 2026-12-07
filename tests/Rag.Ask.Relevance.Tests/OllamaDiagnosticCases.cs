using System.Net;
using System.Reflection;
using Rag.Core;
using Rag.Web;

static class OllamaDiagnosticCases
{
    internal static async Task Run(LocalWorkbench work,Action<string,bool> check)
    {
        var field=typeof(LocalWorkbench).GetField("_generator",BindingFlags.NonPublic|BindingFlags.Instance)!;var original=field.GetValue(work);
        try
        {
            foreach(var (kind,word) in new[]{("unavailable","no responde"),("timeout","agotó"),("digest","huella"),("unauthorized","autorización"),("truncated","incompleta"),("model","incompleta"),("tools","incompleta"),("json","no válida")})
            {
                field.SetValue(work,new DocumentGenerationConfiguration(style=>new OllamaDocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('b',64),TimeoutSeconds:1,MaxOutputTokens:512,MaxPromptUtf8Bytes:8192),new Reply(kind),style),()=>new("synthetic","fixture:latest",new string('b',64),"Synthetic")));
                var result=await work.ProductSearchAsync("¿Qué es Luminara?",default);
                check("native-protocol-"+kind+"-guard-and-safe-diagnosis",result.Answer is null&&result.Reason=="InferenceUnavailable"&&result.Message.Contains(word)&&!result.Message.Contains("canary-secret")&&result.Citations.Count==1);
            }
        }
        finally{field.SetValue(work,original);}
    }
    sealed class Reply(string kind):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(kind=="unavailable")throw new HttpRequestException("canary-secret");
            if(kind=="timeout")throw new TaskCanceledException("canary-secret");
            var tags=request.RequestUri!.AbsolutePath.EndsWith("/api/tags",StringComparison.Ordinal);
            var value=tags?Wire.Encode(new{models=new[]{new{model="fixture:latest",digest=new string(kind=="digest"?'a':'b',64)}}})
                :kind=="json"?"{":Wire.Encode(new{model=kind=="model"?"other:latest":"fixture:latest",done=true,done_reason=kind=="truncated"?"length":"stop",message=new{role="assistant",content="canary-secret",tool_calls=kind=="tools"?new[]{new{name="forbidden"}}:[]}});
            return Task.FromResult(new HttpResponseMessage(kind=="unauthorized"?HttpStatusCode.Unauthorized:HttpStatusCode.OK){Content=new StringContent(value)});
        }
    }
}
