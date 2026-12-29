using System.Text;
using Rag.Core;

/// <summary>Synthetic library: Zipf-like Spanish text and vectors grouped by subject, always the same for a seed.</summary>
internal sealed class Corpus
{
    private static readonly string[] Common = ["de", "la", "el", "en", "y", "que", "los", "del", "se", "las", "por", "con", "para", "una", "su", "al", "es", "no"];
    private static readonly string[] Syllables = ["ca", "to", "mar", "in", "ven", "ta", "rio", "fac", "tu", "ra", "ción", "ped", "al", "ma", "cén", "ñe", "gar", "an", "tía", "co", "bro", "lí", "nea", "ser", "vi", "cio"];
    // Words that the text index and the exact words split in a different way.
    private static readonly string[] Odd = ["m²", "½", "ΣΟΦΟΣ", "σοφος", "straße", "STRASSE", "cafe\u0301", "café", "İstanbul", "ǅ", "a_b", "x-1", "Ⅳ", "日本語", "k", "K"];
    private readonly Random _random;
    private readonly double[][] _centers;
    internal string[] Vocabulary { get; }
    internal DocumentVectorSpace Space { get; }
    private readonly LibraryVersionBundle _template;

    internal Corpus(int seed, int words, int dimensions, int subjects, string scratch)
    {
        _random = new(seed);
        Space = new("prueba-busqueda", "1", dimensions);
        var vocabulary = new HashSet<string>(Common);
        while (vocabulary.Count < words) vocabulary.Add(string.Concat(Enumerable.Range(0, _random.Next(2, 5)).Select(_ => Syllables[_random.Next(Syllables.Length)])));
        Vocabulary = [.. vocabulary];
        _centers = Enumerable.Range(0, subjects).Select(_ => Gaussian(1)).ToArray();
        _template = Workspace.ExtractLibraryVersion(scratch, Wire.Id("busqueda-plantilla"), "plantilla.md", Encoding.UTF8.GetBytes("Plantilla de una versión."), 4);
    }

    private double[] Gaussian(double scale) => Enumerable.Range(0, Space.Dimensions)
        .Select(_ => scale * Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble())).ToArray();

    internal string Word()
    {
        // Rank with probability close to 1/rank.
        var rank = (int)Math.Exp(_random.NextDouble() * Math.Log(Vocabulary.Length + 1)) - 1;
        return Vocabulary[Math.Clamp(rank, 0, Vocabulary.Length - 1)];
    }

    internal double[] Vector(int subject, double noise)
    {
        var vector = Gaussian(noise); var center = _centers[subject % _centers.Length];
        for (var i = 0; i < vector.Length; i++) vector[i] += center[i];
        return vector;
    }

    internal string Text(int words, bool odd)
    {
        var text = new StringBuilder();
        for (var i = 0; i < words; i++)
        {
            var word = odd && _random.Next(12) == 0 ? Odd[_random.Next(Odd.Length)] : Word();
            if (_random.Next(15) == 0) word = word.ToUpperInvariant();
            text.Append(word).Append(_random.Next(12) == 0 ? ". " : " ");
        }
        return text.ToString().Trim();
    }

    internal string Query(int terms, bool odd) => string.Join(' ', Enumerable.Range(0, terms).Select(_ => odd && _random.Next(4) == 0 ? Odd[_random.Next(Odd.Length)] : Word()));
    internal int Next(int maximum) => _random.Next(maximum);
    internal double Next() => _random.NextDouble();

    internal LibraryVersionBundle Version(string key, IReadOnlyList<string> texts)
    {
        var versionId = Wire.Id("busqueda-version", key);
        var resource = _template.Result.Resources.Single(); var segment = resource.Segments[0]; var evidence = _template.Evidence[0];
        var segments = texts.Select((text, i) => segment with
        {
            Id = Wire.Id("busqueda-fragmento", key, i.ToString()), Number = i, Text = text, Sha256 = Wire.Hash(text), EvidenceId = Wire.Id("busqueda-evidencia", key, i.ToString())
        }).ToList();
        var plan = _template.Plan with { Id = Wire.Id("busqueda-plan", key), SnapshotId = Wire.Id("busqueda-captura", key) };
        return new(versionId, _template.Result with
        {
            Id = Wire.Id("busqueda-resultado", key), PlanId = plan.Id, Resources = [resource with { UnitPath = "carpeta/" + key + ".md", Segments = segments }]
        }, plan, _template.Snapshot with { Id = plan.SnapshotId, SourceId = versionId }, segments.Select(x => evidence with { Id = x.EvidenceId, SourceId = versionId }).ToList());
    }
}
