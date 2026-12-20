using System.Security.Cryptography;
using System.Text;
using Rag.Core;
using Rag.Cli;

// Local synthetic declarations exercise admission only. No donor, AVM, inference or evaluation runs.
internal static class AdmissionDryRun
{
    internal static void Run(string root, Action<string, bool> check)
    {
        static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var state = Path.Combine(root, "state");
        var w = new Workspace(state);
        var profile = new AnalysisProfile { Name = "Synthetic dry admission", LanguageVersion = "11.7", EncodingName = "utf-8", SchemaVersion = Hash("own synthetic catalogue"), ProPath = ["."], Defines = new() };
        var blank = Wire.Decode<EvaluationProtocolSpec>(File.ReadAllText("docs/f2-admision/protocolo.template.json"));
        var protocols = new List<EvaluationProtocol>();
        foreach (var name in new[] { "development", "candidate" })
        {
            var source = Path.Combine(root, name); Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "entry.p"), $"/* Own synthetic {name}; no execution or business rule. */\n", new UTF8Encoding(false));
            var snap = w.Scan(source, name, profile, [".p"]).Snapshot;
            var spec = blank with { SampleKey = name, ReferenceSha256 = Hash("synthetic commitment " + name), VisibilityDeclaration = name == "development" ? "SyntheticDevelopment" : "CustodianDeclaredHidden", Variants = [new("dry", "synthetic-not-approved", Hash("no generation"), null)] };
            protocols.Add(w.RegisterEvaluation(snap.Id, spec));
        }
        var campaign = w.RegisterCampaign(new("dry-public-admission", [new("development", protocols[0].Id, "Development", []), new("candidate", protocols[1].Id, "HeldOut", ["development"])], [new("Rule", true, true, true)]));
        var blankAdmission = Wire.Decode<F2AdmissionSpec>(File.ReadAllText("docs/f2-admision/admision.template.json"));
        var publicTemplate = Wire.Decode<F2AdmissionSpec>(File.ReadAllText("docs/f2-admision/admision-publica.template.json"));
        check("public-template-is-unapproved-and-has-no-reference", publicTemplate.Version == "f2-admission/3" && publicTemplate.PublicReview is { SourceExposure: "Unknown", MatchingAgreed: false, ThresholdsAgreed: false, BudgetAndStopRulesAgreed: false, NativeReference: null, AgreementRecordSha256: null, CustodyRecordSha256: null, SeparationRecordSha256: null }
            && !publicTemplate.RealOpenEdgeDeclared && !publicTemplate.IndependentCustodianDeclared);
        string StateFiles() => string.Join("\n", Directory.GetFiles(state, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(file =>
        {
            using var stream = File.OpenRead(file);
            return Path.GetRelativePath(state, file) + ":" + Convert.ToHexStringLower(SHA256.HashData(stream));
        }));
        var admission = blankAdmission with { CampaignId = campaign.Id, HeldOutSampleKey = "candidate", ReferenceSha256 = protocols[1].Spec.ReferenceSha256, OpenEdgeVersion = "11.7", Version = "f2-admission/2" };
        F2AdmissionReport Run(string name, F2AdmissionSpec spec)
        {
            var file = Path.Combine(root, name + ".json"); File.WriteAllText(file, Wire.Encode(spec));
            var before = StateFiles();
            using var output = new StringWriter(); using var error = new StringWriter();
            var code = Rag.Cli.Program.Run(["evaluation", "f2", "preflight", "--state", state, "--spec", file], output, error, default,
                _ => throw new Exception("No embeddings permitted"), _ => throw new Exception("No generation permitted"));
            check(name + "-CLI-success", code == 0);
            var report = Wire.Decode<F2AdmissionReport>(output.ToString());
            File.WriteAllText(Path.Combine(root, name + "-report.json"), Wire.Encode(report));
            check(name + "-readonly-no-approval-no-reference-read", report is { ReadOnly: true, ReservedReferenceRead: false, AuthorizesExecution: false, AcceptsF2: false } && before == StateFiles());
            check(name + "-no-metrics-in-CLI-output", !output.ToString().Contains("\"metrics\"", StringComparison.OrdinalIgnoreCase) && !output.ToString().Contains("\"measurement\"", StringComparison.OrdinalIgnoreCase));
            var current = w.ShowCampaign(campaign.Id);
            check(name + "-no-results-or-metrics-produced", current.Runs.Count == 0 && current.Measurements.Count == 0 && current.ReferenceMeasurements.Count == 0 && current.Assessments.Count == 0);
            return report;
        }
        var legacy = Run("legacy-hash-only", admission);
        check("legacy-retains-unagreed-thresholds-and-custody", legacy.Disposition == "PrerequisitesIncomplete" && new[] { "criteria-prior-to-measurement", "independent-custodian-declaration" }.All(k => legacy.Checks.Single(c => c.Item == k).Status == "MissingOrUnverified"));
        check("legacy-reference-is-only-a-hash-match-not-native-proof", legacy.Checks.Single(c => c.Item == "reserved-reference").Status == "DeclaredOrMatched"
            && !legacy.Checks.Any(c => c.Item == "native-reference-provenance"));
        var v3 = admission with { Version = "f2-admission/3" };
        var missing = Run("public-blank", v3);
        var required = new[] { "public-review-commitment", "original-criteria-source", "source-exposure-and-separation", "custody-record", "matching-agreement", "thresholds-agreement", "budget-and-stop-agreement", "criteria-match-campaign", "native-reference-provenance" };
        check("public-names-each-missing-decision", missing.Disposition == "PrerequisitesIncomplete" && required.All(k => missing.Checks.Single(c => c.Item == k).Status == "MissingOrUnverified"));
        check("native-reference-gate-present", missing.Checks.Any(c => c.Item == "native-reference-provenance" && c.Status == "MissingOrUnverified"));
        var manifest = campaign.Samples.Single(x => x.Key == "candidate");
        // All declarations below are deliberately fictitious technical controls. No AVM run or approval is claimed.
        var review = new F2AdmissionPublicReview(campaign.InputSha256, protocols[1].InputSha256,
            F2AdmissionPublicReview.OriginalCriteriaSha256, "HeldOutSeparationDeclared", Hash("synthetic separation record"),
            Hash("synthetic custody record"), Hash("synthetic decision record"), true, true, true,
            new("IndependentAvmExecutionDeclared", admission.ReferenceSha256, manifest.CorpusSha256, manifest.ProfileId, "11.7", Hash("synthetic unexecuted receipt")));
        var declared = v3 with { RealOpenEdgeDeclared = true, ProfileConfigurationSha256 = Hash("synthetic profile"), ReproducibleConfiguration = "Synthetic declaration only; not an AVM run",
            IndependentCustodianDeclared = true, CustodianDeclaration = "synthetic-separate-role", PublicReview = review };
        void Missing(string name, F2AdmissionSpec value, params string[] items)
        {
            var report = Run(name, value);
            check(name + "-specific-blockers", report.Disposition == "PrerequisitesIncomplete" && items.All(k => report.Checks.Single(c => c.Item == k).Status == "MissingOrUnverified"));
        }
        var declarationReport = Run("declarations-without-thresholds", declared);
        check("declarations-do-not-fill-or-approve-numeric-criteria", declarationReport.Disposition == "PrerequisitesIncomplete"
            && declarationReport.Checks.Single(c => c.Item == "criteria-match-campaign").Status == "MissingOrUnverified"
            && declarationReport.Checks.Single(c => c.Item == "criteria-prior-to-measurement").Status == "MissingOrUnverified"
            && protocols.All(p => p.Spec.Dimensions.All(d => d.ReferenceCount is null && d.MinimumAdjudicated is null && d.MinimumPrecision is null && d.MinimumRecall is null)));
        check("synthetic-native-declaration-matches-only-its-pinned-scope", declarationReport.Checks.Single(c => c.Item == "native-reference-provenance").Status == "DeclaredOrMatched");
        Missing("hash-without-native-reference", declared with { PublicReview = review with { NativeReference = null } }, "native-reference-provenance");
        Missing("hash-without-execution-receipt", declared with { PublicReview = review with { NativeReference = review.NativeReference! with { ReceiptSha256 = "" } } }, "native-reference-provenance");
        Missing("compile-is-not-execution", declared with { PublicReview = review with { NativeReference = review.NativeReference! with { Kind = "XrefOnly" } } }, "native-reference-provenance");
        Missing("mixed-reference", declared with { PublicReview = review with { NativeReference = review.NativeReference! with { ReferenceSha256 = Hash("different reference") } } }, "native-reference-provenance");
        Missing("mixed-corpus", declared with { PublicReview = review with { NativeReference = review.NativeReference! with { CorpusSha256 = Hash("different corpus") } } }, "native-reference-provenance");
        Missing("mixed-profile", declared with { PublicReview = review with { NativeReference = review.NativeReference! with { ProfileId = Hash("different profile") } } }, "native-reference-provenance");
        Missing("mixed-AVM-version", declared with { PublicReview = review with { NativeReference = review.NativeReference! with { OpenEdgeVersion = "12.2" } } }, "native-reference-provenance");
        Missing("known-Sports2000-development-not-reserve", declared with { PublicReview = review with { SourceExposure = "KnownDevelopment" } }, "source-exposure-and-separation");
        Missing("unreviewed-public-source-not-reserve", declared with { PublicReview = review with { SourceExposure = "CandidateUnreviewed" } }, "source-exposure-and-separation");
        Missing("unknown-exposure-not-reserve", declared with { PublicReview = review with { SourceExposure = "Unknown" } }, "source-exposure-and-separation");
        Missing("separation-act-missing", declared with { PublicReview = review with { SeparationRecordSha256 = null } }, "source-exposure-and-separation");
        Missing("custodian-not-declared", declared with { IndependentCustodianDeclared = false }, "custody-record", "independent-custodian-declaration");
        Missing("custody-record-missing", declared with { PublicReview = review with { CustodyRecordSha256 = null } }, "custody-record");
        Missing("matching-not-agreed", declared with { PublicReview = review with { MatchingAgreed = false } }, "matching-agreement");
        Missing("thresholds-not-agreed", declared with { PublicReview = review with { ThresholdsAgreed = false } }, "thresholds-agreement");
        Missing("budget-and-stops-not-agreed", declared with { PublicReview = review with { BudgetAndStopRulesAgreed = false } }, "budget-and-stop-agreement");
        Missing("decision-record-missing", declared with { PublicReview = review with { AgreementRecordSha256 = null } }, "matching-agreement", "thresholds-agreement", "budget-and-stop-agreement");
        Missing("stale-campaign-review", declared with { PublicReview = review with { CampaignInputSha256 = Hash("different campaign") } }, "public-review-commitment", "native-reference-provenance", "custody-record");
        Missing("stale-protocol-review", declared with { PublicReview = review with { ProtocolInputSha256 = Hash("different protocol") } }, "public-review-commitment", "native-reference-provenance");
        Missing("criteria-source-substitution", declared with { PublicReview = review with { CriteriaSourceSha256 = Hash("different criteria") } }, "original-criteria-source");
        // Historical contracts remain nonauthorizing; metadata cannot be silently ignored by them.
        var historical = Run("legacy-compatibility", admission with { Version = "f2-admission/1" });
        check("legacy-v1-stays-nonauthorizing", historical.Disposition == "PrerequisitesIncomplete" && !historical.Checks.Any(c => c.Item == "held-out-file-overlap"));
        var invalidFile = Path.Combine(root, "legacy-smuggling.json"); File.WriteAllText(invalidFile, Wire.Encode(declared with { Version = "f2-admission/2" }));
        using (var stdout = new StringWriter()) using (var stderr = new StringWriter())
            check("legacy-version-cannot-silently-ignore-public-review", Rag.Cli.Program.Run(["evaluation", "f2", "preflight", "--state", state, "--spec", invalidFile], stdout, stderr, default) != 0);
        var beforeUnknown = StateFiles();
        var unknownFile = Path.Combine(root, "without-registered-protocol.json"); File.WriteAllText(unknownFile, Wire.Encode(publicTemplate));
        using (var stdout = new StringWriter()) using (var stderr = new StringWriter())
            check("no-registered-protocol-does-not-fabricate-campaign-or-metrics", Rag.Cli.Program.Run(["evaluation", "f2", "preflight", "--state", state, "--spec", unknownFile], stdout, stderr, default) != 0 && StateFiles() == beforeUnknown && stdout.ToString() == "");
        // Same review commitments cannot hide that the source activation has been superseded.
        w.Scan(Path.Combine(root, "candidate"), "candidate", profile with { Name = "changed-profile" }, [".p"]);
        Missing("superseded-source-activation", declared, "campaign-current");
        File.WriteAllText(Path.Combine(root, "scope.json"), Wire.Encode(new { classification = "SyntheticDevelopment", nativeExecution = false, reservedReferenceRead = false, acceptsF2 = false, thresholds = "All null; no numerical values introduced", source = "Own comments only", versions = new[] { "f2-admission/1", "f2-admission/2", "f2-admission/3" } }));
    }
}
