using System.Text.RegularExpressions;

namespace Rag.Core;

// Conservative lexical check, not a semantic entailment or multilingual guarantee.
// It deliberately fails closed when a cited English/Spanish condition has no
// visible conditional marker in the answer, including unrelated conditions.
internal static class DocumentConditionalEvidenceGuard
{
    private static readonly Regex Conditional = new(
        @"\b(?:if|unless|when|whenever|provided\s+that|only\s+if|only\s+when|si|cuando|siempre\s+que|en\s+caso\s+de|salvo\s+que|a\s+menos\s+que|solo\s+si|sólo\s+si)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Recommendation = new(@"\b(?:better|preferable|recommended|recommend|recomienda|recomendable|mejor)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Obligation = new(@"\b(?:debo|debes|debe|debemos|deben|deberá|deberán|obligatorio|obligatoria|must|required|mandatory)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool RequiresRepair(string text, string quote) =>
        Conditional.IsMatch(quote) && !Conditional.IsMatch(text)
        || Recommendation.IsMatch(quote) && Obligation.IsMatch(text) && !Obligation.IsMatch(quote);
}
