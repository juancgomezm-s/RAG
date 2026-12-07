using System.Globalization;
namespace Rag.Core;

public sealed partial class AblDataAnalyzer
{
    private sealed partial class Parser
    {
        private readonly List<AblTableFormal> _formals = [];
        private readonly List<AblTableRun> _runs = [];
        private int _interfaceItems;
        private void InterfaceBudget(int count)
        { if ((long)_interfaceItems + count > limits.MaxStatements) throw new Budget(); _interfaceItems += count; }
        private void TableInterfaceSyntax(int start, int end)
        {
            if (end <= start || tokens[end - 1].Kind != ".") return;
            var s = tokens.Skip(start).Take(end - start - 1).ToArray();
            if (s.Length == 0) return;
            var location = Span(start, end);
            if (Is(s[0], "DEFINE") && s.Length > 2 && Is(s[2], "PARAMETER"))
            {
                InterfaceBudget(1); var mode = s[1].Value.ToUpperInvariant();
                var table = s.Length > 3 && Is(s[3], "TABLE");
                string? name = null, type = null, passing = null; var supported = false;
                if (table && s.Length is 6 or 7 && Is(s[4], "FOR") && s[5].Kind == "word" && AblDynamicAnalyzer.Simple(s[5].Value))
                { name = s[5].Value; passing = s.Length == 7 ? s[6].Value.ToUpperInvariant() : null;
                  supported = (s.Length == 6 || s[6].Kind == "word") && (mode == "OUTPUT" && passing is null || mode == "INPUT-OUTPUT" && (passing is null or "BY-VALUE")); }
                else if (!table && s.Length is 6 or 7 && s[3].Kind == "word" && AblDynamicAnalyzer.Simple(s[3].Value)
                    && Is(s[4], "AS") && (AblSchemaAnalyzer.Types.Contains(s[5].Value) || Is(s[5], "HANDLE"))
                    && (s.Length == 6 || Is(s[6], "NO-UNDO")))
                { name = s[3].Value; type = s[5].Value.ToUpperInvariant(); supported = mode == "INPUT"; }
                _formals.Add(new(Id("table-formal", location), _formals.Count + 1, mode, table ? "Table" : "Scalar", name, type, supported, location, passing));
                return;
            }
            if (!Is(s[0], "RUN")) return;
            var nominal = s.Length >= 4 && s[1].Kind is "word" or "string" && s[1].Literal
                && Paths.SafeRelative(s[1].Value.Replace('\\', '/')) && Path.GetExtension(s[1].Value).ToLowerInvariant() is ".p" or ".w"
                && s[2].Kind == "(" && s[^1].Kind == ")";
            var arguments = new List<AblTableActual>();
            if (nominal)
            {
                var group = 3;
                for (var i = group; i < s.Length; i++)
                {
                    if (i != s.Length - 1 && s[i].Kind != ",") continue;
                    var part = s[group..i]; var mode = "INPUT"; var offset = 0;
                    if (part.Length > 0 && new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(w => Is(part[0], w))) { mode = part[0].Value.ToUpperInvariant(); offset++; }
                    var table = part.Length > offset && Is(part[offset], "TABLE");
                    var tableArity = part.Length - offset;
                    string? name = null, type = null, passing = null; var supported = false;
                    if (table && tableArity is 2 or 3 && part[offset + 1].Kind == "word" && AblDynamicAnalyzer.Simple(part[offset + 1].Value))
                    { name = part[offset + 1].Value; passing = tableArity == 3 ? part[^1].Value.ToUpperInvariant() : null;
                      supported = (tableArity == 2 || part[^1].Kind == "word") && (mode == "OUTPUT" && passing is null || mode == "INPUT-OUTPUT" && passing == "BY-REFERENCE"); }
                    else if (!table && mode == "INPUT" && part.Length == offset + 1)
                    {
                        var t = part[offset];
                        if (t.Kind == "word" && AblDynamicAnalyzer.Simple(t.Value)) { name = t.Value; supported = true; }
                        else if (t.Kind == "word" && int.TryParse(t.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) { type = "INTEGER"; supported = true; }
                        else if (t.Kind == "string" && t.Literal && !t.Value.Contains('{') && !t.Value.Contains('}')) { type = "CHARACTER"; supported = true; }
                    }
                    if (part.Length == 0) { nominal = false; break; }
                    var at = Span(start + group, start + i);
                    arguments.Add(new(Id("table-actual", at), arguments.Count + 1, mode, table ? "Table" : "Scalar", name, type, supported, at, passing));
                    group = i + 1;
                }
            }
            InterfaceBudget(1 + arguments.Count);
            _runs.Add(new(Id("table-run", location), nominal ? s[1].Value : null, nominal && arguments.Count > 0 && arguments.All(a => a.Supported), arguments, location, nominal ? "LocalLiteralSyntax" : "Unconfirmed"));
        }
        private AblTableInterface InterfaceResult()
        {
            var tables = (structure.Analysis.DataDeclarations ?? []).Where(d => d.Kind == AblDataDeclarationKind.TempTable)
                .OrderBy(d => d.Location.ByteOffset).ToList();
            var onlyDeclarations = tables.Count > 0; var index = 0;
            foreach (var token in tokens)
            {
                var l = locate(token.Start, token.End);
                while (index < tables.Count && tables[index].Location.ByteOffset + tables[index].Location.ByteLength <= l.ByteOffset) index++;
                if (index == tables.Count || l.ByteOffset < tables[index].Location.ByteOffset
                    || l.ByteOffset + l.ByteLength > tables[index].Location.ByteOffset + tables[index].Location.ByteLength) { onlyDeclarations = false; break; }
            }
            return new(_formals, _runs, onlyDeclarations);
        }
    }
}
