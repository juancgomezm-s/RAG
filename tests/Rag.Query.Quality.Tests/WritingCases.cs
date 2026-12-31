using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

/// <summary>Lo que recibe el modelo que redacta y lo que pasa con su respuesta. El modelo es simulado y anota cada llamada.</summary>
internal static class WritingCases
{
    private const string Fact = "Solvara favorece la digestión.";
    // Una ficha de PDF es un solo párrafo largo: el revisor copia un extracto de él por cada afirmación.
    private static readonly string Page = "SOLVARA® Bebida en polvo. " + Fact + " " + string.Concat(Enumerable.Repeat("Texto de la ficha con acentuación. ", 14));

    internal static async Task Run(Action<string, bool, string> check)
    {
        void Check(string name, bool pass, string detail = "") => check(name, pass, detail);

        var model = new Model(5);
        var answer = await Ask(model, "para que sirve el solvara", Page);
        Check("el-modelo-lee-los-acentos-del-documento", model.Calls.All(c => !c.Input.Contains("\\u00", StringComparison.Ordinal)) && model.Calls[0].Input.Contains("digestión"));
        Check("cinco-afirmaciones-de-una-ficha-no-se-pierden", answer.State == "answered" && answer.Claims!.Count >= 1, answer.State);
        Check("la-revision-de-muchas-afirmaciones-no-copia-extractos", model.Calls.Count > 1 && !model.Calls[1].Excerpts);

        model = new Model(3); await Ask(model, "para que sirve el solvara", Page);
        Check("con-pocas-afirmaciones-se-siguen-copiando", model.Calls[1].Excerpts);

        // Un párrafo demasiado largo para revisarlo entero: por partes que caben, sin perder ni repetir ninguna.
        var large = Page + string.Concat(Enumerable.Repeat("Más texto de la misma ficha. ", 40));
        model = new Model(5); answer = await Ask(model, "para que sirve el solvara", large);
        var parts = model.Calls.Skip(1).TakeWhile(c => c.Excerpts).ToList();
        Check("un-parrafo-largo-se-revisa-por-partes", parts.Select(c => c.Claims).Take(2).SequenceEqual([3, 2]), string.Join(',', parts.Select(c => c.Claims)));
        Check("las-partes-se-juntan", answer.State == "answered", answer.State);
        model = new Model(5) { Reject = true }; answer = await Ask(model, "para que sirve el solvara", large);
        Check("sin-respaldo-en-ninguna-parte-no-hay-respuesta", answer.State == "unverified" && answer.Claims is { Count: 0 });
        model = new Model(5) { Rejected = "4" }; answer = await Ask(model, "para que sirve el solvara", large);
        Check("lo-no-respaldado-se-quita-y-el-resto-queda", answer.Claims is { Count: > 0 } && answer.Claims.All(c => !c.Text.Contains("dato 4")), answer.State);
        // Con sitio para todos los extractos no cambia nada.
        model = new Model(5); await Ask(model, "para que sirve el solvara", large, tokens: 2048, provider: "openai-compatible");
        Check("un-modelo-con-mas-espacio-revisa-de-una-vez", model.Calls[1] is { Excerpts: true, Claims: 5 });

        // El revisor copia solo el precio, que es más corto que cualquier extracto: se cita con el texto que lo rodea.
        var priced = large + "Bote de 300 g a $575 00 y sobre a $50 00. " + string.Concat(Enumerable.Repeat("Última parte de la ficha. ", 40));
        model = new Model(0) { Drafts = [("Solvara cuesta $575.00.", "C1.1")], Evidence = "$575 00" };
        answer = await Ask(model, "precio de solvara", priced);
        Check("un-precio-basta-como-extracto", answer.Claims is [{ Quote: var quote }] && quote.Contains("Bote de 300 g a $575 00") && priced.Contains(quote) && quote.Length <= 1024, answer.State);
        model = new Model(0) { Drafts = [("Solvara cuesta $999.00.", "C1.1")], Evidence = "$999 00" };
        Check("un-precio-que-no-esta-en-la-ficha-no", (await Ask(model, "precio de solvara", priced)).Claims is { Count: 0 });
        model = new Model(0) { Drafts = [("Solvara cuesta poco.", "C1.1")], Evidence = "ficha" };
        Check("una-palabra-suelta-no-es-un-dato", (await Ask(model, "precio de solvara", priced)).Claims is { Count: 0 });

        // «Para qué sirve» pide el efecto, no la composición. Si la ficha no dice ninguno no se pide: el modelo lo inventaría.
        async Task<bool> Purpose(string question, string text) { var asked = new Model(1); await Ask(asked, question, text); return asked.Calls[0].Instructions.Contains("para qué sirve algo", StringComparison.Ordinal); }
        Check("para-que-sirve-pide-el-efecto", await Purpose("para que sirve el solvara", Page) && await Purpose("¿Qué beneficios tiene Solvara?", Page));
        Check("sin-efecto-en-la-ficha-no-se-pide", !await Purpose("para que sirve el solvara", "SOLVARA® Bebida en polvo. Contiene 28 sobres de 5 g cada uno."));
        Check("otra-pregunta-no-lo-pide", !await Purpose("ingredientes del solvara", Page));

        // Dos productos preguntados: ninguna afirmación puede dar a uno lo que solo dice la ficha del otro.
        const string other = "PERLANA™ Crema para manos con manteca de karité.";
        model = new Model(0) { Drafts = [("Solvara favorece la digestión.", "C1.1"), ("Perlana es una crema con manteca de karité.", "C2.1"), ("Solvara y Perlana llevan romero verde.", "C1.1")] };
        answer = await Ask(model, "diferencia entre solvara y perlana", Page, second: other, names: ["perlana", "solvara"]);
        Check("comparar-no-mezcla-los-productos", answer is { State: "partial", Claims.Count: 2 } && answer.Claims.All(c => !c.Text.Contains("romero")), answer.State + " " + answer.Claims?.Count);
        model = new Model(0) { Drafts = [("Solvara y Perlana llevan romero verde.", "C1.1")] };
        answer = await Ask(model, "diferencia entre solvara y perlana", Page, second: other, names: ["perlana", "solvara"]);
        Check("si-solo-hay-mezcla-no-hay-respuesta", answer.State == "unverified" && model.Calls.Count == 1);
        model = new Model(0) { Drafts = [("Solvara y Perlana son productos.", "C1.1")] };
        answer = await Ask(model, "diferencia entre solvara y perlana", Page + " Combina con Perlana.", second: other, names: ["perlana", "solvara"]);
        Check("si-la-ficha-nombra-a-los-dos-se-conserva", answer.Claims is { Count: 1 });
    }

