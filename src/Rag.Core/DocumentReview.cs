using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>What a review learned from the text of a published document. The text itself does not leave this method.</summary>
/// <param name="Unreadable">Code of the reason when the document has no text.</param>
/// <param name="Expires">The last date until which the document says that it is valid.</param>
/// <param name="Page">Page of that date, in documents that have pages.</param>
public sealed record LibraryTextFact(LibraryDocument Document, string? Unreadable, DateOnly? Expires, int? Page)
{
    internal ulong[] Sketch { get; init; } = [];
}

/// <summary>Documents that say almost the same. Resemblance is the share of their text, from 0 to 1, that is equal.</summary>
public sealed record LibrarySimilarDocuments(List<LibraryDocument> Documents, double Resemblance, bool Identical);

public sealed partial class Workspace
{
    /// <summary>
    /// Reads once every published document that answers questions, whoever launched the review. One at a time: the files of an
    /// index generation are not opened in parallel. If another publication arrives meanwhile, it fails and has to be repeated.
    /// </summary>
    public List<LibraryTextFact> ReviewLibraryTexts(string libraryId, Action<LibraryUpkeepProgress>? progress = null, CancellationToken cancellation = default)
    {
        using var server = DocumentReaderScope.EnterServer();
        var (publication, documents, indexed) = _store.Read(state =>
        {
            var library = RequireLibrary(state, libraryId);
            return (library.Published?.Manifest.Id, VisibleLibraryDocuments(library).ToList(), IsIndexedLibrary(library));
        });
        var facts = new List<LibraryTextFact>(documents.Count);
        if (publication is null) return facts;
        foreach (var item in documents)
        {
            cancellation.ThrowIfCancellationRequested();
            if (facts.Count % 25 == 0) progress?.Invoke(new("textos", facts.Count, documents.Count));
            if (item.Unreadable is { } reason) { facts.Add(new(item.Document, reason, null, null)); continue; }
            var sketch = new DocumentReviewText.Sketcher(); DateOnly? expires = null; int? page = null;
            foreach (var segments in indexed ? IndexedTexts(item) : ReadPublishedLibraryParts(libraryId, publication, item.Document.ResourceId, item.Document.Sha256, cancellation).Select(p => p.Segments))
                foreach (var segment in segments.OrderBy(s => s.Number))
                {
                    cancellation.ThrowIfCancellationRequested();
                    sketch.Add(segment.Text);
                    if (DocumentReviewText.Expiry(segment.Text) is { } date && (expires is null || date > expires)) (expires, page) = (date, segment.Location.PdfPage);
                }
            facts.Add(new(item.Document, null, expires, page) { Sketch = sketch.Finish() });
        }
        Wire.Require(PublishedDocumentLibraryId(libraryId) == publication, "La publicación cambió durante la lectura.");
        progress?.Invoke(new("textos", facts.Count, documents.Count));
        return facts;

        // Looking for each document in the publication would be quadratic with tens of thousands.
        IEnumerable<List<DocumentSegment>> IndexedTexts(LibraryCheckpoint item)
        {
            foreach (var version in CheckpointVersions(item))
            {
                List<DocumentSegment> segments;
                using (OpenLibraryLock("access", sharedRead: true))
                {
                    var library = _store.Read(state => RequireLibrary(state, libraryId));
                    Wire.Require(library.Published?.Manifest.Id == publication, "La publicación cambió durante la lectura.");
                    segments = [.. LibraryIndex(library).ReadVersions([version], cancellation)[version].Result.Resources.Single().Segments];
                }
                yield return segments;
            }
        }
    }
}

public static partial class DocumentReviewText
{
    private const int ShingleWords = 5, SketchSize = 128, CandidateSize = 32, CommonBucket = 64, FewestShingles = 40;

