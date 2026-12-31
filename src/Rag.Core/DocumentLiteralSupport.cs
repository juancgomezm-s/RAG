using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>
/// What the words of a claim and its quote show without asking a model. It never proves that a claim is true: it finds the
/// text to judge, or recognizes a claim that says nothing about what was asked.
/// </summary>
internal static class DocumentLiteralSupport
{
    private const string Not = @"\b(?:no|not|isn't|aren't|doesn't|don't)\b(?:[^\S\r\n]+[^\s.;:]+){0,8}?[^\S\r\n]+";
    private static readonly Regex Unmentioned = new(Not + @"(?:menci\w*|especific\w*|mention\w*|specif\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Missing = new(Not + @"(?:encuentr\w*|encontr\w*|aparec\w*|indic\w*|proporcion\w*|detall\w*|inclu\w*|found|appears?|provided?|stated?|given|includes?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Source = new(@"\b(?:pasajes?|documentos?|documentación|fragmentos?|evidencia|passages?|documents?|documentation|context)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Condition = new(@"\b(?:si|cuando|if|when|unless)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Negation = new(@"\b(?:no|not|nunca|jamás|sin|ni|never|without|cannot|\w+n't)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PassageId = new(@"\s*\(?(?:\b(?:mencionad|indicad|descrit|citad)[oa]s?\s+)?\b(?:en|según|de)\s+(?:el|los)\s+pasajes?\s+C\d+(?:\.\d+)?\)?|\s*\(C\d+(?:\.\d+)?\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    internal static string Fingerprint { get; } = Wire.Id("document-literal-support/1", Unmentioned.ToString(), Missing.ToString(), Source.ToString(),
        Condition.ToString(), Negation.ToString(), PassageId.ToString(), "bare-passage-id/1", "sentences/1", "repeats/1");

    /// <summary>
    /// «The document does not mention side effects» is not an answer about side effects, and reads as if there were none. A
    /// passage that says something like it itself can be quoted.
    /// </summary>
    internal static bool OnlySaysItIsAbsent(string claim, string quote)
    {
        static bool Says(string text) => Unmentioned.IsMatch(text) || Missing.IsMatch(text) && Source.IsMatch(text);
        return Says(claim) && !Condition.IsMatch(claim) && !Says(quote);
    }

    internal static bool Denies(string claim) => Negation.IsMatch(claim);

    /// <summary>
    /// The shortest part of the quote, up to the limit, with most of the words of the claim: at least this share of them and
    /// every figure. Null when there is none, or when the claim has too few words to tell.
    /// </summary>
    internal static string? Window(string claim, string quote, double share, int minimumWords, int limit)
    {
        var asked = DocumentQuerySupport.ContentTerms(DocumentLexicalSearch.Terms(claim)).Select(Key).ToHashSet(StringComparer.Ordinal);
        if (asked.Count < minimumWords) return null;
        var found = Words(quote).Where(word => asked.Contains(word.Key)).ToList();
        var figures = asked.Where(word => word.Any(char.IsDigit)).ToList();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        (int Count, int Length, int Start) best = (0, 0, 0);
        for (int first = 0, last = 0; last < found.Count; last++)
        {
            seen[found[last].Key] = seen.GetValueOrDefault(found[last].Key) + 1;
            while (found[last].End - found[first].Start > limit || first < last && seen[found[first].Key] > 1)
                if (--seen[found[first].Key] == 0) seen.Remove(found[first++].Key); else first++;
            var length = found[last].End - found[first].Start;
            if (figures.All(seen.ContainsKey) && (seen.Count > best.Count || seen.Count == best.Count && length < best.Length))
                best = (seen.Count, length, found[first].Start);
        }
        return best.Count == 0 || best.Count < asked.Count * share ? null : quote.Substring(best.Start, best.Length);
    }

    /// <summary>
    /// The sentences or list items of the quote that say the claim, whole: a condition in them is not left out. Null when no part
    /// of the quote has most of its words, or when they are longer than the limit.
    /// </summary>
    internal static string? Sentences(string claim, string quote, int limit)
    {
        if (quote.Length <= limit || Window(claim, quote, share: 0.6, minimumWords: 4, limit) is not { } window) return null;
        int start = 0, end = quote.Length, at = quote.IndexOf(window, StringComparison.Ordinal);
        foreach (Match edge in Edge.Matches(quote))
        {
            if (edge.Index <= at) start = edge.Index;
            else if (edge.Index >= at + window.Length) { end = edge.Index; break; }
        }
        var sentences = quote[start..end].Trim();
        return sentences.Length <= limit ? sentences : null;
    }

    /// <summary>
    /// The claims that say something the others do not. One repeats another when all its content words are in it, in the same
    /// order, and both affirm or both deny: «X is a powder» next to «X is a powder with zinc». The first one always stays.
    /// </summary>
    internal static List<T> WithoutRepeats<T>(IReadOnlyList<T> claims, Func<T, string> text)
    {
        var words = claims.Select(claim =>
        {
            var content = DocumentQuerySupport.ContentTerms(DocumentLexicalSearch.Terms(text(claim))).Select(Key).ToHashSet(StringComparer.Ordinal);
            return Regex.Matches(text(claim), @"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking).Select(match => Key(match.Value)).Where(content.Contains).ToList();
        }).ToList();
        bool Repeats(int one, int other) => words[one].Count > 1 && Denies(text(claims[one])) == Denies(text(claims[other]))
            && (words[one].Count < words[other].Count || words[one].Count == words[other].Count && other < one)
            && words[other].Aggregate(0, (at, word) => at < words[one].Count && words[one][at] == word ? at + 1 : at) == words[one].Count;
        return claims.Where((_, i) => i == 0 || !Enumerable.Range(0, claims.Count).Any(other => other != i && Repeats(i, other))).ToList();
    }

    /// <summary>Where a sentence or a list item starts. The bullets of a PDF are often a rare letter on its own.</summary>
    private static readonly Regex Edge = new(@"(?<=[.!?…]\s+)(?=[\p{Lu}¿¡«""])|(?<=\s)(?=[•·▪●○*–—\u0250-\uFFFD]\s)", RegexOptions.CultureInvariant);

    private static IEnumerable<(string Key, int Start, int End)> Words(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsLetterOrDigit(text[i])) continue;
            var start = i;
            while (i < text.Length && char.IsLetterOrDigit(text[i])) i++;
            yield return (Key(text[start..i]), start, i);
        }
    }

    private static readonly Regex Code = new(@"`(?<name>[\p{L}_][\p{L}\p{Nd}_.-]{2,63})`", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Word = new(@"\p{L}{6,}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// Adds the name that the quote writes in code when the claim has a translation of it: «Contribuyente (`Contributor`)».
    /// Only a word that starts like the name is its translation; the others stay as they are.
    /// </summary>
    internal static string WithExactNames(string claim, string quote)
    {
        foreach (var name in Code.Matches(quote).Select(match => match.Groups["name"].Value).Distinct(StringComparer.Ordinal))
        {
            if (claim.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
            var translated = Word.Matches(claim).FirstOrDefault(word => SharedStart(Key(word.Value), Key(name)) is var same && same >= 6 && same * 5 >= name.Length * 3);
            if (translated is not null) claim = claim.Insert(translated.Index + translated.Length, " (`" + name + "`)");
        }
        return claim;
    }

    /// <summary>
    /// «The product in passage C2.2», or «the product C2.2», says nothing to the reader: the citations are shown on their own.
    /// A code that the page itself writes stays.
    /// </summary>
    internal static string WithoutPassageIds(string claim, string quote = "") =>
        BareId.Replace(PassageId.Replace(claim, ""), id => quote.Contains(id.Groups["id"].Value, StringComparison.OrdinalIgnoreCase) ? id.Value : "").Trim(' ', ',') is { Length: > 0 } text
            ? char.ToUpper(text[0], CultureInfo.InvariantCulture) + text[1..] : claim;

    private static readonly Regex BareId = new(@"(?:(?i:\s*\b(?:según|en|de))\b)?\s+(?<id>C\d+\.\d+)\b", RegexOptions.CultureInvariant);

    private static int SharedStart(string a, string b)
    {
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        return i;
    }

    /// <summary>The word without accents, capitals or the plural ending.</summary>
    internal static string Key(string word)
    {
        var plain = new StringBuilder(word.Length);
        foreach (var c in word.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        if (plain.Length > 4 && plain[^1] == 's' && char.IsLetter(plain[^2])) plain.Length--;
        return plain.ToString();
    }
}
