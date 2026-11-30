using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Extrae asignaciones léxicas receiver:member = RHS sin resolver handles, propiedades ni valores.</summary>
internal static class AblMemberAssignmentAnalyzer
{
    // Receiver is the opaque prefix of a bounded 2..16 identifier colon-chain;
    // no segment is resolved to a handle, property, dispatch target, or runtime object.
    internal const string Version = "abl-member-assignment/1";
    internal const string ExtractKind = "abl.member-assignment.v1";
    internal const string MapKind = "abl.member-assignment-map.v1";

    internal static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".p" or ".w" or ".i" or ".cls";

    internal static IEnumerable<(string Key, EvidenceLocation Location)> EvidenceItems(AblMemberAssignment assignment)
    {
        yield return ($"member-assignment:{assignment.Id}:statement", assignment.Statement);
        yield return ($"member-assignment:{assignment.Id}:lhs", assignment.Lhs);
        yield return ($"member-assignment:{assignment.Id}:operator", assignment.Operator);
        yield return ($"member-assignment:{assignment.Id}:rhs", assignment.Rhs);
    }

    private static bool Is(T token, string value) => token.Kind == "word"
        && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);

    private static bool IdentifierSyntax(T token) => token.Kind == "word" && token.Value.Length > 0
        && (char.IsLetter(token.Value[0]) || token.Value[0] == '_')
        && token.Value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');

    internal static AblMemberAssignmentDraft Analyze(Snapshot snapshot, InventoryEntry unit,
        AblControlResult controlUnit, AblControlMap controlMap, AblMemberAssignmentLimits? limits = null,
        CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var textLimits = controlUnit.Analysis.TextLimits;
        var assignments = new List<AblMemberAssignment>();
        var skipped = new List<AblMemberAssignmentSkip>();
        var diagnostics = new List<AblDiagnostic>();
        bool Range(EvidenceLocation location) => unit.Bytes is { } bytes && location.ByteOffset >= 0
            && location.ByteLength > 0 && location.ByteOffset <= bytes - location.ByteLength;
        AblMemberAssignmentDraft Result(bool complete, int remaining = 0) => new(complete, Math.Max(0, remaining),
            assignments, skipped, diagnostics, textLimits, limits);

        cancellation.ThrowIfCancellationRequested();
        if (unit.State != EntryState.Incluida || unit.IsDirectory || !Supports(unit.Path)
            || !string.Equals(controlUnit.UnitPath, unit.Path, StringComparison.Ordinal)
            || !string.Equals(controlUnit.SourceSha256, unit.Sha256, StringComparison.OrdinalIgnoreCase)
            || controlUnit.AdapterVersion != AblControlAnalyzer.Version
            || controlMap.AdapterVersion != AblControlAnalyzer.Version
            || controlMap.SnapshotId != snapshot.Id || controlUnit.SnapshotId != snapshot.Id
            || controlMap.ProfileId != snapshot.Profile.Fingerprint || controlUnit.ProfileId != snapshot.Profile.Fingerprint
            || controlMap.Generation != controlUnit.Generation
            || !controlMap.UnitResultIds.Contains(controlUnit.Id, StringComparer.Ordinal))
        {
            diagnostics.Add(new("MEMBER_ASSIGNMENT_CONTROL_MISMATCH",
                "Se requiere Control v2 de la misma unidad/hash/snapshot/perfil/activación y su mapa exacto."));
            return Result(false);
        }

        var controlNodes = controlMap.Nodes.Where(n => n.UnitResultId == controlUnit.Id
                && n.Node.Kind == "Statement" && (n.Node.Symbol is "OPAQUE" or "ASSIGN"))
            .OrderBy(n => n.Node.Header?.ByteOffset ?? long.MaxValue).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
        if (!controlUnit.Analysis.Complete)
            diagnostics.Add(new("MEMBER_ASSIGNMENT_CONTROL_INCOMPLETE",
                "Control v2 está parcial; las asignaciones encontradas no se publican como mapa completo."));

        var complete = controlUnit.Analysis.Complete;
        var statementsExamined = 0;
        var lastToken = 0;
        var tokenCursor = 0;
        var stoppedForBudget = false;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation,
            (tokens, locate, lexed) =>
            {
                if (!lexed) complete = false;
                var tokenLocations = new EvidenceLocation[tokens.Count];
                for (var i = 0; i < tokens.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    tokenLocations[i] = locate(tokens[i].Start, tokens[i].End);
                }

                foreach (var node in controlNodes)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var statementLocation = node.Node.Header;
                    if (statementLocation is not { } statement || !Range(statement))
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "STATEMENT_RANGE_UNAVAILABLE", statementLocation));
                        continue;
                    }
                    if (++statementsExamined > limits.MaxStatements)
                    {
                        complete = false; stoppedForBudget = true;
                        diagnostics.Add(new("MEMBER_ASSIGNMENT_STATEMENT_BUDGET",
                            "Se agotó el presupuesto de sentencias miembro; no se afirma cobertura exhaustiva.", statement));
                        break;
                    }

                    // Control nodes and lexer tokens are both source ordered. Advance one cursor
                    // rather than rescanning every token for every statement (quadratic work).
                    while (tokenCursor < tokens.Count
                        && tokenLocations[tokenCursor].ByteOffset < statement.ByteOffset)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        tokenCursor++;
                    }
                    var tokenStart = tokenCursor;
                    var statementEnd = statement.ByteOffset + statement.ByteLength;
                    while (tokenCursor < tokens.Count
                        && tokenLocations[tokenCursor].ByteOffset + tokenLocations[tokenCursor].ByteLength <= statementEnd)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        tokenCursor++;
                    }
                    var tokenEnd = tokenCursor;
                    var indices = Enumerable.Range(tokenStart, tokenEnd - tokenStart).ToList();
                    if (indices.Count == 0)
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "STATEMENT_TOKENS_UNAVAILABLE", statement));
                        continue;
                    }
                    lastToken = Math.Max(lastToken, indices[^1] + 1);
                    var tokenList = indices.Select(i => tokens[i]).ToList();
                    var end = tokenList.Count;
                    if (end > 0 && tokenList[end - 1].Kind == ".") end--;
                    if (end == 0) continue;

                    var cursor = 0;
                    var explicitAssign = Is(tokenList[0], "ASSIGN");
                    if (explicitAssign) cursor++;
                    if (cursor >= end || !IdentifierSyntax(tokenList[cursor])) continue;
                    var segments = new List<string> { tokenList[cursor].Value };
                    var segmentCount = 1;
                    var tooManySegments = false;
                    var tooLongSegment = tokenList[cursor].Value.Length > 512;
                    var lhsEnd = cursor + 1;
                    while (lhsEnd + 1 < end && tokenList[lhsEnd].Kind == ":"
                        && IdentifierSyntax(tokenList[lhsEnd + 1]))
                    {
                        segmentCount++;
                        if (segmentCount <= 16) segments.Add(tokenList[lhsEnd + 1].Value);
                        else tooManySegments = true;
                        tooLongSegment |= tokenList[lhsEnd + 1].Value.Length > 512;
                        lhsEnd += 2;
                    }
                    if (segmentCount < 2)
                    {
                        var firstEquals = Enumerable.Range(cursor, end - cursor).FirstOrDefault(i => tokenList[i].Kind == "=", -1);
                        if (firstEquals >= 0)
                        {
                            var colonInFirstTarget = Enumerable.Range(cursor, firstEquals - cursor).Any(i => tokenList[i].Kind == ":");
                            var laterEquals = Enumerable.Range(firstEquals + 1, end - firstEquals - 1)
                                .FirstOrDefault(i => tokenList[i].Kind == "=", -1);
                            var colonInLaterTarget = laterEquals >= 0
                                && Enumerable.Range(firstEquals + 1, laterEquals - firstEquals - 1).Any(i => tokenList[i].Kind == ":");
                            if (colonInFirstTarget || (explicitAssign && colonInLaterTarget))
                            {
                                complete = false;
                                skipped.Add(new(node.Id, explicitAssign && colonInLaterTarget
                                    ? "MULTI_TARGET_FORM_UNSUPPORTED" : "LHS_FORM_UNSUPPORTED", statement));
                            }
                        }
                        continue;
                    }

                    var equalsAt = lhsEnd;
                    if (equalsAt >= end || tokenList[equalsAt].Kind != "=")
                    {
                        var laterEquals = Enumerable.Range(lhsEnd, end - lhsEnd).FirstOrDefault(i => tokenList[i].Kind == "=", -1);
                        if (laterEquals < 0) continue; // lectura/acceso/call, not an assignment
                        if (tokenList.Skip(cursor).Take(laterEquals - cursor).Any(t => Is(t, "BUFFER-FIELD") || Is(t, "BUFFER-VALUE")))
                        {
                            skipped.Add(new(node.Id, "BUFFER_FIELD_DELEGATED", statement));
                            continue;
                        }
                        complete = false;
                        skipped.Add(new(node.Id, "LHS_FORM_UNSUPPORTED", statement));
                        continue;
                    }

                    if (tooManySegments || tooLongSegment
                        || System.Text.Encoding.UTF8.GetByteCount(string.Join(":", segments.Take(segments.Count - 1))) > 8192)
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "LHS_CHAIN_BUDGET", statement));
                        continue;
                    }
                    if (segments.Any(s => s.Equals("BUFFER-FIELD", StringComparison.OrdinalIgnoreCase)
                        || s.Equals("BUFFER-VALUE", StringComparison.OrdinalIgnoreCase)))
                    {
                        skipped.Add(new(node.Id, "BUFFER_FIELD_DELEGATED", statement));
                        continue;
                    }
                    var receiver = string.Join(":", segments.Take(segments.Count - 1));
                    var member = segments[^1];
                    var rhsStart = equalsAt + 1;
                    if (rhsStart >= end)
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "RHS_EMPTY", statement));
                        continue;
                    }

                    var parens = 0; var brackets = 0; var braces = 0;
                    var topLevelComma = false; var topLevelEquals = false;
                    var malformedExpression = false; var trailingClause = false;
                    for (var i = rhsStart; i < end; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var token = tokenList[i];
                        if (token.Kind == "directive") malformedExpression = true;
                        if (token.Kind == "(") parens++;
                        else if (token.Kind == ")") parens--;
                        else if (token.Kind == "[") brackets++;
                        else if (token.Kind == "]") brackets--;
                        else if (token.Kind == "{") braces++;
                        else if (token.Kind == "}") braces--;
                        if (parens < 0 || brackets < 0 || braces < 0) malformedExpression = true;
                        if (parens == 0 && brackets == 0 && braces == 0)
                        {
                            if (token.Kind == ",") topLevelComma = true;
                            if (token.Kind == "=") topLevelEquals = true;
                            if (Is(token, "NO-ERROR")) trailingClause = true;
                        }
                    }
                    if (parens != 0 || brackets != 0 || braces != 0) malformedExpression = true;
                    if (topLevelComma)
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "MULTI_TARGET", statement));
                        continue;
                    }
                    if (topLevelEquals)
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "ASSIGNMENT_SHAPE_AMBIGUOUS", statement));
                        continue;
                    }
                    if (trailingClause || malformedExpression)
                    {
                        complete = false;
                        skipped.Add(new(node.Id, trailingClause ? "TRAILING_CLAUSE_UNSUPPORTED" : "RHS_FORM_UNKNOWN", statement));
                        continue;
                    }
                    if (assignments.Count >= limits.MaxAssignments)
                    {
                        complete = false; stoppedForBudget = true;
                        diagnostics.Add(new("MEMBER_ASSIGNMENT_ASSIGNMENT_BUDGET",
                            "Se agotó el presupuesto de asignaciones miembro; no se afirma cobertura exhaustiva.", statement));
                        skipped.Add(new(node.Id, "ASSIGNMENT_BUDGET", statement));
                        break;
                    }

                    var originalStart = indices[cursor];
                    var originalMember = indices[lhsEnd - 1];
                    var originalEquals = indices[equalsAt];
                    var originalRhsStart = indices[rhsStart];
                    var originalRhsEnd = indices[end - 1];
                    var lhs = locate(tokens[originalStart].Start, tokens[originalMember].End);
                    var op = locate(tokens[originalEquals].Start, tokens[originalEquals].End);
                    var rhs = locate(tokens[originalRhsStart].Start, tokens[originalRhsEnd].End);
                    if (!Range(lhs) || !Range(op) || !Range(rhs))
                    {
                        complete = false;
                        skipped.Add(new(node.Id, "EVIDENCE_RANGE_UNAVAILABLE", statement));
                        continue;
                    }
                    var id = Wire.Id("member-assignment", controlMap.Id, controlUnit.Id, node.Id,
                        lhs.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        lhs.ByteLength.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        rhs.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        rhs.ByteLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    assignments.Add(new(id, controlUnit.Id, node.Id, node.Node.ScopeId, receiver, member,
                        explicitAssign, statement, lhs, op, rhs));
                }
            });

        diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "SOURCE_LINK"
            or "SOURCE_IO" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM" or "LEXICAL_INCOMPLETE"));
        complete &= lexical.Complete;
        if (!lexical.Complete) diagnostics.Add(new("MEMBER_ASSIGNMENT_LEXICAL_INCOMPLETE",
            "El lexer no completó la unidad; no se afirma exhaustividad."));
        if (stoppedForBudget) complete = false;
        var remaining = stoppedForBudget ? Math.Max(0, lexical.Tokens - lastToken) : 0;
        return Result(complete, remaining);
    }
}
