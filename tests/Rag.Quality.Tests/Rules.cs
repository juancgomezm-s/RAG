using System.Diagnostics;
using Rag.Core;
using Rag.Web;

/// <summary>Fechas de vigencia, parecidos, qué cuenta como acierto, almacén y hora semanal, sin servidor.</summary>
internal static class Rules
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }

    internal static void Run(string root, Action<string, bool, string?> check)
    {
        void Check(string name, bool pass, string? detail = null) => check(name, pass, detail);
        void Throws(string name, Action action, string says) { try { action(); } catch (Exception ex) when (ex.Message.Contains(says, StringComparison.Ordinal)) { Check(name, true); return; } Check(name, false, "no se rechazó"); }

        // ---- Hasta cuándo vale un documento.
        foreach (var (text, date) in new (string, string?)[]
        {
            ("Esta política está vigente hasta el 31 de diciembre de 2025.", "2025-12-31"), ("VIGENCIA: del 01/01/2024 al 31/03/2024", "2024-03-31"), ("Vigencia: del 1 de enero de 2024 al 31 de marzo de 2024.", "2024-03-31"),
            ("Válido hasta diciembre de 2025", "2025-12-31"), ("Precios válidos hasta el día 5/2/26.", "2026-02-05"), ("Vigente del 01.01.2025 al 31.12.2025", "2025-12-31"), ("Próxima revisión: 01/03/2026", "2026-03-01"),
            ("Fecha de próxima revisión programada: 2026-03-01", "2026-03-01"), ("El convenio caduca el 1.º de julio del 2024", "2024-07-01"), ("Valid until December 31, 2025", "2025-12-31"), ("Offer valid through 15 May 2025.", "2025-05-15"),
            ("Vigente hasta el 12/31/2025", "2025-12-31"), ("vigente\nhasta  el\n31 de\nagosto de 2023", "2023-08-31"), ("Vigente hasta el 30 de setiembre de 2024", "2024-09-30"), ("Vigente hasta el 1 de octubre de 2024", "2024-10-01"),
            ("Vigente hasta el 31/12/2023. Prórroga: vigente hasta el 31/12/2024.", "2024-12-31"), ("Vigente hasta febrero de 2024", "2024-02-29"),
            // Nada de esto dice hasta cuándo vale el documento.
            ("Vigente desde el 1 de enero de 2024.", null), ("Factura con fecha de vencimiento 31/12/2024", null), ("El pago vence el 5/03/2024", null), ("Se vendieron 30 unidades hasta el 31/12/2024", null),
            ("Vigente hasta nuevo aviso. Emitido el 3 de mayo de 2023.", null), ("Vigente hasta el 45/13/2024", null), ("Se revisó el 01/03/2024", null), ("", null)
        })
            Check("vigencia: " + (text.Length > 60 ? text[..60] : text).Replace('\n', ' '), DocumentReviewText.Expiry(text)?.ToString("yyyy-MM-dd") == date, DocumentReviewText.Expiry(text)?.ToString("yyyy-MM-dd") ?? "sin fecha");
        var hostile = Stopwatch.StartNew(); DocumentReviewText.Expiry(string.Concat(Enumerable.Repeat("vigente al al 1 de 1 de ", 40000))); Check("vigencia-con-un-texto-hostil", hostile.Elapsed.TotalSeconds < 5, $"{hostile.ElapsedMilliseconds} ms");

        // ---- Qué dice una respuesta.
        Check("dice-lo-esperado", DocumentReviewText.Says("Se reportan en 30 DÍAS hábiles.", "30 dias") && DocumentReviewText.Says("Un mes como máximo", "30 días | un  mes") && DocumentReviewText.Says("Cuesta $1,250.00.", "$1,250"));
        Check("una-cifra-con-su-unidad-pegada", DocumentReviewText.Says("Contiene 20g por porción", "20") && DocumentReviewText.Says("Contiene 20g por porción", "20 g") && DocumentReviewText.Says("Contiene 20 g", "20g")
            && !DocumentReviewText.Says("Contiene 120g", "20") && !DocumentReviewText.Says("Báscula X20", "20"));
        Check("no-confunde-cifras", !DocumentReviewText.Says("Se reportan en 130 días", "30 días") && !DocumentReviewText.Says("Son 30 díasporaño", "30 días") && !DocumentReviewText.Says("", "algo") && DocumentReviewText.Says("15 días, no 5 días", "5 días"));

        // ---- Documentos parecidos.
        var random = new Random(7); var vocabulary = Enumerable.Range(0, 4000).Select(i => "palabra" + i).ToArray();
        string[] Words(int count) => [.. Enumerable.Range(0, count).Select(_ => vocabulary[random.Next(vocabulary.Length)])];
        LibraryTextFact Fact(string path, IEnumerable<string> words, string? sha = null)
        {
            var text = string.Join(' ', words); var sketch = new DocumentReviewText.Sketcher();
            sketch.Add(text); return new(new(Wire.Hash(path), Wire.Hash("v" + path), path, 1, sha ?? Wire.Hash(text)), null, null, null) { Sketch = sketch.Finish() };
        }
        static string Groups(IEnumerable<LibrarySimilarDocuments> found) => string.Join(" / ", found.Select(g => string.Join("+", g.Documents.Select(d => d.Path).Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal));
        var manual = Words(1500); var edited = manual.ToArray(); for (var i = 0; i < 25; i++) edited[random.Next(edited.Length)] = "cambio" + i;
        var rewritten = manual.Take(600).Concat(Words(900)).ToArray(); var tariff = Words(300); var letterhead = Words(60);
        var facts = new List<LibraryTextFact> { Fact("manual-2024.md", manual), Fact("manual-2025.md", edited), Fact("otro-manual.md", rewritten), Fact("tarifa.md", tariff), Fact("tarifa (1).md", tariff), Fact("corto-a.md", ["hola", "mundo"]), Fact("corto-b.md", ["hola", "mundo", "cruel"]) };
        for (var i = 0; i < 200; i++) facts.Add(Fact($"carta-{i:000}.md", letterhead.Concat(Words(400))));
        var similar = DocumentReviewText.Similar(facts, 0.75);
        Check("encuentra-la-version-anterior-y-la-copia", Groups(similar) == "manual-2024.md+manual-2025.md / tarifa (1).md+tarifa.md" && similar.Single(g => g.Identical).Resemblance == 1, Groups(similar));
        Check("el-parecido-se-estima-bien", similar.Single(g => !g.Identical).Resemblance is > 0.78 and < 0.97, similar.Single(g => !g.Identical).Resemblance.ToString("0.00"));
        Check("dos-textos-cortos-distintos-no-son-parecidos", DocumentReviewText.Similar([.. facts.Where(f => f.Document.Path.StartsWith("corto", StringComparison.Ordinal))], 0.75).Count == 0);
        var watch = Stopwatch.StartNew(); var many = Enumerable.Range(0, 20000).Select(i => Fact($"doc-{i}.md", Words(120))).ToList(); many.Add(Fact("a.md", manual)); many.Add(Fact("b.md", edited)); var built = watch.ElapsedMilliseconds; watch.Restart();
        Check("parecidos-entre-20.000", Groups(DocumentReviewText.Similar(many, 0.75)) == "a.md+b.md" && watch.Elapsed.TotalSeconds < 20, $"huellas {built} ms, comparación {watch.ElapsedMilliseconds} ms");

        // ---- Qué cuenta como acierto.
        static CitationView Cite(string id, string path, string text) => new("r", id, "s", path, "n", 1, null, null, text, null);
        static SearchResult Result(string? answer, params CitationView[] citations) => new("synthesis", answer is null ? "NoAnswer" : "Answered", "", null, [.. citations], null, answer, answer is null ? null : [new(answer, citations[0].Id, citations[0].Text)]);
        var question = new QualityQuestionContent("¿Plazo?", true, ["viaticos.md"], ["30 días"]); var good = Cite("e1", "viaticos.md", "Se reportan en 30 días."); var other = Cite("e2", "envios.md", "Llegan en 30 días.");
        (string, string?) Judge(QualityQuestionContent q, bool answer, SearchResult r) { var m = LocalWorkbench.Judge(q, answer, r); return (m.Outcome, m.Reason); }
        Check("busqueda-bien", Judge(question, false, Result(null, good, other)) == ("bien", "El documento esperado sale el primero.") && LocalWorkbench.Judge(question, false, Result(null, other, good)) is { Outcome: "bien", Position: 2, Reason: "El documento esperado sale el 2.º de 2." });
        Check("busqueda-mal", Judge(question, false, Result(null, other)) == ("mal", "No encontró el documento esperado.") && Judge(question, false, Result(null)) == ("mal", "No encontró ningún pasaje.")
            && Judge(question, false, Result(null, Cite("e3", "viaticos.md", "Requisitos."), other)) == ("mal", "Los pasajes no dicen «30 días»."));
        Check("respuesta-bien", Judge(question, true, Result("En 30 días.", good, other)) == ("bien", "Respuesta correcta.") && Judge(question with { Documents = [], Texts = ["un mes|30 días"] }, true, Result("En 30 días.", other)).Item1 == "bien");
        Check("respuesta-mal", Judge(question, true, Result("En 30 días.", other, good)) == ("mal", "Respondió con otro documento: envios.md.") && Judge(question, true, Result("En un mes.", good)) == ("mal", "La respuesta no dice «30 días».")
            && Judge(question, true, Result(null, good)) == ("mal", "Encontró el documento, pero no respondió.") && Judge(question, true, Result(null, other)) == ("mal", "No respondió ni encontró el documento esperado."));
        var absent = new QualityQuestionContent("¿Capital de Marte?", false, [], []);
        Check("sin-respuesta", Judge(absent, true, Result("Es Olimpo.", good)) == ("mal", "Respondió, y los documentos no tienen la respuesta.") && Judge(absent, true, Result(null, good)) == ("bien", "No respondió, como debe ser."));
        Check("sin-modelo-no-se-juzga", LocalWorkbench.Judge(question, true, Result(null, good) with { Reason = "InferenceUnavailable" }) is { Outcome: "sin-medir", EngineDown: true });

        // ---- Almacén.
        var state = Path.Combine(root, "estado"); var clock = new Clock(new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero)); var store = new QualityStore(state, clock);
        Check("leer-no-crea-nada", store.Questions().Count == 0 && store.Runs().Count == 0 && store.Findings().Count == 0 && store.Waiting() == 0 && !store.Schedule().Enabled && !Directory.Exists(state));
        var first = store.Save(null, null, question with { Question = "  ¿En cuántos días   se reportan? ", Texts = ["30 días", "", "30 días"] }, "ana");
        Check("guarda-limpio", first.Content is { Question: "¿En cuántos días se reportan?", Texts.Count: 1 } && store.Questions().Single().Revision == 1);
        Throws("rechaza-la-misma-pregunta", () => store.Save(null, null, question with { Question = "¿en cuantos DIAS se reportan?" }, "ana"), "ya está en el banco");
        Throws("exige-saber-la-respuesta", () => store.Save(null, null, new("¿Algo?", true, [], [" "]), "ana"), "qué documento la responde");
        Throws("sin-respuesta-no-lleva-documento", () => store.Save(null, null, new("¿Algo?", false, ["a.md"], []), "ana"), "no indiques");
        Throws("rechaza-rutas-de-fuera", () => store.Save(null, null, new("¿Algo?", true, ["../secreto.md"], []), "ana"), "documentos por su nombre");
        Throws("rechaza-un-texto-sin-palabras", () => store.Save(null, null, new("¿Algo?", true, [], ["|"]), "ana"), "letras o números");
        var noted = store.Save(first.Id, 1, first.Content with { Note = "Pide Recursos Humanos", Active = false }, "luis"); Check("una-nota-no-cambia-lo-que-se-mide", noted.Revision == 1 && noted.UpdatedBy == "luis");
        var changed = store.Save(first.Id, 1, noted.Content with { Active = true, Texts = ["un mes"] }, "luis"); Check("otra-respuesta-esperada-es-otra-revision", changed.Revision == 2);
        Throws("no-pisa-el-cambio-de-otro", () => store.Save(first.Id, 1, first.Content, "ana"), "Otra persona cambió");

        QualityOutcome Outcome(string result, int revision = 2) => new(first.Id, revision, result, "Motivo.", 1, 40, ["viaticos.md"]);
        QualityRun Measure(string result, int revision = 2) { clock.Now += TimeSpan.FromHours(1); var run = store.Begin("busqueda", "ana", false, "p", "e", "v"); return store.Finish(run, "Done", null, [Outcome(result, revision)]); }
        var before = Measure("bien"); var after = Measure("mal");
        Check("compara-con-la-medicion-anterior", store.Runs("busqueda", "Done", 2).Select(r => r.Id).SequenceEqual([after.Id, before.Id]) && QualityStore.Compare(store.Outcomes(before.Id)[first.Id], store.Outcomes(after.Id)[first.Id]) == QualityChange.Worse
            && QualityStore.Compare(Outcome("mal"), Outcome("bien")) == QualityChange.Better && QualityStore.Compare(Outcome("bien", 1), Outcome("mal")) == QualityChange.New && QualityStore.Compare(Outcome("sin-medir"), Outcome("mal")) == QualityChange.New);
        for (var i = 0; i < QualityStore.KeptRuns + 5; i++) Measure("bien"); Check("no-crece-sin-fin", store.Runs("busqueda", limit: 1000).Count == QualityStore.KeptRuns && store.Outcomes(before.Id).Count == 0);
        store.Begin("revision", "ana", true, null, null, null); store.CloseInterrupted(); Check("lo-que-corto-el-cierre-no-queda-en-curso", store.Runs("revision").Single() is { State: "Interrupted", FinishedUtc: not null } && store.LastReviewStarted() is null);

        QualityFinding Found(string key, string stamp, string kind = "vigencia") => new(key, kind, key + ".md", "Detalle.", stamp, []);
        void Review(params QualityFinding[] findings) { clock.Now += TimeSpan.FromDays(7); var run = store.Begin("revision", "ana", true, null, null, null); store.SaveFindings(run.Id, ["vigencia", "repetido"], findings); store.Finish(run, "Done", null); }
        string Seen() => string.Join(' ', store.Findings().Select(f => f.Finding.Key + (f.New ? "*" : "") + (f.AcceptedUtc is null ? "" : "✓")).Order(StringComparer.Ordinal));
        Review(Found("a", "1"), Found("b", "1")); Check("avisos-nuevos", Seen() == "a* b*" && store.Waiting() == 2, Seen());
        Check("dar-por-bueno", store.Accept([("a", "1"), ("b", "otro")], true, "ana") == 1 && Seen() == "a*✓ b*" && store.Waiting() == 1, Seen());
        Review(Found("a", "1"), Found("b", "1"), Found("c", "1")); Check("lo-aceptado-no-vuelve-y-solo-lo-nuevo-es-nuevo", Seen() == "a✓ b c*", Seen());
        Review(Found("a", "2"), Found("c", "1")); Check("vuelve-si-el-documento-cambia-y-lo-resuelto-se-va", Seen() == "a* c" && store.Waiting() == 2, Seen());
        store.Accept([("a", "2")], true, "ana"); Review(); Review(Found("a", "2")); Check("recuerda-lo-aceptado-aunque-falte-una-vez", Seen() == "a✓", Seen());
        store.Accept([("a", "2")], false, "ana"); Check("se-puede-deshacer", store.Waiting() == 1);
        store.SaveFindings("x", ["repetido"], []); Check("lo-que-no-se-pudo-revisar-se-conserva", Seen().StartsWith('a'));
        store.Delete(first.Id, 2); Check("borrar-quita-sus-resultados", store.Questions().Count == 0 && store.Outcomes(store.Runs("busqueda")[0].Id).Count == 0);

        // ---- Hora semanal. El 5 de enero de 2026 es lunes.
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid"); var weekly = new QualitySchedule(true, 1, 7, true, DateTimeOffset.MinValue);
        DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Check("semana", weekly.Around(Utc("2026-01-05T05:59Z"), madrid) == (Utc("2025-12-29T07:00+01:00"), Utc("2026-01-05T07:00+01:00")) && weekly.Around(Utc("2026-01-05T06:00Z"), madrid).Last == Utc("2026-01-05T07:00+01:00")
            && (weekly with { Day = 7 }).Around(Utc("2026-01-05T06:00Z"), madrid).Last == Utc("2026-01-04T07:00+01:00"));
        Check("cambio-de-hora", (weekly with { Day = 7, Hour = 2 }).Around(Utc("2026-03-29T12:00Z"), madrid).Last == Utc("2026-03-29T03:00+02:00") && (weekly with { Day = 7 }).Around(Utc("2026-03-23T12:00Z"), madrid).Next == Utc("2026-03-29T07:00+02:00"));
        var saved = weekly with { SavedUtc = Utc("2026-01-06T10:00Z") };
        Check("al-activarla-no-corre-por-la-hora-ya-pasada", !saved.IsDue(Utc("2026-01-06T10:01Z"), null, madrid) && saved.IsDue(Utc("2026-01-14T10:00Z"), null, madrid));
        Check("una-vez-por-semana", !saved.IsDue(Utc("2026-01-14T10:00Z"), Utc("2026-01-13T10:00Z"), madrid) && saved.IsDue(Utc("2026-01-14T10:00Z"), Utc("2026-01-11T10:00Z"), madrid) && !(saved with { Enabled = false }).IsDue(Utc("2026-01-14T10:00Z"), null, madrid));
    }
}
