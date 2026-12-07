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
            new DocumentGenerationConfiguration(style => new OllamaDocumentGeneration(profile, style: style),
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
            && !simple.Any(char.IsDigit) && !simple.Contains("Nubelia", StringComparison.OrdinalIgnoreCase));
        Check("definition-has-reviewed-source", beverage.Claims is { Count: 1 } && beverage.Citations.Count == 1
            && beverage.Citations[0].UnitPath == "guide.md");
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
        File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new
        {
            passed = checks.Count, ownSyntheticSource = true, realLocalGeneration = true,
            deterministicFixtureEmbeddings = true, model = profile.Model, digest = profile.Digest,
            maxOutputTokens = profile.MaxOutputTokens, productionOrSemanticRetrievalProof = false
        }));
    }
}
