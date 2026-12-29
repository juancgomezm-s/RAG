using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;

const string Id = "catalogo";
if (args[0] == "seed") { await Measure.Seed(Path.GetFullPath(args[1]), int.Parse(args[2])); return; }
if (args[0] == "probe") { Measure.Probe(Path.GetFullPath(args[1])); return; }
if (args[0] == "child") { await Child(args[1], args[2], args[3..]); return; }

var root = Path.GetFullPath(args[1]);
if (Directory.Exists(root)) throw new ArgumentException("Use una salida nueva.");
Directory.CreateDirectory(root);
var passed = 0;
void Check(string name, bool pass, string detail = "")
{
    Console.WriteLine((pass ? "PASS " : "FAIL ") + name + (detail.Length > 0 ? " · " + detail : ""));
    if (!pass) throw new Exception(name);
    passed++;
}
void Rejects(string name, Action action, string fragment)
{
    try { action(); }
    catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or JsonException or LocalWorkspaceBackupException)
    { Check(name, ex.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase), ex.Message); return; }
    Check(name, false, "no se rechazó");
}
static string Sha(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
static string CatalogFile(string state) => Path.Combine(state, WorkspaceCatalog.FileName);
static DocumentLibraryState Library(string state) => new WorkspaceStore(state).Read(s => s.DocumentLibraries![Id]);
static string Exact(string state) => Wire.Encode(Library(state));
static LibraryCatalogPointer? Pointer(string state) => new WorkspaceStore(state).Read(s => s.DocumentCatalog?.GetValueOrDefault(Id));
static void Fresh() => Workspace.ReleaseLibraryIndexes();
static DocumentHybridContextSpec Spec(string query) => new(new DocumentHybridSearchSpec(query, DocumentHybridMode.Hybrid, Match: "any", LexicalWindow: 20, VectorWindow: 20, TopK: 8), MaxSegments: 24);
static async Task<string> Search(string state, string query)
{
    using var e = new BagOfWordsEmbeddings(32);
    var result = await new Workspace(state).SearchDocumentLibraryAsync(Id, Spec(query), e);
    return result.Context is not { } c ? "" : string.Join("|", c.Search.Hits.Select(h => $"{h.UnitPath}:{h.Citation.Id}:{h.FusionScore:F9}"));
}
static async Task<string> Seed(string folder, int documents)
{
    var input = Path.Combine(folder, "input"); Directory.CreateDirectory(input);
    for (var i = 0; i < documents; i++) File.WriteAllText(Path.Combine(input, $"doc-{i:000}.txt"), $"FICTICIO documento {i} con inventario, conciliación y clave{i}.");
    var state = Path.Combine(folder, "state"); var core = new Workspace(state);
    core.RegisterIndexedDocumentLibrary(Id, input);
    var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Catálogo sintético");
    core.ApplyDocumentMaintenance(Id, input, register, core.PreviewDocumentMaintenance(Id, input, register).Id);
    core.AddDocumentMaintenanceBatch(Id, input, 1, Guid.NewGuid(), Enumerable.Range(0, documents).Select(i => $"doc-{i:000}.txt").ToList());
    using var embeddings = new BagOfWordsEmbeddings(32);
    var result = await core.SyncDocumentLibraryAsync(Id, input, embeddings, maxDocuments: 1000, previewId: core.PreviewLibraryRefresh(Id).Id);
    if (result.Outcome != LibrarySyncOutcome.Published) throw new Exception("Semilla sin publicar: " + result.Library.Blocked);
    for (var i = 0; i < documents; i++) core.SetDocumentLibraryAccess(Id, $"doc-{i:000}.txt", true);
    return state;
}
static void Apply(string state, bool rollback)
{
    var core = new Workspace(state); var preview = core.PreviewDocumentLibraryCatalog(Id, rollback);
    core.ApplyDocumentLibraryCatalog(Id, preview.PreviewId!, true, rollback);
}
static void Sql(string file, string sql)
{
    using var c = new SqliteConnection($"Data Source={file};Pooling=False"); c.Open();
    using var k = c.CreateCommand(); k.CommandText = sql; k.ExecuteNonQuery();
}
static Process Spawn(params string[] arguments)
{
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardError = true };
    foreach (var a in new[] { typeof(Measure).Assembly.Location, "child" }.Concat(arguments)) start.ArgumentList.Add(a);
    return Process.Start(start)!;
}
static async Task<int> Wait(Process p)
{
    var error = p.StandardError.ReadToEndAsync();
    try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)); } finally { if (!p.HasExited) p.Kill(); }
    if (p.ExitCode is not 0 and not 77) Console.WriteLine(await error);
    return p.ExitCode;
}

