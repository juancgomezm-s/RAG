using System.Globalization;
using System.Text;

namespace Rag.Core;

/// <summary>How much a query word tells passages apart. Passages counts the searched passages that contain it.</summary>
public sealed record DocumentTermWeight(string Term, int Passages, double Weight);

/// <summary>
/// Orders passages by how informative the matched words are, not by how many they are. A word that few of the searched
/// passages contain weighs more than one found everywhere, and articles or prepositions weigh nothing. Without it, a page
/// that shares two common words with the question goes before the only page that names what the person asked about.
/// </summary>
public static class InformativeRanking
{
    public const string Version = "informative-terms/1";
    /// <summary>Weights are whole numbers so that adding them in any order gives the same ranking.</summary>
    internal const int Scale = 16;
    /// <summary>A name in more than this part of the passages does not tell them apart.</summary>
    private const int NameShare = 4;
    private const int MaximumSpellings = 32;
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
    private static string WithoutAccents(string word)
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
    /// True when the passage writes the word as a name: with ® or ™, or as a code that mixes letters and digits. A capital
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
                if (end < text.Length && text[end] is '®' or '™') return true;
            }
        return false;
    }

    /// <summary>
    /// The passages a direct question can use, or null when all of them can. If the question has a name that few passages
    /// mention, only those can answer it; if not, the ones that contain almost all of what was asked, when there are any.
    /// The closest passage about something else is about something else.
    /// </summary>
    internal static HashSet<string>? Focus(List<string> names, HashSet<string> covering, List<DocumentHybridSignalHit> lexical) =>
        names.Count > 0 ? lexical.Where(h => h.MatchedTerms.Any(names.Contains)).Select(h => h.SegmentId).ToHashSet(StringComparer.Ordinal)
        : covering.Count > 0 ? covering : null;

    /// <summary>Names in the question that few passages mention.</summary>
    internal static List<string> Names(List<DocumentTermWeight> weights, int searched,
        IReadOnlyCollection<(List<string> Matched, List<string> Named)> window) => weights.Where(weight =>
    {
        if (weight.Passages == 0 || weight.Passages * (long)NameShare > Math.Max(searched, NameShare)) return false;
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
    internal bool Contains(HashSet<string> words, string term) =>
        _spellings.TryGetValue(term, out var spellings) ? spellings.Any(words.Contains) : words.Contains(term);
    /// <summary>Every query word in the passage, including the ones that do not rank.</summary>
    internal List<string> Matched(HashSet<string> words) => All.Where(t => Contains(words, t)).ToList();
    internal List<string> Named(string text, List<string> matched) =>
        matched.Where(t => _spellings.TryGetValue(t, out var spellings) && InformativeRanking.WrittenAsName(text, spellings)).ToList();
}
