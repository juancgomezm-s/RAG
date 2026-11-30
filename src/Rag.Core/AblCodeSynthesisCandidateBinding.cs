using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rag.Core;

public sealed partial class AblCodeSynthesisGenerator
{
    // Opt-in version: the program selects the only permitted ID before generation.
    // Never repair a model response by replacing an unknown/foreign ID after generation.
    private JsonElement CandidateBoundFormat(string input, out string? boundKey)
    {
        boundKey = null;
        if (Identity.SystemVersion is not ("abl-code-synthesis/16" or AblEvidenceBound.Version)) return _format;
        Wire.Require(Identity.PromptVersion == "abl-code-synthesis-prompt/14"
            && Identity.SchemaVersion == "abl-code-synthesis-json/8", "Unsupported candidate-bound contract.");
        using var document = JsonDocument.Parse(input);
        var root = document.RootElement;
        Wire.Require(root.GetProperty("wireVersion").GetString() == "abl-code-synthesis-wire/7",
            "Candidate-bound generation requires wire/7.");
        var candidates = root.GetProperty("candidates");
        Wire.Require(candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() == 1,
            "Candidate-bound generation requires exactly one preselected candidate.");
        var key = candidates[0].GetProperty("key").GetString();
        Wire.Require(key is { Length: >= 1 and <= 40 }
            && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'), "Invalid bound candidate key.");
        var schema = JsonNode.Parse(_format.GetRawText())!.AsObject();
        var keySchema = schema["properties"]!["candidates"]!["items"]!["properties"]!["key"]!.AsObject();
        keySchema["const"] = key;
        boundKey = key;
        var format = JsonSerializer.SerializeToElement(schema);
        return Identity.SystemVersion == AblEvidenceBound.Version ? AblEvidenceBound.Format(format, input) : format;
    }

    private static void RequireBoundCandidateOutput(string output, string? expectedKey)
    {
        if (expectedKey is null) return;
        using var document = JsonDocument.Parse(output);
        if (!document.RootElement.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array)
            throw new AblCodeSynthesisOutputException("INVALID_MODEL_RESPONSE", Wire.Hash(output));
        foreach (var candidate in candidates.EnumerateArray())
            if (candidate.ValueKind != JsonValueKind.Object
                || !candidate.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String
                || !string.Equals(key.GetString(), expectedKey, StringComparison.Ordinal))
                throw new AblCodeSynthesisOutputException("MODEL_OUTPUT_BOUND_CANDIDATE_MISMATCH", Wire.Hash(output));
        // Shape, duplicate properties, candidate count, evidence, support kind, budgets,
        // revision and persisted plan checks still run in Workspace without any rewriting.
    }
}
