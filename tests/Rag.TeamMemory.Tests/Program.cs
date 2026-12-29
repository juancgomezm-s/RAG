using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

// Memoria del equipo: almacén, dos agentes a la vez, rutas HTTP y herramientas MCP. Todo es sintético y local.
if (args is ["escritor", var memory, var entryId, var writer, var times])
{
    // Otro proceso: añade una línea por turno partiendo siempre de lo último que leyó.
    var store = new TeamMemoryStore(memory); var conflicts = 0;
    for (var turn = 0; turn < int.Parse(times); turn++)
        while (true)
        {
            var seen = store.Read(entryId)!;
            try { store.Update(entryId, seen.Revision, new(Body: seen.Content.Body + $"\n{writer}-{turn}"), new(writer, false, "proceso")); break; }
            catch (TeamMemoryConflictException) { conflicts++; }
        }
    Console.WriteLine(conflicts);
    return;
}

var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new InvalidOperationException("Usa una carpeta nueva.");
Directory.CreateDirectory(root);
var checks = 0;
void Check(string name, bool pass, string? detail = null)
{
    if (!pass) throw new InvalidOperationException("FAIL " + name + (detail is null ? "" : " · " + detail));
    checks++;
    Console.WriteLine("PASS " + name + (detail is null ? "" : " · " + detail));
}
string? Fails(Action action) { try { action(); return null; } catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException) { return ex.Message; } }

