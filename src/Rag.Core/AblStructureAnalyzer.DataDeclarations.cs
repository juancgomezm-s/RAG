using T = Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed partial class AblStructureAnalyzer
{
    private sealed partial class Parser
    {
        private readonly List<AblDataDeclaration> _dataDeclarations = [];
        private static readonly HashSet<string> FieldTypes = new(StringComparer.OrdinalIgnoreCase)
        { "CHARACTER", "INTEGER", "INT64", "DECIMAL", "LOGICAL", "DATE", "DATETIME", "DATETIME-TZ", "HANDLE", "COM-HANDLE", "RAW", "RECID", "ROWID", "BLOB", "CLOB" };

        private bool DataDeclaration(T[] s, string? scope, EvidenceLocation location)
        {
            if(extendedData)return ExtendedDataDeclaration(s,scope,location);
            var p = 1; string? access = null;
            if (p < s.Length && (Is(s[p], "PRIVATE") || Is(s[p], "PROTECTED"))) access = s[p++].Value;
            if (p >= s.Length || !(Is(s[p], "TEMP-TABLE") || Is(s[p], "DATASET"))) return false;
            var kind = Is(s[p++], "TEMP-TABLE") ? AblDataDeclarationKind.TempTable : AblDataDeclarationKind.Dataset;
            var inClass = _stack.Count == 1 && _stack[0].Kind == "CLASS" && !_stack[0].Unknown;
            bool Reject() { Gap("STRUCT_TYPED_DATA_UNSUPPORTED", "Declaracion de datos fuera de la gramatica cerrada o de su ambito permitido.", location, true); return true; }
            if (scope != MainScope || _stack.Count != 0 && !inClass || access is not null && !inClass
                || s[^1].Kind != "." || p >= s.Length - 1 || s[p].Kind != "word" || !Name(s[p].Value)) return Reject();
            var name = s[p++].Value; var id = Id("data:" + kind, name, location);
            var owner = inClass ? _stack[0].DeclaredName : null;
            var fields = new List<AblDataDeclaration>(); var targets = new List<string>();
            if (kind == AblDataDeclarationKind.TempTable)
            {
                if (p < s.Length - 1 && Is(s[p], "NO-UNDO")) p++;
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (p < s.Length - 1)
                {
                    cancellation.ThrowIfCancellationRequested(); var start = p;
                    if (p + 3 >= s.Length - 1 || !Is(s[p++], "FIELD") || s[p].Kind != "word" || !Name(s[p].Value)) return Reject();
                    var field = s[p++].Value;
                    if (!names.Add(field) || !Is(s[p++], "AS") || s[p].Kind != "word" || !FieldTypes.Contains(s[p].Value)) return Reject();
                    var type = s[p++].Value; var fieldLocation = Span(s[start..p]);
                    fields.Add(new(Id("data:Field", field, fieldLocation), field, AblDataDeclarationKind.Field, null, owner, id, null, type, [], fieldLocation));
                    // A budget cut is partial analysis, not unsupported syntax. Reserve
                    // the parent and every field before publishing any of this statement.
                    if (1L + fields.Count + _items > limits.MaxItems) throw new BudgetExceeded();
                }
                if (fields.Count == 0) return Reject();
            }
            else
            {
                if (p >= s.Length - 1 || !Is(s[p++], "FOR")) return Reject();
                while (p < s.Length - 1)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (s[p].Kind != "word" || !Name(s[p].Value)) return Reject();
                    targets.Add(s[p++].Value);
                    if (p == s.Length - 1) break;
                    if (s[p++].Kind != "," || p == s.Length - 1) return Reject();
                }
                if (targets.Count == 0 || targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count) return Reject();
            }
            // Atomic publication: no valid-looking prefix survives malformed syntax or an exhausted item budget.
            if (1L + fields.Count + _items > limits.MaxItems) throw new BudgetExceeded();
            Tick(); _dataDeclarations.Add(new(id, name, kind, inClass ? null : scope, owner, null, null, null, targets, location));
            foreach (var field in fields) { Tick(); _dataDeclarations.Add(field); }
            Gap("STRUCT_TYPED_DATA_CONTEXT", "Datos tipados conservados; esquema, lookup de campos y asociaciones de objetos no resueltos.", location, true);
            return true;
        }

        private bool CaptureDataParameter(T[] parameter, int start, string scope)
        {
            if (!ComplexObjectParameter(parameter, start)) return false;
            var token = parameter[start].Value.ToUpperInvariant();
            // BUFFER has its own grammar and implicit INPUT-OUTPUT, never INPUT BUFFER.
            if (token == "BUFFER" && start != 0 || token != "BUFFER" && start != 1)
            { Gap("STRUCT_TYPED_DATA_UNSUPPORTED", "Modo de parametro de datos fuera de gramatica.", Span(parameter), true); return true; }
            var kind = token switch
            {
                "TABLE" => AblDataDeclarationKind.TableParameter,
                "DATASET" => AblDataDeclarationKind.DatasetParameter,
                "TABLE-HANDLE" => AblDataDeclarationKind.TableHandleParameter,
                "DATASET-HANDLE" => AblDataDeclarationKind.DatasetHandleParameter,
                _ => AblDataDeclarationKind.BufferParameter
            };
            var name = parameter[start + 1].Value; var location = Span(parameter);
            var targets = token == "BUFFER" ? new List<string> { parameter[start + 3].Value }
                : token is "TABLE" or "DATASET" ? [name] : [];
            Tick(); _dataDeclarations.Add(new(Id("data:" + kind, name, location), name, kind, scope,
                _stack.FirstOrDefault(f => f.Kind == "CLASS")?.DeclaredName, null,
                token == "BUFFER" ? "INPUT-OUTPUT" : parameter[0].Value, null, targets, location));
            Gap("STRUCT_TYPED_DATA_CONTEXT", "Parametro de datos tipado; referencia/handle/buffer no tratado como variable escalar ni objeto resuelto.", location, true);
            return true;
        }
    }
}
