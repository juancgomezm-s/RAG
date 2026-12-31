using System.Text.Json;
using Rag.Core;
using Rag.Web;

/// <summary>
/// La persona pregunta «huesos» y el documento escribe «óseo»; o pregunta si un producto cura algo de lo que su ficha no habla.
/// </summary>
internal static class SubjectCases
{
    private static readonly string[] Pages =
    [
        "SOLVARA® Suplemento en polvo\nEl calcio favorece el mantenimiento del sistema óseo.\nContiene 30 sobres\n$520 00",
        "PERLANA® Suplemento en cápsulas\nLa melisa puede favorecer los ciclos de sueño.\nContiene 30 cápsulas\n$310 00",
        "NUBELIA® Suplemento en gomitas\nEl magnesio favorece al sistema muscular.\nContiene 45 gomitas\n$280 00",
        "ZIR® Bebida de uva\nPuede aportar una sensación de frescura.\nContiene 200 ml\n$50 00",
        "TARSIA® Crema para manos\nAyuda a suavizar la piel con aceite de hueso de mamey.\n$150 00",
        "LUMEA® Champú de romero\nDeja el cabello con brillo y sin residuos.\n$190 00",
        "ORBINA® Té de manzanilla\nUna bebida caliente para acompañar la tarde.\n$95 00",
        "DELFIA® Jabón de avena\nLimpia la piel sin resecarla.\n$60 00"
    ];

    internal static void Words(Action<string, bool, string> check)
    {
        void Check(string name, bool pass, string detail = "") => check(name, pass, detail);
        bool Same(string asked, string text) => DocumentWordForms.Saying(text, asked) is not null;
        Check("huesos-es-oseo", Same("huesos", "mantenimiento del sistema óseo") && Same("hueso", "masa OSEA") && Same("Huesos", "tejidos óseos"));
        Check("musculos-y-articulaciones", Same("músculos", "sistema muscular") && Same("musculos", "fibras musculares") && Same("articulaciones", "bienestar articular"));
        Check("solo-palabras-enteras", !Same("huesos", "roseo museo") && !Same("vista", "audiovisuales") && !Same("huesos", "sistema muscular"));
        Check("lo-que-no-esta-en-la-lista-no-tiene-otra-forma", !Same("varicela", "sistema óseo") && DocumentWordForms.For("solvara").Count == 0 && DocumentWordForms.For("dolor de huesos").Count == 0);
        Check("cada-forma-se-busca-con-y-sin-acento", DocumentWordForms.For("huesos") is { Count: <= 32 } forms && forms.Contains("óseo") && forms.Contains("oseo") && forms.Contains("óseas"));

        Check("se-dice-con-su-nombre", DocumentWordForms.Saying("favorece el sistema óseo.", "huesos") == "sistema óseo" && DocumentWordForms.Saying("los ciclos de sueño", "insomnio") == "ciclos de sueño"
            && DocumentWordForms.Saying("nervioso e inmunológico", "defensas") == "inmunológico" && DocumentWordForms.Saying("sistema óseo", "piel") is null);
        Check("la-pregunta-con-las-palabras-del-documento", DocumentWordForms.AskedAs("¿Solvara ayuda a los huesos?", "huesos", ["sistema óseo", "SISTEMA ÓSEO"]) == "¿Solvara ayuda a sistema óseo?"
            && DocumentWordForms.AskedAs("algo para el dolor de muelas", "dolor de muelas", ["una frase larga que no nombra solo eso"]) == "algo para el dolor de muelas" && DocumentWordForms.AskedAs("¿Ayuda al corazón?", "corazón", ["cardiovascular", "coronario", "cardíaco"]) == "¿Ayuda al cardiovascular o coronario?");
        string? Effect(string question, params string[] names) => DocumentQuerySupport.EffectSubject(question, [.. names]);
        Check("lo-que-se-pregunta-si-hace", Effect("¿La Solvara cura la varicela?", "solvara") == "varicela" && Effect("¿Solvara sirve para el dolor de muelas?", "solvara") == "dolor de muelas"
            && Effect("¿Solvara ayuda a bajar el colesterol?", "solvara") == "colesterol" && Effect("Solvara es buena para las encías", "solvara") == "encías", Effect("¿Solvara sirve para el dolor de muelas?", "solvara") ?? "nada");
        Check("solo-lo-primero-de-una-lista", Effect("¿Solvara ayuda a la vista y a los huesos?", "solvara") == "vista", Effect("¿Solvara ayuda a la vista y a los huesos?", "solvara") ?? "nada");
        Check("un-sustantivo-no-es-un-verbo", Effect("¿Cómo se pide la baja de Solvara?", "solvara") is null && Effect("¿Cuánto cuesta el envase de Solvara?", "solvara") is null && Effect("¿Para qué sirve Solvara?", "solvara") is null);
        Check("el-nombre-no-es-lo-preguntado", Effect("¿Qué tema trata Solvara?", "solvara") is null);
    }