// ---- 1. Orden, diferencias y manifiesto pendiente: 400 cambios al azar, comparados con lo que se relee del disco.
{
    var folder = Path.Combine(root, "model"); Directory.CreateDirectory(folder);
    var random = new Random(20261222); var catalog = new WorkspaceCatalog(folder, false); var space = new DocumentVectorSpace("m", "1", 4);
    LibraryDocument Doc(int n, int version = 0) => new($"r{n:0000}", $"v{n}-{version}", $"carpeta/año {n}.txt", n + version, new string('a', 64));
    LibrarySync Sync(List<LibraryDocument> d) => new(Guid.NewGuid().ToString("N"), space, d, d.Where(_ => random.Next(4) > 0).Select(x => new LibraryCheckpoint(x, "res-" + x.VersionId, []) { SegmentCount = random.Next(9) }).ToList());
    List<LibraryDocument> Mutate(List<LibraryDocument> source)
    {
        var d = source.ToList();
        for (var i = random.Next(6); i >= 0; i--)
            switch (random.Next(4))
            {
                case 0: { var n = random.Next(5000); if (d.All(x => x.ResourceId != Doc(n).ResourceId)) d.Insert(random.Next(d.Count + 1), Doc(n)); break; }
                case 1: if (d.Count > 0) d.RemoveAt(random.Next(d.Count)); break;
                case 2: if (d.Count > 0) { var at = random.Next(d.Count); d[at] = d[at] with { VersionId = d[at].VersionId + "x", Bytes = random.Next(999) }; } break;
                default: if (d.Count > 1) { var at = random.Next(d.Count); var moved = d[at]; d.RemoveAt(at); d.Insert(random.Next(d.Count + 1), moved); } break;
            }
        return d;
    }
    var state = new WorkspaceState { DocumentLibraries = new() { ["m"] = new("m", "C:/ficticio", null, null, [], null) { Storage = "sqlite-index/1" } }, DocumentCatalog = new() { ["m"] = LibraryCatalogPointer.New } };
    var ok = true;
    for (var step = 0; step < 400 && ok; step++)
    {
        var l = state.DocumentLibraries!["m"];
        l = random.Next(7) switch
        {
            0 or 1 => l with { Pending = Sync(Mutate(l.Pending?.Documents ?? l.Published?.Manifest.Documents ?? [])) },
            2 when l.Pending is not null => l with { Published = new(l.Pending, null, DateTimeOffset.UnixEpoch.AddSeconds(step)), Pending = null },
            3 => l with { Pending = null },
            4 => l with { Revoked = Enumerable.Range(0, random.Next(20)).Select(i => $"r{random.Next(9000)}-{i}").ToList(), ReadAudiences = random.Next(2) == 0 ? null : new(StringComparer.Ordinal) { ["r1"] = ["b", "a"], ["r" + step] = [] } },
            5 => l with { Maintenance = new(step, "Título ñ", step % 2 == 0, Enumerable.Range(0, random.Next(9)).ToDictionary(i => $"k{i * random.Next(1, 4)}-{i}", i => new MaintainedDocument($"k{i}", "p", "q", false, false, null)), new() { ["z"] = "1", ["a"] = "2" }, [new(step, Guid.NewGuid(), "", "", default, LibraryMaintenanceAction.Register, "t", true, null, null)]) },
            _ => l with { AccessRevision = step }
        };
        state.DocumentLibraries["m"] = l; var expected = Wire.Encode(l);
        var before = state.DocumentCatalog!["m"];
        var prepared = catalog.Prepare(state); catalog.Commit(prepared);
        if (step % 5 == 0) WorkspaceCatalog.ReleaseCache();
        state = new WorkspaceState { DocumentLibraries = new() { ["m"] = WorkspaceCatalog.Light(l) }, DocumentCatalog = prepared.Pointers };
        catalog.Hydrate(state); WorkspaceCatalog.Verify(folder, state);
        ok = Wire.Encode(state.DocumentLibraries!["m"]) == expected && prepared.Pointers["m"].Revision >= before.Revision;
        if (step % 9 == 0) { state.DocumentLibraries["m"] = l with { Revoked = ["no-confirmado"] }; catalog.Prepare(state); WorkspaceCatalog.ReleaseCache();
            state = new WorkspaceState { DocumentLibraries = new() { ["m"] = WorkspaceCatalog.Light(l) }, DocumentCatalog = prepared.Pointers }; catalog.Hydrate(state); ok &= Wire.Encode(state.DocumentLibraries!["m"]) == expected; }
    }
    Check("random-changes-round-trip-exactly-with-uncommitted-revisions", ok);
}