    internal static void Amounts(Action<string, bool, string> check)
    {
        void Check(string name, string text, params string[] expected) => check(name, AnswerAmounts.In(text).SequenceEqual(expected), string.Join(' ', AnswerAmounts.In(text)));
        Check("precios-con-centavos-separados", "Sin azúcar $610 00 $650 00", "$610.00", "$650.00");
        Check("precios-con-miles-y-otras-formas", "$1,320 00, €45,50 y $ 89", "$1,320.00", "€45.50", "$89.00");
        Check("el-mismo-precio-cuenta-una-vez", "$470.00 ... $470 00", "$470.00");
        Check("las-variables-no-son-precios", "echo $1 $2 $nombre");
        SearchResult Result(string answer, string page) => new("synthesis", "Answered", "", null, [new("r", "e1", "s", "guia.md", "v", null, 0, 1, page, null)],
            Answer: answer, Claims: [new(answer, "e1", "$650 00")]);
        var noted = AnswerAmounts.Note(Result("Solvara cuesta $650.00.", "SOLVARA $610 00 $650 00")).Answer!;
        check("varios-precios-se-avisa", noted.StartsWith("Solvara cuesta $650.00.\n\nNota:", StringComparison.Ordinal) && noted.Contains("$610.00, $650.00"), noted);
        check("un-solo-precio-no-se-avisa", AnswerAmounts.Note(Result("Solvara cuesta $650.00.", "SOLVARA $650 00")).Answer == "Solvara cuesta $650.00.", "");
        check("sin-precio-en-la-respuesta-no-se-avisa", AnswerAmounts.Note(Result("Solvara es una bebida.", "SOLVARA $610 00 $650 00")).Answer == "Solvara es una bebida.", "");
    }

    internal static void Names(Func<string, List<string>?, DocumentHybridReport> report, Action<string, bool, string> check)
    {
        void Check(string name, string query, List<string>? names, string expected) =>
            check(name, DocumentGeneration.AskedQuestion(report(query, names)) == expected, DocumentGeneration.AskedQuestion(report(query, names)));
        Check("un-nombre-solo-pregunta-que-es", "solvara", ["solvara"], "¿Qué es solvara?");
        Check("un-nombre-con-signos-tambien", " ¿Solvara? ", ["solvara"], "¿Qué es Solvara?");
        Check("una-pregunta-no-se-toca", "¿Cuánto cuesta Solvara?", ["solvara"], "¿Cuánto cuesta Solvara?");
        Check("una-palabra-que-no-es-nombre-no-se-toca", "vitaminas", null, "vitaminas");
        Check("dos-nombres-no-se-tocan", "solvara perlana", ["solvara", "perlana"], "solvara perlana");
    }

