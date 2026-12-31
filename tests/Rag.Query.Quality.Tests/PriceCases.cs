using Rag.Core;
using Rag.Web;

/// <summary>
/// El precio de la respuesta es el del documento: sin una unidad que el documento no le pone y con punto antes de los centavos.
/// Fallo visto con un modelo real: juntaba el precio de la caja con «10 kcal por porción». Catálogo ficticio.
/// </summary>
internal static class PriceCases
{
    private const string Card = "SOLVARA®\nContiene 30 Cápsulas\nSIN AZÚCAR\n10 KCAL POR PORCIÓN\nTip de consumo: 1 cápsula al día, junto con tus alimentos\n$520 00";

    internal static void Run(Action<string, bool, string> check)
    {
        void Same(string name, string source, params (string Text, string Expected)[] cases)
        {
            var wrong = cases.Select(c => (c.Expected, Got: DocumentPrices.AsWritten(c.Text, source))).Where(c => c.Got != c.Expected).ToList();
            check(name, wrong.Count == 0, string.Join(" | ", wrong.Select(c => $"«{c.Got}» en vez de «{c.Expected}»")));
        }
        void Kept(string name, string source, params string[] texts) => Same(name, source, [.. texts.Select(t => (t, t))]);

        Same("la-unidad-de-las-calorias-no-es-la-del-precio", Card, ("Solvara cuesta $520 00 por porción.", "Solvara cuesta $520.00."), ("Solvara cuesta $520.00 por cada porción.", "Solvara cuesta $520.00."));
        Same("ni-la-de-la-toma-ni-la-del-envase", Card, ("Solvara cuesta $520 por cápsula.", "Solvara cuesta $520."), ("Cuesta $520.00 al día y trae 30 cápsulas.", "Cuesta $520.00 y trae 30 cápsulas."), ("Cuesta 520 pesos cada cápsula.", "Cuesta 520 pesos."));
        Same("con-la-medida-de-la-porcion", Card + "\nPorción: 2 g", ("Solvara cuesta $520 00 por porción de 2 g.", "Solvara cuesta $520.00."), ("Solvara (cuesta $520 00 por porción).", "Solvara (cuesta $520.00)."), ("Solvara cuesta $520 00 (por porción).", "Solvara cuesta $520.00."));
        Same("delante-del-precio", Card, ("El precio por porción de Solvara es de $520 00.", "El precio de Solvara es de $520.00."));
        Same("en-la-misma-linea-que-el-envase", "| Solvara | 30 cápsulas | $520 |", ("Solvara cuesta $520 por cápsula.", "Solvara cuesta $520."));
        Same("en-ingles", "SOLVARA\n10 kcal per serving\n$52.00", ("Solvara costs $52.00 per serving.", "Solvara costs $52.00."));

        // La persona pregunta por la unidad: el precio sigue siendo el del producto.
        Same("la-unidad-como-sujeto", Card, ("Cada cápsula de Solvara cuesta $520 00.", "Solvara cuesta $520.00."), ("Una porción de la bebida Solvara cuesta $520.00.", "La bebida Solvara cuesta $520.00."), ("El sobre de Solvara tiene un precio de $520.", "Solvara tiene un precio de $520."),
            ("Cada cápsula cuesta $520.00.", "Cuesta $520.00."), ("El precio de cada cápsula de Solvara es de $520.00.", "El precio de Solvara es de $520.00."), ("El costo del sobre es $520.00.", "El costo es $520.00."), ("Solvara trae 30 cápsulas y cada cápsula cuesta $520.00.", "Solvara trae 30 cápsulas y cuesta $520.00."),
            ("Each capsule of Solvara costs $520.00.", "Solvara costs $520.00."));
        Kept("un-sujeto-que-no-lleva-precio", Card, "La dosis de Solvara es 1 cápsula y cuesta $520.00.", "Una cápsula de Solvara aporta 10 kcal.", "La caja de Solvara cuesta $520.00.");
        Kept("un-sujeto-con-su-precio", "Cada sobre cuesta $25.00 y la caja $200.00", "Cada sobre de Nubelia cuesta $25.00.", "El precio del sobre es $25.00.");
        string? Unpriced(string question, string answer = "Solvara cuesta $520.00.", string source = Card) => DocumentPrices.UnpricedUnit(question, [answer], source);
        check("se-avisa-si-falta-el-precio-por-unidad", Unpriced("¿Cuánto cuesta cada cápsula de Solvara?") == "cápsula" && Unpriced("¿Cuánto cuesta una porción de Solvara?") == "porción" && Unpriced("precio por sobre de Solvara") == "sobre"
            && Unpriced("¿Cuánto cuesta Solvara por porción?") == "porción", "");
        check("no-se-avisa-sin-motivo", Unpriced("¿Cuánto cuesta Solvara?") is null && Unpriced("¿Cuánto cuesta Solvara y cuál es la dosis?") is null && Unpriced("¿Cuánto cuesta cada cápsula?", "Solvara trae 30 cápsulas.") is null
            && Unpriced("¿Cuánto cuesta cada sobre?", source: "Cada sobre cuesta $25.00") is null, "");

        // Cuando el documento sí pone el precio por esa unidad, se queda como está.
        Kept("precio-por-sobre", "NUBELIA en polvo. Precio por sobre: $25.00", "Nubelia cuesta $25.00 por sobre.", "El precio por sobre es de $25.00.");
        Kept("precio-en-una-tabla", "| Producto | Precio por cápsula |\n|---|---|\n| Perlana | $17.00 |", "Perlana cuesta $17.00 por cápsula.");
        Kept("precio-partido-en-dos-lineas", "Perlana cuesta $17.00\npor cápsula si compras diez.", "Perlana cuesta $17.00 por cápsula.");
        Kept("la-unidad-encima-del-precio", "ZIR\nPor porción\n$17.00", "Zir cuesta $17.00 por porción.");
        Kept("una-unidad-suelta", "| 1 sobre | $25.00 |\n| 10 sobres | $200.00 |", "Cuesta $25.00 por sobre.");
        Kept("renta-diaria", "Renta diaria del equipo: $500.00", "La renta cuesta $500.00 al día.");
        Kept("en-otro-idioma", "Single dose: $25.00 per serving", "Cuesta $25.00 por porción.");
        Kept("lo-que-se-vende-no-se-toca", Card, "Solvara cuesta $520.00 por caja.", "Solvara y Zir cuestan $520.00 cada uno.", "Aporta 10 kcal por porción.", "Se toma 1 cápsula al día.", "Cuesta $520.00 por cápsula de aceite.");

        Same("los-centavos-llevan-punto", "SOLVARA $520 00\nZIR $1,320 00\nPERLANA $89 50\nNUBELIA $14 00", ("Solvara cuesta $520 00.", "Solvara cuesta $520.00."), ("Zir cuesta $1,320 00.", "Zir cuesta $1,320.00."),
            ("Perlana cuesta $89 50.", "Perlana cuesta $89.50."), ("Nubelia cuesta $14,00.", "Nubelia cuesta $14.00."), ("Cuestan $520 00, $1,320 00 y $14,00.", "Cuestan $520.00, $1,320.00 y $14.00."));
        Kept("lo-que-ya-esta-bien-no-cambia", "Solvara $1,320.00, Zir €14,00, Perlana $1.320,00", "Solvara cuesta $1,320.00.", "Zir cuesta €14,00.", "Perlana cuesta $1.320,00.", "Solvara cuesta $1,320.", "Nada cuesta.");
        Kept("dos-numeros-seguidos-no-son-centavos", "La caja de $20 trae sobres para 10 veces.", "Cuesta $20 10 veces.");
        Kept("el-codigo-no-se-toca", "echo $1 $20 00x", "Se usa `echo $1 $2`.", "Se usa 1,20 como valor.");
    }

