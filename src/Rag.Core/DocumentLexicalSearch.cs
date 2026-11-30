using System.Text;

namespace Rag.Core;

internal static class DocumentLexicalSearch
{
    internal static List<string> Terms(string text)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var word = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune)) word.Append(rune.ToString());
            else if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); }
        }
        if (word.Length > 0) words.Add(word.ToString());
        return words.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static DocumentSearchReport Search(WorkspaceState state, DocumentCorpusResult result, List<string> terms,
        string match, int maxHits, CancellationToken cancellation)
    {
        var matches = new List<DocumentSearchHit>();
        foreach (var resource in result.Resources)
        {
            foreach (var segment in resource.Segments)
            {
                cancellation.ThrowIfCancellationRequested();
                var words = Terms(segment.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var matched = terms.Where(words.Contains).ToList();
                if (match == "all" ? matched.Count != terms.Count : matched.Count == 0) continue;
                matches.Add(new(resource.Id, resource.UnitPath, segment, matched, state.Evidence[segment.EvidenceId]));
            }
        }
        cancellation.ThrowIfCancellationRequested();
        return new(result.Id, terms, match, matches.Count, matches.OrderByDescending(hit => hit.MatchedTerms.Count)
            .ThenBy(hit => hit.UnitPath, StringComparer.Ordinal).ThenBy(hit => hit.Segment.Number).Take(maxHits).ToList(),
            !result.Complete, "Recuperación léxica local para evaluación técnica del corpus seleccionado. "
                + "Las citas identifican fragmentos extraídos; la interpretación y publicación requieren revisión.");
    }
}
