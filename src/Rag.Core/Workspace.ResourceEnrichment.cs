using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

// F3-H7: enriquecimiento con productores deterministas y declarados. Clasificación por conjuntos y descripciones (FUN-014),
// preguntas sintéticas acotadas que excluyen la referencia ciega (FUN-015) y entidades/relaciones candidatas por tipos y
// ejemplos (DES-001). Ninguno usa modelos; un productor con modelo puede sustituirlos con el mismo contrato y procedencia.
public sealed record ClassificationClass(string Tag, string Description, List<string> Keywords);
public sealed record ClassificationSpec(string TagSet, List<ClassificationClass> Classes, bool MultipleSelection = false,
    int MinParagraphChars = 0, string? ParagraphMustContain = null, int MinMatches = 1);
public sealed record ClassificationEvidence(string EvidenceId, List<string> MatchedKeywords);
public sealed record ClassificationAssignment(string Tag, int Matches, List<ClassificationEvidence> Evidence);
public sealed record ResourceClassificationRow(string ResourceId, string Path, List<ClassificationAssignment> Assignments, string Outcome);
public sealed record ClassificationReport(string Producer, string TagSet, int Resources, int Fragments, int FragmentsExcludedByFilter,
    bool Applied, List<ResourceClassificationRow> Rows, string Statement);

public sealed record SyntheticQuestion(string Id, string Question, string ResourceId, string VersionId, string AnswerEvidenceId,
    string AnswerQuoteSha256, string Term);
public sealed record SyntheticQuestionReport(string Producer, int Resources, int ExcludedAsReference, List<SyntheticQuestion> Questions,
    bool Limited, string Statement);

public sealed record EntityTypeSpec(string Type, List<string> Examples);
public sealed record EntityMention(string Type, string Surface, string ResourceId, string EvidenceId, int StartUtf16);
public sealed record EntityRelationCandidate(string FromType, string From, string ToType, string To, string EvidenceId, string Kind);
public sealed record EntityCandidateReport(string Producer, int Fragments, List<EntityMention> Mentions, List<EntityRelationCandidate> Relations,
    bool Limited, string Statement);

public sealed partial class Workspace
{
    private const string ClassifierProducer = "clasificador-palabras/1", QuestionProducer = "preguntas-plantilla/1", EntityProducer = "entidades-ejemplos/1";
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    private List<(LibraryDocument Document, List<(string EvidenceId, string Text)> Fragments)> ReadableFragments(string libraryId, int maxResources)
    {
        var documents = _store.Read(state => VisibleLibraryDocuments(RequireLibrary(state, libraryId)).Select(x => x.Document)
            .OrderBy(d => d.Path, StringComparer.Ordinal).ToList());
        Wire.Require(documents.Count <= maxResources, $"La biblioteca supera el máximo de {maxResources} recursos para este enriquecimiento.");
        return documents.Select(d => (d, ResourceEvidenceIds(libraryId, d.ResourceId).Take(200)
            .Select(id => (id, ResolveDocumentLibraryCitation(libraryId, id).Segment.Text)).ToList())).ToList();
    }

    /// <summary>FUN-014: clasifica recursos por coincidencia de palabras clave en fragmentos filtrados; opcionalmente aplica etiquetas automáticas.</summary>
    public ClassificationReport ClassifyResources(string libraryId, ClassificationSpec spec, bool apply)
    {
        Wire.Require(ValidName(spec.TagSet) && spec.Classes is { Count: >= 1 and <= 50 } && spec.Classes.Select(c => c.Tag).Distinct().Count() == spec.Classes.Count
            && spec.Classes.All(c => ValidName(c.Tag) && c.Description is { Length: >= 1 and <= 400 } && c.Keywords is { Count: >= 1 and <= 50 }
                && c.Keywords.All(k => k.Trim().Length is >= 2 and <= 80))
            && spec.MinParagraphChars is >= 0 and <= 4000 && spec.MinMatches is >= 1 and <= 100 && (spec.ParagraphMustContain?.Length ?? 0) <= 80,
            "Especificación de clasificación fuera de contrato.");
        var fragments = ReadableFragments(libraryId, 500);
        var excluded = 0; var total = 0;
        var rows = new List<ResourceClassificationRow>();
        foreach (var (document, items) in fragments)
        {
            var usable = items.Where(f => f.Text.Length >= spec.MinParagraphChars
                && (spec.ParagraphMustContain is null || Compare.IndexOf(f.Text, spec.ParagraphMustContain, Loose) >= 0)).ToList();
            total += items.Count; excluded += items.Count - usable.Count;
            var assignments = spec.Classes.Select(c =>
            {
                var evidence = usable.Select(f => new ClassificationEvidence(f.EvidenceId,
                    c.Keywords.Where(k => Compare.IndexOf(f.Text, k.Trim(), Loose) >= 0).ToList())).Where(e => e.MatchedKeywords.Count > 0).ToList();
                return new ClassificationAssignment(c.Tag, evidence.Sum(e => e.MatchedKeywords.Count), evidence);
            }).Where(a => a.Matches >= spec.MinMatches).OrderByDescending(a => a.Matches).ThenBy(a => a.Tag, StringComparer.Ordinal).ToList();
            var outcome = assignments.Count == 0 ? "NoMatch" : "Classified";
            if (!spec.MultipleSelection && assignments.Count > 1)
            {
                if (assignments[0].Matches == assignments[1].Matches) { outcome = "Ambiguous"; assignments = []; }
                else assignments = [assignments[0]];
            }
            rows.Add(new(document.ResourceId, document.Path, assignments, outcome));
        }
        if (apply)
            foreach (var row in rows)
                foreach (var assignment in row.Assignments)
                {
                    var view = ReadResourceCatalog(libraryId, row.ResourceId);
                    if (view.Entry.Tags.Any(t => t.TagSet == spec.TagSet && t.Tag == assignment.Tag)) continue;
                    SetResourceTag(libraryId, row.ResourceId, view.Entry.Revision, spec.TagSet, assignment.Tag, true, ResourceTagOrigin.Automatic, ClassifierProducer);
                }
        return new(ClassifierProducer, spec.TagSet, rows.Count, total, excluded, apply, rows,
            "Clasificación por coincidencia literal (sin mayúsculas ni acentos) de las palabras clave declaradas. No interpreta significado; "
            + "un empate en selección única queda como ambiguo y no se etiqueta.");
    }

