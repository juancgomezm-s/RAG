using System.Text.RegularExpressions;

namespace Rag.Core;

public sealed partial class Workspace
{
    private const string AblSynthesisGroundingSystemVersion = "abl-code-synthesis/12";
    private const string AblSynthesisGroundingPromptVersion = "abl-code-synthesis-prompt/12";
    private const string AblSynthesisGroundingSchemaVersion = "abl-code-synthesis-json/8";
    private const string AblSynthesisRoleSystemVersion = "abl-code-synthesis/13";
    private const string AblSynthesisRolePromptVersion = "abl-code-synthesis-prompt/13";
    private const string AblSynthesisRoleSchemaVersion = "abl-code-synthesis-json/8";

    private static readonly Regex FinallyPattern = new(@"\bFINALLY\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExceptionHandlerPattern = new(@"\bCATCH\b|\bON\s+ERROR\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FinallyCapturePattern = new(
        @"(?<verb>\b(?:captur\p{L}*|capture|captures|captured|capturing|catch|catches|caught)\b)[^.!?;]{0,80}\bFINALLY\b|\bFINALLY\b[^.!?;]{0,80}(?<verb>\b(?:captur\p{L}*|capture|captures|captured|capturing|catch|catches|caught)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AffirmativeExecutionPattern = new(
        @"\b(?:se\s+ejecut(?:a|an|ó|aron|ará|arán|aba|aban)|ejecut(?:a|an|ó|aron|ará|arán|ado|ada|ados|adas)|(?:is|was|were|get|gets)\s+executed|execute|executes|executed|is\s+run|was\s+run|runs|ran)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NearbyNegationPattern = new(
        @"(?:\b(?:no|nunca|jam[aá]s)(?:\s+(?:se|lo|la|los|las|le|les|ha|había|fue|es|está|estaba|puede|podía|logra|debe|quedó|queda)){0,2}|\b(?:not|never)|\b(?:do|does|did|is|are|was|were|can|could|will|would|should|must)\s+not|\b(?:doesn't|don't|didn't|isn't|aren't|wasn't|weren't|can't|cannot|couldn't|won't|wouldn't|shouldn't|mustn't)|\bnot\s+(?:(?:actually|really)\s+)?(?:able|capable)\s+to|\bunable\s+to)(?:\s+(?:actually|really|yet|ever))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TransportLabelPattern = new(
        @"(?<![\p{L}\p{N}_-])(?<id>[ES][1-9][0-9]{0,4})(?![\p{L}\p{N}_-])",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Applies narrow grounding-language checks to the exact v12, v13 and v14 synthesis identities.
    /// The transport-label lint is lexical only and does not semantically verify ABL.
    /// </summary>
    internal static void ValidateAblSynthesisGrounding(AblCodeSynthesisGeneratorIdentity? identity,
        AblCodeSynthesisContext context, HypothesisSpec? spec, bool newGeneration = false)
    {
        if (!UsesAblSynthesisGroundingContract(identity) || spec is null) return;
        ArgumentNullException.ThrowIfNull(context);
        var transportBuild = UsesAblSynthesisRoleSemantics(identity)
            ? BuildAblCodeSynthesisWireInput(context with { Generator = identity }) : null;
        var citationsById = transportBuild is null ? null
            : context.Citations.ToDictionary(citation => citation.EvidenceId, StringComparer.Ordinal);

        foreach (var proposal in spec.Candidates)
        {
            var proposalEvidenceIds = proposal.Aspects.SelectMany(aspect => aspect.EvidenceIds)
                .Distinct(StringComparer.Ordinal).ToList();
            if (HasUnclosedTextDelimiter(proposal.Concept)
                || HasUnclosedTextDelimiter(proposal.Summary)
                || proposal.Aspects.Any(aspect => aspect.Proposal is not null
                    && HasUnclosedTextDelimiter(aspect.Proposal)))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_UNCLOSED_DELIMITER");

            if (HasAffirmativeExecutionClaim(proposal.Summary))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUMMARY_EXECUTION_CLAIM");

            // The prompt forbids execution claims in every prose field. Only new generations are held to the
            // concept/aspect check, so reports persisted before it still reopen with their original validation.
            if (newGeneration && (HasAffirmativeExecutionClaim(proposal.Concept)
                || proposal.Aspects.Any(aspect => aspect.Proposal is not null && HasAffirmativeExecutionClaim(aspect.Proposal))))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_PROSE_EXECUTION_CLAIM");

            if (transportBuild is not null && citationsById is not null
                && (HasAssignableTransportLabel(proposal.Concept, transportBuild, proposalEvidenceIds, citationsById)
                    || HasAssignableTransportLabel(proposal.Summary, transportBuild, proposalEvidenceIds, citationsById)
                    || proposal.Aspects.Any(aspect => aspect.Proposal is not null
                        && HasAssignableTransportLabel(aspect.Proposal, transportBuild, aspect.EvidenceIds, citationsById))))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_TRANSPORT_LABEL_IN_PROSE");

            foreach (var exceptionAspect in proposal.Aspects.Where(aspect => aspect.Kind == "Exception"
                         && aspect.Proposal is not null))
            {
                if (HasFinallyCaptureClaim(exceptionAspect.Proposal!)
                    && IsFinallyOnlyExceptionSupport(context, proposal.Key, exceptionAspect.EvidenceIds))
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_EXCEPTION_FINALLY_CAPTURE_CLAIM");
            }
        }
    }

    private static bool UsesAblSynthesisGroundingContract(AblCodeSynthesisGeneratorIdentity? identity)
        => UsesAblSynthesisGroundingV12(identity) || UsesAblSynthesisRoleSemantics(identity);

    private static bool UsesAblSynthesisGroundingV12(AblCodeSynthesisGeneratorIdentity? identity)
        => identity?.SystemVersion == AblSynthesisGroundingSystemVersion
            && identity.PromptVersion == AblSynthesisGroundingPromptVersion
            && identity.SchemaVersion == AblSynthesisGroundingSchemaVersion;

    private static bool UsesAblSynthesisRoleSemantics(AblCodeSynthesisGeneratorIdentity? identity)
        => identity?.SchemaVersion == AblSynthesisRoleSchemaVersion
            && ((identity.SystemVersion == AblSynthesisRoleSystemVersion
                    && identity.PromptVersion == AblSynthesisRolePromptVersion)
                || (identity.SystemVersion == "abl-code-synthesis/14"
                    && identity.PromptVersion == "abl-code-synthesis-prompt/14"));

    private static bool HasAssignableTransportLabel(string text, AblCodeSynthesisWireBuild wireBuild,
        IReadOnlyCollection<string> selectedEvidenceIds,
        IReadOnlyDictionary<string, AblCodeSynthesisCitation> citationsById)
    {
        var selectedCitations = selectedEvidenceIds.Distinct(StringComparer.Ordinal)
            .Select(id => citationsById.TryGetValue(id, out var citation) ? citation : null)
            .Where(citation => citation is not null).Select(citation => citation!).ToList();
        foreach (Match match in TransportLabelPattern.Matches(text))
        {
            var label = match.Groups["id"].Value;
            var assignable = wireBuild.AliasToPhysical.ContainsKey(label)
                || wireBuild.SupportChoices.ContainsKey(label);
            if (!assignable) continue;
            if (selectedCitations.Any(citation => HasExactTransportToken(citation.Text, label))) continue;
            return true;
        }
        return false;
    }

    private static bool HasExactTransportToken(string text, string label)
        => TransportLabelPattern.Matches(text).Any(match => match.Groups["id"].Value == label);

    private static bool HasUnclosedTextDelimiter(string text)
    {
        var doubleQuoteOpen = false;
        var backtickRuns = new Dictionary<int, int>();
        for (var index = 0; index < text.Length;)
        {
            if (text[index] == '"')
            {
                var precedingBackslashes = 0;
                for (var cursor = index - 1; cursor >= 0 && text[cursor] == '\\'; cursor--) precedingBackslashes++;
                if (precedingBackslashes % 2 == 0) doubleQuoteOpen = !doubleQuoteOpen;
                index++;
                continue;
            }

            if (text[index] != '`')
            {
                index++;
                continue;
            }

            var end = index + 1;
            while (end < text.Length && text[end] == '`') end++;
            var runLength = end - index;
            backtickRuns[runLength] = backtickRuns.GetValueOrDefault(runLength) + 1;
            index = end;
        }

        return doubleQuoteOpen || backtickRuns.Values.Any(count => count % 2 != 0);
    }

    private static bool HasFinallyCaptureClaim(string text)
    {
        foreach (Match match in FinallyCapturePattern.Matches(text))
        {
            var verb = match.Groups["verb"];
            if (verb.Success && !IsClearlyNegated(text, verb.Index)) return true;
        }
        return false;
    }

    private static bool HasAffirmativeExecutionClaim(string text)
    {
        foreach (Match match in AffirmativeExecutionPattern.Matches(text))
            if (!IsClearlyNegated(text, match.Index)) return true;
        return false;
    }

    private static bool IsClearlyNegated(string text, int claimIndex)
    {
        var sentenceStart = 0;
        for (var index = claimIndex - 1; index >= 0; index--)
        {
            if (text[index] is '.' or '!' or '?' or ';' or '\n' or '\r')
            {
                sentenceStart = index + 1;
                break;
            }
        }
        var prefixStart = Math.Max(sentenceStart, claimIndex - 48);
        return NearbyNegationPattern.IsMatch(text[prefixStart..claimIndex]);
    }

    private static bool IsFinallyOnlyExceptionSupport(AblCodeSynthesisContext context, string candidateKey,
        IReadOnlyCollection<string> evidenceIds)
    {
        if (evidenceIds.Count == 0) return false;
        var candidate = context.Candidates.SingleOrDefault(item => item.CandidateKey == candidateKey);
        if (candidate?.AspectSupports is null
            || !candidate.AspectSupports.Any(support => support.Kind == "Exception"
                && evidenceIds.All(support.EvidenceIds.Contains))) return false;

        var distinctIds = evidenceIds.Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var citations = context.Citations.Where(citation => distinctIds.Contains(citation.EvidenceId)).ToList();
        if (citations.Count != distinctIds.Count
            || citations.Any(citation => string.IsNullOrWhiteSpace(citation.Text))) return false;

        // Only reject an explicit capture attribution when the referenced physical excerpts
        // actually show FINALLY and none shows a catch/ON ERROR handler. Missing or mixed
        // evidence is left to the existing validation and human review, not guessed here.
        return citations.Any(citation => FinallyPattern.IsMatch(citation.Text))
            && !citations.Any(citation => ExceptionHandlerPattern.IsMatch(citation.Text));
    }
}
