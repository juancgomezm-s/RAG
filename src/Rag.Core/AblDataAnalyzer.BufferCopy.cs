namespace Rag.Core;

public sealed partial class AblDataAnalyzer
{
    private sealed partial class Parser
    {
        private int _copyFieldCount;
        // Closed syntax; no execution or effective buffer identity is inferred.
        private void BufferCopy(int op, int end)
        {
            if (_statements.Count >= limits.MaxStatements) throw new Budget();
            var last = end;
            var flags = new List<string>();
            if (last > op && Is(tokens[last - 1], "NO-ERROR")) { flags.Add("NO-ERROR"); last--; }
            bool Record(int i) => i < last && tokens[i].Kind == "word" && Name(tokens[i].Value) && tokens[i].Value.Split('.').Length <= 2
                && !Keywords.Contains(tokens[i].Value) && !Flags.Contains(tokens[i].Value);
            var to = op + 2;
            string? mode = null;
            var fields = new List<AblBufferCopyField>();
            var valid = Record(op + 1);
            if (valid && to < last && (Is(tokens[to], "USING") || Is(tokens[to], "EXCEPT")))
            {
                mode = tokens[to++].Value.ToUpperInvariant();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (to < last && !Is(tokens[to], "TO"))
                {
                    var token = tokens[to];
                    if (fields.Count == 256 || token.Kind != "word" || !AblDynamicAnalyzer.Simple(token.Value)
                        || Keywords.Contains(token.Value) || Flags.Contains(token.Value) || Is(token, "EXCEPT")
                        || Is(token, "ASSIGN") || Is(token, "NO-LOBS") || !seen.Add(token.Value)) { valid = false; break; }
                    var span = Span(to, to + 1);
                    fields.Add(new(Id("copy-selector", span), token.Value, span)); to++;
                }
                valid &= fields.Count > 0;
            }
            var known = valid && to + 2 <= last && Is(tokens[to], "TO") && Record(to + 1);
            var assignments = new List<(int Start, int End)>();
            if (known && to + 2 != last)
            {
                known = Is(tokens[to + 2], "ASSIGN");
                var cursor = to + 3;
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (known && cursor < last)
                {
                    var start = cursor;
                    var target = tokens[cursor];
                    known = target.Kind == "word" && Name(target.Value)
                        && target.Value.StartsWith(tokens[to + 1].Value + ".", StringComparison.OrdinalIgnoreCase)
                        && target.Value.Split('.').Length == tokens[to + 1].Value.Split('.').Length + 1
                        && targets.Add(target.Value) && assignments.Count < 256
                        && cursor + 2 < last && tokens[cursor + 1].Kind == "=";
                    if (!known) break;
                    cursor += 2; var operand = true;
                    while (cursor < last)
                    {
                        if (!operand && cursor + 1 < last && tokens[cursor + 1].Kind == "=") break;
                        var t = tokens[cursor];
                        var literal = t.Kind == "string" && t.Literal && !t.Value.Contains('{') && !t.Value.Contains('}');
                        var nominal = t.Kind == "word" && !Keywords.Contains(t.Value) && !Flags.Contains(t.Value)
                            && (Name(t.Value) || decimal.TryParse(t.Value, System.Globalization.NumberStyles.AllowDecimalPoint,
                                System.Globalization.CultureInfo.InvariantCulture, out _));
                        if (operand ? !(literal || nominal) : t.Value is not ("+" or "-" or "*" or "/")) { known = false; break; }
                        operand = !operand; cursor++;
                    }
                    known &= !operand;
                    if (known) assignments.Add((start, cursor));
                }
                known &= assignments.Count > 0 && cursor == last;
            }
            // Validate the entire closed form and reserve its budget before emitting
            // either record endpoint or any assignment. No partial accepted prefix.
            var assignmentAccesses = assignments.Sum(a => 1 + tokens.Skip(a.Start + 2).Take(a.End - a.Start - 2)
                .Count(t => t.Kind == "word" && Name(t.Value) && !Keywords.Contains(t.Value) && !Flags.Contains(t.Value)));
            if (_statements.Count + 1 + (known ? assignments.Count : 0) > limits.MaxStatements
                || (long)_accesses.Count + _copyFieldCount + (known ? 2 + fields.Count + assignmentAccesses : 1) > limits.MaxAccesses) throw new Budget();
            var location = Span(op, known && assignments.Count > 0 ? to + 2 : end);
            var statement = new AblDataStatement(Id("data-statement:BufferCopy", location), "BufferCopy", Scope(location.ByteOffset), location, null, null, flags, !known)
            { CopySelection = known && mode is not null ? new(mode, fields) : null };
            _statements.Add(statement);
            if (known) _copyFieldCount += fields.Count;
            if (!known)
            {
                Access(statement, "Unknown", op, end);
                _diagnostics.Add(new("DATA_BUFFER_COPY_UNSUPPORTED", "BUFFER-COPY fuera de la forma nominal con selector literal simple; campos, modalidad y efectos no atribuidos.", location));
                return;
            }
            Access(statement, "ReadRecord", op + 1, op + 2, tokens[op + 1].Value);
            Access(statement, "WriteRecord", to + 1, to + 2, tokens[to + 1].Value);
            foreach (var assignment in assignments)
            {
                Statement(assignment.Start, assignment.End);
                _statements[^1] = _statements[^1] with { CopyAssignmentOf = statement.Id };
            }
            _diagnostics.Add(new("DATA_BUFFER_COPY_RECORD_ONLY", "Copia textual potencial; el selector no prueba ejecucion, creacion implicita, campos efectivos ni escritura persistente. Expansion acotada en Linaje solo con esquema y declaracion compatibles.", location));
        }
    }
}
