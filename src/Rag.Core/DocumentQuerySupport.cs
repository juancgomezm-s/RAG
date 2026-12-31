using System.Text;
using System.Text.RegularExpressions;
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
    /// <summary>Words before what the person asks about: «algo para la diabetes», «something about pricing».</summary>
    private static readonly HashSet<string> BeforeSubject = new(StringComparer.OrdinalIgnoreCase)
    {
        "para", "contra", "con", "sin", "sobre", "de", "del", "al", "el", "la", "los", "las", "un", "una",
        "for", "about", "against", "with", "of", "the", "an"
    };
    /// <summary>Words found in any catalogue that do not say what is being asked about.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "producto", "productos", "artículo", "artículos", "articulo", "articulos", "cosa", "cosas", "opción", "opcion", "opciones", "tiene", "tienen", "tienes", "venden",
        "ayuda", "ayudan", "ayudar", "ayude", "recomiendas", "recomienda", "recomiendan", "recomendado", "mejor", "mejores", "bueno", "buena", "buenos", "buenas",
        "product", "products", "item", "items", "have", "has", "sell", "help", "helps", "recommend", "best", "good", "better"
    };
    private static readonly HashSet<string> Spanish = new(StringComparer.OrdinalIgnoreCase) { "de", "la", "el", "que", "qué", "en", "los", "las", "para", "con", "por", "una", "un", "del", "se", "es", "algo" };
    private static readonly HashSet<string> English = new(StringComparer.OrdinalIgnoreCase) { "the", "of", "and", "to", "is", "in", "for", "that", "with", "you", "are", "an", "what", "how", "do", "does" };

    /// <summary>
    /// What the question is about when no passage says it with that word, or null. The closest passages by meaning are then
    /// about something else at times, and a small model writes with them anyway. Null too when another word of the question
    /// already ties the passages to it, and when the documents are in another language.
    /// </summary>
    internal static string? AbsentSubject(string question, IReadOnlyList<DocumentTermWeight>? weights, int searched, IEnumerable<string> passages, List<string>? names = null)
    {
        if (weights is null) return null;
        var texts = passages.ToList();
        var known = weights.ToDictionary(w => w.Term, w => w.Related ? 0 : w.Passages, StringComparer.OrdinalIgnoreCase);
        if (known.Any(w => w.Value > 0 && w.Value * 4L <= Math.Max(searched, 4) && !Generic.Contains(w.Key) && names?.Contains(w.Key) != true)) return null;
        if (!SameLanguage(question, texts)) return null;
        var present = Words(texts);
        var subject = new List<string>(); var before = ""; var between = new List<string>();
        foreach (var part in question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part.Trim('¿', '?', '¡', '!', '.', ',', ':', ';', '«', '»', '"', '(', ')');
            var absent = known.TryGetValue(word, out var count) && count == 0 && !Generic.Contains(word) && !present.Contains(DocumentLiteralSupport.Key(word));
            if (absent && (BeforeSubject.Contains(before) || subject.Count > 0 && subject[^1] == before))
            {
                // «dolor de muelas», not «dolor muelas».
                if (subject.Count > 0) subject.AddRange(between);
                subject.Add(word); between.Clear();
            }
            else if (BeforeSubject.Contains(word)) between.Add(word);
            else between.Clear();
            before = word;
        }
        return subject.Count == 0 ? null : string.Join(' ', subject);
    }
    /// <summary>False also when it is not clear in which language the question is.</summary>
    private static bool SameLanguage(string question, List<string> texts)
    {
        static int Language(string text)
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('¿', '?', '¡', '!', '.', ',', ':', ';', '(', ')')).ToList();
            return words.Count(Spanish.Contains).CompareTo(words.Count(English.Contains));
        }
        var asked = Language(question);
        return asked != 0 && texts.Count > 0 && Language(string.Join(' ', texts)) == asked;
    }
    private static HashSet<string> Words(IEnumerable<string> texts) =>
        texts.SelectMany(DocumentLexicalSearch.Terms).Select(DocumentLiteralSupport.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>«¿X cura…?», «¿X sirve para…?», «¿X ayuda a bajar…?». After an article it is a noun: «la baja de X».</summary>
    private static readonly Regex Effect = new(
        @"(?<!\b(?:el|la|las|una|de|por|sin)\s)\b(?:(?:(?:sirven?|funcionan?|(?:es|son)\s+buen[oa]s?)\s+(?:para|contra)|ayudan?\s+(?:al?|con|contra|en|para))"
        + @"(?:\s+(?:curar|aliviar|quitar|combatir|prevenir|tratar|eliminar|reducir|bajar|mejorar|controlar)(?=\s))?"
        + @"|cura[nr]?|alivia[nr]?|quita[nr]?|combat(?:en?|ir)|previenen?|prevenir|trata[nr]?|elimina[nr]?|reduc(?:en?|ir)|baja[nr]?)\s+(?<rest>[^¿?¡!.;:()]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    /// <summary>Where the first thing asked about ends.</summary>
    private static readonly HashSet<string> Next = new(StringComparer.OrdinalIgnoreCase) { "y", "e", "o", "u", "ni", "si", "que", "como", "cuando", "cuándo", "mientras", "porque", "pero", "sin", "también", "tambien" };
    private const int MaximumSubjectWords = 6;
    internal static string EffectFingerprint { get; } = Effect.ToString();

    /// <summary>What a question asks whether something named in it does or is good for; null for any other question.</summary>
    internal static string? EffectSubject(string question, List<string> names)
    {
        if (names.Count == 0 || Effect.Match(question) is not { Success: true } asked) return null;
        var words = new List<string>();
        foreach (var part in asked.Groups["rest"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part.Trim(',', '«', '»', '"');
            if (word.Length == 0 || words.Count > 0 && Next.Contains(word)) break;
            words.Add(word);
            if (part[^1] == ',') break;
        }
        while (words.Count > 0 && FunctionWords.Contains(words[0])) words.RemoveAt(0);
        while (words.Count > 0 && FunctionWords.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        var subject = string.Join(' ', words);
        return words.Count is 0 or > MaximumSubjectWords
            || new InformativeQuery(names).Matched(DocumentLexicalSearch.Terms(subject).ToHashSet(StringComparer.OrdinalIgnoreCase)).Count > 0 ? null : subject;
    }

    /// <summary>
    /// The same, only when none of its words is in the passages of what the question names. A card that does not mention it still
    /// is the closest passage, and a small model answers with whatever the card says.
    /// </summary>
    internal static string? AbsentEffect(string question, List<string> names, IEnumerable<string> passages)
    {
        if (EffectSubject(question, names) is not { } subject) return null;
        var texts = passages.ToList();
        if (!SameLanguage(question, texts)) return null;
        var words = ContentTerms(DocumentLexicalSearch.Terms(subject)).Where(word => word.Length > 2 && !Generic.Contains(word)).ToList();
        var present = Words(texts);
        return words.Count == 0 || words.Any(word => present.Contains(DocumentLiteralSupport.Key(word))) ? null : subject;
    }

    /// <summary>The names as the person wrote them: «Solvara», «Zir Plus y Perlana».</summary>
    internal static string NamesAsAsked(string question, List<string> names)
    {
        var query = new InformativeQuery(names); var found = new List<string>(); var follows = false;
        foreach (var part in question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part.Trim('¿', '?', '¡', '!', '.', ',', ':', ';', '«', '»', '"', '(', ')');
            var named = query.Matched(DocumentLexicalSearch.Terms(word).ToHashSet(StringComparer.OrdinalIgnoreCase)).Count > 0;
            if (named && follows) found[^1] += " " + word;
            else if (named && !found.Contains(word, StringComparer.OrdinalIgnoreCase)) found.Add(word);
            follows = named && part[^1] is not (',' or ';' or '.');
        }
        return found.Count < 2 ? string.Concat(found) : string.Join(", ", found.SkipLast(1)) + " y " + found[^1];
    }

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
