using System.Globalization;
using System.Text;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Expansión léxica limitada de macros/argumentos explícitos de un perfil; no ejecuta el preprocesador ABL.</summary>
public sealed class AblIncludePreprocessingAnalyzer
{
    public const string Version = "abl-include-preprocess/2";
    internal const string ExtractKind = "abl.includes-preprocess.v2";
    internal const string MapKind = "abl.includes-preprocess-map.v2";
    private const int MaxArguments = 32;
    private const int MaxArgumentValueBytes = 512;
    private const int MaxProfileDefineBytes = 4096;

    public AblProfileIncludeDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblLimits? textLimits = null,
        AblIncludeLimits? limits = null, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        var markers = new List<AblProfileIncludeMarker>(); var diagnostics = new List<AblDiagnostic>();
        var complete = false; var contentKnown = false; var contextUnknown = snapshot.Profile.Unknowns().Count > 0;
        long contentOffset = 0, contentLength = 0; var remaining = 0; var spaceBytes = 0;
        var profile = snapshot.Profile;
        var lex = new AblAnalyzer().AnalyzeWithTokenText(snapshot, unit, textLimits, cancellation, (tokens, locate, lexed, text) =>
        {
            complete = lexed; contentKnown = lexed; contentOffset = locate(0, 0).ByteOffset;
            contentLength = unit.Bytes.GetValueOrDefault() - contentOffset;
            var encoding = EncodingFor(profile.EncodingName);
            if (encoding is not null) spaceBytes = encoding.GetByteCount(" ");
            var hasDirective = tokens.Any(t => t.Kind == "directive");
            if (hasDirective)
            {
                contextUnknown = true;
                diagnostics.Add(new("INCLUDES_PROFILE_DIRECTIVE_OPAQUE", "La unidad contiene directivas locales; no se evalúan definiciones, ramas ni orden de macros."));
            }
            var position = 0;
            for (; position < tokens.Count; position++)
            {
                cancellation.ThrowIfCancellationRequested(); var token = tokens[position];
                if (token.Kind == "string" && token.Literal && token.Start + 1 <= token.End - 1
                    && text[(token.Start + 1)..(token.End - 1)] == token.Value)
                {
                    foreach (var use in FindBraceUses(token.Value, token.Start + 1))
                    {
                        var kind = hasDirective ? "OpaqueMacro" : use.Kind;
                        if (!Add(kind, null, use.Name, use.Ordinal, [], use.Start, use.End)) return;
                    }
                    continue;
                }
                if (token.Kind != "{") continue;
                var end = position + 1; var depth = 1; var nested = false;
                for (; end < tokens.Count; end++)
                {
                    if (tokens[end].Kind == "{") { depth++; nested = true; }
                    if (tokens[end].Kind == "}") { depth--; if (depth == 0) break; }
                }
                if (end >= tokens.Count)
                {
                    complete = false; contextUnknown = true;
                    diagnostics.Add(new("INCLUDES_UNCLOSED", "Llaves sin cierre; no se fabrica una expansión."));
                    break;
                }
                var location = locate(token.Start, tokens[end].End);
                var innerCount = end - position - 1;
                if (innerCount == 0)
                {
                    if (!Add("EmptyReference", null, null, null, [], token.Start, tokens[end].End)) return;
                }
                else if (!nested && innerCount == 1 && tokens[position + 1].Kind == "word"
                    && ParseMacro(tokens[position + 1].Value, out var macroName))
                {
                    var kind = hasDirective ? "OpaqueMacro" : "MacroReference";
                    if (!Add(kind, null, macroName, null, [], token.Start, tokens[end].End)) return;
                }
                else if (!nested && innerCount == 1 && tokens[position + 1].Kind == "word"
                    && int.TryParse(tokens[position + 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal)
                    && ordinal is >= 1 and <= MaxArguments)
                {
                    var kind = hasDirective ? "OpaqueMacro" : "PositionalArgument";
                    if (!Add(kind, null, null, ordinal, [], token.Start, tokens[end].End)) return;
                }
                else if (!nested && TryInclude(tokens, position, end, locate, text, out var target, out var arguments, out var argsSupported))
                {
                    var safe = SafeTarget(target);
                    if (safe && argsSupported && !hasDirective)
                        Add("Include", target, null, null, arguments, token.Start, tokens[end].End);
                    else
                    {
                        contextUnknown = true;
                        var kind = !safe ? "UnsupportedInclude" : "OpaqueInclude";
                        Add(kind, safe ? target : null, null, null, [], token.Start, tokens[end].End);
                    }
                }
                else
                {
                    contextUnknown = true;
                    Add("OpaqueMacro", null, null, null, [], token.Start, tokens[end].End);
                }
                position = end;
            }
            remaining = Math.Max(0, tokens.Count - position - 1);

            bool Add(string kind, string? target, string? name, int? ordinal, List<AblProfileIncludeArgument> args, int start, int end)
            {
                cancellation.ThrowIfCancellationRequested();
                if (markers.Count >= limits.MaxMarkers)
                {
                    complete = false; contextUnknown = true;
                    diagnostics.Add(new("INCLUDES_BUDGET", "Presupuesto de marcadores agotado.", locate(start, end)));
                    return false;
                }
                var range = locate(start, end);
                var id = Wire.Id("profile-include-marker/2", range.ByteOffset.ToString(CultureInfo.InvariantCulture), range.ByteLength.ToString(CultureInfo.InvariantCulture));
                markers.Add(new(id, kind, target, name, ordinal, args, range));
                if (kind is "OpaqueMacro" or "OpaqueInclude" or "UnsupportedInclude")
                {
                    contextUnknown = true;
                    diagnostics.Add(new("INCLUDES_PROFILE_UNRESOLVED", "Macro, argumento o inclusión fuera del subconjunto verificable; permanece opaca.", range));
                }
                return true;
            }
        });
        complete &= lex.Complete;
        diagnostics.AddRange(lex.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "SOURCE_LINK" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "REFERENCE_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM" or "STRING_UNCLOSED"));
        if (profile.Defines is null)
        { contextUnknown = true; diagnostics.Add(new("INCLUDES_PROFILE_DEFINES_UNKNOWN", "El perfil no declara defines; las referencias de macro no se sustituyen.")); }
        else if (profile.Unknowns().Count > 0)
        { contextUnknown = true; diagnostics.Add(new("INCLUDES_PROFILE_INCOMPLETE", "El perfil contiene campos no declarados; los resultados no se presentan como completos.")); }
        if (!complete && diagnostics.Count == 0) diagnostics.Add(new("INCLUDES_PROFILE_PARTIAL", "La extracción léxica quedó incompleta."));
        return new(complete, contentKnown, contextUnknown, contentOffset, contentLength, spaceBytes, remaining,
            markers, diagnostics, textLimits, limits, profile.Fingerprint);
    }

    private static bool TryInclude(IReadOnlyList<T> tokens, int start, int end, Func<int, int, EvidenceLocation> locate,
        string text, out string target, out List<AblProfileIncludeArgument> arguments, out bool supported)
    {
        target = ""; arguments = []; supported = false;
        if (start + 1 >= end) return false;
        var file = tokens[start + 1];
        if (file.Kind is not ("word" or "string") || !file.Literal || file.Value.Length is 0 or > 4096) return false;
        target = file.Value;
        var args = tokens.Skip(start + 2).Take(end - start - 2).ToList();
        if (args.Count == 0) { supported = true; return true; }
        if (args.Count > MaxArguments * 3) return true;
        if (args[0].Kind == "word" && args[0].Value.StartsWith('&'))
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < args.Count; i += 3)
            {
                if (i + 2 >= args.Count || args[i].Kind != "word" || !ParseMacro(args[i].Value, out var name)
                    || args[i + 1].Kind != "=" || args[i + 2].Kind != "string" || !args[i + 2].Literal
                    || !PlainArgument(args[i + 2].Value) || !names.Add(name)) return true;
                var value = args[i + 2];
                if (value.Start + 1 > value.End - 1 || text[(value.Start + 1)..(value.End - 1)] != value.Value) return true;
                arguments.Add(new("Named", null, name, locate(value.Start + 1, value.End - 1)));
            }
            supported = true; return true;
        }
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Kind != "word" || arg.Value.StartsWith('&') || !PlainArgument(arg.Value)) return true;
            arguments.Add(new("Positional", i + 1, null, locate(arg.Start, arg.End)));
        }
        supported = true; return true;
    }

    private static IEnumerable<(string Kind, string? Name, int? Ordinal, int Start, int End)> FindBraceUses(string value, int absoluteStart)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '{') continue;
            var close = value.IndexOf('}', i + 1); if (close < 0) yield break;
            var inside = value[(i + 1)..close];
            if (ParseMacro(inside, out var name)) yield return ("MacroReference", name, null, absoluteStart + i, absoluteStart + close + 1);
            else if (int.TryParse(inside, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) && ordinal is >= 1 and <= MaxArguments)
                yield return ("PositionalArgument", null, ordinal, absoluteStart + i, absoluteStart + close + 1);
            else yield return ("OpaqueMacro", null, null, absoluteStart + i, absoluteStart + close + 1);
            i = close;
        }
    }

    internal static bool ParseMacro(string value, out string name)
    {
        name = "";
        if (value.Length < 2 || value[0] != '&') return false;
        var candidate = value[1..];
        if (candidate.Length is < 1 or > 128 || !(char.IsAsciiLetter(candidate[0]) || candidate[0] == '_')
            || candidate.Skip(1).Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))) return false;
        name = candidate; return true;
    }

    internal static bool PlainArgument(string value) => value.Length is > 0 and <= MaxArgumentValueBytes
        && (char.IsAsciiLetter(value[0]) || value[0] == '_' || char.IsAsciiDigit(value[0]))
        && value.Skip(1).All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.');

    internal static bool SafeProfileDefine(string value, Encoding encoding)
    {
        try
        {
            var strict = encoding.CodePage == 1252 ? StrictWindows1252Encoding.Instance : Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var bytes = strict.GetByteCount(value);
            return bytes is > 0 and <= MaxProfileDefineBytes && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.' or '/')
                && !value.Contains("..", StringComparison.Ordinal);
        }
        catch (EncoderFallbackException) { return false; }
    }

    internal static Encoding? EncodingFor(string? name)
    {
        if (!AblAnalyzer.TryEncoding(name, out var encoding)) return null;
        try { return encoding.CodePage == 1252 ? StrictWindows1252Encoding.Instance : Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
        catch (ArgumentException) { return null; }
    }

    internal static bool SafeTarget(string target) => target.Length is > 0 and <= 4096
        && Paths.SafeRelative(target.Replace('\\', '/')) && !target.Contains(':')
        && Path.GetExtension(target).Equals(".i", StringComparison.OrdinalIgnoreCase);
}