// ---- 2. Identidad, citas y migración en los dos sentidos.
var main = await Seed(Path.Combine(root, "main"), 12);
Check("new-indexed-library-uses-the-catalog", Pointer(main) is { Rows: > 0 } && File.Exists(CatalogFile(main)));
Check("workspace-json-keeps-no-documents", !File.ReadAllText(Path.Combine(main, "workspace.json")).Contains("doc-003.txt"));
var exact = Exact(main); var hits = await Search(main, "inventario clave3");
var evidence = hits.Split('|')[0].Split(':')[1];
Check("search-has-citations", hits.Length > 0 && new Workspace(main).ResolveDocumentLibraryCitation(Id, evidence).Document is not null);
Apply(main, rollback: true); Fresh();
Check("rollback-to-single-manifest-is-exact", Pointer(main) is null && Exact(main) == exact && File.ReadAllText(Path.Combine(main, "workspace.json")).Contains("doc-003.txt"));
Check("same-hits-and-citation-ids-inline", await Search(main, "inventario clave3") == hits && new Workspace(main).ResolveDocumentLibraryCitation(Id, evidence).Document is not null);
new Workspace(main).SetDocumentLibraryAccess(Id, "doc-011.txt", false);
Check("inline-library-stays-inline-until-migrated", Pointer(main) is null);
var stale = new Workspace(main).PreviewDocumentLibraryCatalog(Id); exact = Exact(main);
new Workspace(main).SetDocumentLibraryAccess(Id, "doc-011.txt", true);
Rejects("stale-preview-rejected", () => new Workspace(main).ApplyDocumentLibraryCatalog(Id, stale.PreviewId!, true), "obsoleta");
Rejects("unconfirmed-migration-rejected", () => new Workspace(main).ApplyDocumentLibraryCatalog(Id, stale.PreviewId!, false), "Confirma");
using (var cancelled = new CancellationTokenSource())
{
    var preview = new Workspace(main).PreviewDocumentLibraryCatalog(Id); cancelled.Cancel(); var stopped = false;
    try { new Workspace(main).ApplyDocumentLibraryCatalog(Id, preview.PreviewId!, true, false, cancelled.Token); } catch (OperationCanceledException) { stopped = true; }
    Check("cancelled-migration-changes-nothing", stopped && Pointer(main) is null);
}
exact = Exact(main); Apply(main, rollback: false); Fresh();
Check("migration-to-catalog-is-exact", Pointer(main) is { Revision: 1 } && Exact(main) == exact && await Search(main, "inventario clave3") == hits);
Check("already-catalogued-is-blocked", !new Workspace(main).PreviewDocumentLibraryCatalog(Id).CanApply);

