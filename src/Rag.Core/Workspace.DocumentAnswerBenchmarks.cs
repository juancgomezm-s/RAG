namespace Rag.Core;

public sealed partial class Workspace
{
    private const string AnswerProtocolVersion = "document-answer-benchmark/2";

    public DocumentAnswerBenchmarkProtocol PrepareDocumentAnswerBenchmark(DocumentHybridIndex index, DocumentAnswerBenchmarkSpec spec,
        DocumentGeneration generator, CancellationToken cancellation = default)
    {
        Wire.Require(generator is not null, "Falta el perfil de generación de la evaluación.");
        return _store.Read(state => BindAnswerBenchmark(state, index, spec, generator.Identity, cancellation));
    }

    private static DocumentAnswerBenchmarkProtocol BindAnswerBenchmark(WorkspaceState state, DocumentHybridIndex index,
        DocumentAnswerBenchmarkSpec spec, DocumentAnswerGeneratorIdentity generator, CancellationToken cancellation)
    {
        Wire.Require(spec is not null && Enum.IsDefined(spec.Mode), "Falta la referencia o la modalidad de evaluación.");
        var input = RequireHybridIndex(state, index, cancellation);
        var reference = CopyDocumentBenchmark(spec.Reference);
        var targets = BindDocumentBenchmark(state, input, reference, spec.Mode, input.Spec.Space);
        if (spec.Criteria is { } criteria)
        {
            Wire.Require(criteria.MinMeanAnswerCitationRecall is >= 0 and <= 1 && criteria.MinNoEvidenceAbstention is >= 0 and <= 1,
                "Los umbrales de evaluación deben estar entre cero y uno.");
            Wire.Require(targets.Any(t => t.Count == 0) && targets.Any(t => t.Count > 0),
                "Los umbrales requieren preguntas con evidencia y sin evidencia.");
            Wire.Require(!criteria.RequireAllExceptions || targets.SelectMany(t => t).Any(t => t.Reference.Role == DocumentBenchmarkRole.Exception),
                "El criterio de excepciones requiere al menos una excepción esperada.");
        }
        var protocol = new DocumentAnswerBenchmarkProtocol(AnswerProtocolVersion, "", index.Sha256, input.Spec.Space, generator,
            spec with { Reference = reference }, targets);
        return protocol with { Sha256 = Wire.Hash(Wire.Encode(protocol)) };
    }

    public async Task<DocumentAnswerBenchmarkReport> EvaluateDocumentAnswerBenchmarkAsync(DocumentHybridIndex index,
        DocumentAnswerBenchmarkProtocol protocol, IDocumentEmbeddings embeddings, DocumentGeneration generator,
        CancellationToken cancellation = default)
    {
        Wire.Require(protocol is not null && embeddings is not null && generator is not null, "Faltan protocolo o proveedores de evaluación.");
        var pinned = _store.Read(state => RequireBoundAnswerBenchmark(state, index, protocol, embeddings, generator, cancellation));
        var questions = pinned.Spec.Reference.Cases;
        List<double[]> vectors = [];
        if (pinned.Spec.Mode != DocumentHybridMode.Lexical)
        {
            try
            {
                vectors = (await DocumentEmbeddingRouting.EmbedAsync(embeddings, questions.Select(q => q.Query).ToList(),
                    query: true, pinned.EmbeddingSpace, cancellation).ConfigureAwait(false)).Vectors;
            }
            catch (InvalidOperationException)
            {
                EnsureAnswerBenchmarkCurrent(index, cancellation);
                var failed = questions.Select((question, i) => MeasureAnswerCase(question.Key, pinned.Targets[i],
                    DocumentAnswerBenchmarkOutcome.EmbeddingFailed, null, null)).ToList();
                return new(pinned, failed, SummarizeAnswerBenchmark(failed, pinned.Spec.Criteria));
            }
        }
        var contexts = _store.Read(state =>
        {
            var input = RequireHybridIndex(state, index, cancellation);
            return questions.Select((question, i) =>
            {
                var spec = BenchmarkContext(pinned.Spec.Reference, question.Query, pinned.Spec.Mode);
                if (pinned.Spec.Mode != DocumentHybridMode.Lexical) spec = WithQueryVector(spec, pinned.EmbeddingSpace, vectors[i]);
                return AssembleHybridContext(state, index.Sha256, input, spec, cancellation);
            }).ToList();
        });
        var cases = new List<DocumentAnswerBenchmarkCase>();
        for (var i = 0; i < questions.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var context = contexts[i];
            DocumentAnswerReport? answer;
            var outcome = DocumentAnswerBenchmarkOutcome.Completed;
            try
            {
                answer = await SelectDocumentAnswerAsync(context, generator, cancellation).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                answer = null;
                outcome = DocumentAnswerBenchmarkOutcome.GenerationFailed;
            }
            EnsureAnswerBenchmarkCurrent(index, cancellation);
            cases.Add(MeasureAnswerCase(questions[i].Key, pinned.Targets[i], outcome,
                MeasureEmbeddingRetrieval(context, pinned.Targets[i]), answer));
        }
        return new(pinned, cases, SummarizeAnswerBenchmark(cases, pinned.Spec.Criteria));
    }

