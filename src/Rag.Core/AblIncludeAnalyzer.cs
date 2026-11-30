using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Marca referencias y rangos originales; no ejecuta el preprocesador ABL ni guarda texto expandido.</summary>
public sealed class AblIncludeAnalyzer
{
    public const string Version = "abl-include-origin/1";
    internal const string ExtractKind = "abl.includes.v1";
    internal const string MapKind = "abl.includes-map.v1";
    public AblIncludeDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblLimits? textLimits = null, AblIncludeLimits? limits = null,
        CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        var markers = new List<AblIncludeMarker>(); var diagnostics = new List<AblDiagnostic>(); var complete = false; var known = false;
        long contentOffset = 0, contentLength = 0; var remaining = 0;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation, (tokens, locate, lexed) =>
        {
            known = true; complete = lexed; contentOffset = locate(0, 0).ByteOffset; contentLength = unit.Bytes!.Value - contentOffset;
            var position = 0;
            for (; position < tokens.Count; position++)
            {
                cancellation.ThrowIfCancellationRequested(); var token = tokens[position];
                if (token.Kind is not ("{" or "directive") && !(token.Kind == "string" && (token.Value.Contains('{') || token.Value.Contains('}')))) continue;
                if (markers.Count >= limits.MaxMarkers) { complete = false; diagnostics.Add(new("INCLUDES_BUDGET", "Presupuesto de marcadores agotado.", locate(token.Start, token.End))); break; }
                var end = position; var kind = token.Kind == "directive" ? "Directive" : "ContextualString"; string? target = null;
                if (token.Kind == "{")
                {
                    var level = 1; var nested = false; end++;
                    while (end < tokens.Count && level > 0)
                    {
                        if (tokens[end].Kind == "{") { level++; nested = true; }
                        if (tokens[end].Kind == "}") level--;
                        if (level > 0) end++;
                    }
                    if (level > 0) { end = tokens.Count - 1; complete = false; kind = "Macro"; diagnostics.Add(new("INCLUDES_UNCLOSED", "Llaves sin cierre; no se fabrica una inclusión completa.", locate(token.Start, tokens[end].End))); }
                    else if (end == position + 1) kind = "EmptyReference";
                    else
                    {
                        var first = tokens[position + 1];
                        var literal = first.Kind is "word" or "string" && first.Literal && !first.Value.Contains('{') && !first.Value.Contains('}')
                            && !first.Value.StartsWith('&') && first.Value.Length is > 0 and <= 4096;
                        var safe = literal && Paths.SafeRelative(first.Value.Replace('\\', '/')) && !first.Value.Contains(':')
                            && Path.GetExtension(first.Value).Equals(".i", StringComparison.OrdinalIgnoreCase);
                        if (safe) target = first.Value;
                        kind = nested || first.Value.StartsWith('&') || first.Value.Length > 0 && char.IsDigit(first.Value[0]) ? "Macro"
                            : !safe ? "UnsupportedInclude" : end == position + 2 ? "Include" : "OpaqueInclude";
                    }
                }
                var location = locate(token.Start, tokens[end].End);
                markers.Add(new(Wire.Id("include-marker", location.ByteOffset.ToString(CultureInfo.InvariantCulture)), kind, target, location)); position = end;
            }
            remaining = tokens.Count - position;
        });
        complete &= lexical.Complete;
        diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "SOURCE_LINK" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "REFERENCE_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM"));
        var unknown = snapshot.Profile.Unknowns().Count > 0 || markers.Any(m => m.Kind is not ("Include" or "EmptyReference"));
        if (unknown) diagnostics.Add(new("INCLUDES_CONTEXT_UNKNOWN", "Perfil, directiva, argumento o macro no expandido: la proyección conserva huecos, sin decidir actividad."));
        diagnostics.Add(new("INCLUDES_SCOPE", "Procedencia segmentada candidata del subconjunto, sin PREPROCESS/COMPILE, texto expandido almacenado o validez AVM."));
        var space = lexical.Encoding is null ? 0 : lexical.Encoding.StartsWith("utf-16", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        return new(complete, known, unknown, contentOffset, contentLength, space, remaining, markers, diagnostics, textLimits, limits);
    }
}
