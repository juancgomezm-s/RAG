namespace Rag.Core;

public sealed record AblControlAuditIssue(string Code, string Detail, string Action,
    string Scope, string? EvidenceId, EvidenceLocation? Location);
public sealed record AblControlAudit(string Version, string MapId, string SnapshotId, string ProfileId,
    long Generation, string UnitPath, long ByteOffset, string SourceSha256,
    bool SourceComplete, bool ContextUnknown, bool Truncated, bool RuntimeVerified,
    List<string> MissingProfileFields, AblControlContext Context, List<AblControlAuditIssue> Issues,
    int TotalIssues, int Offset, int PageSize, bool HasMore, string ScopeStatement);

public sealed partial class Workspace
{
    /// <summary>Read-only explanation of stored control limitations; never reparses or changes historical identities.</summary>
    public AblControlAudit AuditControlContext(string mapId, string unitPath, long byteOffset,
        int offset = 0, int take = 50, int maxParents = 128, CancellationToken cancellation = default) => _store.Read(state =>
    {
        Wire.Require(offset is >= 0 and <= 1000000 && take is >= 1 and <= 100, "Paginación de auditoría fuera de rango.");
        cancellation.ThrowIfCancellationRequested();
        var context = ControlContextInState(state, mapId, unitPath, byteOffset, maxParents);
        var map = state.ControlMaps[mapId];
        var snapshot = state.Snapshots[map.SnapshotId];
        var unit = map.UnitResultIds.Select(id => state.Controls[id]).Single(u => u.UnitPath == unitPath);
        var missing = snapshot.Profile.Unknowns();
        var issues = new List<AblControlAuditIssue>();
        void Add(string code, string detail, string action, string scope = "Unit", string? evidence = null, EvidenceLocation? location = null)
        { cancellation.ThrowIfCancellationRequested(); issues.Add(new(code, detail, action, scope, evidence, location)); }
        if (missing.Count > 0) Add("PROFILE_FIELDS_MISSING", string.Join(", ", missing),
            "Completar el perfil efectivo autorizado y regenerar explícitamente el análisis; no asumir valores del entorno.", "Profile");
        if (!unit.Analysis.Complete) Add("CONTROL_SOURCE_PARTIAL", $"Análisis parcial; {unit.Analysis.RemainingTokens} tokens restantes.",
            "Revisar los diagnósticos y el presupuesto o ampliar el subconjunto antes de regenerar; no declarar cobertura completa.");
        if (context.SelectedNodeId is null) Add("CONTROL_LOCATION_UNMAPPED", "No se encontró un nodo para este byte.",
            "Comprobar la ubicación frente a los bytes originales y el alcance analizado.", "Location");
        if (context.Truncated) Add("CONTROL_ANCESTRY_TRUNCATED", "El límite de padres interrumpió la consulta.",
            "Repetir la lectura con un presupuesto de padres mayor dentro del límite admitido.", "Location");
        for (var i = 0; i < unit.Analysis.Diagnostics.Count; i++)
        {
            var diagnostic = unit.Analysis.Diagnostics[i];
            if (diagnostic.Code is "CONTROL_RUNTIME_UNKNOWN" or "CONTROL_CONTEXT_UNKNOWN") continue;
            var action = diagnostic.Code switch
            {
                "CONTROL_INCLUDE" => "Consultar la procedencia del include y su perfil; el texto sin expandir no acredita el control efectivo.",
                "CONTROL_PREPROCESSOR" => "Cotejar defines y directivas con el perfil efectivo; no elegir una rama por inferencia.",
                "BYTE_BUDGET" or "TOKEN_BUDGET" or "CONTROL_BUDGET" => "Ajustar el presupuesto explícito y regenerar el análisis manteniendo el resultado parcial anterior.",
                _ => "Revisar la ubicación y la limitación registrada antes de ampliar el analizador o regenerar."
            };
            Add(diagnostic.Code, diagnostic.Message, action, "Unit", unit.EvidenceByItem.GetValueOrDefault("diagnostic:" + i), diagnostic.Location);
        }
        foreach (var node in unit.Analysis.Nodes.Where(n => n.Kind == "OpaqueDeclaration"))
            Add("OPAQUE_DECLARATION", "Declaración textual sin interpretación semántica; afecta al contexto de la unidad.",
                "Cotejar la declaración y ampliar su soporte de forma explícita; no quitar Unknown solo porque exista una guarda local.",
                "Unit", unit.EvidenceByItem.GetValueOrDefault(node.Id), node.Header);
        // Some legacy producers only stored the aggregate flag (for instance a macro inside a string).
        // Never invent a localized cause or claim all causes were enumerated.
        if (unit.Analysis.ContextUnknown) Add("STORED_CONTEXT_UNKNOWN", "El productor guardó contexto desconocido. Las causas visibles no garantizan ser exhaustivas.",
            "Conservar Unknown hasta resolver perfil, preprocesado y alcance mediante un nuevo análisis explícito.");
        if (context.Guards.Count == 0) Add("NO_LOCAL_GUARD", "No hay una guarda IF asociada en la ascendencia consultada.",
            "No interpretar la ausencia de guarda local como ejecución incondicional ni ausencia de filtros de datos.", "Location");
        Add("RUNTIME_NOT_VERIFIED", "Las guardas y manejadores son asociaciones textuales; no se evaluaron valores, flujo efectivo ni rollback.",
            "Contrastar con evidencia y revisión independiente; esta auditoría no ejecuta ABL ni acepta reglas.", "Runtime");
        var unknown = context.ContextUnknown || !unit.Analysis.Complete || context.Truncated;
        return new AblControlAudit("abl-control-audit/1", map.Id, map.SnapshotId, map.ProfileId, map.Generation,
            unit.UnitPath, byteOffset, unit.SourceSha256, unit.Analysis.Complete, unknown, context.Truncated, false,
            missing, context, issues.Skip(offset).Take(take).ToList(), issues.Count, offset, take, offset + take < issues.Count,
            "Auditoría de resultados almacenados: perfil declarado no equivale a perfil verificado externamente. Las causas de unidad pueden estar fuera de la ascendencia local. Sin cambios al contexto histórico, ejecución AVM o aceptación F2.");
    });
}