    /// <summary>FUN-015: preguntas sintéticas acotadas, ligadas a un fragmento citable; excluye los recursos marcados como referencia.</summary>
    public SyntheticQuestionReport GenerateSyntheticQuestions(string libraryId, int maxPerResource, string excludeTagSet, string excludeTag, int maxTotal = 200)
    {
        Wire.Require(maxPerResource is >= 1 and <= 10 && maxTotal is >= 1 and <= 1000 && ValidName(excludeTagSet) && ValidName(excludeTag),
            "Presupuesto o marca de exclusión fuera de contrato.");
        var fragments = ReadableFragments(libraryId, 500);
        var tagged = CatalogLocked(state => (state.Entries.Values.Where(e => e.LibraryId == libraryId
            && e.Tags.Any(t => t.TagSet == excludeTagSet && t.Tag == excludeTag)).Select(e => e.ResourceId).ToHashSet(StringComparer.Ordinal), false));
        var questions = new List<SyntheticQuestion>();
        var limited = false;
        foreach (var (document, items) in fragments.Where(f => !tagged.Contains(f.Document.ResourceId)))
        {
            foreach (var (evidenceId, text) in items.Take(maxPerResource))
            {
                if (questions.Count == maxTotal) { limited = true; break; }
                var term = SalientTerm(text);
                if (term is null) continue;
                var question = $"¿Qué indica «{Path.GetFileNameWithoutExtension(document.Path)}» sobre «{term}»?";
                var quote = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
                questions.Add(new(Wire.Id("synthetic-question/1", libraryId, document.ResourceId, document.VersionId, evidenceId, question),
                    question, document.ResourceId, document.VersionId, evidenceId, quote, term));
            }
        }
        return new(QuestionProducer, fragments.Count - tagged.Count(t => fragments.Any(f => f.Document.ResourceId == t)),
            fragments.Count(f => tagged.Contains(f.Document.ResourceId)), questions, limited,
            "Preguntas de plantilla para pruebas internas, cada una con el fragmento que la responde. Excluyen los recursos de referencia; "
            + "no sustituyen la referencia ciega ni miden calidad por sí mismas.");
    }

    private static string? SalientTerm(string text)
    {
        var words = text.Split((char[])[' ', '\n', '\r', '\t', '.', ',', ';', ':', '(', ')', '«', '»', '"', '¿', '?', '¡', '!'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 5 && w.Any(char.IsLetter) && !w.All(char.IsUpper)).ToList();
        if (words.Count == 0) words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 4 && w.Any(char.IsLetter)).ToList();
        return words.GroupBy(w => w.ToLowerInvariant()).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;
    }

    /// <summary>DES-001: menciones de entidades por ejemplos literales de cada tipo y relaciones candidatas por coaparición.</summary>
    public EntityCandidateReport ExtractEntityCandidates(string libraryId, IReadOnlyList<EntityTypeSpec> types, int maxMentions = 500)
    {
        Wire.Require(types.Count is >= 1 and <= 20 && types.Select(t => t.Type).Distinct().Count() == types.Count && maxMentions is >= 1 and <= 5000
            && types.All(t => ValidName(t.Type) && t.Examples is { Count: >= 1 and <= 100 } && t.Examples.All(e => e.Trim().Length is >= 2 and <= 80)),
            "Tipos de entidad fuera de contrato.");
        var fragments = ReadableFragments(libraryId, 500);
        var mentions = new List<EntityMention>();
        var relations = new List<EntityRelationCandidate>();
        var limited = false; var count = 0;
        foreach (var (document, items) in fragments)
            foreach (var (evidenceId, text) in items)
            {
                count++;
                var found = new List<EntityMention>();
                foreach (var type in types)
                    foreach (var example in type.Examples.Select(e => e.Trim()).Distinct(StringComparer.Ordinal))
                    {
                        var at = Compare.IndexOf(text, example, Loose);
                        if (at >= 0) found.Add(new(type.Type, text.Substring(at, example.Length), document.ResourceId, evidenceId, at));
                    }
                foreach (var m in found)
                {
                    if (mentions.Count == maxMentions) { limited = true; break; }
                    mentions.Add(m);
                }
                foreach (var (a, b) in found.SelectMany((x, i) => found.Skip(i + 1).Select(y => (x, y))).Where(p => p.x.Type != p.y.Type))
                    relations.Add(new(a.Type, a.Surface, b.Type, b.Surface, evidenceId, "co-aparicion-en-fragmento"));
            }
        return new(EntityProducer, count, mentions, relations.Take(maxMentions).ToList(), limited || relations.Count > maxMentions,
            "Candidatos por coincidencia literal con los ejemplos declarados y relaciones por coaparición en un mismo fragmento. "
            + "No es descubrimiento exhaustivo de entidades, relaciones ni reglas.");
    }
}