    /// <summary>El modelo da bien el precio y cita otra página del mismo producto, que no lo trae: el revisor lo rechazaba.</summary>
    internal static async Task Citations(Action<string, bool, string> check)
    {
        const string facts = "Solvara favorece la hidratación.", other = "PERLANA® Crema para manos\n$310 00";
        async Task Goes(string name, string text, string first, string second, string? expected, params string[] names)
        {
            var answer = await WritingCases.Ask(new(0) { Drafts = [(text, "C2.1")] }, "¿Cuánto cuesta Solvara?", first, second: second, names: [.. names]);
            var got = answer.Claims is [{ } claim] ? claim.Citation + ": " + claim.Quote : "sin afirmación";
            check(name, expected is null ? answer.Claims is null or [] || !got.StartsWith("C1", StringComparison.Ordinal) : got.StartsWith("C1", StringComparison.Ordinal) && got.Contains(expected) && answer.Citations is ["C1"], got);
        }
        await Goes("el-precio-se-cita-donde-esta", "Solvara cuesta $520 00.", Card, facts, "$520 00", "solvara");
        await Goes("aunque-lo-escriba-de-otra-forma", "Cada cápsula de Solvara cuesta $520.", Card, facts, "$520 00", "solvara");
        await Goes("nunca-en-la-ficha-de-otro-producto", "Solvara cuesta $310 00.", other, facts, null, "solvara");
        await Goes("si-la-cita-ya-lo-trae-no-se-mueve", "Solvara cuesta $520 00.", Card, "Solvara en oferta\n$520 00", null, "solvara");
        await Goes("sin-saber-el-producto-no-se-mueve", "Cuesta $520 00.", Card, facts, null, "solvara");
        await Goes("una-cifra-que-nadie-da-no-se-mueve", "Solvara cuesta $999 00.", Card, facts, null, "solvara");
        await Goes("lo-que-no-es-un-precio-no-se-mueve", "Solvara trae 30 cápsulas.", Card, facts, null, "solvara");
    }