    /// <summary>Lower case, without accents and with single spaces: how two texts are compared.</summary>
    public static string Plain(string text)
    {
        var result = new StringBuilder(text.Length); var gap = false;
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c)) { gap = result.Length > 0; continue; }
            if (gap) { result.Append(' '); gap = false; }
            result.Append(char.ToLowerInvariant(c));
        }
        return result.ToString();
    }

    public static List<string> Alternatives(string expected) => [.. expected.Split('|').Select(Plain).Where(a => a.Any(char.IsLetterOrDigit))];

    /// <summary>Whether a text says some whole words, or any of their alternatives. "5 días" is not in "15 días".</summary>
    public static bool Says(string text, string expected)
    {
        text = Units(Plain(text));
        return Alternatives(expected).Select(Units).Any(words =>
        {
            for (var at = text.IndexOf(words, StringComparison.Ordinal); at >= 0; at = text.IndexOf(words, at + 1, StringComparison.Ordinal))
            {
                var end = at + words.Length;
                if ((at == 0 || !char.IsLetterOrDigit(words[0]) || !char.IsLetterOrDigit(text[at - 1]))
                    && (end == text.Length || !char.IsLetterOrDigit(words[^1]) || !char.IsLetterOrDigit(text[end]))) return true;
            }
            return false;
        });
    }

    /// <summary>"20g" and "20 g" are the same amount, so a figure is a whole word even with its unit next to it.</summary>
    private static string Units(string text) => FigureAndUnit().Replace(text, " ");

    [GeneratedRegex(@"(?<=\d)(?=\p{L})", RegexOptions.CultureInvariant)]
    private static partial Regex FigureAndUnit();

    // ---------------------------------------------------------------- until when a document is valid

    private const string Months = "enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre|january|february|march|april|may|june|july|august|september|october|november|december";
    private const string Date = @"(?:(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})(?!\d)|(?<d>\d{1,2}) ?[/.-] ?(?<m>\d{1,2}) ?[/.-] ?(?<y>\d{4}|\d{2})(?!\d)"
        + @"|(?<d>\d{1,2})(?:\.?[o°])? (?:de )?(?<n>" + Months + @")(?: del?|,)? (?<y>\d{4})(?!\d)|(?<n>" + Months + @") (?<d>\d{1,2})(?:st|nd|rd|th)?,? (?<y>\d{4})(?!\d)|(?<n>" + Months + @")(?: del?)? (?<y>\d{4})(?!\d))";

    /// <summary>"Vigente hasta el 31/12/2025", "válido del 1 de enero al 31 de marzo de 2025", "próxima revisión: 01/03/2026". A due date to pay is not one.</summary>
    [GeneratedRegex(@"\b(?:(?:vigen|valid|aplicable|en vigor)\w*\b(?:[^.;]|(?<=\d)\.(?=\d)){0,80}?\b(?:hasta|al|until|through)\b(?: el| la| dia| fecha| fin de| finales de| ultimo dia de)*:? "
        + "|(?:caducan?|expiran?|expires|dejan? de (?:tener vigencia|ser valid[oa]s?|aplicar))\\b(?: el| on)*:? "
        + "|(?:proxima revision|proxima actualizacion|revisar antes del?|fecha de expiracion|fin de vigencia|next review)\\b(?: el| programada| prevista)*:? ?)" + Date,
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Until();

    /// <summary>The last date until which a text says that it is valid, or null. A document that renews its dates counts by the newest.</summary>
    public static DateOnly? Expiry(string text)
    {
        DateOnly? last = null;
        try
        {
            foreach (Match match in Until().Matches(Plain(text)))
                if (Day(match) is { } day && (last is null || day > last)) last = day;
        }
        catch (RegexMatchTimeoutException) { }
        return last;
    }

    private static DateOnly? Day(Match match)
    {
        int Number(string group) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
        var year = Number("y"); var month = Number("m"); var day = Number("d");
        if (year < 100) year += 2000;
        if (match.Groups["n"].Success)
        {
            var name = Array.IndexOf(Months.Split('|'), match.Groups["n"].Value);
            // "Setiembre" goes after "septiembre" and moves the ones behind it one place.
            month = name > 12 ? name - 12 : name > 8 ? name : name + 1;
        }
        else if (month > 12 && day <= 12) (month, day) = (day, month);
        if (year is < 1990 or > 2100 || month is < 1 or > 12) return null;
        var length = DateTime.DaysInMonth(year, month);
        return !match.Groups["d"].Success ? new(year, month, length) : day >= 1 && day <= length ? new(year, month, day) : null;
    }

    // ---------------------------------------------------------------- documents that say almost the same

    /// <summary>
    /// Keeps the smallest hashes of every run of five words. The share of them that two documents have in common estimates
    /// the share of text that they have in common, without comparing every document with every other one.
    /// </summary>
    internal sealed class Sketcher
    {
        private readonly SortedSet<ulong> _smallest = [];
        private readonly ulong[] _words = new ulong[ShingleWords];
        private long _count;

        internal void Add(string text)
        {
            var hash = 0UL; var inside = false;
            foreach (var c in Plain(text))
            {
                if (char.IsLetterOrDigit(c)) { if (!inside) { hash = 14695981039346656037; inside = true; } hash = (hash ^ c) * 1099511628211; }
                else if (inside) { Word(hash); inside = false; }
            }
            if (inside) Word(hash);
        }

        private void Word(ulong hash)
        {
            _words[_count++ % ShingleWords] = hash;
            if (_count < ShingleWords) return;
            var mixed = 0UL;
            for (var i = 0; i < ShingleWords; i++) mixed = Mix(mixed * 31 + _words[(_count + i) % ShingleWords]);
            if (_smallest.Count == SketchSize && mixed >= _smallest.Max) return;
            if (_smallest.Add(mixed) && _smallest.Count > SketchSize) _smallest.Remove(_smallest.Max);
        }

        private static ulong Mix(ulong x)
        {
            x = (x ^ (x >> 30)) * 0xbf58476d1ce4e5b9; x = (x ^ (x >> 27)) * 0x94d049bb133111eb; return x ^ (x >> 31);
        }

        /// <summary>Empty when there is too little text to compare.</summary>
        internal ulong[] Finish() => _count - ShingleWords + 1 < FewestShingles ? [] : [.. _smallest];
    }

    /// <summary>Groups of documents with the same bytes or with at least that share of equal text.</summary>
    public static List<LibrarySimilarDocuments> Similar(IReadOnlyList<LibraryTextFact> facts, double threshold)
    {
        var same = facts.GroupBy(f => f.Document.Sha256, StringComparer.Ordinal).Select(g => g.ToList()).ToList();
        var parent = Enumerable.Range(0, same.Count).ToArray(); var lowest = Enumerable.Repeat(1.0, same.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }

        var entries = new List<(ulong Hash, int Index)>();
        for (var i = 0; i < same.Count; i++) foreach (var hash in same[i][0].Sketch.Take(CandidateSize)) entries.Add((hash, i));
        entries.Sort();
        var seen = new HashSet<long>();
        for (int from = 0, to; from < entries.Count; from = to)
        {
            for (to = from + 1; to < entries.Count && entries[to].Hash == entries[from].Hash; to++) { }
            // A sentence that many documents share, such as a letterhead, does not make them alike.
            if (to - from is < 2 or > CommonBucket) continue;
            for (var a = from; a < to; a++)
                for (var b = a + 1; b < to; b++)
                {
                    var (i, j) = (entries[a].Index, entries[b].Index);
                    if (i == j || !seen.Add((long)i << 32 | (uint)j)) continue;
                    var resemblance = Resemblance(same[i][0].Sketch, same[j][0].Sketch);
                    if (resemblance < threshold) continue;
                    var (x, y) = (Root(i), Root(j)); var low = Math.Min(resemblance, Math.Min(lowest[x], lowest[y]));
                    parent[y] = x; lowest[x] = low;
                }
        }
        return [.. Enumerable.Range(0, same.Count).GroupBy(Root).Select(g => (Documents: g.SelectMany(i => same[i]).Select(f => f.Document).ToList(), Files: g.Count(), g.Key))
            .Where(g => g.Documents.Count > 1).Select(g => new LibrarySimilarDocuments(g.Documents, g.Files == 1 ? 1 : lowest[g.Key], g.Files == 1))];
    }

    /// <summary>Of the smallest hashes of both together, the share that both have.</summary>
    internal static double Resemblance(ulong[] a, ulong[] b)
    {
        int i = 0, j = 0, total = 0, both = 0;
        while (total < SketchSize && (i < a.Length || j < b.Length))
        {
            if (j == b.Length || i < a.Length && a[i] < b[j]) i++;
            else if (i == a.Length || b[j] < a[i]) j++;
            else { both++; i++; j++; }
            total++;
        }
        return total == 0 ? 0 : (double)both / total;
    }
}
