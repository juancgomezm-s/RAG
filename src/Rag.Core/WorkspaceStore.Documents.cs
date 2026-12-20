using System.Globalization;
using System.Security.Cryptography;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateDocumentState(WorkspaceState state)
    {
        var pdfEvidence = new HashSet<string>(StringComparer.Ordinal);
        var docxEvidence = new HashSet<string>(StringComparer.Ordinal);
        var csvEvidence = new HashSet<string>(StringComparer.Ordinal);
        var xlsxEvidence = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, plan) in state.DocumentCorpusPlans)
        {
            DocumentTextExtraction.ValidateSpec(plan.Spec);
            Wire.Require(state.Snapshots.TryGetValue(plan.SnapshotId, out var snapshot) && state.Tasks.TryGetValue(plan.TaskId, out _),
                "Plan documental sin instantánea o tarea.");
            var task = state.Tasks[plan.TaskId];
            Wire.Require(id == plan.Id && plan.Version == DocumentTextExtraction.VersionFor(plan.Spec)
                && id == Wire.Id(plan.Version, snapshot.Id, plan.Generation.ToString(CultureInfo.InvariantCulture), Wire.Encode(plan.Spec))
                && task.Kind == DocumentTextExtraction.Kind && task.Key == id && task.SnapshotId == snapshot.Id
                && task.Generation == plan.Generation && task.UnitPath is null && task.DependsOn.Count == 0
                && plan.RegisteredRevision is > 0 && plan.RegisteredRevision <= state.Revision, "Plan documental alterado.");
            foreach (var path in plan.Spec.Units)
                Wire.Require(snapshot.Entries.Any(e => e.Path == path && e.State == EntryState.Incluida && !e.IsDirectory), "Selección documental fuera del inventario.");
        }
        foreach (var (id, result) in state.DocumentCorpusResults)
        {
            Wire.Require(state.DocumentCorpusPlans.TryGetValue(result.PlanId, out var plan), "Resultado documental sin plan.");
            var task = state.Tasks[plan.TaskId];
            var snapshot = state.Snapshots[plan.SnapshotId];
            Wire.Require(id == result.Id && result.Version == plan.Version && result.TaskId == task.Id
                && result.Attempt >= 1 && result.Attempt <= task.Attempts && result.Resources is not null
                && result.Resources.Select(file => file.UnitPath).SequenceEqual(plan.Spec.Units)
                && result.Complete == result.Resources.All(DocumentTextExtraction.Accepted)
                && result.Resources.Sum(r => r.Observation.BytesRead) <= (plan.Spec.DocxExtractor is null && plan.Spec.CsvExtractor is null && plan.Spec.XlsxExtractor is null ? plan.Spec.MaxTotalBytes : plan.Spec.MaxFileBytes)
                && result.Resources.Sum(r => (long)r.Segments.Count) <= plan.Spec.MaxSegments, "Informe documental incompleto o incoherente.");
            var attempt = result.Attempt.ToString(CultureInfo.InvariantCulture);
            Wire.Require(id == Wire.Id(task.Id, attempt, Wire.Encode(result.Resources)), "Identidad del resultado documental alterada.");
            foreach (var resource in result.Resources)
            {
                var entry = snapshot.Entries.Single(e => e.Path == resource.UnitPath);
                var observation = resource.Observation;
                Wire.Require(resource.SourceSha256 == entry.Sha256 && resource.Id == Wire.Id(plan.Id, attempt, resource.UnitPath, resource.SourceSha256)
                    && observation.UnitPath == entry.Path && Enum.IsDefined(observation.Status) && Enum.IsDefined(resource.TextState)
                    && observation.BytesRead >= 0 && observation.BytesRead <= plan.Spec.MaxFileBytes && observation.Ranges.Count == 0
                    && resource.Segments is not null, "Recurso documental mezcla procedencia o presupuesto.");
                if (!DocumentTextExtraction.Accepted(resource))
                {
                    var docxDiagnostic = resource.DiagnosticCode is "DOCX_INVALID_PACKAGE" or "DOCX_UNSUPPORTED_STRUCTURE"
                        or "DOCX_BUDGET_EXCEEDED" or "DOCX_SOURCE_HASH_MISMATCH";
                    var xlsxDiagnostic = resource.DiagnosticCode is "XLSX_INVALID_PACKAGE" or "XLSX_UNSUPPORTED_STRUCTURE" or "XLSX_EXTERNAL_REFERENCE" or "XLSX_BUDGET_EXCEEDED" or "XLSX_SOURCE_HASH_MISMATCH";
                    var csvDiagnostic = resource.DiagnosticCode is "CSV_INVALID_FORMAT" or "CSV_UNSUPPORTED_ENCODING"
                        or "CSV_BUDGET_EXCEEDED" or "CSV_SOURCE_HASH_MISMATCH";
                    Wire.Require(resource.Segments.Count == 0 && resource.BomBytes == 0 && resource.Pdf is null && resource.Docx is null && resource.Csv is null && resource.Xlsx is null
                        && (observation.Status == EvidenceAuditStatus.VerifiedAtRead
                            ? (plan.Spec.CsvExtractor is null && (resource.TextState is DocumentTextState.EncodingUnknown or DocumentTextState.EncodingMismatch or DocumentTextState.InvalidText or DocumentTextState.SegmentBudget))
                                || (plan.Spec.PdfExtractor is not null && resource.TextState == DocumentTextState.PdfNoText)
                                || (plan.Spec.DocxExtractor is not null && resource.TextState == DocumentTextState.UnsupportedDocx && docxDiagnostic)
                                || (plan.Spec.CsvExtractor is not null && resource.TextState == DocumentTextState.UnsupportedCsv && csvDiagnostic)
                                || (plan.Spec.XlsxExtractor is not null && resource.TextState == DocumentTextState.UnsupportedXlsx && xlsxDiagnostic)
                            : resource.TextState == DocumentTextState.Unavailable), "Recurso no aceptado publicó texto o estado incompatible.");
                    Wire.Require(resource.DiagnosticCode is null || plan.Spec.DocxExtractor is not null && docxDiagnostic
                        || plan.Spec.CsvExtractor is not null && csvDiagnostic || plan.Spec.XlsxExtractor is not null && xlsxDiagnostic,
                        "Diagnóstico DOCX en un recurso incompatible.");
                    continue;
                }
                Wire.Require(observation.BytesRead == entry.Bytes && observation.ObservedBytes == entry.Bytes && observation.ObservedSha256 == entry.Sha256
                    && observation.DiagnosticCode is null, "Recurso aceptado sin verificación completa.");
                if (plan.Spec.DocxExtractor is not null)
                {
                    ValidateDocumentDocx(state, plan, result, resource);
                    foreach (var segment in resource.Segments)
                        Wire.Require(docxEvidence.Add(segment.EvidenceId), "Evidencia DOCX repetida.");
                }
                else if (plan.Spec.XlsxExtractor is not null)
                {
                    ValidateDocumentXlsx(state, plan, result, resource);
                    foreach (var segment in resource.Segments) Wire.Require(xlsxEvidence.Add(segment.EvidenceId), "Evidencia XLSX repetida.");
                }
                else if (plan.Spec.CsvExtractor is not null)
                {
                    ValidateDocumentCsv(state, plan, result, resource);
                    foreach (var segment in resource.Segments)
                        Wire.Require(csvEvidence.Add(segment.EvidenceId), "Evidencia CSV repetida.");
                }
                else if (plan.Spec.PdfExtractor is null)
                {
                    Wire.Require(resource.Pdf is null && resource.Docx is null && resource.Csv is null && resource.Xlsx is null, "Un recurso de texto contiene metadatos de formato ajeno.");
                    ValidateDocumentText(state, plan, result, resource);
                }
                else
                {
                    ValidateDocumentPdf(state, plan, result, resource);
                    foreach (var segment in resource.Segments)
                        Wire.Require(pdfEvidence.Add(segment.EvidenceId), "Evidencia PDF repetida.");
                }
            }
        }
        Wire.Require(state.Evidence.Values.All(e => (e.Location.PdfPage is null || pdfEvidence.Contains(e.Id))
            && (e.Location.Docx is null || docxEvidence.Contains(e.Id))
            && (e.Location.Csv is null || csvEvidence.Contains(e.Id))
            && (e.Location.Xlsx is null || xlsxEvidence.Contains(e.Id))),
            "Evidencia PDF/DOCX/CSV sin fragmento productor.");
    }


    private static void ValidateDocumentXlsx(WorkspaceState state, DocumentCorpusPlan plan, DocumentCorpusResult result, DocumentResource resource)
    {
        var origin = resource.Xlsx ?? throw new InvalidOperationException("Origen XLSX ausente.");
        var snapshot = state.Snapshots[plan.SnapshotId];
        var stable = Wire.Id("document-source-unit/1", snapshot.SourceId, resource.UnitPath);
        Wire.Require(resource.Pdf is null && resource.Docx is null && resource.Csv is null && resource.DiagnosticCode is null
            && resource.BomBytes == 0 && plan.Spec.XlsxExtractor == DocumentXlsxExtraction.Extractor
            && origin.Extractor == DocumentXlsxExtraction.Extractor && origin.StableResourceId == stable
            && origin.ContentVersionId == Wire.Id(stable, resource.SourceSha256, origin.Extractor)
            && origin.ExtractionSha256 == DocumentXlsxExtraction.ReportHash(resource.Segments)
            && origin.SheetCount is >= 1 and <= 8 && origin.DataRowCount == resource.Segments.Count
            && (resource.TextState == DocumentTextState.Empty ? resource.Segments.Count == 0 : resource.Segments.Count > 0), "Origen XLSX incompatible.");
        long total = 0;
        var locations = new HashSet<(string, int)>();
        foreach (var segment in resource.Segments)
        {
            var location = segment.Location;
            var locator = location.Xlsx;
            int bytes = new System.Text.UTF8Encoding(false, true).GetByteCount(segment.Text);
            total = checked(total + bytes);
            Wire.Require(DocumentXlsxValidation.IsValidLocator(locator) && locations.Add((locator!.Part, locator.RowOrdinal))
                && locator.TextUtf8Length == bytes && bytes <= plan.Spec.MaxSegmentBytes && total <= plan.Spec.MaxTotalBytes
                && location.Csv is null && location.Docx is null && location.PdfPage is null && location.Symbol is null
                && location.ByteOffset == 0 && location.ByteLength == 0
                && Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(segment.Text))) == segment.Sha256,
                "Localizador o fragmento XLSX inválido.");
        }
        ValidateDocumentFragments(state, plan, result, resource, resource.Segments);
    }

    private static void ValidateDocumentCsv(WorkspaceState state, DocumentCorpusPlan plan, DocumentCorpusResult result,
        DocumentResource resource)
    {
        var origin = resource.Csv ?? throw new InvalidOperationException("Origen CSV ausente.");
        var snapshot = state.Snapshots[plan.SnapshotId];
        var stableResourceId = Wire.Id("document-source-unit/1", snapshot.SourceId, resource.UnitPath);
        Wire.Require(resource.Pdf is null && resource.Docx is null && resource.DiagnosticCode is null && resource.BomBytes == 0
            && (resource.TextState is DocumentTextState.Ready or DocumentTextState.Empty)
            && plan.Spec.CsvExtractor == DocumentCsvExtraction.Extractor
            && origin.Extractor == DocumentCsvExtraction.Extractor
            && origin.StableResourceId == stableResourceId
            && origin.ContentVersionId == Wire.Id(stableResourceId, resource.SourceSha256, origin.Extractor)
            && origin.ExtractionSha256 is { Length: 64 } && DocumentCsvValidation.IsLowerSha256(origin.ExtractionSha256)
            && DocumentCsvValidation.IsLowerSha256(origin.HeaderSha256)
            && origin.DataRowCount is >= 0 and <= 5000 && origin.ColumnCount is >= 1 and <= 64
            && origin.DataRowCount == resource.Segments.Count
            && (resource.TextState == DocumentTextState.Empty ? resource.Segments.Count == 0 : resource.Segments.Count > 0),
            "Origen CSV incompleto o incompatible.");

        var strictUtf8 = new System.Text.UTF8Encoding(false, true);
        long totalTextBytes = 0;
        for (var index = 0; index < resource.Segments.Count; index++)
        {
            var segment = resource.Segments[index];
            var locator = segment.Location.Csv;
            int textLength;
            try { textLength = strictUtf8.GetByteCount(segment.Text); }
            catch (System.Text.EncoderFallbackException) { throw new InvalidOperationException("Texto derivado CSV inválido."); }
            totalTextBytes = checked(totalTextBytes + textLength);
            Wire.Require(DocumentCsvValidation.IsValidLocator(locator) && locator!.RowOrdinal == index + 2
                && locator.ColumnEnd == origin.ColumnCount && locator.HeaderSha256 == origin.HeaderSha256
                && locator.TextUtf8Length == textLength && textLength <= plan.Spec.MaxSegmentBytes
                && totalTextBytes <= plan.Spec.MaxTotalBytes
                && segment.Location.PdfPage is null && segment.Location.Docx is null
                && segment.Location.ByteOffset == 0 && segment.Location.ByteLength == 0 && segment.Location.Symbol is null
                && Convert.ToHexStringLower(SHA256.HashData(strictUtf8.GetBytes(segment.Text))) == segment.Sha256,
                "Localizador o fragmento CSV inválido.");
        }
        Wire.Require(totalTextBytes <= plan.Spec.MaxTotalBytes, "El CSV excede el presupuesto total de texto derivado.");
        ValidateDocumentFragments(state, plan, result, resource, resource.Segments);
    }

    private static void ValidateDocumentDocx(WorkspaceState state, DocumentCorpusPlan plan, DocumentCorpusResult result,
        DocumentResource resource)
    {
        var origin = resource.Docx ?? throw new InvalidOperationException("Origen DOCX ausente.");
        var snapshot = state.Snapshots[plan.SnapshotId];
        var stableResourceId = Wire.Id("document-source-unit/1", snapshot.SourceId, resource.UnitPath);
        Wire.Require(resource.Pdf is null && resource.Csv is null && resource.Xlsx is null && resource.DiagnosticCode is null && resource.BomBytes == 0
            && (resource.TextState is DocumentTextState.Ready or DocumentTextState.Empty)
            && origin.Extractor == DocumentDocxExtraction.Extractor
            && origin.StableResourceId == stableResourceId
            && origin.ContentVersionId == Wire.Id(stableResourceId, resource.SourceSha256, origin.Extractor)
            && origin.ExtractionSha256 is { Length: 64 } && DocumentDocxValidation.IsLowerHex(origin.ExtractionSha256)
            && origin.BlockCount is >= 0 and <= 5000
            && (resource.TextState == DocumentTextState.Empty ? resource.Segments.Count == 0 : resource.Segments.Count > 0),
            "Origen DOCX incompleto o incompatible.");

        var byBlock = new SortedDictionary<int, List<DocumentSegment>>();
        foreach (var segment in resource.Segments)
        {
            var locator = segment.Location.Docx;
            Wire.Require(DocumentDocxValidation.IsValidLocator(locator) && segment.Location.PdfPage is null
                && segment.Location.ByteOffset == 0 && segment.Location.ByteLength == 0 && segment.Location.Symbol is null
                && locator!.BlockOrdinal <= origin.BlockCount
                && Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(segment.Text))) == segment.Sha256,
                "Localizador o fragmento DOCX inválido.");
            if (!byBlock.TryGetValue(locator!.BlockOrdinal, out var group)) byBlock.Add(locator.BlockOrdinal, group = []);
            group.Add(segment);
        }
        var strictUtf8 = new System.Text.UTF8Encoding(false, true);
        foreach (var group in byBlock.Values)
        {
            var ordered = group.OrderBy(segment => segment.Location.Docx!.TextUtf8Start).ToList();
            var first = ordered[0].Location.Docx!;
            var offset = 0;
            using var blockBytes = new MemoryStream();
            foreach (var segment in ordered)
            {
                var locator = segment.Location.Docx!;
                byte[] textBytes;
                try { textBytes = strictUtf8.GetBytes(segment.Text); }
                catch (System.Text.EncoderFallbackException) { throw new InvalidOperationException("Texto derivado DOCX inválido."); }
                Wire.Require(locator.Kind == first.Kind && locator.ParagraphOrdinal == first.ParagraphOrdinal
                    && locator.TableOrdinal == first.TableOrdinal && locator.RowOrdinal == first.RowOrdinal
                    && locator.CellOrdinal == first.CellOrdinal && locator.BlockSha256 == first.BlockSha256
                    && locator.TextUtf8Start == offset && locator.TextUtf8Length == textBytes.Length,
                    "Los segmentos DOCX no forman un bloque contiguo.");
                blockBytes.Write(textBytes);
                offset += textBytes.Length;
            }
            Wire.Require(Convert.ToHexStringLower(SHA256.HashData(blockBytes.ToArray())) == first.BlockSha256,
                "La huella del bloque DOCX no coincide con sus segmentos.");
        }
        ValidateDocumentFragments(state, plan, result, resource, resource.Segments);
    }

    private static void ValidateDocumentPdf(WorkspaceState state, DocumentCorpusPlan plan, DocumentCorpusResult result, DocumentResource resource)
    {
        var origin = resource.Pdf;
        Wire.Require(origin is { PageCount: >= 1 and <= DocumentPdfExtraction.MaxPages } && resource.Docx is null && resource.Csv is null && resource.Xlsx is null && resource.BomBytes == 0
            && resource.TextState == DocumentTextState.Ready && resource.Segments.All(s =>
                DocumentPdfExtraction.ValidAnchor(s.Location, resource.UnitPath, plan.Version) && s.Location.PdfPage <= origin.PageCount),
            "Procedencia de página PDF inválida.");
        var pages = resource.Segments.ToLookup(s => s.Location.PdfPage!.Value);
        var pageTexts = Enumerable.Range(1, origin.PageCount)
            .Select(i => new DocumentPdfPage(i, string.Concat(pages[i].OrderBy(s => s.Number).Select(s => s.Text)))).ToList();
        var extraction = DocumentPdfExtraction.Rehydrate(plan.Spec.PdfExtractor!, resource.SourceSha256, pageTexts, origin);
        DocumentPdfExtraction.ValidateReport(plan.Spec, resource.SourceSha256, extraction);
        Wire.Require(Wire.Encode(origin) == Wire.Encode(DocumentPdfExtraction.Origin(
                state.Snapshots[plan.SnapshotId].SourceId, resource.UnitPath, extraction)),
            "Identidad o huella de extracción PDF alterada.");
        var expected = DocumentPdfExtraction.Project(plan.Spec, extraction, default);
        Wire.Require(expected.State == resource.TextState && expected.Segments.Count == resource.Segments.Count,
            "Fragmentación PDF incompatible.");
        ValidateDocumentFragments(state, plan, result, resource, expected.Segments);
    }

    private static void ValidateDocumentText(WorkspaceState state, DocumentCorpusPlan plan, DocumentCorpusResult result, DocumentResource resource)
    {
        var snapshot = state.Snapshots[plan.SnapshotId];
        Wire.Require(AblAnalyzer.TryEncoding(snapshot.Profile.EncodingName, out var encoding), "Texto documental sin codificación soportada.");
        var preamble = encoding.GetPreamble();
        Wire.Require(resource.BomBytes == 0 || preamble.Length > 0 && resource.BomBytes == preamble.Length, "BOM documental incompatible.");
        var text = string.Concat(resource.Segments.Select(segment => segment.Text));
        var payload = encoding.GetBytes(text);
        var bytes = resource.BomBytes == 0 ? payload : preamble.Concat(payload).ToArray();
        Wire.Require(bytes.Length <= plan.Spec.MaxFileBytes
            && Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == resource.SourceSha256,
            "Texto documental distinto del hash fuente.");
        var expected = DocumentTextExtraction.Extract(bytes, snapshot.Profile.EncodingName, plan.Spec, plan.Spec.MaxSegments, default);
        Wire.Require(expected.State == resource.TextState && expected.BomBytes == resource.BomBytes
            && expected.Segments.Count == resource.Segments.Count, "Fragmentación documental incompatible.");
        ValidateDocumentFragments(state, plan, result, resource, expected.Segments);
    }

    private static void ValidateDocumentFragments(WorkspaceState state, DocumentCorpusPlan plan, DocumentCorpusResult result,
        DocumentResource resource, List<DocumentSegment> expected)
    {
        var snapshot = state.Snapshots[plan.SnapshotId];
        for (var i = 0; i < resource.Segments.Count; i++)
        {
            var segment = resource.Segments[i];
            var draft = expected[i];
            var id = Wire.Id(resource.Id, segment.Number.ToString(CultureInfo.InvariantCulture), Wire.Encode(segment.Location), segment.Sha256);
            Wire.Require(segment.Id == id && segment.Number == i && segment.Text == draft.Text
                && segment.Location == draft.Location && segment.Sha256 == draft.Sha256
                && Wire.Encode(segment.PdfStructure) == Wire.Encode(draft.PdfStructure)
                && state.Evidence.TryGetValue(segment.EvidenceId, out _), "Fragmento documental alterado o sin evidencia.");
            var evidence = state.Evidence[segment.EvidenceId];
            Wire.Require(evidence.UnitPath == resource.UnitPath && evidence.SourceSha256 == resource.SourceSha256 && evidence.SnapshotId == snapshot.Id
                && evidence.ProfileId == snapshot.Profile.Fingerprint && evidence.Generation == plan.Generation
                && evidence.Support == Support.Extraido && evidence.Location == segment.Location
                && evidence.ProducerTaskId == result.TaskId && evidence.ProducerAttempt == result.Attempt
                && evidence.Origin == plan.Version, "Cita documental ajena al fragmento.");
        }
    }
}