    /// <summary>Por el mismo camino que usa Preguntar, con el modelo simulado.</summary>
    internal static async Task Answer(string root, IDocumentEmbeddings embeddings, Action<string, bool, string> check)
    {
        void Check(string name, bool pass, string detail = "") => check(name, pass, detail);
        var input = Path.Combine(root, "fichas-tema"); Directory.CreateDirectory(input);
        for (var i = 0; i < Pages.Length; i++) File.WriteAllText(Path.Combine(input, $"ficha-{i + 1}.txt"), Pages[i]);
        // La misma pregunta por los dos buscadores: el del índice y el que recorre los documentos en memoria.
        var indexed = new Workspace(Path.Combine(root, "tema-indice")); indexed.RegisterIndexedDocumentLibrary("tema", input);
        await indexed.SyncDocumentLibraryAsync("tema", input, embeddings, maxDocuments: 20);
        var external = new Workspace(Path.Combine(root, "tema-memoria")); external.Initialize(); external.CreateExternalIndexDocumentLibrary("tema", input);
        while ((await external.SyncDocumentLibraryAsync("tema", input, embeddings, maxDocuments: 8)).Outcome == LibrarySyncOutcome.Pending) { }
        async Task<(DocumentAnswerReport Answer, DocumentHybridReport Search, Model Model)> Ask(Workspace workspace, string question, Model model)
        {
            using var generation = new DocumentGeneration(new("http://127.0.0.1:1", "ficticio:latest", new string('a', 64), MaxOutputTokens: 512, MaxPromptUtf8Bytes: 32768), DocumentAnswerStyle.Synthesis, () => model);
            var spec = new DocumentHybridContextSpec(new(question, DocumentHybridMode.Hybrid, Match: "any", TopK: 3) { TermRanking = InformativeRanking.Version, FocusTerms = true });
            var result = await workspace.AnswerDocumentLibraryAsync("tema", spec, embeddings, generation);
            return (result.Answer!, result.Context!.Search, model);
        }
        foreach (var (name, workspace) in new[] { ("indice", indexed), ("memoria", external) })
        {
            // Los vectores son iguales para todas: sin la otra forma de la palabra, la ficha 3 no se distingue.
            var (answer, search, model) = await Ask(workspace, "¿Qué producto ayuda a los músculos?", new() { Text = "El magnesio de NUBELIA favorece al sistema muscular." });
            Check("la-otra-forma-encuentra-la-ficha-" + name, search.Hits.Any(h => h.Segment.Text.Contains("NUBELIA")) && answer.Answer.Contains("NUBELIA"), string.Join(" / ", search.Hits.Select(h => h.Segment.Text[..8])) + " → " + answer.Answer);
            Check("y-solo-se-escribe-con-ella-" + name, model.Written is { } written && written.Contains("NUBELIA") && !written.Contains("SOLVARA") && written.Contains("¿Qué producto ayuda a sistema muscular?") && !model.Asked.Contains("text"), string.Join(',', model.Asked));
            Check("se-sigue-avisando-" + name, answer.AbsentSubject == "músculos" && search.TermWeights!.Single(w => w.Term == "músculos") is { Passages: 1, Related: true }, answer.AbsentSubject ?? "");
            // «hueso» sí está en una ficha: entonces manda la palabra escrita, como hasta ahora.
            var (_, exact, _) = await Ask(workspace, "aceite de hueso", new() { Text = "x" });
            Check("si-la-palabra-esta-no-se-cambia-" + name, exact.TermWeights!.Single(w => w.Term == "hueso") is { Passages: 1, Related: false } && exact.Hits[0].Segment.Text.Contains("TARSIA"));

            // La ficha existe y no habla de ello: no se escribe nada, aunque el modelo esté dispuesto.
            (answer, search, model) = await Ask(workspace, "algo para la varicela", new() { Text = "El calcio de SOLVARA favorece el mantenimiento del sistema óseo." });
            Check("sin-nombre-tampoco-si-ninguna-habla-de-ello-" + name, answer.Status == DocumentAnswerStatus.InsufficientEvidence && model.Written is null && model.Asked.Count(a => a == "text") == search.Hits.Count && answer is { AbsentSubject: "varicela", AbsentFrom: null }, string.Join(',', model.Asked));
            var claim = "El calcio de SOLVARA favorece el mantenimiento del sistema óseo.";
            (answer, _, model) = await Ask(workspace, "¿La Solvara cura la varicela?", new() { Text = claim });
            Check("una-ficha-que-no-habla-de-ello-no-responde-" + name, answer.Status == DocumentAnswerStatus.InsufficientEvidence && model.Written is null && answer is { AbsentSubject: "varicela", AbsentFrom: "Solvara" }, answer.Answer + " " + answer.AbsentFrom);
            (answer, _, _) = await Ask(workspace, "¿La Solvara cura la varicela?", new() { Text = claim, Quote = "sistema inmunitario" });
            Check("un-si-con-palabras-que-no-estan-no-vale-" + name, answer.Status == DocumentAnswerStatus.InsufficientEvidence, answer.Answer);
            (answer, _, model) = await Ask(workspace, "¿La Solvara sirve para la osamenta?", new() { Text = claim, Quote = "sistema óseo" });
            Check("con-sus-palabras-si-" + name, answer.Answer == claim && answer is { AbsentSubject: "osamenta", AbsentFrom: "Solvara" } && model.Written!.Contains("¿La Solvara sirve para sistema óseo?"), answer.Answer);
            (answer, _, model) = await Ask(workspace, "¿La Solvara ayuda a los huesos?", new() { Text = claim });
            Check("la-otra-forma-no-gasta-una-pregunta-" + name, answer.Answer == claim && !model.Asked.Contains("text"), string.Join(',', model.Asked));
            (answer, _, model) = await Ask(workspace, "¿Cuánto cuesta el envase de Solvara?", new() { Text = "SOLVARA cuesta $520 00." });
            Check("un-precio-no-pasa-por-aqui-" + name, answer.Answer == "SOLVARA cuesta $520.00." && !model.Asked.Contains("text"), answer.Answer);
        }
        SearchResult Shown(string? text, string? from) => new("synthesis", text is null ? "PartialMatches" : "Partial", "antes", null, [new("r", "e", "s", "guia.md", "v", null, 0, 1, "SOLVARA", null)], Answer: text) { AbsentSubject = "varicela", AbsentFrom = from };
        Check("se-dice-de-que-producto-no-lo-dicen", LocalWorkbench.NoteAbsentSubject(Shown(null, "Solvara")).Message.StartsWith("No encontré «varicela» en lo que los documentos dicen de Solvara."));
        Check("y-tambien-en-la-nota", LocalWorkbench.NoteAbsentSubject(Shown("x", "Solvara")).Answer!.Contains("Nota: los pasajes citados no dicen «varicela» con esa palabra."));
    }

