// Calidad de la búsqueda: que una pregunta sobre un producto no traiga otro. Catálogo ficticio, sin inferencia ni red.
// Cada caso de orden se compara entre el almacén anterior y el índice SQLite, que deben dar los mismos pasajes.
using System.Reflection;
using System.Text;
using Rag.Core;
using Rag.Web;

var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new ArgumentException("Usa una salida nueva.");
Directory.CreateDirectory(root);
var rows = new List<object>(); var failures = 0;
void Check(string name, bool pass, string detail = "")
{
    rows.Add(new { name, pass, detail });
    if (!pass) failures++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}{(pass || detail.Length == 0 ? "" : ": " + detail)}");
    File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(rows));
}

SectionCases.Run(Check);
await WritingCases.Run(Check);
WritingCases.Amounts(Check);
await AnswerCases.Run(Check);
AnswerCases.Search(Check);
PriceCases.Run(Check);
await PriceCases.Citations(Check);

// ---- Catálogo: una ficha por producto. Las palabras «sirve», «ingredientes» o «beneficios» están en casi todas.
(string Name, string File, string Text)[] products =
[
    ("Solvara", "solvara.txt", "SOLVARA® Bebida instantánea en polvo.\nTip de consumo: antes de tus alimentos.\nContiene 28 sobres. Extracto de romero verde.\n"),
    ("Nubelia", "nubelia.txt", "NUBELIA® Champú para el cabello que sirve para todo tipo de cabello.\nIngredientes: extracto de coco. Ingredientes naturales para que el cabello brille.\n"),
    ("Tromix", "tromix.txt", "TROMIX™ Máscara para pestañas que sirve para dar volumen.\nIngredientes: cera de abeja. Los ingredientes del producto son para uso externo.\n"),
    ("Perlana", "perlana.txt", "PERLANA® Crema para manos.\nBeneficios: suaviza la piel. Ingredientes: manteca de karité y aceite de uva.\n"),
    ("Gel moldeador", "moldeador.txt", "LÍNEA CAPILAR\nGEL MOLDEADOR para el peinado. Fijación media sin residuos.\n"),
    ("Gel limpiador", "limpiador.txt", "GEL LIMPIADOR para la piel del rostro. Uso diario.\n"),
    ("Gel frío", "frio.txt", "GEL FRÍO para masaje. Gel de uso externo que refresca la piel.\n"),
    ("Hidratación", "hidratacion.txt", "Suero de hidratación profunda para la línea de expresión.\n"),
    ("Envíos", "envios.txt", "Los envíos salen los martes. El pedido llega en tres días hábiles.\n"),
    ("Garantía", "garantia.txt", "La garantía cubre defectos de fabricación durante un año.\n"),
    ("X200", "x200.txt", "Báscula X200 para cocina. Pesa hasta cinco kilos.\n"),
    ("X300", "x300.txt", "Báscula X300 para cocina. Pesa hasta diez kilos y sirve para hornear.\n")
];
var input = Path.Combine(root, "fichas"); Directory.CreateDirectory(input);
foreach (var product in products) File.WriteAllText(Path.Combine(input, product.File), product.Text);
using var embeddings = new Constant();
await PriceCases.Answer(root, embeddings, Check);
SubjectCases.Words(Check);
await SubjectCases.Answer(root, embeddings, Check);
const string id = "catalogo";
var external = new Workspace(Path.Combine(root, "externo")); external.Initialize();
external.CreateExternalIndexDocumentLibrary(id, input);
while ((await external.SyncDocumentLibraryAsync(id, input, embeddings, maxDocuments: 8)).Outcome == LibrarySyncOutcome.Pending) { }
var indexed = new Workspace(Path.Combine(root, "indice"));
indexed.RegisterIndexedDocumentLibrary(id, input);
await indexed.SyncDocumentLibraryAsync(id, input, embeddings, maxDocuments: 100);

DocumentHybridContextSpec Spec(string query, DocumentHybridMode mode, bool focus = true, bool ranked = true, int top = 3) =>
    new(new(query, mode, Match: "any", TopK: top) { TermRanking = ranked ? InformativeRanking.Version : null, FocusTerms = ranked && focus });
