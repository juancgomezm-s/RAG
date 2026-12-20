using System.Security.Cryptography;
using System.Text;
using Rag.Core;

// Known synthetic development controls, not an independent or held-out reference.
var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new Exception("Fresh output required");
Directory.CreateDirectory(root);
var checks = new List<object>();
void Check(string name, bool pass)
{
    checks.Add(new { name, pass });
    File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(checks));
    Console.WriteLine((pass ? "PASS " : "FAIL ") + name);
    if (!pass) throw new Exception(name);
}
void Reject(string name, Action action)
{
    var rejected = false;
    try { action(); } catch (InvalidOperationException) { rejected = true; }
    Check(name, rejected);
}
if (args.Skip(1).Contains("--admission-only"))
{
    AdmissionDryRun.Run(root, Check);
    return;
}
const string schema = "ADD DATABASE \"laboratory\"\nADD TABLE \"Customer\"\nADD FIELD \"CustNum\" OF \"Customer\" AS integer\n EXTENT 0\nADD FIELD \"Balance\" OF \"Customer\" AS decimal\n EXTENT 0\n.\n";
(Workspace W, string Source, string State, Snapshot Snapshot, DiscoveryRecipe Recipe) Setup(string name, string helper, string predicate, bool empty = false)
{
    var dir = Path.Combine(root, name); var source = Path.Combine(dir, "source");
    Directory.CreateDirectory(source);
    File.WriteAllText(Path.Combine(source, "schema.df"), schema, new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(source, "entry.p"), empty ? "/* No action in this entry; other units remain inventoried. */\n" : $"RUN {helper}.p.\n", new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(source, helper + ".p"), $"IF Customer.CustNum {predicate} THEN\n ASSIGN Customer.Balance = 10.\n", new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(source, "obvious-balance-writer.p"), "ASSIGN Customer.Balance = -99999.\n", new UTF8Encoding(false));
    var state = Path.Combine(dir, "state"); var w = new Workspace(state);
    var snapshot = w.Scan(source, "own", new AnalysisProfile { Name = "Known synthetic rule ingestion", LanguageVersion = "11.7", EncodingName = "utf-8", SchemaVersion = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema))), ProPath = ["."], Defines = new() }, [".p", ".df"]).Snapshot;
    var recipe = new DiscoveryRecipe { Key = "entry-candidates", RootPath = "entry.p", SchemaPaths = ["schema.df"], Direction = "outgoing", MaxTasksPerStage = 1000 };
    Check(name + "-scan-does-not-implicitly-produce-dossier", w.RuleIngestionDossiers(snapshot.Id).Count == 0);
    Check(name + "-inventory-retains-unreachable-writer", snapshot.Entries.Any(e => e.Path == "obvious-balance-writer.p" && e.State == EntryState.Incluida));
    return (w, source, state, snapshot, recipe);
}
var reports = new List<RuleIngestionDossier>();
foreach (var c in new[] { ("A", "helper", "> 0"), ("B", "renamed", "> 0"), ("C", "renamed", "> 5") })
{
    var x = Setup(c.Item1, c.Item2, c.Item3);
    // Explicit ingestion is the first analysis call; no functional query is made.
    var d = x.W.AnalyzeRuleIngestion(x.Snapshot.Id, x.Recipe);
    File.WriteAllText(Path.Combine(root, c.Item1, "dossier-before-query.json"), Wire.Encode(d));
    reports.Add(d);
    Check(c.Item1 + "-explicit-ingestion-persists-candidates", d.Report is { Candidates.Count: > 0 } && d.State == "Candidates");
    var report = d.Report!;
    Check(c.Item1 + "-reachable-action-excludes-decoy", report.Candidates.Any(r => r.UnitPath == c.Item2 + ".p" && r.Action.Citations.Any(q => q.Text?.Contains("Balance = 10", StringComparison.Ordinal) == true)) && report.Candidates.All(r => r.UnitPath != "obvious-balance-writer.p"));
    Check(c.Item1 + "-guard-has-original-predicate", report.Candidates.Any(r => r.Condition.Citations.Any(q => q.Text?.Contains("CustNum " + c.Item3, StringComparison.Ordinal) == true)));
    var persisted = new Workspace(x.State).ReadRuleIngestion(d.Id);
    Check(c.Item1 + "-restart-keeps-exact-sealed-report", Wire.Encode(d) == Wire.Encode(persisted));
    var replay = x.W.AnalyzeRuleIngestion(x.Snapshot.Id, x.Recipe);
    Check(c.Item1 + "-repetition-does-not-rewrite", Wire.Encode(d) == Wire.Encode(replay) && x.W.RuleIngestionDossiers(x.Snapshot.Id).Count == 1);
    Check(c.Item1 + "-candidate-does-not-assert-runtime", report.Candidates.All(r => r.ControlAssessment?.RuntimeVerified != true) && report.ScopeStatement.Contains("No acredita", StringComparison.Ordinal));
    x.W.Scan(x.Source, "own", x.Snapshot.Profile with { Name = "different-profile" }, [".p", ".df"]);
    Reject(c.Item1 + "-stale-profile-report-is-not-current", () => x.W.ReadRuleIngestion(d.Id));
}
Check("rename-preserves-candidate-count", reports[0].Report!.Candidates.Count == reports[1].Report!.Candidates.Count);
Check("predicate-change-is-not-old-guard", !reports[2].Report!.Candidates.Any(r => r.Condition.Citations.Any(q => q.Text?.Contains("CustNum > 0", StringComparison.Ordinal) == true)));
var none = Setup("empty", "helper", "> 0", empty: true);
var emptyReport = none.W.AnalyzeRuleIngestion(none.Snapshot.Id, none.Recipe);
Check("no-rules-in-reachable-scope-is-not-global-absence", emptyReport.State == "NoCandidatesInScope" && emptyReport.Report is { Candidates.Count: 0 });
var cancelled = Setup("cancelled", "helper", "> 0");
using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
var cancelledReport = cancelled.W.AnalyzeRuleIngestion(cancelled.Snapshot.Id, cancelled.Recipe, cancellation: cancellation.Token);
Check("producer-cancellation-is-not-empty-success", cancelledReport.State == "Cancelled" && cancelledReport.Report is null && new Workspace(cancelled.State).ReadRuleIngestion(cancelledReport.Id).State == "Cancelled");
var stale = Setup("stale-publication", "helper", "> 0");
stale.W.RuleIngestionBeforePublish = () => { File.AppendAllText(Path.Combine(stale.Source, "entry.p"), "/* changed revision */\n"); stale.W.Scan(stale.Source, "own", stale.Snapshot.Profile, [".p", ".df"]); };
Reject("old-producer-cannot-publish-after-revision-change", () => stale.W.AnalyzeRuleIngestion(stale.Snapshot.Id, stale.Recipe));
var budget = Setup("bounded", "helper", "> 0");
var bounded = budget.W.AnalyzeRuleIngestion(budget.Snapshot.Id, budget.Recipe with { MaxTasksPerStage = 1 });
Check("stage-budget-keeps-explicit-partial-without-empty-success", bounded.State == "Partial" && bounded.Report is null && bounded.Reasons.Contains("PARTIAL"));
var evaluation = Setup("evaluation", "helper", "> 0");
const string ownReference = "Known synthetic reference: five positives for denominator control; not an acceptance sample.";
File.WriteAllText(Path.Combine(root, "evaluation", "own-reference.txt"), ownReference);
var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ownReference)));
var dimensions = HypothesisEvaluationProjection.Dimensions.Select(k => new EvaluationDimension(k, k == "Evidence" ? null : 5)).ToList();
var spec = new EvaluationProtocolSpec("own-synthetic", digest, "hypothesis-evaluation/1", "SyntheticDevelopment", dimensions,
    [new("failed", "known-development", digest, null), new("cancelled", "known-development", digest, null), new("no-output", "known-development", digest, null)]);
