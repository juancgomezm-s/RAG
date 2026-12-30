using System.Globalization;
using Rag.Core;

namespace Rag.Web;

/// <summary>Lo que dio una pregunta del banco. <c>EngineDown</c>: el modelo no respondió, así que no dice nada de la calidad.</summary>
internal sealed record QualityMeasure(string Outcome, string Reason, int? Position, List<string> Found, bool EngineDown = false);
internal sealed record QualityReviewResult(List<QualityFinding> Findings, List<string> Kinds, List<string> Problems, int Documents);

// Banco de preguntas y revisión de los documentos. Ninguna de las dos cosas cambia la biblioteca ni sale a la web.
internal sealed partial class LocalWorkbench
{
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es");
    private const double SimilarShare = 0.75;
    private const int SoonDays = 30, StaleCorrectionDays = 14, FindingsPerKind = 200, NamesInDetail = 5;

    /// <summary>La respuesta completa solo se mide donde RAG redacta respuestas.</summary>
    public bool CanMeasureAnswers => _library is not null && AutoMode() == "synthesis";

    public string QualityEngine(bool answer)
    {
        static string Model(string? name, string? revision) => name is null ? "" : name + "@" + revision;
        var search = _embeddings is null || _sourcePages?.LexicalOnly == true ? "palabras" : "hibrida " + Model(_embeddings.Space.Model, _embeddings.Space.Revision);
        return answer ? search + " + " + Model(_generator?.Status.Model, _generator?.Status.ModelRevision ?? _generator?.Status.ModelSha256) : search;
    }

    /// <summary>Documentos publicados que contestan preguntas.</summary>
    public HashSet<string> AnsweringDocuments() => _library is null ? []
        : _workspace.GetDocumentLibraryAdministration(_library)?.Documents.Where(d => d.Allowed).Select(d => d.Document.Path).ToHashSet(StringComparer.Ordinal) ?? [];

    /// <summary>
    /// Hace una pregunta del banco como la haría Preguntar, sin la web, y dice si salió bien. Con solo la búsqueda se mira si el
    /// documento está entre los pasajes; con la respuesta, además, si la respuesta lo cita y dice lo que tiene que decir.
    /// </summary>
    public async Task<QualityMeasure> MeasureQuestionAsync(QualityQuestionContent question, bool answer, HashSet<string> published, CancellationToken token)
    {
        if (!question.Answerable && !answer) return new(QualityStore.Unmeasured, "Solo se comprueba con la respuesta completa.", null, []);
        if (question.Documents.Count > 0 && !question.Documents.Any(published.Contains))
            return new(QualityStore.Wrong, question.Documents.Count == 1 ? "El documento esperado ya no está publicado con ese nombre." : "Ninguno de los documentos esperados está publicado con ese nombre.", null, []);
        SearchResult result;
        if (answer) result = _codeRelations?.Search(question.Question, token) ?? AnswerAmounts.Note(QualifyUnansweredPassages(await ProductDocumentSearchAsync(question.Question, token)));
        else
        {
            var mode = _embeddings is null || _sourcePages?.LexicalOnly == true ? "lexical" : "hybrid";
            result = QualifyUnansweredPassages(await SearchWithSourcePagesAsync(new SearchInput(question.Question, mode, null) { ProductSupport = true }, token));
        }
        return Judge(question, answer, result);
    }