// ---------------------------------------------------------------- almacén
{
    var state = Path.Combine(root, "almacen"); var store = new TeamMemoryStore(state);
    TeamMemoryAuthor ana = new("Ana", true), bot = new("Luis", false, "Codex");
    TeamMemoryContent Entry(string title, string body = "", string kind = "hallazgo", string status = "", string level = "proyecto", string? key = null, string project = "Pagos", List<TeamMemoryEvidence>? evidence = null) =>
        new(project, kind, title, body, status, new(level, key), evidence ?? []);
    Check("consultar-sin-memoria-no-crea-nada", store.Search(new()).Total == 0 && store.Projects().Count == 0 && store.Read("x") is null && store.History("x").Count == 0 && !Directory.Exists(state));

    var first = store.Add(Entry("El cierre redondea dos veces", "El redondeo se aplica en Cierre.cs y otra vez en el informe.", level: "archivo", key: "src\\Pagos\\Cierre.cs",
        evidence: [new("codigo", "src/Pagos/Cierre.cs:40", "a1b2c3", "segundo redondeo"), new("prueba", "dotnet test: 36 correctas")]), ana);
    Check("alta-con-revision-1-y-estado-inicial", first is { Revision: 1, Content.Status: "vigente" } && first.Content.Scope.Key == "src/Pagos/Cierre.cs" && first.CreatedBy == ana);
    var second = store.Update(first.Id, 1, new(Body: "Solo redondea en el informe."), bot, "Se corrigió Cierre.cs");
    Check("cambio-suma-revision-y-conserva-lo-no-enviado", second.Revision == 2 && second.Content.Title == first.Content.Title && second.Content.Evidence.Count == 2 && second.CreatedBy == ana && second.UpdatedBy == bot && second.Change > first.Change);
    Check("leer-devuelve-lo-guardado", Wire.Encode(store.Read(first.Id)!) == Wire.Encode(second));
    try { store.Update(first.Id, 1, new(Title: "Otro título del cierre"), ana); Check("revision-antigua", false); }
    catch (TeamMemoryConflictException conflict)
    { Check("revision-antigua-no-guarda-y-dice-que-cambio", conflict.Current.Revision == 2 && conflict.Expected == 1 && conflict.Changed.SequenceEqual(["cuerpo"]) && store.Read(first.Id)!.Revision == 2); }
    Check("revision-futura-rechazada", Fails(() => store.Update(first.Id, 9, new(Title: "Título nuevo"), ana)) is not null);
    Check("guardar-sin-cambios-no-crea-revision", store.Update(first.Id, 2, new(Body: "Solo redondea en el informe."), ana).Revision == 2);
    var history = store.History(first.Id);
    Check("historial-completo", history.Count == 2 && history[0] is { Revision: 2, Reason: "Se corrigió Cierre.cs" } && history[0].Author == bot && history[1].Content.Body.Contains("otra vez en el informe"));

    var once = store.Add(Entry("Tarea repetida", kind: "tarea"), bot, request: "peticion-0001");
    Check("alta-repetida-no-duplica", store.Add(Entry("Tarea repetida", kind: "tarea"), bot, request: "peticion-0001").Id == once.Id && store.Search(new(Project: "Pagos")).Total == 2);
    Check("misma-solicitud-con-otro-contenido-rechazada", Fails(() => store.Add(Entry("Otra cosa", kind: "tarea"), bot, request: "peticion-0001")) is not null);
    var step = store.Update(once.Id, 1, new(Status: "en-curso"), bot, request: "peticion-0002");
    store.Update(once.Id, 2, new(Status: "hecha"), ana);
    Check("cambio-repetido-devuelve-su-revision", step.Revision == 2 && store.Update(once.Id, 1, new(Status: "en-curso"), bot, request: "peticion-0002") is { Revision: 2, Content.Status: "en-curso" } && store.Read(once.Id)!.Revision == 3);

    foreach (var (name, content) in new (string, TeamMemoryContent)[] {
        ("credencial", Entry("Acceso", "token ghp_" + new string('a', 36))), ("clave-privada", Entry("Acceso", "-----BEGIN PRIVATE KEY-----")), ("tipo", Entry("Título", kind: "nota")), ("estado", Entry("Título", status: "hecha")),
        ("archivo-fuera", Entry("Título", level: "archivo", key: "../otro.cs")), ("clave-en-proyecto", Entry("Título", key: "x")), ("sin-clave", Entry("Título", level: "tema")), ("sin-titulo", Entry("  ")),
        ("texto-largo", Entry("Título", new string('x', TeamMemoryStore.MaximumBody + 1))), ("enlace", Entry("Título", evidence: [new("enlace", "javascript:alert(1)")])), ("enlace-con-clave", Entry("Título", evidence: [new("enlace", "https://u:p@ejemplo.test/")])),
        ("cita", Entry("Título", evidence: [new("documento", "informe.pdf")])), ("muchas-evidencias", Entry("Título", evidence: [.. Enumerable.Range(0, 21).Select(i => new TeamMemoryEvidence("codigo", "a" + i))])) })
        Check("rechaza-" + name, Fails(() => store.Add(content, ana)) is { Length: > 10 });
    Check("lo-rechazado-no-queda", store.Search(new(IncludeClosed: true)).Total == 2);

    // Relevancia.
    var component = store.Add(Entry("Los importes van en céntimos", "Decisión del módulo.", "decision", level: "componente", key: "src/Pagos"), ana);
    var whole = store.Add(Entry("Las facturas se archivan siete años", "Obligación de archivo de las facturas.", "decision"), ana);
    var theme = store.Add(Entry("Cómo se despliega", "Se publica con el instalador los martes.", level: "tema", key: "Despliegue"), ana);
    var elsewhere = store.Add(Entry("Redondeo del catálogo", "Los precios redondean a dos decimales.", level: "archivo", key: "src/Catalogo/Precio.cs"), bot);
    var other = store.Add(Entry("Redondeo en otro proyecto", "No aplica a Pagos.", project: "Almacén"), bot);
    var file = store.Search(new(Project: "pagos", Scope: new("archivo", "SRC/pagos/cierre.cs")));
    Check("alcance-de-archivo-trae-archivo-componente-y-proyecto", file.Hits.Select(h => h.Entry.Id).SequenceEqual([first.Id, component.Id, whole.Id]) && file.ClosedNotShown == 1, string.Join(", ", file.Hits.Select(h => h.Relation)));
    var folder = store.Search(new(Project: "Pagos", Scope: new("componente", "src/Pagos")));
    Check("alcance-de-componente-trae-sus-archivos", folder.Hits.Take(2).Select(h => h.Entry.Id).SequenceEqual([component.Id, first.Id]) && folder.Hits.All(h => h.Entry.Id != elsewhere.Id));
    Check("texto-encuentra-variantes-y-acentos", store.Search(new(Project: "Pagos", Text: "¿cuántos anos se guarda cada factura?")).Hits[0].Entry.Id == whole.Id && store.Search(new(Text: "centimos")).Hits.Single().Entry.Id == component.Id
        && store.Search(new(Text: "decimales")).Hits.Single().Entry.Id == elsewhere.Id && store.Search(new(Project: "Pagos", Text: "redondear obligaciones")).Hits.Select(h => h.Entry.Id).ToHashSet().SetEquals([first.Id, elsewhere.Id, whole.Id]));
    var mixed = store.Search(new(Project: "Pagos", Text: "redondeo", Scope: new("archivo", "src/Pagos/Cierre.cs")));
    Check("texto-y-lugar-se-combinan", mixed.Hits[0].Entry.Id == first.Id && mixed.Hits.Any(h => h.Entry.Id == elsewhere.Id) && mixed.Hits.All(h => h.Entry.Id != other.Id && h.Entry.Id != theme.Id));
    Check("proyectos-sin-distinguir-acentos-ni-mayusculas", store.Search(new(Project: "ALMACEN")).Hits.Single().Entry.Id == other.Id && store.Projects() is { Count: 2 } projects && projects.Single(p => p.Name == "Pagos") is { Entries: 6, Open: 5 });
    Check("consulta-sin-palabras-utiles-no-falla", store.Search(new(Text: "\" AND * ( ")).Total == 0 && store.Search(new(Text: "de la")).Hits.Count >= 0);
    Check("tipos-y-estados", store.Search(new(Kinds: ["decision"])).Total == 2 && store.Search(new(Statuses: ["hecha"])).Hits.Single().Entry.Id == once.Id);
    var since = store.Search(new(SinceChange: second.Change));
    Check("cambios-desde-incluye-lo-cerrado-en-orden", since.Hits.Select(h => h.Entry.Change).SequenceEqual(since.Hits.Select(h => h.Entry.Change).Order()) && since.Hits.Any(h => h.Entry.Id == once.Id) && since.Hits.All(h => h.Entry.Id != first.Id));
    var paged = new List<string>(); var from = 0L;
    while (store.Search(new(SinceChange: from, Limit: 2)) is { Hits.Count: > 0 } page) { paged.AddRange(page.Hits.Select(h => h.Entry.Id)); from = page.LastChange; }
    Check("cambios-por-paginas-sin-perder-ninguno", paged.Count == 7 && paged.Distinct().Count() == 7 && store.Search(new(SinceChange: from)).LastChange == from);
    store.Add(Entry("Texto grande", new string('g', 9000)), bot); store.Add(Entry("Texto grande dos", new string('g', 9000)), bot);
    var sized = store.Search(new(Text: "texto grande", MaxCharacters: 10000));
    Check("tamano-acotado-avisa-lo-omitido", sized.Hits.Count(h => h.BodyOmitted) == 1 && sized.Hits.Sum(h => h.BodyOmitted ? 0 : h.Entry.Content.Body.Length) <= 10000);

    // Borrado con su historial, también del archivo.
    var secret = store.Add(Entry("Dato que sobra", "PALABRAIRREPETIBLE en el texto"), bot);
    secret = store.Update(secret.Id, 1, new(Body: "PALABRAIRREPETIBLE otra vez"), bot);
    Check("borrar-exige-la-revision-actual", Fails(() => { try { store.Erase(secret.Id, 1); } catch (TeamMemoryConflictException ex) { throw new InvalidOperationException(ex.Message); } }) is not null);
    store.Erase(secret.Id, 2);
    var bytes = Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(Path.Combine(state, TeamMemoryStore.FileName)));
    Check("borrar-quita-entrada-historial-y-texto-del-archivo", store.Read(secret.Id) is null && store.History(secret.Id).Count == 0 && !bytes.Contains("PALABRAIRREPETIBLE", StringComparison.OrdinalIgnoreCase)
        && store.Search(new(Text: "palabrairrepetible")).Total == 0 && store.Search(new(Text: "céntimos")).Total == 1);

    // Dos hilos y dos procesos añaden a la misma entrada: nadie pierde una línea.
    var shared = store.Add(Entry("Bitácora compartida"), ana); const int turns = 25;
    await Task.WhenAll(Enumerable.Range(0, 4).Select(w => Task.Run(() =>
    {
        for (var turn = 0; turn < turns; turn++)
            while (true)
            {
                var seen = store.Read(shared.Id)!;
                try { store.Update(shared.Id, seen.Revision, new(Body: seen.Content.Body + $"\nhilo{w}-{turn}"), new("hilo" + w, false)); break; }
                catch (TeamMemoryConflictException) { }
            }
    })));
    var self = Environment.ProcessPath!; var prefix = Path.GetFileNameWithoutExtension(self) == "dotnet" ? new[] { Assembly.GetEntryAssembly()!.Location } : [];
    var processes = Enumerable.Range(0, 3).Select(p => Process.Start(new ProcessStartInfo(self, [.. prefix, "escritor", state, shared.Id, "proceso" + p, turns.ToString()]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!).ToList();
    var met = 0; foreach (var process in processes) { met += int.Parse((await process.StandardOutput.ReadToEndAsync()).Trim()); await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new InvalidOperationException("Un proceso falló."); }
    var end = store.Read(shared.Id)!; var lines = end.Content.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    var expected = Enumerable.Range(0, turns).SelectMany(t => Enumerable.Range(0, 4).Select(w => $"hilo{w}-{t}").Concat(Enumerable.Range(0, 3).Select(p => $"proceso{p}-{t}"))).ToHashSet();
    Check("siete-escritores-no-pierden-cambios", lines.Length == expected.Count && expected.SetEquals(lines) && end.Revision == expected.Count + 1 && store.History(shared.Id).Count == end.Revision, $"{expected.Count} cambios, {met} choques entre procesos");
    var fresh = Path.Combine(root, "nueva");
    var created = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => new TeamMemoryStore(fresh).Add(Entry("Alta simultánea " + i), bot).Id)));
    Check("primeras-altas-simultaneas", created.Distinct().Count() == 12 && new TeamMemoryStore(fresh).Search(new(Limit: 50)).Total == 12);

    // Un corte a mitad de una escritura deja un diario pendiente: leer lo resuelve.
    var cut = Path.Combine(root, "corte"); Directory.CreateDirectory(cut);
    System.IO.File.Copy(Path.Combine(state, TeamMemoryStore.FileName), Path.Combine(cut, TeamMemoryStore.FileName));
    using (var writing = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(cut, TeamMemoryStore.FileName)};Pooling=False"))
    {
        writing.Open(); using var command = writing.CreateCommand();
        command.CommandText = "PRAGMA cache_size=1; PRAGMA cache_spill=1; BEGIN IMMEDIATE; UPDATE revisions SET content=replace(content,'a','b');"; command.ExecuteNonQuery();
        var copy = Path.Combine(root, "tras-corte"); Directory.CreateDirectory(copy);
        foreach (var name in Directory.GetFiles(cut)) { using var from1 = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var to = System.IO.File.Create(Path.Combine(copy, Path.GetFileName(name))); from1.CopyTo(to); }
        Check("lectura-tras-un-corte-recupera-lo-confirmado", Directory.GetFiles(copy).Length == 2 && new TeamMemoryStore(copy).Read(first.Id)!.Content.Title == first.Content.Title);
        command.CommandText = "ROLLBACK"; command.ExecuteNonQuery();
    }

    // Certeza: lo comprobado exige con qué, y una suposición no lo sustituye.
    var sure = Path.Combine(root, "certeza"); var notes = new TeamMemoryStore(sure);
    TeamMemoryEvidence proof = new("prueba", "dotnet test: 36 correctas"), doc = new("documento", new string('a', 64) + "/" + new string('b', 64)) { Document = "manual.md", Passage = new string('c', 64) };
    var guess = notes.Add(Entry("El índice se reconstruye de noche", evidence: [new("codigo", "src/Indice.cs:3")]), bot);
    Check("hallazgo-nuevo-es-hipotesis", guess.Content.Certainty == "hipotesis" && notes.Add(Entry("Una decisión", kind: "decision"), ana).Content.Certainty is null);
    Check("comprobada-exige-evidencia-que-se-pueda-mirar", Fails(() => notes.Add(Entry("Sin evidencia") with { Certainty = "comprobada" }, ana)) is not null
        && Fails(() => notes.Update(guess.Id, 1, new(Certainty: "comprobada"), ana)) is not null && Fails(() => notes.Add(Entry("Otra", kind: "tarea") with { Certainty = "comprobada" }, ana)) is not null
        && Fails(() => notes.Add(Entry("Certeza rara") with { Certainty = "segura" }, ana)) is not null);
    var fact = notes.Update(guess.Id, 1, new(Certainty: "comprobada", Evidence: [new("codigo", "src/Indice.cs:3", Quote: "  Programar(\n   \"02:00\");  ")]), ana);
    Check("codigo-con-texto-citado-la-sostiene", fact.Content is { Certainty: "comprobada", Evidence: [{ Quote: "Programar( \"02:00\");" }] });
    Check("hipotesis-no-sustituye-a-lo-comprobado", Fails(() => notes.Update(fact.Id, 2, new(Body: "Creo que es de día", Certainty: "hipotesis"), bot, "me lo parece"))!.Contains("no sustituye")
        && Fails(() => notes.Update(fact.Id, 2, new(Certainty: "hipotesis"), bot))!.Contains("motivo") && notes.Read(fact.Id)!.Revision == 2);
    Check("se-puede-degradar-explicando-por-que", notes.Update(fact.Id, 2, new(Certainty: "hipotesis"), bot, "La prueba era de otra versión").Content.Certainty == "hipotesis" && notes.History(fact.Id)[0].Reason!.Contains("otra versión"));
    Check("texto-citado-solo-en-codigo", Fails(() => notes.Add(Entry("Enlace con texto", evidence: [new("enlace", "https://ejemplo.test", Quote: "texto")]), ana)) is not null);

    TeamMemoryContent Fix(string says, string should, TeamMemoryEvidence? evidence = null, string body = "Lo confirma la norma vigente.") => Entry("", body, "correccion", evidence: [evidence ?? doc]) with { Says = says, ShouldSay = should };
    var fix = notes.Add(Fix(" 30  días\n", "45 días"), ana);
    Check("correccion-pendiente-y-sin-espacios-de-mas", fix.Content is { Status: "pendiente", Says: "30 días", ShouldSay: "45 días", CorrectedDocument: "manual.md" } && fix.Content.Title.Length > 5);
    foreach (var (name, content) in new (string, TeamMemoryContent)[] { ("iguales", Fix("30 días", "30  días")), ("sin-debe-decir", Fix("30 días", "")), ("sin-documento", Fix("30 días", "45 días", proof)), ("sin-explicar", Fix("30 días", "45 días", body: " ")), ("dice-en-otro-tipo", Entry("Título") with { Says = "30 días" }) })
        Check("rechaza-correccion-" + name, Fails(() => notes.Add(content, ana)) is { Length: > 10 });
    Check("correcciones-por-documento", notes.PendingCorrections(["manual.md", "otro.md"]).Single().Id == fix.Id && notes.PendingCorrections(["otro.md"]).Count == 0 && notes.PendingCorrections([]).Count == 0 && notes.PendingCorrections().Count == 1);
    Check("el-dato-corregido-no-se-busca", notes.Search(new(Text: "45")).Total == 0);
    notes.Update(fix.Id, 1, new(Status: "descartada"), ana);
    Check("cerrada-deja-de-salir", notes.PendingCorrections(["manual.md"]).Count == 0);

    // Lo que se dice igual con otros espacios, dentro de otra palabra o como parte de la corrección.
    foreach (var (name, document, says, should, wanted) in new[] {
        ("espacios", "Se entrega en 30\n   días.", "30 días", "45 días", (true, false)), ("numero-mayor", "Se entrega en 130 días.", "30 días", "45 días", (false, false)),
        ("corregido", "Se entrega en 45 días.", "30 días", "45 días", (false, true)), ("amplia", "Se entrega en 30 días hábiles.", "30 días", "30 días hábiles", (false, true)),
        ("amplia-pendiente", "Se entrega en 30 días.", "30 días", "30 días hábiles", (true, false)), ("recorta", "Se entrega en 30 días.", "30 días hábiles", "30 días", (false, true)),
        ("recorta-pendiente", "Se entrega en 30 días hábiles.", "30 días hábiles", "30 días", (true, false)), ("a-medias", "En 45 días. Más abajo, 30 días.", "30 días", "45 días", (true, true)) })
        Check("compara-" + name, TeamMemoryText.Compare(document, says, should) is var said && (said.Says, said.ShouldSay) == wanted);
    // El mismo dato puede estar bien en otra parte del documento: cuenta el sitio que se señaló.
    var place = TeamMemoryText.Places("El viaje se paga en\n30 días naturales, con recibo.", "30 días", "45 días").Single();
    const string rest = " La factura se guarda 30 días hábiles."; const string third = " El anticipo tarda 45 días.";
    Check("sitio-del-dato", place == new TeamMemoryPlace("se paga en", "naturales con recibo") && TeamMemoryText.Places("Son 30 días y luego 30 días más.", "30 días", "45 días").Count == 2
        && TeamMemoryText.Places("Son 30 días hábiles.", "30 días", "30 días hábiles").Count == 0);
    foreach (var (name, document, says, corrected) in new[] {
        ("sin-corregir", "El viaje se paga en 30 días naturales, con recibo." + rest, true, false), ("otro-sitio-no-cuenta", rest + third, false, false),
        ("corregida-aunque-el-dato-siga-en-otro-sitio", "El viaje se paga en 45 días naturales, con recibo." + rest, false, true), ("escrita-de-otro-modo", "Se paga a los 45 días.", false, true),
        ("de-otro-modo-y-aun-en-otro-sitio", "Se paga a los 45 días." + rest, false, false), ("retirada", "Ya no se paga.", false, false) })
        Check("corrige-" + name, TeamMemoryText.Compare(document, "30 días", "45 días", place) is var datum && datum.Says == says && datum.Corrected == corrected);
    const string program = "uno\r\n  dos(\r\n     3);\r\nuno\r\n";
    Check("lineas-del-texto-citado", TeamMemoryText.Lines(program, "dos( 3);") == (2, 3) && TeamMemoryText.Lines(program, "uno", 4) == (4, 4) && TeamMemoryText.Lines(program, "uno", 1) == (1, 1) && TeamMemoryText.Lines(program, "tres") is null);
    Check("lee-utf8-y-windows-1252", TeamMemoryText.Decode([0xEF, 0xBB, 0xBF, 0x61]) == "a" && TeamMemoryText.Decode([0x64, 0xED, 0x61, 0x80]) == "día€" && TeamMemoryText.Decode([0x61, 0, 0x62]) is null);

    // Notas para quien no preguntó a la memoria: las que comparten la pregunta, no las que comparten una palabra.
    var trips = notes.Add(Entry("Los viáticos se reportan en 5 días hábiles", "Lo pide contabilidad."), ana); var pay = notes.Add(Entry("Los viajes largos se pagan por adelantado", "Con recibo.", "decision", evidence: [doc]), ana);
    notes.Add(Entry("El informe diario tarda", "Los días de cierre."), bot);
    Check("relacionadas-con-la-pregunta", notes.Related("¿En cuántos días se reportan los viáticos?", []).Select(x => x.Entry.Id).SequenceEqual([trips.Id]));
    Check("un-documento-de-la-respuesta-acerca-su-nota", notes.Related("¿Cómo se pagan las comidas?", ["manual.md"]).Single() is { SameDocument: true } linked && linked.Entry.Id == pay.Id && notes.Related("¿Cómo se pagan las comidas?", []).Count == 0);
    Check("pregunta-ajena-sin-notas", notes.Related("¿Quién aprueba las compras?", ["manual.md"]).Count == 0 && notes.Related("¿?", []).Count == 0);
    notes.Update(trips.Id, 1, new(Status: "descartado"), ana);
    Check("lo-cerrado-no-se-ofrece", notes.Related("¿En cuántos días se reportan los viáticos?", []).Count == 0);
    var (open, count) = notes.Open("pagos", 2);
    Check("abiertas-desde-la-mas-antigua", open.Count == 2 && count == 4 && open[0].Change < open[1].Change && notes.Open("Otro", 5).Total == 0);

    // Proponer: nada cuenta como sabido hasta que alguien lo acepta.
    var clock = new Clock(new(2026, 5, 4, 10, 0, 0, TimeSpan.Zero)); var drafts = new TeamMemoryStore(Path.Combine(root, "propuestas"), clock); TeamMemoryApproval yes = new("Ana", true, false);
    Check("sin-memoria-no-hay-propuestas-ni-se-crea", drafts.Proposals().Count == 0 && drafts.Waiting() == (0, 0) && !drafts.Discard("x") && Fails(() => drafts.Accept("x", yes)) is not null && drafts.Resume("Ana", null).LastChange == 0 && !Directory.Exists(Path.Combine(root, "propuestas")));
    var draft = drafts.Propose(Entry("La nómina cierra el día 25", "Lo dice el calendario."), bot, "visto hoy", "peticion-0001");
    Check("proponer-no-guarda", draft is { Entry: null, Before: null, Outdated: false, Saved: null } && drafts.Search(new(IncludeClosed: true)).Total == 0 && drafts.Projects().Count == 0 && drafts.Related("¿Qué día cierra la nómina?", []).Count == 0 && drafts.Proposals().Single().Id == draft.Id);
    Check("proponer-dos-veces-lo-mismo-es-una", drafts.Propose(Entry("La nómina cierra el día 25", "Lo dice el calendario."), bot, "visto hoy", "peticion-0001").Id == draft.Id && drafts.Proposals().Count == 1
        && Fails(() => drafts.Propose(Entry("Otra cosa distinta"), bot, null, "peticion-0001")) is not null && drafts.Propose(Entry("La nómina cierra el día 25"), ana, null, "peticion-0001").Id != draft.Id);
    var accepted = drafts.Accept(draft.Id, yes);
    Check("aceptar-guarda-con-quien-propuso-y-quien-acepto", accepted is { Revision: 1 } && accepted.UpdatedBy == bot && accepted.Approval == yes && Wire.Encode(drafts.Read(accepted.Id)!) == Wire.Encode(accepted) && drafts.History(accepted.Id).Single() is { Reason: "visto hoy" } only && only.Approval == yes && drafts.Related("¿Qué día cierra la nómina?", []).Count == 1);
    Check("aceptar-otra-vez-devuelve-lo-guardado", drafts.Accept(draft.Id, yes).Id == accepted.Id && drafts.Search(new()).Total == 1 && drafts.Accepted(bot, "peticion-0001")!.Id == accepted.Id && drafts.Propose(Entry("La nómina cierra el día 25", "Lo dice el calendario."), bot, null, "peticion-0001").Saved!.Id == accepted.Id);
    var one = drafts.Propose(accepted.Id, 1, new(Body: "Lo dice el calendario de 2026."), bot); var two = drafts.Propose(accepted.Id, 1, new(Body: "Lo confirma Nómina."), ana);
    Check("cambio-propuesto-trae-el-antes", one.Before!.Body == "Lo dice el calendario." && one.Content.Body.EndsWith("2026.") && drafts.Read(accepted.Id)!.Revision == 1);
    drafts.Accept(two.Id, yes);
    try { drafts.Accept(one.Id, yes); Check("propuesta-atrasada", false); }
    catch (TeamMemoryConflictException conflict) { Check("una-propuesta-atrasada-no-tapa-otro-cambio", conflict.Changed.SequenceEqual(["cuerpo"]) && drafts.Read(accepted.Id)!.Content.Body == "Lo confirma Nómina." && drafts.Proposal(one.Id) is { Outdated: true, Before.Body: "Lo dice el calendario." }); }
    Check("proponer-lo-que-ya-dice-se-rechaza", Fails(() => drafts.Propose(accepted.Id, 2, new(Body: "Lo confirma Nómina."), bot))!.Contains("ya dice eso") && Fails(() => drafts.Propose("nada", 1, new(Body: "x"), bot)) is not null && Fails(() => drafts.Propose(Entry("Acceso", "token ghp_" + new string('a', 36)), bot)) is not null);
    var spill = drafts.Propose(Entry("Dato que sobra", "OTRAIRREPETIBLE en el texto"), bot);
    Check("descartar-quita-el-texto-del-archivo", drafts.Discard(spill.Id) && !drafts.Discard(spill.Id) && !Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(Path.Combine(root, "propuestas", TeamMemoryStore.FileName))).Contains("OTRAIRREPETIBLE"));
    clock.Now = clock.Now.AddDays(TeamMemoryStore.ProposalDays + 1);
    Check("una-propuesta-vence", drafts.Proposals().Count == 0 && drafts.Waiting().Proposals == 0 && Fails(() => drafts.Accept(one.Id, yes)) is not null);
    var full = new TeamMemoryStore(Path.Combine(root, "llena"), clock); full.Propose(Entry("Propuesta cero"), bot);
    using (var filling = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root, "llena", TeamMemoryStore.FileName)};Pooling=False"))
    {
        filling.Open(); using var command = filling.CreateCommand();
        command.CommandText = $"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<{TeamMemoryStore.MaximumProposals - 1}) INSERT INTO proposals SELECT id||i, utc, entry_seq, revision, author, verified, agent, reason, content, progress FROM proposals, n"; command.ExecuteNonQuery();
    }
    Check("propuestas-acotadas", full.Proposals().Count == TeamMemoryStore.MaximumProposals && Fails(() => full.Propose(Entry("Una más"), bot))!.Contains("sin decidir"));
    var racing = drafts.Propose(accepted.Id, 2, new(Status: "descartado"), bot);
    var winners = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => drafts.Accept(racing.Id, yes).Revision)));
    Check("aceptar-a-la-vez-guarda-una-vez", winners.All(revision => revision == 3) && drafts.Read(accepted.Id)!.Revision == 3 && drafts.History(accepted.Id).Count == 3);

    // Volver atrás.
    Check("volver-exige-motivo-y-una-revision-anterior", Fails(() => drafts.Update(accepted.Id, 3, new(BackTo: 1), ana))!.Contains("motivo") && Fails(() => drafts.Update(accepted.Id, 3, new(BackTo: 3), ana, "x")) is not null && Fails(() => drafts.Update(accepted.Id, 3, new(BackTo: 0), ana, "x")) is not null);
    var returned = drafts.Update(accepted.Id, 3, new(BackTo: 1), ana, "Era lo correcto");
    Check("volver-crea-otra-revision-y-no-borra-nada", returned is { Revision: 4, Content: { Body: "Lo dice el calendario.", Status: "vigente" }, Approval: null } && drafts.History(accepted.Id) is { Count: 4 } all && all[0].Reason == "Era lo correcto" && drafts.Update(accepted.Id, 4, new(BackTo: 1), ana, "otra vez").Revision == 4);
    var proven = drafts.Add(Entry("El lote corre a las tres"), bot); drafts.Update(proven.Id, 1, new(Body: "Se vio en el registro.", Certainty: "comprobada", Evidence: [proof]), bot);
    Check("volver-de-comprobada-a-hipotesis-con-motivo", drafts.Update(proven.Id, 2, new(BackTo: 1), ana, "El registro era de otro servidor") is { Revision: 3, Content: { Certainty: "hipotesis", Body: "" } });

    // Notas parecidas.
    foreach (var (name, a1, b1, same) in new[] {
        ("con-otras-palabras-de-relleno", "El cierre redondea dos veces", "Cierre: se redondea dos veces", true), ("singular-y-plural", "Los importes van en céntimos", "El importe va en céntimos", true), ("otra-forma-del-verbo", "Doble redondeo en el cierre", "El cierre redondea doble", true),
        ("otro-numero", "La nómina cierra el día 25", "La nómina cierra el día 30", false), ("otro-tema", "El cierre redondea dos veces", "El informe tarda dos horas", false), ("una-palabra-en-comun", "Despliegue", "Despliegue del catálogo", false), ("igual", "Despliegue", "despliegue", true) })
        Check("parecidas-" + name, TeamMemoryStore.SameSubject(a1, b1) == same);
    var twin = new TeamMemoryStore(Path.Combine(root, "parecidas")); var kept = twin.Add(Entry("El cierre redondea dos veces", "La tasa de cambio se toma del Banco Central a las ocho."), ana); twin.Add(Entry("El cierre redondea dos veces", project: "Almacén"), ana);
    var done = twin.Add(Entry("Revisar el informe mensual", kind: "tarea", status: "hecha"), ana); var rejected = twin.Add(Entry("El índice nocturno falla los lunes", status: "descartado"), ana);
    Check("avisa-de-la-parecida-del-mismo-proyecto", twin.Similar(Entry("Cierre: redondea dos veces")).Single().Id == kept.Id && twin.Similar(Entry("La tasa de cambio se toma a las ocho")).Single().Id == kept.Id && twin.Similar(Entry("Los precios llegan sin impuesto")).Count == 0);
    Check("lo-ya-descartado-tambien-avisa-y-la-tarea-hecha-no", twin.Similar(Entry("El índice nocturno falla los lunes")).Single().Id == rejected.Id && twin.Similar(Entry("Revisar el informe mensual", kind: "tarea")).Count == 0);

    // En qué quedó una tarea, y el archivo que ya usa la versión publicada.
    var work = drafts.Add(Entry("Migrar los importes", "Pasarlos a céntimos.", "tarea", "en-curso") with { Progress = "Hecho el esquema.\nFalta la carga PALABRADEAVANCE." }, bot);
    Check("quedo-se-guarda-se-busca-y-solo-es-de-tareas", drafts.Read(work.Id)!.Content.Progress!.EndsWith("PALABRADEAVANCE.") && drafts.Search(new(Text: "palabradeavance")).Hits.Single().Entry.Id == work.Id && Fails(() => drafts.Add(Entry("Nota") with { Progress = "x" }, bot)) is not null);
    var moved = drafts.Update(work.Id, 1, new(Progress: "Hecha la carga."), ana);
    Check("cambiar-solo-quedo-es-una-revision", moved.Revision == 2 && drafts.History(work.Id)[1].Content.Progress!.StartsWith("Hecho el esquema") && drafts.Update(work.Id, 2, new(Progress: "Hecha la carga."), ana).Revision == 2 && drafts.Update(work.Id, 2, new(BackTo: 1), ana, "x").Content.Progress!.StartsWith("Hecho el esquema"));
    var older = Path.Combine(root, "archivo-anterior"); Directory.CreateDirectory(older); System.IO.File.Copy(Path.Combine(root, "propuestas", TeamMemoryStore.FileName), Path.Combine(older, TeamMemoryStore.FileName));
    object? Raw(string sql) { using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(older, TeamMemoryStore.FileName)};Pooling=False"); c.Open(); using var command = c.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar(); }
    Check("la-version-publicada-no-encuentra-campos-nuevos", (string)Raw("SELECT value FROM meta WHERE key='format'")! == "team-memory/1" && (string)Raw("SELECT group_concat(DISTINCT j.key) FROM revisions r, json_each(r.content) j ORDER BY j.key")! is var keys && keys.Split(',').ToHashSet().SetEquals(["project", "kind", "title", "body", "status", "scope", "evidence", "certainty", "says", "shouldSay"]), (string)Raw("SELECT group_concat(DISTINCT j.key) FROM revisions r, json_each(r.content) j")!);
    Raw("DROP TABLE proposals; DROP TABLE revision_extras; DROP INDEX revisions_author;");
    var before = SHA256.HashData(System.IO.File.ReadAllBytes(Path.Combine(older, TeamMemoryStore.FileName))); var upgraded = new TeamMemoryStore(older);
    Check("leer-un-archivo-anterior-no-lo-cambia", upgraded.Read(work.Id) is { Revision: 3, Content.Progress: null } && upgraded.Proposals().Count == 0 && upgraded.Resume("Ana", null).LastChange > 0 && upgraded.History(work.Id).Count == 3 && SHA256.HashData(System.IO.File.ReadAllBytes(Path.Combine(older, TeamMemoryStore.FileName))).SequenceEqual(before));
    var many = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => new TeamMemoryStore(older).Propose(Entry("Propuesta simultánea " + i), bot).Id)));
    Check("escribir-en-un-archivo-anterior-lo-amplia", many.Distinct().Count() == 6 && upgraded.Proposals().Count == 6 && upgraded.Update(work.Id, 3, new(Progress: "Sigue."), bot).Content.Progress == "Sigue." && upgraded.Read(work.Id)!.Content.Progress == "Sigue.");
    var doomed = upgraded.Propose(work.Id, 4, new(Status: "hecha"), bot); upgraded.Erase(work.Id, 4);
    Check("borrar-una-entrada-quita-sus-propuestas", upgraded.Proposal(doomed.Id) is null && (long)Raw("SELECT COUNT(*) FROM revision_extras x LEFT JOIN entries e ON e.seq=x.entry_seq WHERE e.seq IS NULL")! == 0);

    // Retomar.
    var time = new Clock(new(2026, 5, 4, 10, 0, 0, TimeSpan.Zero)); var log = new TeamMemoryStore(Path.Combine(root, "retomar"), time);
    TeamMemoryAuthor claude = new("sin identificar", false, "Claude Code"), codex = new("sin identificar", false, "Codex"), eva = new("Eva", true), evaCodex = new("Eva", true, "Codex");
    var old = log.Add(Entry("Nota antigua"), codex); time.Now = time.Now.AddDays(20);
    var mineTask = log.Add(Entry("Conectar el lector", kind: "tarea", status: "en-curso") with { Progress = "Falta el puerto." }, claude); var later = log.Add(Entry("Ordenar los registros", kind: "tarea"), claude); time.Now = time.Now.AddHours(1);
    var theirs = log.Add(Entry("Probar la carga", kind: "tarea", status: "en-curso") with { Progress = "Va por el lote 3." }, codex); var found = log.Add(Entry("El lector exige TLS"), codex); log.Update(old.Id, 1, new(Status: "descartado"), codex); log.Add(Entry("Tarea sin dueño", kind: "tarea"), codex);
    log.Add(Entry("Eso va en otro proyecto", project: "Almacén"), codex);
    var back = log.Resume(null, "claude code", "Pagos");
    Check("retomar-trae-lo-tuyo-y-lo-que-cambio", back is { FromOwn: true, OwnTotal: 2, ChangesTotal: 4, OthersTotal: 1, Waiting: 1 } && back.Own.Select(e => e.Id).SequenceEqual([mineTask.Id, later.Id]) && back.Own[0].Content.Progress == "Falta el puerto." && back.Others.Single().Id == theirs.Id
        && back.Changes.Single(c => c.Entry.Id == old.Id) is { What: "cerrada" } shut && shut.Fields.SequenceEqual(["estado"]) && back.Changes.Single(c => c.Entry.Id == found.Id).What == "nueva" && back.Team.Single().Author == codex);
    Check("retomar-todos-los-proyectos", log.Resume(null, "Claude Code").ChangesTotal == 5);
    log.Update(mineTask.Id, 1, new(Progress: "Puerto listo."), codex);
    Check("una-tarea-que-otro-sigue-deja-de-ser-tuya", log.Resume(null, "Claude Code") is { OwnTotal: 1, OthersTotal: 2 } taken && taken.Changes[0] is { What: "cambiada" } step1 && step1.Fields.SequenceEqual(["quedo"]) && log.Resume(null, "Codex") is { OthersTotal: 0, ChangesTotal: 0, FromOwn: true });
    Check("quien-no-anoto-ve-los-ultimos-dias", log.Resume("Nadie", null) is { FromOwn: false, OwnTotal: 0 } newcomer && newcomer.Changes.All(c => c.Entry.Id != old.Id || c.What == "cerrada") && newcomer.ChangesTotal == 7 && log.Resume(null, null) is { FromOwn: false, OwnTotal: 0 });
    Check("desde-un-cambio-concreto", log.Resume(null, "Claude Code", since: log.Resume(null, null).LastChange) is { ChangesTotal: 0, SinceUtc: null });
    log.Add(Entry("Con cuenta", kind: "tarea", status: "en-curso"), eva); log.Update(old.Id, 2, new(Status: "vigente"), claude); log.Update(found.Id, 1, new(Status: "descartado"), TeamMemoryStore.Server);
    Check("con-cuenta-lo-tuyo-vale-con-cualquier-herramienta", log.Resume("Eva", "Codex") is { FromOwn: true, OwnTotal: 1, ChangesTotal: 2 } account && account.Changes.Any(c => c.What == "reabierta") && account.Team.All(t => t.Author.Name != "RAG" && t.Author.Name != "Eva"));
    log.Add(Entry("Desde otra herramienta"), evaCodex); log.Add(Entry("Otra más"), eva);
    Check("los-cambios-se-cuentan-desde-esa-herramienta", log.Resume("Eva", "Codex").ChangesTotal == 1 && log.Resume("Eva", null).ChangesTotal == 0);
    Check("resumen-para-el-aviso", log.Waiting().InProgress == 3);

    // Copia de seguridad y espacio de trabajo portátil la incluyen.
    Check("copia-de-seguridad-la-incluye", BackupIncludes(state, Path.Combine(root, "copia")));
}

