using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

// F3-H5: estrategias de extracción y fragmentación declaradas (ING-008, ING-010, DAT-023), unidades de identidad, cita y
// eliminación (ING-013), tablas (ING-009), fidelidad original/normalizado (ING-012) y elegibilidad con vista previa (ING-011).
public sealed record ExtractionStrategy(string Id, List<string> Extensions, string Extractor, List<string> Modalities, string SizeUnit,
    int MinSegmentBytes, int MaxSegmentBytes, int DefaultSegmentBytes, string Delimiter, string Locator, string IdentityUnit,
    string CitationUnit, string DeletionUnit, bool FragmentationSeparatedFromExtraction, string Tables, string Notes);
public sealed record ExtractionStrategyCatalog(string Version, List<ExtractionStrategy> Strategies, string BudgetProfileVersion, string BudgetNote);

public enum SegmentFidelity { ByteIdentical = 1, DecodedNonUtf8, DerivedFromStructure, ExtractedFromBinary, ChangedSinceExtraction }
public sealed record SegmentFidelityRow(string EvidenceId, int Number, SegmentFidelity Fidelity, string Locator, string Detail);
public sealed record ResourceFidelityReport(string ResourceId, string VersionId, string Sha256, string Path, string StrategyId,
    int Segments, Dictionary<string, int> Totals, List<SegmentFidelityRow> Rows, string Statement);

public sealed record ResourceEligibilityRule(List<string>? Extensions = null, string? PathPrefix = null, string? TagSet = null, string? Tag = null,
    string? FieldName = null, string? FieldEquals = null);
public sealed record ResourceEligibilityRow(string ResourceId, string Path, bool Eligible, List<string> Reasons);
public sealed record ResourceEligibilityPreview(string Id, ResourceEligibilityRule Rule, int Eligible, int Excluded, List<ResourceEligibilityRow> Rows);
public sealed record ResourceBatchOutcome(string ResourceId, string Outcome, string? Detail);

public sealed partial class Workspace
{
    public const string ExtractionStrategyCatalogVersion = "extraction-strategies/1";

    /// <summary>Declaración explícita de cada estrategia vigente: no se infiere de valores por defecto documentales.</summary>
    public static ExtractionStrategyCatalog ExtractionStrategies() => new(ExtractionStrategyCatalogVersion,
    [
        new("texto-plano", [".txt", ".md"], DocumentTextExtraction.Version, ["text"], "bytes en la codificación del perfil",
            128, 8192, 2048, "último espacio en blanco antes del límite; si no hay, el último carácter completo",
            "rango de bytes (desplazamiento y longitud) del original", "documento (ResourceId estable)", "fragmento", "documento", false,
            "sin estructura de tabla", "El texto del fragmento es exactamente el rango de bytes citado; no se normaliza."),
        new("markdown-secciones", [".md"], DocumentTextExtraction.Version, ["text"], "bytes en la codificación del perfil",
            128, 8192, 2048, "título de primer o segundo nivel; una sección larga, por subtítulo, párrafo, línea o espacio, en ese orden",
            "rango de bytes (desplazamiento y longitud) del original", "documento (ResourceId estable)", "fragmento", "documento", false,
            "sin estructura de tabla", "El texto del fragmento es exactamente el rango de bytes citado; una sección muy corta se une a la siguiente."),
        new("xlsx", [".xlsx"], DocumentXlsxExtraction.Extractor, ["table"], "bytes OOXML", 128, 8192, 2048,
            "una fila por fragmento; cabecera explícita en fila 1", "hoja, parte OOXML, fila y rango", "documento (ResourceId estable)",
            "fila de hoja", "documento", false, "texto, número y fecha sin ejecutar fórmulas", "Rechazo completo de fórmulas, macros, vínculos externos y estructuras no admitidas."),
        new("csv", [".csv"], DocumentCsvExtraction.Extractor, ["table"], "bytes UTF-8", 128, 8192, 2048,
            "una fila de datos por fragmento", "fila CSV (número de fila y huella de cabecera)", "documento (ResourceId estable)",
            "fila", "documento", false, "cabecera repetida como nombre de cada valor; filas en orden del original",
            "El fragmento es texto derivado de la fila; la cita se revalida contra el original."),
        new("docx", [".docx"], DocumentDocxExtraction.Extractor, ["text", "table"], "bytes UTF-8", 128, 8192, 2048,
            "un bloque del cuerpo OOXML por fragmento (párrafo o fila de tabla)", "bloque DOCX (parte, índice y huella)",
            "documento (ResourceId estable)", "bloque", "documento", false,
            "las filas de tabla se pueden expandir con su cabecera al consultar (máximo acotado)",
            "Texto extraído de un formato binario; el original se conserva y se sirve como archivo."),
        new("pdf-nativo", [".pdf"], DocumentPdfExtraction.Extractor, ["text"], "bytes UTF-8", 128, 8192, 2048,
            "bloques de texto nativo por página, sin OCR", "página del PDF", "documento (ResourceId estable)", "fragmento con página",
            "documento", false, "sin estructura de tabla", "Sin OCR: un PDF escaneado no produce texto."),
        new("pdf-estructurado", [".pdf"], DocumentPdfExtraction.StructuredExtractor, ["text", "table", "visual"], "bytes UTF-8", 128, 8192, 2048,
            "elementos estructurales Docling (párrafo, título, tabla, figura) por página", "página y región del PDF",
            "documento (ResourceId estable)", "elemento con página y región", "documento", false,
            "tablas con su estructura de página; las que cruzan páginas se citan por página",
            "Las figuras se recortan aparte con su huella y versión; no se interpretan con modelos de visión."),
        new("zip", [".zip"], "archivo-zip/1", ["text", "table"], "según el documento contenido", 128, 8192, 2048,
            "cada documento admitido dentro del archivo usa la estrategia de su extensión", "documento contenido y su ruta en el archivo",
            "cada documento contenido (con origen del archivo y huellas)", "según el documento contenido", "documento contenido", true,
            "según el documento contenido", "El archivo no es un recurso citable: lo son sus documentos admitidos."),
    ], "document-library-ingestion-budget/1",
    "El máximo de fragmentos por documento es un perfil versionado por biblioteca; cambiarlo exige reingesta declarada.");

