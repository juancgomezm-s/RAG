using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

/// <summary>
/// Fallos vistos con un modelo real de 8.000 millones de parámetros, repetidos aquí con un catálogo ficticio y un modelo simulado:
/// lo que el modelo hace mal y lo que la aplicación hace con ello.
/// </summary>
internal static class AnswerCases
{
    private const string Whole = "Este producto no es un medicamento y su consumo es responsabilidad de quien lo recomienda y de quien lo usa. ";
    private static readonly string Page = "SOLVARA® Bebida en polvo. " + string.Concat(Enumerable.Repeat(Whole, 3)) + "El extracto de romero puede favorecer el sistema digestivo (7-9). Aplicar de 1 a 2 veces por semana. Sabor uva $520 00";

    internal static async Task Run(Action<string, bool, string> check)
    {
        void Check(string name, bool pass, string detail = "") => check(name, pass, detail);

        // «No se menciona» no es una respuesta. Junto a una buena, no la estropea.
        const string absent = "Solvara no tiene efectos secundarios mencionados en el documento proporcionado.";
        var answer = await Ask(new() { Drafts = [(absent, "C1.1")] }, "¿Qué efectos secundarios tiene Solvara?", Page);
        Check("decir-que-no-se-menciona-no-es-responder", answer is { State: "insufficient", Claims.Count: 0 }, answer.State);
        answer = await Ask(new() { Drafts = [("Solvara cuesta $520 00.", "C1.1"), ("El precio al mayoreo no se especifica en los pasajes.", "C1.1")] }, "¿Cuánto cuesta Solvara?", Page);
        Check("lo-que-falta-no-estropea-lo-que-hay", answer is { State: "partial", Claims: [{ Text: "Solvara cuesta $520 00." }] }, answer.State);
        Check("una-condicion-no-es-una-ausencia", !DocumentLiteralSupport.OnlySaysItIsAbsent("Si no se especifica un límite, se usan 5 resultados.", "`limit` (default: 5)"));
        Check("lo-que-el-documento-dice-que-no-indica-se-conserva", !DocumentLiteralSupport.OnlySaysItIsAbsent("El fabricante no especifica la dosis.", "La dosis no se especifica en este prospecto."));
        Check("una-negacion-corriente-se-conserva", !DocumentLiteralSupport.OnlySaysItIsAbsent("Solvara no es un medicamento.", Whole));

        // El extracto del revisor no dice de quién es el precio: va con el nombre, para que la siguiente revisión pueda juzgarlo.
        var model = new Model { Drafts = [("Solvara cuesta $520 00.", "C1.1")], Evidence = "Sabor uva $520 00" };
        answer = await Ask(model, "¿Cuánto cuesta Solvara?", Page, names: ["solvara"]);
        Check("el-precio-se-revisa-junto-al-nombre", answer.Claims is [{ Quote: var priced }] && priced.StartsWith("SOLVARA") && priced.EndsWith("$520 00") && Page.Contains(priced), answer.Claims?.FirstOrDefault()?.Quote ?? "");

        // El revisor junta trozos o cambia una letra: se busca el texto real, y si no está, no vale.
        model = new Model { Drafts = [("Solvara se aplica una a dos veces por semana.", "C1.1")], Evidence = "Una a dos veces por semana" };
        answer = await Ask(model, "¿Cada cuánto se aplica Solvara?", Page);
        Check("un-extracto-mal-copiado-se-busca-en-el-texto", answer.Claims is [{ Quote: var bound }] && Page.Contains(bound) && bound.Contains("veces por semana"), answer.State);
        model = new Model { Drafts = [("Solvara cura la alergia estacional.", "C1.1")], Evidence = "Solvara cura la alergia" };
        Check("un-extracto-inventado-no-vale", (await Ask(model, "¿Para qué sirve Solvara?", Page)).Claims is { Count: 0 });
        model = new Model { Drafts = [("Solvara cuesta $999 00 en sabor uva.", "C1.1")], Evidence = "Sabor uva a solo $999 00" };
        Check("una-cifra-que-no-esta-no-vale", (await Ask(model, "¿Cuánto cuesta Solvara?", Page)).Claims is { Count: 0 });

        // El primer revisor rechaza algo casi literal: decide el segundo, que también puede decir que no.
        (string, string)[] literal = [("Solvara puede favorecer el sistema digestivo gracias al extracto de romero.", "C1.1")];
        answer = await Ask(new() { Drafts = literal, FirstRejects = true }, "¿Para qué sirve Solvara?", Page);
        Check("un-rechazo-de-algo-literal-se-vuelve-a-mirar", answer is { State: "partial", Claims.Count: 1 }, answer.State);
        Check("la-segunda-revision-sigue-mandando", (await Ask(new() { Drafts = literal, FirstRejects = true, SecondRejects = true }, "¿Para qué sirve Solvara?", Page)).Claims is { Count: 0 });
        Check("lo-que-no-es-literal-sigue-rechazado", (await Ask(new() { Drafts = [("Solvara mejora la concentración y el descanso nocturno.", "C1.1")], FirstRejects = true }, "¿Para qué sirve Solvara?", Page)).Claims is { Count: 0 });
        Check("una-negacion-no-se-rescata", (await Ask(new() { Drafts = [("Solvara no puede favorecer el sistema digestivo ni con extracto de romero.", "C1.1")], FirstRejects = true }, "¿Para qué sirve Solvara?", Page)).Claims is { Count: 0 });

        // Una afirmación mal citada no se lleva a las demás.
        answer = await Ask(new() { Drafts = [("Solvara es una bebida en polvo.", "C1.1"), ("Solvara y otra son distintas.", "C1.1,C2.1")] }, "¿Qué tipo de producto es Solvara?", Page);
        Check("una-cita-doble-solo-quita-esa-afirmacion", answer is { State: "partial", Claims.Count: 1 }, answer.State);
        Check("sin-ninguna-cita-valida-no-hay-respuesta", (await Ask(new() { Drafts = [("Solvara es una bebida.", "C9.1")] }, "¿Qué tipo de producto es Solvara?", Page)).State == "unverified");
        // Cita el título de la página en vez del texto que usó.
        answer = await Ask(new() { Drafts = [("Solvara puede favorecer el sistema digestivo.", "C1.1")], Evidence = "El extracto de romero puede favorecer el sistema digestivo" }, "¿Para qué sirve Solvara?", "## Página 4\n\n" + Page);
        Check("si-cita-el-titulo-se-revisa-el-texto-de-abajo", answer.Claims is [{ Quote: var below }] && below.Contains("sistema digestivo"), answer.State);
        answer = await Ask(new() { Drafts = [("Solvara cura la alergia estacional.", "C1.1")] }, "¿Para qué sirve Solvara?", "## Página 4\n\n" + Page, second: "## Página 5\n\nCura la alergia estacional.");
        Check("nunca-con-el-texto-de-otro-pasaje", answer.Claims is null or [] || answer.Claims.All(c => !c.Quote.Contains("alergia")), answer.State);
        const string conditional = "Si la caja es pública, todos pueden ver su contenido. ";
        answer = await Ask(new() { Drafts = [("Una caja guarda documentos y videos.", "C1.1"), ("Todos pueden ver el contenido de la caja.", "C2.1")] }, "¿Qué guarda una caja?", "Una caja guarda documentos y videos.", second: conditional);
        Check("una-condicion-omitida-solo-quita-esa-afirmacion", answer.Claims is [{ Text: "Una caja guarda documentos y videos." }], answer.State);

        // El modelo se queda sin espacio a media lista: vale lo que terminó de escribir.
        const string cut = "{\"state\":\"answered\",\"claims\":[{\"text\":\"Solvara es una bebida en polvo.\",\"citation\":\"C1.1\"},{\"text\":\"Solvara contiene extr";
        answer = await Ask(new() { Cut = cut }, "¿Qué tipo de producto es Solvara?", Page);
        Check("una-respuesta-cortada-conserva-lo-completo", answer is { State: "partial", Claims: [{ Text: "Solvara es una bebida en polvo." }] }, answer.State);
        var rejected = false;
        try { await Ask(new() { Cut = "{\"state\":\"answered\",\"claims\":[{\"text\":\"Solvara" }, "¿Qué tipo de producto es Solvara?", Page); } catch (DocumentInferenceException) { rejected = true; }
        Check("cortada-sin-nada-completo-sigue-siendo-un-error", rejected && DocumentGeneration.WholeClaims("{\"state\":\"answered\",\"claims\":[]}") is null);

        // Un nombre técnico traducido no existe: se añade el que escribe el documento.
        const string role = "- A `Contributor` API key is required for any write operation (e.g., creating a resource).";
        Check("un-rol-traducido-lleva-su-nombre", DocumentLiteralSupport.WithExactNames("Se necesita el rol de Contribuyente.", role) == "Se necesita el rol de Contribuyente (`Contributor`).");
        Check("si-ya-lo-dice-no-se-repite", DocumentLiteralSupport.WithExactNames("Se necesita el rol Contributor.", role) == "Se necesita el rol Contributor.");
        Check("sin-traduccion-a-la-vista-no-se-toca", DocumentLiteralSupport.WithExactNames("Se necesita permiso de escritura.", role) == "Se necesita permiso de escritura.");

        Check("el-codigo-del-pasaje-no-se-ensena", DocumentLiteralSupport.WithoutPassageIds("El tinte mencionado en el pasaje C2.2 es sin amoníaco.") == "El tinte es sin amoníaco."
            && DocumentLiteralSupport.WithoutPassageIds("Según el pasaje C1, cuesta $5 (C1.2).") == "Cuesta $5." && DocumentLiteralSupport.WithoutPassageIds("Contiene vitamina C1.") == "Contiene vitamina C1."
            && DocumentLiteralSupport.WithoutPassageIds("El producto C3.2 contiene zinc.", "Contiene zinc") == "El producto contiene zinc." && DocumentLiteralSupport.WithoutPassageIds("Según C3.2, contiene zinc.") == "Contiene zinc."
            && DocumentLiteralSupport.WithoutPassageIds("El conector C3.2 lleva dos cables.", "Conector C3.2: dos cables") == "El conector C3.2 lleva dos cables.");

        // Dos productos piden una afirmación para cada uno; un nombre de dos palabras es un solo producto.
        model = new Model { Drafts = [("Solvara cuesta $520 00.", "C1.1"), ("Perlana cuesta $310 00.", "C2.1")] };
        answer = await Ask(model, "¿Cuánto cuestan Solvara y Perlana?", Page, second: "PERLANA® Suplemento $310 00", names: ["solvara", "perlana"]);
        Check("dos-productos-una-afirmacion-para-cada-uno", answer.Claims is { Count: 2 } && model.Instructions[0].Contains("La pregunta nombra varios elementos"), answer.State);
        model = new Model { Drafts = [("Solvara Bebida cuesta $520 00.", "C1.1")] };
        await Ask(model, "¿Cuánto cuesta Solvara Bebida?", Page, names: ["solvara", "bebida"]);
        Check("un-nombre-de-dos-palabras-es-uno", !model.Instructions[0].Contains("La pregunta nombra varios elementos"));

        // «¿Qué producto…?» no trae nombre: el recorte que lee el revisor llega hasta el que da la respuesta.
        var filler = string.Concat(Enumerable.Repeat("Texto de la ficha que no dice nada de esto. ", 7));
        model = new Model { Drafts = [("Perlana favorece los ciclos de sueño.", "C1.1")], Evidence = "La melisa favorece los ciclos de sueño." };
        await Ask(model, "¿Qué producto favorece los ciclos de sueño?", "PERLANA® Suplemento en cápsulas. " + filler + "La melisa favorece los ciclos de sueño. " + filler);
        Check("el-recorte-lleva-el-nombre-que-da-la-respuesta", model.Inputs[^1].Contains("PERLANA"), model.Inputs[^1]);

        // Seis frases de una misma página larga no caben juntas en la última revisión, que lleva la página en cada una.
        const int Budget = 8192;
        string LongPage(Func<int, string> line) => ("PERLANA Mate es la línea para pieles mixtas. " + string.Concat(Enumerable.Range(1, 6).Select(line)) + string.Concat(Enumerable.Repeat("Uso diario, día y noche, sobre la piel limpia. ", 20)))[..1000];
        // Dicho con otras palabras no hay una frase que recortar: se revisa por partes.
        string page = LongPage(i => $"Arruga {i}: menos visible. "), exact = LongPage(i => $"Con el uso continuo, reduce la señal número {i} de la piel cansada. ");
        var six = Enumerable.Range(1, 6).Select(i => ($"PERLANA Mate reduce la señal número {i} de la piel cansada.", "C1.1")).ToArray();
        Task<DocumentGeneration.Selection> AskPage(Model asked, int budget = Budget, string? text = null) => Ask(asked, "Describe Perlana-Mate", text ?? page, budget: budget);
        model = new Model { Drafts = six };
        answer = await AskPage(model);
        Check("seis-frases-de-una-pagina-larga-no-se-pierden", answer.State == "answered" && answer.Claims!.Select(c => c.Text).SequenceEqual(six.Select(c => c.Item1)) && model.Last.SequenceEqual([3, 3]), answer.State + " " + string.Join(',', model.Last));
        Check("ninguna-llamada-pasa-del-limite", model.Bytes.Max() <= Budget && model.Bytes.Max() > Budget / 2, model.Bytes.Max().ToString());
        model = new Model { Drafts = six };
        answer = await AskPage(model, text: exact);
        Check("con-la-frase-exacta-caben-juntas", model.Last.SequenceEqual([6]) && answer.Claims!.Count == 6 && model.Bytes.Max() <= Budget, string.Join(',', model.Last));
        Check("y-la-frase-va-entera-con-su-condicion", answer.Claims!.Select((c, i) => (c.Quote, i)).All(x => x.Quote.Contains($"Con el uso continuo, reduce la señal número {x.i + 1} de la piel cansada.") && x.Quote.Length <= 400 && exact.Contains(x.Quote)), answer.Claims![^1].Quote);
        model = new Model { Drafts = six };
        await AskPage(model, 32768);
        Check("si-caben-se-revisan-juntas", model.Last.SequenceEqual([6]), string.Join(',', model.Last));
        model = new Model { Drafts = six, Rejects = "número 5" };
        answer = await AskPage(model);
        Check("una-parte-rechaza-solo-la-suya", answer.Claims!.Count == 5 && !answer.Claims.Any(c => c.Text.Contains("número 5")), answer.State);
        model = new Model { Drafts = six, Breaks = "número 5" };
        answer = await AskPage(model);
        Check("una-parte-sin-revisar-no-se-publica", answer.State == "partial" && answer.Claims!.Select(c => c.Text).SequenceEqual(six.Take(3).Select(c => c.Item1)), answer.State + " " + answer.Claims?.Count);
        answer = await AskPage(new Model { Drafts = six, SecondRejects = true });
        Check("si-todas-las-partes-rechazan-no-hay-respuesta", answer.State == "unverified" && answer.Claims!.Count == 0, answer.State);

        const string List = "ʯ Limpia la piel sin secarla y sin dejar tirantez ʯ Controla el brillo de la cara durante el día ʯ Con el uso continuo ayuda a cerrar los poros abiertos ʯ Vitamina C 20 mg";
        Check("de-una-lista-sale-su-linea-entera", DocumentLiteralSupport.Sentences("Perlana ayuda a cerrar los poros abiertos.", List, 100) == "ʯ Con el uso continuo ayuda a cerrar los poros abiertos"
            && DocumentLiteralSupport.Sentences("Perlana elimina las arrugas profundas del cuello.", List, 100) is null && DocumentLiteralSupport.Sentences("Perlana ayuda a cerrar los poros abiertos.", List, 40) is null);

        answer = await Ask(new() { Drafts = six }, "¿Qué es Perlana-Mate?", page, budget: Budget);
        Check("a-que-es-bastan-tres-de-las-seis", answer.State == "answered" && answer.Claims!.Select(c => c.Text).SequenceEqual(six.Take(3).Select(c => c.Item1)));

        // Al fundir las frases en una, el modelo puede llegar al límite del formato y dejarla a medias.
        var merged = "PERLANA Mate reduce las seis señales de la piel cansada.";
        model = new Model { Drafts = six, Merged = merged };
        Check("la-frase-fundida-se-usa", (await AskPage(model)).Claims!.Single().Text == merged);
        model = new Model { Drafts = six, Merged = string.Concat(Enumerable.Repeat("PERLANA Mate reduce la señal de la piel cansada y ", 11))[..500] };
        answer = await AskPage(model);
        Check("la-frase-fundida-y-cortada-no-se-usa", answer.Claims!.Count == 6 && !model.Inputs[^1].Contains("cansada y PERLANA"), answer.State + " " + answer.Claims.Count);

        // Lo mismo dicho dos veces cansa: queda la frase que más dice. Otro producto, otro dato, otro orden o una negación no es lo mismo.
        List<string> Said(params string[] claims) => DocumentLiteralSupport.WithoutRepeats(claims, claim => claim);
        Check("una-frase-que-no-dice-nada-nuevo-sobra", Said("Perlana es un suplemento en polvo que contiene zinc puro.", "Perlana es un suplemento en polvo.", "Perlana contiene zinc puro.", "Perlana trae 30 sobres.")
            .SequenceEqual(["Perlana es un suplemento en polvo que contiene zinc puro.", "Perlana trae 30 sobres."]));
        Check("lo-que-solo-se-parece-se-queda", Said("Perlana contiene zinc y cobre.", "Solvara contiene zinc y cobre.", "Perlana no contiene zinc.", "Perlana contiene zinc 20 mg.", "Perlana contiene cobre y zinc.").Count == 5
            && Said("Zir sustituye a Lumea desde enero.", "Lumea sustituye a Zir.").Count == 2);

        // Una frase que resume varias líneas de una ficha las cita todas: se revisa con ese trozo entero. Con un identificador inventado, no.
        const string Lines = "Orbina atiende consultas.\n- Divide cada consulta en partes.\n- Elige las fuentes de cada parte.\n- Avisa si falta algo.";
        var summed = await Ask(new() { Drafts = [("Orbina atiende consultas: las divide en partes y elige sus fuentes.", "C1.1,C1.3")] }, "¿Para qué sirve Orbina?", Lines);
        Check("una-frase-puede-resumir-varias-lineas-de-una-ficha", summed.Claims is [{ Citation: "C1" }] && summed.State == "answered");
        summed = await Ask(new() { Drafts = [("Orbina atiende consultas: las divide en partes.", "C1.1,C1.9")] }, "¿Para qué sirve Orbina?", Lines);
        Check("una-linea-inventada-no-sirve", summed.Claims is [] && summed.State == "unverified");

        // Se pide brevedad al preguntar qué es algo. En un precio, unos ingredientes, una comparación o una explicación faltarían datos.
        async Task<bool> Brief(string question, string? second = null, List<string>? names = null)
        {
            var asked = new Model { Drafts = [("Solvara cuesta $520 00.", "C1.1")] };
            await Ask(asked, question, Page, second: second, names: names);
            return asked.Instructions[0].Contains("Sé breve");
        }
        Check("respuesta-breve-a-que-es", await Brief("¿Qué es Perlana-Mate?") && await Brief("What is Perlana Mate?"));
        List<string> Short(string question, params string[] citations) => DocumentGeneration.Shortened(question, citations.Select((c, i) => (c, i)).ToList(), x => x.c.Split('|')[0], x => x.c).Select(x => x.i.ToString()).ToList();
        Check("una-sugerencia-da-tres-datos", Short("algo para dormir", "C1.1", "C1.2", "C1.3", "C1.4", "C1.5").SequenceEqual(["0", "1", "2"]));
        Check("una-sugerencia-no-pierde-ningun-producto", Short("¿Qué producto ayuda a dormir?", "C1.1", "C1.2", "C2.1", "C3.1", "C4.1", "C4.2").SequenceEqual(["0", "2", "3", "4"]));
        Check("una-sugerencia-no-da-precios-que-nadie-pidio", Short("algo para dormir", "C1.1|Ayuda.", "C1.2|Tiene un precio de $95.00.", "C1.3|Relaja.", "C2.1|Cuesta $40.00.").SequenceEqual(["0", "2"])
            && Short("algo para dormir", "C1.1|Cuesta $95.00.").Count == 1);
        Check("que-es-da-tres-datos-y-sin-precio", Short("¿Qué es Perlana?", "C1|Es un polvo.", "C1|Su precio es $95.00.", "C2|Trae zinc.", "C3|Sabe a menta.", "C4|Es soluble.").SequenceEqual(["0", "2", "3"]) && Short("¿Cuál es el precio de Perlana?", "C1|$95", "C1|$90").Count == 2);
        Check("lo-demas-no-se-recorta", Short("¿Cómo se toma Solvara?", "C1", "C1", "C1", "C1").Count == 4 && Short("¿Qué contiene Solvara?", "C1", "C1", "C1", "C1").Count == 4 && Short("algo para comparar todos los precios", "C1", "C1", "C1", "C1").Count == 4);
        Check("no-se-acorta-lo-que-pide-extension", !await Brief("¿Cuánto cuesta Solvara?") && !await Brief("¿Qué contiene Solvara?") && !await Brief("¿Para qué sirve Solvara?") && !await Brief("What is the price of Solvara?") && !await Brief("¿Cómo se toma Solvara?") && !await Brief("Explica qué es Solvara") && !await Brief("¿Qué diferencias hay?") && !await Brief("How do I use it?")
            && !await Brief("¿Cuánto cuestan Solvara y Perlana?", "PERLANA® Suplemento $310 00", ["solvara", "perlana"]));

        // Un nombre inventado no recibe los datos del parecido.
        answer = await Ask(new() { Drafts = [("Solvara Max Ultra cuesta $520 00.", "C1.1")] }, "¿Cuánto cuesta Solvara Max Ultra?", Page, names: ["solvara"], qualifiers: ["Max", "Ultra"]);
        Check("un-nombre-inventado-no-tiene-precio", answer.Claims is { Count: 0 }, answer.State);
        answer = await Ask(new() { Drafts = [("Solvara cuesta $520 00.", "C1.1")] }, "¿Cuánto cuesta Solvara Max Ultra?", Page, names: ["solvara"], qualifiers: ["Max", "Ultra"]);
        Check("lo-que-si-es-del-documento-se-dice", answer.Claims is { Count: 1 }, answer.State);

        // Lo preguntado no aparece con esa palabra: solo se escribe con los pasajes que hablan de ello.
        const string sleep = "PERLANA® La melisa puede favorecer los ciclos de sueño.";
        model = new Model { Mentions = "ciclos de sueño", Drafts = [("Perlana puede favorecer los ciclos de sueño.", "C2.1")] };
        answer = await Ask(model, "algo para el desvelo", Page, second: sleep, subject: "desvelo");
        Check("un-tema-ausente-usa-solo-lo-relacionado", answer.Claims is { Count: 1 } && !model.Inputs[3].Contains("SOLVARA") && model.Inputs[3].Contains("PERLANA")
            && !model.Inputs[0].Contains("PERLANA") && model.Inputs[1].Contains("desvelo (lo preguntado)"), answer.State);
        model = new Model { Mentions = "" };
        answer = await Ask(model, "algo para la varicela", Page, second: sleep, subject: "varicela");
        Check("un-tema-ausente-sin-nada-relacionado-no-se-responde", answer.State == "insufficient" && model.Inputs.Count == 3, answer.State);
        model = new Model();
        Check("si-la-comparacion-falla-tampoco", (await Ask(model, "algo para la varicela", Page, second: sleep, subject: "varicela")).State == "insufficient" && model.Inputs.Count == 3);

        SearchResult Shown(string? text, params CitationView[] citations) => new("synthesis", text is null ? "PartialMatches" : "Partial", "antes", null, [.. citations], Answer: text) { AbsentSubject = "insomnio" };
        CitationView cited = new("r", "e", "s", "guia.md", "v", null, 0, 1, sleep, null);
        Check("la-respuesta-por-significado-lo-avisa", LocalWorkbench.NoteAbsentSubject(Shown("Perlana ayuda.", cited)).Answer is { } noted && noted.StartsWith("Perlana ayuda.\n\nNota:") && noted.Contains("«insomnio»"));
        Check("sin-respuesta-dice-que-no-lo-encontro", LocalWorkbench.NoteAbsentSubject(Shown(null, cited)).Message.StartsWith("No encontré «insomnio»"));
        Check("sin-tema-ausente-no-cambia-nada", LocalWorkbench.NoteAbsentSubject(Shown("x") with { AbsentSubject = null }).Answer == "x");
    }

