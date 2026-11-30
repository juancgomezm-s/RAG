using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Lee un subconjunto base .df como texto; nunca lo carga en una base de datos.</summary>
public sealed class AblSchemaAnalyzer
{
    public const string Version = "abl-schema/3.1";
    public const string HeaderPreviousVersion = "abl-schema/3";
    /// <summary>
    /// /3 y /3.1 extraen declaraciones de validación; /1 y /2 no. Los consumidores deben preguntar por la
    /// capacidad de la versión que produjo el resultado, no compararla con la vigente: así un resultado
    /// histórico /3 se reconstruye igual tras subir la vigente y los reportes persistidos conservan su ID.
    /// </summary>
    public static bool ExtractsValidationDeclarations(string adapterVersion) =>
        adapterVersion is Version or HeaderPreviousVersion;
    public const string PreviousVersion = "abl-schema/2";
    public const string LegacyVersion = "abl-schema/1";
    internal const string ExtractKind = "abl.schema.v3";
    internal const string MapKind = "abl.schema-map.v3";
    internal const string PreviousExtractKind = "abl.schema.v2";
    internal const string PreviousMapKind = "abl.schema-map.v2";
    internal const string LegacyExtractKind = "abl.schema.v1";
    internal const string LegacyMapKind = "abl.schema-map.v1";
    internal static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
        { "CHARACTER", "INTEGER", "INT64", "DECIMAL", "LOGICAL", "DATE", "DATETIME", "DATETIME-TZ", "RECID", "RAW", "BLOB", "CLOB" };
    public AblSchemaDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblLimits? textLimits = null, AblSchemaLimits? limits = null,
        CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate(); Parser? parser = null;
        var lexical = new AblAnalyzer().AnalyzeDefinitionWithTokens(snapshot, unit, textLimits, cancellation,
            (tokens, locate, complete) => { parser = new(tokens, locate, limits, cancellation); parser.Parse(complete); });
        return parser is null ? new(false, 0, [], lexical.Diagnostics, textLimits, limits) : parser.Result(lexical);
    }

    internal (bool Complete, List<AblDiagnostic> Diagnostics, List<SchemaTriggerObservation> Observations) ObserveTriggers(
        Snapshot snapshot, InventoryEntry unit, int maxFileBytes, int maxDeclarations, CancellationToken cancellation)
    {
        Parser? parser = null;
        var lexical = new AblAnalyzer().AnalyzeDefinitionWithTokens(snapshot, unit, new(MaxFileBytes: maxFileBytes), cancellation,
            (tokens, locate, complete) =>
            {
                parser = new(tokens, locate, new(), cancellation, maxDeclarations);
                parser.Parse(complete);
            });
        if (parser is null) return (false, lexical.Diagnostics, []);
        var result = parser.Result(lexical);
        return (result.Complete, result.Diagnostics, parser.Triggers);
    }

    private sealed class Stop(string code, string message, EvidenceLocation? location = null) : Exception(message)
    { public string Code { get; } = code; public EvidenceLocation? Location { get; } = location; }
    private sealed class Parser(IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate, AblSchemaLimits limits,
        CancellationToken cancellation, int? maxTriggers = null)
    {
        private readonly List<AblSchemaObject> _objects = [];
        private readonly List<AblSchemaSequence> _sequences = [];
        private readonly List<AblSchemaTriggerDeclaration> _triggerDeclarations = [];
        private readonly List<AblSchemaValidationDeclaration> _validationDeclarations = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private int _position, _indexFields;
        private bool _complete, _terminated;
        private string? _database;
        internal List<SchemaTriggerObservation> Triggers { get; } = [];
        private static bool Is(T token, string word) => token.Kind == "word" && token.Value.Equals(word, StringComparison.OrdinalIgnoreCase);
        private EvidenceLocation Span(int start, int end) => locate(tokens[start].Start, tokens[Math.Max(start, end - 1)].End);
        private string Name(T token)
        {
            if (token.Kind != "string" || !token.Literal || token.Value.Length is < 1 or > 128
                || !(char.IsLetter(token.Value[0]) || token.Value[0] == '_') || !token.Value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
                throw new Stop("SCHEMA_NAME", "Identificador .df fuera del subconjunto de nombres entre comillas simples de estructura.", locate(token.Start, token.End));
            return token.Value;
        }
        private AblSchemaObject Parent(string name, string kind)
        {
            var matches = _objects.Where(o => o.Kind == kind && string.Equals(o.Database, _database, StringComparison.OrdinalIgnoreCase)
                && o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1) throw new Stop("SCHEMA_PARENT", "Objeto padre anterior ausente o ambiguo; no se inventa una relación.");
            return matches[0];
        }
        public void Parse(bool complete)
        {
            _complete = complete;
            try
            {
                while (_position < tokens.Count)
                {
                    cancellation.ThrowIfCancellationRequested();
                    // A full dump may declare an unknown target database. This is not
                    // an UPDATE of schema objects and does not identify a runtime alias.
                    if (_position == 0 && tokens.Count >= 4 && Is(tokens[0], "UPDATE")
                        && Is(tokens[1], "DATABASE") && tokens[2].Kind == "string"
                        && tokens[2].Literal && tokens[2].Value == "?" && Is(tokens[3], "ADD"))
                    {
                        _database = null;
                        _diagnostics.Add(new("SCHEMA_DATABASE_UNKNOWN", "Cabecera de dump UPDATE DATABASE con destino desconocido; no identifica base ni alias efectivos.", Span(0, 3)));
                        _position = 3; continue;
                    }
                    if (tokens[_position].Kind == ".")
                    {
                        _position++; _terminated = true;
                        if (_position < tokens.Count) _diagnostics.Add(new("SCHEMA_TRAILER_UNVERIFIED", "Trailer .df fuera del modelo; no valida codepage, contador o opciones de carga.", Span(_position, tokens.Count)));
                        _position = tokens.Count; break;
                    }
                    if (!Is(tokens[_position], "ADD") && !Is(tokens[_position], "CREATE")) throw new Stop("SCHEMA_UNSUPPORTED", "Definición/delta fuera del subconjunto base; no se aplica ni se presenta como esquema vigente.", Span(_position, _position + 1));
                    var start = _position; var end = start + 1;
                    while (end < tokens.Count && tokens[end].Kind != "." && !Is(tokens[end], "ADD") && !Is(tokens[end], "CREATE")
                        && !Is(tokens[end], "DROP") && !Is(tokens[end], "UPDATE") && !Is(tokens[end], "RENAME")) end++;
                    if (end == tokens.Count)
                        throw new Stop("SCHEMA_TERMINATOR", "Última definición sin límite posterior confirmado.", Span(start, end));
                    ParseObject(start, end); _position = end;
                }
                if (!_terminated) throw new Stop("SCHEMA_TERMINATOR", "Falta punto de cierre de definiciones .df; salida parcial.");
            }
            catch (Stop ex) { _complete = false; _diagnostics.Add(new(ex.Code, ex.Message, ex.Location)); }
        }
        private void ParseObject(int start, int end)
        {
            if (end - start < 3) throw new Stop("SCHEMA_HEADER", "Cabecera .df incompleta.", Span(start, end));
            var kind = tokens[start + 1].Value.ToUpperInvariant();
            if (tokens[start + 1].Kind != "word" || kind is not ("DATABASE" or "TABLE" or "FIELD" or "INDEX" or "SEQUENCE") || Is(tokens[start], "CREATE") && kind != "DATABASE")
                throw new Stop("SCHEMA_UNSUPPORTED", "Solo definiciones ADD del subconjunto y contexto DATABASE simples; los deltas no se aplican.", Span(start, end));
            if (kind == "SEQUENCE") { ParseSequence(start, end); return; }
            var name = Name(tokens[start + 2]); var p = start + 3; AblSchemaObject? parent = null; string? type = null;
            if (kind is "FIELD" or "INDEX")
            {
                if (p + 1 >= end || !Is(tokens[p], kind == "FIELD" ? "OF" : "ON")) throw new Stop("SCHEMA_HEADER", "FIELD/INDEX sin tabla explícita.", Span(start, end));
                parent = Parent(Name(tokens[p + 1]), "Table"); p += 2;
            }
            if (kind == "FIELD")
            {
                if (p + 1 >= end || !Is(tokens[p], "AS") || tokens[p + 1].Kind != "word" || !Types.Contains(tokens[p + 1].Value))
                    throw new Stop("SCHEMA_TYPE", "Tipo FIELD ausente/no soportado; no se deduce.", Span(start, end));
                type = tokens[p + 1].Value.ToUpperInvariant(); p += 2;
            }
            if (kind == "DATABASE")
            {
                if (p != end) throw new Stop("SCHEMA_DATABASE", "Contexto DATABASE con opciones fuera del subconjunto.", Span(start, end));
                _database = name;
            }
            int? extent = null; bool? mandatory = null, unique = null, primary = null, inactive = null, wordIndex = null;
            var indexFields = new List<AblSchemaIndexField>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var validationDeclarations = new List<(string Kind, string Text, EvidenceLocation Location)>();
            List<SchemaTriggerClause>? clauses = null;
            while (p < end)
            {
                cancellation.ThrowIfCancellationRequested(); var attribute = tokens[p++]; var word = attribute.Value.ToUpperInvariant();
                if (attribute.Kind != "word") throw new Stop("SCHEMA_ATTRIBUTE", "Atributo .df no delimitable.", locate(attribute.Start, attribute.End));
                if (word is "TABLE-TRIGGER" or "FIELD-TRIGGER")
                {
                    clauses ??= [];
                    if (maxTriggers is { } triggerLimit && Triggers.Count + clauses.Count >= triggerLimit)
                        throw new Stop("TRIGGER_BUDGET", "Presupuesto de declaraciones agotado; se conservan propietarios completos.", Span(p - 1, p));
                    clauses.Add(ParseTrigger(kind, word, p - 1, end));
                    p += 6;
                    continue;
                }
                if (word != "INDEX-FIELD" && !seen.Add(word)) throw new Stop("SCHEMA_ATTRIBUTE_DUPLICATE", "Atributo duplicado; no se elige el último.", locate(attribute.Start, attribute.End));
                if (word == "MANDATORY" && kind == "FIELD") { mandatory = true; continue; }
                if (word == "FROZEN" && kind == "TABLE")
                {
                    _diagnostics.Add(new("SCHEMA_METADATA_OPAQUE", "FROZEN es metadato declarado; no acredita restricciones efectivas.", Span(p - 1, p)));
                    continue;
                }
                if (word is "UNIQUE" or "PRIMARY" or "INACTIVE" && kind == "INDEX")
                { if (word == "UNIQUE") unique = true; else if (word == "PRIMARY") primary = true; else inactive = true; continue; }
                if (word == "WORD" && kind == "INDEX") { wordIndex = true; continue; }
                if (word == "CASE-SENSITIVE" && kind == "FIELD") continue;
                if (word == "INDEX-FIELD" && kind == "INDEX")
                {
                    if (p + 1 >= end) throw new Stop("SCHEMA_INDEX_FIELD", "Campo/dirección de índice incompletos.");
                    var fieldName = Name(tokens[p]); var direction = tokens[p + 1].Value.ToUpperInvariant();
                    var fields = _objects.Where(o => o.Kind == "Field" && o.ParentId == parent!.Id && o.Name.Equals(fieldName, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (fields.Count != 1 || tokens[p + 1].Kind != "word" || direction is not ("ASCENDING" or "DESCENDING") || indexFields.Any(f => f.Name.Equals(fieldName, StringComparison.OrdinalIgnoreCase)))
                        throw new Stop("SCHEMA_INDEX_FIELD", "Campo anterior de índice ausente/ambiguo/duplicado o dirección no soportada.", Span(p, p + 2));
                    if (_indexFields >= limits.MaxIndexFields) throw new Stop("SCHEMA_BUDGET", "Presupuesto de campos de índice agotado.");
                    var memberEnd = p + 2;
                    bool? abbreviated = memberEnd < end && Is(tokens[memberEnd], "ABBREVIATED") ? true : null;
                    if (abbreviated == true) memberEnd++;
                    indexFields.Add(new(Wire.Id("index-field", tokens[p].Start.ToString(CultureInfo.InvariantCulture)), fieldName, fields[0].Id, direction, Span(p, memberEnd))
                        { Abbreviated = abbreviated });
                    _indexFields++; p = memberEnd; continue;
                }
                if (kind == "FIELD" && word is ("POSITION" or "ORDER" or "DECIMALS" or "EXTENT" or "MAX-WIDTH" or "LENGTH"))
                {
                    if (p >= end || tokens[p].Kind != "word" || !int.TryParse(tokens[p].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 0)
                        throw new Stop("SCHEMA_ATTRIBUTE", "Atributo numérico no admitido.");
                    if (word == "EXTENT") extent = number; p++; continue;
                }
                if (kind == "FIELD" && word == "INITIAL" && p < end && Is(tokens[p], "?"))
                {
                    _diagnostics.Add(new("SCHEMA_INITIAL_UNKNOWN", "INITIAL ? declara un valor desconocido; no se interpreta ni se materializa un valor.", Span(p - 1, p + 1)));
                    p++; continue;
                }
                if ((kind == "TABLE" && word is "AREA" or "DUMP-NAME" or "LABEL" or "DESCRIPTION" or "VALEXP" or "VALMSG")
                    || (kind == "FIELD" && word is ("FORMAT" or "INITIAL" or "LABEL" or "COLUMN-LABEL" or "HELP" or "DESCRIPTION"
                        or "VALEXP" or "VALMSG" or "VIEW-AS"))
                    || (kind == "INDEX" && word is "AREA" or "DESCRIPTION"))
                {
                    if (p >= end || tokens[p].Kind != "string" || !tokens[p].Literal) throw new Stop("SCHEMA_METADATA", "Metadato fuera del subconjunto de cadenas; no se copia su valor.");
                    if (word is "VALEXP" or "VALMSG")
                    {
                        var declarationLocation = Span(p - 1, p + 1);
                        if (declarationLocation.ByteLength > Workspace.AblEvidenceMaxRangeBytes)
                            throw new Stop("SCHEMA_VALIDATION_BUDGET",
                                $"Declaración {word} de {declarationLocation.ByteLength} bytes supera el presupuesto de evidencia de {Workspace.AblEvidenceMaxRangeBytes} bytes; no se publica truncada.", declarationLocation);
                        validationDeclarations.Add((word, tokens[p].Value, declarationLocation));
                    }
                    if (word is "VALEXP" or "VALMSG")
                        _diagnostics.Add(new("SCHEMA_METADATA_OPAQUE", word + " se conserva como declaración literal citable; su contenido no se evalúa.", Span(p - 1, p + 1)));
                    else if (word == "VIEW-AS")
                        _diagnostics.Add(new("SCHEMA_METADATA_OPAQUE", word + " se reconoce como metadato literal opaco; su contenido no se evalúa ni se guarda.", Span(p - 1, p + 1)));
                    p++; continue;
                }
                throw new Stop("SCHEMA_ATTRIBUTE_UNSUPPORTED", "Atributo, validación o trigger fuera del subconjunto; queda parcial.", locate(attribute.Start, attribute.End));
            }
            if (kind == "INDEX" && indexFields.Count == 0) throw new Stop("SCHEMA_INDEX_FIELD", "Índice sin campos explícitos.", Span(start, end));
            EnsureObjectBudget(1 + (clauses?.Count ?? 0) + validationDeclarations.Count);
            var objectKind = kind[..1] + kind[1..].ToLowerInvariant(); var location = Span(start, end);
            var obj = new AblSchemaObject(Wire.Id(objectKind, location.ByteOffset.ToString(CultureInfo.InvariantCulture)), objectKind, name,
                kind == "DATABASE" ? name : _database, parent?.Id, type, extent, mandatory, unique, primary, inactive, location, indexFields)
                { WordIndex = wordIndex };
            if (_objects.Any(o => o.Kind == obj.Kind && o.Database == obj.Database && o.ParentId == obj.ParentId && o.Name.Equals(obj.Name, StringComparison.OrdinalIgnoreCase)))
                _diagnostics.Add(new("SCHEMA_DUPLICATE", "Nombre duplicado en la selección; no acredita unicidad.", location));
            _objects.Add(obj);
            foreach (var declaration in validationDeclarations)
            {
                var id = Wire.Id("schema-validation-declaration/1", obj.Id, declaration.Kind,
                    declaration.Location.ByteOffset.ToString(CultureInfo.InvariantCulture),
                    declaration.Location.ByteLength.ToString(CultureInfo.InvariantCulture));
                _validationDeclarations.Add(new(id, obj.Id, declaration.Kind, declaration.Text, declaration.Location));
            }
            if (clauses is not null)
                foreach (var clause in clauses)
                {
                    Triggers.Add(new(_database, parent?.Name ?? name, kind == "FIELD" ? name : null, location, clause));
                    _triggerDeclarations.Add(new(Wire.Id("schema-trigger", clause.Location.ByteOffset.ToString(CultureInfo.InvariantCulture)),
                        obj.Id, clause.Event, clause.OverrideDeclared, clause.DeclaredCrc, clause.Procedure, clause.Location));
                }
        }

        private void EnsureObjectBudget(int additional)
        {
            if ((long)_objects.Count + _sequences.Count + _triggerDeclarations.Count + _validationDeclarations.Count + additional > limits.MaxObjects)
                throw new Stop("SCHEMA_BUDGET", "Presupuesto conjunto de objetos, secuencias y declaraciones de validación/trigger agotado; no se publica un propietario incompleto.");
        }

        private void ParseSequence(int start, int end)
        {
            var name = Name(tokens[start + 2]);
            var p = start + 3;
            string? initial = null, increment = null, minimum = null, maximum = null;
            bool? cycle = null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (p < end)
            {
                cancellation.ThrowIfCancellationRequested();
                var attribute = tokens[p++];
                var word = attribute.Value.ToUpperInvariant();
                if (attribute.Kind != "word" || word is not ("INITIAL" or "INCREMENT" or "CYCLE-ON-LIMIT" or "MIN-VAL" or "MAX-VAL"))
                    throw new Stop("SCHEMA_SEQUENCE_ATTRIBUTE", "Atributo de secuencia fuera del subconjunto declarativo; no se interpreta.", locate(attribute.Start, attribute.End));
                if (!seen.Add(word)) throw new Stop("SCHEMA_ATTRIBUTE_DUPLICATE", "Atributo de secuencia duplicado; no se elige el último.", locate(attribute.Start, attribute.End));
                if (word == "CYCLE-ON-LIMIT")
                {
                    if (p >= end || !(Is(tokens[p], "yes") || Is(tokens[p], "no")))
                        throw new Stop("SCHEMA_SEQUENCE_CYCLE", "CYCLE-ON-LIMIT requiere yes/no explícito.", Span(start, end));
                    cycle = Is(tokens[p++], "yes");
                    continue;
                }
                var number = SequenceNumber(ref p, end);
                if (word == "INITIAL") initial = number;
                else if (word == "INCREMENT") increment = number;
                else if (word == "MIN-VAL") minimum = number;
                else maximum = number;
            }
            if (initial is null || increment is null || cycle is null)
                throw new Stop("SCHEMA_SEQUENCE_REQUIRED", "Secuencia sin INITIAL, INCREMENT o CYCLE-ON-LIMIT explícitos; no se deducen valores.", Span(start, end));
            if (_sequences.Any(sequence => string.Equals(sequence.Database, _database, StringComparison.OrdinalIgnoreCase)
                && sequence.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new Stop("SCHEMA_SEQUENCE_DUPLICATE", "Nombre de secuencia duplicado en el mismo contexto; no se elige una definición.", Span(start, end));
            EnsureObjectBudget(1);
            var location = Span(start, end);
            _sequences.Add(new(Wire.Id("Sequence", location.ByteOffset.ToString(CultureInfo.InvariantCulture)), name, _database,
                initial, increment, cycle.Value, minimum, maximum, location));
        }

        private string SequenceNumber(ref int position, int end)
        {
            if (position >= end) throw new Stop("SCHEMA_SEQUENCE_NUMBER", "Valor numérico de secuencia ausente.");
            var start = position;
            if (Is(tokens[position], "?")) { position++; return "?"; }
            var prefix = "";
            if (tokens[position].Kind == "+") { prefix = "+"; position++; }
            if (position >= end || tokens[position].Kind != "word")
                throw new Stop("SCHEMA_SEQUENCE_NUMBER", "La secuencia requiere un entero Int64 literal o ?.", Span(start, Math.Min(end, position + 1)));
            var raw = prefix + tokens[position++].Value;
            var digits = raw.AsSpan();
            if (digits.Length > 0 && digits[0] is '+' or '-') digits = digits[1..];
            if (digits.Length == 0 || !digits.ToArray().All(char.IsAsciiDigit)
                || !long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                throw new Stop("SCHEMA_SEQUENCE_NUMBER", "Entero de secuencia inválido o fuera de Int64; no se calcula.", Span(start, position));
            return number.ToString(CultureInfo.InvariantCulture);
        }

        private SchemaTriggerClause ParseTrigger(string kind, string word, int start, int end)
        {
            const int clauseLength = 7;
            var location = Span(start, Math.Min(end, start + clauseLength));
            if (start + clauseLength > end || word != kind + "-TRIGGER"
                || !Literal(tokens[start + 1]) || !Literal(tokens[start + 4]) || !Literal(tokens[start + 6])
                || !Is(tokens[start + 3], "PROCEDURE") || !Is(tokens[start + 5], "CRC")
                || !(Is(tokens[start + 2], "OVERRIDE") || Is(tokens[start + 2], "NO-OVERRIDE")))
                throw new Stop("TRIGGER_UNSUPPORTED", "Cláusula de trigger incompleta o fuera del subconjunto.", location);
            var evt = tokens[start + 1].Value.ToUpperInvariant() switch
            {
                "CREATE" when kind == "TABLE" => SchemaTriggerEvent.Create,
                "DELETE" when kind == "TABLE" => SchemaTriggerEvent.Delete,
                "FIND" when kind == "TABLE" => SchemaTriggerEvent.Find,
                "WRITE" when kind == "TABLE" => SchemaTriggerEvent.Write,
                "ASSIGN" when kind == "FIELD" => SchemaTriggerEvent.Assign,
                _ => throw new Stop("TRIGGER_EVENT_UNSUPPORTED", "Evento de trigger fuera del subconjunto para este propietario.", location)
            };
            var crc = tokens[start + 6].Value;
            if (crc != "?" && (crc.Length is < 1 or > 10 || !crc.All(char.IsAsciiDigit)))
                throw new Stop("TRIGGER_CRC_UNSUPPORTED", "CRC fuera de la forma textual admitida.", location);
            var target = tokens[start + 4].Value.Replace('\\', '/');
            var safe = target.Length <= 512 && Paths.SafeRelative(target) && !target.Any(c => char.IsControl(c) || ":{}&$%*?<>|".Contains(c));
            return new(evt, Is(tokens[start + 2], "OVERRIDE"), crc == "?" ? null : crc, safe ? target : null, location);
        }
        private static bool Literal(T token) => token is { Kind: "string", Literal: true };
        public AblSchemaDraft Result(AblDraft lexical)
        {
            _complete &= lexical.Complete; _diagnostics.AddRange(lexical.Diagnostics);
            if (!_complete && _diagnostics.Count == 0) _diagnostics.Add(new("SCHEMA_PARTIAL", "Esquema parcial sin cierre suficiente."));
            _diagnostics.Add(new("SCHEMA_SCOPE", "Subconjunto textual de una selección declarada; no prueba esquema desplegado, datos, relaciones o validez AVM."));
            return new(_complete, tokens.Count - _position, _objects, _diagnostics, lexical.Limits, limits)
            {
                Sequences = _sequences.Count == 0 ? null : _sequences,
                TriggerDeclarations = _triggerDeclarations.Count == 0 ? null : _triggerDeclarations,
                ValidationDeclarations = _validationDeclarations.Count == 0 ? null : _validationDeclarations
            };
        }
    }
}
