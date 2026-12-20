using System.Text;
using System.Security.Cryptography;

namespace Rag.Core;

internal static class DocumentProposalProjection
{
    internal const string Version = "document-proposals/1", Kind = "local.document-proposals.v1";
    private static readonly string[] FieldKinds = ["Definition", "Condition", "Effect", "Exception", "Scope", "Validity"];
    internal static bool Limited(DocumentContextReport context) => context.PartialInput || context.TotalMatches == 0
        || context.MatchesOutsideWindow > 0 || context.Exclusions.Count > 0;

    internal static void Validate(WorkspaceState state, DocumentProposalSpec spec)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.Key)
            && spec.ContextResultId is not null && state.DocumentContextResults.ContainsKey(spec.ContextResultId), "Expediente sin clave o contexto conocido.");
        var context = state.DocumentContextResults[spec.ContextResultId].Report;
        Wire.Require(spec.AllowLimitedContext || !Limited(context), "El contexto limitado requiere aceptación explícita.");
        Wire.Require(spec.Concepts is { Count: >= 1 and <= 100 } && spec.Concepts.All(c => c is not null), "Seleccione de 1 a 100 conceptos.");
        var keys = spec.Concepts.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        Wire.Require(keys.Count == spec.Concepts.Count && keys.All(HypothesisProjection.Key), "Claves de concepto inválidas o duplicadas.");
        long quoteCount = 0;
        foreach (var concept in spec.Concepts)
        {
            HypothesisProjection.Text(concept.Concept, 160);
            Wire.Require(concept.Aliases is { Count: <= 16 } && concept.Aliases.Distinct(StringComparer.Ordinal).Count() == concept.Aliases.Count,
                "Alias duplicados o fuera de límite.");
            foreach (var alias in concept.Aliases) HypothesisProjection.Text(alias, 160);
            Wire.Require(concept.DependsOn is { Count: <= 100 } && concept.DependsOn.Distinct(StringComparer.Ordinal).Count() == concept.DependsOn.Count
                && concept.DependsOn.All(keys.Contains), "Dependencias de concepto desconocidas o duplicadas.");
            Wire.Require(concept.Fields is { Count: 6 } && concept.Fields.All(f => f is not null)
                && concept.Fields.Select(f => f.Kind).Order(StringComparer.Ordinal).SequenceEqual(FieldKinds.Order(StringComparer.Ordinal)),
                "Declare definición, condición, efecto, excepción, ámbito y vigencia, incluidos los desconocidos.");
            foreach (var field in concept.Fields)
            {
                if (field.Proposal is not null) HypothesisProjection.Text(field.Proposal, 2048);
                Wire.Require(field.Quotes is { Count: <= 32 } && field.Quotes.All(q => q is not null)
                    && field.Quotes.Select(Wire.Encode).Distinct(StringComparer.Ordinal).Count() == field.Quotes.Count,
                    "Citas nulas, duplicadas o fuera de límite.");
                Wire.Require(field.Proposal is not null || field.Quotes.Count == 0, "Un campo desconocido no declara citas de una propuesta inexistente.");
                quoteCount += field.Quotes.Count;
                foreach (var quote in field.Quotes) Quote(state, context, quote);
            }
        }
        Wire.Require(quoteCount <= 2000, "Presupuesto agregado de citas agotado.");
        Wire.Require(spec.Discrepancies is { Count: <= 200 } && spec.Discrepancies.All(d => d is not null)
            && spec.Discrepancies.Select(d => d.Key).Distinct(StringComparer.Ordinal).Count() == spec.Discrepancies.Count,
            "Discrepancias duplicadas o fuera de límite.");
        foreach (var discrepancy in spec.Discrepancies)
        {
            Wire.Require(HypothesisProjection.Key(discrepancy.Key) && discrepancy.LeftKey != discrepancy.RightKey
                && keys.Contains(discrepancy.LeftKey) && keys.Contains(discrepancy.RightKey)
                && discrepancy.Category is "IncompatibleCandidates" or "DifferentScope" or "InsufficientEvidence", "Extremos o categoría de discrepancia inválidos.");
            HypothesisProjection.Text(discrepancy.Note, 2048);
        }
        Wire.Require(Encoding.UTF8.GetByteCount(Wire.Encode(spec)) <= 524288, "Presupuesto de entrada documental agotado.");
        if (spec.SupersedesResultId is { } priorId)
            Wire.Require(state.DocumentProposalResults.TryGetValue(priorId, out var prior)
                && state.DocumentProposalPlans[prior.PlanId].Spec.Key == spec.Key, "La revisión anterior debe pertenecer a la misma clave de expediente.");
    }

    private static bool Boundary(string text, int offset) => offset == 0 || offset == text.Length
        || !(char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]));

    private static DocumentQuote Quote(WorkspaceState state, DocumentContextReport context, DocumentQuoteSpec quote)
    {
        Wire.Require(quote is not null && quote.CitationId is not null, "Falta cita de contexto.");
        var fragment = context.Fragments.SingleOrDefault(f => f.CitationId == quote.CitationId);
        Wire.Require(fragment is not null && quote.Text is { Length: >= 1 and <= 8192 }, "Cita ajena al contexto o texto vacío/fuera de límite.");
        Wire.Require(fragment.Segment.Location.PdfPage is null && fragment.Segment.Location.Docx is null && fragment.Segment.Location.Csv is null && fragment.Segment.Location.Xlsx is null,
            fragment.Segment.Location.Docx is not null
                ? "La propuesta de cita literal DOCX requiere una capacidad explícita de propuesta DOCX, aún no disponible."
                : fragment.Segment.Location.Csv is not null
                    ? "La cita CSV es texto derivado de filas y no tiene rangos físicos del original para proponer como cita literal."
                : "La propuesta de cita literal requiere un fragmento con rango de bytes del original.");
        var text = fragment.Segment.Text;
        Wire.Require(quote.StartUtf16 >= 0 && quote.Text.Length <= text.Length && quote.StartUtf16 <= text.Length - quote.Text.Length
            && Boundary(text, quote.StartUtf16) && Boundary(text, quote.StartUtf16 + quote.Text.Length)
            && text.AsSpan(quote.StartUtf16, quote.Text.Length).SequenceEqual(quote.Text.AsSpan()), "La cita no coincide exactamente con el fragmento o divide Unicode.");
        var corpus = context.Corpora.Single(c => c.ResultId == fragment.CorpusResultId);
        var evidence = state.Evidence[fragment.Segment.EvidenceId];
        Wire.Require(AblAnalyzer.TryEncoding(state.Snapshots[corpus.SnapshotId].Profile.EncodingName, out var encoding), "Codificación de cita no disponible.");
        var prefix = encoding!.GetByteCount(text.AsSpan(0, quote.StartUtf16));
        var bytes = encoding.GetBytes(quote.Text);
        return new(fragment.CitationId, corpus.ResultId, fragment.ResourceId, fragment.Segment.Id, evidence.Id,
            corpus.SourceId, corpus.SnapshotId, corpus.ProfileId, corpus.Generation, fragment.UnitPath, evidence.SourceSha256,
            quote.StartUtf16, quote.Text, new(fragment.Segment.Location.ByteOffset + prefix, bytes.Length, "document-quote"),
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    internal static DocumentProposalReport Build(WorkspaceState state, DocumentProposalPlan plan, CancellationToken cancellation = default)
    {
        Validate(state, plan.Spec);
        var spec = plan.Spec;
        var context = state.DocumentContextResults[spec.ContextResultId].Report;
        var ids = spec.Concepts.ToDictionary(c => c.Key, c => Wire.Id(plan.Id, c.Key), StringComparer.Ordinal);
        var concepts = new List<DocumentConcept>();
        foreach (var concept in spec.Concepts)
        {
            cancellation.ThrowIfCancellationRequested();
            var fields = concept.Fields.Select(f => new DocumentProposalField(f.Kind, f.Proposal,
                f.Proposal is null ? "Unknown" : f.Quotes.Count == 0 ? "DeclaredUncited" : "DeclaredWithCitation",
                f.Quotes.Select(q => Quote(state, context, q)).ToList())).ToList();
            concepts.Add(new(ids[concept.Key], concept.Key, concept.Concept, concept.Aliases, fields,
                concept.DependsOn.Select(k => ids[k]).Order(StringComparer.Ordinal).ToList(), "DeclaredLocally"));
        }
        var discrepancies = spec.Discrepancies.Select(d => new DocumentDiscrepancy(d.Key, ids[d.LeftKey], ids[d.RightKey],
            d.Category, d.Note, "PendingReview")).ToList();
        var graph = concepts.ToDictionary(c => c.Id, c => new WorkItem { Id = c.Id, DependsOn = c.DependsOnConceptIds }, StringComparer.Ordinal);
        return new(spec.ContextResultId, Limited(context), concepts.Sum(c => c.Fields.Count(f => f.State == "Unknown")),
            concepts.Sum(c => c.Fields.Count(f => f.State == "DeclaredUncited")), concepts, discrepancies, DependencyGraph.Cycles(graph),
            "Propuestas documentales declaradas localmente. La coincidencia literal acredita ubicación de citas, no soporte semántico, "
                + "descubrimiento automático, vigencia empresarial o aprobación. La selección de contexto no demuestra cobertura exhaustiva. "
                + "Discrepancias y ciclos permanecen pendientes; no se elige autoridad ni se ejecutan reglas.");
    }
}