    /// <summary>Lo que decide la búsqueda, sin modelo.</summary>
    internal static void Search(Action<string, bool, string> check)
    {
        void Check(string name, bool pass, string detail = "") => check(name, pass, detail);
        bool Named(string text, string word) => InformativeRanking.WrittenAsName(text, InformativeRanking.Spellings(word));
        Check("un-nombre-de-varias-palabras", Named("Contiene 200 ml ZIR 10® Suplemento", "zir") && Named("GOMITAS NUBELIA® en frasco", "gomitas") && Named("Zir Plus® en polvo", "zir"));
        Check("el-nombre-despues-de-la-marca", Named("en cápsulas SOLVARA® PERLANA Suplemento en polvo", "perlana") && Named("SOLVARA® ZIR PERLANA en polvo", "perlana") && Named("SOLVARA® PERLANA", "perlana"));
        Check("un-titulo-tras-la-marca-no-es-el-nombre", !Named("SOLVARA® BEBIDA EN POLVO SIN AZÚCAR", "bebida") && !Named("SOLVARA® Bebida en polvo", "bebida") && !Named("SOLVARA® en polvo SABOR uva", "sabor"));
        Check("la-palabra-de-al-lado-no-es-el-nombre", !Named("Contiene 30 Cápsulas SOLVARA® en frasco", "cápsulas") && !Named("bebida SOLVARA®", "bebida") && !Named("SIN AZÚCAR. SOLVARA®", "azúcar"));

        List<DocumentTermWeight> Weights(params (string Term, int Passages)[] terms) => terms.Select(t => new DocumentTermWeight(t.Term, t.Passages, 1)).ToList();
        string Two(string question, int passages, params string[] together) => string.Join(',', InformativeRanking.WithOthers(question, ["solvara"], Weights(("solvara", 1), ("nubelia", passages)),
            [(["solvara", .. together], ["solvara"]), .. Enumerable.Repeat((new List<string> { "nubelia" }, new List<string>()), passages - together.Length)]));
        Check("el-otro-producto-tambien-cuenta", Two("¿Cuánto cuestan Solvara y Nubelia?", 1) == "solvara,nubelia");
        Check("una-palabra-corriente-no-es-otro-producto", Two("¿Cuánto cuestan Solvara y nubelia?", 1) == "solvara" && Two("¿Cuánto cuestan Solvara y Nubelia?", 3) == "solvara" && Two("¿Solvara lleva Nubelia?", 1, "nubelia") == "solvara");
        (List<string>, List<string>)[] window = [(["solvara"], ["solvara"]), (["plus"], ["plus"]), (["ultra"], [])];
        string Extra(string question) => string.Join(',', InformativeRanking.Qualifiers(question, ["solvara"], window));
        Check("palabras-anadidas-al-nombre", Extra("¿Cuánto cuesta Solvara Max Ultra?") == "Max,Ultra", Extra("¿Cuánto cuesta Solvara Max Ultra?"));
        Check("un-nombre-conocido-en-medio-no-corta", Extra("¿Cuánto cuesta Solvara Plus Ultra?") == "Ultra", Extra("¿Cuánto cuesta Solvara Plus Ultra?"));
        Check("lo-demas-de-la-pregunta-no-es-nombre", Extra("Precio Solvara") == "" && Extra("¿Solvara tiene cafeína?") == "" && Extra("SOLVARA PRECIO ACTUAL") == "" && Extra("¿Qué es Solvara? Dime Todo") == "");

        // Una ficha en dos páginas: la segunda dice para qué sirve y no repite el nombre.
        const string card = "SOLVARA® Contiene 30 cápsulas con licopeno y astaxantina. Precio $520 00", next = "## Beneficios\nEl licopeno y la astaxantina pueden ayudar al cuidado de la vista.";
        bool Goes(string second, params string[] rest) { var guide = Guide([card, second, .. rest]); return InformativeRanking.Continues(guide, guide.Segments[0], guide.Segments[1], ["solvara"]); }
        Check("la-pagina-siguiente-continua-la-ficha", Goes(next, "Otra cosa."));
        Check("otra-ficha-sin-marca-tampoco", !Goes("El licopeno y la astaxantina. PERLANA ZIR Suplemento en cápsulas", "Otra cosa.") && !Goes("El licopeno y la astaxantina. $395 00", "Otra cosa."));
        Check("la-pagina-de-otro-producto-no", !Goes("PERLANA® con licopeno y astaxantina.", "Otra cosa."));
        Check("una-pagina-sin-nada-en-comun-no", !Goes("El licopeno se guarda en un lugar fresco.", "Otra cosa."));
        Check("lo-que-esta-en-todo-el-documento-no-cuenta", !Goes(next, "licopeno y astaxantina", "licopeno y astaxantina", "licopeno y astaxantina"));
        Check("parte-de-otra-palabra-no-cuenta", !Goes("El licopenol y la nastaxantina.", "Otra cosa."));
        var words = string.Join(' ', Enumerable.Range(0, 150).Select(i => "palabra" + (char)('a' + i % 25) + (char)('a' + i / 25)));
        var large = Guide(["SOLVARA® " + words, words, .. Enumerable.Range(0, 5000).Select(i => string.Concat(Enumerable.Repeat("Texto de relleno sin nada en común. ", 50)) + (i % 12 == 0 ? words : ""))]);
        var clock = System.Diagnostics.Stopwatch.StartNew(); var goes = InformativeRanking.Continues(large, large.Segments[0], large.Segments[1], ["solvara"]); clock.Stop();
        Check("un-documento-de-10-mb-no-la-retrasa", !goes && clock.ElapsedMilliseconds < 1500, clock.ElapsedMilliseconds + " ms");
        Console.WriteLine($"     continuación en 5.000 pasajes: {clock.ElapsedMilliseconds} ms");

        string[] spanish = ["Este producto puede favorecer los ciclos de sueño de la persona que lo toma con regularidad."], english = ["This page describes the roles that you can use for the API and how to create them."];
        string? Subject(string question, string[] passages, params (string, int)[] terms) => DocumentQuerySupport.AbsentSubject(question, Weights(terms), 40, passages);
        Check("tema-ausente", Subject("¿Tienen producto para la varicela?", spanish, ("tienen", 0), ("producto", 30), ("varicela", 0)) == "varicela");
        Check("tema-ausente-de-dos-palabras", Subject("algo para dormir profundo", spanish, ("dormir", 0), ("profundo", 0)) == "dormir profundo");
        Check("tema-ausente-con-su-preposicion", Subject("algo para el dolor de muelas", spanish, ("dolor", 0), ("muelas", 0)) == "dolor de muelas");
        Check("si-otra-palabra-lo-situa-no-es-ausente", Subject("precio del rubor compacto", spanish, ("precio", 0), ("rubor", 1), ("compacto", 2)) is null);
        string? Beside(string question, params (string, int)[] terms) => DocumentQuerySupport.AbsentSubject(question, Weights(terms), 40, spanish, ["solvara"]);
        Check("tema-ausente-junto-a-un-producto", Beside("¿La Solvara cura la varicela?", ("solvara", 1), ("cura", 0), ("varicela", 0)) == "varicela" && Beside("¿Para qué sirve la Solvara?", ("solvara", 1)) is null);
        Check("un-verbo-no-es-el-tema", Subject("¿Cómo se consigue?", spanish, ("consigue", 0)) is null);
        Check("en-otro-idioma-no-se-puede-saber", Subject("algo para la copia de seguridad", english, ("copia", 0), ("seguridad", 0)) is null);
        Check("el-plural-cuenta-como-presente", Subject("algo para las personas", spanish, ("personas", 0)) is null);
    }

