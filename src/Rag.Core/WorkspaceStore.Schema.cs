using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    internal static void ValidateSchemaDraft(AblSchemaDraft draft, InventoryEntry entry)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(Path.GetExtension(entry.Path).Equals(".df", StringComparison.OrdinalIgnoreCase) && draft.Objects is not null && draft.Diagnostics is not null
            && (long)draft.Objects.Count + (draft.Sequences?.Count ?? 0) + (draft.TriggerDeclarations?.Count ?? 0)
                + (draft.ValidationDeclarations?.Count ?? 0) <= draft.Limits.MaxObjects
            && draft.Objects.Sum(o => (long)o.IndexFields.Count) <= draft.Limits.MaxIndexFields
            && draft.RemainingTokens >= 0 && (!draft.Complete || draft.RemainingTokens == 0) && (draft.Complete || draft.Diagnostics.Count > 0), "Salida de esquema inválida/fuera de presupuesto.");
        bool Valid(EvidenceLocation l) => l.ByteOffset >= 0 && l.ByteLength > 0 && l.ByteLength <= entry.Bytes && l.ByteOffset <= entry.Bytes - l.ByteLength;
        var objects = draft.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var obj in draft.Objects)
        {
            Wire.Require(obj.Kind is "Database" or "Table" or "Field" or "Index" && obj.Name.Length is >= 1 and <= 128 && Valid(obj.Location), "Objeto .df inválido/fuera de bytes.");
            Wire.Require(obj.Database is null || obj.Database.Length is >= 1 and <= 128, "Contexto DATABASE inválido.");
            Wire.Require(obj.Kind is "Field" or "Index" ? obj.ParentId is not null && seen.Contains(obj.ParentId) && objects[obj.ParentId].Kind == "Table"
                && string.Equals(objects[obj.ParentId].Database, obj.Database, StringComparison.OrdinalIgnoreCase) : obj.ParentId is null, "Objeto .df sin tabla anterior/coherente.");
            Wire.Require(obj.Kind == "Field" ? obj.TypeName is not null && AblSchemaAnalyzer.Types.Contains(obj.TypeName) && (obj.Extent is null or >= 0) : obj.TypeName is null && obj.Extent is null && obj.Mandatory is null, "Tipo/extent/MANDATORY fuera de FIELD.");
            Wire.Require(obj.Kind == "Index" ? obj.IndexFields.Count > 0 : obj.IndexFields.Count == 0 && obj.Unique is null && obj.Primary is null && obj.Inactive is null, "Atributos de índice incoherentes.");
            Wire.Require(obj.WordIndex is null || obj.Kind == "Index" && obj.WordIndex == true, "WORD fuera de un índice declarado.");
            foreach (var field in obj.IndexFields)
            {
                Wire.Require(field.Abbreviated is null or true, "ABBREVIATED no declarado explícitamente.");
                Wire.Require(Valid(field.Location) && field.Location.ByteOffset >= obj.Location.ByteOffset
                    && field.Location.ByteOffset + field.Location.ByteLength <= obj.Location.ByteOffset + obj.Location.ByteLength
                    && seen.Contains(field.FieldId) && objects[field.FieldId].Kind == "Field" && objects[field.FieldId].ParentId == obj.ParentId
                    && objects[field.FieldId].Name.Equals(field.Name, StringComparison.OrdinalIgnoreCase) && field.Direction is "ASCENDING" or "DESCENDING", "Campo de índice sin definición/rango/dirección coherente.");
            }
            Wire.Require(obj.IndexFields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == obj.IndexFields.Count, "Campo de índice duplicado.");
            Wire.Require(seen.Add(obj.Id), "Identidad de esquema duplicada.");
        }
        bool Name(string value) => value.Length is >= 1 and <= 128 && (char.IsLetter(value[0]) || value[0] == '_')
            && value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
        bool Number(string value) => value == "?" || value.Length is >= 1 and <= 21
            && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            && number.ToString(CultureInfo.InvariantCulture) == value;
        foreach (var sequence in draft.Sequences ?? [])
        {
            Wire.Require(Name(sequence.Name) && (sequence.Database is null || Name(sequence.Database)) && Valid(sequence.Location)
                && Number(sequence.Initial) && Number(sequence.Increment) && (sequence.Minimum is null || Number(sequence.Minimum))
                && (sequence.Maximum is null || Number(sequence.Maximum)), "Secuencia fuera del subconjunto declarado/rango físico.");
        }
        foreach (var trigger in draft.TriggerDeclarations ?? [])
        {
            Wire.Require(objects.TryGetValue(trigger.OwnerId, out var owner) && owner.Kind is "Table" or "Field"
                && Valid(trigger.Location) && trigger.Location.ByteOffset >= owner.Location.ByteOffset
                && trigger.Location.ByteOffset + trigger.Location.ByteLength <= owner.Location.ByteOffset + owner.Location.ByteLength
                && (owner.Kind == "Field" ? trigger.Event == SchemaTriggerEvent.Assign
                    : trigger.Event is SchemaTriggerEvent.Create or SchemaTriggerEvent.Delete or SchemaTriggerEvent.Find or SchemaTriggerEvent.Write),
                "Trigger sin propietario/evento/rango coherente.");
            Wire.Require(trigger.DeclaredCrc is null || trigger.DeclaredCrc.Length is >= 1 and <= 10 && trigger.DeclaredCrc.All(char.IsAsciiDigit),
                "CRC declarado fuera del subconjunto.");
            Wire.Require(trigger.Procedure is null || trigger.Procedure.Length <= 512 && Paths.SafeRelative(trigger.Procedure)
                && !trigger.Procedure.Any(c => char.IsControl(c) || ":{}&$%*?<>|".Contains(c)), "Procedimiento de trigger inseguro.");
        }
        var validationKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in draft.ValidationDeclarations ?? [])
        {
            Wire.Require(declaration is not null && declaration.OwnerId is { Length: 64 }
                && objects.TryGetValue(declaration.OwnerId, out var owner)
                && owner.Kind is "Table" or "Field" && declaration.Kind is "VALEXP" or "VALMSG"
                && declaration.Text is not null && declaration.Text.Length <= AblEvidenceMaxRangeBytes
                && declaration.Location is not null && Valid(declaration.Location) && declaration.Location.ByteLength <= AblEvidenceMaxRangeBytes
                && declaration.Location.ByteOffset >= owner.Location.ByteOffset
                && declaration.Location.ByteOffset + declaration.Location.ByteLength <= owner.Location.ByteOffset + owner.Location.ByteLength
                && declaration.Id == Wire.Id("schema-validation-declaration/1", owner.Id, declaration.Kind,
                    declaration.Location.ByteOffset.ToString(CultureInfo.InvariantCulture),
                    declaration.Location.ByteLength.ToString(CultureInfo.InvariantCulture))
                && validationKeys.Add(declaration.OwnerId + ":" + declaration.Kind),
                "Declaración VALEXP/VALMSG sin propietario, literal, identidad o rango citable coherente.");
        }
        var items = SchemaItems(draft).ToList(); Wire.Require(items.Select(i => i.Id).Distinct().Count() == items.Count, "Evidencia de esquema duplicada.");
        foreach (var d in draft.Diagnostics) Wire.Require(d.Location is null || Valid(d.Location), "Diagnóstico .df fuera de bytes.");
    }
}