    private static DocumentAnswerBenchmarkProtocol RequireBoundAnswerBenchmark(WorkspaceState state, DocumentHybridIndex index,
        DocumentAnswerBenchmarkProtocol protocol, IDocumentEmbeddings embeddings, DocumentGeneration generator,
        CancellationToken cancellation)
    {
        Wire.Require(protocol.Version == AnswerProtocolVersion,
            "El protocolo corresponde a otra política de respuesta. Prepare uno nuevo para evaluar con esta versión.");
        var bound = BindAnswerBenchmark(state, index, protocol.Spec, generator.Identity, cancellation);
        Wire.Require(Wire.Encode(bound) == Wire.Encode(protocol), "El protocolo no coincide con su huella, índice o perfil fijado.");
        Wire.Require(bound.Spec.Mode == DocumentHybridMode.Lexical || embeddings is IRoutedDocumentEmbeddings || embeddings.Space == bound.EmbeddingSpace,
            "El proveedor de embeddings no coincide con el espacio del protocolo.");
        return bound;
    }

    private void EnsureAnswerBenchmarkCurrent(DocumentHybridIndex index, CancellationToken cancellation) => _store.Read(state =>
    {
        cancellation.ThrowIfCancellationRequested();
        foreach (var id in index.Spec.CorpusResultIds) RequireDocumentResult(state, id);
        return true;
    });

    private static DocumentAnswerBenchmarkCase MeasureAnswerCase(string key, List<DocumentBenchmarkTarget> targets,
        DocumentAnswerBenchmarkOutcome outcome, DocumentBenchmarkModeResult? retrieval, DocumentAnswerReport? answer)
    {
        var ranked = retrieval?.RankedSegmentIds.ToHashSet(StringComparer.Ordinal) ?? [];
        var available = retrieval?.CitedEvidenceIds.ToHashSet(StringComparer.Ordinal) ?? [];
        var cited = answer?.Citations.Select(c => c.Evidence.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        var expected = targets.Select(t => t.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var prompt = answer?.Scope?.PromptEvidenceIds.ToHashSet(StringComparer.Ordinal);
        var evidence = targets.Select(t => new DocumentAnswerBenchmarkEvidence(t, ranked.Contains(t.SegmentId),
            available.Contains(t.EvidenceId), cited.Contains(t.EvidenceId)) { InPrompt = prompt?.Contains(t.EvidenceId) }).ToList();
        return new(key, outcome, retrieval, answer, evidence, cited.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            targets.Count == 0 ? null : (double)evidence.Count(e => e.Cited) / targets.Count);
    }

    private static DocumentAnswerBenchmarkSummary SummarizeAnswerBenchmark(List<DocumentAnswerBenchmarkCase> cases,
        DocumentAnswerBenchmarkCriteria? criteria)
    {
        var answerable = cases.Where(c => c.Evidence.Count > 0).ToList();
        var withoutEvidence = cases.Where(c => c.Evidence.Count == 0).ToList();
        var failed = cases.Count(c => c.Outcome != DocumentAnswerBenchmarkOutcome.Completed);
        var correctAbstentions = withoutEvidence.Count(c =>
            c.Answer?.Reason is DocumentAnswerReason.NoRetrievedEvidence or DocumentAnswerReason.ModelAbstained);
        var exceptions = answerable.SelectMany(c => c.Evidence).Where(e => e.Target.Reference.Role == DocumentBenchmarkRole.Exception).ToList();
        var citedExceptions = exceptions.Count(e => e.Cited);
        var recall = answerable.Average(c => c.AnswerCitationRecall);
        double? abstentionRate = withoutEvidence.Count == 0 ? null : (double)correctAbstentions / withoutEvidence.Count;
        bool? meets = criteria is null ? null : failed == 0 && recall >= criteria.MinMeanAnswerCitationRecall
            && abstentionRate >= criteria.MinNoEvidenceAbstention && (!criteria.RequireAllExceptions || citedExceptions == exceptions.Count);
        return new(answerable.Count, withoutEvidence.Count, failed, correctAbstentions,
            answerable.Count(c => c.Answer?.Status == DocumentAnswerStatus.InsufficientEvidence),
            withoutEvidence.Count(c => c.Answer is { Status: DocumentAnswerStatus.Answered or DocumentAnswerStatus.Partial }),
            recall, abstentionRate, exceptions.Count, citedExceptions, meets);
    }
}
