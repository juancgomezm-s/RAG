using System.Globalization;
using System.Text;
using Rag.Core;

namespace Rag.Web;

// F3-H8: modelo canónico. Une el expediente documental vigente (conceptos, campos citados, dependencias y discrepancias)
// con la política publicada (editorial revisada) sin escoger autoridad por defecto (DES-016), etiqueta cada campo por su
// dimensión de conocimiento (DAT-026), deriva la documentación del mismo modelo y huella (DAT-027) y declara la semántica de
// cada estructura (DAT-024). No inventa campos: lo desconocido queda como desconocido.
internal sealed record CanonicalQuoteView(string CitationId, string EvidenceId, string UnitPath, string SourceSha256, long ByteOffset, long ByteLength, int? PdfPage);
internal sealed record CanonicalValidationView(string PublicationId, long Revision, string Responsible, string ValidFromUtc, string ValidToUtc, string[] Audiences);
internal sealed record CanonicalFieldView(string Kind, string? Proposal, string State, List<string> Dimensions, List<CanonicalQuoteView> Quotes,
    CanonicalValidationView? ValidatedBy);
internal sealed record CanonicalDiscrepancyView(string Origin, string Kind, string Field, string? DocumentValue, string? PolicyValue, string Reference, string Note);
internal sealed record CanonicalConceptView(string Id, string Key, string Concept, List<string> Aliases, List<CanonicalFieldView> Fields,
    List<string> DependsOnKeys, List<CanonicalDiscrepancyView> Discrepancies, string Attestation);
internal sealed record CanonicalModelView(string ResultId, string ModelSha256, bool Current, bool LimitedContext, List<CanonicalConceptView> Concepts,
    string Observation, string Statement);
internal sealed record KnowledgeStructureView(string Id, string Contains, string Direction, string Depth, string Source, string NotEquivalentTo);

internal static class KnowledgeCanonicalEndpoints
{
    internal const string Statement = "Modelo canónico del expediente vigente: cada campo indica si se extrajo con cita, si es una propuesta sin cita, "
        + "si es desconocido y si una persona responsable lo validó en una publicación revisada. Las diferencias entre documento y política "
        + "publicada se conservan sin elegir autoridad.";

    public static void Map(WebApplication app, Workspace workspace, string stateDirectory, bool enabled)
    {
        var group = app.MapGroup("/api/document-knowledge");
        group.MapGet("/structures", () => Results.Ok(Structures()));
        group.MapGet("/{result}/canonical", (string result, string? key) =>
        {
            if (!enabled) return Results.NotFound();
            var model = Canonical(workspace, stateDirectory, result);
            if (model is null) return Results.NotFound();
            return Results.Ok(key is null ? model : model with { Concepts = model.Concepts.Where(c => c.Key == key).ToList() });
        });
        group.MapGet("/{result}/coherence", (string result) =>
        {
            if (!enabled) return Results.NotFound();
            try { return Results.Ok(workspace.DocumentKnowledgeCoherence(result)); }
            catch (InvalidOperationException) { return Results.NotFound(); }
        });
        group.MapGet("/{result}/documentation", (string result) =>
        {
            if (!enabled) return Results.NotFound();
            var model = Canonical(workspace, stateDirectory, result);
            return model is null ? Results.NotFound() : Results.Text(Documentation(model), "text/markdown; charset=utf-8", Encoding.UTF8);
        });
    }

    internal static List<KnowledgeStructureView> Structures() =>
    [
        new("grafo-conceptos", "conceptos y reglas del expediente documental con sus dependencias declaradas",
            "dependencies: del concepto a aquello de lo que depende; dependents: el sentido inverso",
            "saltos de dependencia desde el concepto raíz (máximo 100), con frontera explícita al agotarse", "expediente de propuestas versionado",
            "no es el índice vectorial ni una relación entre archivos"),
        new("relaciones-documentales", "citas de cada campo a fragmentos de documentos versionados",
            "del campo del concepto al fragmento citado", "un salto: campo → cita", "corpus documental publicado",
            "no implica dependencia lógica entre documentos"),
        new("indice-vectorial", "vectores de fragmentos para recuperación por similitud", "sin dirección", "sin profundidad: vecindad por coseno",
            "publicación de la biblioteca y su espacio de embeddings", "no expresa relaciones de negocio ni dependencias"),
        new("catalogo-recursos", "campos, etiquetas y anotaciones de cada recurso documental", "del recurso a sus metadatos",
            "un salto", "catálogo versionado de la biblioteca", "no es parte del grafo de conceptos"),
    ];

