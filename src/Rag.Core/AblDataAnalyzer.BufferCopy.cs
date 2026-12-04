namespace Rag.Core;

public sealed partial class AblDataAnalyzer
{
    private sealed partial class Parser
    {
        // Closed record-level grammar. Field sets, ASSIGN and LOB options remain
        // unsupported; no LIKE expansion or effective write is inferred here.
        private void BufferCopy(int op, int end)
        {
            if (_statements.Count >= limits.MaxStatements) throw new Budget();
            var last = end;
            var flags = new List<string>();
            if (last > op && Is(tokens[last - 1], "NO-ERROR")) { flags.Add("NO-ERROR"); last--; }
            bool Record(int i) => tokens[i].Kind == "word" && Name(tokens[i].Value) && tokens[i].Value.Split('.').Length <= 2
                && !Keywords.Contains(tokens[i].Value) && !Flags.Contains(tokens[i].Value);
            var known = last == op + 4 && Record(op + 1) && Is(tokens[op + 2], "TO") && Record(op + 3);
            if (_accesses.Count + (known ? 2 : 1) > limits.MaxAccesses) throw new Budget();
            var location = Span(op, end);
            var statement = new AblDataStatement(Id("data-statement:BufferCopy", location), "BufferCopy", Scope(location.ByteOffset), location, null, null, flags, !known);
            _statements.Add(statement);
            if (!known)
            {
                Access(statement, "Unknown", op, end);
                _diagnostics.Add(new("DATA_BUFFER_COPY_UNSUPPORTED", "BUFFER-COPY fuera de la forma nominal origen TO destino [NO-ERROR]; campos, modalidad y efectos no atribuidos.", location));
                return;
            }
            Access(statement, "ReadRecord", op + 1, op + 2, tokens[op + 1].Value);
            Access(statement, "WriteRecord", op + 3, op + 4, tokens[op + 3].Value);
            _diagnostics.Add(new("DATA_BUFFER_COPY_RECORD_ONLY", "Copia textual potencial entre registros; sin campos expandidos, creacion implicita, ejecucion ni escritura persistente demostrada.", location));
        }
    }
}
