using System.Reflection;
using Rag.Core;
using Rag.Web;

// Explicit opt-in: real, already configured local generation; deterministic fixture vectors only.
// Does not start/download a model or establish production identity, retrieval quality or F2 acceptance.
internal static class NativeDefinitionCases
{
    internal static async Task Run(string[] args)
    {
        if (args.Length != 3) throw new Exception("native-definitions NEW_OUTPUT LOCAL_GENERATION_PROFILE");
        var file = Path.GetFullPath(args[2]);
        if (new FileInfo(file).Length is < 1 or > 32768) throw new Exception("Bounded profile required");
        var profile = Wire.Decode<DocumentGenerationProfile>(File.ReadAllText(file));
        var root = Path.GetFullPath(args[1]);
        var (workspace, work, _, _) = await EntityScenario.Seed(root);
        typeof(LocalWorkbench).GetField("_generator", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(work,
            new DocumentGenerationConfiguration(style => new OllamaDocumentGeneration(profile, new Capture(root), style: style),
                () => new("ollama", profile.Model, profile.Digest, "Explicit local test profile")));
        var checks = new List<object>();
        void Check(string name, bool pass)
        {
            checks.Add(new { name, pass });
            File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(checks));
            Console.WriteLine((pass ? "PASS " : "FAIL ") + name);
            if (!pass) throw new Exception(name);
        }
        var beverage = await work.ProductSearchAsync("¿Qué es Luminara?", default);
        File.WriteAllText(Path.Combine(root, "beverage.json"), Wire.Encode(beverage));
        Check("definition-not-merely-a-warning", beverage.Answer is { } text
            && text.Contains("bebida", StringComparison.OrdinalIgnoreCase) && text.Contains("cacao", StringComparison.OrdinalIgnoreCase));
        Check("mixed-product-details-not-imported", beverage.Answer is { } simple
            && !simple.Contains("99", StringComparison.Ordinal) && !simple.Contains("Nubelia", StringComparison.OrdinalIgnoreCase));
        Check("definition-has-reviewed-source", beverage.Claims is { Count: >= 2 and <= 4 } && beverage.Citations.Count == 1
            && beverage.Citations[0].UnitPath == "guide.md");
        Check("distinct-source-detail-not-truncated-to-category", beverage.Answer is { } description
            && (description.Contains("20 sobres", StringComparison.OrdinalIgnoreCase)
                || description.Contains("demostración", StringComparison.OrdinalIgnoreCase)
                || description.Contains("laboratorio", StringComparison.OrdinalIgnoreCase)));
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var again = await work.ProductSearchAsync("¿Qué es Luminara?", default);
            File.WriteAllText(Path.Combine(root, $"repeat-{repeat}.json"), Wire.Encode(again));
            Check($"repeat-{repeat}-category-plus-distinct-own-detail", again.Answer is { } answer
                && answer.Contains("bebida", StringComparison.OrdinalIgnoreCase)
                && (answer.Contains("20 sobres", StringComparison.OrdinalIgnoreCase) || answer.Contains("demostración", StringComparison.OrdinalIgnoreCase) || answer.Contains("laboratorio", StringComparison.OrdinalIgnoreCase))
                && !answer.Contains("99", StringComparison.Ordinal) && !answer.Contains("Nubelia", StringComparison.OrdinalIgnoreCase)
                && again.Claims is {Count: >=2 and <=4});
        }
        Check("second-entity-natural-paragraph-with-atomic-evidence", beverage.Answer is { } paragraph
            && !paragraph.Contains('\n') && System.Text.RegularExpressions.Regex.Matches(paragraph, "Luminara", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count == 1
            && beverage.Claims is { Count: >= 2 } && beverage.Claims.All(c => !string.IsNullOrWhiteSpace(c.Quote)));
        var mechanism = await work.ProductSearchAsync("¿Qué es el engranaje?", default);
        File.WriteAllText(Path.Combine(root, "mechanism.json"), Wire.Encode(mechanism));
        Check("another-category-and-entity", mechanism.Answer is { } other
            && other.Contains("mecanismo", StringComparison.OrdinalIgnoreCase)
            && !other.Contains("Luminara", StringComparison.OrdinalIgnoreCase));
        Check("other-definition-own-source", mechanism.Citations.Count == 1 && mechanism.Citations[0].UnitPath == "other.md");
        File.WriteAllText(Path.Combine(root, "input/guide.md"), "LUMINARA®\nEste producto no es un medicamento.\nSu consumo es responsabilidad de quien lo usa.\n");
        await workspace.SyncDocumentLibraryAsync("catalog", Path.Combine(root, "input"), new EntityScenario.Vectors());
        var absent = await work.ProductSearchAsync("¿Qué es Luminara?", default);
        File.WriteAllText(Path.Combine(root, "warning-only.json"), Wire.Encode(absent));
        Check("warning-only-is-not-a-definition", absent.Answer is null && absent.Reason != "InferenceUnavailable");
        foreach(var name in new[]{"guide.md","other.md","third.md"})File.Delete(Path.Combine(root,"input",name));
        File.WriteAllText(Path.Combine(root,"input/water.md"),"# Water\nWater is a liquid at room temperature.\n");
        await workspace.SyncDocumentLibraryAsync("catalog",Path.Combine(root,"input"),new EntityScenario.Vectors());
        var translated=await work.ProductSearchAsync("¿Qué es el agua?",default);
        File.WriteAllText(Path.Combine(root,"translation.json"),Wire.Encode(translated));
        Check("ordinary-cross-language-definition-still-grounded",translated.Answer is { } spanish&&spanish.Contains("agua",StringComparison.OrdinalIgnoreCase)&&spanish.Contains("temperatura",StringComparison.OrdinalIgnoreCase)&&translated.Citations.Count==1&&translated.Citations[0].UnitPath=="water.md");
        File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new
        {
            passed = checks.Count, ownSyntheticSource = true, realLocalGeneration = true,
            deterministicFixtureEmbeddings = true, model = profile.Model, digest = profile.Digest,
            maxOutputTokens = profile.MaxOutputTokens, productionOrSemanticRetrievalProof = false
        }));
    }

    private sealed class Capture(string root) : DelegatingHandler(new HttpClientHandler {AllowAutoRedirect=false})
    {
        private int _call;
        private readonly string _session=Guid.NewGuid().ToString("N");
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)
        {
            if(request.RequestUri is not {IsLoopback:true})throw new Exception("Explicit local fixture provider required");
            var call=Interlocked.Increment(ref _call);
            if(request.RequestUri.AbsolutePath=="/api/chat"&&request.Content is not null)
                File.WriteAllText(Path.Combine(root,$"chat-{_session}-{call}-request.json"),await request.Content.ReadAsStringAsync(cancellation));
            var response=await base.SendAsync(request,cancellation);
            if(request.RequestUri.AbsolutePath=="/api/chat")
            {
                await response.Content.LoadIntoBufferAsync(cancellation);
                File.WriteAllText(Path.Combine(root,$"chat-{_session}-{call}-response.json"),await response.Content.ReadAsStringAsync(cancellation));
            }
            return response;
        }
    }
}