// ---- 3. Escrituras pequeñas y revocación.
var core = new Workspace(main); var pointer = Pointer(main)!; var catalogSha = Sha(CatalogFile(main));
new WorkspaceStore(main).Update(s => { s.DocumentLibraries![Id] = s.DocumentLibraries[Id] with { AccessRevision = s.DocumentLibraries[Id].AccessRevision + 1 }; return true; });
Check("small-field-writes-no-rows", Pointer(main) == pointer && Sha(CatalogFile(main)) == catalogSha);
core.SetDocumentLibraryAccess(Id, "doc-003.txt", false);
long touched; using (var c = new SqliteConnection($"Data Source={CatalogFile(main)};Pooling=False"))
{ c.Open(); using var k = c.CreateCommand(); k.CommandText = "SELECT COUNT(*) FROM entries WHERE from_rev=$r OR to_rev=$r"; k.Parameters.AddWithValue("$r", Pointer(main)!.Revision); touched = (long)k.ExecuteScalar()!; }
Check("revocation-touches-one-row", touched == 1, $"{touched} fila(s)");
Check("revoked-document-leaves-search", !(await Search(main, "clave3")).Contains("doc-003.txt"));
Rejects("revoked-citation-denied", () => new Workspace(main).ResolveDocumentLibraryCitation(Id, evidence), "");
Check("other-process-sees-revocation", await Wait(Spawn("expect-hidden", main, "doc-003.txt")) == 0);
Check("child-process-restores-access", await Wait(Spawn("access", main, "doc-003.txt", "true")) == 0);
Check("this-process-sees-the-other-one", (await Search(main, "clave3")).Contains("doc-003.txt"));
var page = core.ListDocumentLibraryAdministrationPage(Id, 5, 3)!; var admin = core.GetDocumentLibraryAdministration(Id)!;
Check("page-equals-administration", page.Total == 12 && Wire.Encode(page.Documents) == Wire.Encode(admin.Documents.OrderBy(d => d.Document.Path, StringComparer.Ordinal).Skip(5).Take(3)));
Check("page-filters", core.ListDocumentLibraryAdministrationPage(Id, 0, 10, "DOC-01")!.Total == 2 && core.ListDocumentLibraryAdministrationPage("otra", 0, 10) is null);
Check("shared-instance-never-changes-in-place", WorkspaceCatalog.SharedInstanceIntact(main, Id));