var protocol = evaluation.W.RegisterEvaluation(evaluation.Snapshot.Id, spec);
foreach (var c in new[] { ("failed", "Failed"), ("cancelled", "Cancelled"), ("no-output", "NoOutput") })
{
    var run = evaluation.W.RecordEvaluationOutcome(protocol.Id, c.Item1, c.Item2, "own-test");
    Check(c.Item1 + "-outcome-is-immutable-and-survives-restart", Wire.Encode(new Workspace(evaluation.State).EvaluationRunView(run.Id).Result) == Wire.Encode(run) && Wire.Encode(evaluation.W.RecordEvaluationOutcome(protocol.Id, c.Item1, c.Item2, "own-test")) == Wire.Encode(run));
    Reject(c.Item1 + "-cannot-be-overwritten-as-another-outcome", () => evaluation.W.RecordEvaluationOutcome(protocol.Id, c.Item1, c.Item2 == "Failed" ? "NoOutput" : "Failed", "own-test"));
}
Check("failed-cancelled-no-output-do-not-remove-reference-positives", evaluation.W.CompareEvaluation(protocol.Id).Protocol.Spec.Dimensions.Where(d => d.Kind != "Evidence").All(d => d.ReferenceCount == 5));
var metric = HypothesisEvaluationProjection.MeasureDimension(new("Rule", 5), ["CorrectSupported", "Incorrect", "InsufficientEvidence", "Abstained", "NotAdjudicable"], 1);
Check("precision-separates-missing-evidence-from-recall-coverage", metric.Precision is { Numerator: 1, Denominator: 3 } && metric.Recall is { Numerator: 1, Denominator: 5 } && metric.Unknown == 1 && metric.NotAdjudicable == 1);
Check("missing-approved-thresholds-cannot-be-targets-met", metric.CriterionState == "NotConfigured");
var noDenominator = HypothesisEvaluationProjection.MeasureDimension(new("Rule", null), ["Abstained"], 0);
Check("unknown-denominator-is-null-never-zero-coverage", noDenominator.Recall.Denominator is null && noDenominator.Recall.Value is null && noDenominator.Precision.Value is null);
var evidenceMetric = HypothesisEvaluationProjection.MeasureDimension(new("Evidence", null), ["CorrectSupported", "InsufficientEvidence"], 0);
Check("evidence-support-is-not-a-rule-recall", evidenceMetric.Precision is { Numerator: 1, Denominator: 2 } && evidenceMetric.Recall.Value is null);
// Exercise the existing CLI preflight, not a replacement admission implementation.
// HeldOut here is a simulated campaign role; no reserved sample is opened or measured.
var comparison = Setup("admission-comparison", "different-helper", "> 20");
var comparisonSnapshot = evaluation.W.Scan(comparison.Source, "comparison", comparison.Snapshot.Profile, [".p", ".df"]).Snapshot;
var comparisonReference = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("Own synthetic second reference, known to test author")));
var comparisonProtocol = evaluation.W.RegisterEvaluation(comparisonSnapshot.Id, spec with { SampleKey = "comparison", ReferenceSha256 = comparisonReference });
var campaign = evaluation.W.RegisterCampaign(new("own-admission", [new("development", protocol.Id, "Development", []), new("comparison", comparisonProtocol.Id, "HeldOut", ["development"])], [new("Rule", true, true, false)]));
var blankAdmission = Wire.Decode<Rag.Cli.F2AdmissionSpec>(File.ReadAllText("docs/f2-admision/admision.template.json"));
Check("admission-template-does-not-declare-people-profile-or-approval", !blankAdmission.RealOpenEdgeDeclared && !blankAdmission.IndependentCustodianDeclared && blankAdmission.CampaignId == "" && blankAdmission.ReferenceSha256 == "" && blankAdmission.Version == "f2-admission/2");
var admission = blankAdmission with { CampaignId = campaign.Id, HeldOutSampleKey = "comparison", ReferenceSha256 = comparisonReference, OpenEdgeVersion = comparisonSnapshot.Profile.LanguageVersion! };
var admissionFile = Path.Combine(root, "evaluation", "admission.json"); File.WriteAllText(admissionFile, Wire.Encode(admission));
var stateFile = Path.Combine(evaluation.State, "workspace.json");
var stateHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(stateFile)));
using var cliOutput = new StringWriter(); using var cliError = new StringWriter();
var exit = Rag.Cli.Program.Run(["evaluation", "f2", "preflight", "--state", evaluation.State, "--spec", admissionFile], cliOutput, cliError, default,
    _ => throw new Exception("Preflight must not request embeddings"),
    _ => throw new Exception("Preflight must not request generation"));
