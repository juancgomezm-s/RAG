using System.Text;
using Rag.Core;

namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    // Presentation policy for unanswered product queries, not a semantic classifier or an index change.
    // Closed-class Spanish/English words cannot, alone, verify a passage's relation to a question.
    // Negation, numbers, accents, short names and all other content words remain significant.


    /// <summary>
    /// The person asked about something that no document says with that word. An answer by meaning has to say so, and so does
    /// the lack of one: «producto para X» with other products below reads as if they were for X.
    /// </summary>
    internal static SearchResult NoteAbsentSubject(SearchResult result) => result.AbsentSubject is not { Length: > 0 } subject ? result
        : string.IsNullOrWhiteSpace(result.Answer)
            ? result with { Message = (result.AbsentFrom is { Length: > 0 } from ? $"No encontré «{subject}» en lo que los documentos dicen de {from}. " : $"No encontré «{subject}» en los documentos. ")
                + (result.Citations.Count == 0 ? result.Message : result.AbsentFrom is { Length: > 0 } ? "Estos pasajes son lo que sí dicen." : "Estos pasajes son los más parecidos; puede que no respondan a tu pregunta.") }
            : result with { Answer = result.Answer + $"\n\nNota: los {(result.AbsentFrom is { Length: > 0 } ? "pasajes citados" : "documentos")} no dicen «{subject}» con esa palabra. La respuesta usa lo más cercano por su significado; compruébalo en las citas." };

    internal static SearchResult QualifyUnansweredPassages(SearchResult result)
    {
        // Do not reinterpret verified generation, selected page evidence or walkthrough selection.
        if (!string.IsNullOrWhiteSpace(result.Answer) || result.SourcePage?.Citation is not null
            || result.Citations.Any(c => c.Walkthrough)) return result;
        if (result.Citations.Count == 0)
            return result.SourcePage?.State == "NoMatch" ? result with { SourcePage = null } : result;
        var trace = result.RetrievalTrace;
        var terms = trace?.Hybrid?.Terms ?? trace?.Lexical?.Terms;
        // Trace word lists are capped at 16. An incomplete/missing trace cannot justify hiding evidence.
        if (terms is null || terms.Count >= 16) return result;
        static string Word(string value) => value.Normalize(NormalizationForm.FormC);
        var content = DocumentQuerySupport.ContentTerms(terms);
        if (content.Count == 0) return result;
        var hits = trace?.Hybrid is { } hybrid
            ? hybrid.Hits.Select(h => (h.ResultId, Id: h.EvidenceId, h.MatchedTerms)).ToList()
            : trace!.Lexical!.Hits.Select(h => (h.ResultId, Id: h.EvidenceId, h.MatchedTerms)).ToList();
        var matched = new Dictionary<(string Result, string Evidence), HashSet<string>>();
        foreach (var hit in hits)
        {
            var key = (hit.ResultId, hit.Id);
            if (!matched.TryGetValue(key, out var words)) matched[key] = words = new(StringComparer.OrdinalIgnoreCase);
            words.UnionWith(hit.MatchedTerms.Select(Word).Where(content.Contains));
        }
        if (result.Citations.Any(c => !matched.ContainsKey((c.ResultId, c.Id)))) return result;
        var kept = result.Citations.Where(c => matched[(c.ResultId, c.Id)].Count > 0).ToList();
        var unavailable = result.Reason == "InferenceUnavailable";
        if (kept.Count == 0 && result.Mode != "lexical")
            return result with
            {
                Status = "UnverifiedMatches",
                Message = (unavailable ? "No se pudo redactar una respuesta. " : "")
                    + "Sin evidencia suficiente para responder. No se confirmó que estos pasajes respondan a tu pregunta. Puedes revisar sus citas; esto no demuestra que la información no exista en la biblioteca.",
                Reason = unavailable ? result.Reason : "NoLexicalAnchor", Claims = null, SourcePage = null,
                Citations = result.Citations.Select(c => c with { QueryWordMatch = false }).ToList()
            };
        if (kept.Count == 0)
            return result with
            {
                Status = unavailable ? "EvidenceOnly" : "NoVerifiedMatch",
                Message = (unavailable ? "No se pudo redactar una respuesta. " : "")
                    + "No se recuperaron coincidencias verificables con las palabras de contenido de tu pregunta. Reformula o precisa los términos; esto no demuestra que la información no exista en la biblioteca.",
                Reason = unavailable ? result.Reason : "NoLexicalAnchor", Citations = [], Claims = null, SourcePage = null
            };
        var covered = kept.SelectMany(c => matched[(c.ResultId, c.Id)]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (content.IsSubsetOf(covered) && kept.Count == result.Citations.Count) return result;
        return result with
        {
            Status = unavailable ? "EvidenceOnly" : "PartialMatches",
            Message = (unavailable ? "No se pudo redactar una respuesta. " : "")
                + "Coincidencias parciales. Estos pasajes no confirman una respuesta completa; comprueba sus citas.",
            Citations = result.Citations.Select(c => c with { QueryWordMatch = matched[(c.ResultId, c.Id)].Count > 0 }).ToList(),
            Claims = null, SourcePage = null
        };
    }
}