// Otro proceso devuelve la biblioteca al manifiesto único: este suelta su copia compartida al leer.
{
    int Shared() => ((System.Collections.IDictionary)typeof(WorkspaceCatalog).GetField("Cache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!)
        .Keys.Cast<string>().Count(key => key.StartsWith(Path.GetFullPath(main) + "\n", StringComparison.OrdinalIgnoreCase));
    _ = Exact(main); var held = Shared();
    var moved = await Wait(Spawn("inline", main)) == 0; _ = new Workspace(main).GetDocumentLibraryStatus(Id);
    Check("copy-of-a-library-moved-by-another-process-is-released", held == 1 && moved && Pointer(main) is null && Shared() == 0);
    Apply(main, rollback: false);
}

// Los identificadores guardados dependen de estos bytes: por bloques deben salir exactamente iguales que construyendo el texto.
{
    var random = new Random(7); var space = new DocumentVectorSpace("prueba \"ñ\"", "1", 32); var same = true;
    string Text() => string.Concat(Enumerable.Range(0, random.Next(0, 60)).Select(_ => random.Next(8) switch
        { 0 => "\"", 1 => "\\", 2 => "\r\n\t\0", 3 => "ñÁ€", 4 => "😀", 5 => "<&'+`>/", 6 => "\ud83d", _ => "a b" }));
    foreach (var count in new[] { 0, 1, 2, 37, 900 })
    {
        var documents = Enumerable.Range(0, count).Select(i => new LibraryDocument(Text(), Text(), Text(), i, Text()) { IdentityPath = i % 3 == 0 ? Text() : null }).ToList();
        var library = Text();
        same &= WireIdentity.Of(documents, "library-manifest/1", library, Wire.Encode(space)) == Wire.Id("library-manifest/1", library, Wire.Encode(space), Wire.Encode(documents));
        same &= WireIdentity.Of(documents) == Wire.Id(Wire.Encode(documents));
    }
    Check("streamed-identity-equals-the-stored-one", same);
}
// Un manifiesto grande no debe dejar búferes gigantes retenidos en el proceso.
{
    var documents = Enumerable.Range(0, 20_000).Select(i => { var sha = Wire.Hash("d" + i); return new LibraryDocument(sha, sha, $"carpeta/documento-{i:00000}.txt", i, sha); }).ToList();
    _ = WireIdentity.Of(documents.Take(1).ToList(), "x"); // metadatos del serializador
    var before = GC.GetAllocatedBytesForCurrentThread();
    _ = WireIdentity.Of(documents, "library-manifest/1", "x");
    Check("manifest-identity-memory-does-not-grow-with-documents", GC.GetAllocatedBytesForCurrentThread() - before < 1024 * 1024);
}

// ---- 4. Procesos concurrentes.
{
    var children = Enumerable.Range(0, 4).Select(i => Spawn("toggle", main, $"doc-{i:000}.txt", $"doc-{i + 4:000}.txt")).ToList();
    var reads = 0; while (children.Any(c => !c.HasExited)) { _ = Exact(main); reads++; await Task.Delay(5); }
    var codes = await Task.WhenAll(children.Select(Wait)); Fresh();
    var denied = new Workspace(main).GetDocumentLibraryAdministration(Id)!.Documents.Where(d => !d.Allowed).Select(d => d.Document.Path).Order().ToList();
    Check("four-writers-lose-nothing", codes.All(c => c == 0) && denied.SequenceEqual(["doc-000.txt", "doc-001.txt", "doc-002.txt", "doc-003.txt"]), $"{reads} lecturas simultáneas; ocultos: {string.Join(", ", denied)}");
    for (var i = 0; i < 4; i++) core.SetDocumentLibraryAccess(Id, $"doc-{i:000}.txt", true);
}

// ---- 5. Muerte del proceso entre las filas y workspace.json; reanudación y cancelación.
var inputs = Path.Combine(root, "main", "input");
{
    exact = Exact(main); pointer = Pointer(main)!; var json = Sha(Path.Combine(main, "workspace.json"));
    Check("child-dies-before-commit", await Wait(Spawn("die-access", main, "doc-005.txt")) == 77);
    long orphans; using (var c = new SqliteConnection($"Data Source={CatalogFile(main)};Pooling=False"))
    { c.Open(); using var k = c.CreateCommand(); k.CommandText = $"SELECT MAX(revision) FROM heads"; orphans = (long)k.ExecuteScalar()!; }
    Fresh();
    Check("rows-were-written-but-not-committed", orphans == pointer.Revision + 1 && Sha(Path.Combine(main, "workspace.json")) == json);
    Check("previous-revision-still-exact", Exact(main) == exact && WorkspaceStore.OpenReadOnly(main).Read(s => Wire.Encode(s.DocumentLibraries![Id])) == exact);
    core.SetDocumentLibraryAccess(Id, "doc-006.txt", false); Fresh();
    Check("next-write-discards-the-orphan", Library(main).Revoked.Count == 1 && Pointer(main)!.Revision == pointer.Revision + 1);
    core.SetDocumentLibraryAccess(Id, "doc-006.txt", true);

    for (var i = 12; i < 18; i++) File.WriteAllText(Path.Combine(inputs, $"doc-{i:000}.txt"), $"FICTICIO documento {i} inventario clave{i}.");
    core.AddDocumentMaintenanceBatch(Id, inputs, Library(main).Maintenance!.Revision, Guid.NewGuid(), Enumerable.Range(12, 6).Select(i => $"doc-{i:000}.txt").ToList());
    var publication = Library(main).Published!.Manifest.Id;
    Check("child-dies-while-publishing", await Wait(Spawn("die-sync", main, inputs)) == 77); Fresh();
    var half = Library(main);
    Check("pending-survives-and-publication-stays", half.Published!.Manifest.Id == publication && half.Pending is { Completed.Count: > 0 } p && p.Completed.Count < p.Documents.Count, $"{half.Pending?.Completed.Count} de {half.Pending?.Documents.Count}");
    using var cancel = new CancellationTokenSource(); using var slow = new CancellingEmbeddings(cancel);
    var cancelling = new Workspace(main);
    var stopped = false; try { await cancelling.SyncDocumentLibraryAsync(Id, inputs, slow, maxDocuments: 1, cancellation: cancel.Token, previewId: cancelling.PreviewLibraryRefresh(Id).Id); } catch (OperationCanceledException) { stopped = true; }
    Fresh(); Check("cancelled-sync-keeps-publication", stopped && Library(main).Published!.Manifest.Id == publication && Library(main).Pending!.Completed.Count == half.Pending!.Completed.Count);
    using var embeddings = new BagOfWordsEmbeddings(32);
    var remaining = Library(main).Pending!.Documents.Count - Library(main).Pending!.Completed.Count;
    var done = await new Workspace(main).SyncDocumentLibraryAsync(Id, inputs, embeddings, maxDocuments: 1000, previewId: new Workspace(main).PreviewLibraryRefresh(Id).Id); Fresh();
    Check("resume-embeds-only-the-rest", done.Outcome == LibrarySyncOutcome.Published && done.Library.PublishedDocuments == 18 && embeddings.DocumentTexts <= remaining, $"{embeddings.DocumentTexts} textos para {remaining} pendientes");
    Check("citations-survive-the-new-publication", new Workspace(main).ResolveDocumentLibraryCitation(Id, evidence).Document is not null);
    // Volver a un contenido ya publicado reutiliza su comprobante, aunque los pasos completados quedaran en otro orden.
    var first = done.Library.PublishedId; var file = Path.Combine(inputs, "doc-004.txt"); var text = File.ReadAllText(file); var ids = new List<string?>();
    foreach (var version in new[] { "FICTICIO edición B.", text, "FICTICIO edición B.", text })
    {
        File.WriteAllText(file, version); var again = new Workspace(main);
        ids.Add((await again.SyncDocumentLibraryAsync(Id, inputs, embeddings, maxDocuments: 1000, previewId: again.PreviewLibraryRefresh(Id).Id)).Library.PublishedId);
    }
    Check("returning-to-published-content-works", ids[1] == first && ids[3] == first && ids[0] == ids[2] && ids[0] != first);
    Check("shared-instance-intact-after-publishing", WorkspaceCatalog.SharedInstanceIntact(main, Id));
}

// ---- 6. Respaldo, archivo ausente, filas alteradas y archivos de revisiones distintas.
{
    exact = Exact(main); var old = Path.Combine(root, "old.sqlite"); File.Copy(CatalogFile(main), old);
    Fresh(); Rejects("leftovers-of-dead-processes-block-a-backup", () => LocalWorkspaceBackup.Create(main, Path.Combine(root, "no.zip"), true), "temporal");
    foreach (var leftover in Directory.GetFiles(main, "*.tmp")) File.Delete(leftover); // las dos muertes provocadas arriba
    File.WriteAllText(CatalogFile(main) + "-journal", "");
    Rejects("unfinished-catalog-journal-blocks-a-backup", () => LocalWorkspaceBackup.Create(main, Path.Combine(root, "no.zip"), true), "temporal");
    File.Delete(CatalogFile(main) + "-journal");
    var package = Path.Combine(root, "backup.zip"); LocalWorkspaceBackup.Create(main, package, true); LocalWorkspaceBackup.Verify(package);
    var restored = Path.Combine(root, "restored"); LocalWorkspaceBackup.RestoreForVerification(package, restored); Fresh();
    Check("backup-restores-the-exact-library", Exact(restored) == exact && Pointer(restored) == Pointer(main));
    File.Move(CatalogFile(restored), CatalogFile(restored) + ".fuera"); Fresh();
    Rejects("missing-catalog-is-an-error", () => Exact(restored), "Falta el catálogo");
    Rejects("missing-catalog-blocks-writes", () => new Workspace(restored).SetDocumentLibraryAccess(Id, "doc-001.txt", false), "Falta el catálogo");
    Check("missing-catalog-is-never-recreated", !File.Exists(CatalogFile(restored)));
    Rejects("incomplete-state-cannot-be-backed-up", () => LocalWorkspaceBackup.Create(restored, Path.Combine(root, "bad.zip"), true), "");
    File.Move(CatalogFile(restored) + ".fuera", CatalogFile(restored));
    Sql(CatalogFile(restored), "UPDATE entries SET json=replace(json,'doc-001','doc-901') WHERE kind='d' AND json LIKE '%doc-001%'"); Fresh();
    Rejects("altered-row-is-detected", () => Exact(restored), "no coincide");
    new Workspace(main).SetDocumentLibraryAccess(Id, "doc-001.txt", false); new Workspace(main).SetDocumentLibraryAccess(Id, "doc-002.txt", false);
    File.Copy(old, CatalogFile(restored), true); File.Copy(Path.Combine(main, "workspace.json"), Path.Combine(restored, "workspace.json"), true); Fresh();
    Rejects("catalog-of-another-revision-is-detected", () => Exact(restored), "no coincide");
}

// ---- 7. De una biblioteca legada al índice y de vuelta.
{
    var folder = Path.Combine(root, "legacy"); var input = Path.Combine(folder, "input"); Directory.CreateDirectory(input); var state = Path.Combine(folder, "state");
    for (var i = 0; i < 4; i++) File.WriteAllText(Path.Combine(input, $"doc-{i:000}.txt"), $"FICTICIO legado {i} inventario clave{i}.");
    using var embeddings = new BagOfWordsEmbeddings(32); var legacy = new Workspace(state);
    await legacy.SyncDocumentLibraryAsync(Id, input, embeddings);
    var original = Wire.Encode(Library(state) with { IndexMigration = null }); Check("legacy-library-has-no-catalog", Library(state).Storage is null && Pointer(state) is null);
    var forward = legacy.PreviewDocumentLibraryMigration(Id); legacy.ApplyDocumentLibraryMigration(Id, forward.PreviewId!, true);
    Check("index-migration-enters-the-catalog", Pointer(state) is not null && Library(state).Storage == "sqlite-index/1");
    var back = legacy.PreviewDocumentLibraryMigration(Id, true); legacy.ApplyDocumentLibraryMigration(Id, back.PreviewId!, true, true); Fresh();
    Check("index-rollback-leaves-the-catalog-exact", Pointer(state) is null && Wire.Encode(Library(state) with { IndexMigration = null }) == original);
}
File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed, synthetic = true }));
Console.WriteLine($"{passed} comprobaciones");

