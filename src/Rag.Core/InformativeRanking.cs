using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>How much a query word tells passages apart. Passages counts the searched passages that contain it.</summary>
public sealed record DocumentTermWeight(string Term, int Passages, double Weight)
{
    /// <summary>No passage has the word; the ones counted say it with another. See <see cref="DocumentWordForms"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Related { get; init; }
}

/// <summary>
/// Orders passages by how informative the matched words are, not by how many they are. A word that few of the searched
/// passages contain weighs more than one found everywhere, and articles or prepositions weigh nothing. Without it, a page
/// that shares two common words with the question goes before the only page that names what the person asked about.
/// </summary>
public static partial class InformativeRanking
{
    public const string Version = "informative-terms/1";
    /// <summary>Weights are whole numbers so that adding them in any order gives the same ranking.</summary>
    internal const int Scale = 16;
    /// <summary>A name in more than this part of the passages does not tell them apart.</summary>
    private const int NameShare = 4;
    private const int MaximumSpellings = 32;
    /// <summary>A word in more than this part of the document does not show that two passages are about the same.</summary>
    private const int ContinuationShare = 20;
    private const int ContinuationWords = 2;
    /// <summary>Words that can follow the first one in a name with a mark at its end.</summary>
    private const int MaximumNameWords = 3;
    /// <summary>A passage with this part of the weight of the question talks about what was asked.</summary>
    private const double CoveringShare = 0.75;
    /// <summary>Words of the question that say what the person wants to do, not what the answer talks about.</summary>
    private static readonly HashSet<string> Asking = new(StringComparer.OrdinalIgnoreCase)
    {
        "algo", "algún", "algun", "alguno", "alguna", "algunos", "algunas", "hay", "quiero", "quisiera", "necesito", "busco", "dame", "dime",
        "puedo", "sirve", "sirven", "cuesta", "cuestan", "i", "do", "does", "can", "there", "want", "need", "tell"
    };

    internal static int Weight(int containing, int searched) =>
        Math.Max(1, (int)Math.Round(Scale * Math.Log(1 + (searched - containing + 0.5) / (containing + 0.5))));

    /// <summary>The words that rank. A question made only of articles, prepositions and the like keeps them all.</summary>
    internal static List<string> Terms(List<string> terms)
    {
        var content = DocumentQuerySupport.ContentTerms(terms);
        content.ExceptWith(Asking);
        return content.Count == 0 ? terms : terms.Where(t => content.Contains(t.Normalize(NormalizationForm.FormC))).ToList();
    }

