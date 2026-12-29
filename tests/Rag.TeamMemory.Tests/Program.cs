using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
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

    // Copia de seguridad y espacio de trabajo portátil la incluyen.
    Check("copia-de-seguridad-la-incluye", BackupIncludes(state, Path.Combine(root, "copia")));
}

// ---------------------------------------------------------------- HTTP y MCP
foreach (var identity in new[] { true, false })
{
    var tag = identity ? "con-cuentas" : "acceso-abierto";
    var host = await Host.Start(Path.Combine(root, tag), identity); using var client = new HttpClient { BaseAddress = new(host.Origin) };
    async Task<(int Status, JsonElement Body)> Send(HttpMethod method, string route, object? body = null, string person = "ana", string role = "autor", bool sameOrigin = true)
    {
        using var request = new HttpRequestMessage(method, route);
        if (identity) request.Headers.Add("X-Persona", person); request.Headers.Add("X-Rol", role);
        if (sameOrigin && method != HttpMethod.Get) request.Headers.Add("Origin", host.Origin);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request); var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonDocument.Parse(text).RootElement : JsonSerializer.SerializeToElement(text));
    }
    async Task<(bool Error, string Text, JsonElement Data)> Tool(string name, object arguments, string person = "agente-a", string role = "autor")
    {
        var (status, body) = await Send(HttpMethod.Post, "/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments } }, person, role, sameOrigin: false);
        if (status != 200 || !body.TryGetProperty("result", out var result)) throw new InvalidOperationException($"MCP {status}: {body}");
        return (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!, result.TryGetProperty("structuredContent", out var data) ? data : default);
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
    await host.Republish();
    var documentedId = documented.Data.GetProperty("entrada").GetProperty("id").GetString()!;
    var gone = (await Tool("consultar-contexto", new { id = documentedId })).Data.GetProperty("entrada").GetProperty("evidencias")[0];
    Check(tag + "-cita-de-documento-cambiado-se-marca", gone.GetProperty("estado").GetString() == "no-disponible" && !gone.TryGetProperty("documento", out _));
    Check(tag + "-entrada-con-cita-perdida-aun-se-puede-cambiar", !(await Tool("actualizar-contexto", new { id = documentedId, revision = 1, cuerpo = "Sigue igual", evidencias = new[] { new { tipo = "documento", referencia = reference } } })).Error);

    // Rutas de la pantalla.
    var overview = (await Send(HttpMethod.Get, "/api/team-memory", role: "lector")).Body;
    Check(tag + "-resumen-segun-el-rol", !overview.GetProperty("puedeEscribir").GetBoolean() && !overview.GetProperty("puedeBorrar").GetBoolean() && overview.GetProperty("proyectos")[0].GetProperty("nombre").GetString() == "Pagos");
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
internal sealed class Host(string origin, WebApplication app, Func<Task> republish)
{
    public string Origin => origin;
    public Task Republish() => republish();
    public async Task Stop() { await app.StopAsync(); await app.DisposeAsync(); }

    public static async Task<Host> Start(string root, bool identity)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "carpeta")).FullName; var state = Path.Combine(root, "estado");
        var file = Path.Combine(input, "conciliacion.md");
        System.IO.File.WriteAllText(file, "# Conciliación bancaria\n\nLa conciliación bancaria se hace cada día antes de las diez.");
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
        var work = new LocalWorkbench(state, null, provider, null, "memoria", false, null, null, null);
        typeof(LocalWorkbench).GetField("_embeddings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(work,
            new DocumentEmbeddingConfiguration(Flat.Vectors, 30, () => new Flat(), () => new("sintetico", Flat.Vectors.Model, new string('a', 64), "Sintético")));
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var settings = new ProductSettings { StateDirectory = state }; settings.Overlay(new() { ["--state"] = state });
        var context = new ProductContext
        {
            Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = new(1), Ui = "product", McpEnabled = true, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false,
            IdentityEnabled = identity, IsAdmin = http => http.Request.Headers["X-Rol"] == "admin", CanContribute = http => http.Request.Headers["X-Rol"] != "lector", Memory = new(new TeamMemoryStore(state), work, identity)
        };
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, port); k.Limits.MaxRequestBodySize = 8192; });
        var app = builder.Build();
        app.Use((http, next) =>
        {
            if (http.Request.Headers["X-Persona"].ToString() is { Length: > 0 } person)
                http.Items[RequestIdentity.PrincipalKey] = new IdentityPrincipal(person, "S-1-5-21-" + person.Length, [], http.Request.Path == "/mcp" ? "Bearer" : "sintetico");
            return next(http);
        });
        ProductEndpoints.Map(app, context); McpHttpEndpoint.Map(app, context);
        await app.StartAsync();
        return new("http://127.0.0.1:" + port, app, async () => { System.IO.File.WriteAllText(file, "# Conciliación bancaria\n\nAhora la conciliación bancaria se hace cada semana."); await Publish(); });
    }
}

internal sealed class Flat : IDocumentEmbeddings
{
    internal static readonly DocumentVectorSpace Vectors = new("sintetico-memoria", "revision-1", 2);
    public DocumentVectorSpace Space => Vectors;
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text, CancellationToken token) => Task.FromResult(text.Select(_ => new double[] { 1, 0 }).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text, CancellationToken token) => EmbedDocumentsAsync(text, token);
    public void Dispose() { }
}
