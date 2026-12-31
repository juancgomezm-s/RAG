using System.Text.RegularExpressions;

namespace Rag.Web;

/// <summary>
/// A page often has several prices in a row and does not say what each one is for. The model picks one or assigns them by
/// guess, so the application says it, with the prices of the cited passage. It does not correct the answer.
/// </summary>
internal static class AnswerAmounts
{
    // Two digits or cents: «$1» in a script is not a price.
    private static readonly Regex Amount = new(@"(?<sign>[$€])\s?(?:(?<whole>\d{1,3}(?:[.,]\d{3})+|\d+)(?:[ .,](?<cents>\d{2}))(?!\d)|(?<whole>\d{1,3}(?:[.,]\d{3})+|\d{2,})(?!\d))",
        RegexOptions.CultureInvariant);

    internal static List<string> In(string text) => Amount.Matches(text).Select(match => match.Groups["sign"].Value
        + match.Groups["whole"].Value + "." + (match.Groups["cents"].Success ? match.Groups["cents"].Value : "00")).Distinct(StringComparer.Ordinal).ToList();

    internal static SearchResult Note(SearchResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Answer) || result.Claims is not { Count: > 0 } claims) return result;
        if (result.UnpricedUnit is { Length: > 0 } unit)
            result = result with { Answer = result.Answer + $"\n\nNota: el documento citado no dice el precio por «{unit}». El que se muestra es el que da la ficha del producto." };
        var amounts = claims.Where(claim => In(claim.Text).Count > 0).Select(claim => claim.EvidenceId).Distinct(StringComparer.Ordinal)
            .Select(id => result.Citations.FirstOrDefault(citation => citation.Id == id)).OfType<CitationView>()
            .Select(citation => In(citation.Text)).Where(found => found.Count > 1).SelectMany(found => found).Distinct(StringComparer.Ordinal).ToList();
        if (amounts.Count == 0) return result;
        return result with { Answer = result.Answer + "\n\nNota: el pasaje citado trae varios precios (" + string.Join(", ", amounts.Take(6)) + (amounts.Count > 6 ? "…" : "")
            + ") y puede no indicar a qué corresponde cada uno. Compruébalo en la cita." };
    }
}