    internal static QualityMeasure Judge(QualityQuestionContent question, bool answer, SearchResult result)
    {
        var citations = result.Citations.ToList();
        if (result.SourcePage?.Citation is { } card && citations.All(c => c.Id != card.Id)) citations.Add(card);
        var found = citations.Select(c => c.UnitPath).Distinct(StringComparer.Ordinal).ToList();
        if (answer && result.Reason == "InferenceUnavailable") return new(QualityStore.Unmeasured, "El modelo no respondió.", null, found, EngineDown: true);
        var place = found.FindIndex(question.Documents.Contains); int? position = place < 0 ? null : place + 1;
        QualityMeasure Bad(string reason) => new(QualityStore.Wrong, reason, position, found);
        QualityMeasure Good(string reason) => new(QualityStore.Right, reason, position, found);

        if (!answer)
        {
            if (citations.Count == 0) return Bad("No encontró ningún pasaje.");
            if (question.Documents.Count > 0 && position is null) return Bad("No encontró el documento esperado.");
            var passages = string.Join('\n', citations.Where(c => question.Documents.Count == 0 || question.Documents.Contains(c.UnitPath)).Select(c => c.Text));
            return Missing(passages) is { } absent ? Bad($"Los pasajes no dicen {absent}.")
                : Good(position switch { null => "Los pasajes dicen lo esperado.", 1 => "El documento esperado sale el primero.", _ => $"El documento esperado sale el {position}.º de {found.Count}." });
        }
        var answered = !string.IsNullOrWhiteSpace(result.Answer);
        if (!question.Answerable) return answered ? Bad("Respondió, y los documentos no tienen la respuesta.") : Good("No respondió, como debe ser.");
        if (!answered) return Bad(position is null ? "No respondió ni encontró el documento esperado." : "Encontró el documento, pero no respondió.");
        if (question.Documents.Count > 0)
        {
            // Lo que sostiene la respuesta: las citas de sus afirmaciones o, si no las separa, todas.
            var used = result.Claims is { Count: > 0 } claims ? citations.Where(c => claims.Any(claim => claim.EvidenceId == c.Id)).ToList() : citations;
            if (!used.Any(c => question.Documents.Contains(c.UnitPath))) return Bad("Respondió con otro documento: " + string.Join(", ", used.Select(c => c.UnitPath).Distinct(StringComparer.Ordinal).Take(3)) + ".");
        }
        return Missing(result.Answer!) is { } lacks ? Bad($"La respuesta no dice {lacks}.") : Good("Respuesta correcta.");

        string? Missing(string text)
        {
            var lacking = question.Texts.Where(t => !DocumentReviewText.Says(text, t)).Select(t => $"«{t}»").ToList();
            return lacking.Count == 0 ? null : string.Join(" ni ", lacking);
        }
    }