static WorkspaceStore Store(Workspace core) => (WorkspaceStore)typeof(Workspace).GetField("_store", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(core)!;
static async Task Child(string action, string state, string[] rest)
{
    var core = new Workspace(state);
    switch (action)
    {
        case "expect-hidden": Environment.ExitCode = core.GetDocumentLibraryAdministration(Id)!.Documents.Single(d => d.Document.Path == rest[0]).Allowed ? 1 : 0; break;
        case "access": core.SetDocumentLibraryAccess(Id, rest[0], bool.Parse(rest[1])); break;
        case "inline": core.ApplyDocumentLibraryCatalog(Id, core.PreviewDocumentLibraryCatalog(Id, true).PreviewId!, true, true); break;
        case "toggle":
            for (var i = 0; i < 15; i++)
                for (var attempt = 0; ; attempt++)
                    try { core.SetDocumentLibraryAccess(Id, rest[0], i % 2 != 0); core.SetDocumentLibraryAccess(Id, rest[1], i % 2 == 0); break; }
                    catch (IOException) when (attempt < 400) { await Task.Delay(10); }
            break;
        case "die-access": Store(core).BeforeStateReplace = _ => Environment.Exit(77); core.SetDocumentLibraryAccess(Id, rest[0], false); break;
        case "die-sync":
        {
            using var embeddings = new BagOfWordsEmbeddings(32);
            await core.SyncDocumentLibraryAsync(Id, rest[0], embeddings, maxDocuments: 3, previewId: core.PreviewLibraryRefresh(Id).Id);
            Store(core).BeforeStateReplace = _ => Environment.Exit(77);
            await core.SyncDocumentLibraryAsync(Id, rest[0], embeddings, maxDocuments: 1000, previewId: core.PreviewLibraryRefresh(Id).Id); break;
        }
    }
}

/// <summary>Cancels while the vectors of a document are being requested.</summary>
internal sealed class CancellingEmbeddings(CancellationTokenSource source) : IDocumentEmbeddings
{
    public DocumentVectorSpace Space { get; } = new("prueba-bolsa-de-palabras", "1", 32);
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) { source.Cancel(); cancellation.ThrowIfCancellationRequested(); throw new OperationCanceledException(); }
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => throw new NotSupportedException();
    public void Dispose() { }
}