    internal static CanonicalModelView? Canonical(Workspace workspace, string stateDirectory, string resultId)
    {
        var row = workspace.DocumentProposalResults(all: true).SingleOrDefault(r => r.Result.Id == resultId);
        if (row is null) return null;
        var report = row.Result.Report;
        var modelSha = Wire.Hash(Wire.Encode(report));
        var keyById = report.Concepts.ToDictionary(c => c.Id, c => c.Key, StringComparer.Ordinal);
        // La política puede haberse publicado sobre otra versión del mismo expediente (misma clave de plan).
        var planKeys = workspace.DocumentProposalPlans(all: true).ToDictionary(p => p.Result.Id, p => p.Result.Spec.Key, StringComparer.Ordinal);
        var familyKey = planKeys.GetValueOrDefault(row.Result.PlanId);
        var family = workspace.DocumentProposalResults(all: true).Where(r => planKeys.GetValueOrDefault(r.Result.PlanId) == familyKey)
            .Select(r => r.Result.Id).ToHashSet(StringComparer.Ordinal);
        var policies = EditorialPublicationEndpoints.PolicyRecords(stateDirectory).Where(p => family.Contains(p.ResultId)).ToList();
        var now = DateTimeOffset.UtcNow;
        var concepts = report.Concepts.Select(concept =>
        {
            var policy = policies.Where(p => p.ConceptKey == concept.Key && p.Status == "Published" && p.ApprovalComplete && !p.ReviewHold
                && p.ValidFromUtc <= now && now < p.ValidToUtc).OrderByDescending(p => p.Revision).FirstOrDefault();
            var discrepancies = report.Discrepancies.Where(d => d.LeftConceptId == concept.Id || d.RightConceptId == concept.Id)
                .Select(d => new CanonicalDiscrepancyView("documento", d.Category, "", null, null,
                    keyById.GetValueOrDefault(d.LeftConceptId == concept.Id ? d.RightConceptId : d.LeftConceptId, "?"), d.Note)).ToList();
            if (policy is not null && policy.ModelSha256 != modelSha)
                discrepancies.Add(new("politica", "PolicyOnPreviousModel", "", null, null, policy.PublicationId,
                    "La publicación revisada se hizo sobre otra versión del expediente; no valida el modelo vigente."));
            var fields = concept.Fields.Select(field =>
            {
                var dimensions = new List<string>();
                if (field.State == "DeclaredWithCitation") dimensions.Add(nameof(Support.Extraido));
                else if (field.State == "DeclaredUncited") dimensions.Add(nameof(Support.Inferido));
                else dimensions.Add("Desconocido");
                CanonicalValidationView? validated = null;
                if (policy is not null && policy.Fields.TryGetValue(field.Kind, out var published))
                {
                    var same = field.Proposal is not null && string.Equals(published.Trim(), field.Proposal.Trim(), StringComparison.Ordinal);
                    if (same && policy.ModelSha256 != modelSha) { }
                    else if (same)
                    {
                        dimensions.Add(nameof(Support.Validado));
                        validated = new(policy.PublicationId, policy.Revision, policy.Responsible,
                            policy.ValidFromUtc.ToString("O", CultureInfo.InvariantCulture), policy.ValidToUtc.ToString("O", CultureInfo.InvariantCulture), policy.Audiences);
                    }
                    else discrepancies.Add(new("politica", "PolicyDiffersFromDocument", field.Kind, field.Proposal, published, policy.PublicationId,
                        "La política publicada y el documento difieren. Se conservan ambas; ninguna prevalece por defecto."));
                }
                var quotes = field.Quotes.Select(q => new CanonicalQuoteView(q.CitationId, q.EvidenceId, q.UnitPath, q.SourceSha256,
                    q.Location.ByteOffset, q.Location.ByteLength, q.Location.PdfPage)).ToList();
                return new CanonicalFieldView(field.Kind, field.Proposal, field.State, dimensions, quotes, validated);
            }).ToList();
            return new CanonicalConceptView(concept.Id, concept.Key, concept.Concept, concept.Aliases, fields,
                concept.DependsOnConceptIds.Select(id => keyById.GetValueOrDefault(id, id)).ToList(), discrepancies, concept.Attestation);
        }).ToList();
        return new(resultId, modelSha, row.Current, report.LimitedContext, concepts,
            "Sin observación de ejecución vinculada a conceptos documentales en este corte.", Statement);
    }

    internal static string Documentation(CanonicalModelView model)
    {
        var md = new StringBuilder();
        md.AppendLine("# Documentación derivada del modelo canónico").AppendLine();
        md.AppendLine($"- Expediente: `{model.ResultId}`").AppendLine($"- Huella del modelo: `{model.ModelSha256}`")
          .AppendLine($"- Vigente: {(model.Current ? "sí" : "no")} · Contexto limitado: {(model.LimitedContext ? "sí" : "no")}").AppendLine()
          .AppendLine(model.Statement).AppendLine();
        foreach (var concept in model.Concepts)
        {
            md.AppendLine($"## {concept.Concept} (`{concept.Key}`)").AppendLine();
            if (concept.Aliases.Count > 0) md.AppendLine("Alias: " + string.Join(", ", concept.Aliases)).AppendLine();
            foreach (var field in concept.Fields)
            {
                md.AppendLine($"- **{field.Kind}** [{string.Join(", ", field.Dimensions)}]: {field.Proposal ?? "desconocido"}");
                foreach (var quote in field.Quotes)
                    md.AppendLine($"  - cita `{quote.CitationId}` · {quote.UnitPath} · SHA256 {quote.SourceSha256[..12]} · bytes {quote.ByteOffset}+{quote.ByteLength}");
                if (field.ValidatedBy is { } v) md.AppendLine($"  - validado por {v.Responsible} en la publicación `{v.PublicationId}` (revisión {v.Revision})");
            }
            if (concept.DependsOnKeys.Count > 0) md.AppendLine().AppendLine("Depende de: " + string.Join(", ", concept.DependsOnKeys.Select(k => $"`{k}`")));
            foreach (var d in concept.Discrepancies)
                md.AppendLine().AppendLine($"> Discrepancia ({d.Origin}, {d.Kind}{(d.Field.Length > 0 ? ", " + d.Field : "")}): {d.Note}"
                    + (d.PolicyValue is not null ? $" Documento: «{d.DocumentValue}». Política: «{d.PolicyValue}»." : ""));
            md.AppendLine();
        }
        return md.ToString();
    }
}