    /// <summary>Con el modelo simulado que comete el fallo, por el mismo camino que usa Preguntar.</summary>
    internal static async Task Answer(string root, IDocumentEmbeddings embeddings, Action<string, bool, string> check)
    {
        var input = Path.Combine(root, "fichas-precio"); Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "solvara.txt"), Card);
        var workspace = new Workspace(Path.Combine(root, "precio"));
        workspace.RegisterIndexedDocumentLibrary("precio", input);
        await workspace.SyncDocumentLibraryAsync("precio", input, embeddings, maxDocuments: 10);
        var model = new WritingCases.Model(0) { Drafts = [("Solvara cuesta $520 00 por porción.", "C1.1"), ("Solvara cuesta $520 00.", "C1.1")] };
        using var generation = new DocumentGeneration(new("http://127.0.0.1:1", "ficticio:latest", new string('a', 64), MaxOutputTokens: 512, MaxPromptUtf8Bytes: 32768), DocumentAnswerStyle.Synthesis, () => model);
        var spec = new DocumentHybridContextSpec(new("¿Cuánto cuesta Solvara?", DocumentHybridMode.Hybrid, Match: "any", TopK: 3) { TermRanking = InformativeRanking.Version, FocusTerms = true });
        var answer = (await workspace.AnswerDocumentLibraryAsync("precio", spec, embeddings, generation)).Answer!;
        check("la-respuesta-lleva-el-precio-del-documento", answer.Answer == "Solvara cuesta $520.00." && answer.Claims is [{ Text: "Solvara cuesta $520.00." }], answer.Answer);
        check("sin-pedir-la-unidad-no-hay-aviso", answer.UnpricedUnit is null, "");
        model = new WritingCases.Model(0) { Drafts = [("Cada cápsula de Solvara cuesta $520 00.", "C1.1")] };
        using var other = new DocumentGeneration(new("http://127.0.0.1:1", "ficticio:latest", new string('a', 64), MaxOutputTokens: 512, MaxPromptUtf8Bytes: 32768), DocumentAnswerStyle.Synthesis, () => model);
        var asked = (await workspace.AnswerDocumentLibraryAsync("precio", spec with { Search = spec.Search with { Query = "¿Cuánto cuesta cada cápsula de Solvara?" } }, embeddings, other)).Answer!;
        check("si-la-pide-se-da-el-del-producto-y-se-avisa", asked is { Answer: "Solvara cuesta $520.00.", UnpricedUnit: "cápsula" }, asked.Answer + " " + asked.UnpricedUnit);
        // El revisor real rechaza a veces «cada cápsula cuesta $520», con razón: la frase se corrige antes de que la lea.
        model = new WritingCases.Model(0) { Drafts = [("Cada cápsula de Solvara cuesta $520 00.", "C1.1")], Refused = "cápsula de Solvara" };
        using var strict = new DocumentGeneration(new("http://127.0.0.1:1", "ficticio:latest", new string('a', 64), MaxOutputTokens: 512, MaxPromptUtf8Bytes: 32768), DocumentAnswerStyle.Synthesis, () => model);
        var kept = (await workspace.AnswerDocumentLibraryAsync("precio", spec with { Search = spec.Search with { Query = "¿Cuánto cuesta cada cápsula de Solvara?" } }, embeddings, strict)).Answer!;
        check("un-revisor-estricto-no-deja-sin-respuesta", kept is { Answer: "Solvara cuesta $520.00.", UnpricedUnit: "cápsula" }, kept.Answer);
        check("el-revisor-lee-los-centavos-del-documento", model.Calls.Where(c => c.Claims > 0).ToList() is { Count: > 0 } reviews && reviews.All(c => c.Input.Contains("Solvara cuesta $520 00.")), string.Join(" | ", model.Calls.Select(c => c.Input)));
        var noted = AnswerAmounts.Note(new("synthesis", "Answered", "", null, [], Answer: asked.Answer, Claims: [new(asked.Answer, "e1", "$520 00")]) { UnpricedUnit = asked.UnpricedUnit }).Answer!;
        check("el-aviso-se-lee-en-la-respuesta", noted.StartsWith("Solvara cuesta $520.00.\n\nNota:", StringComparison.Ordinal) && noted.Contains("«cápsula»"), noted);
        check("la-cita-queda-como-en-el-documento", answer.Claims is [{ Quote: var quote }] && Card.ReplaceLineEndings(" ").Contains(quote.Trim()) && quote.Contains("$520 00"), answer.Claims?.FirstOrDefault()?.Quote ?? "");
    }
}
