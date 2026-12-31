using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>
/// Everyday Spanish nouns that documents often write with a learned adjective or its usual name: people ask about «huesos» and
/// the page says «sistema óseo». They share no letters, the closest passages by meaning are not always about it, and a small
/// model does not see that they are the same. Only used for a word that no document has; any other keeps what it says.
/// </summary>
internal static class DocumentWordForms
{
    private const int Maximum = 32;
    private static readonly string[] Pairs =
    [
        "hueso: óseo, esquelético", "músculo: muscular", "articulación: articular", "corazón: cardíaco, cardiaco, cardiovascular, coronario",
        "vista, ojo: visual, ocular", "piel: cutáneo, dérmico", "cabello, pelo: capilar", "diente, muela: dental, dentario", "boca: bucal, oral",
        "cerebro: cerebral, cognitivo", "memoria: cognitivo", "nervio: nervioso", "sangre: sanguíneo, hemático", "defensa: inmunológico, inmunitario, inmune",
        "hígado: hepático", "riñón: renal", "estómago: gástrico, estomacal, digestivo", "digestión: digestivo", "intestino: intestinal",
        "pulmón: pulmonar", "hormona: hormonal", "insomnio, dormir: sueño", "estreñimiento: tránsito"
    ];

    internal static string Fingerprint { get; } = Wire.Id("document-word-forms/1", string.Join('\n', Pairs));

    private static readonly FrozenDictionary<string, List<string>> Forms = Pairs.Select(pair => pair.Split(": "))
        .SelectMany(pair => pair[0].Split(", ").Select(noun => (Noun: DocumentLiteralSupport.Key(noun), Written: Written(pair[1].Split(", ")))))
        .ToFrozenDictionary(x => x.Noun, x => x.Written, StringComparer.Ordinal);

    /// <summary>The other words for this one, in every gender and number, with and without accents; none for most words.</summary>
    internal static List<string> For(string word)
    {
        var key = DocumentLiteralSupport.Key(word);
        return Forms.TryGetValue(key, out var forms) || key.EndsWith('e') && Forms.TryGetValue(key[..^1], out forms) ? forms : [];
    }

    /// <summary>How the text says it with another word, and the noun it goes with: «sistema óseo», «ciclos de sueño». Null when it does not.</summary>
    internal static string? Saying(string text, string word)
    {
        var forms = For(word);
        if (forms.Count == 0 || DocumentLexicalSearch.Terms(text).FirstOrDefault(term => forms.Contains(term, StringComparer.OrdinalIgnoreCase)) is not { } form) return null;
        return Regex.Match(text, @"(?:\b\p{L}{4,}\s+(?:del?\s+)?)?\b" + Regex.Escape(form) + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Value is { Length: > 0 } said ? said : form;
    }

    /// <summary>
    /// The question with what it asks about as the documents say it: «¿Qué producto ayuda a sistema óseo?». The same question when
    /// that is a whole sentence. It is only for a model to read.
    /// </summary>
    internal static string AskedAs(string question, string subject, IEnumerable<string> said)
    {
        var words = said.Where(words => words.Split(' ').Length <= MaximumSaidWords).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        var at = question.IndexOf(subject, StringComparison.OrdinalIgnoreCase);
        if (words.Count == 0 || at < 0) return question;
        return Article.Replace(question[..at], "") + string.Join(" o ", words) + question[(at + subject.Length)..];
    }

    private const int MaximumSaidWords = 5;
    private static readonly Regex Article = new(@"(?<=\s)(?:el|la|los|las|un|una|mi|mis|su|sus)\s+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static List<string> Written(string[] words)
    {
        var forms = words.SelectMany(word => word[^1] switch
        {
            'o' => [word, word[..^1] + "a", word + "s", word[..^1] + "as"],
            'l' or 'r' => new[] { word, word + "es" },
            _ => [word, word + "s"]
        }).ToList();
        forms = forms.Concat(forms.Select(InformativeRanking.WithoutAccents)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Wire.Require(forms.Count <= Maximum, "Demasiadas formas para una palabra.");
        return forms;
    }
}