async Task<(List<string> Paths, DocumentHybridReport Report)> Ask(string query, DocumentHybridMode mode = DocumentHybridMode.Hybrid,
    bool focus = true, bool ranked = true, int top = 3, bool parity = true)
{
    var spec = Spec(query, mode, focus, ranked, top);
    var b = (await indexed.SearchDocumentLibraryAsync(id, spec, embeddings)).Context!.Search;
    if (parity)
    {
        var a = (await external.SearchDocumentLibraryAsync(id, spec, embeddings)).Context!.Search;
        // Las versiones empatadas se ordenan por su identificador, que depende de cada biblioteca; aquí es la misma.
        string Text(DocumentHybridReport r) => string.Join('|', r.Hits.Select(h => h.UnitPath)) + "#" + string.Join('|', r.Lexical.Select(h => $"{h.Score:R}/{string.Join(',', h.MatchedTerms)}"))
            + "#" + string.Join('|', r.TermWeights?.Select(w => $"{w.Term}:{w.Passages}:{w.Weight:R}") ?? []) + "#" + string.Join('|', r.Names ?? []);
        Check($"mismo-orden-en-los-dos-almacenes-{mode}-{query}", Text(a) == Text(b), Text(a) + "  <>  " + Text(b));
    }
    return (b.Hits.Select(h => h.UnitPath).ToList(), b);
}

// El caso que falló: el producto solo está en una ficha y las demás palabras están en las otras.
foreach (var (question, file) in new[]
{
    ("para que sirve el solvara", "solvara.txt"), ("ingredientes del solvara", "solvara.txt"), ("¿Qué es Solvara?", "solvara.txt"),
    ("beneficios de perlana", "perlana.txt"), ("¿Cuánto cuesta Tromix?", "tromix.txt"), ("ingredientes de nubelia", "nubelia.txt"),
    ("para que sirve la báscula X200", "x200.txt"), ("x300", "x300.txt")
})
    foreach (var mode in new[] { DocumentHybridMode.Hybrid, DocumentHybridMode.Lexical })
    {
        var (paths, _) = await Ask(question, mode);
        Check($"solo-el-producto-preguntado-{mode}-{question}", paths.SequenceEqual([file]), string.Join(',', paths));
    }
var before = await Ask("para que sirve la ficha del solvara", ranked: false);
Check("el-orden-anterior-traia-otro-producto", before.Paths[0] != "solvara.txt", string.Join(',', before.Paths));
Check("el-orden-anterior-no-cambia-su-informe", before.Report.TermWeights is null && before.Report.Names is null
    && before.Report.Lexical.All(h => h.Score == h.MatchedTerms.Count));

// Nombres genéricos: el pasaje con todas las palabras gana al que repite una sola.
Check("nombre-generico-completo", (await Ask("gel moldeador")).Paths.SequenceEqual(["moldeador.txt"]));
Check("nombre-generico-en-una-frase", (await Ask("¿para que sirve el gel moldeador?")).Paths.SequenceEqual(["moldeador.txt"]));
var both = await Ask("diferencia entre solvara y perlana");
Check("dos-productos-preguntados", both.Paths.Order().SequenceEqual(["perlana.txt", "solvara.txt"]), string.Join(',', both.Paths));
Check("los-nombres-se-explican", both.Report.Names!.Order().SequenceEqual(["perlana", "solvara"]));

// Se pregunta sin acentos y los títulos en mayúsculas a veces no los llevan.
Check("sin-acentos-encuentra-el-texto-acentuado", (await Ask("suero de hidratacion")).Paths[0] == "hidratacion.txt");
Check("con-acentos-encuentra-el-texto-sin-ellos", (await Ask("cápilar")).Report.Lexical.Any());
Check("la-n-con-tilde-tambien", (await Ask("champu para pestanas")).Report.TermWeights!.All(w => w.Passages == 1));
Check("una-palabra-ausente-no-se-inventa", (await Ask("zzxqvp")).Report.Lexical.Count == 0);