    /// <summary>
    /// The passages that contain almost all of what was asked go first. Joining both searches by position alone lets a
    /// passage that shares one common word, but is in both lists, go before the only one that has every word. A word that no
    /// passage contains weighs the most, so a question with other words than the documents keeps the order by meaning.
    /// </summary>
    internal static HashSet<string> Covering(List<DocumentTermWeight>? weights, List<DocumentHybridSignalHit> lexical)
    {
        var asked = weights?.Sum(w => w.Weight) ?? 0;
        return asked == 0 ? [] : lexical.Where(h => h.Score >= asked * CoveringShare).Select(h => h.SegmentId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The spellings that count as this word. People ask without accents, and headings in capitals often lack them, so a word
    /// written without accents also finds its accented forms, and an accented one also finds the plain form.
    /// </summary>
    internal static List<string> Spellings(string term)
    {
        var spellings = new List<string> { term };
        if (term.Length < 3 || !term.All(char.IsLetter)) return spellings;
        void Add(string value)
        {
            if (spellings.Count < MaximumSpellings && !spellings.Contains(value, StringComparer.OrdinalIgnoreCase)) spellings.Add(value);
        }
        var plain = WithoutAccents(term.Normalize(NormalizationForm.FormC));
        Add(plain);
        if (!plain.Equals(term, StringComparison.OrdinalIgnoreCase)) return spellings;
        List<string> Accented(string word) => Enumerable.Range(0, word.Length).Select(i => (i, At: "aeiou".IndexOf(char.ToLowerInvariant(word[i]))))
            .Where(x => x.At >= 0).Select(x => word[..x.i] + "áéíóú"[x.At] + word[(x.i + 1)..]).ToList();
        var bases = new List<string> { plain };
        for (var i = 1; i < plain.Length - 1; i++)
            if (char.ToLowerInvariant(plain[i]) == 'n' && "aeiou".Contains(char.ToLowerInvariant(plain[i + 1]))) bases.Add(plain[..i] + 'ñ' + plain[(i + 1)..]);
        foreach (var word in bases) Add(word);
        foreach (var word in bases) foreach (var accented in Accented(word)) Add(accented);
        return spellings;
    }

    /// <summary>Without acute accents or diaeresis; ñ stays, because it is another letter.</summary>
    internal static string WithoutAccents(string word)
    {
        var result = new StringBuilder(word.Length);
        foreach (var c in word)
        {
            var parts = c is 'ñ' or 'Ñ' ? c.ToString() : c.ToString().Normalize(NormalizationForm.FormD);
            foreach (var part in parts)
                if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark) result.Append(part);
        }
        return result.ToString();
    }

    /// <summary>
    /// True when the passage writes the word as a name: with ® or ™, alone or as part of a longer name, or as a code that mixes letters and digits. A capital
    /// letter is not enough, because headings are often written in capitals.
    /// </summary>
    internal static bool WrittenAsName(string text, List<string> spellings)
    {
        if (spellings[0].Any(char.IsLetter) && spellings[0].Any(char.IsDigit)) return true;
        foreach (var word in spellings)
            for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
            {
                var end = i + word.Length;
                if (i > 0 && char.IsLetterOrDigit(text[i - 1]) || end < text.Length && char.IsLetterOrDigit(text[end])) continue;
                if (EndsAsName(text, i, end) || AfterMark(text, i, end)) return true;
            }
        return false;
    }

    /// <summary>
    /// A mark right after the word, or after the rest of a name of several words: in «ZIR 10®» both words are the name. The
    /// other words are written like the first one, so a common word before a name in capitals is not part of it.
    /// </summary>
    private static bool EndsAsName(string text, int start, int end)
    {
        if (end < text.Length && text[end] is '®' or '™') return true;
        if (!char.IsUpper(text[start])) return false;
        var capitals = !text.AsSpan(start, end - start).ContainsAnyInRange('a', 'z');
        for (var words = 0; words < MaximumNameWords && end + 1 < text.Length && text[end] == ' '; words++)
        {
            var first = ++end;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '´' or '\'' or '’' or '-')) end++;
            if (end == first || !char.IsUpper(text[first]) && !char.IsDigit(text[first])
                || char.IsUpper(text[first]) && end - first > 1 && capitals == text.AsSpan(first, end - first).ContainsAnyInRange('a', 'z')) return false;
            if (end < text.Length && text[end] is '®' or '™') return true;
        }
        return false;
    }

    /// <summary>
    /// In «SOLVARA® PERLANA Suplemento» the mark is of the brand and the name of the product comes after it. Only a short run of
    /// words in capitals: a long one is a heading.
    /// </summary>
    private static bool AfterMark(string text, int start, int end)
    {
        if (end - start < 4 || !Capitals(text.AsSpan(start, end - start))) return false;
        var before = start;
        for (var words = 0; words < MaximumNameWords; words++)
        {
            var at = before;
            while (at > 0 && char.IsWhiteSpace(text[at - 1])) at--;
            if (at == before || at == 0) return false;
            if (text[at - 1] is '®' or '™')
            {
                var after = text[end..].Split((char[]?)null, MaximumNameWords + 1 - words, StringSplitOptions.RemoveEmptyEntries);
                return after.Length < MaximumNameWords - words || after.Take(MaximumNameWords - words).Any(word => !Capitals(word));
            }
            before = at;
            while (before > 0 && !char.IsWhiteSpace(text[before - 1])) before--;
            if (!Capitals(text.AsSpan(before, at - before))) return false;
        }
        return false;
    }

    private static bool Capitals(ReadOnlySpan<char> word)
    {
        foreach (var c in word) if (!char.IsUpper(c) && !char.IsDigit(c) && c != '-') return false;
        return word.Length > 0;
    }

    /// <summary>
    /// The passages a direct question can use, or null when all of them can. If the question has a name that few passages
    /// mention, only those can answer it; if not, the ones that contain almost all of what was asked, when there are any.
    /// The closest passage about something else is about something else.
    /// </summary>
    internal static HashSet<string>? Focus(List<string> names, HashSet<string> covering, List<DocumentHybridSignalHit> lexical) =>
        names.Count > 0 ? lexical.Where(h => h.MatchedTerms.Any(names.Contains)).Select(h => h.SegmentId).ToHashSet(StringComparer.Ordinal)
        : covering.Count > 0 ? covering : null;

    /// <summary>
    /// True when the passage after the one that names what was asked goes on about it without repeating the name: it has no
    /// name or price of its own and shares words that are rare in the rest of the document. A guide can give a product on one
    /// page and what it is for on the next, or two similar products one after the other.
    /// </summary>
    internal static bool Continues(DocumentResource resource, DocumentSegment named, DocumentSegment next, List<string> names)
    {
        static HashSet<string> Words(DocumentSegment segment) => DocumentQuerySupport.ContentTerms(DocumentLexicalSearch.Terms(segment.Text)
            .Where(word => word.Length >= 3 && word.Any(char.IsLetter)));
        if (next.Text.AsSpan().IndexOfAny('®', '™') >= 0) return false;
        var query = new InformativeQuery(names);
        if (query.Matched(DocumentLexicalSearch.Terms(named.Text).ToHashSet(StringComparer.OrdinalIgnoreCase)).Count == 0) return false;
        if (Price().IsMatch(named.Text) && Price().IsMatch(next.Text)) return false;
        if (Title().Matches(next.Text).Any(title => title.Value.Split(' ', '-').Any(word => word.Length > 2 && !HasWord(named.Text, word)))) return false;
        var shared = Words(next); shared.IntersectWith(Words(named));
        var most = Math.Max(2, resource.Segments.Count / ContinuationShare);
        var rare = 0;
        foreach (var word in shared)
        {
            if (resource.Segments.Where(segment => HasWord(segment.Text, word)).Take(most + 1).Count() <= most && ++rare == ContinuationWords) return true;
        }
        return false;
    }

    [GeneratedRegex(@"[$€£]\s?\d|\d\s?(?:€|(?:USD|MXN|EUR|pesos|euros|dólares)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Price();
    /// <summary>Two or more words in capitals together.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{Nd}])\p{Lu}[\p{Lu}\p{Nd}]+(?:[ -][\p{Lu}\p{Nd}]+)+(?![\p{L}\p{Nd}])", RegexOptions.CultureInvariant)]
    private static partial Regex Title();

    private static bool HasWord(string text, string word)
    {
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + word.Length == text.Length || !char.IsLetterOrDigit(text[at + word.Length]))) return true;
        return false;
    }

    /// <summary>
    /// The words the person writes as the rest of a name and that are part of no name in the library: «Solvara Max Ultra» when
    /// only Solvara exists. What the documents say about one is not about the other.
    /// </summary>
    internal static List<string> Qualifiers(string question, List<string> names, IReadOnlyCollection<(List<string> Matched, List<string> Named)> window)
    {
        if (names.Count == 0 || !question.Any(char.IsLower)) return [];
        var known = new InformativeQuery(names); var qualifiers = new List<string>(); var inName = false;
        foreach (var word in question.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var plain = word.Trim('¿', '?', '¡', '!', '.', ',', ':', ';', '«', '»', '"', '(', ')', '®', '™');
            if (plain.Length == 0 || !plain.All(char.IsLetterOrDigit)) { inName = false; continue; }
            if (known.Matched(new(StringComparer.OrdinalIgnoreCase) { plain }).Count > 0) inName = true;
            else if (inName && char.IsUpper(plain[0]) && !Asking.Contains(plain))
            {
                if (!window.Any(hit => hit.Named.Contains(plain, StringComparer.OrdinalIgnoreCase))) qualifiers.Add(plain);
            }
            else inName = false;
            if (word[^1] is ',' or ';' or ':' or '.' or '?' or '!') inName = false;
        }
        return qualifiers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The names and, next to them, the words that the person writes as a name and that only other passages have. Asked about two
    /// products when the library writes just one as a name, the page of the other is needed too.
    /// </summary>
    internal static List<string> WithOthers(string question, List<string> names, List<DocumentTermWeight> weights, IReadOnlyCollection<(List<string> Matched, List<string> Named)> window)
    {
        if (names.Count == 0 || !question.Any(char.IsLower)) return names;
        var capitals = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(word => word.Trim('¿', '?', '¡', '!', '.', ',', ':', ';', '«', '»', '"', '(', ')', '®', '™'))
            .Where(word => word.Length > 3 && char.IsUpper(word[0])).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. names, .. weights.Where(weight => weight.Passages is 1 or 2 && !weight.Related && capitals.Contains(weight.Term) && !names.Contains(weight.Term)
            && window.Count(hit => hit.Matched.Contains(weight.Term)) == weight.Passages
            && !window.Any(hit => hit.Matched.Contains(weight.Term) && hit.Matched.Any(names.Contains))).Select(weight => weight.Term)];
    }

    /// <summary>What ties a passage to the question: its names or, without them, the words that only one or two passages have.</summary>
    internal static List<string>? Subjects(DocumentHybridReport search)
    {
        var words = search.Names ?? search.TermWeights?.Where(weight => weight.Passages is 1 or 2 && !weight.Related).Select(weight => weight.Term).ToList();
        return words is { Count: > 0 } ? words : null;
    }

    /// <summary>Names in the question that few passages mention.</summary>
    internal static List<string> Names(List<DocumentTermWeight> weights, int searched,
        IReadOnlyCollection<(List<string> Matched, List<string> Named)> window) => weights.Where(weight =>
    {
        if (weight.Passages == 0 || weight.Related || weight.Passages * (long)NameShare > Math.Max(searched, NameShare)) return false;
        var containing = window.Where(hit => hit.Matched.Contains(weight.Term)).ToList();
        // Decide only with all its passages in view.
        return containing.Count == weight.Passages && containing.Count(hit => hit.Named.Contains(weight.Term)) * 2 >= containing.Count;
    }).Select(weight => weight.Term).ToList();
}