    /// <summary>
    /// Busca en la biblioteca lo que una persona debería mirar: carpeta sin publicar, documentos sin texto, vencidos o casi
    /// repetidos, y correcciones del equipo que siguen esperando. Solo avisa; no retira ni cambia ningún documento.
    /// </summary>
    public QualityReviewResult ReviewDocuments(TeamMemoryStore? memory, DateTimeOffset now, Action<LibraryUpkeepProgress> progress, CancellationToken token)
    {
        var findings = new List<QualityFinding>(); var kinds = new List<string>(); var problems = new List<string>();
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        void Add(string kind, IEnumerable<QualityFinding> found)
        {
            var all = found.ToList(); kinds.Add(kind); findings.AddRange(all.Take(FindingsPerKind));
            if (all.Count > FindingsPerKind) problems.Add($"Hay {all.Count} avisos del mismo tipo; se guardan {FindingsPerKind}. Al resolver esos aparecerán los demás.");
        }
        static string Names(List<string> paths) => string.Join(", ", paths.Take(NamesInDetail)) + (paths.Count > NamesInDetail ? $" y {paths.Count - NamesInDetail} más" : "");
        static string Date(DateOnly date) => date.ToString("d 'de' MMMM 'de' yyyy", Spanish);

        // La carpeta contra lo publicado.
        progress(new("carpeta", 0, 0));
        if (ProductManageable)
        {
            // Sin el plan de publicación: ese se detiene si falta un archivo, y aquí es justo lo que hay que contar.
            try
            {
                var files = _workspace.PreviewDocumentSource(_library!, _librarySource, token, indexedWhenNew: true).ToDictionary(f => f.Path, f => f.Sha256, StringComparer.Ordinal);
                var retired = _workspace.DocumentMaintenance(_library!, _librarySource).Maintenance?.Documents.Values.Where(d => d.Retired).Select(d => d.Path).ToHashSet(StringComparer.Ordinal) ?? [];
                var published = _workspace.GetDocumentLibraryAdministration(_library!)?.Documents.ToDictionary(d => d.Document.Path, d => d.Document.Sha256, StringComparer.Ordinal) ?? [];
                var added = files.Keys.Where(path => !published.ContainsKey(path) && !retired.Contains(path)).Order(StringComparer.Ordinal).ToList();
                var changed = files.Where(f => published.TryGetValue(f.Key, out var sha) && sha != f.Value).Select(f => f.Key).Order(StringComparer.Ordinal).ToList();
                var gone = published.Keys.Where(path => !files.ContainsKey(path)).Order(StringComparer.Ordinal).ToList(); var parts = new List<string>();
                if (added.Count > 0) parts.Add((added.Count == 1 ? "1 archivo nuevo: " : added.Count + " archivos nuevos: ") + Names(added));
                if (changed.Count > 0) parts.Add((changed.Count == 1 ? "1 archivo cambiado: " : changed.Count + " archivos cambiados: ") + Names(changed));
                if (gone.Count > 0) parts.Add((gone.Count == 1 ? "1 documento publicado que ya no está en la carpeta: " : gone.Count + " documentos publicados que ya no están en la carpeta: ") + Names(gone));
                Add("sin-publicar", parts.Count == 0 ? [] : [new("sin-publicar", "sin-publicar", null, string.Join(". ", parts) + ". Hasta publicar, RAG responde con lo anterior.",
                    Wire.Id(Wire.Encode(added), Wire.Encode(changed.Select(path => new[] { path, files[path] })), Wire.Encode(gone)), [])]);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException) { problems.Add("No se pudo comparar la carpeta con lo publicado: " + ex.Message); }
        }

        var facts = _workspace.ReviewLibraryTexts(_library!, progress, token);
        QualityFinding About(string kind, LibraryTextFact fact, string detail, string extra = "") => new(kind + ":" + fact.Document.ResourceId, kind, fact.Document.Path, detail, Wire.Id(fact.Document.Sha256, extra), []);
        Add("ilegible", facts.Where(f => f.Unreadable is not null).Select(f => About("ilegible", f, Workspace.LibraryUnreadableReason(f.Unreadable!) + " No aparece en ninguna respuesta.", f.Unreadable!)));
        Add("vigencia", facts.Where(f => f.Expires <= today.AddDays(SoonDays)).OrderBy(f => f.Expires).Select(f =>
        {
            var past = f.Expires < today; var page = f.Page is { } number ? $" (página {number})" : "";
            return About("vigencia", f, past ? $"Dice que vale hasta el {Date(f.Expires!.Value)}{page}, y RAG sigue respondiendo con él." : $"Dice que vale hasta el {Date(f.Expires!.Value)}{page}.",
                f.Expires!.Value.ToString("O", CultureInfo.InvariantCulture) + (past ? "" : " pronto"));
        }));

        progress(new("parecidos", 0, 0));
        Add("repetido", DocumentReviewText.Similar(facts, SimilarShare).OrderByDescending(g => g.Resemblance).Select(group =>
        {
            token.ThrowIfCancellationRequested();
            var dated = group.Documents.Select(d => (d.Path, Changed: FolderDate(d.Path))).OrderByDescending(d => d.Changed).ThenBy(d => d.Path, StringComparer.Ordinal).ToList();
            // La fecha solo distingue si todos la tienen y la primera es única.
            var newest = dated.All(d => d.Changed is not null) && dated[0].Changed > dated[1].Changed ? dated[0].Changed : null;
            var alike = group.Identical ? "Son el mismo archivo con otro nombre." : $"Dicen casi lo mismo: comparten al menos el {Math.Floor(group.Resemblance * 100).ToString("0", Spanish)} % del texto.";
            return new QualityFinding("repetido:" + Wire.Id([.. group.Documents.Select(d => d.ResourceId).Order(StringComparer.Ordinal)]), "repetido", dated[0].Path,
                alike + (newest is { } date ? $" El modificado más tarde es «{dated[0].Path}», el {Date(DateOnly.FromDateTime(date.ToLocalTime()))}." : "")
                    + (group.Identical ? "" : " Si alguno es una versión vieja, retíralo: puede salir en las respuestas."),
                Wire.Id([.. group.Documents.Select(d => d.Sha256).Order(StringComparer.Ordinal)]), [.. dated.Skip(1).Select(d => d.Path)]);
        }));

        if (memory is not null)
        {
            progress(new("correcciones", 0, 0));
            static string Short(string? text) => text is null ? "" : text.Length <= 120 ? text : text[..119] + "…";
            Add("correccion", memory.PendingCorrections().Where(e => (now - e.CreatedUtc).TotalDays >= StaleCorrectionDays).Select(e => new QualityFinding("correccion:" + e.Id, "correccion", e.Content.CorrectedDocument,
                $"Dice «{Short(e.Content.Says)}» y debe decir «{Short(e.Content.ShouldSay)}». El equipo lo anotó el {Date(DateOnly.FromDateTime(e.CreatedUtc.LocalDateTime))} y el documento publicado sigue igual.",
                Wire.Id(e.Id, e.Revision.ToString(CultureInfo.InvariantCulture)), [e.Id])));
        }
        return new(findings, kinds, problems, facts.Count);
    }

    /// <summary>Cuándo cambió por última vez el archivo en la carpeta de documentos.</summary>
    private DateTime? FolderDate(string path)
    {
        if (_librarySource is null || !Paths.SafeRelative(path)) return null;
        try { return new FileInfo(Path.Combine(_librarySource, path)) is { Exists: true } file ? file.LastWriteTimeUtc : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