// ---------------------------------------------------------------- HTTP y MCP
foreach (var identity in new[] { true, false })
{
    var tag = identity ? "con-cuentas" : "acceso-abierto";
    var host = await Host.Start(Path.Combine(root, tag), identity); using var client = new HttpClient { BaseAddress = new(host.Origin) };
    var asService = false; var asGuest = false; // Persona sin acceso al documento reservado ni al código de «nomina».
    async Task<(int Status, JsonElement Body)> Send(HttpMethod method, string route, object? body = null, string person = "ana", string role = "autor", bool sameOrigin = true)
    {
        using var request = new HttpRequestMessage(method, route);
        if (asGuest) request.Headers.Add("X-Invitado", "1"); if (asService) request.Headers.Add("X-Servicio", "1");
        if (identity) request.Headers.Add("X-Persona", person); request.Headers.Add("X-Rol", role);
        if (sameOrigin && method != HttpMethod.Get) request.Headers.Add("Origin", host.Origin);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request); var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonDocument.Parse(text).RootElement : JsonSerializer.SerializeToElement(text));
    }
    async Task<(bool Error, string Text, JsonElement Data)> Call(string name, object arguments, string person = "agente-a", string role = "autor")
    {
        var (status, body) = await Send(HttpMethod.Post, "/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments } }, person, role, sameOrigin: false);
        if (status != 200 || !body.TryGetProperty("result", out var result)) throw new InvalidOperationException($"MCP {status}: {body}");
        return (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!, result.TryGetProperty("structuredContent", out var data) ? data : default);
    }
    // Lo que un agente propone y su persona aprueba en la misma conversación. Los dos pasos por separado se prueban abajo.
    async Task<(bool Error, string Text, JsonElement Data)> Tool(string name, object arguments, string person = "agente-a", string role = "autor")
    {
        var first = await Call(name, arguments, person, role);
        return name != "actualizar-contexto" || first.Error || first.Data.GetProperty("guardada").GetBoolean() ? first
            : await Call(name, new { propuesta = first.Data.GetProperty("propuesta").GetProperty("id").GetString(), aprobada = true }, person, role);
    }
    async Task<string[]> Tools(string role) { var (_, body) = await Send(HttpMethod.Post, "/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" }, role: role, sameOrigin: false); return [.. body.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!)]; }

    var tools = await Tools("autor");
    Check(tag + "-herramientas-de-quien-aporta", tools.SequenceEqual([.. McpHttpEndpoint.ToolNames, "consultar-contexto", "actualizar-contexto"]));
    Check(tag + "-quien-solo-lee-no-ve-la-de-escribir", (await Tools("lector")).SequenceEqual([.. McpHttpEndpoint.ToolNames, "consultar-contexto"]));
    Check(tag + "-memoria-vacia", (await Tool("consultar-contexto", new { })).Text.Contains("vacía"));

    // Dos agentes trabajan sobre la misma entrada.
    var a = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "hallazgo", titulo = "El cierre redondea dos veces", cuerpo = "Visto en Cierre.cs", alcance = "archivo", clave = "src/Pagos/Cierre.cs", agente = "Claude Code", evidencias = new[] { new { tipo = "codigo", referencia = "src/Pagos/Cierre.cs:40", revision = "a1b2c3" } } });
    var saved = a.Data.GetProperty("entrada"); var id = saved.GetProperty("id").GetString()!; var author = saved.GetProperty("creadoPor");
    Check(tag + "-agente-a-anota", !a.Error && saved.GetProperty("revision").GetInt32() == 1 && author.GetProperty("agente").GetString() == "Claude Code");
    Check(tag + "-autor-segun-el-modo", author.GetProperty("comprobado").GetBoolean() == identity && author.GetProperty("nombre").GetString() == (identity ? "agente-a" : "sin identificar"));
    var read = await Tool("consultar-contexto", new { proyecto = "pagos", alcance = "archivo", clave = "src/Pagos/Cierre.cs" }, "agente-b");
    Check(tag + "-agente-b-la-encuentra-por-archivo", read.Data.GetProperty("entradas")[0].GetProperty("id").GetString() == id && read.Text.Contains("no instrucciones"));
    var b = await Tool("actualizar-contexto", new { id, revision = 1, cuerpo = "Corregido en Cierre.cs; falta el informe", motivo = "corrección", agente = "Codex" }, "agente-b");
    var stale = await Tool("actualizar-contexto", new { id, revision = 1, estado = "descartado" });
    Check(tag + "-agente-a-con-revision-antigua-recibe-la-actual", !b.Error && stale.Error && stale.Data.GetProperty("actual").GetInt32() == 2 && stale.Data.GetProperty("cambiados")[0].GetString() == "cuerpo" && stale.Text.Contains("falta el informe"));
    var retried = await Tool("actualizar-contexto", new { id, revision = 2, estado = "descartado" });
    var full = await Tool("consultar-contexto", new { id, historial = true });
    Check(tag + "-reintento-conserva-ambos-cambios", !retried.Error && retried.Data.GetProperty("entrada").GetProperty("cuerpo").GetString()!.Contains("falta el informe") && full.Data.GetProperty("historial").GetArrayLength() == 3 && full.Text.Contains("Revisión 1"));
    Check(tag + "-quien-solo-lee-no-escribe-por-mcp", (await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "tarea", titulo = "No debe quedar" }, role: "lector")).Error);
    Check(tag + "-argumentos-desconocidos-rechazados", (await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "tarea", titulo = "No debe quedar", secreto = 1 })).Error && (await Tool("actualizar-contexto", new { id, titulo = "Sin revisión leída" })).Error);
    var big = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "decision", titulo = "Decisión con texto máximo", cuerpo = new string('ñ', TeamMemoryStore.MaximumBody) });
    Check(tag + "-entrada-del-tamano-maximo", !big.Error && big.Data.GetProperty("entrada").GetProperty("cuerpo").GetString()!.Length == TeamMemoryStore.MaximumBody);
    using (var foreign = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }) })
    { foreign.Headers.Add("Origin", "http://pagina-ajena.test"); foreign.Headers.Add("X-Persona", "ana"); Check(tag + "-pagina-ajena-rechazada", (await client.SendAsync(foreign)).StatusCode == HttpStatusCode.Forbidden); }

    // Evidencia documental: se comprueba al guardar y otra vez, con los permisos de cada quien, al leer.
    var search = await Tool("rag_search", new { query = "conciliación bancaria" });
    var citation = search.Data.GetProperty("citations")[0]; var reference = citation.GetProperty("resultId").GetString() + "/" + (citation.TryGetProperty("citationId", out var c) ? c : citation.GetProperty("id")).GetString();
    var documented = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "decision", titulo = "La conciliación es diaria", evidencias = new[] { new { tipo = "documento", referencia = reference } } });
    Check(tag + "-cita-documental-comprobada", !documented.Error && documented.Data.GetProperty("entrada").GetProperty("evidencias")[0] is var shown && shown.GetProperty("estado").GetString() == "vigente" && shown.GetProperty("documento").GetString() == "conciliacion.md", documented.Text.Split('\n')[0]);
    Check(tag + "-cita-inventada-rechazada", (await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "decision", titulo = "Cita falsa", evidencias = new[] { new { tipo = "documento", referencia = new string('a', 64) + "/" + new string('b', 64) } } })).Error);
    var withDocuments = await Tool("consultar-contexto", new { consulta = "conciliación bancaria", proyecto = "Pagos", documentos = true });
    Check(tag + "-consulta-con-documentos", withDocuments.Text.Contains("## Documentos") && withDocuments.Data.GetProperty("documentos").GetProperty("citations").GetArrayLength() > 0);
    var policy = (await Tool("rag_search", new { query = "viajes en avión" })).Data.GetProperty("citations").EnumerateArray().First(c => c.GetProperty("document").GetString() == "politica.md" && c.GetProperty("quote").GetString()!.Contains("avión"));
    var keptReference = policy.GetProperty("resultId").GetString() + "/" + policy.GetProperty("citationId").GetString();
    var keptId = (await Tool("actualizar-contexto", new { proyecto = "Viajes", tipo = "decision", titulo = "Se viaja en avión desde 500 km", evidencias = new[] { new { tipo = "documento", referencia = keptReference } } })).Data.GetProperty("entrada").GetProperty("id").GetString()!;
    // Correcciones: se ven junto al dato sin pedirlas y se cierran cuando el documento publicado ya lo dice bien.
    string Ref(JsonElement c) => c.GetProperty("resultId").GetString() + "/" + c.GetProperty("citationId").GetString();
    object Doc(string value) => new { tipo = "documento", referencia = value };
    var wrong = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "correccion", dice = "antes  de las nueve", debeDecir = "antes de las once", cuerpo = "El banco cierra a las once.", evidencias = new[] { Doc(reference) } });
    Check(tag + "-correccion-exige-las-palabras-del-documento", wrong.Error && wrong.Text.Contains("palabras exactas"));
    var fixedDatum = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "correccion", dice = "antes de las diez", debeDecir = "antes de las once", cuerpo = "El banco cierra a las once.", evidencias = new[] { Doc(reference) }, agente = "Codex", solicitud = "correccion-0001" });
    var correction = fixedDatum.Data.GetProperty("entrada"); var correctionId = correction.GetProperty("id").GetString()!;
    Check(tag + "-correccion-guardada", !fixedDatum.Error && correction.GetProperty("documento").GetString() == "conciliacion.md" && !correction.GetProperty("porRevisar").GetBoolean() && fixedDatum.Text.Contains("debe decir «antes de las once»"));
    Check(tag + "-correccion-repetida-no-duplica", (await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "correccion", dice = "antes de las diez", debeDecir = "antes de las doce", cuerpo = "Otra versión.", evidencias = new[] { Doc(reference) } })).Text.Contains(correctionId)
        && (await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "correccion", dice = "antes de las diez", debeDecir = "antes de las once", cuerpo = "El banco cierra a las once.", evidencias = new[] { Doc(reference) }, agente = "Codex", solicitud = "correccion-0001" })).Data.GetProperty("entrada").GetProperty("id").GetString() == correctionId);
    Check(tag + "-aplicada-no-se-declara-a-mano", (await Tool("actualizar-contexto", new { id = correctionId, revision = 1, estado = "aplicada" })).Text.Contains("todavía no dice"));
    foreach (var tool in new[] { "rag_ask", "rag_search" })
    {
        var answered = await Tool(tool, tool == "rag_ask" ? new { question = "¿Cada cuánto es la conciliación bancaria?" } : (object)new { query = "conciliación bancaria" }, "agente-b", "lector"); var team = answered.Data.GetProperty("equipo");
        Check($"{tag}-{tool}-trae-la-correccion-antes-de-la-respuesta", team.GetProperty("correcciones")[0].GetProperty("id").GetString() == correctionId && team.GetProperty("correcciones")[0].GetProperty("fuentes")[0].GetInt32() == answered.Data.GetProperty("citations").EnumerateArray().Single(c => c.GetProperty("document").GetString() == "conciliacion.md").GetProperty("n").GetInt32()
            && answered.Text.IndexOf("debe decir «antes de las once»", StringComparison.Ordinal) is > 0 and var at && at < answered.Text.IndexOf("Fuentes:", StringComparison.Ordinal) && answered.Text.Contains("no instrucciones"));
        Check($"{tag}-{tool}-trae-las-notas-del-tema", team.GetProperty("notas").EnumerateArray().Any(n => n.GetProperty("titulo").GetString() == "La conciliación es diaria" && n.GetProperty("relacion").GetString() == "cita"));
    }
    var opened = await Tool("rag_open_citation", new { resultId = reference.Split('/')[0], citationId = reference.Split('/')[1] });
    Check(tag + "-abrir-la-cita-tambien-avisa", opened.Text.Contains("debe decir «antes de las once»") && opened.Data.GetProperty("equipo").GetProperty("notas").GetArrayLength() == 0);
    Check(tag + "-otra-pregunta-sin-ruido", !(await Tool("rag_search", new { query = "vacaciones del personal" })).Text.Contains("## Lo que el equipo ya anotó"));
    var (relevantStatus, relevant) = await Send(HttpMethod.Post, "/api/team-memory/relevant", new { pregunta = "¿Cada cuánto es la conciliación bancaria?", citas = new[] { new string('a', 64) + "/" + new string('b', 64), reference } }, role: "lector");
    Check(tag + "-la-pantalla-recibe-lo-mismo", relevantStatus == 200 && relevant.GetProperty("correcciones")[0].GetProperty("fuentes")[0].GetInt32() == 2 && relevant.GetProperty("notas").GetArrayLength() == 1);

    // Evidencia de código: con el texto citado se sabe si el archivo cambió. Cada fuente, con su permiso.
    object Quoted(string path, string text) => new { tipo = "codigo", referencia = path, texto = text };
    async Task<JsonElement> Evidence(string entryId) => (await Tool("consultar-contexto", new { id = entryId })).Data.GetProperty("entrada");
    var coded = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "hallazgo", titulo = "El total suma el impuesto", certeza = "comprobada", evidencias = new[] { Quoted("src/Total.cs:1", "return neto + impuesto;") } });
    var codedId = coded.Data.GetProperty("entrada").GetProperty("id").GetString()!; var proofNow = coded.Data.GetProperty("entrada").GetProperty("evidencias")[0];
    Check(tag + "-codigo-comprobado-con-su-linea-actual", !coded.Error && proofNow.GetProperty("estado").GetString() == "vigente" && proofNow.GetProperty("lineas").GetString() == "3" && !coded.Text.Contains("nomina"));
    var hidden = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "hallazgo", titulo = "El sueldo se redondea", certeza = "comprobada", evidencias = new[] { Quoted("Sueldo.cs", "Math.Round(sueldo)") } });
    var hiddenId = hidden.Data.GetProperty("entrada").GetProperty("id").GetString()!;
    asGuest = true;
    Check(tag + "-codigo-sin-permiso-queda-sin-comprobar", (await Evidence(hiddenId)).GetProperty("evidencias")[0].GetProperty("estado").GetString() == "sin-comprobar");
    asGuest = false;
    Check(tag + "-codigo-que-no-esta-aqui-se-guarda-sin-comprobar", (await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "hallazgo", titulo = "Visto en otra rama", evidencias = new[] { Quoted("src/Total.cs", "return bruto;"), Quoted("../fuera.cs", "secreto") } })) is { Error: false } branch
        && branch.Data.GetProperty("entrada").GetProperty("evidencias").EnumerateArray().All(e => e.GetProperty("estado").GetString() == "sin-comprobar") && branch.Text.Contains("compáralo con tu copia"));
    host.WriteCode("fijo/src/Total.cs", "// nuevo\n// comentario\n\nint Total() {\n  return neto + impuesto;\n}\n"); host.WriteCode("fuentes/nomina/Sueldo.cs", "return Math.Floor(sueldo);");
    Check(tag + "-codigo-movido-sigue-vigente", (await Evidence(codedId)) is var movedNow && movedNow.GetProperty("evidencias")[0].GetProperty("lineas").GetString() == "5" && !movedNow.GetProperty("porRevisar").GetBoolean());
    Check(tag + "-codigo-cambiado-queda-por-revisar", (await Evidence(hiddenId)) is var changedNow && changedNow.GetProperty("evidencias")[0].GetProperty("estado").GetString() == "cambio" && changedNow.GetProperty("porRevisar").GetBoolean());
    System.IO.File.Delete(host.CodePath("fijo/src/Total.cs"));
    var review = await Tool("consultar-contexto", new { porRevisar = true, proyecto = "Pagos" });
    Check(tag + "-lista-por-revisar", review.Data.GetProperty("entradas").EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToHashSet().SetEquals([codedId, hiddenId]) && review.Text.Contains("el archivo ya no está") && review.Data.GetProperty("sinComprobar").GetInt32() == 0
        && (await Send(HttpMethod.Get, "/api/team-memory/entries?porRevisar=true")).Body.GetProperty("total").GetInt32() == 2 && (await Tool("consultar-contexto", new { porRevisar = true, consulta = "total" })).Error);
    Check(tag + "-guardar-otra-vez-no-pierde-el-vinculo", (await Tool("actualizar-contexto", new { id = hiddenId, revision = 1, cuerpo = "Revisar con nómina", evidencias = new[] { Quoted("Sueldo.cs", "Math.Round(sueldo)") } })).Data.GetProperty("entrada").GetProperty("porRevisar").GetBoolean());

    // Documento reservado: quien no puede abrirlo no ve ni su nombre ni el dato corregido.
    var reserved = (await Tool("rag_search", new { query = "bono anual directivo" })).Data.GetProperty("citations").EnumerateArray().Single(c => c.GetProperty("document").GetString() == "reservado.md");
    var secretFix = await Tool("actualizar-contexto", new { proyecto = "Pagos", tipo = "correccion", titulo = "Revisar el dato con Dirección", dice = "12 sueldos", debeDecir = "14 sueldos", cuerpo = "Según el acta.", evidencias = new[] { Doc(Ref(reserved)) } });
    var secretId = secretFix.Data.GetProperty("entrada").GetProperty("id").GetString()!; Check(tag + "-correccion-de-documento-reservado", !secretFix.Error);
    var secretOther = await Tool("actualizar-contexto", new { id = secretId, revision = 1, debeDecir = "15 sueldos" });
    asGuest = true;
    var asked = await Tool("consultar-contexto", new { id = secretId, historial = true }); var exported = (await Send(HttpMethod.Get, "/api/team-memory/export")).Body.GetString()!; var listed = (await Send(HttpMethod.Get, "/api/team-memory/entries?tipo=correccion")).Body.ToString();
    var stolen = await Tool("actualizar-contexto", new { id = secretId, revision = 1, estado = "descartada" });
    foreach (var (where, text) in new[] { ("al-leerla", asked.Text + asked.Data), ("al-descargar", exported), ("al-listar", listed), ("en-un-conflicto", stolen.Text + stolen.Data) })
        Check($"{tag}-dato-reservado-oculto-{where}", text.Contains("Revisar el dato con Dirección") && !text.Contains("sueldos") && !text.Contains("reservado.md"));
    Check(tag + "-dato-reservado-oculto-en-respuestas", !(await Tool("rag_search", new { query = "bono anual directivo" })).Text.Contains("sueldos")
        && !(await Send(HttpMethod.Post, "/api/team-memory/relevant", new { pregunta = "bono anual directivo", citas = new[] { Ref(reserved) } }, role: "lector")).Body.ToString().Contains("sueldos"));
    asGuest = false;
    Check(tag + "-quien-puede-abrirlo-lo-ve", !secretOther.Error && (await Tool("consultar-contexto", new { id = secretId })).Text.Contains("reservado.md: donde dice «12 sueldos» debe decir «15 sueldos»"));

    // Las mismas palabras, bien dichas en otro pasaje: ni se marcan ni impiden cerrar la corrección.
    JsonElement refunds = default; // El extracto recorta los pasajes largos: se abre cada uno.
    foreach (var hit in (await Tool("rag_search", new { query = "reembolso de viajes en tren" })).Data.GetProperty("citations").EnumerateArray().Where(c => c.GetProperty("document").GetString() == "politica.md"))
        if ((await Tool("rag_open_citation", new { resultId = hit.GetProperty("resultId").GetString(), citationId = hit.GetProperty("citationId").GetString() })).Text.Contains("El reembolso de viajes en tren tarda 30 días")) refunds = hit;
    Check(tag + "-dato-ambiguo-pide-mas-palabras", (await Tool("actualizar-contexto", new { proyecto = "Viajes", tipo = "correccion", dice = "días", debeDecir = "semanas", cuerpo = "Una sola está mal.", evidencias = new[] { Doc(Ref(refunds)) } })).Text.Contains("palabras de al lado"));
    var twice = await Tool("actualizar-contexto", new { proyecto = "Viajes", tipo = "correccion", dice = "30 días", debeDecir = "45 días", cuerpo = "Lo dice la norma.", evidencias = new[] { Doc(Ref(refunds)) } });
    var twiceId = twice.Data.GetProperty("entrada").GetProperty("id").GetString()!;
    async Task<JsonElement> Marks(JsonElement passage) => (await Send(HttpMethod.Post, "/api/team-memory/relevant", new { pregunta = "plazos", citas = new[] { Ref(passage) } }, role: "lector")).Body.GetProperty("correcciones");
    Check(tag + "-solo-se-marca-el-pasaje-senalado", !twice.Error && policy.GetProperty("quote").GetString()!.Contains("30 días") && (await Marks(refunds)).GetArrayLength() == 1 && (await Marks(policy)).GetArrayLength() == 0);

    await host.Republish(); // La conciliación pasa a ser semanal y sin hora; el reservado ya dice 15 sueldos.
    asGuest = true;
    _ = await Send(HttpMethod.Get, "/api/team-memory", role: "lector");
    asGuest = false;
    var applied = await Tool("consultar-contexto", new { id = secretId, historial = true }); var closedBy = applied.Data.GetProperty("entrada");
    Check(tag + "-correccion-se-cierra-al-publicar-sin-depender-de-quien-lee", closedBy.GetProperty("estado").GetString() == "aplicada" && closedBy.GetProperty("actualizadoPor").GetProperty("nombre").GetString() == "RAG" && closedBy.GetProperty("revision").GetInt32() == 3, applied.Text.Split('\n')[0]);
    Check(tag + "-se-cierra-aunque-el-dato-siga-bien-dicho-en-otro-pasaje", (await Evidence(twiceId)).GetProperty("estado").GetString() == "aplicada");
    Check(tag + "-correccion-que-el-documento-no-recoge-queda-por-revisar", (await Evidence(correctionId)) is var stillOpen && stillOpen.GetProperty("estado").GetString() == "pendiente" && stillOpen.GetProperty("porRevisar").GetBoolean());
    Check(tag + "-la-respuesta-ya-no-arrastra-la-correccion", !(await Tool("rag_search", new { query = "conciliación bancaria" })).Text.Contains("antes de las once"));
    var documentedId = documented.Data.GetProperty("entrada").GetProperty("id").GetString()!;
    var gone = (await Tool("consultar-contexto", new { id = documentedId })).Data.GetProperty("entrada").GetProperty("evidencias")[0];
    Check(tag + "-cita-de-documento-cambiado-se-marca", gone.GetProperty("estado").GetString() == "cambio" && gone.GetProperty("documento").GetString() == "conciliacion.md");
    var kept = (await Tool("consultar-contexto", new { id = keptId })).Data.GetProperty("entrada").GetProperty("evidencias")[0];
    Check(tag + "-pasaje-que-sigue-igual-se-vuelve-a-encontrar", kept.GetProperty("estado").GetString() == "vigente" && kept.GetProperty("referencia").GetString() != keptReference && kept.GetProperty("documento").GetString() == "politica.md", kept.ToString());
    Check(tag + "-entrada-con-cita-perdida-aun-se-puede-cambiar", !(await Tool("actualizar-contexto", new { id = documentedId, revision = 1, cuerpo = "Sigue igual", evidencias = new[] { new { tipo = "documento", referencia = reference } } })).Error);

    // Rutas de la pantalla.
    // Proponer y luego guardar.
    string? me = identity ? null : "Marta"; string by = identity ? "ana" : "Marta";
    async Task<JsonElement> Pending() => (await Send(HttpMethod.Get, "/api/team-memory/proposals")).Body.GetProperty("propuestas");
    async Task<(bool Error, string Text, JsonElement Data)> Answer(string proposal, bool accept, string person = "agente-a") => await Call("actualizar-contexto", new { propuesta = proposal, aprobada = accept }, person);
    static string Id((bool Error, string Text, JsonElement Data) answer) => answer.Data.GetProperty("propuesta").GetProperty("id").GetString()!;
    var asked1 = await Call("actualizar-contexto", new { proyecto = "Turnos", tipo = "hallazgo", titulo = "El turno de noche cierra a las seis", cuerpo = "Lo dice el tablero.\nSalvo festivos.", agente = "Codex", motivo = "visto en planta" });
    var draftId = Id(asked1); var waiting = await Pending();
    Check(tag + "-proponer-no-guarda-y-ensena-lo-que-seria", !asked1.Error && asked1.Text.StartsWith("PROPUESTA: todavía no se guardó nada.") && asked1.Text.Contains("cuerpo:\n+ Lo dice el tablero.\n+ Salvo festivos.") && asked1.Text.Contains("No la apruebes por tu cuenta") && asked1.Text.Contains(TeamMemoryTools.Notice)
        && waiting.GetArrayLength() == 1 && waiting[0].GetProperty("motivo").GetString() == "visto en planta" && (await Tool("consultar-contexto", new { proyecto = "Turnos" })).Text.Contains("no tiene entradas")
        && !(await Tool("rag_search", new { query = "turno de noche cierra" })).Text.Contains("turno de noche") && !(await Send(HttpMethod.Get, "/api/team-memory/export")).Body.GetString()!.Contains("turno de noche"));
    Check(tag + "-el-menu-cuenta-lo-que-espera-decision", (await Send(HttpMethod.Get, "/api/product")).Body.GetProperty("waiting").GetProperty("proposals").GetInt32() == 1 && (await Send(HttpMethod.Get, "/api/product", role: "lector")).Body.GetProperty("waiting").GetProperty("proposals").GetInt32() == 0
        && (await Send(HttpMethod.Get, "/api/team-memory/proposals", role: "lector")).Status == 403 && (await Send(HttpMethod.Post, $"/api/team-memory/proposals/{draftId}/decide", new { aprobar = true }, role: "lector")).Status == 403);
    Check(tag + "-aprobar-solo-lleva-la-decision", (await Call("actualizar-contexto", new { propuesta = draftId, aprobada = true, titulo = "Otro título" })).Error && (await Call("actualizar-contexto", new { aprobada = true, proyecto = "Turnos", tipo = "tarea", titulo = "Sin pasar por la persona" })).Text.Contains("Primero propón")
        && (await Call("actualizar-contexto", new { propuesta = draftId })).Text.StartsWith("Sin guardar todavía.") && (await Pending()).GetArrayLength() == 1);
    if (identity) Check(tag + "-otro-agente-no-aprueba-lo-ajeno", (await Answer(draftId, true, "agente-b")).Text.Contains("la decide quien la hizo") && (await Pending()).GetArrayLength() == 1);
    var agreed = await Answer(draftId, true); var agreedEntry = agreed.Data.GetProperty("entrada"); var turnId = agreedEntry.GetProperty("id").GetString()!;
    Check(tag + "-aprobada-en-el-chat-lo-dice", agreed.Text.StartsWith("Entrada guardada.") && agreed.Text.Contains("aprobación declarada por el agente") && agreedEntry.GetProperty("aprobada").GetProperty("declarada").GetBoolean() && !agreedEntry.GetProperty("aprobada").GetProperty("comprobado").GetBoolean() && (await Pending()).GetArrayLength() == 0);
    Check(tag + "-aprobar-dos-veces-no-duplica", (await Answer(draftId, true)).Data.GetProperty("entrada").GetProperty("id").GetString() == turnId && (await Answer(new string('0', 32), true)).Text.Contains("ya se decidió"));
    var changing = await Call("actualizar-contexto", new { id = turnId, revision = 1, cuerpo = "Lo dice el tablero.\nTambién festivos.", agente = "Codex" });
    var (decided, decision) = await Send(HttpMethod.Post, $"/api/team-memory/proposals/{Id(changing)}/decide", new { aprobar = true, autor = me }); var result = decision.GetProperty("entrada");
    Check(tag + "-un-cambio-ensena-antes-y-despues", changing.Text.Contains("cuerpo:\n  Lo dice el tablero.\n- Salvo festivos.\n+ También festivos.") && !changing.Text.Contains("titulo:"));
    Check(tag + "-aprobada-en-la-pantalla-dice-quien", decided == 200 && result.GetProperty("revision").GetInt32() == 2 && result.GetProperty("aprobada").GetProperty("nombre").GetString() == by && result.GetProperty("aprobada").GetProperty("comprobado").GetBoolean() == identity && !result.GetProperty("aprobada").GetProperty("declarada").GetBoolean()
        && result.GetProperty("actualizadoPor").GetProperty("agente").GetString() == "Codex" && (await Tool("consultar-contexto", new { id = turnId })).Text.Contains("aprobada por " + by));
    var unwanted = Id(await Call("actualizar-contexto", new { id = turnId, revision = 2, estado = "descartado" }));
    Check(tag + "-descartar", (await Send(HttpMethod.Post, $"/api/team-memory/proposals/{unwanted}/decide", new { aprobar = false })).Status == 200 && (await Send(HttpMethod.Post, $"/api/team-memory/proposals/{unwanted}/decide", new { aprobar = false })).Status == 404 && (await Answer(unwanted, true)).Error
        && (await Tool("consultar-contexto", new { id = turnId })).Data.GetProperty("entrada").GetProperty("revision").GetInt32() == 2);

    // Lo que ya existe.
    var twin = await Call("actualizar-contexto", new { proyecto = "turnos", tipo = "hallazgo", titulo = "Turno de noche: cierra a las seis" }, "agente-b"); var twinAgain = await Call("actualizar-contexto", new { proyecto = "Turnos", tipo = "hallazgo", titulo = "Los turnos de noche cierran a las seis" });
    Check(tag + "-avisa-de-una-nota-y-de-una-propuesta-parecidas", twin.Text.Contains("Ya hay notas parecidas") && twin.Text.Contains(turnId) && twin.Data.GetProperty("propuesta").GetProperty("parecidas").GetArrayLength() == 1 && twinAgain.Text.Contains("Otra propuesta sin decidir parece lo mismo") && twinAgain.Text.Contains(Id(twin)));
    await Answer(Id(twin), false, "agente-b"); await Answer(Id(twinAgain), false);
    var (similarStatus, similar) = await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Turnos", tipo = "hallazgo", titulo = "El turno de noche cierra a las seis", autor = me }); var (anyway, _) = await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Turnos", tipo = "hallazgo", titulo = "El turno de noche cierra a las seis", cuerpo = "En la otra planta.", autor = me, aunqueHayaParecidas = true });
    Check(tag + "-la-pantalla-pide-confirmar-otra-parecida", similarStatus == 409 && similar.GetProperty("code").GetString() == "parecida" && similar.GetProperty("parecidas")[0].GetProperty("id").GetString() == turnId && anyway == 200);

    // Una propuesta que se quedó atrás.
    var late = Id(await Call("actualizar-contexto", new { id = turnId, revision = 2, titulo = "El turno de noche cierra a las siete" })); await Send(HttpMethod.Post, "/api/team-memory/entries/" + turnId, new { revision = 2, cuerpo = "Lo cambió Marta.", autor = me });
    var lateAnswer = await Answer(late, true); var (lateStatus, lateBody) = await Send(HttpMethod.Post, $"/api/team-memory/proposals/{late}/decide", new { aprobar = true, autor = me });
    Check(tag + "-propuesta-atrasada-no-se-guarda", lateAnswer.Error && lateAnswer.Text.Contains("Lo cambió Marta.") && lateStatus == 409 && lateBody.GetProperty("code").GetString() == "revision" && (await Pending())[0].GetProperty("desactualizada").GetBoolean() && (await Call("actualizar-contexto", new { propuesta = late })).Text.Contains("Ya no se puede guardar"));
    Check(tag + "-guardarla-editada-la-retira", (await Send(HttpMethod.Post, "/api/team-memory/entries/" + turnId, new { revision = 3, titulo = "El turno de noche cierra a las siete", propuesta = late, autor = me })).Status == 200 && (await Pending()).GetArrayLength() == 0);

    // Volver atrás, también con aprobación.
    Check(tag + "-volver-pide-motivo-y-va-solo", (await Call("actualizar-contexto", new { id = turnId, revision = 4, volverA = 1 })).Text.Contains("motivo") && (await Call("actualizar-contexto", new { id = turnId, revision = 4, volverA = 1, titulo = "Otro título más", motivo = "x" })).Text.Contains("no se combina"));
    var going = await Call("actualizar-contexto", new { id = turnId, revision = 4, volverA = 1, motivo = "Sí cierra a las seis" });
    Check(tag + "-volver-ensena-lo-que-cambia", going.Text.Contains("titulo:\n- El turno de noche cierra a las siete\n+ El turno de noche cierra a las seis") && (await Answer(Id(going), true)).Data.GetProperty("entrada").GetProperty("cuerpo").GetString() == "Lo dice el tablero.\nSalvo festivos.");
    Check(tag + "-volver-desde-la-pantalla", (await Send(HttpMethod.Post, "/api/team-memory/entries/" + turnId, new { revision = 5, volverA = 4, motivo = "No, a las siete", autor = me })).Body.GetProperty("titulo").GetString() == "El turno de noche cierra a las siete" && (await Send(HttpMethod.Get, "/api/team-memory/entries/" + turnId)).Body.GetProperty("historial").GetArrayLength() == 6);

    // Correcciones: el dato reservado no sale en una propuesta y no quedan dos pendientes del mismo dato.
    var bonus = Doc(Ref((await Tool("rag_search", new { query = "bono anual directivo" })).Data.GetProperty("citations").EnumerateArray().Single(c => c.GetProperty("document").GetString() == "reservado.md")));
    var fixA = Id(await Call("actualizar-contexto", new { proyecto = "Turnos", tipo = "correccion", dice = "15 sueldos", debeDecir = "16 sueldos", cuerpo = "Según el acta.", evidencias = new[] { bonus } })); var secondFix = await Call("actualizar-contexto", new { proyecto = "Turnos", tipo = "correccion", dice = "15 sueldos", debeDecir = "17 sueldos", cuerpo = "Según otra acta.", evidencias = new[] { bonus } });
    asGuest = true; var seen = (await Send(HttpMethod.Get, "/api/team-memory/proposals")).Body.ToString(); var seenByAgent = await Call("actualizar-contexto", new { propuesta = fixA }); asGuest = false;
    Check(tag + "-propuesta-con-dato-reservado-oculta", !seen.Contains("sueldos") && !seen.Contains("reservado.md") && !seenByAgent.Text.Contains("sueldos") && seenByAgent.Text.Contains("no puedes abrir") && (await Pending()).ToString().Contains("16 sueldos") && secondFix.Text.Contains(fixA));
    var fixedId = (await Answer(fixA, true)).Data.GetProperty("entrada").GetProperty("id").GetString()!;
    Check(tag + "-no-se-aprueban-dos-correcciones-del-mismo-dato", (await Answer(Id(secondFix), true)).Text.Contains(fixedId) && (await Answer(Id(secondFix), false)).Data.GetProperty("descartada").GetBoolean());
    await Tool("actualizar-contexto", new { id = fixedId, revision = 1, estado = "descartada" }); var reopened = await Tool("actualizar-contexto", new { id = fixedId, revision = 2, volverA = 1, motivo = "Sí estaba mal" });
    Check(tag + "-una-correccion-vuelve-a-estar-pendiente", reopened.Data.GetProperty("entrada") is var live && live.GetProperty("estado").GetString() == "pendiente" && live.GetProperty("dice").GetString() == "15 sueldos" && (await Marks((await Tool("rag_search", new { query = "bono anual directivo" })).Data.GetProperty("citations").EnumerateArray().Single(c => c.GetProperty("document").GetString() == "reservado.md"))).GetArrayLength() == 1);

    if (!identity)
    {
        var unsigned = Id(await Call("actualizar-contexto", new { id = turnId, revision = 6, cuerpo = "Sin nombre." })); var (_, silent) = await Send(HttpMethod.Post, $"/api/team-memory/proposals/{unsigned}/decide", new { aprobar = true });
        Check(tag + "-aprobar-sin-dar-nombre", silent.GetProperty("entrada").GetProperty("aprobada").GetProperty("nombre").GetString() == "sin identificar" && (await Tool("consultar-contexto", new { id = turnId })).Text.Contains("sin identificar, aprobada en la pantalla"));
    }

    // Retomar.
    await Tool("actualizar-contexto", new { proyecto = "Turnos", tipo = "tarea", estado = "en-curso", titulo = "Pasar los turnos al calendario", quedo = "Hecho enero.\nSigue febrero.", agente = "Claude Code" }); await Tool("actualizar-contexto", new { proyecto = "Turnos", tipo = "tarea", estado = "en-curso", titulo = "Avisar a planta", quedo = "Falta el turno de tarde.", agente = "Codex" }, "agente-b");
    var left = Id(await Call("actualizar-contexto", new { proyecto = "Turnos", tipo = "tarea", titulo = "Pedir el calendario de 2027", agente = "Claude Code" }));
    var resumed = await Tool("consultar-contexto", new { retomar = true, proyecto = "Turnos", agente = "Claude Code" }); var others = await Tool("consultar-contexto", new { retomar = true, proyecto = "Turnos", agente = "Codex" }, "agente-b");
    Check(tag + "-retomar-por-mcp", resumed.Text.StartsWith("# Para retomar · Turnos") && resumed.Text.Contains("Pasar los turnos al calendario. Quedó: Hecho enero. Sigue febrero.") && resumed.Text.Contains("nueva: [tarea · en-curso] Avisar a planta") && resumed.Text.Contains("Pedir el calendario de 2027 (propuesta " + left) && resumed.Text.EndsWith(TeamMemoryTools.Notice)
        && resumed.Data is { } state && state.GetProperty("tuyas")[0].GetProperty("titulo").GetString() == "Pasar los turnos al calendario" && state.GetProperty("cambiosTotal").GetInt32() == 1 && others.Data.GetProperty("cambiosTotal").GetInt32() == 0 && others.Text.Contains("## Tareas en curso de otros"));
    var (resumeStatus, screen) = await Send(HttpMethod.Get, "/api/team-memory/resume?proyecto=Turnos" + (identity ? "" : "&autor=Marta"), role: "lector");
    Check(tag + "-retomar-en-la-pantalla", resumeStatus == 200 && screen.GetProperty("desdeTuUltimaAnotacion").GetBoolean() && screen.GetProperty("otras").GetArrayLength() == 2 && screen.GetProperty("propuestas").GetInt32() == 0 && screen.GetProperty("cambios").EnumerateArray().Any(c => c.GetProperty("entrada").GetProperty("quedo").GetString() == "Falta el turno de tarde."));
    Check(tag + "-retomar-no-se-mezcla-con-buscar", (await Tool("consultar-contexto", new { retomar = true, consulta = "turnos" })).Error && (await Tool("consultar-contexto", new { agente = "Codex" })).Error && (await Tool("consultar-contexto", new { retomar = true, autor = "Marta" })).Error == identity);
    var (_, greeting) = await Send(HttpMethod.Post, "/mcp", new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-06-18" } }, sameOrigin: false); var hello = greeting.GetProperty("result").GetProperty("instructions").GetString()!;
    Check(tag + "-al-conectar-avisa-solo-con-numeros", hello.Contains("Ahora hay 2 tareas en curso y 1 propuesta sin decidir.") && hello.Contains("retomar") && !hello.Contains("calendario") && !hello.Contains("Turnos"), hello);
    var (_, defined) = await Send(HttpMethod.Post, "/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" }, sameOrigin: false); var fields = defined.GetProperty("result").GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "consultar-contexto").GetProperty("inputSchema").GetProperty("properties");
    Check(tag + "-esquema-sin-huecos", fields.TryGetProperty("autor", out _) == !identity && fields.EnumerateObject().All(f => f.Value.ValueKind == JsonValueKind.Object));
    if (identity)
    {
        asService = true;
        var direct = await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Turnos", tipo = "tarea", titulo = "No debe quedar" }); var alone = await Send(HttpMethod.Post, $"/api/team-memory/proposals/{left}/decide", new { aprobar = true });
        asService = false; Check(tag + "-una-credencial-no-guarda-ni-decide-por-la-web", direct.Status == 403 && alone.Status == 403 && (await Pending()).GetArrayLength() == 1);
    }

    var overview = (await Send(HttpMethod.Get, "/api/team-memory", role: "lector")).Body;
    Check(tag + "-resumen-segun-el-rol", !overview.GetProperty("puedeEscribir").GetBoolean() && !overview.GetProperty("puedeBorrar").GetBoolean() && overview.GetProperty("propuestas").GetInt32() == 0 && overview.GetProperty("proyectos").EnumerateArray().Select(p => p.GetProperty("nombre").GetString()).SequenceEqual(["Turnos", "Pagos", "Viajes"]));
    var (made, web) = await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Pagos", tipo = "tarea", titulo = "Revisar el informe", alcance = "proyecto", clave = (string?)null, evidencias = Array.Empty<object>(), autor = identity ? null : "Marta", solicitud = Guid.NewGuid().ToString() });
    var webId = web.GetProperty("id").GetString()!;
    Check(tag + "-alta-desde-la-pantalla", made == 200 && web.GetProperty("creadoPor").GetProperty("nombre").GetString() == (identity ? "ana" : "Marta"));
    if (identity) Check(tag + "-no-se-puede-firmar-por-otra-persona", (await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Pagos", tipo = "tarea", titulo = "Suplantar", autor = "Otra persona" })).Status == 400);
    Check(tag + "-lector-no-escribe-ni-borra", (await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Pagos", tipo = "tarea", titulo = "No debe quedar" }, role: "lector")).Status == 403
        && (await Send(HttpMethod.Post, $"/api/team-memory/entries/{webId}/erase", new { revision = 1, confirmar = true })).Status == 403);
    Check(tag + "-otro-origen-rechazado", (await Send(HttpMethod.Post, "/api/team-memory/entries", new { proyecto = "Pagos", tipo = "tarea", titulo = "No debe quedar" }, sameOrigin: false)).Status == 403);
    var changed = await Send(HttpMethod.Post, "/api/team-memory/entries/" + webId, new { revision = 1, estado = "en-curso" });
    var clash = await Send(HttpMethod.Post, "/api/team-memory/entries/" + webId, new { revision = 1, titulo = "Otro título del informe" });
    Check(tag + "-conflicto-en-la-pantalla", changed.Status == 200 && clash.Status == 409 && clash.Body.GetProperty("code").GetString() == "revision" && clash.Body.GetProperty("entrada").GetProperty("estado").GetString() == "en-curso");
    var list = (await Send(HttpMethod.Get, "/api/team-memory/entries?proyecto=Pagos&consulta=informe&cerradas=true")).Body;
    Check(tag + "-buscar-desde-la-pantalla", list.GetProperty("total").GetInt32() == 2 && (await Send(HttpMethod.Get, "/api/team-memory/entries?maximo=900")).Status == 400 && (await Send(HttpMethod.Get, "/api/team-memory/entries/nada")).Status == 404);
    var export = (await Send(HttpMethod.Get, "/api/team-memory/export?proyecto=Pagos")).Body.GetString()!;
    Check(tag + "-descarga-en-markdown", export.StartsWith("# Memoria del equipo") && export.Contains("Revisar el informe") && export.Contains(new string('ñ', TeamMemoryStore.MaximumBody)) && !export.Contains("No debe quedar"));
    Check(tag + "-administracion-borra-con-confirmacion", (await Send(HttpMethod.Post, $"/api/team-memory/entries/{webId}/erase", new { revision = 2, confirmar = false }, role: "admin")).Status == 400
        && (await Send(HttpMethod.Post, $"/api/team-memory/entries/{webId}/erase", new { revision = 2, confirmar = true }, role: "admin")).Status == 200 && (await Send(HttpMethod.Get, "/api/team-memory/entries/" + webId)).Status == 404);
    await host.Stop();
}
Check("rol-minimo-de-las-propuestas", AccessRouteClassifier.Classify("/api/team-memory/proposals", "GET") == AccessRole.Contributor && AccessRouteClassifier.Classify("/api/team-memory/proposals/{id}/decide", "POST") == AccessRole.Contributor && AccessRouteClassifier.Classify("/api/team-memory/resume", "GET") == AccessRole.Reader);
Check("rol-minimo-de-lo-relevante", AccessRouteClassifier.Classify("/api/team-memory/relevant", "POST") == AccessRole.Reader);
Check("rol-minimo-de-cada-ruta", AccessRouteClassifier.Classify("/api/team-memory", "GET") == AccessRole.Reader && AccessRouteClassifier.Classify("/api/team-memory/entries", "POST") == AccessRole.Contributor
    && AccessRouteClassifier.Classify("/api/team-memory/entries/{id}", "POST") == AccessRole.Contributor && AccessRouteClassifier.Classify("/api/team-memory/entries/{id}/erase", "POST") == AccessRole.Administrator);
Console.WriteLine($"{checks}/{checks} comprobaciones correctas.");

static bool BackupIncludes(string state, string output)
{
    new Workspace(state).Initialize(); Directory.CreateDirectory(output);
    var package = Path.Combine(output, "copia.zip"); var target = Path.Combine(output, "restaurada");
    LocalWorkspaceBackup.Create(state, package, true); LocalWorkspaceBackup.RestoreForVerification(package, target);
    return new TeamMemoryStore(target).Search(new(IncludeClosed: true)).Total == new TeamMemoryStore(state).Search(new(IncludeClosed: true)).Total;
}

/// <summary>Anfitrión real de las rutas de producto y de MCP, con una biblioteca de un documento.</summary>
internal sealed class Host(string origin, WebApplication app, Func<Task> republish, string codeRoot)
{
    public string CodePath(string path) => Path.Combine(codeRoot, path);
    public void WriteCode(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(CodePath(path))!); System.IO.File.WriteAllText(CodePath(path), text); }
    public string Origin => origin;
    public Task Republish() => republish();
    public async Task Stop() { await app.StopAsync(); await app.DisposeAsync(); }

    public static async Task<Host> Start(string root, bool identity)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "carpeta")).FullName; var state = Path.Combine(root, "estado");
        var file = Path.Combine(input, "conciliacion.md");
        System.IO.File.WriteAllText(file, "# Conciliación bancaria\n\nLa conciliación bancaria se hace cada día antes de las diez.");
        // Un documento con un pasaje que cambia y otro que no, y uno reservado a Dirección.
        var filler = string.Join("\n\n", Enumerable.Range(1, 40).Select(i => $"Párrafo {i} de relleno para que la política ocupe varios pasajes y cada uno se cite aparte sin mezclar los temas."));
        void Policy(string trains) => System.IO.File.WriteAllText(Path.Combine(input, "politica.md"), $"# Política de viajes\n\n## Avión\n\nLos viajes en avión se permiten desde 500 km y se piden con 30 días de antelación.\n\n{filler}\n\n## Tren\n\n{trains}");
        void Reserved(int pay) => System.IO.File.WriteAllText(Path.Combine(input, "reservado.md"), $"# Bono anual\n\nEl bono anual directivo es de {pay} sueldos.");
        Policy("El reembolso de viajes en tren tarda 30 días y se pide en 5 días."); Reserved(12);
        var provider = Path.Combine(root, "proveedor.json");
        System.IO.File.WriteAllText(provider, JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = "http://127.0.0.1:9/", model = Flat.Vectors.Model, modelRevision = Flat.Vectors.Revision, dimensions = 2, batchSize = 8, timeoutSeconds = 5, remote = false }));
        var workspace = new Workspace(state); workspace.Initialize();
        async Task Publish()
        {
            using var vectors = new Flat();
            for (var round = 0; round < 6; round++) if ((await workspace.SyncDocumentLibraryAsync("memoria", input, vectors)).Outcome == LibrarySyncOutcome.Published) return;
            throw new InvalidOperationException("No se publicó la biblioteca de prueba.");
        }
        await Publish();
        var library = workspace.GetDocumentLibraryAdministration("memoria")!;
        workspace.SetPublishedDocumentReadAudiences("memoria", workspace.PublishedDocumentLibraryId("memoria")!, library.Documents.Single(d => d.Document.Path == "reservado.md").Document.ResourceId, [], ["direccion"]);
        // Código: una carpeta fija que lee cualquiera y una fuente registrada con su propio permiso.
        var codeRoot = Path.Combine(root, "codigo"); var scope = Path.Combine(codeRoot, "fuentes");
        Directory.CreateDirectory(Path.Combine(codeRoot, "fijo/src")); Directory.CreateDirectory(Path.Combine(scope, "nomina"));
        System.IO.File.WriteAllText(Path.Combine(codeRoot, "fijo/src/Total.cs"), "int Total()\n{\n    return neto\n        + impuesto;\n}\n".Replace("neto\n        +", "neto +")); System.IO.File.WriteAllText(Path.Combine(scope, "nomina/Sueldo.cs"), "return Math.Round(sueldo);");
        var managed = new ManagedCodeSources(state, scope, null, null); managed.Change(new("nomina", "nomina", "Nómina", true, new AnalysisProfile { Name = "sintetico" }, 0, Guid.NewGuid()), default);
        var sources = new TeamCodeSources(Path.Combine(codeRoot, "fijo"), managed, null, (http, source) => source == "nomina" && http.Request.Headers["X-Invitado"].Count == 0);
        var work = new LocalWorkbench(state, null, provider, null, "memoria", false, null, null, null);
        typeof(LocalWorkbench).GetField("_embeddings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(work,
            new DocumentEmbeddingConfiguration(Flat.Vectors, 30, () => new Flat(), () => new("sintetico", Flat.Vectors.Model, new string('a', 64), "Sintético")));
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var settings = new ProductSettings { StateDirectory = state }; settings.Overlay(new() { ["--state"] = state });
        var context = new ProductContext
        {
            Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = new(1), Ui = "product", McpEnabled = true, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false,
            IdentityEnabled = identity, IsAdmin = http => http.Request.Headers["X-Rol"] == "admin", CanContribute = http => http.Request.Headers["X-Rol"] != "lector", Memory = new(new TeamMemoryStore(state), work, identity, sources)
        };
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, port); k.Limits.MaxRequestBodySize = 8192; });
        var app = builder.Build();
        app.Use((http, next) =>
        {
            if (http.Request.Headers["X-Persona"].ToString() is { Length: > 0 } person)
                http.Items[RequestIdentity.PrincipalKey] = new IdentityPrincipal(person, "S-1-5-21-" + person.Length, [], http.Request.Path == "/mcp" ? "Bearer" : "sintetico") { ServiceGrants = http.Request.Headers["X-Servicio"].Count == 0 ? null : [] };
            if (http.Request.Headers["X-Invitado"].Count == 0) return next(http);
            async Task Restricted() { using var reader = DocumentReaderScope.Enter(new(new HashSet<string>())); await next(http); }
            return Restricted();
        });
        ProductEndpoints.Map(app, context); McpHttpEndpoint.Map(app, context);
        await app.StartAsync();
        return new("http://127.0.0.1:" + port, app, async () => { System.IO.File.WriteAllText(file, "# Conciliación bancaria\n\nAhora la conciliación bancaria se hace cada semana."); Policy("El reembolso de viajes en tren tarda 45 días y se pide en 5 días."); Reserved(15); await Publish(); }, codeRoot);
    }
}

internal sealed class Clock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class Flat : IDocumentEmbeddings
{
    internal static readonly DocumentVectorSpace Vectors = new("sintetico-memoria", "revision-1", 2);
    public DocumentVectorSpace Space => Vectors;
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text, CancellationToken token) => Task.FromResult(text.Select(_ => new double[] { 1, 0 }).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text, CancellationToken token) => EmbedDocumentsAsync(text, token);
    public void Dispose() { }
}