public sealed partial class WorkspaceStore
{
    private static bool SchemaProducer(string kind, string version, bool map) => version switch
    {
        AblSchemaAnalyzer.Version => kind == (map ? AblSchemaAnalyzer.MapKind : AblSchemaAnalyzer.ExtractKind),
        AblSchemaAnalyzer.HeaderPreviousVersion => kind == (map ? AblSchemaAnalyzer.MapKind : AblSchemaAnalyzer.ExtractKind),
        AblSchemaAnalyzer.PreviousVersion => kind == (map ? AblSchemaAnalyzer.PreviousMapKind : AblSchemaAnalyzer.PreviousExtractKind),
        AblSchemaAnalyzer.LegacyVersion => kind == (map ? AblSchemaAnalyzer.LegacyMapKind : AblSchemaAnalyzer.LegacyExtractKind),
        _ => false
    };

    private static void ValidateSchemaState(WorkspaceState state)
    {
        foreach (var (id, result) in state.Schemas)
        {
            Wire.Require(id == result.Id, "Identidad de esquema alterada.");
            Wire.Require(state.Tasks.TryGetValue(result.TaskId, out var task), "Esquema sin productor.");
            Wire.Require(SchemaProducer(task.Kind, result.AdapterVersion, false) && task.UnitPath == result.UnitPath && task.SnapshotId == result.SnapshotId
                && task.ProfileId == result.ProfileId && task.Generation == result.Generation && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && task.DependsOn.Count == 0, "Esquema mezcla procedencia/intentos.");
            Wire.Require(result.AdapterVersion != AblSchemaAnalyzer.LegacyVersion || result.Analysis.Sequences is null
                && result.Analysis.TriggerDeclarations is null && result.Analysis.Objects.All(o => o.WordIndex is null
                    && o.IndexFields.All(f => f.Abbreviated is null)),
                "El esquema legacy declara capacidades de otro motor.");
            Wire.Require(AblSchemaAnalyzer.ExtractsValidationDeclarations(result.AdapterVersion) || result.Analysis.ValidationDeclarations is null,
                "Un resultado histórico de esquema no puede declarar VALEXP/VALMSG de la versión nueva.");
            var snapshot = state.Snapshots[result.SnapshotId]; var unit = snapshot.Entries.Single(e => e.Path == result.UnitPath);
            Wire.Require(unit.Sha256 == result.SourceSha256 && result.DeclaredSchemaVersion == snapshot.Profile.SchemaVersion, "Esquema atribuido a otro hash/perfil.");
            Workspace.ValidateSchemaDraft(result.Analysis, unit); var items = Workspace.SchemaItems(result.Analysis).ToList();
            Wire.Require(items.Count == result.EvidenceByItem.Count, "Evidencia .df adicional/faltante.");
            foreach (var item in items)
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId), "Definición .df sin referencia de evidencia.");
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Definición .df sin evidencia.");
                Wire.Require(evidence.Location == item.Location && evidence.UnitPath == result.UnitPath && evidence.Support == Support.Extraido
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == result.Attempt, "Evidencia .df de otro objeto/productor/intento.");
            }
        }
        foreach (var (id, map) in state.SchemaMaps)
        {
            Wire.Require(id == map.Id, "Identidad de mapa de esquema alterada.");
            Wire.Require(state.Tasks.TryGetValue(map.TaskId, out var task), "Mapa de esquema sin productor.");
            Wire.Require(state.StructureMaps.TryGetValue(map.StructureMapId, out var structure), "Mapa de esquema sin estructura.");
            map.Limits.Validate(); var snapshot = state.Snapshots[map.SnapshotId];
            Wire.Require(SchemaProducer(task.Kind, map.AdapterVersion, true) && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts
                && structure.SnapshotId == map.SnapshotId && structure.ProfileId == map.ProfileId && structure.Generation == map.Generation
                && task.DependsOn.Contains(structure.TaskId) && map.DeclaredSchemaVersion == snapshot.Profile.SchemaVersion, "Mapa de esquema mezcla procedencia.");
            Wire.Require(map.SchemaResultIds.Count is >= 1 and <= 1000 && map.SchemaResultIds.Distinct().Count() == map.SchemaResultIds.Count
                && map.SchemaUnitPaths.Count == map.SchemaResultIds.Count && map.SchemaUnitPaths.SequenceEqual(map.SchemaUnitPaths.Order(StringComparer.Ordinal))
                && (task.Key == (map.AdapterVersion == AblSchemaAnalyzer.Version ? AblSchemaAnalyzer.Version + ":" : "") + Workspace.SchemaMapSelectionKey(map.SchemaUnitPaths, structure.TaskId)
                    || structure.AdapterVersion == AblStructureAnalyzer.LegacyVersion && task.Key == Wire.Hash(Wire.Encode(map.SchemaUnitPaths)))
                && task.DependsOn.Count == map.SchemaResultIds.Count + 1, "Selección de esquema alterada.");
            var units = map.SchemaResultIds.Select(unitId => state.Schemas[unitId]).ToList();
            Wire.Require(units.Select(u => u.UnitPath).SequenceEqual(map.SchemaUnitPaths) && units.All(u => u.AdapterVersion == map.AdapterVersion && u.Analysis.Complete && u.SnapshotId == map.SnapshotId
                && u.ProfileId == map.ProfileId && u.Generation == map.Generation && task.DependsOn.Contains(u.TaskId)), "Mapa de esquema con entradas parciales/ajenas.");
            Wire.Require(map.Objects.Count <= map.Limits.MaxObjects && map.Objects.Count == units.Sum(u => u.Analysis.Objects.Count)
                && map.Objects.Sum(o => (long)o.Definition.IndexFields.Count) <= map.Limits.MaxIndexFields, "Objetos de mapa fuera de presupuesto/incompletos.");
            var expectedObjects = units.SelectMany(u => u.Analysis.Objects.Select(o => new AblSchemaMapObject(Wire.Id(u.Id, o.Id), o.Id, u.Id, o, u.EvidenceByItem[o.Id]))).ToList();
            Wire.Require(Wire.Encode(map.Objects) == Wire.Encode(expectedObjects), "Mapa alteró definición/evidencia/identidad de objetos.");
            var expectedBindings = Workspace.BuildSchemaBindings(map.Objects, structure.UnitResultIds.Select(unitId => state.StructureUnits[unitId]).ToList(), snapshot.Profile, map.Limits);
            Wire.Require(map.Bindings.Count == expectedBindings.Count && map.Bindings.Select(b => b.Id).Distinct().Count() == map.Bindings.Count, "Vinculaciones de esquema incompletas/duplicadas.");
            for (var i = 0; i < map.Bindings.Count; i++)
            {
                var binding = map.Bindings[i]; Wire.Require(Wire.Encode(binding with { EvidenceId = "" }) == Wire.Encode(expectedBindings[i]), "Vinculación/candidatos/estado alterados.");
                Wire.Require(state.Evidence.TryGetValue(binding.EvidenceId, out var evidence), "Vinculación sin evidencia de relación.");
                Wire.Require(state.Evidence.TryGetValue(binding.SourceEvidenceId, out var source), "Vinculación sin evidencia de origen.");
                Wire.Require(evidence.Support == Support.Inferido && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == map.Attempt
                    && evidence.Location == source.Location && evidence.UnitPath == source.UnitPath, "Vinculación promueve soporte o mezcla evidencia.");
            }
        }
    }
}