    /// <summary>ING-012: qué hizo la extracción con cada fragmento respecto al original publicado.</summary>
    public ResourceFidelityReport ResourceFidelity(string libraryId, string resourceId, int maxRows = 200)
    {
        Wire.Require(maxRows is >= 1 and <= 1000, "Presupuesto de filas fuera de rango.");
        var document = RequireVisibleResource(libraryId, resourceId);
        var evidenceIds = ResourceEvidenceIds(libraryId, resourceId);
        var rows = new List<SegmentFidelityRow>();
        var totals = Enum.GetValues<SegmentFidelity>().ToDictionary(f => f.ToString(), _ => 0);
        var number = 0;
        // A document in parts can hold tens of thousands of fragments: each check reads the original again.
        var reviewed = evidenceIds.Take(FidelityReviewLimit).ToList();
        foreach (var evidence in reviewed)
        {
            var row = FidelityRow(evidence, number, ResolveDocumentLibraryCitation(libraryId, evidence));
            totals[row.Fidelity.ToString()]++;
            if (rows.Count < maxRows) rows.Add(row);
            number++;
        }
        var strategy = StrategyFor(document);
        return new(document.ResourceId, document.VersionId, document.Sha256, document.Path, strategy, evidenceIds.Count, totals, rows,
            "Compara cada fragmento publicado con el original versionado. No evalúa la calidad semántica de la extracción."
            + (reviewed.Count < evidenceIds.Count ? $" Los totales cubren los primeros {reviewed.Count} de {evidenceIds.Count} fragmentos." : ""));
    }

    private const int FidelityReviewLimit = 1000;

    private static SegmentFidelityRow FidelityRow(string evidence, int number, DocumentLibraryCitation citation)
    {
            var location = citation.Segment.Location;
            SegmentFidelityRow row;
            if (location.Xlsx is not null)
                row = new(evidence, number, SegmentFidelity.ExtractedFromBinary, "hoja " + location.Xlsx.Sheet + " · " + location.Xlsx.Range, "Fila OOXML revalidada contra el original.");
            else if (location.Csv is not null)
                row = new(evidence, number, SegmentFidelity.DerivedFromStructure, "fila CSV", "Texto compuesto con la cabecera; revalidado contra el original.");
            else if (location.Docx is not null)
                row = new(evidence, number, SegmentFidelity.ExtractedFromBinary, "bloque DOCX", "Texto del bloque OOXML.");
            else if (location.PdfPage is { } page)
                row = new(evidence, number, SegmentFidelity.ExtractedFromBinary, "página " + page, "Texto nativo del PDF, sin OCR.");
            else if (CitedTextRange(citation) is { } span)
            {
                var hash = Convert.ToHexString(SHA256.HashData(span)).ToLowerInvariant();
                string? decoded = null;
                try { decoded = new UTF8Encoding(false, true).GetString(span); } catch (DecoderFallbackException) { }
                row = hash != citation.Segment.Sha256
                    ? new(evidence, number, SegmentFidelity.ChangedSinceExtraction, Bytes(location), "La huella del rango ya no coincide con la extracción.")
                    : decoded == citation.Segment.Text
                        ? new(evidence, number, SegmentFidelity.ByteIdentical, Bytes(location), "El texto es exactamente el rango de bytes del original.")
                        : new(evidence, number, SegmentFidelity.DecodedNonUtf8, Bytes(location), "Mismos bytes, decodificados con la codificación del perfil.");
            }
            else row = new(evidence, number, SegmentFidelity.ChangedSinceExtraction, Bytes(location), "El rango citado no está en el original.");
            return row;
    }

