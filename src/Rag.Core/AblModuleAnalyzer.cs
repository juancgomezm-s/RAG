using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Firma escalar explícita del módulo y referencias de llamada; sin ejecución o interpretación de valores.</summary>
public sealed class AblModuleAnalyzer
{
    public const string Version = "abl-modules/1";
    internal const string ExtractKind = "abl.modules.v1";
    internal const string MapKind = "abl.modules-map.v1";
    public AblModuleDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure, AblCallResult contracts,
        AblValueResult values, AblLimits? textLimits = null, AblModuleLimits? limits = null, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Wire.Require(structure.SnapshotId == snapshot.Id && structure.ProfileId == snapshot.Profile.Fingerprint && structure.UnitPath == unit.Path
            && structure.SourceSha256 == unit.Sha256 && contracts.StructureResultId == structure.Id && values.ContractResultId == contracts.Id
            && contracts.Analysis.Complete && values.Analysis.Complete && structure.Analysis.Complete, "Entradas entre módulos parciales/de otra revisión.");
        var parameters = structure.Analysis.Declarations.Where(d => d.Kind == AblDeclarationKind.Parameter && d.ScopeId == AblStructureAnalyzer.MainScope).OrderBy(d => d.Location.ByteOffset).ToList();
        var nonLocal = structure.Analysis.Calls.Where(c => c.Kind == AblCallKind.Run && c.Binding != AblLocalBinding.UniqueLocalDefinition).OrderBy(c => c.Location.ByteOffset).ToList();
        var checks = contracts.Analysis.Checks.ToDictionary(c => c.CallId, StringComparer.Ordinal);
        var parameterIds = new List<string>(); var callIds = new List<string>(); var diagnostics = new List<AblDiagnostic>();
        var complete = false; var supported = structure.Analysis.LocalBindingSafe && snapshot.Profile.Unknowns().Count == 0
            && Path.GetExtension(unit.Path).ToLowerInvariant() is ".p" or ".w"
            && parameters.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == parameters.Count;
        EvidenceLocation? entry = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation, (tokens, locate, lexed) =>
        {
            complete = lexed; if (tokens.Count > 0) entry = locate(tokens[0].Start, tokens[^1].End);
            var starts = tokens.Select((t, i) => (Offset: locate(t.Start, t.End).ByteOffset, Index: i)).ToDictionary(p => p.Offset, p => p.Index);
            foreach (var parameter in parameters)
            {
                cancellation.ThrowIfCancellationRequested();
                if (parameterIds.Count == limits.MaxParameters) { complete = false; diagnostics.Add(new("MODULE_BUDGET", "Presupuesto de parámetros de entrada agotado.", parameter.Location)); break; }
                parameterIds.Add(parameter.Id);
                var raw = new List<T>();
                if (starts.TryGetValue(parameter.Location.ByteOffset, out var start))
                    for (var p = start; p < tokens.Count && raw.Count <= 8 && locate(tokens[p].Start, tokens[p].End).ByteOffset < parameter.Location.ByteOffset + parameter.Location.ByteLength; p++) raw.Add(tokens[p]);
                bool Is(T token, string word) => token.Kind == "word" && token.Value.Equals(word, StringComparison.OrdinalIgnoreCase);
                supported &= parameter.DetailsComplete && parameter.TypeName is not null && raw.Count is 7 or 8
                    && Is(raw[0], "DEFINE") && new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(mode => Is(raw[1], mode)) && Is(raw[2], "PARAMETER")
                    && raw[^1].Kind == "." && (raw.Count == 7 || Is(raw[^2], "NO-UNDO"));
            }
            foreach (var call in nonLocal)
            {
                cancellation.ThrowIfCancellationRequested();
                if (callIds.Count == limits.MaxCalls) { complete = false; diagnostics.Add(new("MODULE_BUDGET", "Presupuesto de llamadas no locales agotado.", call.Location)); break; }
                callIds.Add(checks[call.Id].Id);
            }
        });
        complete &= lexical.Complete; supported &= complete && !lexical.References.Any(r => r.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor)
            && !lexical.Diagnostics.Any(d => d.Code == "PREPROCESSOR");
        diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM"));
        if (!supported) diagnostics.Add(new("MODULE_ENTRY_UNKNOWN", "Entrada del módulo fuera del subconjunto escalar explícito o perfil/preprocesado no confirmado.", entry));
        diagnostics.Add(new("MODULE_CONTEXT_UNKNOWN", "Los parámetros/correspondencias describen dependencias potenciales; sin valores, reaching definitions, orden, contexto de invocación o ejecución."));
        return new(complete, supported, entry, parameterIds, callIds, parameters.Count - parameterIds.Count, nonLocal.Count - callIds.Count, diagnostics, textLimits, limits);
    }
}