// Con otras palabras que las del documento no se descarta nada: manda la búsqueda por significado.
var meaning = await Ask("mudanza urgente del almacén");
Check("sin-palabras-comunes-no-descarta-candidatos", meaning.Report.Names is null && meaning.Report.CandidatesInWindows == products.Length, $"{meaning.Report.CandidatesInWindows}");
Check("solo-articulos-no-falla", (await Ask("para que")).Report.TermWeights!.Count == 2);
var search = await Ask("ingredientes del solvara", focus: false, top: 12);
Check("la-busqueda-avanzada-conserva-los-candidatos", search.Paths[0] == "solvara.txt" && search.Paths.Count > 3 && search.Report.Names is null);
Check("todas-las-palabras-mantiene-su-contrato", (await indexed.SearchDocumentLibraryAsync(id, new(new("gel moldeador", DocumentHybridMode.Lexical, Match: "all") { TermRanking = InformativeRanking.Version }), embeddings))
    .Context!.Search is { TermWeights: null, Hits: [{ UnitPath: "moldeador.txt" }] });

// Los pesos cuentan solo lo que esta persona puede consultar: un documento retirado no deja rastro ni en las cifras.
var full = (await Ask("gel para la piel")).Report.TermWeights!.Single(w => w.Term == "gel").Passages;
external.SetDocumentLibraryAccess(id, "frio.txt", false); indexed.SetDocumentLibraryAccess(id, "frio.txt", false);
var reduced = await Ask("gel para la piel");
Check("lo-retirado-no-cuenta", full == 3 && reduced.Report.TermWeights!.Single(w => w.Term == "gel").Passages == 2 && !reduced.Paths.Contains("frio.txt"));

WritingCases.Names((query, names) => before.Report with { Query = query, Names = names }, Check);
Check("un-nombre-solo-se-reconoce-al-buscar", DocumentGeneration.AskedQuestion((await Ask("Solvara")).Report) == "¿Qué es Solvara?");
Check("una-palabra-corriente-no-es-un-nombre", DocumentGeneration.AskedQuestion((await Ask("piel")).Report) == "piel");

await RereadCases.Run(Path.Combine(root, "relectura"), Check);

// ---- La pantalla Preguntar, con el mismo catálogo y sin modelo que redacte.
var profile = Path.Combine(root, "embedding.json");
File.WriteAllText(profile, Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible", "http://127.0.0.1:1", Constant.VectorSpace.Model, Constant.VectorSpace.Revision, 2)));
var web = new LocalWorkbench(Path.Combine(root, "indice"), null, profile, null, id, false, null, null, null);
typeof(LocalWorkbench).GetField("_embeddings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(web,
    new DocumentEmbeddingConfiguration(Constant.VectorSpace, 1, () => new Constant(), () => new("synthetic", Constant.VectorSpace.Model, new string('a', 64), "Synthetic")));
var asked = await web.ProductSearchAsync("para que sirve el solvara", default);
Check("preguntar-solo-muestra-el-producto", asked.Citations.Count == 1 && asked.Citations[0].Text.Contains("SOLVARA"), string.Join(" / ", asked.Citations.Select(c => c.Text[..20])));
var expert = await web.SearchWithSourcePagesAsync(new("ingredientes del solvara", "hybrid", null), default);
Check("busqueda-experta-ordena-y-no-oculta", expert.Citations.Count == 3 && expert.Citations[0].Text.Contains("SOLVARA"));

Workspace.ReleaseLibraryIndexes();
Console.WriteLine($"{rows.Count - failures} de {rows.Count}");
return failures == 0 ? 0 : 1;

/// <summary>Todos los textos quedan igual de cerca: lo que cambia el orden son las palabras.</summary>
internal sealed class Constant : IDocumentEmbeddings
{
    internal static readonly DocumentVectorSpace VectorSpace = new("constante-local", "fixture-1", 2);
    public DocumentVectorSpace Space => VectorSpace;
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text, CancellationToken cancellation) => Task.FromResult(text.Select(_ => new double[] { 1, 0 }).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text, CancellationToken cancellation) => EmbedDocumentsAsync(text, cancellation);
    public void Dispose() { }
}
