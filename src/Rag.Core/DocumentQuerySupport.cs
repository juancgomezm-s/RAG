using System.Text;
namespace Rag.Core;

// A conservative retrieval preference, never proof of answerability or authority.
public static class DocumentQuerySupport
{
    private static readonly HashSet<string> FunctionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "al", "de", "del", "el", "la", "los", "las", "un", "una", "unos", "unas",
        "y", "o", "en", "por", "para", "con", "es", "son", "se", "su", "sus", "lo", "le", "les",
        "que", "qué", "cual", "cuál", "cuales", "cuáles", "quien", "quién", "como", "cómo",
        "donde", "dónde", "cuando", "cuándo", "cuanto", "cuánto", "cuantos", "cuántos",
        "me", "mi", "mis", "te", "tu", "tus", "usted", "ustedes", "este", "esta", "estos", "estas", "esto", "eso",
        "the", "an", "of", "to", "for", "and", "or", "in", "on", "at", "by", "is", "are", "be",
        "it", "its", "this", "that", "these", "those", "what", "which", "who", "how", "where", "when", "your", "you", "my"
    };
    public static HashSet<string> ContentTerms(IEnumerable<string> terms) => terms
        .Select(t => t.Normalize(NormalizationForm.FormC)).Where(t => !FunctionWords.Contains(t))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    public static string? SingleContentTerm(string query)
    {
        var terms = DocumentLexicalSearch.Terms(query);
        if (terms.Count >= 16) return null;
        var content = ContentTerms(terms);
        return content.Count == 1 ? content.Single() : null;
    }
    // Opaque uppercase identifiers are literal references, not semantic aliases invented
    // by a model. Ordinary concepts/translations keep the existing semantic route.
    internal static bool HasUnboundOpaqueIdentifier(string question, IEnumerable<string> authorizedPassages)
    {
        var tokens = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('¿', '?', '¡', '!', '.', ',', ':', ';', '(', ')', '"'))
            .Where(t => t.Length >= 5 && t.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
                && (t.Any(char.IsAsciiDigit) || !t.Any(c => "AEIOU".Contains(c, StringComparison.Ordinal)))).ToArray();
        if (tokens.Length == 0) return false;
        var passages = authorizedPassages.ToArray();
        static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c);
        static bool Contains(string text, string token)
        {
            for (var i = text.IndexOf(token, StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = text.IndexOf(token, i + 1, StringComparison.OrdinalIgnoreCase))
                if ((i == 0 || !IsIdentifierChar(text[i - 1])) && (i + token.Length == text.Length || !IsIdentifierChar(text[i + token.Length]))) return true;
            return false;
        }
        return tokens.Any(t => !passages.Any(p => Contains(p, t)));
    }
}
