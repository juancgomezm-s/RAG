using System.Globalization;
using System.Text.Json;
using Rag.Core;
using Rag.Inference.OmniIk;

namespace Rag.Cli;

public static partial class Program
{
    private const int HybridJsonMaximumBytes = 16 * 1024 * 1024;

    public static int Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        return Run(args, Console.Out, Console.Error, cancellation.Token);
    }

    public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken cancellation = default)
    {
        if (IsWorkspaceBackupInvocation(args))
            return RunConfigured(args, output, error, cancellation,
                _ => throw new InvalidOperationException("El respaldo no usa embeddings."),
                _ => throw new InvalidOperationException("El respaldo no usa generación."));
        return RunWithRuntimeLifetime(new OmniIkRuntimeLifetime(), error,
            lifetime => RunWithProviders(args, output, error, cancellation, new DocumentInferenceProviders(lifetime)));
    }

    internal static int RunWithRuntimeLifetime(OmniIkRuntimeLifetime lifetime, TextWriter error,
        Func<OmniIkRuntimeLifetime, int> run)
    {
        try { return run(lifetime); }
        finally
        {
            try
            {
                var results = lifetime.ShutdownAsync(CancellationToken.None).GetAwaiter().GetResult();
                foreach (var result in results)
                {
                    if (result.Status == OmniIkShutdownStatus.RejectedOtherLeases)
                        error.WriteLine($"OmniIk {result.ProcessId} sigue en uso por otro proceso. Se respetaron sus leases.");
                    else if (!result.Stopped)
                        error.WriteLine($"Cierre de OmniIk {result.ProcessId} sin confirmar: {result.Status}.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OmniIkRuntimeConflictException)
            {
                error.WriteLine("No se pudo verificar el cierre de una instancia propia de OmniIk. " + ex.Message);
            }
        }
    }

    internal static int RunWithProviders(string[] args, TextWriter output, TextWriter error, CancellationToken cancellation,
        DocumentInferenceProviders providers) =>
        IsWorkspaceBackupInvocation(args)
            ? RunConfigured(args, output, error, cancellation,
                _ => throw new InvalidOperationException("El respaldo no usa embeddings."),
                _ => throw new InvalidOperationException("El respaldo no usa generación."))
            : RunConfigured(args, output, error, cancellation, json => providers.ReadEmbeddings(json).Create(),
                json => providers.ReadGeneration(json).Create(), providers.ReadAblCodeSynthesis);

    internal static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken cancellation,
        Func<DocumentEmbeddingProfile, OllamaDocumentEmbeddings> createEmbeddingProvider,
        Func<DocumentGenerationProfile, OllamaDocumentGeneration>? createGenerationProvider = null) =>
        RunConfigured(args, output, error, cancellation, json => createEmbeddingProvider(Wire.Decode<DocumentEmbeddingProfile>(json)),
            json =>
            {
                var profile = Wire.Decode<DocumentGenerationProfile>(json);
                return createGenerationProvider?.Invoke(profile) ?? new OllamaDocumentGeneration(profile);
            });

    private static int RunConfigured(string[] args, TextWriter output, TextWriter error, CancellationToken cancellation,
        Func<string, IDocumentEmbeddings> createEmbeddingProvider, Func<string, DocumentGeneration> createGenerationProvider,
        Func<string, AblCodeSynthesisConfiguration>? readAblSynthesisConfiguration = null)
    {
        try
        {
            if (args.Length == 0 || args is ["--help"] or ["help"])
            { output.WriteLine(Help); return 0; }
            var parsed = Arguments.Parse(args);
            var command = string.Join(' ', parsed.Commands);
            if (command == "profile")
            {
                parsed.Allow();
                output.WriteLine(Wire.Encode(new AnalysisProfile())); return 0;
            }
            if (command is "models preflight" or "models import")
            {
                parsed.Allow("managed-root", "spec");
                var request = Wire.Decode<OmniIkModelStoreImportRequest>(ReadJsonInput(parsed.Required("spec")));
                var store = new OmniIkLocalModelStore(parsed.Required("managed-root"));
                if (command == "models preflight")
                    output.WriteLine(Wire.Encode(store.PreflightAsync(request, cancellation).GetAwaiter().GetResult()));
                else
                    output.WriteLine(Wire.Encode(store.ImportAsync(request, cancellation).GetAwaiter().GetResult()));
                return 0;
            }
            if (command is "backup inspect" or "backup create" or "backup verify" or "backup restore")
            {
                var backupOutcome = RunWorkspaceBackup(command, parsed, cancellation);
                output.WriteLine(Wire.Encode(backupOutcome.Result));
                return backupOutcome.ExitCode;
            }
            if (command is "pilot backup" or "pilot restore-check" || command.StartsWith("pilot", StringComparison.Ordinal))
            {
                var pilotOutcome = RunPilotContinuity(command, parsed, cancellation);
                output.WriteLine(Wire.Encode(pilotOutcome.Result));
                return pilotOutcome.ExitCode;
            }
            if (command == "backup" || command.StartsWith("backup ", StringComparison.Ordinal))
                throw new ArgumentException("Subcomando de respaldo desconocido. Utilice --help.");
            if (command == "documents confluence snapshot")
            {
                output.WriteLine(Wire.Encode(RunConfluenceSnapshot(parsed, cancellation)));
                return 0;
            }
            if (command == "documents wikipedia capture")
            {
                parsed.Allow("spec", "output");
                var request = ReadHypothesisInput<WikipediaCaptureRequest>(parsed.Required("spec"), 65536);
                output.WriteLine(Wire.Encode(WikipediaCapture.CaptureAsync(request, parsed.Required("output"), cancellation).GetAwaiter().GetResult()));
                return 0;
            }
            if (command == "documents wikipedia prepare")
            {
                parsed.Allow("package", "output");
                output.WriteLine(Wire.Encode(WikipediaOffline.Prepare(parsed.Required("package"), parsed.Required("output"))));
                return 0;
            }

            // El estado predeterminado se carga solo para comandos que realmente lo necesitan.
            var stateDirectory = parsed.Optional("state") ?? Path.Combine(Environment.CurrentDirectory, ".rag-state");
            var workspace = new Workspace(stateDirectory);
            object? result;
            switch (command)
            {
                case "rules observed-import":
                    parsed.Allow("state","snapshot","generation","packet");
                    Wire.Require(long.TryParse(parsed.Required("generation"),NumberStyles.None,CultureInfo.InvariantCulture,out var observedGeneration)&&observedGeneration>0,"Generación inválida.");
                    result=workspace.RegisterObservedRuleCandidates(parsed.Required("snapshot"),observedGeneration,parsed.Required("packet"),cancellation);
                    break;
                case "rules observed-show":
                    parsed.Allow("state","admission","packet");
                    result=workspace.ReadObservedRules(parsed.Required("admission"),parsed.Required("packet"),cancellation);
                    break;
                case "rules observed-hypothesis":
                    parsed.Allow("state","admission","packet");
                    result=workspace.PrepareObservedHypothesis(parsed.Required("admission"),parsed.Required("packet"),cancellation);
                    break;
                case "rules observed-query":
                    parsed.Allow("state","package","packet","question");
                    result=workspace.RetrieveObservedHypothesis(parsed.Required("package"),parsed.Required("packet"),parsed.Required("question"),cancellation);
                    break;
                case "rules meaning-prepare":
                    parsed.Allow("state","dossier");
                    result=workspace.PrepareSourceMeaning(parsed.Required("dossier"),cancellation);break;
                case "rules meaning-show":
                    parsed.Allow("state","dossier","package","question");
                    result=workspace.SourceMeaning(parsed.Required("dossier"),parsed.Optional("package"),parsed.Optional("question"),cancellation);break;
                case "documents export pack":
                case "documents export validate":
                case "documents export preview":
                case "documents export import":
                    result = RunSealedSnapshotFixture(command, parsed, workspace, cancellation);
                    break;
                case "documents library sync":
                case "documents library preview":
                case "documents library status":
                case "documents library list":
                case "documents library access":
                case "documents library search":
                case "documents library answer":
                case "documents library cite":
                case "documents library register-indexed":
                case "documents library migrate-index":
                case "documents library catalog":
                case "documents library page":
                case "documents library migrate-catalog":
                case "documents library seal-wikipedia":
                    result = RunDocumentLibrary(command, parsed, workspace, createEmbeddingProvider, createGenerationProvider, cancellation);
                    break;
                case "provenance register":
                    parsed.Allow("state", "snapshot", "spec");
                    result = workspace.RegisterTechnicalProvenance(parsed.Required("snapshot"), ReadHypothesisInput<TechnicalProvenanceSpec>(parsed.Required("spec"))); break;
                case "provenance list":
                    parsed.Allow("state", "source", "all");
                    result = workspace.TechnicalProvenance(parsed.Optional("source"), parsed.Boolean("all", false)); break;
                case "provenance show":
                    parsed.Allow("state", "id"); result = workspace.ShowTechnicalProvenance(parsed.Required("id")); break;
                case "documents hybrid index":
                    parsed.Allow("state", "spec");
                    result = workspace.BuildDocumentHybridIndex(
                        ReadHypothesisInput<DocumentHybridIndexSpec>(parsed.Required("spec"), HybridJsonMaximumBytes), cancellation); break;
                case "documents hybrid search":
                    parsed.Allow("state", "index", "spec");
                    result = workspace.SearchDocumentHybrid(
                        ReadHypothesisInput<DocumentHybridIndex>(parsed.Required("index"), HybridJsonMaximumBytes),
                        ReadHypothesisInput<DocumentHybridSearchSpec>(parsed.Required("spec")), cancellation); break;
                case "documents hybrid context":
                    parsed.Allow("state", "index", "spec");
                    result = workspace.BuildDocumentHybridContext(
                        ReadHypothesisInput<DocumentHybridIndex>(parsed.Required("index"), HybridJsonMaximumBytes),
                        ReadHypothesisInput<DocumentHybridContextSpec>(parsed.Required("spec")), cancellation); break;
                case "documents embeddings index":
                {
                    parsed.Allow("state", "spec", "provider");
                    var selection = ReadHypothesisInput<DocumentEmbeddingIndexSpec>(parsed.Required("spec"));
                    using var provider = createEmbeddingProvider(ReadJsonInput(parsed.Required("provider")));
                    result = workspace.BuildDocumentEmbeddingIndexAsync(selection, provider, cancellation).GetAwaiter().GetResult();
                    break;
                }
                case "documents answer":
                case "documents answer prepare":
                case "documents answer evaluate":
                case "documents answer preflight":
                case "documents answer evaluate-verified":
                {
                    if (command == "documents answer prepare") parsed.Allow("state", "index", "spec", "generator");
                    else if (command == "documents answer") parsed.Allow("state", "index", "spec", "provider", "generator");
                    else parsed.Allow("state", "index", "protocol", "provider", "generator");
                    var index = ReadHypothesisInput<DocumentHybridIndex>(parsed.Required("index"), HybridJsonMaximumBytes);
                    using var generator = createGenerationProvider(ReadJsonInput(parsed.Required("generator")));
                    if (command == "documents answer prepare")
                    {
                        result = workspace.PrepareDocumentAnswerBenchmark(index,
                            ReadHypothesisInput<DocumentAnswerBenchmarkSpec>(parsed.Required("spec")), generator, cancellation);
                        break;
                    }
                    using var embeddings = createEmbeddingProvider(ReadJsonInput(parsed.Required("provider")));
                    if (command == "documents answer")
                    {
                        result = workspace.AnswerDocumentsAsync(index, ReadHypothesisInput<DocumentHybridContextSpec>(parsed.Required("spec")),
                            embeddings, generator, cancellation).GetAwaiter().GetResult();
                        break;
                    }
                    var protocol = ReadHypothesisInput<DocumentAnswerBenchmarkProtocol>(parsed.Required("protocol"));
                    result = command switch
                    {
                        "documents answer preflight" => workspace.PreflightDocumentAnswerBenchmark(index, protocol, embeddings, generator, cancellation),
                        "documents answer evaluate-verified" => workspace.EvaluateVerifiedDocumentAnswerBenchmarkAsync(index, protocol,
                            embeddings, generator, cancellation).GetAwaiter().GetResult(),
                        _ => workspace.EvaluateDocumentAnswerBenchmarkAsync(index, protocol, embeddings, generator, cancellation).GetAwaiter().GetResult()
                    };
                    break;
                }
                case "documents embeddings context":
                case "documents embeddings evaluate":
                {
                    parsed.Allow("state", "index", "spec", "provider");
                    var index = ReadHypothesisInput<DocumentHybridIndex>(parsed.Required("index"), HybridJsonMaximumBytes);
                    var spec = parsed.Required("spec");
                    using var provider = createEmbeddingProvider(ReadJsonInput(parsed.Required("provider")));
                    if (command == "documents embeddings context")
                        result = workspace.BuildDocumentEmbeddingContextAsync(index, ReadHypothesisInput<DocumentHybridContextSpec>(spec),
                            provider, cancellation).GetAwaiter().GetResult();
                    else
                        result = workspace.EvaluateDocumentEmbeddingsAsync(index, ReadHypothesisInput<DocumentEmbeddingBenchmarkSpec>(spec),
                            provider, cancellation).GetAwaiter().GetResult();
                    break;
                }
                case "documents knowledge compare":
                    parsed.Allow("state", "spec");
                    result = workspace.CompareDocumentKnowledge(ReadHypothesisInput<DocumentComparisonSpec>(parsed.Required("spec")), cancellation); break;
                case "documents knowledge impact":
                    parsed.Allow("state", "spec", "max-seeds", "max-visits", "max-edges", "max-depth");
                    result = workspace.DocumentKnowledgeReviewImpact(ReadHypothesisInput<DocumentComparisonSpec>(parsed.Required("spec")),
                        new(parsed.Integer("max-seeds", 20), parsed.Integer("max-visits", 200), parsed.Integer("max-edges", 1000), parsed.Integer("max-depth", 10)), cancellation); break;
                case "documents knowledge search":
                    parsed.Allow("state", "spec");
                    result = workspace.SearchDocumentKnowledge(ReadHypothesisInput<DocumentRetrievalSpec>(parsed.Required("spec")), cancellation); break;
                case "documents knowledge context":
                    parsed.Allow("state", "spec");
                    result = workspace.BuildDocumentKnowledgeContext(ReadHypothesisInput<DocumentRetrievalContextSpec>(parsed.Required("spec")), cancellation); break;
                case "documents knowledge describe":
                    parsed.Allow("state", "result", "key", "all");
                    result = workspace.DescribeDocumentKnowledge(parsed.Required("result"), parsed.Required("key"), parsed.Boolean("all", false)); break;
                case "documents knowledge dictionary":
                    parsed.Allow("state", "result", "term", "match", "offset", "limit", "all");
                    result = workspace.DocumentKnowledgeDictionary(parsed.Required("result"), parsed.Optional("term"), parsed.Optional("match") ?? "exact",
                        parsed.Integer("offset", 0), parsed.Integer("limit", 100), parsed.Boolean("all", false)); break;
                case "documents knowledge graph":
                    parsed.Allow("state", "result", "max-nodes", "max-edges", "all");
                    result = workspace.DocumentKnowledgeGraph(parsed.Required("result"), parsed.Integer("max-nodes", 100), parsed.Integer("max-edges", 1000), parsed.Boolean("all", false)); break;
                case "documents knowledge trace":
                    parsed.Allow("state", "result", "key", "direction", "max-depth", "max-nodes", "max-edges", "all");
                    result = workspace.TraceDocumentKnowledge(parsed.Required("result"), parsed.Required("key"), parsed.Optional("direction") ?? "dependencies",
                        parsed.Integer("max-depth", 20), parsed.Integer("max-nodes", 100), parsed.Integer("max-edges", 1000), parsed.Boolean("all", false), cancellation); break;
                case "documents knowledge route":
                    parsed.Allow("state", "result", "from", "to", "direction", "max-depth", "max-nodes", "max-edges", "all");
                    result = workspace.RouteDocumentKnowledge(parsed.Required("result"), parsed.Required("from"), parsed.Required("to"), parsed.Optional("direction") ?? "dependencies",
                        parsed.Integer("max-depth", 20), parsed.Integer("max-nodes", 100), parsed.Integer("max-edges", 1000), parsed.Boolean("all", false), cancellation); break;
                case "documents knowledge citations":
                    parsed.Allow("state", "result", "key", "field", "evidence", "offset", "limit", "all");
                    result = workspace.DocumentKnowledgeCitations(parsed.Required("result"), parsed.Optional("key"), parsed.Optional("field"), parsed.Optional("evidence"),
                        parsed.Integer("offset", 0), parsed.Integer("limit", 100), parsed.Boolean("all", false)); break;
                case "documents evaluation protocol":
                    parsed.Allow("state", "context", "spec");
                    result = workspace.RegisterDocumentEvaluation(parsed.Required("context"), ReadHypothesisInput<EvaluationProtocolSpec>(parsed.Required("spec"))); break;
                case "documents evaluation protocols":
                    parsed.Allow("state", "all"); result = workspace.DocumentEvaluationProtocols(parsed.Boolean("all", false)); break;
                case "documents evaluation freeze":
                    parsed.Allow("state", "protocol", "variant", "result");
                    result = workspace.FreezeDocumentEvaluation(parsed.Required("protocol"), parsed.Required("variant"), parsed.Required("result")); break;
                case "documents evaluation outcome":
                    parsed.Allow("state", "protocol", "variant", "outcome", "reason");
                    result = workspace.RecordDocumentEvaluationOutcome(parsed.Required("protocol"), parsed.Required("variant"), parsed.Required("outcome"), parsed.Required("reason")); break;
                case "documents evaluation prepare":
                    parsed.Allow("state", "run", "spec");
                    result = workspace.PrepareDocumentEvaluation(parsed.Required("run"), ReadHypothesisInput<EvaluationSpec>(parsed.Required("spec"))); break;
                case "documents evaluation run":
                    parsed.Allow("state", "plan", "max-claims", "max-judgments", "owner", "lease-seconds");
                    result = workspace.RunDocumentEvaluation(parsed.Required("plan"), new(parsed.Integer("max-claims", 20000), parsed.Integer("max-judgments", 40000)),
                        parsed.Optional("owner") ?? "document-evaluation-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "documents evaluation results":
                    parsed.Allow("state", "run", "all");
                    result = workspace.DocumentEvaluationResults(parsed.Optional("run"), parsed.Boolean("all", false)); break;
                case "documents evaluation show":
                    parsed.Allow("state", "result", "all");
                    result = workspace.ShowDocumentEvaluation(parsed.Required("result"), parsed.Boolean("all", false)); break;
                case "documents evaluation compare":
                    parsed.Allow("state", "protocol"); result = workspace.CompareDocumentEvaluation(parsed.Required("protocol")); break;
                case "documents proposals prepare":
                    parsed.Allow("state", "spec");
                    result = workspace.PrepareDocumentProposals(ReadHypothesisInput<DocumentProposalSpec>(parsed.Required("spec"))); break;
                case "documents proposals run":
                    parsed.Allow("state", "plan", "owner", "lease-seconds");
                    result = workspace.RunDocumentProposals(parsed.Required("plan"), parsed.Optional("owner") ?? "document-proposals-local",
                        parsed.Integer("lease-seconds", 300), cancellation); break;
                case "documents proposals plans":
                    parsed.Allow("state", "all"); result = workspace.DocumentProposalPlans(parsed.Boolean("all", false)); break;
                case "documents proposals results":
                    parsed.Allow("state", "plan", "all");
                    result = workspace.DocumentProposalResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "documents proposals show":
                    parsed.Allow("state", "result", "all");
                    result = workspace.ShowDocumentProposals(parsed.Required("result"), parsed.Boolean("all", false)); break;
                case "documents proposals cite":
                    parsed.Allow("state", "result", "key", "field");
                    result = workspace.DocumentProposalEvidence(parsed.Required("result"), parsed.Required("key"), parsed.Required("field")); break;
                case "documents context prepare":
                    parsed.Allow("state", "spec");
                    result = workspace.PrepareDocumentContext(ReadHypothesisInput<DocumentContextSpec>(parsed.Required("spec"))); break;
                case "documents context run":
                    parsed.Allow("state", "plan", "owner", "lease-seconds");
                    result = workspace.RunDocumentContext(parsed.Required("plan"), parsed.Optional("owner") ?? "document-context-local",
                        parsed.Integer("lease-seconds", 300), cancellation); break;
                case "documents context plans":
                    parsed.Allow("state", "all"); result = workspace.DocumentContextPlans(parsed.Boolean("all", false)); break;
                case "documents context results":
                    parsed.Allow("state", "plan", "all");
                    result = workspace.DocumentContextResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "documents context show":
                    parsed.Allow("state", "result"); result = workspace.ShowDocumentContext(parsed.Required("result")); break;
                case "documents context cite":
                    parsed.Allow("state", "result", "citation");
                    result = workspace.DocumentContextEvidence(parsed.Required("result"), parsed.Required("citation")); break;
                case "documents prepare":
                    parsed.Allow("state", "source", "spec");
                    result = workspace.PrepareDocuments(parsed.Required("source"), ReadHypothesisInput<DocumentCorpusSpec>(parsed.Required("spec"))); break;
                case "documents run":
                    parsed.Allow("state", "plan", "owner", "lease-seconds");
                    result = workspace.RunDocuments(parsed.Required("plan"), parsed.Optional("owner") ?? "documents-local",
                        parsed.Integer("lease-seconds", 300), cancellation); break;
                case "documents pdf run":
                    parsed.Allow("state", "plan", "extraction", "owner", "lease-seconds");
                    result = workspace.RunPdfDocuments(parsed.Required("plan"),
                        ReadHypothesisInput<DocumentPdfReport>(parsed.Required("extraction"), HybridJsonMaximumBytes),
                        parsed.Optional("owner") ?? "documents-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "documents pdf cite":
                    parsed.Allow("state", "result", "evidence");
                    result = workspace.ResolvePdfCitation(parsed.Required("result"), parsed.Required("evidence"), cancellation); break;
                case "documents csv cite":
                    parsed.Allow("state", "result", "evidence");
                    result = workspace.ResolveCsvCitation(parsed.Required("result"), parsed.Required("evidence"), cancellation); break;
                case "documents plans":
                    parsed.Allow("state", "all"); result = workspace.DocumentPlans(parsed.Boolean("all", false)); break;
                case "documents results":
                    parsed.Allow("state", "plan", "all"); result = workspace.DocumentResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "documents chunks":
                    parsed.Allow("state", "result", "unit");
                    result = workspace.DocumentSegments(parsed.Required("result"), parsed.Required("unit")); break;
                case "documents search":
                    parsed.Allow("state", "result", "query", "match", "max-hits", "allow-partial");
                    result = workspace.SearchDocuments(parsed.Required("result"), parsed.Required("query"), parsed.Optional("match") ?? "all",
                        parsed.Integer("max-hits", 10), parsed.Boolean("allow-partial", false), cancellation); break;
                case "config inspect":
                    parsed.Allow("state", "source", "units", "max-file-bytes", "max-total-bytes", "max-occurrences");
                    result = workspace.InspectParameterFiles(parsed.Required("source"), Split(parsed.Required("units")),
                        new(parsed.Integer("max-file-bytes", 262144), parsed.Integer("max-total-bytes", 1048576),
                            parsed.Integer("max-occurrences", 2000)), cancellation); break;
                case "lineage prepare":
                    parsed.Allow("state", "types-result", "module-map", "spec"); result = workspace.PrepareDataLineage(parsed.Required("types-result"), parsed.Required("module-map"), ReadHypothesisInput<DataLineageSpec>(parsed.Required("spec"))); break;
                case "lineage run":
                    parsed.Allow("state", "plan", "max-nodes", "max-edges", "max-evidence", "owner", "lease-seconds");
                    result = workspace.RunDataLineage(parsed.Required("plan"), new DataLineageLimits(parsed.Integer("max-nodes", 50000), parsed.Integer("max-edges", 200000), parsed.Integer("max-evidence", 400000)),
                        parsed.Optional("owner") ?? "data-lineage-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "lineage plans":
                    parsed.Allow("state", "all"); result = workspace.DataLineagePlans(parsed.Boolean("all", false)); break;
                case "lineage results":
                    parsed.Allow("state", "plan", "all"); result = workspace.DataLineageResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "lineage nodes":
                    parsed.Allow("state", "result", "unit", "kind", "max-items"); result = workspace.DataLineageNodes(parsed.Required("result"), parsed.Optional("unit"), parsed.Optional("kind"), parsed.Integer("max-items", 200)); break;
                case "lineage trace":
                    parsed.Allow("state", "result", "node", "direction", "max-depth", "max-nodes", "max-edges");
                    result = workspace.TraceDataLineage(parsed.Required("result"), parsed.Required("node"), parsed.Optional("direction") ?? "outgoing", parsed.Integer("max-depth", 20), parsed.Integer("max-nodes", 1000), parsed.Integer("max-edges", 10000), cancellation); break;
                case "lineage route":
                    parsed.Allow("state", "result", "from", "to", "direction", "max-depth", "max-nodes", "max-edges");
                    result = workspace.RouteDataLineage(parsed.Required("result"), parsed.Required("from"), parsed.Required("to"), parsed.Optional("direction") ?? "outgoing", parsed.Integer("max-depth", 20), parsed.Integer("max-nodes", 1000), parsed.Integer("max-edges", 10000), cancellation); break;
                case "schema types prepare":
                    parsed.Allow("state", "data-map", "value-map", "discovery", "spec");
                    var schemaTypeSpec = ReadHypothesisInput<SchemaTypeSpec>(parsed.Required("spec"));
                    if (parsed.Optional("discovery") is { } typesDiscovery)
                    { Wire.Require(parsed.Optional("data-map") is null && parsed.Optional("value-map") is null, "Seleccione recorrido o mapas, sin mezclarlos."); result = workspace.PrepareDiscoverySchemaTypes(typesDiscovery, schemaTypeSpec); }
                    else result = workspace.PrepareSchemaTypes(parsed.Required("data-map"), parsed.Required("value-map"), schemaTypeSpec);
                    break;
                case "schema types run":
                    parsed.Allow("state", "plan", "max-bindings", "max-assignments", "max-evidence", "max-depth", "owner", "lease-seconds");
                    result = workspace.RunSchemaTypes(parsed.Required("plan"), new SchemaTypeLimits(parsed.Integer("max-bindings", 40000), parsed.Integer("max-assignments", 10000), parsed.Integer("max-evidence", 200000), parsed.Integer("max-depth", 32)),
                        parsed.Optional("owner") ?? "schema-types-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "schema types plans":
                    parsed.Allow("state", "all"); result = workspace.SchemaTypePlans(parsed.Boolean("all", false)); break;
                case "schema types results":
                    parsed.Allow("state", "plan", "all"); result = workspace.SchemaTypeResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "schema types binding":
                    parsed.Allow("state", "result", "binding"); result = workspace.SchemaTypeBinding(parsed.Required("result"), parsed.Required("binding")); break;
                case "schema types assignment":
                    parsed.Allow("state", "result", "unit", "step"); result = workspace.SchemaTypeAssignment(parsed.Required("result"), parsed.Required("unit"), parsed.Required("step")); break;
                case "hypothesis compare prepare":
                    parsed.Allow("state", "before", "after", "spec");
                    result = workspace.PreparePackageComparison(parsed.Required("before"), parsed.Required("after"), ReadHypothesisInput<PackageComparisonSpec>(parsed.Required("spec"))); break;
                case "hypothesis compare run":
                    parsed.Allow("state", "plan", "max-candidates", "max-fields", "max-anchors", "owner", "lease-seconds");
                    result = workspace.RunPackageComparison(parsed.Required("plan"), new PackageComparisonLimits(parsed.Integer("max-candidates", 20000), parsed.Integer("max-fields", 100000), parsed.Integer("max-anchors", 200000)),
                        parsed.Optional("owner") ?? "package-comparison-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "hypothesis compare plans":
                    parsed.Allow("state", "all"); result = workspace.PackageComparisonPlans(parsed.Boolean("all", false)); break;
                case "hypothesis compare results":
                    parsed.Allow("state", "plan", "all"); result = workspace.PackageComparisonResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "evidence audit prepare":
                    parsed.Allow("state", "package", "discovery", "spec");
                    Wire.Require((parsed.Optional("package") is null) != (parsed.Optional("discovery") is null), "Seleccione exclusivamente --package o --discovery.");
                    var auditSpec = ReadHypothesisInput<EvidenceAuditSpec>(parsed.Required("spec"));
                    result = parsed.Optional("discovery") is { } discoveryId ? workspace.PrepareDiscoveryEvidenceAudit(discoveryId, auditSpec)
                        : workspace.PrepareEvidenceAudit(parsed.Required("package"), auditSpec); break;
                case "evidence audit run":
                    parsed.Allow("state", "plan", "max-units", "max-total-bytes", "max-file-bytes", "max-ranges", "owner", "lease-seconds");
                    result = workspace.RunEvidenceAudit(parsed.Required("plan"), new EvidenceAuditLimits(parsed.Integer("max-units", 1000),
                        parsed.Optional("max-total-bytes") is null ? 67108864 : parsed.Long("max-total-bytes"), parsed.Integer("max-file-bytes", 4194304), parsed.Integer("max-ranges", 40000)),
                        parsed.Optional("owner") ?? "evidence-audit-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "evidence audit plans":
                    parsed.Allow("state", "all"); result = workspace.EvidenceAuditPlans(parsed.Boolean("all", false)); break;
                case "evidence audit results":
                    parsed.Allow("state", "plan", "all"); result = workspace.EvidenceAuditResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "discovery prepare":
                    parsed.Allow("state", "snapshot", "spec"); result = workspace.PrepareDiscovery(parsed.Required("snapshot"), ReadHypothesisInput<DiscoveryRecipe>(parsed.Required("spec"))); break;
                case "discovery run":
                    parsed.Allow("state", "plan", "max-stages", "owner", "lease-seconds");
                    result = workspace.RunDiscovery(parsed.Required("plan"), parsed.Integer("max-stages", 6), parsed.Optional("owner") ?? "discovery-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "discovery resume":
                    parsed.Allow("state", "plan", "reason", "max-stages", "additional-attempts", "owner", "lease-seconds");
                    result = workspace.ResumeDiscovery(parsed.Required("plan"), parsed.Required("reason"), parsed.Integer("max-stages", 6), parsed.Integer("additional-attempts", 0),
                        parsed.Optional("owner") ?? "discovery-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "discovery show":
                    parsed.Allow("state", "plan"); result = workspace.ShowDiscovery(parsed.Required("plan")); break;
                case "discovery list":
                    parsed.Allow("state", "all"); result = workspace.Discoveries(parsed.Boolean("all", false)); break;
                case "discovery history":
                    parsed.Allow("state", "plan"); result = workspace.DiscoveryHistory(parsed.Required("plan")); break;
                case "discovery freeze":
                    parsed.Allow("state", "plan", "protocol", "variant"); result = workspace.FreezeDiscovery(parsed.Required("plan"), parsed.Required("protocol"), parsed.Required("variant")); break;
                case "init":
                    parsed.Allow("state");
                    result = new { revision = workspace.Initialize(), stateDirectory = Paths.Full(stateDirectory) };
                    break;
                case "scan":
                    parsed.Allow("state", "root", "source", "profile", "extensions");
                    var profileFile = parsed.Optional("profile");
                    var profile = profileFile is null ? new AnalysisProfile() : Wire.Decode<AnalysisProfile>(File.ReadAllText(profileFile));
                    result = workspace.Scan(parsed.Required("root"), parsed.Required("source"), profile,
                        parsed.Optional("extensions") is { } extensions ? Split(extensions) : null, cancellation);
                    break;
                case "snapshots":
                    parsed.Allow("state"); result = workspace.Snapshots(); break;
                case "snapshot":
                    parsed.Allow("state", "id"); result = workspace.GetSnapshot(parsed.Required("id")); break;
                case "diff":
                    parsed.Allow("state", "before", "after"); result = workspace.Diff(parsed.Required("before"), parsed.Required("after")); break;
                case "status":
                    parsed.Allow("state"); result = workspace.Report(); break;
                case "verify":
                    parsed.Allow("state");
                    var report = workspace.Report();
                    result = new { estadoLocal = "Checksum, formato y referencias locales verificados", report.Revision,
                        fuenteActualReleida = false, pruebasDeNegocioEjecutadas = false };
                    break;
                case "analysis prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareAbl(parsed.Required("source")); break;
                case "analysis run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges");
                    result = workspace.RunAbl(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000),
                            parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        parsed.Optional("owner") ?? "abl-local", parsed.Integer("lease-seconds", 300), cancellation);
                    break;
                case "analysis units":
                    parsed.Allow("state", "all"); result = workspace.AblUnits(parsed.Boolean("all", false)); break;
                case "analysis graph":
                    parsed.Allow("state", "all"); result = workspace.AblGraphs(parsed.Boolean("all", false)); break;
                case "structure prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareStructure(parsed.Required("source")); break;
                case "structure run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth");
                    result = workspace.RunStructure(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000),
                            parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        parsed.Optional("owner") ?? "structure-local", parsed.Integer("lease-seconds", 300), cancellation);
                    break;
                case "structure units":
                    parsed.Allow("state", "all"); result = workspace.StructureUnits(parsed.Boolean("all", false)); break;
                case "structure map":
                    parsed.Allow("state", "all"); result = workspace.StructureMaps(parsed.Boolean("all", false)); break;
                case "contracts prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareContracts(parsed.Required("source")); break;
                case "contracts run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth", "max-checks", "max-arguments", "max-parameters");
                    result = workspace.RunContracts(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000),
                            parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        new AblCallLimits(parsed.Integer("max-checks", 10000), parsed.Integer("max-arguments", 10000), parsed.Integer("max-parameters", 10000)),
                        parsed.Optional("owner") ?? "contracts-local", parsed.Integer("lease-seconds", 300), cancellation);
                    break;
                case "contracts units":
                    parsed.Allow("state", "all"); result = workspace.CallContracts(parsed.Boolean("all", false)); break;
                case "contracts map":
                    parsed.Allow("state", "all"); result = workspace.ContractMaps(parsed.Boolean("all", false)); break;
                case "flow prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareValues(parsed.Required("source")); break;
                case "flow run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth", "max-checks", "max-arguments", "max-parameters", "max-expression-nodes", "max-value-links", "max-function-checks", "max-expression-depth");
                    result = workspace.RunValues(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        new AblCallLimits(parsed.Integer("max-checks", 10000), parsed.Integer("max-arguments", 10000), parsed.Integer("max-parameters", 10000)),
                        new AblValueLimits(parsed.Integer("max-expression-nodes", 10000), parsed.Integer("max-value-links", 20000), parsed.Integer("max-function-checks", 10000), parsed.Integer("max-expression-depth", 64)),
                        parsed.Optional("owner") ?? "values-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "flow units":
                    parsed.Allow("state", "all"); result = workspace.ValueUnits(parsed.Boolean("all", false)); break;
                case "flow map":
                    parsed.Allow("state", "all"); result = workspace.ValueMaps(parsed.Boolean("all", false)); break;
                case "flow trace":
                    parsed.Allow("state", "map", "node", "max-depth", "max-links"); result = workspace.TraceValues(parsed.Required("map"), parsed.Required("node"), parsed.Integer("max-depth", 20), parsed.Integer("max-links", 200)); break;
                case "flow propagate-origins":
                    parsed.Allow("state", "map", "modules", "max-states", "max-relations", "origin", "node");
                    var origin = parsed.Optional("origin");
                    var originNode = parsed.Optional("node");
                    Wire.Require((origin is null) == (originNode is null), "Para consultar un testigo indique --origin y --node juntos.");
                    var propagation = workspace.PropagateDataOrigins(parsed.Required("map"), parsed.Required("modules"),
                        new AblDataOriginPropagationLimits(parsed.Integer("max-states", 10000), parsed.Integer("max-relations", 50000)), cancellation);
                    if (origin is null) result = propagation;
                    else result = AblDataOriginPropagationQueries.Witness(propagation, origin!, originNode!);
                    break;
                case "control prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareControl(parsed.Required("source")); break;
                case "control run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-control-nodes", "max-control-edges", "max-control-depth");
                    result = workspace.RunControl(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblControlLimits(parsed.Integer("max-control-nodes", 10000), parsed.Integer("max-control-edges", 20000), parsed.Integer("max-control-depth", 128)),
                        parsed.Optional("owner") ?? "control-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "control units":
                    parsed.Allow("state", "all"); result = workspace.ControlUnits(parsed.Boolean("all", false)); break;
                case "control map":
                    parsed.Allow("state", "all"); result = workspace.ControlMaps(parsed.Boolean("all", false)); break;
                case "control context":
                    parsed.Allow("state", "map", "unit", "offset", "max-parents"); result = workspace.ControlContext(parsed.Required("map"), parsed.Required("unit"), parsed.Long("offset"), parsed.Integer("max-parents", 128)); break;
                case "control includes":
                    parsed.Allow("state", "map", "include-map", "root", "offset", "max-parents");
                    result = workspace.ControlProfileIncludeContext(parsed.Required("map"), parsed.Required("include-map"),
                        parsed.Required("root"), parsed.Long("offset"), parsed.Integer("max-parents", 128)); break;
                case "control projected":
                    parsed.Allow("state", "include-map", "root");
                    result = workspace.AnalyzeProfileIncludeControl(parsed.Required("include-map"), parsed.Required("root"), cancellation: cancellation); break;
                case "control audit":
                    parsed.Allow("state", "map", "unit", "offset", "issue-offset", "take", "max-parents");
                    result = workspace.AuditControlContext(parsed.Required("map"), parsed.Required("unit"), parsed.Long("offset"),
                        parsed.Integer("issue-offset", 0), parsed.Integer("take", 50), parsed.Integer("max-parents", 128), cancellation); break;
                case "control error-flow":
                    parsed.Allow("state", "map", "unit", "offset", "take"); result = workspace.ControlErrorFlow(parsed.Required("map"), parsed.Required("unit"),
                        parsed.Integer("offset", 0), parsed.Integer("take", 50), cancellation); break;
                case "control overlay":
                    parsed.Allow("state", "map", "value-map", "value-node", "max-parents"); result = workspace.OverlayControl(parsed.Required("map"), parsed.Required("value-map"), parsed.Required("value-node"), parsed.Integer("max-parents", 128)); break;
                case "member-assignments prepare":
                case "member-assignments run":
                case "member-assignments results":
                case "member-assignments maps":
                    result = RunMemberAssignmentsCommand(command, parsed, workspace, cancellation); break;
                case "schema prepare":
                    parsed.Allow("state", "source", "schema-units"); result = workspace.PrepareSchema(parsed.Required("source"), Split(parsed.Required("schema-units"))); break;
                case "schema run":
                    parsed.Allow("state", "source", "schema-units", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth", "max-schema-objects", "max-index-fields", "max-schema-bindings");
                    result = workspace.RunSchema(parsed.Required("source"), Split(parsed.Required("schema-units")), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        new AblSchemaLimits(parsed.Integer("max-schema-objects", 10000), parsed.Integer("max-index-fields", 20000), parsed.Integer("max-schema-bindings", 20000)),
                        parsed.Optional("owner") ?? "schema-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "schema units":
                    parsed.Allow("state", "all"); result = workspace.SchemaUnits(parsed.Boolean("all", false)); break;
                case "schema map":
                    parsed.Allow("state", "all"); result = workspace.SchemaMaps(parsed.Boolean("all", false)); break;
                case "schema lookup":
                    parsed.Allow("state", "map", "kind", "name"); result = workspace.LookupSchema(parsed.Required("map"), parsed.Required("kind"), parsed.Required("name")); break;
                case "schema compare":
                    parsed.Allow("state", "before", "after", "kind", "offset", "max-items", "max-details", "allow-profile-change", "allow-selection-change");
                    result = workspace.CompareSchemaRevisions(parsed.Required("before"), parsed.Required("after"),
                        new(parsed.Optional("kind"), parsed.Integer("offset", 0), parsed.Integer("max-items", 100),
                            parsed.Integer("max-details", 20), parsed.Boolean("allow-profile-change", false),
                            parsed.Boolean("allow-selection-change", false)), cancellation); break;
                case "schema triggers":
                    parsed.Allow("state", "source", "schema-units", "max-file-bytes", "max-declarations");
                    result = workspace.InspectSchemaTriggers(parsed.Required("source"), Split(parsed.Required("schema-units")),
                        new(parsed.Integer("max-file-bytes", 4194304), parsed.Integer("max-declarations", 2000)), cancellation); break;
                case "schema bindings":
                    parsed.Allow("state", "map", "unit"); result = workspace.SchemaBindings(parsed.Required("map"), parsed.Optional("unit")); break;
                case "modules prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareModules(parsed.Required("source")); break;
                case "modules run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth", "max-checks", "max-arguments", "max-parameters", "max-expression-nodes", "max-value-links", "max-function-checks", "max-expression-depth", "max-entry-parameters", "max-external-calls", "max-module-bridges", "max-module-matches");
                    result = workspace.RunModules(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        new AblCallLimits(parsed.Integer("max-checks", 10000), parsed.Integer("max-arguments", 10000), parsed.Integer("max-parameters", 10000)),
                        new AblValueLimits(parsed.Integer("max-expression-nodes", 10000), parsed.Integer("max-value-links", 20000), parsed.Integer("max-function-checks", 10000), parsed.Integer("max-expression-depth", 64)),
                        new AblModuleLimits(parsed.Integer("max-entry-parameters", 10000), parsed.Integer("max-external-calls", 10000), parsed.Integer("max-module-bridges", 20000), parsed.Integer("max-module-matches", 20000)),
                        parsed.Optional("owner") ?? "modules-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "modules units":
                    parsed.Allow("state", "all"); result = workspace.ModuleUnits(parsed.Boolean("all", false)); break;
                case "modules map":
                    parsed.Allow("state", "all"); result = workspace.ModuleMaps(parsed.Boolean("all", false)); break;
                case "modules checks":
                    parsed.Allow("state", "map", "unit"); result = workspace.ModuleChecks(parsed.Required("map"), parsed.Optional("unit")); break;
                case "modules trace":
                    parsed.Allow("state", "map", "node", "direction", "max-depth", "max-links"); result = workspace.TraceModules(parsed.Required("map"), parsed.Required("node"), parsed.Optional("direction") ?? "incoming", parsed.Integer("max-depth", 20), parsed.Integer("max-links", 200)); break;
                case "includes prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareIncludes(parsed.Required("source")); break;
                case "includes run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-include-markers", "max-projection-segments", "max-include-occurrences", "max-include-depth", "max-projected-bytes");
                    result = workspace.RunIncludes(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblIncludeLimits(parsed.Integer("max-include-markers", 10000), parsed.Integer("max-projection-segments", 20000), parsed.Integer("max-include-occurrences", 10000),
                            parsed.Integer("max-include-depth", 128), parsed.Optional("max-projected-bytes") is null ? 16L * 1024 * 1024 : parsed.Long("max-projected-bytes")),
                        parsed.Optional("owner") ?? "includes-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "includes units":
                    parsed.Allow("state", "all"); result = workspace.IncludeUnits(parsed.Boolean("all", false)); break;
                case "includes map":
                    parsed.Allow("state", "all"); result = workspace.IncludeMaps(parsed.Boolean("all", false)); break;
                case "includes locate":
                    parsed.Allow("state", "map", "root", "offset"); result = workspace.LocateInclude(parsed.Required("map"), parsed.Required("root"), parsed.Long("offset")); break;
                case "includes source":
                    parsed.Allow("state", "map", "unit", "offset", "root", "max-results"); result = workspace.IncludeSource(parsed.Required("map"), parsed.Required("unit"), parsed.Long("offset"), parsed.Optional("root"), parsed.Integer("max-results", 200)); break;
                case "includes evidence":
                    parsed.Allow("state", "map", "evidence", "root", "max-results"); result = workspace.IncludeEvidence(parsed.Required("map"), parsed.Required("evidence"), parsed.Optional("root"), parsed.Integer("max-results", 200)); break;
                case "includes profile-prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareIncludesProfile(parsed.Required("source")); break;
                case "includes profile-run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-include-markers", "max-projection-segments", "max-include-occurrences", "max-include-depth", "max-projected-bytes");
                    result = workspace.RunIncludesProfile(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblIncludeLimits(parsed.Integer("max-include-markers", 10000), parsed.Integer("max-projection-segments", 20000), parsed.Integer("max-include-occurrences", 10000),
                            parsed.Integer("max-include-depth", 128), parsed.Optional("max-projected-bytes") is null ? 16L * 1024 * 1024 : parsed.Long("max-projected-bytes")),
                        parsed.Optional("owner") ?? "includes-profile-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "includes profile-units":
                    parsed.Allow("state", "all"); result = workspace.ProfileIncludeUnits(parsed.Boolean("all", false)); break;
                case "includes profile-map":
                    parsed.Allow("state", "all"); result = workspace.ProfileIncludeMaps(parsed.Boolean("all", false)); break;
                case "includes profile-locate":
                    parsed.Allow("state", "map", "root", "offset"); result = workspace.LocateProfileInclude(parsed.Required("map"), parsed.Required("root"), parsed.Long("offset")); break;
                case "includes profile-source":
                    parsed.Allow("state", "map", "unit", "offset", "root", "max-results"); result = workspace.IncludeProfileSource(parsed.Required("map"), parsed.Required("unit"), parsed.Long("offset"), parsed.Optional("root"), parsed.Integer("max-results", 200)); break;
                case "dynamic prepare":
                    parsed.Allow("state", "source"); result = workspace.PrepareDynamic(parsed.Required("source")); break;
                case "dynamic run":
                    parsed.Allow("state", "source", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth", "max-checks", "max-arguments", "max-parameters", "max-expression-nodes", "max-value-links", "max-function-checks", "max-expression-depth", "max-entry-parameters", "max-external-calls", "max-module-bridges", "max-module-matches", "max-dynamic-calls", "max-dynamic-expressions", "max-dynamic-hints", "max-origin-visits", "max-dynamic-candidates", "max-dynamic-depth");
                    result = workspace.RunDynamic(parsed.Required("source"), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        new AblCallLimits(parsed.Integer("max-checks", 10000), parsed.Integer("max-arguments", 10000), parsed.Integer("max-parameters", 10000)),
                        new AblValueLimits(parsed.Integer("max-expression-nodes", 10000), parsed.Integer("max-value-links", 20000), parsed.Integer("max-function-checks", 10000), parsed.Integer("max-expression-depth", 64)),
                        new AblModuleLimits(parsed.Integer("max-entry-parameters", 10000), parsed.Integer("max-external-calls", 10000), parsed.Integer("max-module-bridges", 20000), parsed.Integer("max-module-matches", 20000)),
                        new AblDynamicLimits(parsed.Integer("max-dynamic-calls", 10000), parsed.Integer("max-dynamic-expressions", 20000), parsed.Integer("max-dynamic-hints", 10000), parsed.Integer("max-origin-visits", 40000), parsed.Integer("max-dynamic-candidates", 20000), parsed.Integer("max-dynamic-depth", 128)),
                        parsed.Optional("owner") ?? "dynamic-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "dynamic units":
                    parsed.Allow("state", "all"); result = workspace.DynamicUnits(parsed.Boolean("all", false)); break;
                case "dynamic map":
                    parsed.Allow("state", "all"); result = workspace.DynamicMaps(parsed.Boolean("all", false)); break;
                case "dynamic calls":
                    parsed.Allow("state", "map", "unit"); result = workspace.DynamicCalls(parsed.Required("map"), parsed.Optional("unit")); break;
                case "dynamic trace":
                    parsed.Allow("state", "map", "call", "role", "max-depth", "max-visits"); result = workspace.TraceDynamic(parsed.Required("map"), parsed.Required("call"), parsed.Optional("role") ?? "target", parsed.Integer("max-depth", 20), parsed.Integer("max-visits", 200)); break;
                case "data prepare":
                    parsed.Allow("state", "source", "schema-units"); result = workspace.PrepareData(parsed.Required("source"), Split(parsed.Required("schema-units"))); break;
                case "data run":
                    parsed.Allow("state", "source", "schema-units", "owner", "lease-seconds", "max-tasks", "max-bytes", "max-tokens", "max-references", "max-graph-nodes", "max-graph-edges", "max-items", "max-depth", "max-schema-objects", "max-index-fields", "max-schema-bindings", "max-control-nodes", "max-control-edges", "max-control-depth", "max-data-statements", "max-data-accesses", "max-data-bindings", "max-data-dependencies");
                    result = workspace.RunData(parsed.Required("source"), Split(parsed.Required("schema-units")), parsed.Integer("max-tasks", 100),
                        new AblLimits(parsed.Integer("max-bytes", 4 * 1024 * 1024), parsed.Integer("max-tokens", 100000), parsed.Integer("max-references", 10000), parsed.Integer("max-graph-nodes", 20000), parsed.Integer("max-graph-edges", 100000)),
                        new AblStructureLimits(parsed.Integer("max-items", 10000), parsed.Integer("max-depth", 128)),
                        new AblSchemaLimits(parsed.Integer("max-schema-objects", 10000), parsed.Integer("max-index-fields", 20000), parsed.Integer("max-schema-bindings", 20000)),
                        new AblControlLimits(parsed.Integer("max-control-nodes", 10000), parsed.Integer("max-control-edges", 20000), parsed.Integer("max-control-depth", 128)),
                        new AblDataLimits(parsed.Integer("max-data-statements", 10000), parsed.Integer("max-data-accesses", 20000), parsed.Integer("max-data-bindings", 40000), parsed.Integer("max-data-dependencies", 40000)),
                        parsed.Optional("owner") ?? "data-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "data units":
                    parsed.Allow("state", "all"); result = workspace.DataUnits(parsed.Boolean("all", false)); break;
                case "data map":
                    parsed.Allow("state", "all"); result = workspace.DataMaps(parsed.Boolean("all", false)); break;
                case "data accesses":
                    parsed.Allow("state", "map", "unit"); result = workspace.DataAccesses(parsed.Required("map"), parsed.Optional("unit")); break;
                case "data lookup":
                    parsed.Allow("state", "map", "kind", "name"); result = workspace.DataLookup(parsed.Required("map"), parsed.Required("kind"), parsed.Required("name")); break;
                case "data context":
                    parsed.Allow("state", "map", "access", "max-parents"); result = workspace.DataContext(parsed.Required("map"), parsed.Required("access"), parsed.Integer("max-parents", 128)); break;
                case "explore prepare":
                    parsed.Allow("state", "dynamic-map", "data-map", "roots", "direction");
                    result = workspace.PrepareExplore(parsed.Required("dynamic-map"), parsed.Required("data-map"), parsed.Optional("roots") is { } rootPaths ? Split(rootPaths) : null, parsed.Optional("direction") ?? "both"); break;
                case "explore run":
                    parsed.Allow("state", "plan", "owner", "lease-seconds", "max-tasks", "max-explore-nodes", "max-explore-edges", "max-explore-needs", "max-visits", "max-edges", "max-depth");
                    result = workspace.RunExplore(parsed.Required("plan"), parsed.Integer("max-tasks", 100),
                        new AblExploreLimits(parsed.Integer("max-explore-nodes", 20000), parsed.Integer("max-explore-edges", 100000), parsed.Integer("max-explore-needs", 40000)),
                        new AblExploreWalkLimits(parsed.Integer("max-visits", 1000), parsed.Integer("max-edges", 10000), parsed.Integer("max-depth", 20)),
                        parsed.Optional("owner") ?? "explore-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "explore plans":
                    parsed.Allow("state"); result = workspace.ExplorePlans(); break;
                case "explore graph":
                    parsed.Allow("state", "all"); result = workspace.ExploreGraphs(parsed.Boolean("all", false)); break;
                case "explore results":
                    parsed.Allow("state", "plan", "all"); result = workspace.ExploreResults(parsed.Optional("plan"), parsed.Boolean("all", false)); break;
                case "explore frontier":
                    parsed.Allow("state", "result", "max-items"); result = workspace.ExploreFrontier(parsed.Required("result"), parsed.Integer("max-items", 200)); break;
                case "explore route":
                    parsed.Allow("state", "result", "node"); result = workspace.ExploreRoute(parsed.Required("result"), parsed.Required("node")); break;
                case "explore oo run":
                    parsed.Allow("state", "graph");
                    result = workspace.RunExploreObjectRelations(parsed.Required("graph"), cancellation); break;
                case "explore oo show":
                    parsed.Allow("state", "graph", "historical");
                    result = workspace.ExploreObjectRelations(parsed.Required("graph"), parsed.Boolean("historical", false)); break;
                case "explore oo evidence":
                    parsed.Allow("state", "graph", "ids", "historical");
                    result = workspace.ReadExploreObjectEvidence(parsed.Required("graph"), Split(parsed.Required("ids")),
                        parsed.Boolean("historical", false), cancellation); break;
                case "explore buffer-fields run":
                    parsed.Allow("state", "graph");
                    result = workspace.RunExploreBufferFields(parsed.Required("graph"), cancellation); break;
                case "explore buffer-fields show":
                    parsed.Allow("state", "graph", "historical");
                    result = workspace.ExploreBufferFields(parsed.Required("graph"), parsed.Boolean("historical", false)); break;
                case "explore buffer-fields evidence":
                    parsed.Allow("state", "graph", "ids", "historical");
                    result = workspace.ReadExploreBufferFieldEvidence(parsed.Required("graph"), Split(parsed.Required("ids")),
                        parsed.Boolean("historical", false), cancellation); break;
                case "evaluation campaign register":
                    parsed.Allow("state", "spec"); result = workspace.RegisterCampaign(ReadHypothesisInput<CampaignSpec>(parsed.Required("spec"))); break;
                case "evaluation f2 preflight":
                    parsed.Allow("state", "spec");
                    result = BuildF2Admission(workspace, ReadHypothesisInput<F2AdmissionSpec>(parsed.Required("spec"))); break;
                case "evaluation campaign incident":
                    parsed.Allow("state", "campaign", "spec"); result = workspace.RecordCampaignIncident(parsed.Required("campaign"), ReadHypothesisInput<CampaignIncidentSpec>(parsed.Required("spec"))); break;
                case "evaluation campaign shared-file-decision":
                    parsed.Allow("state", "campaign", "spec"); result = workspace.RecordCampaignSharedFileDecision(parsed.Required("campaign"), ReadHypothesisInput<CampaignSharedFileDecisionSpec>(parsed.Required("spec"))); break;
                case "evaluation campaign shared-files":
                    parsed.Allow("state", "campaign"); result = workspace.CampaignSharedFiles(parsed.Required("campaign")); break;
                case "evaluation campaign prepare":
                    parsed.Allow("state", "campaign", "spec"); result = workspace.PrepareCampaignAssessment(parsed.Required("campaign"), ReadHypothesisInput<CampaignAssessmentSpec>(parsed.Required("spec"))); break;
                case "evaluation campaign run":
                    parsed.Allow("state", "plan", "max-slots", "max-incidents", "owner", "lease-seconds");
                    result = workspace.RunCampaignAssessment(parsed.Required("plan"), new CampaignBudget(parsed.Integer("max-slots", 512), parsed.Integer("max-incidents", 1000)),
                        parsed.Optional("owner") ?? "campaign-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "evaluation campaign results":
                    parsed.Allow("state", "campaign", "all"); result = workspace.CampaignResults(parsed.Optional("campaign"), parsed.Boolean("all", false)); break;
                case "evaluation campaign show":
                    parsed.Allow("state", "campaign"); result = workspace.ShowCampaign(parsed.Required("campaign")); break;
                case "evaluation reference revise":
                    parsed.Allow("state", "basis", "parent", "spec"); result = workspace.RegisterEvaluationReference(parsed.Required("basis"), ReadHypothesisInput<EvaluationReferenceSpec>(parsed.Required("spec")), parsed.Optional("parent")); break;
                case "evaluation reference revisions":
                    parsed.Allow("state", "protocol", "all"); result = workspace.EvaluationReferences(parsed.Optional("protocol"), parsed.Boolean("all", false)); break;
                case "evaluation reference prepare":
                    parsed.Allow("state", "result", "reference", "spec"); result = workspace.PrepareReferenceEvaluation(parsed.Required("result"), parsed.Required("reference"), ReadHypothesisInput<EvaluationReferenceMatchSpec>(parsed.Required("spec"))); break;
                case "evaluation reference run":
                    parsed.Allow("state", "plan", "max-claims", "max-judgments", "max-matches", "owner", "lease-seconds");
                    result = workspace.RunReferenceEvaluation(parsed.Required("plan"), new EvaluationReferenceBudget(parsed.Integer("max-claims", 20000), parsed.Integer("max-judgments", 40000), parsed.Integer("max-matches", 20000)),
                        parsed.Optional("owner") ?? "reference-evaluation-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "evaluation reference results":
                    parsed.Allow("state", "result", "all"); result = workspace.ReferenceEvaluationResults(parsed.Optional("result"), parsed.Boolean("all", false)); break;
                case "evaluation register":
                    parsed.Allow("state", "snapshot", "spec"); result = workspace.RegisterEvaluation(parsed.Required("snapshot"), ReadHypothesisInput<EvaluationProtocolSpec>(parsed.Required("spec"))); break;
                case "evaluation protocols":
                    parsed.Allow("state", "all"); result = workspace.EvaluationProtocols(parsed.Boolean("all", false)); break;
                case "evaluation freeze":
                    parsed.Allow("state", "protocol", "variant", "package"); result = workspace.FreezeEvaluation(parsed.Required("protocol"), parsed.Required("variant"), parsed.Required("package")); break;
                case "evaluation outcome":
                    parsed.Allow("state", "protocol", "variant", "outcome", "reason"); result = workspace.RecordEvaluationOutcome(parsed.Required("protocol"), parsed.Required("variant"), parsed.Required("outcome"), parsed.Required("reason")); break;
                case "evaluation prepare":
                    parsed.Allow("state", "run", "spec"); result = workspace.PrepareEvaluation(parsed.Required("run"), ReadHypothesisInput<EvaluationSpec>(parsed.Required("spec"))); break;
                case "evaluation run":
                    parsed.Allow("state", "plan", "max-claims", "max-judgments", "owner", "lease-seconds");
                    result = workspace.RunEvaluation(parsed.Required("plan"), new EvaluationLimits(parsed.Integer("max-claims", 20000), parsed.Integer("max-judgments", 40000)),
                        parsed.Optional("owner") ?? "evaluation-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "evaluation results":
                    parsed.Allow("state", "run", "all"); result = workspace.EvaluationResults(parsed.Optional("run"), parsed.Boolean("all", false)); break;
                case "evaluation compare":
                    parsed.Allow("state", "protocol"); result = workspace.CompareEvaluation(parsed.Required("protocol")); break;
                case "hypothesis suggest":
                    parsed.Allow("state", "result", "max-bindings", "max-candidates", "max-evidence-references", "max-parents");
                    result = workspace.SuggestHypotheses(parsed.Required("result"), SuggestionLimits(parsed), cancellation); break;
                case "code rules suggest":
                case "rules suggest":
                    parsed.Allow("state", "result", "member-assignment-map", "max-bindings", "max-candidates", "max-evidence-references", "max-parents");
                    result = workspace.SuggestRuleCandidates(parsed.Required("result"), RuleLimits(parsed), cancellation,
                        parsed.Optional("member-assignment-map")); break;
                case "code rules rich-expanded-use-contrast":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ContrastRichExpandedOwnMemberUses(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules certified-expanded-use-contrast":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ContrastCertifiedExpandedOwnMemberUses(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-use-contrast":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ContrastExpandedOwnMemberUses(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules projected-simple-actions":
                    parsed.Allow("state", "include-map", "root");
                    result = workspace.ReadProjectedSimpleActions(parsed.Required("include-map"), parsed.Required("root"), cancellation); break;
                case "code rules projected-simple-actions-v4":
                    parsed.Allow("state", "include-map", "root");
                    result = workspace.ReadProjectedSimpleActionsV4(parsed.Required("include-map"), parsed.Required("root"), cancellation); break;
                case "code rules included-dependencies-v2":
                    parsed.Allow("state", "structure", "data", "include-map", "declaration", "max-depth", "max-nodes", "max-edges");
                    result = workspace.TraceIncludedAssignmentInputsV2(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), parsed.Required("declaration"), parsed.Integer("max-depth",8), parsed.Integer("max-nodes",250), parsed.Integer("max-edges",1000), cancellation); break;
                case "code rules included-dependencies":
                    parsed.Allow("state", "structure", "data", "include-map", "declaration", "max-depth", "max-nodes", "max-edges");
                    result = workspace.TraceIncludedAssignmentInputs(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), parsed.Required("declaration"), parsed.Integer("max-depth",8), parsed.Integer("max-nodes",250), parsed.Integer("max-edges",1000), cancellation); break;
                case "code rules included-assignments":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadIncludedAssignments(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules included-simple-uses":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadIncludedSimpleUses(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-diagnostics":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedDiagnosticOrigins(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules opaque-names":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadOpaqueNominalNames(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-scopes":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedOwnMemberScopes(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-data-scopes":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedTypedScopes(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules rich-typed-handle-uses":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadRichTypedHandleUses(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation:cancellation); break;
                case "code rules typed-object-uses":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExplicitTypedObjectUses(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation:cancellation); break;
                case "code rules expanded-available-else-scopes":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedAvailableElseScopes(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-labeled-while-scopes":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedLabeledWhileScopes(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-terminal-finally-scopes":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedTerminalFinallyScopes(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules expanded-rich-data-scopes":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadExpandedRichTypedScopes(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules own-members-provenance":
                    parsed.Allow("state", "structure", "data", "include-map");
                    result = workspace.ReadOwnMemberReferenceProvenance(parsed.Required("structure"), parsed.Required("data"), parsed.Required("include-map"), cancellation); break;
                case "code rules own-members":
                    parsed.Allow("state", "structure", "data");
                    result = workspace.ReadOwnMemberReferences(parsed.Required("structure"), parsed.Required("data"), cancellation); break;
                case "code rules projected":
                    parsed.Allow("state", "result", "include-map", "member-assignment-map");
                    result = workspace.SuggestProjectedRuleCandidates(parsed.Required("result"), parsed.Required("include-map"),
                        parsed.Optional("member-assignment-map"), cancellation); break;
                case "code rules prepare":
                case "rules prepare":
                    parsed.Allow("state", "result", "report", "select", "supersedes", "member-assignment-map", "max-bindings", "max-candidates", "max-evidence-references", "max-parents");
                    result = workspace.PrepareRuleCandidateHypothesis(parsed.Required("result"), Split(parsed.Required("select")), RuleLimits(parsed),
                        parsed.Optional("supersedes"), parsed.Required("report"), cancellation, parsed.Optional("member-assignment-map")); break;
                case "code synthesis partitions preview":
                case "code synthesis partitions prepare":
                case "code synthesis partitions run":
                case "code synthesis partitions reports":
                case "code synthesis partitions report":
                    result = RunAblCodeSynthesisPartitionCommand(command, parsed, workspace, readAblSynthesisConfiguration, cancellation); break;
                case "hypothesis prepare-suggested":
                    parsed.Allow("state", "result", "keys", "supersedes", "report", "max-bindings", "max-candidates", "max-evidence-references", "max-parents");
                    result = workspace.PrepareSuggestedHypothesis(parsed.Required("result"), parsed.Optional("keys") is { } selectedKeys ? Split(selectedKeys) : null,
                        SuggestionLimits(parsed), parsed.Optional("supersedes"), parsed.Optional("report"), cancellation); break;
                case "hypothesis prepare":
                    parsed.Allow("state", "result", "spec", "supersedes"); result = workspace.PrepareHypothesis(parsed.Required("result"), ReadHypothesisInput<HypothesisSpec>(parsed.Required("spec")), parsed.Optional("supersedes")); break;
                case "hypothesis contrast":
                    parsed.Allow("state", "package", "spec"); result = workspace.PrepareHypothesisContrast(parsed.Required("package"), ReadHypothesisInput<HypothesisContrastSpec>(parsed.Required("spec"))); break;
                case "hypothesis run":
                    parsed.Allow("state", "plan", "owner", "lease-seconds", "max-candidates", "max-aspects", "max-evidence-references");
                    result = workspace.RunHypothesis(parsed.Required("plan"), new HypothesisLimits(parsed.Integer("max-candidates", 1000), parsed.Integer("max-aspects", 10000), parsed.Integer("max-evidence-references", 40000)),
                        parsed.Optional("owner") ?? "hypothesis-local", parsed.Integer("lease-seconds", 300), cancellation); break;
                case "hypothesis packages":
                    parsed.Allow("state", "all"); result = workspace.HypothesisPackages(parsed.Boolean("all", false)); break;
                case "hypothesis graph":
                    parsed.Allow("state", "package"); result = workspace.HypothesisGraph(parsed.Required("package")); break;
                case "hypothesis concepts":
                    parsed.Allow("state", "package", "name"); result = workspace.HypothesisConcepts(parsed.Required("package"), parsed.Optional("name")); break;
                case "hypothesis evidence":
                    parsed.Allow("state", "package", "key"); result = workspace.HypothesisEvidence(parsed.Required("package"), parsed.Required("key")); break;
                case "queue list":
                    parsed.Allow("state"); result = workspace.Tasks(); break;
                case "queue add":
                    parsed.Allow("state", "snapshot", "kind", "key", "reason", "unit", "depends", "priority", "blocker");
                    result = workspace.Enqueue(parsed.Required("snapshot"), parsed.Required("kind"), parsed.Required("key"),
                        parsed.Required("reason"), parsed.Optional("unit"), Split(parsed.Optional("depends") ?? ""),
                        parsed.Integer("priority", 0), parsed.Optional("blocker"));
                    break;
                case "queue depend":
                    parsed.Allow("state", "id", "on"); result = workspace.Depend(parsed.Required("id"), parsed.Required("on")); break;
                case "queue claim":
                    parsed.Allow("state", "owner", "lease-seconds", "kind");
                    result = workspace.Claim(parsed.Required("owner"), parsed.Integer("lease-seconds", 300), parsed.Optional("kind"));
                    break;
                case "queue finish":
                    parsed.Allow("state", "id", "token", "outcome", "result", "evidence");
                    result = workspace.Finish(parsed.Required("id"), parsed.Required("token"),
                        ParseEnum<WorkState>(parsed.Required("outcome")), parsed.Required("result"), Split(parsed.Optional("evidence") ?? ""));
                    break;
                case "queue retry":
                    parsed.Allow("state", "id", "reason", "additional-attempts", "depends");
                    result = workspace.Retry(parsed.Required("id"), parsed.Required("reason"), parsed.Integer("additional-attempts", 0),
                        parsed.Optional("depends") is { } deps ? Split(deps) : null);
                    break;
                case "queue cancel":
                    parsed.Allow("state", "id", "reason"); result = workspace.Cancel(parsed.Required("id"), parsed.Required("reason")); break;
                case "queue recover":
                    parsed.Allow("state"); result = new { recovered = workspace.RecoverExpired() }; break;
                case "evidence list":
                    parsed.Allow("state", "all");
                    result = workspace.Evidence(parsed.Boolean("all", false)); break;
                case "evidence add":
                    parsed.Allow("state", "snapshot", "unit", "offset", "length", "symbol", "support", "claim", "producer");
                    result = workspace.AddEvidence(parsed.Required("snapshot"), parsed.Required("unit"),
                        new EvidenceLocation(parsed.Long("offset"), parsed.Long("length"), parsed.Optional("symbol")),
                        ParseEnum<Support>(parsed.Optional("support") ?? "Inferido"), parsed.Required("claim"), parsed.Optional("producer"));
                    break;
                default: throw new ArgumentException("Comando desconocido. Utilice --help.");
            }
            output.WriteLine(Wire.Encode(result));
            return 0;
        }
        catch (LocalWorkspaceBackupException ex)
        {
            error.WriteLine(Wire.Encode(new
            {
                error = ex.Message,
                tipo = ex.GetType().Name,
                code = ex.Code,
                relativePath = ex.RelativePath,
                artifactPath = ex.ArtifactPath
            }));
            return 2;
        }
        catch (WorkspaceWriteException ex)
        {
            error.WriteLine(Wire.Encode(new { error = "Escritura de estado no confirmada; operación detenida sin reintentar.", tipo = ex.GetType().Name, diagnostic = ex.Diagnostic }));
            return 2;
        }
        catch (OmniIkModelStoreException ex)
        {
            error.WriteLine(Wire.Encode(new { error = ex.Message, tipo = ex.GetType().Name, code = ex.Code }));
            return 2;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
                                  or UnauthorizedAccessException or JsonException or KeyNotFoundException or OverflowException
                                  || ex is OperationCanceledException && cancellation.IsCancellationRequested)
        {
            error.WriteLine(Wire.Encode(new { error = ex.Message, tipo = ex.GetType().Name }));
            return 2;
        }
    }

    private static string[] Split(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static HypothesisSuggestionLimits SuggestionLimits(Arguments parsed) => new(parsed.Integer("max-bindings", 20000),
        parsed.Integer("max-candidates", 1000), parsed.Integer("max-evidence-references", 40000), parsed.Integer("max-parents", 128));

    private static RuleCandidateLimits RuleLimits(Arguments parsed) => new(parsed.Integer("max-bindings", 20000),
        parsed.Integer("max-candidates", 1000), parsed.Integer("max-evidence-references", 20000), parsed.Integer("max-parents", 128));

    private static T ReadHypothesisInput<T>(string path, int maximumBytes = 2 * 1024 * 1024) =>
        Wire.Decode<T>(ReadJsonInput(path, maximumBytes));

    private static string ReadJsonInput(string path, int maximumBytes = 2 * 1024 * 1024)
    {
        var full = Paths.Full(path); Paths.NoLinks(Path.GetDirectoryName(full)!); var info = new FileInfo(full);
        Wire.Require(!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length > 0 && info.Length <= maximumBytes,
            $"Propuesta JSON enlazada/vacía/fuera de {maximumBytes / (1024 * 1024)} MiB.");
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read); using var memory = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = stream.Read(buffer)) > 0) { Wire.Require(memory.Length + count <= maximumBytes, "Propuesta JSON creció sobre su límite."); memory.Write(buffer, 0, count); }
        var bytes = memory.ToArray();
        var offset = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        return new System.Text.UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
    }
    private static T ParseEnum<T>(string value) where T : struct, Enum
        => Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed) ? parsed
            : throw new ArgumentException("Valor de estado/sustento no permitido.");

    private const string Help = """
    RAG local — base de inventario, evidencia y tareas (.NET 10).
    Salidas JSON; errores JSON en stderr y código de salida 2. No ejecuta fuentes.

    init             --state DIRECTORIO
    profile          (plantilla JSON con configuración desconocida)
    models preflight --managed-root DIRECTORIO_ABSOLUTO --spec modelo-local.json
    models import    --managed-root DIRECTORIO_ABSOLUTO --spec modelo-local.json
    pilot portable-preview --state DIRECTORIO [--config "rol=ruta;rol=ruta"]
    pilot portable-create --state DIRECTORIO --output PAQUETE --preview REVISION --offline-confirmed true [--config "rol=ruta;rol=ruta"]
    pilot portable-check --package PAQUETE --destination RAIZ_NUEVA --sha256 HUELLA
    pilot portable-restore --package PAQUETE --destination RAIZ_NUEVA --sha256 HUELLA --offline-confirmed true
    pilot portable-rollback --destination RAIZ_NUEVA --quarantine CARPETA_AUSENTE --receipt-sha256 HUELLA --offline-confirmed true
    portable sólo reubica bibliotecas publicadas; no sustituye destinos ni transforma raíces ABL/repositorio.
    No incluye credenciales; runtime/identidad y dependencias externas requieren preflight del operador.
    backup inspect  --state DIRECTORIO
    backup create   --state DIRECTORIO --output PAQUETE --offline-confirmed true
    backup verify   --package PAQUETE
    backup restore  --package PAQUETE --destination DIRECTORIO --offline-confirmed true
    inspect Ready=false y verify Valid=false conservan el DTO JSON con incidencias en stdout y salen con código 2.
    scan             --root DIRECTORIO --source ID [--state DIR] [--profile JSON] [--extensions .p,.i]
    config inspect   --source ID --units uno.pf,dos.pf [--state DIR]
                     [--max-file-bytes 262144 --max-total-bytes 1048576 --max-occurrences 2000]
    member-assignments prepare --source ID --control-map ID [--state DIR --max-statements 10000 --max-assignments 10000 --max-map-assignments 100000 --snapshot ID --generation N]
    member-assignments run     --source ID --control-map ID [--state DIR --max-tasks 100 --owner NOMBRE --lease-seconds 300 --max-statements 10000 --max-assignments 10000 --max-map-assignments 100000 --snapshot ID --generation N]
    member-assignments results [--all true|false --state DIR]
    member-assignments maps    [--all true|false --state DIR]
    code rules suggest --result ID [--member-assignment-map ID --state DIR]
    code rules rich-expanded-use-contrast --structure ID --data ID --include-map ID [--state DIR]
    code rules certified-expanded-use-contrast --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-use-contrast --structure ID --data ID --include-map ID [--state DIR]
    code rules projected-simple-actions --include-map ID --root PATH [--state DIR]
    code rules projected-simple-actions-v4 --include-map ID --root PATH [--state DIR]
    code rules included-dependencies-v2 --structure ID --data ID --include-map ID --declaration ID [--max-depth 8 --max-nodes 250 --max-edges 1000 --state DIR]
    code rules included-dependencies --structure ID --data ID --include-map ID --declaration ID [--max-depth 8 --max-nodes 250 --max-edges 1000 --state DIR]
    code rules included-assignments --structure ID --data ID --include-map ID [--state DIR]
    code rules included-simple-uses --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-diagnostics --structure ID --data ID --include-map ID [--state DIR]
    code rules opaque-names --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-scopes --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-data-scopes --structure ID --data ID --include-map ID [--state DIR]
    code rules rich-typed-handle-uses --structure ID --data ID --include-map ID [--state DIR]
    code rules typed-object-uses --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-available-else-scopes --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-labeled-while-scopes --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-terminal-finally-scopes --structure ID --data ID --include-map ID [--state DIR]
    code rules expanded-rich-data-scopes --structure ID --data ID --include-map ID [--state DIR]
    code rules own-members-provenance --structure ID --data ID --include-map ID [--state DIR]
    code rules own-members --structure ID --data ID [--state DIR]
    code rules projected --result ID --include-map ID [--member-assignment-map ID --state DIR]
    code rules prepare --result ID --report ID --select CLAVE[,CLAVE] [--member-assignment-map ID --state DIR]
    documents prepare --source ID --spec corpus-ficticio.json [--state DIR]
    documents run     --plan ID [--owner NOMBRE --lease-seconds 300 --state DIR]
    documents pdf run --plan ID --extraction paginas.json [--owner NOMBRE --lease-seconds 300 --state DIR]
    documents pdf cite --result ID --evidence ID [--state DIR]
    documents csv cite --result ID --evidence ID [--state DIR]
    documents plans   [--all true|false --state DIR]
    documents results [--plan ID --all true|false --state DIR]
    documents chunks  --result ID --unit RUTA [--state DIR]
    documents search  --result ID --query TEXTO [--match all|any --max-hits 10 --allow-partial true|false --state DIR]
    documents knowledge compare --spec comparacion-documental-ficticia.json [--state DIR]
    documents knowledge impact --spec comparacion-documental-ficticia.json [--max-seeds 20 --max-visits 200 --max-edges 1000 --max-depth 10 --state DIR]
    documents knowledge search --spec busqueda-conocimiento-ficticia.json [--state DIR]
    documents knowledge context --spec contexto-conocimiento-ficticio.json [--state DIR]
    documents hybrid index --spec vectores-documentales-ficticios.json [--state DIR]
    documents hybrid search --index indice-ficticio.json --spec consulta-ficticia.json [--state DIR]
    documents hybrid context --index indice-ficticio.json --spec contexto-hibrido-ficticio.json [--state DIR]
    documents embeddings index --provider perfil-local.json --spec corpus.json [--state DIR]
    documents library sync --library ID --root DIR --provider JSON [--max-documents 8 --python EXE --worker PY --preview-id ID --structured-pdf true --state DIR]
    documents library preview --library ID [--structured-pdf true --state DIR]
    documents wikipedia capture --spec JSON --output NEW_DIR
    documents wikipedia prepare --package JSON --output NEW_DIR
    documents library seal-wikipedia --library ID --manifest PREPARED/wikipedia.json [--state DIR]
    documents library status [--library ID --state DIR]
    documents library list --library ID [--state DIR]
    documents library page --library ID [--offset N --limit N --state DIR]
    documents library access --library ID --path RUTA --allowed true|false [--state DIR]
    documents library search --library ID --spec JSON --provider JSON [--state DIR]
    documents library answer --library ID --spec JSON --provider JSON --generator JSON [--state DIR]
    documents library cite --library ID --evidence ID [--state DIR]
    documents library register-indexed --library ID --root DIR [--state DIR]
    documents library migrate-index --library ID [--state DIR]
    documents library catalog --library ID [--rollback true --state DIR]
    documents library migrate-catalog --library ID --preview-id ID --confirm true [--rollback true --state DIR]
    documents export pack --spec JSON --output PAQUETE
    documents export validate --package PAQUETE --sha256 SHA --registration JSON
    documents export preview --package PAQUETE --sha256 SHA --registration JSON --library ID --state DIR
    documents export import --package PAQUETE --sha256 SHA --registration JSON --library ID --state DIR --confirm SHA
    documents confluence snapshot --site https://NOMBRE.atlassian.net --space CLAVE --source fixture-ID --dataset fixture-ID
        --config-revision REV --email-env VARIABLE --token-env VARIABLE --output SPEC.json [--page-size 25]
    documents embeddings context --provider perfil-local.json --index indice.json --spec pregunta.json [--state DIR]
    documents embeddings evaluate --provider perfil-local.json --index indice.json --spec referencia.json [--state DIR]
    documents answer --provider embeddings-local.json --generator generacion-local.json --index indice.json --spec pregunta.json [--state DIR]
    documents answer prepare --generator generacion-local.json --index indice.json --spec referencia.json [--state DIR]
    documents answer evaluate --provider embeddings-local.json --generator generacion-local.json --index indice.json --protocol protocolo.json [--state DIR]
    documents answer preflight --provider embeddings-local.json --generator generacion-local.json --index indice.json --protocol protocolo.json [--state DIR]
    documents answer evaluate-verified --provider embeddings-local.json --generator generacion-local.json --index indice.json --protocol protocolo.json [--state DIR]
    documents knowledge describe --result ID --key CLAVE [--all true|false --state DIR]
    documents knowledge dictionary --result ID [--term TEXTO --match exact|prefix|contains --offset 0 --limit 100 --all true|false --state DIR]
    documents knowledge graph --result ID [--max-nodes 100 --max-edges 1000 --all true|false --state DIR]
    documents knowledge trace --result ID --key CLAVE [--direction dependencies|dependents --max-depth 20 --max-nodes 100 --max-edges 1000 --all true|false --state DIR]
    documents knowledge route --result ID --from CLAVE --to CLAVE [mismos límites de trace]
    documents knowledge citations --result ID [--key CLAVE --field Definition --evidence ID --offset 0 --limit 100 --all true|false --state DIR]
    documents evaluation protocol --context ID --spec protocolo-documental-ficticio.json [--state DIR]
    documents evaluation protocols [--all true|false --state DIR]
    documents evaluation freeze --protocol ID --variant CLAVE --result ID_PROPUESTAS [--state DIR]
    documents evaluation outcome --protocol ID --variant CLAVE --outcome Failed|Cancelled|NoOutput --reason CODIGO [--state DIR]
    documents evaluation prepare --run ID --spec dictamenes-ficticios.json [--state DIR]
    documents evaluation run --plan ID [--max-claims 20000 --max-judgments 40000 --owner NOMBRE --lease-seconds 300 --state DIR]
    documents evaluation results [--run ID --all true|false --state DIR]
    documents evaluation show --result ID [--all true|false --state DIR]
    documents evaluation compare --protocol ID [--state DIR]
    documents proposals prepare --spec propuestas-documentales-ficticias.json [--state DIR]
    documents proposals run     --plan ID [--owner NOMBRE --lease-seconds 300 --state DIR]
    documents proposals plans   [--all true|false --state DIR]
    documents proposals results [--plan ID --all true|false --state DIR]
    documents proposals show    --result ID [--all true|false --state DIR]
    documents proposals cite    --result ID --key CLAVE --field Condition [--state DIR]
    documents context prepare --spec contexto-ficticio.json [--state DIR]
    documents context run     --plan ID [--owner NOMBRE --lease-seconds 300 --state DIR]
    documents context plans   [--all true|false --state DIR]
    documents context results [--plan ID --all true|false --state DIR]
    documents context show    --result ID [--state DIR]
    documents context cite    --result ID --citation C1 [--state DIR]
    provenance register --snapshot ID --spec procedencia-ficticia.json [--state DIR]
    provenance list     [--source ID --all true|false --state DIR]
    provenance show     --id ID [--state DIR]
    snapshots        [--state DIR]
    snapshot         --id ID [--state DIR]
    diff             --before ID --after ID [--state DIR]
    status | verify  [--state DIR]

    analysis prepare --source ID [--state DIR]
    analysis run     --source ID [--state DIR] [--owner NOMBRE] [--lease-seconds 300]
                     [--max-tasks 100] [--max-bytes 4194304] [--max-tokens 100000] [--max-references 10000]
                     [--max-graph-nodes 20000] [--max-graph-edges 100000]
    analysis units | analysis graph [--state DIR] [--all true|false]

    structure prepare --source ID [--state DIR]
    structure run    --source ID [--state DIR] [--max-items 10000] [--max-depth 128]
                     (admite los mismos presupuestos/owner/lease de analysis run; cuenta también sus dependencias)
    structure units | structure map [--state DIR] [--all true|false]

    contracts prepare --source ID [--state DIR]
    contracts run    --source ID [--state DIR] [--max-checks 10000] [--max-arguments 10000] [--max-parameters 10000]
                     (admite presupuestos/owner/lease anteriores; cuenta también dependencias)
    contracts units | contracts map [--state DIR] [--all true|false]

    flow prepare     --source ID [--state DIR]
    flow run         --source ID [--state DIR] [--max-expression-nodes 10000] [--max-value-links 20000]
                     [--max-function-checks 10000] [--max-expression-depth 64] (presupuestos anteriores admitidos)
    flow units | flow map [--state DIR] [--all true|false]
    flow trace       --map ID --node ID [--max-depth 20] [--max-links 200] [--state DIR]
    flow propagate-origins --map ID --modules ID [--max-states 10000 --max-relations 50000] [--origin ID --node ID] [--state DIR]
                      Devuelve cierre candidato y frontera, o testigo especifico sin unir rutas.
                      No guarda checkpoint: ampliar limites recalcula; Ctrl+C no publica resultado.

    code rules suggest --result ID [--max-bindings 20000 --max-candidates 1000 --max-evidence-references 20000 --max-parents 128 --state DIR]
    code rules prepare --result ID --report ID --select CLAVE,CLAVE [--supersedes PAQUETE --state DIR]
    control prepare  --source ID [--state DIR]
    control run      --source ID [--state DIR] [--max-control-nodes 10000] [--max-control-edges 20000]
                     [--max-control-depth 128] (límites léxicos/mapa, tareas, owner y lease admitidos)
    control units | control map [--state DIR] [--all true|false]
    control context  --map ID --unit RUTA --offset BYTE [--max-parents 128] [--state DIR]
    control includes --map ID --include-map ID --root RUTA --offset BYTE_VIRTUAL [--max-parents 128] [--state DIR]
    control projected --include-map ID --root RUTA [--state DIR]
    control error-flow --map ID --unit RUTA [--offset N] [--take 50] [--state DIR]
    control overlay  --map ID --value-map ID --value-node ID [--max-parents 128] [--state DIR]
    schema prepare | schema run --source ID --schema-units a.df,b.df [--state DIR]
    schema run       admite límites léxicos/estructurales, tareas, owner, lease y
                     --max-schema-objects 10000 --max-index-fields 20000 --max-schema-bindings 20000
    schema units | schema map [--state DIR] [--all true|false]
    schema lookup    --map ID --kind Database|Table|Field|Index --name NOMBRE [--state DIR]
    schema compare   --before ID --after ID [--kind Database|Table|Field|Index --offset 0 --max-items 100 --max-details 20]
                     [--allow-profile-change true|false --allow-selection-change true|false --state DIR]
    schema triggers  --source ID --schema-units a.df,b.df [--max-file-bytes 4194304 --max-declarations 2000 --state DIR]
    schema bindings  --map ID [--unit RUTA] [--state DIR]
    modules prepare | modules run --source ID [--state DIR]
    modules run      admite límites de flow, tareas, owner y lease, además de
                     --max-entry-parameters 10000 --max-external-calls 10000
                     --max-module-bridges 20000 --max-module-matches 20000
    modules units | modules map [--state DIR] [--all true|false]
    modules checks   --map ID [--unit RUTA] [--state DIR]
    modules trace    --map ID --node ID [--direction incoming|outgoing] [--max-depth 20] [--max-links 200]
                     [--state DIR]
    includes prepare | includes run --source ID [--state DIR]
    includes run     admite límites léxicos/mapa, tareas, owner, lease y
                     --max-include-markers 10000 --max-projection-segments 20000 --max-include-occurrences 10000
                     --max-include-depth 128 --max-projected-bytes 16777216
    includes units | includes map [--state DIR] [--all true|false]
    includes locate  --map ID --root RUTA --offset BYTE_VIRTUAL [--state DIR]
    includes source  --map ID --unit RUTA --offset BYTE_ORIGINAL [--root RUTA] [--max-results 200] [--state DIR]
    includes evidence --map ID --evidence ID [--root RUTA] [--max-results 200] [--state DIR]
     includes profile-prepare | profile-run --source ID [--state DIR]
     includes profile-run admite los mismos límites de lectura/proyección y cancelación que includes run.
     includes profile-units | profile-map [--state DIR] [--all true|false]
     includes profile-locate --map ID --root RUTA --offset BYTE_VIRTUAL [--state DIR]
     includes profile-source --map ID --unit RUTA --offset BYTE_ORIGINAL [--root RUTA] [--max-results 200] [--state DIR]
    dynamic prepare | dynamic run --source ID [--state DIR]
    dynamic run      admite límites de modules, tareas, owner, lease y
                     --max-dynamic-calls 10000 --max-dynamic-expressions 20000 --max-dynamic-hints 10000
                     --max-origin-visits 40000 --max-dynamic-candidates 20000 --max-dynamic-depth 128
    dynamic units | dynamic map [--state DIR] [--all true|false]
    dynamic calls    --map ID [--unit RUTA] [--state DIR]
    dynamic trace    --map ID --call ID [--role target|receiver] [--max-depth 20] [--max-visits 200] [--state DIR]

    data prepare     --source ID --schema-units modelo.df [--state DIR]
    data run         --source ID --schema-units modelo.df [--state DIR] [--max-tasks 100]
                     [--max-data-statements 10000] [--max-data-accesses 20000]
                     [--max-data-bindings 40000] [--max-data-dependencies 40000]
    data units | data map [--state DIR] [--all true|false]
    data accesses    --map ID [--unit RUTA] [--state DIR]
    data lookup      --map ID --kind Table|Field --name NOMBRE [--state DIR]
    data context     --map ID --access ID [--max-parents 128] [--state DIR]

    explore prepare  --dynamic-map ID --data-map ID [--roots a.p,b.p] [--direction both|incoming|outgoing] [--state DIR]
    explore run      --plan ID [--max-tasks 100] [--max-visits 1000] [--max-edges 10000] [--max-depth 20] [--state DIR]
                     [--max-explore-nodes 20000] [--max-explore-edges 100000] [--max-explore-needs 40000]
    explore plans | explore graph [--state DIR]
    explore results  [--plan ID] [--all true|false] [--state DIR]
    explore frontier --result ID [--max-items 200] [--state DIR]
    explore route    --result ID --node ID [--state DIR]
    explore oo run     --graph ID [--state DIR]
    explore oo show    --graph ID [--historical true] [--state DIR]
    explore oo evidence --graph ID --ids ID[,ID...] [--historical true] [--state DIR]
    explore buffer-fields run --graph ID [--state DIR]
    explore buffer-fields show --graph ID [--historical true] [--state DIR]
    explore buffer-fields evidence --graph ID --ids ID[,ID...] [--historical true] [--state DIR]

    lineage prepare --types-result ID --module-map ID --spec linaje-ficticio.json [--state DIR]
    lineage run --plan ID [--max-nodes 50000 --max-edges 200000 --max-evidence 400000] [--state DIR]
    lineage plans [--all true|false] [--state DIR]
    lineage results [--plan ID --all true|false] [--state DIR]
    lineage nodes --result ID [--unit RUTA --kind TIPO --max-items 200] [--state DIR]
    lineage trace --result ID --node ID [--direction incoming|outgoing --max-depth 20 --max-nodes 1000 --max-edges 10000] [--state DIR]
    lineage route --result ID --from ID --to ID [--direction incoming|outgoing --max-depth 20 --max-nodes 1000 --max-edges 10000] [--state DIR]
    schema types prepare --data-map ID --value-map ID --spec tipos-ficticios.json [--state DIR]
    schema types prepare --discovery ID --spec tipos-ficticios.json [--state DIR]
    schema types run --plan ID [--max-bindings 40000 --max-assignments 10000 --max-evidence 200000 --max-depth 32] [--state DIR]
    schema types plans [--all true|false] [--state DIR]
    schema types results [--plan ID --all true|false] [--state DIR]
    schema types binding --result ID --binding ID [--state DIR]
    schema types assignment --result ID --unit RUTA --step ID [--state DIR]
    hypothesis compare prepare --before ID_EXPEDIENTE --after ID_EXPEDIENTE --spec comparacion-ficticia.json [--state DIR]
    hypothesis compare run --plan ID [--max-candidates 20000 --max-fields 100000 --max-anchors 200000] [--state DIR]
    hypothesis compare plans [--all true|false] [--state DIR]
    hypothesis compare results [--plan ID] [--all true|false] [--state DIR]
    evidence audit prepare --package ID --spec auditoria-ficticia.json [--state DIR]
    evidence audit prepare --discovery ID --spec auditoria-ficticia.json [--state DIR]
    evidence audit run --plan ID [--max-units 1000 --max-total-bytes 67108864 --max-file-bytes 4194304 --max-ranges 40000] [--state DIR]
    evidence audit plans [--all true|false] [--state DIR]
    evidence audit results [--plan ID] [--all true|false] [--state DIR]
    discovery prepare --snapshot ID --spec receta-ficticia.json [--state DIR]
    discovery run --plan ID [--max-stages 6] [--owner NOMBRE] [--lease-seconds 300] [--state DIR]
    discovery resume --plan ID --reason MOTIVO [--max-stages 6] [--additional-attempts 0] [--state DIR]
    discovery show --plan ID [--state DIR]
    discovery list [--all true|false] [--state DIR]
    discovery history --plan ID [--state DIR]
    discovery freeze --plan ID --protocol ID --variant CLAVE [--state DIR]
    evaluation campaign register --spec campana-ficticia.json [--state DIR]
    evaluation f2 preflight --spec admision-f2.json [--state DIR]
    evaluation campaign incident --campaign ID --spec incidente-ficticio.json [--state DIR]
    evaluation campaign shared-file-decision --campaign ID --spec decision-ficticia.json [--state DIR]
    evaluation campaign shared-files --campaign ID [--state DIR]
    evaluation campaign prepare --campaign ID --spec seleccion-ficticia.json [--state DIR]
    evaluation campaign run --plan ID [--max-slots 512] [--max-incidents 1000] [--state DIR]
    evaluation campaign results [--campaign ID] [--all true|false] [--state DIR]
    evaluation campaign show --campaign ID [--state DIR]
    evaluation reference revise --basis ID_MEDICION --spec referencia-ficticia.json [--parent ID_REFERENCIA] [--state DIR]
    evaluation reference revisions [--protocol ID] [--all true|false] [--state DIR]
    evaluation reference prepare --result ID_MEDICION --reference ID_REFERENCIA --spec correspondencias-ficticias.json [--state DIR]
    evaluation reference run --plan ID [--max-claims 20000] [--max-judgments 40000] [--max-matches 20000] [--state DIR]
    evaluation reference results [--result ID_MEDICION] [--all true|false] [--state DIR]
    evaluation register --snapshot ID --spec protocolo-ficticio.json [--state DIR]
    evaluation protocols [--all true|false] [--state DIR]
    evaluation freeze --protocol ID --variant CLAVE --package ID [--state DIR]
    evaluation outcome --protocol ID --variant CLAVE --outcome Failed|Cancelled|NoOutput --reason CODIGO [--state DIR]
    evaluation prepare --run ID --spec dictamenes-ficticios.json [--state DIR]
    evaluation run --plan ID [--max-claims 20000] [--max-judgments 40000] [--state DIR]
    evaluation results [--run ID] [--all true|false] [--state DIR]
    evaluation compare --protocol ID [--state DIR]
    hypothesis suggest --result ID [--max-bindings 20000] [--max-candidates 1000] [--max-evidence-references 40000] [--max-parents 128] [--state DIR]
    code rules suggest --result ID [--max-bindings 20000] [--max-candidates 1000] [--max-evidence-references 20000] [--max-parents 128] [--state DIR]
    code rules prepare --result ID --report ID --select CLAVE,CLAVE [--state DIR]
    code synthesis partitions preview --result ID --report ID --generator PERFIL.json [--member-assignment-map ID --max-candidates 24 --max-evidence-references 256 --max-context-utf8-bytes 32768 --max-output-utf8-bytes 4096 --state DIR]
    code synthesis partitions prepare --result ID --report ID --expected-manifest ID --partition ID --protocol ID --variant KEY --generator PERFIL.json [--member-assignment-map ID --expected-input-sha SHA --max-candidates 24 --max-evidence-references 256 --max-context-utf8-bytes 32768 --max-output-utf8-bytes 4096 --state DIR]
    code synthesis partitions run --plan ID --generator PERFIL.json [--owner NAME --lease-seconds 300 --state DIR]
    code synthesis partitions reports --plan ID [--all true|false --state DIR]
    code synthesis partitions report --report ID [--historical true|false --state DIR]
    preview no escribe ni inicia runtime; prepare crea un plan sin despacho; run es explícito por plan y sin reintento automático.
    Reutilice exactamente los mismos IDs, perfil y límites entre preview y prepare; los candidatos bloqueados no se truncan.
    hypothesis prepare-suggested --result ID [--keys CLAVE,...] [--report ID] [--supersedes ID] [mismos límites de suggest] [--state DIR]
    hypothesis prepare --result ID --spec propuestas.json [--supersedes ID] [--state DIR]
    hypothesis contrast --package ID --spec contraste.json [--state DIR]
    hypothesis run   --plan ID [--max-candidates 1000] [--max-aspects 10000] [--max-evidence-references 40000] [--state DIR]
    hypothesis packages [--all true|false] [--state DIR]
    hypothesis graph --package ID [--state DIR]
    hypothesis concepts --package ID [--name NOMBRE] [--state DIR]
    hypothesis evidence --package ID --key CLAVE [--state DIR]

    queue list       [--state DIR]
    queue add        --snapshot ID --kind TIPO --key CLAVE --reason MOTIVO
                     [--unit RUTA_RELATIVA] [--depends ID,ID] [--priority ENTERO] [--blocker MOTIVO]
    queue depend     --id ID --on PREDECESORA
    queue claim      --owner NOMBRE [--lease-seconds 300] [--kind TIPO]
    queue finish     --id ID --token TOKEN --outcome Resuelta|Parcial|Fallida|Bloqueada|Cancelada --result TEXTO
                     [--evidence ID,ID]
    queue retry      --id ID --reason MOTIVO [--additional-attempts ENTERO] [--depends ID,ID]
    queue cancel     --id ID --reason MOTIVO
    queue recover    (concilia arrendamientos vencidos; no presume resultados)

    evidence add     --snapshot ID --unit RUTA --offset BYTE --length BYTES --claim TEXTO
                     [--symbol SIMBOLO] [--support Extraido|Inferido] [--producer ID_TAREA]
    evidence list    [--all true|false]

    Todos los comandos queue/evidence admiten --state DIR. Valor por defecto: .rag-state del directorio actual.
    backup exporta solo el estado local; las dependencias externas se declaran, no se copian ni se buscan.
    verify e inspect son de solo lectura. restore solo admite la ruta original registrada y un destino ausente;
    no reemplaza directorios ni cierra procesos. --offline-confirmed es una declaración del operador, no
    garantiza aislamiento ni desconexión empresarial.
    Fuente y estado deben estar separados. Extensiones predeterminadas: .p,.w,.i,.cls,.df.
    analysis run procesa tareas reales de extracción léxica ABL y mapa del inventario. Nunca ejecuta ABL.
    PROPATH es una lista ordenada de rutas relativas a la raíz; solo enlaza candidatos exactos del inventario.
    No preprocesa, no resuelve RUN dinámico/interno ni acredita flujo ejecutado o reglas de negocio.
    structure añade rutinas/declaraciones locales y referencias textuales de datos; coincidencia local única bajo contrato.
    No resuelve esquema, tipos de expresiones, efectos transaccionales ni ejecución de llamadas.
    contracts compara cantidad/modo/tipos nominales demostrados del subconjunto RUN local escalar.
    MatchedSubset no valida el programa completo; conversiones, funciones y expresiones desconocidas dejan pendientes.
    flow añade funciones escalares/expresiones simbólicas y trazas de dependencias potenciales; no evalúa valores ni operadores.
    control añade IF/ELSE, bloques/bucles, transacción explícita, políticas y manejadores/transferencias textuales.
    schema lee una selección explícita .df y vincula nombres candidatos; no carga ni acredita esquema desplegado.
    modules añade contratos RUN externos y puentes de parámetros potenciales; sin ejecución ni reaching definitions.
     includes proyecta procedencia candidata sin guardar texto expandido; profile-* agrega sustituciones acotadas por defines del perfil y argumentos simples; mapas parciales son consultables con huecos.
    dynamic rastrea nombres/receptores y destinos candidatos sin evaluar expresiones o ejecutar llamadas.
    No evalúa guardas, despacho de errores/FINALLY, rollback ni ejecución; overlay exige la misma revisión/perfil/activación.
    inspeccion.textual conserva la revisión integral pendiente; no la cierra el adaptador acotado.
    Las evidencias son declaraciones locales con localizador de bytes, sin aprobación comercial.
    """;

    private sealed class Arguments
    {
        public List<string> Commands { get; } = [];
        private Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
        public static Arguments Parse(string[] args)
        {
            var result = new Arguments();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                {
                    if (result.Options.Count != 0) throw new ArgumentException("Los nombres de comando deben preceder a las opciones.");
                    result.Commands.Add(arg); continue;
                }
                var key = arg[2..];
                if (key.Length == 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("Cada opción requiere un valor: " + arg);
                if (!result.Options.TryAdd(key, args[++i])) throw new ArgumentException("Opción duplicada: " + arg);
            }
            return result;
        }
        public void Allow(params string[] names)
        {
            foreach (var key in Options.Keys)
                if (!names.Contains(key, StringComparer.Ordinal)) throw new ArgumentException("Opción no admitida: --" + key);
        }
        public string? Optional(string key) => Options.GetValueOrDefault(key);
        public string Required(string key) => Wire.Text(Optional(key) ?? "", "--" + key);
        public int Integer(string key, int fallback) => Optional(key) is not { } value ? fallback
            : int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number
                : throw new ArgumentException("Se requiere entero en --" + key);
        public long Long(string key) => long.TryParse(Required(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number : throw new ArgumentException("Se requiere entero en --" + key);
        public bool Boolean(string key, bool fallback) => Optional(key) is not { } value ? fallback
            : bool.TryParse(value, out var result) ? result : throw new ArgumentException("Se requiere true o false en --" + key);
    }
}