    /// <summary>Escribe siempre <see cref="Text"/> con el primer pasaje que nombra su producto. <see cref="Quote"/> es lo que copia al preguntarle si un texto habla del tema.</summary>
    private sealed class Model : IDocumentChatTransport
    {
        internal string Text { get; init; } = "";
        internal string? Quote { get; init; }
        internal string? Written { get; private set; }
        internal List<string> Asked { get; } = [];
        public Task<T> RunAsync<T>(Func<DocumentChat, CancellationToken, Task<T>> operation, CancellationToken cancellation) => operation((_, input, format, _) => Task.FromResult(Reply(input, format)), cancellation);
        private string Reply(string input, JsonElement format)
        {
            using var json = JsonDocument.Parse(input); var root = json.RootElement; var fields = format.GetProperty("properties");
            if (root.TryGetProperty("text", out _)) { Asked.Add("text"); return Wire.Encode(new { quote = Quote ?? "", mentions = Quote is not null }); }
            if (root.TryGetProperty("subject", out _)) { Asked.Add("means"); return "{\"means\":\"lo preguntado\"}"; }
            if (root.TryGetProperty("claims", out var proposed))
            {
                var ids = proposed.EnumerateArray().Select(i => i.GetProperty("id").GetInt32()).ToList();
                return fields.TryGetProperty("relevant", out _) ? Wire.Encode(new { supported = ids, relevant = ids, complete = true })
                    : fields.GetProperty("supported").GetProperty("items").GetProperty("type").GetString() == "object"
                        ? Wire.Encode(new { supported = ids.Select(id => new { id, evidence = "" }), coverage = "complete" }) : Wire.Encode(new { supported = ids, coverage = "complete" });
            }
            if (root.TryGetProperty("previous", out _)) return "{\"state\":\"insufficient\",\"claims\":[]}";
            Asked.Add("write"); Written = input;
            var product = Text.Split(' ').FirstOrDefault(word => word.Length > 2 && word.All(char.IsUpper)) ?? "";
            var passage = root.GetProperty("passages").EnumerateObject().FirstOrDefault(p => p.Value.GetString()!.Contains(product + "®"));
            return passage.Value.ValueKind == JsonValueKind.Undefined ? "{\"state\":\"insufficient\",\"claims\":[]}" : Wire.Encode(new { state = "answered", claims = new[] { new { text = Text, citation = passage.Name } } });
        }
        public void Dispose() { }
    }
}
