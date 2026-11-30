using System.Text.Json;

namespace Rag.Core;

public sealed record DocumentInferenceStatus(string Provider, string Model, string ModelSha256, string LastAcquisition,
    string? ModelRevision = null, string? Precision = null, string? Pooling = null)
{
    public string? Backend { get; init; }
    public string? Device { get; init; }
    public string? EmbeddingSpaceSha256 { get; init; }
    public string? VectorCompatibilitySha256 { get; init; }
    public string? ExecutionSha256 { get; init; }
    public string? RuntimeManifestSha256 { get; init; }
    public int? RuntimePort { get; init; }
    public string? RoutingReason { get; init; }
}

public sealed class DocumentEmbeddingConfiguration
{
    private readonly Func<IDocumentEmbeddings> _create;
    private readonly Func<DocumentInferenceStatus> _status;

    internal DocumentEmbeddingConfiguration(DocumentVectorSpace space, int timeoutSeconds,
        Func<IDocumentEmbeddings> create, Func<DocumentInferenceStatus> status, bool resolvesExecutionAtUse = false)
    {
        Space = space;
        TimeoutSeconds = timeoutSeconds;
        _create = create;
        _status = status;
        ResolvesExecutionAtUse = resolvesExecutionAtUse;
    }

    public DocumentVectorSpace Space { get; }
    public int TimeoutSeconds { get; }
    public bool ResolvesExecutionAtUse { get; }
    public IDocumentEmbeddings Create() => _create();
    public DocumentInferenceStatus Status => _status();
}

public sealed class DocumentGenerationConfiguration
{
    private readonly Func<DocumentAnswerStyle, DocumentGeneration> _create;
    private readonly Func<DocumentInferenceStatus> _status;

    internal DocumentGenerationConfiguration(Func<DocumentAnswerStyle, DocumentGeneration> create, Func<DocumentInferenceStatus> status)
    {
        _create = create;
        _status = status;
    }

    public DocumentGeneration Create(DocumentAnswerStyle style = DocumentAnswerStyle.Extractive) => _create(style);
    public DocumentInferenceStatus Status => _status();
}

public sealed partial class DocumentInferenceProviders
{
    public static DocumentInferenceProviders Default { get; } = new();

    public DocumentEmbeddingConfiguration ReadEmbeddings(string json)
    {
        var provider = Provider(json);
        if (provider == E5DocumentEmbeddings.ProviderName)
        {
            var e5 = Wire.Decode<DocumentEmbeddingProfile>(json);
            using var validationE5 = new E5DocumentEmbeddings(e5);
            var statusE5 = new DocumentInferenceStatus(provider, e5.Model, e5.Digest, "DeclaredRevisionOnly;ModelAndDimensionsCheckedOnUse");
            return new(validationE5.Space, e5.TimeoutSeconds, () => new E5DocumentEmbeddings(e5), () => statusE5);
        }
        if (provider == "omniik") return ReadOmniIkEmbeddings(json);
        if (provider == "omniik-auto") return ReadAutomaticOmniIkEmbeddings(json);
        if (provider == OpenAiCompatibleProvider) return ReadOpenAiCompatibleEmbeddings(json);
        var profile = Wire.Decode<DocumentEmbeddingProfile>(json);
        using var validation = new OllamaDocumentEmbeddings(profile);
        var status = new DocumentInferenceStatus("ollama", profile.Model, profile.Digest, "VerifiedOnUse");
        return new(validation.Space, profile.TimeoutSeconds, () => new OllamaDocumentEmbeddings(profile), () => status);
    }

    public DocumentGenerationConfiguration ReadGeneration(string json)
    {
        var provider = Provider(json);
        Wire.Require(provider != E5DocumentEmbeddings.ProviderName, "e5-http es exclusivamente un proveedor de embeddings, no generativo.");
        using var options = JsonDocument.Parse(json);
        if (options.RootElement.TryGetProperty("disableEvidenceReviewThinking", out var thinking))
            Wire.Require(thinking.ValueKind == JsonValueKind.False || (thinking.ValueKind == JsonValueKind.True && provider == OpenAiCompatibleProvider),
                "disableEvidenceReviewThinking requiere proveedor openai-compatible local compatible.");
        if (provider == "omniik") return ReadOmniIkGeneration(json);
        Wire.Require(provider != "omniik-auto", "La selección automática solo se configura para embeddings.");
        if (provider == OpenAiCompatibleProvider) return ReadOpenAiCompatibleGeneration(json);
        var profile = Wire.Decode<DocumentGenerationProfile>(json);
        using var validation = new OllamaDocumentGeneration(profile);
        var status = new DocumentInferenceStatus("ollama", profile.Model, profile.Digest, "VerifiedOnUse");
        return new(style => new OllamaDocumentGeneration(profile, style: style), () => status);
    }

    private static string Provider(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Wire.Require(root.ValueKind == JsonValueKind.Object, "El perfil de inferencia debe ser un objeto JSON.");
        var values = root.EnumerateObject().Where(p => p.NameEquals("provider")).ToArray();
        if (values.Length == 0) return "ollama";
        Wire.Require(values is [{ Value.ValueKind: JsonValueKind.String }], "Indique un único proveedor de inferencia.");
        var name = values[0].Value.GetString();
        Wire.Require(name is "omniik" or "ollama" or "omniik-auto" or OpenAiCompatibleProvider or E5DocumentEmbeddings.ProviderName,
            "Proveedor de inferencia desconocido. Use omniik, omniik-auto, openai-compatible, ollama o e5-http (solo embeddings).");
        return name;
    }
}