Check("existing-cli-preflight-runs-without-reading-reference-or-model", exit == 0);
var admissionReport = Wire.Decode<Rag.Cli.F2AdmissionReport>(cliOutput.ToString());
File.WriteAllText(Path.Combine(root, "evaluation", "admission-report.json"), Wire.Encode(admissionReport));
Check("dry-preflight-preserves-incomplete-protocol-and-unverified-custody", admissionReport.Disposition == "PrerequisitesIncomplete" && new[] { "criteria-prior-to-measurement", "held-out-visibility", "independent-custodian-declaration", "openedge-real-profile-declaration", "held-out-file-overlap" }.All(k => admissionReport.Checks.Single(c => c.Item == k).Status == "MissingOrUnverified"));
Check("preflight-is-readonly-and-never-authorizes-or-accepts", admissionReport is { ReadOnly: true, ReservedReferenceRead: false, AuthorizesExecution: false, AcceptsF2: false } && stateHash == Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(stateFile))));
var blankProtocol = Wire.Decode<EvaluationProtocolSpec>(File.ReadAllText("docs/f2-admision/protocolo.template.json"));
Check("protocol-template-keeps-all-seven-dimensions-and-unknown-values", blankProtocol.Dimensions.Select(d => d.Kind).ToHashSet().SetEquals(HypothesisEvaluationProjection.Dimensions) && blankProtocol.Dimensions.All(d => d.ReferenceCount is null && d.MinimumPrecision is null && d.MinimumRecall is null && d.MinimumAdjudicated is null) && blankProtocol.Variants.Count == 0);
Reject("blank-protocol-template-cannot-be-admitted", () => evaluation.W.RegisterEvaluation(comparisonSnapshot.Id, blankProtocol));
File.WriteAllText(Path.Combine(root, "scope.json"), Wire.Encode(new { classification = "SyntheticDevelopment", acceptsF2 = false, oracle = "Own explicit source assertions, not representative business reference", checks = checks.Count }));
