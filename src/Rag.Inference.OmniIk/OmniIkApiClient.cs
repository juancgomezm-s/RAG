using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Inference.OmniIk;

/// <summary>Typed, bounded client for OmniIk's OpenAI-compatible embeddings and chat routes.</summary>
public sealed class OmniIkApiClient
{
    public const string EmbeddingsPath = "/v1/embeddings";
    public const string ChatCompletionsPath = "/v1/chat/completions";
    public const string ApplyTemplatePath = "/apply-template";
    public const string TokenizePath = "/tokenize";
    public const int DefaultMaxJsonBodyBytes = 8 * 1024 * 1024;

    private const int MaxModelCharacters = 256;
    private const int MaxPerInputCharacters = 64 * 1024;
    private const int MaxTotalInputUtf8Bytes = 1_000_000;
    private const int MaxBatchItems = 128;
    private const int MaxEmbeddingDimensions = 65_536;
    private const int MaxChatOutputTokens = 131_072;
    private const int MaxTokenCount = 2_000_000;
    private const int ReadBufferBytes = 16 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        MaxDepth = 32
    };

    private readonly HttpClient _httpClient;
    private readonly Uri _baseAddress;
    private readonly OmniIkApiClientOptions _options;

    public OmniIkApiClient(HttpClient httpClient)
        : this(httpClient, new OmniIkApiClientOptions()) { }

    public OmniIkApiClient(HttpClient httpClient, OmniIkApiClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        _httpClient = httpClient;
        _options = options;
        ValidateOptions(options);
        _baseAddress = ValidateBaseAddress(httpClient.BaseAddress);
    }

    /// <summary>Gets floating-point embeddings for one or more texts in the requested model.</summary>
    public async Task<OmniIkEmbeddingResponse> EmbedAsync(
        OmniIkEmbeddingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var model = ValidateModel(request.Model, nameof(request.Model));
        var inputs = SnapshotInputs(request.Inputs, nameof(request.Inputs));
        var payload = new EmbeddingsApiRequest(model, inputs, "float");
        var json = SerializeRequest(payload, "embeddings");

        return await PostAsync(
            "embeddings",
            EmbeddingsPath,
            json,
            bytes => ParseEmbeddingsResponse(bytes, model, inputs.Length),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gets one non-streaming chat completion. Embeddings use a separate endpoint.</summary>
    public async Task<OmniIkChatResponse> ChatAsync(
        OmniIkChatRequest request,
        CancellationToken cancellationToken = default)
    {
        var prepared = PrepareChatRequest(request, cancellationToken);
        var preflight = await PreflightChatPayloadAsync(prepared, request.EnableThinking, cancellationToken).ConfigureAwait(false);
        var response = await PostAsync(
            "chat completions",
            ChatCompletionsPath,
            prepared.Json,
            bytes => ParseChatResponse(bytes, prepared.Model),
            cancellationToken).ConfigureAwait(false);

        if (request.JsonSchema is not null || _options.ChatObservation is not null)
        {
            JsonElement? root = null;
            bool jsonValid;
            try
            {
                using var structured = JsonDocument.Parse(response.Message.Content);
                if (_options.ChatObservation is not null)
                    root = structured.RootElement.Clone();
                jsonValid = true;
            }
            catch (JsonException)
            {
                jsonValid = false;
            }
            if (_options.ChatObservation is { } observer)
                observer(CreateChatObservation(response, root, jsonValid));
            if (request.JsonSchema is not null && !jsonValid)
            {
                var code = response.FinishReason == "stop" ? "INVALID_MODEL_RESPONSE" : "INCOMPLETE_MODEL_OUTPUT";
                throw new OmniIkApiProtocolException("POST /v1/chat/completions",
                    "the completion did not contain valid JSON required by the requested schema.",
                    code, HashText(response.Message.Content));
            }
        }

        return response with { Preflight = preflight };
    }

    /// <summary>
    /// Renders the exact chat body through the server's model template, tokenizes that rendered
    /// prompt with the same special-token mode as completion, and reserves MaxTokens in the
    /// verified per-slot context. It does not run model inference.
    /// </summary>
    public async Task<OmniIkChatPreflight> PreflightChatAsync(
        OmniIkChatRequest request,
        CancellationToken cancellationToken = default)
    {
        var prepared = PrepareChatRequest(request, cancellationToken);
        return await PreflightChatPayloadAsync(prepared, request.EnableThinking, cancellationToken).ConfigureAwait(false);
    }

    private PreparedChatRequest PrepareChatRequest(OmniIkChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (_options.ContextTokenLimit is null)
        {
            throw new InvalidOperationException("Chat generation requires ContextTokenLimit from the matching verified runtime lease.");
        }

        var model = ValidateModel(request.Model, nameof(request.Model));
        var messages = SnapshotMessages(request.Messages, nameof(request.Messages));
        if (request.MaxTokens is < 1 or > MaxChatOutputTokens)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.MaxTokens),
                $"MaxTokens must be between 1 and {MaxChatOutputTokens}.");
        }

        if (request.Temperature is { } temperature &&
            (!double.IsFinite(temperature) || temperature is < 0 or > 2))
        {
            throw new ArgumentOutOfRangeException(nameof(request.Temperature), "Temperature must be finite and between 0 and 2.");
        }

        JsonElement? schema = request.JsonSchema is null ? null : SnapshotJsonSchema(request.JsonSchema, nameof(request.JsonSchema));
        var payload = new ChatApiRequest(
            model,
            messages,
            false,
            request.MaxTokens,
            request.Temperature,
            request.EnableThinking is bool enabled ? new ChatTemplateKwargsApiRequest(enabled) : null,
            schema is null ? null : new ChatApiResponseFormat("json_schema", new ChatApiJsonSchema(schema.Value)));
        var json = SerializeRequest(payload, "chat completions");
        return new PreparedChatRequest(model, payload, json, schema is not null, request.MaxTokens);
    }

    private async Task<OmniIkChatPreflight> PreflightChatPayloadAsync(
        PreparedChatRequest prepared,
        bool? enableThinking,
        CancellationToken cancellationToken)
    {
        var renderedPrompt = await PostAsync(
            "apply template",
            ApplyTemplatePath,
            prepared.Json,
            ParseRenderedPrompt,
            cancellationToken).ConfigureAwait(false);

        if (enableThinking is bool requestedThinking)
        {
            var alternativePayload = prepared.Payload with
            {
                ChatTemplateKwargs = new ChatTemplateKwargsApiRequest(!requestedThinking)
            };
            var alternativeJson = SerializeRequest(alternativePayload, "chat template capability probe");
            var alternativePrompt = await PostAsync(
                "apply template capability probe",
                ApplyTemplatePath,
                alternativeJson,
                ParseRenderedPrompt,
                cancellationToken).ConfigureAwait(false);
            if (string.Equals(renderedPrompt, alternativePrompt, StringComparison.Ordinal))
            {
                throw new OmniIkApiTemplateControlException("enable_thinking");
            }
        }

        var tokenRequest = SerializeRequest(new TokenizeApiRequest(renderedPrompt, true), "rendered prompt tokenization");
        var promptTokens = await PostAsync(
            "tokenize rendered prompt",
            TokenizePath,
            tokenRequest,
            ParseTokenCount,
            cancellationToken).ConfigureAwait(false);

        var contextLimit = _options.ContextTokenLimit!.Value;
        if ((long)promptTokens + prepared.MaxOutputTokens >= contextLimit)
        {
            throw new OmniIkApiContextLimitException(promptTokens, prepared.MaxOutputTokens, contextLimit);
        }

        return new OmniIkChatPreflight(promptTokens, prepared.MaxOutputTokens, contextLimit);
    }

    private static string ParseRenderedPrompt(ReadOnlyMemory<byte> json)
    {
        const string operation = "POST /apply-template";
        using var document = ParseJsonDocument(json, operation);
        if (!document.RootElement.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.String)
        {
            throw new OmniIkApiProtocolException(operation, "the response did not contain a rendered text prompt.");
        }

        var value = prompt.GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTotalInputUtf8Bytes)
        {
            throw new OmniIkApiProtocolException(operation, "the rendered prompt was empty or exceeded the supported size.");
        }

        return value;
    }

    private static int ParseTokenCount(ReadOnlyMemory<byte> json)
    {
        const string operation = "POST /tokenize";
        using var document = ParseJsonDocument(json, operation);
        if (!document.RootElement.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Array)
        {
            throw new OmniIkApiProtocolException(operation, "the response did not contain a token array.");
        }

        var count = tokens.GetArrayLength();
        if (count is < 1 or > MaxTokenCount)
        {
            throw new OmniIkApiProtocolException(operation, "the token array was empty or outside its supported range.");
        }

        foreach (var token in tokens.EnumerateArray())
        {
            if (token.ValueKind != JsonValueKind.Number || !token.TryGetInt32(out _))
            {
                throw new OmniIkApiProtocolException(operation, "the token array contained a non-integer token id.");
            }
        }

        return count;
    }

    private static JsonDocument ParseJsonDocument(ReadOnlyMemory<byte> json, string operation)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new OmniIkApiProtocolException(operation, "the server response was not valid JSON.");
        }
    }

    private static JsonElement SnapshotJsonSchema(OmniIkJsonSchemaResponseFormat responseFormat, string parameterName)
    {
        var schema = responseFormat.Schema;
        if (schema.ValueKind != JsonValueKind.Object || !schema.EnumerateObject().Any())
        {
            throw new ArgumentException("Only a non-empty JSON Schema object is supported; an empty json_object format is not a verified constraint.", parameterName);
        }

        try
        {
            return schema.Clone();
        }
        catch (InvalidOperationException exception)
        {
            throw new ArgumentException("The JSON Schema must remain readable for the duration of request preparation.", parameterName, exception);
        }
    }

    private async Task<T> PostAsync<T>(
        string operation,
        string path,
        byte[] json,
        Func<ReadOnlyMemory<byte>, T> parseResponse,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = new CancellationTokenSource(_options.RequestTimeout);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseAddress, path))
        {
            Content = new ByteArrayContent(json)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                linkedCancellation.Token).ConfigureAwait(false);

            ValidateEffectiveUri(response, path);
            if (!response.IsSuccessStatusCode)
            {
                throw new OmniIkApiHttpException($"POST {path}", response.StatusCode);
            }

            ValidateJsonContentType(response, path);
            var bytes = await ReadBoundedResponseAsync(response, path, linkedCancellation.Token).ConfigureAwait(false);
            return parseResponse(bytes);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OmniIkApiTimeoutException($"POST {path}");
        }
        catch (HttpRequestException exception)
        {
            throw new OmniIkApiTransportException($"POST {path}", exception);
        }
        catch (IOException exception)
        {
            throw new OmniIkApiTransportException($"POST {path}", exception);
        }
    }

    private static void ValidateJsonContentType(HttpResponseMessage response, string path)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null ||
            (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase) &&
             !(mediaType.StartsWith("application/", StringComparison.OrdinalIgnoreCase) &&
               mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))))
        {
            throw new OmniIkApiProtocolException($"POST {path}", "the response content type was not JSON.");
        }
    }

    private byte[] SerializeRequest<T>(T payload, string operation)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        if (bytes.Length > _options.MaxRequestBodyBytes)
        {
            throw new ArgumentException(
                $"The {operation} request exceeds the configured JSON body limit of {_options.MaxRequestBodyBytes} bytes.");
        }

        return bytes;
    }

    private async Task<byte[]> ReadBoundedResponseAsync(
        HttpResponseMessage response,
        string path,
        CancellationToken cancellationToken)
    {
        var content = response.Content;
        if (content.Headers.ContentLength is long contentLength && contentLength > _options.MaxResponseBodyBytes)
        {
            throw new OmniIkApiProtocolException($"POST {path}", "the JSON response exceeded the configured body limit.");
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream(Math.Min(_options.MaxResponseBodyBytes, 64 * 1024));
        var chunk = new byte[ReadBufferBytes];
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > _options.MaxResponseBodyBytes)
            {
                throw new OmniIkApiProtocolException($"POST {path}", "the JSON response exceeded the configured body limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            throw new OmniIkApiProtocolException($"POST {path}", "the JSON response body was empty.");
        }

        return buffer.ToArray();
    }

    private static OmniIkEmbeddingResponse ParseEmbeddingsResponse(ReadOnlyMemory<byte> json, string requestedModel, int expectedCount)
    {
        var operation = "POST /v1/embeddings";
        var envelope = Deserialize<EmbeddingsApiResponse>(json, operation);
        if (!string.Equals(envelope.Object, "list", StringComparison.Ordinal))
        {
            throw new OmniIkApiProtocolException(operation, "the response object was not 'list'.");
        }

        var responseModel = ValidateReturnedModel(envelope.Model, operation);
        ValidateModelIdentity(requestedModel, responseModel, operation);
        if (envelope.Data is null || envelope.Data.Count != expectedCount)
        {
            throw new OmniIkApiProtocolException(operation, "the number of embeddings did not match the request.");
        }

        var ordered = new OmniIkEmbeddingApiData?[expectedCount];
        foreach (var item in envelope.Data)
        {
            if (item is null)
            {
                throw new OmniIkApiProtocolException(operation, "an embedding item was null.");
            }

            if (!string.Equals(item.Object, "embedding", StringComparison.Ordinal))
            {
                throw new OmniIkApiProtocolException(operation, "an embedding item had an unsupported object type.");
            }

            if (item.Index is not int index || index < 0 || index >= expectedCount || ordered[index] is not null)
            {
                throw new OmniIkApiProtocolException(operation, "embedding indices were missing, duplicated, or outside the requested range.");
            }

            ordered[index] = item;
        }

        var vectors = new OmniIkEmbeddingVector[expectedCount];
        var dimensions = -1;
        for (var index = 0; index < expectedCount; index++)
        {
            var item = ordered[index] ?? throw new OmniIkApiProtocolException(operation, "an embedding index was missing.");
            var values = item.Embedding;
            if (values is null || values.Length == 0 || values.Length > MaxEmbeddingDimensions)
            {
                throw new OmniIkApiProtocolException(operation, "an embedding vector had an invalid dimension count.");
            }

            if (dimensions < 0)
            {
                dimensions = values.Length;
            }
            else if (values.Length != dimensions)
            {
                throw new OmniIkApiProtocolException(operation, "embedding vector dimensions were inconsistent.");
            }

            var hasNonZeroValue = false;
            foreach (var value in values)
            {
                if (!float.IsFinite(value))
                {
                    throw new OmniIkApiProtocolException(operation, "an embedding vector contained a non-finite value.");
                }

                hasNonZeroValue |= value != 0f;
            }

            if (!hasNonZeroValue)
            {
                throw new OmniIkApiProtocolException(operation, "an embedding vector contained only zero values.");
            }

            vectors[index] = new OmniIkEmbeddingVector(index, Array.AsReadOnly(values));
        }

        return new OmniIkEmbeddingResponse(responseModel, Array.AsReadOnly(vectors), dimensions, ParseUsage(envelope.Usage, operation));
    }

    private static OmniIkChatResponse ParseChatResponse(ReadOnlyMemory<byte> json, string requestedModel)
    {
        var operation = "POST /v1/chat/completions";
        ChatApiResponse envelope;
        try
        {
            envelope = Deserialize<ChatApiResponse>(json, operation);
        }
        catch (OmniIkApiProtocolException)
        {
            throw new OmniIkApiProtocolException(operation, "the chat response envelope was malformed.",
                "INVALID_MODEL_RESPONSE", null);
        }
        if (!string.Equals(envelope.Object, "chat.completion", StringComparison.Ordinal))
        {
            throw InvalidChatResponse(operation, "the response was not a non-streaming chat completion.");
        }

        var responseModel = ValidateReturnedModel(envelope.Model, operation);
        ValidateModelIdentity(requestedModel, responseModel, operation);
        var id = ValidateRequiredIdentifier(envelope.Id, "completion id", operation);
        if (envelope.Choices is null || envelope.Choices.Count != 1)
        {
            throw InvalidChatResponse(operation, "the response did not contain exactly one choice.");
        }

        var choice = envelope.Choices[0];
        if (choice is null || choice.Index != 0)
        {
            throw InvalidChatResponse(operation, "the response choice index was missing or not zero.");
        }

        if (choice.Message is null || !string.Equals(choice.Message.Role, "assistant", StringComparison.Ordinal))
        {
            throw InvalidChatResponse(operation, "the completion message was missing or was not an assistant message.");
        }

        if (choice.Message.Content is null)
        {
            throw InvalidChatResponse(operation, "the completion did not contain text content.");
        }

        string finishReason;
        try { finishReason = ValidateRequiredIdentifier(choice.FinishReason, "finish_reason", operation); }
        catch (OmniIkApiProtocolException) { throw InvalidChatResponse(operation, "finish_reason was missing or invalid."); }
        return new OmniIkChatResponse(
            id,
            responseModel,
            new OmniIkChatMessage(OmniIkChatRole.Assistant, choice.Message.Content),
            finishReason,
            ParseUsage(envelope.Usage, operation));
    }

    private static OmniIkApiProtocolException InvalidChatResponse(string operation, string reason) =>
        new(operation, reason, "INVALID_MODEL_RESPONSE", null);

    private static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static OmniIkChatObservation CreateChatObservation(OmniIkChatResponse response,
        JsonElement? root, bool jsonValid)
    {
        var content = response.Message.Content;
        string? rootKind = null;
        int? candidateCount = null;
        if (jsonValid && root.HasValue)
        {
            var parsedRoot = root.Value;
            rootKind = parsedRoot.ValueKind.ToString().ToLowerInvariant();
            if (parsedRoot.ValueKind == JsonValueKind.Object
                && parsedRoot.TryGetProperty("candidates", out var candidates)
                && candidates.ValueKind == JsonValueKind.Array)
                candidateCount = candidates.GetArrayLength();
        }
        var leadingWhitespace = 0;
        while (leadingWhitespace < content.Length && char.IsWhiteSpace(content[leadingWhitespace])) leadingWhitespace++;
        var trailingWhitespace = 0;
        while (trailingWhitespace < content.Length - leadingWhitespace
            && char.IsWhiteSpace(content[content.Length - trailingWhitespace - 1])) trailingWhitespace++;
        var bytes = Encoding.UTF8.GetByteCount(content);
        return new OmniIkChatObservation(
            NormalizeFinishReason(response.FinishReason),
            response.Usage?.PromptTokens,
            response.Usage?.CompletionTokens,
            response.Usage?.TotalTokens,
            bytes,
            HashText(content),
            jsonValid,
            rootKind,
            candidateCount,
            leadingWhitespace,
            trailingWhitespace);
    }

    private static string NormalizeFinishReason(string? finishReason) => finishReason switch
    {
        "stop" => "stop",
        "length" => "length",
        "tool_calls" => "tool_calls",
        "content_filter" => "content_filter",
        "function_call" => "function_call",
        _ => "other"
    };

    private static T Deserialize<T>(ReadOnlyMemory<byte> json, string operation)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json.Span, JsonOptions)
                ?? throw new OmniIkApiProtocolException(operation, "the JSON response was null.");
        }
        catch (JsonException)
        {
            throw new OmniIkApiProtocolException(operation, "the server response was not valid JSON for the expected API shape.");
        }
    }

    private static OmniIkTokenUsage? ParseUsage(UsageApiResponse? usage, string operation)
    {
        if (usage is null)
        {
            return null;
        }

        if (usage.PromptTokens is < 0 or > MaxTokenCount ||
            usage.CompletionTokens is < 0 or > MaxTokenCount ||
            usage.TotalTokens is < 0 or > MaxTokenCount)
        {
            throw new OmniIkApiProtocolException(operation, "the usage token counts were outside their valid range.");
        }

        return new OmniIkTokenUsage(usage.PromptTokens, usage.CompletionTokens, usage.TotalTokens);
    }

    private static string[] SnapshotInputs(IReadOnlyList<string> inputs, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(inputs, parameterName);
        if (inputs.Count is < 1 or > MaxBatchItems)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"The input batch must contain 1 to {MaxBatchItems} texts.");
        }

        var result = new string[inputs.Count];
        var totalBytes = 0;
        for (var index = 0; index < result.Length; index++)
        {
            var input = inputs[index];
            if (string.IsNullOrWhiteSpace(input))
            {
                throw new ArgumentException("Embedding texts must not be null, empty, or whitespace-only.", parameterName);
            }

            if (input.Length > MaxPerInputCharacters)
            {
                throw new ArgumentException($"Each embedding text is limited to {MaxPerInputCharacters} characters.", parameterName);
            }

            totalBytes = checked(totalBytes + System.Text.Encoding.UTF8.GetByteCount(input));
            if (totalBytes > MaxTotalInputUtf8Bytes)
            {
                throw new ArgumentException($"Embedding texts are limited to {MaxTotalInputUtf8Bytes} UTF-8 bytes in total.", parameterName);
            }

            result[index] = input;
        }

        return result;
    }

    private static ChatApiMessage[] SnapshotMessages(IReadOnlyList<OmniIkChatMessage> messages, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(messages, parameterName);
        if (messages.Count is < 1 or > MaxBatchItems)
        {
            throw new ArgumentOutOfRangeException(parameterName, $"The chat request must contain 1 to {MaxBatchItems} messages.");
        }

        var result = new ChatApiMessage[messages.Count];
        var totalBytes = 0;
        for (var index = 0; index < result.Length; index++)
        {
            var message = messages[index];
            if (message is null || !Enum.IsDefined(message.Role))
            {
                throw new ArgumentException("Each chat message must have a supported role.", parameterName);
            }

            if (message.Content is null || message.Content.Length > MaxPerInputCharacters)
            {
                throw new ArgumentException($"Chat message content is required and limited to {MaxPerInputCharacters} characters.", parameterName);
            }

            totalBytes = checked(totalBytes + System.Text.Encoding.UTF8.GetByteCount(message.Content));
            if (totalBytes > MaxTotalInputUtf8Bytes)
            {
                throw new ArgumentException($"Chat message content is limited to {MaxTotalInputUtf8Bytes} UTF-8 bytes in total.", parameterName);
            }

            result[index] = new ChatApiMessage(RoleToApi(message.Role), message.Content);
        }

        return result;
    }

    private static string ValidateModel(string? model, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Length > MaxModelCharacters || model.Any(char.IsControl))
        {
            throw new ArgumentException($"A model identifier of at most {MaxModelCharacters} non-control characters is required.", parameterName);
        }

        return model;
    }

    private static string ValidateReturnedModel(string? model, string operation)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Length > MaxModelCharacters || model.Any(char.IsControl))
        {
            throw new OmniIkApiProtocolException(operation, "the response model identifier was missing or invalid.");
        }

        return model;
    }

    private static string ValidateRequiredIdentifier(string? value, string field, string operation)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxModelCharacters || value.Any(char.IsControl))
        {
            throw new OmniIkApiProtocolException(operation, $"the {field} was missing or invalid.");
        }

        return value;
    }

    private static void ValidateModelIdentity(string requestedModel, string returnedModel, string operation)
    {
        if (!string.Equals(requestedModel, returnedModel, StringComparison.Ordinal))
        {
            throw new OmniIkApiProtocolException(
                operation,
                $"the requested model '{requestedModel}' did not match the returned model '{returnedModel}'.");
        }
    }

    private void ValidateEffectiveUri(HttpResponseMessage response, string path)
    {
        var effectiveUri = response.RequestMessage?.RequestUri;
        if (effectiveUri is not null && (!effectiveUri.IsAbsoluteUri || !effectiveUri.IsLoopback || !SameOrigin(_baseAddress, effectiveUri)))
        {
            throw new OmniIkApiProtocolException($"POST {path}", "the response came from outside the leased loopback origin.");
        }
    }

    private static bool SameOrigin(Uri expected, Uri actual) =>
        string.Equals(expected.Scheme, actual.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(expected.Host, actual.Host, StringComparison.OrdinalIgnoreCase) &&
        expected.Port == actual.Port;

    private static string RoleToApi(OmniIkChatRole role) => role switch
    {
        OmniIkChatRole.System => "system",
        OmniIkChatRole.User => "user",
        OmniIkChatRole.Assistant => "assistant",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static Uri ValidateBaseAddress(Uri? baseAddress)
    {
        if (baseAddress is null || !baseAddress.IsAbsoluteUri || !baseAddress.IsLoopback ||
            (baseAddress.Scheme != Uri.UriSchemeHttp && baseAddress.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseAddress.UserInfo) || !string.IsNullOrEmpty(baseAddress.Query) ||
            !string.IsNullOrEmpty(baseAddress.Fragment)
        )
        {
            throw new ArgumentException("OmniIk requires an absolute HTTP(S) HttpClient.BaseAddress on the loopback interface.", "httpClient");
        }

        return baseAddress;
    }

    private static void ValidateOptions(OmniIkApiClientOptions options)
    {
        if (options.RequestTimeout <= TimeSpan.Zero || options.RequestTimeout > TimeSpan.FromMinutes(15))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout must be positive and no more than 15 minutes.");
        }

        const int maxConfigurableBodyBytes = 64 * 1024 * 1024;
        if (options.MaxRequestBodyBytes is < 1 or > maxConfigurableBodyBytes ||
            options.MaxResponseBodyBytes is < 1 or > maxConfigurableBodyBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(options), $"JSON body limits must be between 1 and {maxConfigurableBodyBytes} bytes.");
        }

        if (options.ContextTokenLimit is int contextTokenLimit && contextTokenLimit is < 128 or > 16_384)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ContextTokenLimit must match a verified runtime context between 128 and 16384 tokens.");
        }
    }

    private sealed record EmbeddingsApiRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string[] Input,
        [property: JsonPropertyName("encoding_format")] string EncodingFormat);

    private sealed record ChatApiRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] ChatApiMessage[] Messages,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [property: JsonPropertyName("temperature")] double? Temperature,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [property: JsonPropertyName("chat_template_kwargs")] ChatTemplateKwargsApiRequest? ChatTemplateKwargs,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [property: JsonPropertyName("response_format")] ChatApiResponseFormat? ResponseFormat);

    private sealed record ChatTemplateKwargsApiRequest(
        [property: JsonPropertyName("enable_thinking")] bool EnableThinking);

    private sealed record ChatApiResponseFormat(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("json_schema")] ChatApiJsonSchema JsonSchema);

    private sealed record ChatApiJsonSchema(
        [property: JsonPropertyName("schema")] JsonElement Schema);

    private sealed record TokenizeApiRequest(
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("add_special")] bool AddSpecial);

    private sealed record PreparedChatRequest(
        string Model,
        ChatApiRequest Payload,
        byte[] Json,
        bool HasSchema,
        int MaxOutputTokens);

    private sealed record ChatApiMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record EmbeddingsApiResponse(
        [property: JsonPropertyName("object")] string? Object,
        [property: JsonPropertyName("data")] List<OmniIkEmbeddingApiData?>? Data,
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("usage")] UsageApiResponse? Usage);

    private sealed record OmniIkEmbeddingApiData(
        [property: JsonPropertyName("object")] string? Object,
        [property: JsonPropertyName("embedding")] float[]? Embedding,
        [property: JsonPropertyName("index")] int? Index);

    private sealed record ChatApiResponse(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("object")] string? Object,
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("choices")] List<ChatApiChoice?>? Choices,
        [property: JsonPropertyName("usage")] UsageApiResponse? Usage);

    private sealed record ChatApiChoice(
        [property: JsonPropertyName("index")] int? Index,
        [property: JsonPropertyName("message")] ChatApiResponseMessage? Message,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);

    private sealed record ChatApiResponseMessage(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("content")] string? Content);

    private sealed record UsageApiResponse(
        [property: JsonPropertyName("prompt_tokens")] int? PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int? CompletionTokens,
        [property: JsonPropertyName("total_tokens")] int? TotalTokens);
}
