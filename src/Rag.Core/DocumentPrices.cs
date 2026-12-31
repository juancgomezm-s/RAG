using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>
/// How a price is shown. A product page gives the price of the package next to amounts per serving («10 kcal per serving»), and
/// a small model joins both: «it costs $520 per serving». The reviewer model does not always see it; the page does not need a
/// model. Only words that the page does not say of a price are taken out: the figure is never changed. When the person asks
/// for the price of a capsule, «each capsule costs $520» is false too: the price is the product's, and the answer says so.
/// </summary>
internal static class DocumentPrices
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Currency = @"(?:MXN|USD|EUR|pesos|d[oó]lares|euros|dollars)\b";
    private const string Money = @"(?:[$€][^\S\r\n]?\d+(?:[.,]\d+)*(?:[^\S\r\n]\d{2}(?!\d))?(?:[^\S\r\n]?" + Currency + @")?|\b\d+(?:[.,]\d+)*[^\S\r\n]?(?:€|" + Currency + "))";
    private const string PriceWord = @"\b(?:precios?|cost[oe]s?|cuestan?|tarifas?|cuotas?|importes?|prices?|costs?|fees?|rates?)\b";
    private const string Day = @"d[ií]as?|diari[oa]s?|days?|daily";

    // How much is taken at a time, in the two languages of the documents. A box or a bottle is what is sold: they stay.
    private static readonly string[] Units =
    [
        @"porci[oó]n(?:es)?|raci[oó]n(?:es)?|dosis|tomas?|servings?|portions?|doses?",
        @"c[aá]psulas?|tabletas?|comprimidos?|pastillas?|grageas?|gomitas?|capsules?|tablets?|pills?|gummy|gummies",
        @"sobres?|sachets?|sticks?|packets?",
        Day
    ];
    private static readonly string Taken = string.Join('|', Units.SkipLast(1));
    private static readonly Regex AfterPrice = new("(?<price>" + Money + @")(?<cut>[^\S\r\n]+(?<open>\()?(?:(?:por|por[^\S\r\n]+cada|cada|per|each|al?)[^\S\r\n]+(?<unit>" + Taken + "|" + Day
        + @")|(?:el|la)[^\S\r\n]+(?<unit>" + Taken + @"))\b(?:[^\S\r\n]+de[^\S\r\n]+\d+(?:[.,]\d+)?[^\S\r\n]?\p{L}+)?(?(open)\)))(?![^\S\r\n]+(?:de|of)\b)", Options);
    private static readonly Regex BeforePrice = new(@"(?<=\b(?:precio|cost[oe]|price|cost))(?<cut>[^\S\r\n]+(?:por|per)[^\S\r\n]+(?<unit>" + Taken + @")\b)(?=.*?" + Money + ")", Options);
    private const string One = @"(?:una?|cada|la|el|1|an?|each|one|the)";
    // «The price of each capsule of Solvara is $520»: the unit is not what the price is of. The name, if any, stays.
    private static readonly Regex OfPrice = new(@"(?<=\b(?:precio|cost[oe]|price|cost)[^\S\r\n]+)(?:del|(?:de|of)[^\S\r\n]+" + One + @")[^\S\r\n]+(?<unit>" + Taken
        + @")\b[^\S\r\n]*(?<name>(?:de|of)\b)?[^\S\r\n]*(?=[^;\r\n]*?" + Money + ")", Options);
    private static readonly Regex Subject = new(@"\b" + One + @"[^\S\r\n]+(?<unit>" + Taken + @")\b[^\S\r\n]+(?=(?:(?<name>(?:de|of)[^\S\r\n]+)(?:(?!\b(?:es|son|y|contiene|aporta|tiene|trae|is|has|and)\b)[^.;:,\r\n]){1,80}?[^\S\r\n]+)?"
        + @"(?:cuesta|vale|sale|tiene[^\S\r\n]+un[^\S\r\n]+(?:precio|cost[oe])|costs?)\b[^;\r\n]{0,30}?" + Money + @")(?:(?:de|of)[^\S\r\n]+)?(?<next>\S)", Options);
    private static readonly Regex AskedUnit = new(@"\b(?:cuestan?|vale|precio|cost[oe]s?|prices?)\b[^\S\r\n]+(?:(?!(?:y|e|o|and|or|cu[aá]l|qu[eé])\b)[^\s?.,;]+[^\S\r\n]+){0,4}?(?:por|per|del|" + One + @")[^\S\r\n]+(?<unit>" + Taken + @")\b", Options);
    private static readonly Regex Clause = new(@"[\r\n;•]+|\.\s", Options);
    private static readonly Regex Amount = new(Money, Options);
    private static readonly Regex Priced = new(Money + "|" + PriceWord, Options);
    private static readonly Regex Cents = new(@"(?<sign>[$€][^\S\r\n]?)(?<whole>\d{1,3}(?:[.,]\d{3})+|\d+)(?<mark>[^\S\r\n]|,)(?<cents>\d{2})(?![\d])(?![.,]\d)", Options);
    private static readonly Regex Figure = new(@"[$€]\s?(?<whole>\d{1,3}(?:[.,]\d{3})+|\d+)(?:[ .,](?<cents>\d{2})(?!\d))?", Options);
    internal static string Fingerprint { get; } = Wire.Id("document-prices/3", AfterPrice.ToString(), BeforePrice.ToString(), OfPrice.ToString(), Subject.ToString(), AskedUnit.ToString(), Clause.ToString(), Priced.ToString(), Cents.ToString(), Figure.ToString());

    /// <summary>The text with its prices as the source gives them: without a unit that the source does not price, and with a point before the cents.</summary>
    internal static string AsWritten(string text, string source)
    {
        if (!text.Any(char.IsDigit)) return text;
        return Cents.Replace(WithoutForeignUnit(text, source), match =>
        {
            var (sign, whole, cents) = (match.Groups["sign"].Value, match.Groups["whole"].Value, match.Groups["cents"].Value);
            var dotted = whole.Contains('.');
            // «$14,00» is how some documents write it. «$20 10 veces» is not twenty with ten cents.
            var same = match.Groups["mark"].Value == ","
                ? dotted || Regex.IsMatch(source, @"[$€]\s?" + Regex.Escape(whole + "," + cents) + @"(?!\d)", Options)
                : cents != "00" && !Regex.IsMatch(source, @"[$€]\s?" + Regex.Escape(whole) + @"\s" + cents + @"[^\S\r\n]*(?:[\r\n$€|]|$)", Options);
            return same ? match.Value : sign + whole + (dotted ? "," : ".") + cents;
        });
    }

    /// <summary>
    /// Only the first part, for a draft. The reviewer is right to reject «each capsule costs $520», and then the person has no
    /// answer, so it reads what the page does say. The cents stay as the page writes them until it has read them.
    /// </summary>
    internal static string WithoutForeignUnit(string text, string source)
    {
        text = AfterPrice.Replace(text, match => Prices(source, match.Groups["unit"].Value) ? match.Value : match.Groups["price"].Value);
        text = BeforePrice.Replace(text, match => Prices(source, match.Groups["unit"].Value) ? match.Value : "");
        text = OfPrice.Replace(text, match => Prices(source, match.Groups["unit"].Value) ? match.Value : match.Groups["name"].Success ? match.Groups["name"].Value + " " : "");
        return Subject.Replace(text, match => Prices(source, match.Groups["unit"].Value) ? match.Value
            : match.Index == 0 ? match.Groups["next"].Value.ToUpperInvariant() : match.Groups["next"].Value);
    }

    /// <summary>The prices of a text, however it writes them: «$520», «$520 00» and «$520.00» are one.</summary>
    internal static HashSet<string> Figures(string text) => Figure.Matches(text).Select(match =>
        string.Concat(match.Groups["whole"].Value.Where(char.IsDigit)) + "." + (match.Groups["cents"].Success ? match.Groups["cents"].Value : "00")).ToHashSet(StringComparer.Ordinal);

    /// <summary>The unit whose price is asked for when the answer gives a price and the source has none for that unit.</summary>
    internal static string? UnpricedUnit(string question, IEnumerable<string> answers, string source) =>
        AskedUnit.Match(question) is { Success: true } asked && answers.Any(Amount.IsMatch) && !Prices(source, asked.Groups["unit"].Value)
            ? asked.Groups["unit"].Value.ToLowerInvariant() : null;

    /// <summary>
    /// Whether the source gives a price for that unit: both in one clause, or one just after the other when a line break parts
    /// them. «10 kcal per serving» and «30 capsules» are amounts of something else.
    /// </summary>
    private static bool Prices(string source, string unit)
    {
        var same = Units.Single(words => Regex.IsMatch(unit, @"^(?:" + words + ")$", Options));
        var free = new Regex(@"(?<!\d(?:[.,]\d+)*[^\S\r\n]*(?:%[^\S\r\n]*)?(?:\p{L}+[^\S\r\n]+){0,4})\b(?:" + same + @")\b|(?<![\d.,])1[^\S\r\n]+(?:" + same + @")\b", Options);
        foreach (var clause in Clause.Split(source))
            if (Priced.IsMatch(clause) && free.IsMatch(Amount.Replace(clause, "¤"))) return true;
        const string each = @"(?:por|cada|el|la|al?|per|each|/)";
        return Regex.IsMatch(source, "(?:" + Money + "|" + PriceWord + @")\s+" + each + @"\s+(?:cada\s+)?(?:" + same + @")\b", Options)
            || Regex.IsMatch(source, @"(?m)^\W*(?:" + each + @"\s+)?(?:" + same + @")\b\W*" + Money, Options);
    }
}
