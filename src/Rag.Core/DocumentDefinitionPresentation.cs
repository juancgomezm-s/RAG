using System.Text.RegularExpressions;

namespace Rag.Core;

// Surface realization only: claims, quotes and evidence remain separate and unchanged.
// Unsupported grammar is deliberately left in its original structure.
internal static class DocumentDefinitionPresentation
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Question = new(@"^\s*¿?\s*qu[eé]\s+es\s+(?:(?:el|la)\s+)?(?<entity>[\p{L}\p{N}]+)\s*\??\s*$", Options);
    private static readonly Regex Qualified = new(@"\b(?:no|nunca|seg[uú]n|si|excepto|salvo|solo|s[oó]lo|[uú]nicamente)\b", Options);
    private const string Predicate = @"(?:(?:contiene|incluye|tiene|presenta)\s+|est[aá] formulad[oa] con\s+).+";

    internal static string Format(string question, IReadOnlyList<DocumentAnswerClaim> claims)
    {
        var original = string.Join("\n\n", claims.Select(c => c.Text));
        var match = Question.Match(question);
        if (!match.Success || claims.Count is < 2 or > 4 || claims.Select(c => c.Citation).Distinct(StringComparer.Ordinal).Count() != 1) return original;
        var entity = match.Groups["entity"].Value;
        var subject = @"(?:(?:el|la)\s+)?" + Regex.Escape(entity);
        var texts = claims.Select(c => c.Text.Trim().TrimEnd('.')).ToArray();
        // No sentence splitting, lists, quotations, conditionals, attribution or negative elision.
        if (claims.Any(c => c.Text.Trim().EndsWith("..", StringComparison.Ordinal)) || texts.Any(t => t.Length == 0 || t.IndexOfAny(['.', '!', '?', ';', ':', '\r', '\n', '"', '«', '»']) >= 0 || Qualified.IsMatch(t))
            || !Regex.IsMatch(texts[0], "^" + subject + @"\s+es\s+(?:un|una)\s+.+$", Options)) return original;
        var definition = texts[0];
        var details = texts.Skip(1).ToArray();
        // Exact positive category extension, not semantic deduplication or a discarded claim.
        // The longer independently validated sentence states the same category plus its form.
        if (details[0].StartsWith(definition + " en forma de ", StringComparison.OrdinalIgnoreCase))
        {
            definition = details[0];
            details = details.Skip(1).ToArray();
            if (details.Length == 0) return definition + ".";
        }
        var predicates = new List<string>();
        var named = new Regex("^" + subject + @"\s+(?<predicate>" + Predicate + ")$", Options);
        var possessive = new Regex(@"^Su presentaci[oó]n\s+" + Predicate + "$", Options);
        var presentation = new Regex(@"^La presentaci[oó]n de " + Regex.Escape(entity) + @"\s+(?<predicate>" + Predicate + ")$", Options);
        var sentences = details.Select(t => presentation.Match(t) is { Success: true } p
            ? "Su presentación " + p.Groups["predicate"].Value : t).ToArray();
        if (sentences.All(t => possessive.IsMatch(t)))
            return definition + ". " + string.Join(" ", sentences.Select(t => t + "."));
        foreach (var text in details)
        {
            var detail = named.Match(text);
            if (detail.Success)
            {
                var predicate = detail.Groups["predicate"].Value;
                // A second occurrence can be another participant; never remove it by substitution.
                if (Regex.IsMatch(predicate, @"\b" + Regex.Escape(entity) + @"\b", Options)) return original;
                predicates.Add(predicate);
            }
            else return original;
        }
        var coordinated = predicates.Count == 1 ? predicates[0]
            : string.Join(", ", predicates.Take(predicates.Count - 1))
                + (predicates[^1].StartsWith("incluye", StringComparison.OrdinalIgnoreCase) ? " e " : " y ") + predicates[^1];
        return definition + ". " + char.ToUpperInvariant(coordinated[0]) + coordinated[1..] + ".";
    }
}
