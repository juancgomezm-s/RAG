namespace Rag.Core;

public static class AblDataOriginPropagationQueries
{
    public static AblDataOriginWitness Witness(AblDataOriginPropagationResult result, string originId, string targetNodeId)
    {
        ArgumentNullException.ThrowIfNull(result);
        Wire.Text(originId, "origen");
        Wire.Text(targetNodeId, "nodo destino");
        var byId = result.States.ToDictionary(x => x.StateId, StringComparer.Ordinal);
        var target = result.States.SingleOrDefault(x => x.OriginId == originId && x.NodeId == targetNodeId);
        Wire.Require(target is not null, "No existe ese par origen/nodo en el resultado de propagacion.");
        var reverse = new List<AblDataOriginState>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = target!;
        while (true)
        {
            Wire.Require(seen.Add(current.StateId), "Testigo de propagacion contiene un ciclo interno.");
            reverse.Add(current);
            if (current.ParentStateId is null)
            {
                var seed = result.Seeds.SingleOrDefault(x => x.OriginId == originId && x.NodeId == originId);
                Wire.Require(current.OriginId == current.NodeId && current.ViaRelationId is null && current.Hops == 0
                    && seed is not null && current.OriginEvidenceId == seed.EvidenceId && current.NodeEvidenceId == seed.EvidenceId,
                    "Raiz del testigo no corresponde al origen citado.");
                break;
            }
            Wire.Require(byId.TryGetValue(current.ParentStateId, out var parent) && parent.OriginId == originId
                && current.Hops == parent.Hops + 1 && current.ViaRelationId is not null
                && current.OriginEvidenceId == parent.OriginEvidenceId
                && current.RelationSourceEvidenceId == parent.NodeEvidenceId
                && current.RelationTargetEvidenceId == current.NodeEvidenceId,
                "Testigo de propagacion con padre, extremos o relacion invalidos.");
            current = parent;
        }
        reverse.Reverse();
        Wire.Require(reverse[0].OriginId == originId && reverse[^1].NodeId == targetNodeId,
            "Testigo no conserva los extremos solicitados.");
        return new(result.Id, originId, targetNodeId, result.Stable, result.StopReasons, reverse,
            "Testigo unico determinista seleccionado por descubrimiento; conserva solo las citas de esa ruta, no fusiona rutas alternativas ni demuestra causalidad/ejecucion.");
    }
}