    private static DocumentResource Guide(string[] passages) => new("guia", "guia.md", "", null!, default, 0,
        [.. passages.Select((text, i) => new DocumentSegment("s" + i, i + 1, text, new EvidenceLocation(0, 0, null), "", ""))]);

    private static async Task<DocumentGeneration.Selection> Ask(Model model, string question, string text, string? second = null, List<string>? names = null, List<string>? qualifiers = null, string? subject = null, int budget = 32768)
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
        using var generation = new DocumentGeneration(new("http://127.0.0.1:1", "ficticio:latest", new string('a', 64), MaxOutputTokens: 512, MaxPromptUtf8Bytes: budget), DocumentAnswerStyle.Synthesis, () => model);
        return (await generation.SelectAsync(new(input, citations, Encoding.UTF8.GetByteCount(input), budget) { Names = names, Qualifiers = qualifiers, Subject = subject }, question, false, default)).Choice;
    }

    /// <summary>Escribe lo que se le indique y acepta todo, salvo la revisión que se le pida rechazar.</summary>
    private sealed class Model : IDocumentChatTransport
    {
        internal List<string> Inputs { get; } = [];
        internal List<string> Instructions { get; } = [];
        internal (string Text, string Citation)[] Drafts { get; init; } = [];
        internal string? Evidence { get; init; }
        internal string? Cut { get; init; }
        internal bool FirstRejects { get; init; }
        internal bool SecondRejects { get; init; }
        internal string? Mentions { get; init; }
        /// <summary>La frase en la que funde las anteriores.</summary>
        internal string? Merged { get; init; }
        /// <summary>La última revisión rechaza la afirmación que lo dice, o contesta algo ilegible si la recibe.</summary>
        internal string? Rejects { get; init; }
        internal string? Breaks { get; init; }
        /// <summary>Tamaño de cada petición y cuántas afirmaciones llevó cada última revisión.</summary>
        internal List<int> Bytes { get; } = [];
        internal List<int> Last { get; } = [];
        public Task<T> RunAsync<T>(Func<DocumentChat, CancellationToken, Task<T>> operation, CancellationToken cancellation) => operation((instructions, input, format, _) => { Instructions.Add(instructions); Bytes.Add(Encoding.UTF8.GetByteCount(instructions) + Encoding.UTF8.GetByteCount(input)); return Task.FromResult(Reply(input, format)); }, cancellation);
        private string Reply(string input, JsonElement format)
        {
            Inputs.Add(input);
            using var json = JsonDocument.Parse(input); var root = json.RootElement; var fields = format.GetProperty("properties");
            if (root.TryGetProperty("subject", out _)) return !root.TryGetProperty("text", out var text) ? "{\"means\":\"lo preguntado\"}" : Mentions is null ? "no es JSON" : Wire.Encode(new { quote = Mentions, mentions = Mentions.Length > 0 });
            if (!root.TryGetProperty("claims", out var proposed))
                return Cut is not null ? throw new DocumentInferenceException("GenerationRejected", "prueba", "cortada") { Unfinished = Cut }
                    : root.TryGetProperty("previous", out _) ? Merged is not null ? Wire.Encode(new { state = "answered", claims = new[] { new { text = Merged, citation = "R1" } } }) : "{\"state\":\"insufficient\",\"claims\":[]}"
                    : Wire.Encode(new { state = "answered", claims = Drafts.Select(d => new { text = d.Text, citation = d.Citation }) });
            var ids = proposed.EnumerateArray().Select(i => (Id: i.GetProperty("id").GetInt32(), Quote: i.GetProperty("quote").GetString()!)).ToList();
            if (fields.TryGetProperty("relevant", out _))
            {
                Last.Add(ids.Count);
                if (Breaks is not null && input.Contains(Breaks + " de la piel cansada.\",")) return "no es JSON";
                if (Rejects is not null) ids.RemoveAll(i => proposed[i.Id - 1].GetProperty("text").GetString()!.Contains(Rejects));
            }
            if (fields.TryGetProperty("relevant", out _)) return SecondRejects ? "{\"supported\":[],\"relevant\":[],\"complete\":false}" : Wire.Encode(new { supported = ids.Select(i => i.Id), relevant = ids.Select(i => i.Id), complete = true });
            if (FirstRejects) return "{\"supported\":[],\"coverage\":\"none\"}";
            return fields.GetProperty("supported").GetProperty("items").GetProperty("type").GetString() == "object"
                ? Wire.Encode(new { supported = ids.Select(i => new { id = i.Id, evidence = i.Quote.Length <= 300 ? "" : Evidence ?? i.Quote[..200] }), coverage = "complete" })
                : Wire.Encode(new { supported = ids.Select(i => i.Id), coverage = "complete" });
        }
        public void Dispose() { }
    }
}
