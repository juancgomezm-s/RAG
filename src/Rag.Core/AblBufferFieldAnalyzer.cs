using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Extrae usos textuales literales de BUFFER-FIELD/BUFFER-VALUE; no evalúa handles ni valores.</summary>
internal static class AblBufferFieldAnalyzer
{
    private sealed record Statement(int Start, int End, EvidenceLocation Location);
    private sealed record RawAccess(AblBufferFieldAccess Value, string? Branch, long? GuardOffset, AblBufferFieldAnchor? BranchMarker);
    private sealed record Candidate(string Status, string? Buffer, AblBufferFieldAnchor? Include, AblBufferFieldAnchor? Declaration,
        List<AblBufferFieldAnchor> Alternatives);

    private static bool Is(T? token, string value) => token?.Kind == "word" && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
    private static bool Name(T? token) => token?.Kind == "word" && token.Value.Length is > 0 and <= 512
        && (char.IsLetter(token.Value[0]) || token.Value[0] == '_')
        && token.Value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');

    internal static AblBufferFieldDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure,
        CancellationToken cancellation)
    {
        var limits = new AblBufferFieldLimits(); limits.Validate();
        var diagnostics = new List<AblDiagnostic>();
        var accesses = new List<AblBufferFieldAccess>();
        var complete = false;
        if (unit.State != EntryState.Incluida || unit.IsDirectory || Path.GetExtension(unit.Path).ToLowerInvariant() is not (".p" or ".w" or ".cls")
            || structure.SnapshotId != snapshot.Id || structure.ProfileId != snapshot.Profile.Fingerprint || structure.UnitPath != unit.Path
            || !string.Equals(structure.SourceSha256, unit.Sha256, StringComparison.OrdinalIgnoreCase)
            || structure.AdapterVersion is not (AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version))
            return new(false, accesses, [new("BUFFER_FIELD_STRUCTURE_MISMATCH", "Se requiere una unidad ABL incluida y su estructura v2 fijada.")], structure.Analysis.TextLimits, limits);

        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, structure.Analysis.TextLimits, cancellation,
            (tokens, locate, lexed) =>
            {
                complete = lexed && structure.Analysis.Complete;
                var raw = new List<RawAccess>();
                var tokenArray = tokens as T[] ?? tokens.ToArray();
                var routines = structure.Analysis.Routines.Where(r => r.Body is not null
                    && (r.Kind is AblRoutineKind.Method or AblRoutineKind.Constructor or AblRoutineKind.Procedure or AblRoutineKind.Function))
                    .OrderBy(r => r.Header.ByteOffset).ToList();
                var statementsSeen = 0;
                var includeTargets = new List<(string Target, AblBufferFieldAnchor Anchor)>();
                if (tokenArray.Any(t => t.Kind == "directive"))
                    diagnostics.Add(new("BUFFER_FIELD_INCLUDE_CONTEXT_UNKNOWN", "Directivas presentes; no se seleccionan includes ni declaraciones condicionales para candidatos."));
                else
                    FindLiteralIncludes(tokenArray, locate, unit.Path, includeTargets, diagnostics, cancellation);

                // Receiver provenance is kept local to the declaring routine and never resolves buffer identity.
                foreach (var routine in routines)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var body = routine.Body!;
                    var scopeTokens = tokenArray.Select((token, index) => (token, index, location: locate(token.Start, token.End)))
                        .Where(x => x.location.ByteOffset >= body.ByteOffset && x.location.ByteOffset < body.ByteOffset + body.ByteLength)
                        .Select(x => x.index).ToList();
                    if (scopeTokens.Count == 0) continue;
                    var statements = SplitStatements(tokenArray, scopeTokens, locate, cancellation, ref statementsSeen, limits.MaxStatements, diagnostics);
                    var receiverSources = new Dictionary<string, AblBufferFieldAnchor>(StringComparer.OrdinalIgnoreCase);

                    EvidenceLocation? activeGuard = null;
                    long? activeGuardOffset = null;
                    EvidenceLocation? lastGuard = null;
                    long? lastGuardOffset = null;
                    string? activeGuardBranch = null;
                    var guardStack = new Stack<(EvidenceLocation? Guard, long? Offset)>();
                    for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
                    {
                        var statement = statements[statementIndex];
                        cancellation.ThrowIfCancellationRequested();
                        if (statement.End <= statement.Start) continue;
                        var start = statement.Start; var end = statement.End;
                        var ifIndex = Is(tokenArray[start], "IF") ? start : -1;
                        var thenIndex = ifIndex >= 0 ? Enumerable.Range(ifIndex + 1, end - ifIndex - 1).FirstOrDefault(i => Is(tokenArray[i], "THEN"), -1) : -1;
                        var isElse = Is(tokenArray[start], "ELSE");
                        var isEndDo = Is(tokenArray[start], "END")
                            && (end - start == 1 || end - start > 1 && Is(tokenArray[start + 1], "DO"));
                        var directIf = ifIndex >= 0 && thenIndex >= 0
                            && !Enumerable.Range(thenIndex + 1, Math.Max(0, end - thenIndex - 1)).Any(i => Is(tokenArray[i], "DO"));
                        var branchMarker = isElse ? new AblBufferFieldAnchor(unit.Path, locate(tokenArray[start].Start, tokenArray[start].End), "ElseBranch") : null;
                        if (lastGuard is not null && guardStack.Count == 0 && !isElse && ifIndex < 0 && !isEndDo)
                        { lastGuard = null; lastGuardOffset = null; }
                        if (isElse)
                        {
                            activeGuard = lastGuard; activeGuardOffset = lastGuardOffset; activeGuardBranch = "Else";
                            if (Enumerable.Range(start + 1, end - start - 1).Any(i => Is(tokenArray[i], "DO")))
                                guardStack.Push((activeGuard, activeGuardOffset));
                        }
                        else if (ifIndex >= 0 && thenIndex >= 0)
                        {
                            var guard = locate(tokenArray[ifIndex].Start, tokenArray[thenIndex].End);
                            activeGuard = guard; activeGuardOffset = guard.ByteOffset; lastGuard = guard;
                            lastGuardOffset = guard.ByteOffset; activeGuardBranch = "Then";
                            if (Enumerable.Range(thenIndex + 1, Math.Max(0, end - thenIndex - 1)).Any(i => Is(tokenArray[i], "DO")))
                                guardStack.Push((activeGuard, activeGuardOffset));
                        }
                        else if (isEndDo && guardStack.Count > 0)
                        {
                            guardStack.Pop();
                            (activeGuard, activeGuardOffset) = guardStack.Count > 0 ? guardStack.Peek() : (null, null);
                            activeGuardBranch = null;
                        }

                        var lookup = Is(tokenArray[start], "FIND") || Is(tokenArray[start], "FOR")
                            ? new AblBufferFieldAnchor(unit.Path, statement.Location, "Lookup") : null;
                        for (var i = start; i + 6 < end; i++)
                        {
                            if (!Name(tokenArray[i]) || tokenArray[i + 1].Kind != ":" || !Is(tokenArray[i + 2], "BUFFER-FIELD")) continue;
                            if (i + 7 >= end || tokenArray[i + 3].Kind != "(" || tokenArray[i + 4].Kind != "string"
                                || !tokenArray[i + 4].Literal || tokenArray[i + 5].Kind != ")" || tokenArray[i + 6].Kind != ":"
                                || !Is(tokenArray[i + 7], "BUFFER-VALUE"))
                            {
                                diagnostics.Add(new("BUFFER_FIELD_FORM_UNKNOWN", "BUFFER-FIELD/BUFFER-VALUE dinámico o fuera de la forma literal admitida.", locate(tokenArray[i].Start, tokenArray[Math.Min(end - 1, i + 3)].End)));
                                complete = false; continue;
                            }
                            var literal = tokenArray[i + 4];
                            if (literal.Value.Length is 0 or > 512 || literal.Value.Any(char.IsControl))
                            { diagnostics.Add(new("BUFFER_FIELD_NAME_UNSUPPORTED", "Nombre de campo literal fuera del subconjunto.", locate(literal.Start, literal.End))); complete = false; continue; }
                            var valueEndIndex = i + 7;
                            if (valueEndIndex + 2 < end && tokenArray[valueEndIndex + 1].Kind == "("
                                && tokenArray[valueEndIndex + 2].Kind == ")") valueEndIndex += 2;
                            else if (valueEndIndex + 1 < end && tokenArray[valueEndIndex + 1].Kind == "(")
                            { diagnostics.Add(new("BUFFER_FIELD_VALUE_ARGUMENTS_UNKNOWN", "BUFFER-VALUE con argumentos no se modela.", locate(tokenArray[i].Start, tokenArray[valueEndIndex + 1].End))); complete = false; continue; }
                            var valueEnd = tokenArray[valueEndIndex].End;
                            var accessLocation = locate(tokenArray[i].Start, valueEnd);
                            var assignmentStart = Enumerable.Range(start, end - start).FirstOrDefault(x => Is(tokenArray[x], "ASSIGN"), -1);
                            var assignmentEquals = assignmentStart < 0 ? -1 : Enumerable.Range(assignmentStart + 1, end - assignmentStart - 1)
                                .FirstOrDefault(x => tokenArray[x].Kind == "=", -1);
                            var implicitLeftHandSide = assignmentStart < 0
                                && (i == start || thenIndex >= 0 && i == thenIndex + 1 || isElse && i == start + 1)
                                && valueEndIndex + 1 < end && tokenArray[valueEndIndex + 1].Kind == "=";
                            if (implicitLeftHandSide) assignmentEquals = valueEndIndex + 1;
                            var write = assignmentEquals >= 0 && valueEndIndex < assignmentEquals;
                            var op = write ? "Write" : "Read";
                            var assignment = write ? new AblBufferFieldAnchor(unit.Path, statement.Location, "Assignment") : null;
                            AblBufferFieldAnchor? read = null;
                            if (!write) read = new(unit.Path, accessLocation, "Read");
                            else if (assignmentEquals + 1 < end)
                            {
                                var rhsEnd = end;
                                while (rhsEnd > assignmentEquals + 1 && tokenArray[rhsEnd - 1].Kind is "." or ":") rhsEnd--;
                                if (rhsEnd > assignmentEquals + 1)
                                    read = new(unit.Path, locate(tokenArray[assignmentEquals + 1].Start, tokenArray[rhsEnd - 1].End), "AssignmentRead");
                            }
                            var guardAnchor = activeGuard is { } guardLoc
                                ? new AblBufferFieldAnchor(unit.Path, guardLoc, activeGuardBranch == "Else" ? "GuardElse" : "GuardThen") : null;
                            var accessAnchor = new AblBufferFieldAnchor(unit.Path, accessLocation, "Access");
                            var receiverAnchor = new AblBufferFieldAnchor(unit.Path, locate(tokenArray[i].Start, tokenArray[i].End), "Receiver");
                            var candidate = FindCandidate(snapshot, unit, literal.Value, includeTargets, structure.Analysis.TextLimits,
                                limits, cancellation, diagnostics);
                            var value = new AblBufferFieldAccess(routine.Id, routine.Name, tokenArray[i].Value, literal.Value, op,
                                accessAnchor, assignment, read, guardAnchor, lookup, receiverAnchor,
                                receiverSources.GetValueOrDefault(tokenArray[i].Value), candidate.Buffer, candidate.Status,
                                candidate.Include, candidate.Declaration, candidate.Alternatives);
                            raw.Add(new(value, activeGuardBranch, activeGuardOffset, branchMarker));
                            i += 7;
                        }

                        if (isElse && !Enumerable.Range(start + 1, end - start - 1).Any(i => Is(tokenArray[i], "DO")))
                        {
                            (activeGuard, activeGuardOffset) = guardStack.Count > 0 ? guardStack.Peek() : (null, null);
                            activeGuardBranch = null;
                        }
                        if (directIf)
                        {
                            (activeGuard, activeGuardOffset) = guardStack.Count > 0 ? guardStack.Peek() : (null, null);
                            activeGuardBranch = null;
                        }
                        if (directIf && (statementIndex + 1 >= statements.Count
                            || !Is(tokenArray[statements[statementIndex + 1].Start], "ELSE")))
                        { lastGuard = null; lastGuardOffset = null; }
                        if (isElse) { lastGuard = null; lastGuardOffset = null; }

                        var target = thenIndex >= 0 ? thenIndex + 1 : isElse ? start + 1 : start;
                        if (target < end && Is(tokenArray[target], "ASSIGN")) target++;
                        if (target + 2 < end && Name(tokenArray[target]) && tokenArray[target + 1].Kind == "=")
                        {
                            var receiverName = tokenArray[target].Value;
                            receiverSources.Remove(receiverName);
                            if (target + 7 < end && Name(tokenArray[target + 2]) && tokenArray[target + 3].Kind == ":"
                                && Is(tokenArray[target + 4], "GET-BUFFER-HANDLE") && tokenArray[target + 5].Kind == "("
                                && tokenArray[target + 6].Kind == "word" && tokenArray[target + 6].Value.All(char.IsAsciiDigit)
                                && tokenArray[target + 7].Kind == ")")
                                receiverSources[receiverName] = new(unit.Path, locate(tokenArray[target + 2].Start, tokenArray[target + 7].End),
                                    "ReceiverSource");
                        }
                    }
                }

                if (raw.Count > limits.MaxAccesses)
                { diagnostics.Add(new("BUFFER_FIELD_ACCESS_BUDGET", "Se agotó el presupuesto de accesos BUFFER-FIELD.")); complete = false; raw = raw.Take(limits.MaxAccesses).ToList(); }
                foreach (var item in raw)
                {
                    var alternatives = raw.Where(other => other.Value.RoutineId == item.Value.RoutineId
                            && other.Value.FieldName.Equals(item.Value.FieldName, StringComparison.OrdinalIgnoreCase)
                            && other.GuardOffset == item.GuardOffset && item.GuardOffset is not null
                            && other.Branch is not null && item.Branch is not null && other.Branch != item.Branch)
                        .Select(other => other.Value.Assignment ?? other.Value.Read ?? other.Value.Access)
                        .Concat(item.BranchMarker is { } marker ? new[] { marker } : Array.Empty<AblBufferFieldAnchor>())
                        .Distinct().ToList();
                    accesses.Add(item.Value with { Alternatives = alternatives });
                }
                complete &= lexed && structure.Analysis.Complete && statementsSeen <= limits.MaxStatements
                    && !diagnostics.Any(d => d.Code is "BUFFER_FIELD_STATEMENT_BUDGET" or "BUFFER_FIELD_UNTERMINATED_STATEMENT");
            });
        complete &= lexical.Complete;
        diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "SOURCE_CHANGED" or "SOURCE_LINK" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM" or "LEXICAL_INCOMPLETE"));
        if (lexical.Tokens == 0) complete = false;
        diagnostics.Add(new("BUFFER_FIELD_RUNTIME_UNKNOWN", "El origen textual del handle conserva la expresión anterior. El objeto y el registro efectivos permanecen desconocidos."));
        return new(complete, accesses, diagnostics, structure.Analysis.TextLimits, limits);
    }

    private static List<Statement> SplitStatements(T[] tokens, List<int> indices, Func<int, int, EvidenceLocation> locate,
        CancellationToken cancellation, ref int count, int budget, List<AblDiagnostic> diagnostics)
    {
        var result = new List<Statement>();
        if (indices.Count == 0) return result;
        var start = indices[0]; var parens = 0;
        for (var p = 0; p < indices.Count; p++)
        {
            cancellation.ThrowIfCancellationRequested();
            var i = indices[p]; var token = tokens[i];
            parens += token.Kind == "(" ? 1 : token.Kind == ")" ? -1 : 0;
            var conditionalColon = token.Kind == ":" && parens == 0 && p > 0
                && (Is(tokens[start], "IF") || Is(tokens[start], "ELSE"))
                && Enumerable.Range(start, i - start).Any(x => Is(tokens[x], "DO"));
            if (parens == 0 && (token.Kind == "." || conditionalColon))
            {
                if (i > start)
                {
                    if (++count > budget) { diagnostics.Add(new("BUFFER_FIELD_STATEMENT_BUDGET", "Se agotó el presupuesto de sentencias BUFFER-FIELD.", locate(tokens[start].Start, token.End))); return result; }
                    result.Add(new(start, i, locate(tokens[start].Start, tokens[i - 1].End)));
                }
                start = p + 1 < indices.Count ? indices[p + 1] : i + 1;
            }
        }
        if (start <= indices[^1])
        {
            count++;
            result.Add(new(start, indices[^1] + 1, locate(tokens[start].Start, tokens[indices[^1]].End)));
            diagnostics.Add(new("BUFFER_FIELD_UNTERMINATED_STATEMENT", "La última sentencia del cuerpo carece de terminador visible.", result[^1].Location));
        }
        return result;
    }

    private static void FindLiteralIncludes(T[] tokens, Func<int, int, EvidenceLocation> locate, string unitPath,
        List<(string Target, AblBufferFieldAnchor Anchor)> found, List<AblDiagnostic> diagnostics, CancellationToken cancellation)
    {
        for (var i = 0; i + 2 < tokens.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (tokens[i].Kind != "{" || tokens[i + 1].Kind is not ("word" or "string") || !tokens[i + 1].Literal || tokens[i + 2].Kind != "}") continue;
            var target = tokens[i + 1].Value.Replace('\\', '/');
            if (!target.EndsWith(".i", StringComparison.OrdinalIgnoreCase) || target.Contains('{') || target.Contains('}') || target.Contains('&')) continue;
            found.Add((target, new(unitPath, locate(tokens[i].Start, tokens[i + 2].End), "CandidateInclude")));
        }
    }

    private static Candidate FindCandidate(Snapshot snapshot, InventoryEntry unit, string field, List<(string Target, AblBufferFieldAnchor Anchor)> includes,
        AblLimits textLimits, AblBufferFieldLimits limits, CancellationToken cancellation, List<AblDiagnostic> diagnostics)
    {
        var literalInclude = includes.Count == 1 ? includes[0].Anchor : null;
        var proPathEntries = snapshot.Profile.ProPath;
        var profileDefines = snapshot.Profile.Defines;
        if (proPathEntries is null || profileDefines is null)
            return new("NotEstablished", null, literalInclude, null,
                includes.Count > 1 ? includes.Select(i => i.Anchor with { Kind = "AlternativeInclude" }).ToList() : []);
        var matching = new List<(InventoryEntry Entry, AblBufferFieldAnchor Include)>();
        foreach (var include in includes)
        {
            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var target = include.Target.Replace('/', Path.DirectorySeparatorChar);
            var sourceDirectory = Path.GetDirectoryName(unit.Path.Replace('/', Path.DirectorySeparatorChar)) ?? "";
            Add(Path.Combine(sourceDirectory, target));
            foreach (var proPath in proPathEntries) Add(Path.Combine(proPath.Replace('/', Path.DirectorySeparatorChar), target));
            foreach (var path in candidates)
            {
                var entry = snapshot.Entries.SingleOrDefault(e => !e.IsDirectory && e.State == EntryState.Incluida
                    && string.Equals(e.Path.Replace('\\', '/'), path.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
                if (entry is not null) matching.Add((entry, include.Anchor));
            }
            void Add(string path)
            {
                if (!Paths.SafeRelative(path.Replace('\\', '/'))) return;
                var normalized = Path.GetFullPath(Path.Combine(snapshot.Root, path)).Substring(snapshot.Root.TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace('\\', '/');
                if (Paths.SafeRelative(normalized)) candidates.Add(normalized);
            }
        }
        matching = matching.GroupBy(x => (x.Entry.Path, x.Include.Location)).Select(g => g.First()).ToList();
        var verified = new List<(InventoryEntry Entry, AblBufferFieldAnchor Include, string TableName, EvidenceLocation Table, EvidenceLocation Field)>();
        foreach (var selected in matching)
        {
            cancellation.ThrowIfCancellationRequested();
            if (selected.Entry.Bytes is null || selected.Entry.Bytes.Value > limits.MaxIncludeBytes) continue;
            var found = new List<(string TableName, EvidenceLocation Table, EvidenceLocation Field)>();
            var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, selected.Entry, textLimits, cancellation, (tokens, locate, lexed) =>
            {
                if (!lexed || tokens.Any(t => t.Kind == "directive")) return;
                for (var i = 0; i + 2 < tokens.Count; i++)
                {
                    if (!Is(tokens[i], "DEFINE") || !Is(tokens[i + 1], "TEMP-TABLE") || !Name(tokens[i + 2])) continue;
                    var finish = i + 3;
                    while (finish < tokens.Count && tokens[finish].Kind != ".") finish++;
                    if (finish >= tokens.Count) { diagnostics.Add(new("BUFFER_FIELD_TABLE_DECLARATION_INCOMPLETE", "Declaración TEMP-TABLE sin terminador; no se usa como candidato.", locate(tokens[i].Start, tokens[i + 2].End))); return; }
                    for (var f = i + 3; f + 1 < finish; f++)
                        if (Is(tokens[f], "FIELD") && Is(tokens[f + 1], field))
                        {
                            found.Add((tokens[i + 2].Value, locate(tokens[i].Start, tokens[i + 2].End),
                                locate(tokens[f].Start, f + 2 < finish ? tokens[f + 2].End : tokens[f + 1].End)));
                            break;
                        }
                    i = finish;
                }
            });
            if (lexical.Complete)
                verified.AddRange(found.Select(item => (selected.Entry, selected.Include, item.TableName, item.Table, item.Field)));
        }
        if (verified.Count == 1)
        {
            var selected = verified[0];
            return new("DeclaredInResolvedInclude", selected.TableName, selected.Include,
                new(selected.Entry.Path, selected.Field, "CandidateField"), [new(selected.Entry.Path, selected.Table, "CandidateDeclaration")]);
        }
        if (verified.Count > 1)
            return new("AmbiguousIncludeOrDeclaration", null, null, null,
                verified.Select(x => new AblBufferFieldAnchor(x.Entry.Path, x.Field, "AlternativeCandidateField")).ToList());
        return new("NotEstablished", null, matching.Count == 1 ? matching[0].Include : literalInclude, null,
            includes.Count > 1 ? includes.Select(i => i.Anchor with { Kind = "AlternativeInclude" }).ToList() : []);
    }
}
