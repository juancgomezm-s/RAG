using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

internal sealed record AblDeclaredClass(string Name, string? BaseName, EvidenceLocation Header, EvidenceLocation? BaseLocation);
internal sealed record AblSuperSite(string MethodName, string CallerRoutineId, EvidenceLocation Location);
internal sealed record AblObjectUnitDraft(bool Complete, AblDeclaredClass? Class, List<AblSuperSite> Sites, List<AblDiagnostic> Diagnostics);

/// <summary>Extracts explicit CLASS and SUPER syntax from the original bytes of a pinned structure unit.</summary>
internal static class AblObjectRelationAnalyzer
{
    internal static AblObjectUnitDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure, CancellationToken cancellation)
    {
        Wire.Require(Path.GetExtension(unit.Path).Equals(".cls", StringComparison.OrdinalIgnoreCase) && !unit.IsDirectory
            && unit.State == EntryState.Incluida && structure.SnapshotId == snapshot.Id && structure.ProfileId == snapshot.Profile.Fingerprint
            && structure.UnitPath == unit.Path && structure.SourceSha256 == unit.Sha256
            && structure.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version && structure.Analysis.Complete,
            "La unidad OO debe pertenecer al resultado estructural v2 completo y a la revisión fijada.");

        var diagnostics = new List<AblDiagnostic>();
        var sites = new List<AblSuperSite>();
        AblDeclaredClass? declaration = null;
        var complete = false;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, structure.Analysis.TextLimits, cancellation, (tokens, locate, lexed) =>
        {
            if (!lexed) return;
            var locations = tokens.Select(token => locate(token.Start, token.End)).ToArray();
            var starts = locations.Select(location => location.ByteOffset).ToArray();
            declaration = ReadClass(tokens, locate, starts, structure, diagnostics);
            if (declaration is null) return;

            // The lexer removes comments and tags quoted strings. Skip literal tokens inside unexpanded macros too.
            var macroTokens = new int[tokens.Count + 1];
            var closing = new int[tokens.Count];
            Array.Fill(closing, -1);
            var parentheses = new Stack<int>();
            var braceDepth = 0;
            for (var index = 0; index < tokens.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var kind = tokens[index].Kind;
                if (kind == "{") braceDepth++;
                var opaque = braceDepth > 0 || kind is "}" or "directive";
                macroTokens[index + 1] = macroTokens[index] + (opaque ? 1 : 0);
                if (kind == "}" && braceDepth > 0) braceDepth--;
                if (opaque) continue;
                if (kind == "(") parentheses.Push(index);
                else if (kind == ")" && parentheses.TryPop(out var open)) closing[open] = index;
            }

            foreach (var routine in structure.Analysis.Routines.Where(r =>
                r.Kind is AblRoutineKind.Method or AblRoutineKind.Constructor && r is { Closed: true, IsDefinition: true, Body: not null }))
            {
                cancellation.ThrowIfCancellationRequested();
                var body = routine.Body!;
                var bodyEnd = body.ByteOffset + body.ByteLength;
                var first = Array.BinarySearch(starts, body.ByteOffset);
                if (first < 0) first = ~first;
                for (var index = first; index + 3 < tokens.Count && starts[index] < bodyEnd; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (macroTokens[index + 4] != macroTokens[index] || !Is(tokens[index], "SUPER") || tokens[index + 1].Kind != ":"
                        || tokens[index + 2].Kind != "word" || !MemberName(tokens[index + 2].Value) || tokens[index + 3].Kind != "(")
                        continue;
                    var end = closing[index + 3];
                    if (end < 0 || locations[end].ByteOffset + locations[end].ByteLength > bodyEnd)
                    {
                        diagnostics.Add(new("OBJECT_SUPER_UNBALANCED", "La llamada SUPER no tiene un cierre delimitado dentro del cuerpo.", locations[index]));
                        continue;
                    }
                    if (macroTokens[end + 1] != macroTokens[index])
                    {
                        diagnostics.Add(new("OBJECT_SUPER_MACRO", "La llamada SUPER atraviesa una directiva o un include sin expandir.", locations[index]));
                        continue;
                    }
                    if (sites.Count >= structure.Analysis.Limits.MaxItems)
                    {
                        diagnostics.Add(new("OBJECT_SITE_BUDGET", "Se alcanzó el límite de sitios OO de la unidad.", locations[index]));
                        return;
                    }
                    sites.Add(new(tokens[index + 2].Value, routine.Id, locate(tokens[index].Start, tokens[end].End)));
                }
            }
            complete = diagnostics.Count == 0;
        });

        cancellation.ThrowIfCancellationRequested();
        if (!lexical.Complete)
        {
            diagnostics.Add(new("OBJECT_LEXICAL_UNAVAILABLE", "La lectura léxica no pudo verificar los bytes fijados de la unidad.", null));
            diagnostics.AddRange(lexical.Diagnostics);
        }
        return new(complete && lexical.Complete, declaration, sites, diagnostics);
    }

    private static AblDeclaredClass? ReadClass(IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate, long[] starts,
        AblStructureResult structure, List<AblDiagnostic> diagnostics)
    {
        var declarations = structure.Analysis.Diagnostics.Where(diagnostic =>
            diagnostic.Code == "STRUCT_CLASS_DECLARED" && diagnostic.Location is not null).ToArray();
        if (declarations.Length != 1)
        {
            diagnostics.Add(new("OBJECT_CLASS_UNCERTAIN", "La estructura no fija una única cabecera CLASS.", null));
            return null;
        }

        var pinned = declarations[0].Location!;
        var first = Array.BinarySearch(starts, pinned.ByteOffset);
        if (first >= 0 && Is(tokens[first], "CLASS"))
        {
            var headerEnd = pinned.ByteOffset + pinned.ByteLength;
            var last = first;
            while (last + 1 < tokens.Count && starts[last + 1] < headerEnd) last++;
            var header = tokens.Skip(first).Take(last - first + 1).ToArray();
            if (locate(header[0].Start, header[^1].End) == pinned
                && AblStructureAnalyzer.ClassHeaderError(header, out var baseName) is null)
            {
                var baseRange = baseName is null ? null : locate(header[3].Start, header[3].End);
                return new(header[1].Value, baseName, pinned, baseRange);
            }
        }
        diagnostics.Add(new("OBJECT_CLASS_SPAN_MISMATCH", "La cabecera CLASS no coincide con el rango estructural fijado.", pinned));
        return null;
    }

    private static bool Is(T? token, string word) => token?.Kind == "word" && token.Value.Equals(word, StringComparison.OrdinalIgnoreCase);
    private static bool MemberName(string name) => name.Length is > 0 and <= 1024 && (char.IsLetter(name[0]) || name[0] == '_')
        && name.All(character => char.IsLetterOrDigit(character) || character is '_' or '-');
}