/// <summary>The words of one query, prepared once and compared with every passage.</summary>
internal sealed class InformativeQuery
{
    internal List<string> All { get; }
    internal List<string> Ranking { get; }
    private readonly Dictionary<string, List<string>> _spellings;

    internal InformativeQuery(List<string> terms)
    {
        All = terms;
        Ranking = InformativeRanking.Terms(terms);
        _spellings = Ranking.ToDictionary(t => t, InformativeRanking.Spellings, StringComparer.Ordinal);
    }

    internal List<string> Spellings(string term) => _spellings[term];
    /// <summary>From here on the word is found by its other forms: no passage has it as the person wrote it.</summary>
    internal void Widen(string term) => _spellings[term] = DocumentWordForms.For(term);
    internal bool Contains(HashSet<string> words, string term) =>
        _spellings.TryGetValue(term, out var spellings) ? spellings.Any(words.Contains) : words.Contains(term);
    /// <summary>Every query word in the passage, including the ones that do not rank.</summary>
    internal List<string> Matched(HashSet<string> words) => All.Where(t => Contains(words, t)).ToList();
    internal List<string> Named(string text, List<string> matched) =>
        matched.Where(t => _spellings.TryGetValue(t, out var spellings) && InformativeRanking.WrittenAsName(text, spellings)).ToList();
}