    private static string Bytes(EvidenceLocation location) => $"bytes {location.ByteOffset}+{location.ByteLength}";

    private static string StrategyFor(LibraryDocument document)
    {
        var extension = Path.GetExtension(document.Path).ToLowerInvariant();
        if (extension == ".pdf") return document.PdfExtractor == DocumentPdfExtraction.StructuredExtractor ? "pdf-estructurado" : "pdf-nativo";
        return extension switch { ".xlsx" => "xlsx", ".csv" => "csv", ".docx" => "docx", _ => document.TextSegmenter is null ? "texto-plano" : "markdown-secciones" };
    }

    /// <summary>ING-011: qué recursos cumplen una regla de elegibilidad, con el motivo de cada exclusión.</summary>
    public ResourceEligibilityPreview PreviewResourceEligibility(string libraryId, ResourceEligibilityRule rule)
    {
        Wire.Require((rule.Extensions ?? []).Count <= 10 && (rule.Extensions ?? []).All(e => e.Length is >= 2 and <= 10 && e[0] == '.')
            && (rule.PathPrefix is null || rule.PathPrefix.Length <= 256 && Paths.SafeRelative(rule.PathPrefix.TrimEnd('/') is { Length: > 0 } p ? p : "x"))
            && (rule.TagSet is null) == (rule.Tag is null) && (rule.FieldName is null) == (rule.FieldEquals is null)
            && (rule.TagSet is null || ValidName(rule.TagSet) && ValidName(rule.Tag)) && (rule.FieldName is null || ValidName(rule.FieldName) && rule.FieldEquals!.Length <= 4000),
            "Regla de elegibilidad fuera de contrato.");
        var documents = _store.Read(state => VisibleLibraryDocuments(RequireLibrary(state, libraryId)).Select(x => x.Document).ToList());
        var entries = CatalogLocked(state => (state.Entries.Values.Where(e => e.LibraryId == libraryId).ToDictionary(e => e.ResourceId, StringComparer.Ordinal), false));
        var rows = documents.OrderBy(d => d.Path, StringComparer.Ordinal).Select(d =>
        {
            var reasons = new List<string>();
            var entry = entries.GetValueOrDefault(d.ResourceId);
            if (rule.Extensions is { Count: > 0 } && !rule.Extensions.Contains(Path.GetExtension(d.Path).ToLowerInvariant(), StringComparer.Ordinal))
                reasons.Add("EXTENSION");
            if (rule.PathPrefix is not null && !d.Path.StartsWith(rule.PathPrefix, StringComparison.Ordinal)) reasons.Add("PATH");
            if (rule.TagSet is not null && entry?.Tags.Any(t => t.TagSet == rule.TagSet && t.Tag == rule.Tag) != true) reasons.Add("TAG");
            if (rule.FieldName is not null && entry?.Fields.SingleOrDefault(f => f.Name == rule.FieldName)?.Value != rule.FieldEquals) reasons.Add("FIELD");
            return new ResourceEligibilityRow(d.ResourceId, d.Path, reasons.Count == 0, reasons);
        }).ToList();
        var id = Wire.Id("resource-eligibility/1", libraryId, Wire.Encode(rule), string.Join(";", rows.Where(r => r.Eligible).Select(r => r.ResourceId)),
            string.Join(";", entries.Values.OrderBy(e => e.ResourceId, StringComparer.Ordinal).Select(e => e.ResourceId + ":" + e.Revision)));
        return new(id, rule, rows.Count(r => r.Eligible), rows.Count(r => !r.Eligible), rows);
    }

    /// <summary>Aplica el resumen extractivo a los recursos elegibles de una vista previa revisada; cada recurso informa su resultado.</summary>
    public List<ResourceBatchOutcome> DeriveSummariesForEligible(string libraryId, string previewId, ResourceEligibilityRule rule, string field,
        DerivedWritePolicy policy, int maxSegments)
    {
        var preview = PreviewResourceEligibility(libraryId, rule);
        if (preview.Id != previewId) throw new ResourceCatalogConflictException("El alcance cambió desde la vista previa. Revísalo de nuevo.");
        Wire.Require(preview.Eligible is >= 1 and <= 200, "La regla debe seleccionar 1-200 recursos.");
        var outcomes = new List<ResourceBatchOutcome>();
        foreach (var row in preview.Rows.Where(r => r.Eligible))
        {
            try
            {
                var revision = ReadResourceCatalog(libraryId, row.ResourceId).Entry.Revision;
                var view = DeriveExtractiveSummary(libraryId, row.ResourceId, revision, field, policy, maxSegments);
                outcomes.Add(new(row.ResourceId, view.Entry.History[^1].Outcome, null));
            }
            catch (InvalidOperationException ex) { outcomes.Add(new(row.ResourceId, ex is ResourceCatalogConflictException ? "Conflict" : "Rejected", ex.Message)); }
        }
        return outcomes;
    }
}
