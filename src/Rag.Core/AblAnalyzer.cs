using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

/// <summary>Extracción léxica acotada; nunca preprocesa ni ejecuta ABL.</summary>
public sealed class AblAnalyzer
{
    public const string Version = "abl-textual/1";
    internal const string ExtractKind = "abl.extract.v1";
    internal const string GraphKind = "abl.graph.v1";
    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".p" or ".w" or ".i" or ".cls";
    internal sealed record Token(string Kind, string Value, int Start, int End, bool Literal = true);

    public AblDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblLimits? limits = null, CancellationToken cancellation = default)
        => AnalyzeCore(snapshot, unit, limits, cancellation, null);

    internal AblDraft AnalyzeWithTokens(Snapshot snapshot, InventoryEntry unit, AblLimits limits, CancellationToken cancellation,
        Action<IReadOnlyList<Token>, Func<int, int, EvidenceLocation>, bool> observe)
        => AnalyzeCore(snapshot, unit, limits, cancellation, observe);

    // Lex an already reconstructed in-memory projection. It has virtual byte offsets and
    // deliberately takes no Snapshot/InventoryEntry, so it cannot be mistaken for a source.
    internal AblDraft AnalyzeProjectedWithTokens(ReadOnlyMemory<byte> projectedBytes, string? encodingName,
        AblLimits limits, CancellationToken cancellation,
        Action<IReadOnlyList<Token>, Func<int, int, EvidenceLocation>, bool> observe)
    {
        limits.Validate();
        var diagnostics = new List<AblDiagnostic>();
        var tokens = new List<Token>();
        AblDraft Result(bool complete, string? encoding = null) => new(complete, encoding, tokens.Count, [], diagnostics, limits);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (projectedBytes.Length > limits.MaxFileBytes)
            {
                diagnostics.Add(new("BYTE_BUDGET", "La unidad virtual excede el presupuesto; no se analiza como completa."));
                return Result(false);
            }
            if (!TryEncoding(encodingName, out var encoding))
            {
                diagnostics.Add(new("ENCODING", "Codificación desconocida o no soportada; no se adivina."));
                return Result(false);
            }
            var bytes = projectedBytes.ToArray();
            var bom = Bom(bytes);
            if (bom.Length > 0 && bom.CodePage != encoding.CodePage)
            {
                diagnostics.Add(new("ENCODING_BOM", "BOM incompatible con la codificación explícita."));
                return Result(false, encoding.WebName);
            }
            var text = encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length);
            var offsets = new int[text.Length + 1];
            var byteOffset = bom.Length;
            for (var c = 0; c < text.Length;)
            {
                if ((c & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                var status = Rune.DecodeFromUtf16(text.AsSpan(c), out _, out var consumed);
                if (status != OperationStatus.Done) throw new DecoderFallbackException("Secuencia Unicode no válida.");
                for (var n = 0; n < consumed; n++) offsets[c + n] = byteOffset;
                byteOffset += encoding.GetByteCount(text.AsSpan(c, consumed));
                c += consumed;
            }
            offsets[text.Length] = byteOffset;
            EvidenceLocation Locate(int start, int end) => new(offsets[start], offsets[end] - offsets[start], null);
            var complete = Lex(text, tokens, diagnostics, Locate, limits, cancellation);
            observe(tokens, Locate, complete);
            return Result(complete, encoding.WebName);
        }
        catch (OperationCanceledException)
        {
            diagnostics.Add(new("CANCELLED", "Análisis de unidad virtual cancelado; resultado incompleto."));
            return Result(false);
        }
        catch (DecoderFallbackException)
        {
            diagnostics.Add(new("ENCODING_INVALID", "Bytes inválidos para la codificación explícita; no se sustituyen caracteres."));
            return Result(false);
        }
    }

    internal AblDraft AnalyzeWithTokenText(Snapshot snapshot, InventoryEntry unit, AblLimits limits, CancellationToken cancellation,
        Action<IReadOnlyList<Token>, Func<int, int, EvidenceLocation>, bool, string> observe)
        => AnalyzeCore(snapshot, unit, limits, cancellation, null, observeText: observe);

    internal AblDraft AnalyzeDefinitionWithTokens(Snapshot snapshot, InventoryEntry unit, AblLimits limits, CancellationToken cancellation,
        Action<IReadOnlyList<Token>, Func<int, int, EvidenceLocation>, bool> observe)
        => AnalyzeCore(snapshot, unit, limits, cancellation, observe, definition: true);

    private AblDraft AnalyzeCore(Snapshot snapshot, InventoryEntry unit, AblLimits? limits, CancellationToken cancellation,
        Action<IReadOnlyList<Token>, Func<int, int, EvidenceLocation>, bool>? observe, bool definition = false,
        Action<IReadOnlyList<Token>, Func<int, int, EvidenceLocation>, bool, string>? observeText = null)
    {
        limits ??= new(); limits.Validate();
        var diagnostics = new List<AblDiagnostic>();
        var references = new List<AblReference>();
        var tokens = new List<Token>();
        string? encodingName = null;
        int[] offsets = [];
        EvidenceLocation Loc(int start, int end) => new(offsets[start], offsets[end] - offsets[start], null);
        AblDraft Result(bool complete) => new(complete, encodingName, tokens.Count, references, diagnostics, limits);
        void Diagnostic(string code, string message, Token? token = null)
            => diagnostics.Add(new(code, message, token is null ? null : Loc(token.Start, token.End)));
        try
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(unit.State == EntryState.Incluida && !unit.IsDirectory && (definition ? Path.GetExtension(unit.Path).Equals(".df", StringComparison.OrdinalIgnoreCase) : Supports(unit.Path)), "Unidad textual no admitida.");
            if (!TryEncoding(snapshot.Profile.EncodingName, out var encoding))
            { Diagnostic("ENCODING", "Codificación desconocida o no soportada; no se adivina a partir de bytes/BOM."); return Result(false); }
            encodingName = encoding.WebName;
            Paths.NoLinks(snapshot.Root);
            var path = Paths.Full(Path.Combine(snapshot.Root, unit.Path));
            Wire.Require(Paths.Within(path, snapshot.Root) && Paths.SafeRelative(unit.Path), "Ruta fuera de la fuente.");
            Paths.NoLinks(Path.GetDirectoryName(path)!);
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            { Diagnostic("SOURCE_LINK", "Unidad enlazada; no se lee."); return Result(false); }
            var before = new FileInfo(path);
            var size = before.Length; var modified = before.LastWriteTimeUtc;
            if (size > limits.MaxFileBytes || unit.Bytes > limits.MaxFileBytes)
            { Diagnostic("BYTE_BUDGET", "Unidad excede el presupuesto de bytes; queda pendiente, sin lectura parcial presentada como completa."); return Result(false); }
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[16384]; int count;
                while ((count = stream.Read(buffer)) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (memory.Length + count > limits.MaxFileBytes)
                    { Diagnostic("BYTE_BUDGET", "Fuente creció por encima del presupuesto durante la lectura."); return Result(false); }
                    memory.Write(buffer, 0, count);
                }
                bytes = memory.ToArray();
            }
            var after = new FileInfo(path);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (hash != unit.Sha256 || bytes.LongLength != unit.Bytes || size != after.Length || modified != after.LastWriteTimeUtc)
            { Diagnostic("SOURCE_CHANGED", "Bytes distintos/inestables respecto al inventario; vuelva a inventariar. No se atribuyen al hash anterior."); return Result(false); }
            var bom = Bom(bytes);
            if (bom.Length > 0 && bom.CodePage != encoding.CodePage)
            { Diagnostic("ENCODING_BOM", "BOM incompatible con la codificación declarada."); return Result(false); }
            var text = encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length);
            offsets = new int[text.Length + 1];
            var byteOffset = bom.Length;
            for (var c = 0; c < text.Length;)
            {
                if ((c & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                var status = Rune.DecodeFromUtf16(text.AsSpan(c), out _, out var consumed);
                if (status != OperationStatus.Done) throw new DecoderFallbackException("Secuencia Unicode no válida.");
                for (var n = 0; n < consumed; n++) offsets[c + n] = byteOffset;
                byteOffset += encoding.GetByteCount(text.AsSpan(c, consumed)); c += consumed;
            }
            offsets[text.Length] = byteOffset;
            var complete = Lex(text, tokens, diagnostics, Loc, limits, cancellation);
            observe?.Invoke(tokens, Loc, complete);
            observeText?.Invoke(tokens, Loc, complete, text);
            if (definition) return Result(complete);
            var context = tokens.Any(t => t.Kind == "directive");
            if (context) Diagnostic("PREPROCESSOR", "Directivas presentes: se conservan referencias textuales de todas las ramas, sin evaluar actividad ni defines.");
            if (snapshot.Profile.LanguageVersion is null) Diagnostic("LANGUAGE_VERSION", "Versión ABL no declarada; no se acredita compatibilidad de dialecto.");
            var runEnd = -1;
            for (var i = 0; i < tokens.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var token = tokens[i];
                AblReference? reference = null;
                if (token.Kind == "{")
                {
                    var end = i + 1; var depth = 1; var nested = false;
                    for (; end < tokens.Count; end++)
                    {
                        if (tokens[end].Kind == "{") { depth++; nested = true; }
                        if (tokens[end].Kind == "}") { depth--; if (depth == 0) break; }
                    }
                    if (end == tokens.Count) { Diagnostic("INCLUDE_UNCLOSED", "Referencia entre llaves sin cerrar.", token); complete = false; break; }
                    var first = i + 1 < end ? tokens[i + 1] : null;
                    var location = Loc(token.Start, tokens[end].End);
                    var literal = first is { Kind: "word" or "string", Literal: true } && first.Value.Length > 0
                        && !first.Value.StartsWith('&') && !char.IsDigit(first.Value[0]) && !nested;
                    reference = literal
                        ? new(AblReferenceKind.Include, first!.Value, location, context || end != i + 2)
                        : new(AblReferenceKind.Preprocessor, null, location, true);
                    if (!literal) Diagnostic("PREPROCESSOR_REFERENCE", "Macro/argumento/include compuesto sin expandir.", token);
                    else if (end != i + 2) Diagnostic("INCLUDE_ARGUMENTS", "Include con argumentos: solo se conserva su nombre; no se aplica sustitución.", token);
                    i = end;
                }
                else if (Is(token, "RUN") && i > runEnd)
                {
                    var previous = i > 0 ? tokens[i - 1] : null;
                    if (previous is not null && previous.Kind is not "." and not ":" and not "}" and not "directive" && !Is(previous, "THEN") && !Is(previous, "ELSE"))
                    { Diagnostic("RUN_CONTEXT", "Ocurrencia RUN fuera del contexto de sentencia soportado; no se enlaza como llamada.", token); continue; }
                    var end = i + 1;
                    while (end < tokens.Count && tokens[end].Kind != ".") end++;
                    if (end == tokens.Count)
                    { Diagnostic("RUN_UNCLOSED", "RUN sin terminador dentro del subconjunto; no se afirma análisis completo.", token); complete = false; break; }
                    runEnd = end;
                    var target = i + 1 < end ? tokens[i + 1] : null;
                    var unsupported = tokens.Skip(i + 2).Take(Math.Max(0, end - i - 2)).Any(t =>
                        t.Kind == "{" || t.Kind == "word" && new[] { "IN", "ON", "ASYNCHRONOUS", "SUPER", "STORED-PROCEDURE" }.Contains(t.Value, StringComparer.OrdinalIgnoreCase));
                    var literal = target is { Kind: "word" or "string", Literal: true } && !Is(target, "VALUE")
                        && !target.Value.Contains('{') && !target.Value.Contains('}') && !target.Value.StartsWith('&') && !unsupported;
                    var kind = !literal ? AblReferenceKind.Dynamic : Path.GetExtension(target!.Value).ToLowerInvariant() is ".p" or ".w" or ".r"
                        ? AblReferenceKind.RunExternal : AblReferenceKind.RunUnbound;
                    reference = new(kind, literal ? target!.Value : null, Loc(token.Start, tokens[end].End), context || !literal || previous?.Kind == "}");
                    if (kind == AblReferenceKind.Dynamic) Diagnostic("RUN_DYNAMIC", "RUN VALUE/macro/handle/remoto o forma no soportada: destino sin resolver.", token);
                    if (kind == AblReferenceKind.RunUnbound) Diagnostic("RUN_UNBOUND", "Nombre RUN sin archivo explícito: procedimiento interno/externo no resuelto.", token);
                }
                if (reference is null) continue;
                if (reference.Target?.Length > 4096)
                { Diagnostic("TARGET_BUDGET", "Nombre de referencia demasiado largo para resolverlo.", token); reference = reference with { Kind = AblReferenceKind.Dynamic, Target = null }; }
                if (references.Count == limits.MaxReferences)
                { Diagnostic("REFERENCE_BUDGET", "Presupuesto de referencias agotado; la extracción es parcial.", token); complete = false; break; }
                references.Add(reference);
            }
            return Result(complete);
        }
        catch (OperationCanceledException) { Diagnostic("CANCELLED", "Análisis cancelado; se conserva salida parcial y quedan tareas pendientes."); return Result(false); }
        catch (DecoderFallbackException) { Diagnostic("ENCODING_INVALID", "Bytes inválidos para la codificación explícita; no se sustituyen caracteres."); return Result(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Diagnostic("SOURCE_IO", "No se pudo leer la fuente: " + ex.GetType().Name); return Result(false); }
    }

    private static bool Is(Token? token, string value) => token?.Kind == "word" && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
    internal static bool TryEncoding(string? name, out Encoding encoding)
    {
        encoding = Encoding.UTF8;
        if(name?.Trim().ToLowerInvariant() is "windows-1252" or "cp1252") { encoding=StrictWindows1252Encoding.Instance;return true; }
        var code = name?.Trim().ToLowerInvariant() switch
        {
            "utf-8" or "utf8" => 65001, "iso-8859-1" or "latin1" => 28591,
            "us-ascii" or "ascii" => 20127, "utf-16le" or "utf-16" or "unicode" => 1200,
            "utf-16be" or "bigendianunicode" => 1201, _ => 0
        };
        if (code == 0) return false;
        encoding = Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); return true;
    }
    internal static (int CodePage, int Length) Bom(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0, 0 }) || bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) return (12000, 4);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) return (65001, 3);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) return (1200, 2);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) return (1201, 2);
        return (0, 0);
    }

    private static bool Lex(string text, List<Token> tokens, List<AblDiagnostic> diagnostics,
        Func<int, int, EvidenceLocation> loc, AblLimits limits, CancellationToken cancellation)
    {
        bool At(int i, string value) => i + value.Length <= text.Length && text.AsSpan(i, value.Length).SequenceEqual(value);
        bool Dot(int i) => text[i] == '.' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]) || At(i + 1, "/*"));
        bool FirstOnLine(int position)
        {
            for (var p = position - 1; p >= 0 && text[p] is not '\r' and not '\n'; p--)
                if (!char.IsWhiteSpace(text[p])) return false;
            return true;
        }
        var i = 0;
        while (i < text.Length)
        {
            if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            var start = i;
            if (At(i, "//") && (i == 0 || char.IsWhiteSpace(text[i - 1])))
            { while (i < text.Length && text[i] is not '\r' and not '\n') i++; continue; }
            if (At(i, "/*"))
            {
                i += 2; var depth = 1;
                while (i < text.Length && depth > 0)
                {
                    if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    if (At(i, "/*")) { depth++; i += 2; }
                    else if (At(i, "*/")) { depth--; i += 2; }
                    else i++;
                }
                if (depth > 0) { diagnostics.Add(new("COMMENT_UNCLOSED", "Comentario sin cerrar.", loc(start, i))); return false; }
                continue;
            }
            if (tokens.Count == limits.MaxTokens)
            { diagnostics.Add(new("TOKEN_BUDGET", "Presupuesto de tokens agotado.", loc(i, i + (char.IsSurrogatePair(text, i) ? 2 : 1)))); return false; }
            if (text[i] == '&' && FirstOnLine(i))
            {
                while (i < text.Length && text[i] is not '\r' and not '\n') i++;
                tokens.Add(new("directive", "", start, i)); continue;
            }
            if (text[i] is '\'' or '"')
            {
                var quote = text[i++]; var value = new StringBuilder(); var closed = false; var literal = true;
                while (i < text.Length)
                {
                    if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    var ch = text[i++];
                    if (ch == '~' && i < text.Length)
                    {
                        var escaped = text[i++];
                        if (escaped == '\r' && i < text.Length && text[i] == '\n') { i++; continue; }
                        if (escaped is '\r' or '\n') continue;
                        if (escaped != quote && escaped is not '~' and not '{' and not '}') literal = false;
                        value.Append(escaped); continue;
                    }
                    if (ch == quote)
                    {
                        if (i < text.Length && text[i] == quote) { value.Append(quote); i++; continue; }
                        closed = true; break;
                    }
                    value.Append(ch);
                }
                if (!closed) { diagnostics.Add(new("STRING_UNCLOSED", "Cadena sin cerrar.", loc(start, i))); return false; }
                tokens.Add(new("string", value.ToString(), start, i, literal)); continue;
            }
            if (text[i] == '~')
            {
                i++;
                if (i < text.Length && text[i] == '\r') { i++; if (i < text.Length && text[i] == '\n') i++; }
                else if (i < text.Length) i++;
                diagnostics.Add(new("ESCAPE_OUTSIDE", "Escape fuera de cadena sin normalizar; no se deduce un destino compuesto.", loc(start, i)));
                tokens.Add(new("unsupported", "", start, i, false)); continue;
            }
            if ("{}()[]:=,+".Contains(text[i]) || Dot(i))
            { var kind = text[i++].ToString(); tokens.Add(new(kind, kind, start, i)); continue; }
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && !"{}()[]:=,+~\"'".Contains(text[i]) && !Dot(i) && !At(i, "/*")) i++;
            tokens.Add(new("word", text[start..i], start, i));
        }
        return true;
    }
}