    internal static async Task<DocumentGeneration.Selection> Ask(Model model, string question, string text, int tokens = 512, string? provider = null,
        string? second = null, List<string>? names = null)
    {
        DocumentContextCitation Cite(string id, string passage)
        {
            var location = new EvidenceLocation(0, Encoding.UTF8.GetByteCount(passage), null); var hash = Wire.Hash(passage);
            var evidence = new EvidenceRecord(Wire.Hash("ficha-" + id), "fuente", "version", "perfil", 1, id + ".md", hash, location, Support.Extraido, "Ficha ficticia", "ficha", DateTimeOffset.UnixEpoch, null, null, null, false);
            return new(new("corpus", "fuente", "version", "perfil", 1, true), new(id, "corpus", "recurso-" + id, id + ".md", new("segmento-" + id, 1, passage, location, hash, evidence.Id), true, [1]), evidence);
        }
        List<DocumentContextCitation> citations = second is null ? [Cite("C1", text)] : [Cite("C1", text), Cite("C2", second)];
        var input = JsonSerializer.Serialize(new { question, passages = citations.ToDictionary(c => c.Fragment.CitationId + ".1", c => c.Fragment.Segment.Text) },
            new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        using var generation = new DocumentGeneration(new("http://127.0.0.1:1", "ficticio:latest", new string('a', 64), MaxOutputTokens: tokens, MaxPromptUtf8Bytes: 32768) { Provider = provider },
            DocumentAnswerStyle.Synthesis, () => model);
        return (await generation.SelectAsync(new(input, citations, Encoding.UTF8.GetByteCount(input), 32768) { Names = names }, question, false, default)).Choice;
    }

    internal sealed record Call(string Input, bool Excerpts, int Claims, string Instructions = "");
    internal sealed class Model(int claims) : IDocumentChatTransport
    {
        internal List<Call> Calls { get; } = [];
        internal bool Reject { get; init; }
        internal string Rejected { get; init; } = "";
        internal string? Refused { get; init; }
        internal string Evidence { get; init; } = Fact;
        internal (string Text, string Citation)[]? Drafts { get; init; }
        public Task<T> RunAsync<T>(Func<DocumentChat, CancellationToken, Task<T>> operation, CancellationToken cancellation) => operation((instructions, input, format, _) => Task.FromResult(Reply(instructions, input, format)), cancellation);
        private string Reply(string instructions, string input, JsonElement format)
        {
            using var json = JsonDocument.Parse(input); var root = json.RootElement; var fields = format.GetProperty("properties");
            if (!root.TryGetProperty("claims", out var proposed))
            {
                Calls.Add(new(input, false, 0, instructions));
                return root.TryGetProperty("previous", out _) ? "{\"state\":\"insufficient\",\"claims\":[]}"
                    : Drafts is { } drafts ? Wire.Encode(new { state = "answered", claims = drafts.Select(d => new { text = d.Text, citation = d.Citation }) })
                    : Wire.Encode(new { state = "answered", claims = Enumerable.Range(1, claims).Select(i => new { text = $"{Fact} (dato {i})", citation = "C1.1" }) });
            }
            var items = proposed.EnumerateArray().ToList();
            var excerpts = fields.GetProperty("supported").GetProperty("items").GetProperty("type").GetString() == "object";
            Calls.Add(new(input, excerpts, items.Count));
            var ids = items.Where(i => !Reject && (Refused is null || !i.GetProperty("text").GetString()!.Contains(Refused, StringComparison.OrdinalIgnoreCase)) && (Rejected.Length == 0 || !i.GetProperty("text").GetString()!.Contains("dato " + Rejected))).Select(i => i.GetProperty("id").GetInt32()).ToList();
            if (fields.TryGetProperty("relevant", out _)) return Wire.Encode(new { supported = ids, relevant = ids, complete = ids.Count > 0 });
            var coverage = ids.Count > 0 ? "complete" : "none";
            return excerpts ? Wire.Encode(new { supported = ids.Select(id => new { id, evidence = items.Single(i => i.GetProperty("id").GetInt32() == id).GetProperty("whole").GetBoolean() ? "" : Evidence }), coverage }) : Wire.Encode(new { supported = ids, coverage });
        }
        public void Dispose() { }
    }
}
