using System.Globalization;
using System.Text.Json;

namespace Rag.Core;

// F3-H4: esquema tipado y versionado de los campos del catálogo (DAT-003, DAT-004), papel declarado de cada campo en
// búsqueda, filtros, devolución, presentación y seguridad (DAT-022) y contenido derivado con política y procedencia
// (DAT-012, DAT-013). El productor incluido es extractivo y determinista: copia fragmentos citados, no inventa texto.
public enum ResourceSchemaKind { Text = 1, Link, Integer, Decimal, Date, Boolean, Enum }
public enum DerivedWritePolicy { Replace = 1, Append, Skip }

public sealed record ResourceSchemaField(string Name, ResourceSchemaKind Kind, bool Required = false, bool Multiple = false,
    decimal? Min = null, decimal? Max = null, List<string>? EnumValues = null, List<string>? Roles = null);
public sealed record ResourceSchema(string LibraryId, long Revision, bool Strict, List<ResourceSchemaField> Fields);
public sealed record ResourceSchemaEffect(string Field, string Code, int Resources, string Detail);
public sealed record ResourceSchemaPreview(string Id, long FromRevision, ResourceSchema Proposed, List<ResourceSchemaEffect> Effects);
public sealed record ResourceDerivation(string Producer, string ProducerVersion, string Instruction, string InstructionVersion,
    List<string> SupportEvidenceIds, string DerivedFromVersionId);

public sealed partial class Workspace
{
    public static readonly string[] ResourceSchemaRoles = ["search", "filter", "return", "presentation", "security", "derived"];

    public ResourceSchema? ResourceSchemaFor(string libraryId) => CatalogLocked(state => (state.Schemas?.GetValueOrDefault(libraryId), false));

    /// <summary>DAT-004: declara el efecto de un cambio de esquema sobre valores, filtros y derivados antes de aplicarlo.</summary>
    public ResourceSchemaPreview PreviewResourceSchema(string libraryId, bool strict, IReadOnlyList<ResourceSchemaField> fields) =>
        CatalogLocked(state => (Preview(state, libraryId, strict, fields), false));

    public ResourceSchema ApplyResourceSchema(string libraryId, string previewId, bool strict, IReadOnlyList<ResourceSchemaField> fields) =>
        CatalogLocked(state =>
        {
            var preview = Preview(state, libraryId, strict, fields);
            if (preview.Id != previewId)
                throw new ResourceCatalogConflictException("El esquema o los valores cambiaron desde la vista previa. Revisa de nuevo sus efectos.");
            state.Schemas![libraryId] = preview.Proposed;
            return (preview.Proposed, true);
        });

    private ResourceSchemaPreview Preview(ResourceCatalogState state, string libraryId, bool strict, IReadOnlyList<ResourceSchemaField> fields)
    {
        Wire.Require(ValidLibraryId(libraryId) && fields.Count is >= 1 and <= 64 && fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() == fields.Count,
            "El esquema requiere 1-64 campos con nombres distintos.");
        foreach (var f in fields) ValidateSchemaField(f);
        var current = state.Schemas?.GetValueOrDefault(libraryId);
        var proposed = new ResourceSchema(libraryId, (current?.Revision ?? 0) + 1, strict,
            fields.Select(f => f with { Roles = (f.Roles ?? []).Order(StringComparer.Ordinal).ToList(), EnumValues = f.EnumValues?.ToList() })
                .OrderBy(f => f.Name, StringComparer.Ordinal).ToList());
        var entries = state.Entries.Values.Where(e => e.LibraryId == libraryId).ToList();
        var effects = new List<ResourceSchemaEffect>();
        var byName = proposed.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (var old in current?.Fields ?? [])
        {
            if (!byName.TryGetValue(old.Name, out var next))
            {
                var holders = entries.Count(e => e.Fields.Any(v => v.Name == old.Name));
                effects.Add(new(old.Name, strict ? "VALUES_REJECTED_BY_STRICT" : "VALUES_ORPHANED", holders, "El campo deja de estar declarado."));
                if ((old.Roles ?? []).Contains("filter")) effects.Add(new(old.Name, "FILTER_REMOVED", holders, "Los filtros sobre este campo dejan de estar disponibles."));
                if ((old.Roles ?? []).Contains("derived")) effects.Add(new(old.Name, "DERIVATION_TARGET_REMOVED", holders, "Las derivaciones dejan de tener destino."));
                continue;
            }
            if ((old.Roles ?? []).Contains("filter") && !(next.Roles ?? []).Contains("filter"))
                effects.Add(new(old.Name, "FILTER_REMOVED", entries.Count(e => e.Fields.Any(v => v.Name == old.Name)), "El campo deja de usarse en filtros."));
            if (!(old.Roles ?? []).Contains("security") && (next.Roles ?? []).Contains("security"))
                effects.Add(new(old.Name, "BECOMES_RESTRICTED", entries.Count(e => e.Fields.Any(v => v.Name == old.Name)), "El campo solo será visible para administradores."));
        }
        foreach (var field in proposed.Fields)
        {
            var invalid = entries.Count(e => e.Fields.SingleOrDefault(v => v.Name == field.Name) is { } v && SchemaValueError(field, v.Value) is not null);
            if (invalid > 0) effects.Add(new(field.Name, "VALUES_INVALID", invalid, "Valores existentes no cumplen el tipo, rango o lista declarados."));
            if (field.Required)
            {
                var missing = entries.Count(e => e.Fields.All(v => v.Name != field.Name));
                if (missing > 0) effects.Add(new(field.Name, "REQUIRED_MISSING", missing, "Recursos con catálogo que no tienen este campo obligatorio."));
            }
        }
        if (strict)
        {
            var undeclared = entries.SelectMany(e => e.Fields.Select(v => v.Name)).Where(n => !byName.ContainsKey(n)).Distinct(StringComparer.Ordinal);
            foreach (var name in undeclared.Order(StringComparer.Ordinal))
                if (effects.All(x => x.Field != name)) effects.Add(new(name, "VALUES_REJECTED_BY_STRICT", entries.Count(e => e.Fields.Any(v => v.Name == name)), "Campo no declarado en un esquema estricto."));
        }
        var id = Wire.Id("resource-schema-preview/1", libraryId, (current?.Revision ?? 0).ToString(CultureInfo.InvariantCulture),
            Wire.Encode(proposed), string.Join(";", entries.OrderBy(e => e.ResourceId, StringComparer.Ordinal)
                .Select(e => e.ResourceId + ":" + e.Revision.ToString(CultureInfo.InvariantCulture))));
        return new(id, current?.Revision ?? 0, proposed, effects.OrderBy(e => e.Field, StringComparer.Ordinal).ThenBy(e => e.Code, StringComparer.Ordinal).ToList());
    }

    private static void ValidateSchemaField(ResourceSchemaField f)
    {
        Wire.Require(ValidName(f.Name) && Enum.IsDefined(f.Kind), "Campo de esquema con nombre o tipo inválido.");
        Wire.Require((f.Roles ?? []).All(ResourceSchemaRoles.Contains) && (f.Roles ?? []).Distinct().Count() == (f.Roles ?? []).Count,
            "Papeles de campo válidos: " + string.Join(", ", ResourceSchemaRoles) + ".");
        Wire.Require(f.Kind == ResourceSchemaKind.Enum ? f.EnumValues is { Count: >= 1 and <= 100 } && f.EnumValues.All(ValidName) && f.EnumValues.Distinct().Count() == f.EnumValues.Count
            : f.EnumValues is null, "Solo un campo enum declara valores, y debe declarar 1-100 distintos.");
        Wire.Require(f.Min is null || f.Max is null || f.Min <= f.Max, "Rango con mínimo mayor que el máximo.");
        Wire.Require(!(f.Roles ?? []).Contains("security") || !(f.Roles ?? []).Contains("search"),
            "Un campo de seguridad no participa en la búsqueda de texto.");
    }

    /// <summary>Error de validación del valor frente al campo declarado, o null. Varios valores se escriben como arreglo JSON.</summary>
    internal static string? SchemaValueError(ResourceSchemaField field, string value)
    {
        List<string> values;
        if (field.Multiple)
        {
            try { values = JsonSerializer.Deserialize<List<string>>(value) ?? []; }
            catch (JsonException) { return "Un campo múltiple requiere un arreglo JSON de textos."; }
            if (values.Count is < 1 or > 50) return "Un campo múltiple admite 1-50 valores.";
        }
        else values = [value];
        foreach (var v in values)
        {
            switch (field.Kind)
            {
                case ResourceSchemaKind.Integer:
                    if (!long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) return "Se esperaba un entero.";
                    if (field.Min is { } imin && i < imin || field.Max is { } imax && i > imax) return "Entero fuera de rango.";
                    break;
                case ResourceSchemaKind.Decimal:
                    if (!decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)) return "Se esperaba un decimal con punto.";
                    if (field.Min is { } dmin && d < dmin || field.Max is { } dmax && d > dmax) return "Decimal fuera de rango.";
                    break;
                case ResourceSchemaKind.Date:
                    if (!DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "Se esperaba una fecha AAAA-MM-DD.";
                    break;
                case ResourceSchemaKind.Boolean:
                    if (v is not ("true" or "false")) return "Se esperaba true o false.";
                    break;
                case ResourceSchemaKind.Enum:
                    if (!field.EnumValues!.Contains(v, StringComparer.Ordinal)) return "Valor fuera de la lista declarada.";
                    break;
                case ResourceSchemaKind.Link:
                    if (!Uri.TryCreate(v, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(uri.UserInfo))
                        return "Se esperaba una URL http(s) absoluta sin credenciales.";
                    break;
                default:
                    if (field.Min is { } tmin && v.Length < tmin || field.Max is { } tmax && v.Length > tmax) return "Longitud de texto fuera de rango.";
                    break;
            }
        }
        return null;
    }

    /// <summary>Valida un valor contra el esquema vigente antes de escribirlo; sin esquema, solo el contrato base del catálogo.</summary>
    private static void RequireSchemaValue(ResourceCatalogState state, string libraryId, string name, ResourceFieldKind kind, string? value)
    {
        if (state.Schemas?.GetValueOrDefault(libraryId) is not { } schema) return;
        var field = schema.Fields.SingleOrDefault(f => f.Name == name);
        if (field is null) { Wire.Require(!schema.Strict, $"El esquema estricto no declara el campo «{name}»."); return; }
        Wire.Require(kind == ResourceFieldKind.Link == (field.Kind == ResourceSchemaKind.Link), $"El campo «{name}» se declaró como {field.Kind}.");
        if (value is null) { Wire.Require(!field.Required, $"El campo «{name}» es obligatorio."); return; }
        if (SchemaValueError(field, value) is { } error) throw new InvalidOperationException($"Campo «{name}»: {error}");
    }

    /// <summary>DAT-013: escribe contenido derivado solo en un campo declarado como derivado y según la política indicada.</summary>
    public ResourceCatalogView SetDerivedResourceField(string libraryId, string resourceId, long expectedRevision, string name, string value,
        DerivedWritePolicy policy, ResourceDerivation derivation)
    {
        Wire.Require(ValidName(name) && value.Length is >= 1 and <= 4000 && Enum.IsDefined(policy), "Campo, valor o política derivada fuera de contrato.");
        Wire.Require(ValidName(derivation.Producer) && derivation.ProducerVersion.Length is >= 1 and <= 40 && ValidName(derivation.Instruction)
            && derivation.InstructionVersion.Length is >= 1 and <= 40 && derivation.SupportEvidenceIds is { Count: >= 1 and <= 20 },
            "La derivación requiere productor, instrucción y versiones, y 1-20 citas que la sustenten.");
        var document = RequireVisibleResource(libraryId, resourceId);
        foreach (var evidence in derivation.SupportEvidenceIds)
            Wire.Require(ResolveDocumentLibraryCitation(libraryId, evidence).Document.ResourceId == resourceId, "Una cita de soporte no pertenece al recurso.");
        var stamped = derivation with { DerivedFromVersionId = document.VersionId, SupportEvidenceIds = derivation.SupportEvidenceIds.ToList() };
        return Change(libraryId, resourceId, expectedRevision, document, (entry, now, revision, state) =>
        {
            var schema = state.Schemas?.GetValueOrDefault(libraryId) ?? throw new InvalidOperationException("Declara un esquema antes de guardar contenido derivado.");
            var field = schema.Fields.SingleOrDefault(f => f.Name == name);
            Wire.Require(field is not null && (field.Roles ?? []).Contains("derived") && field.Kind == ResourceSchemaKind.Text,
                $"El campo «{name}» no está declarado como texto derivado.");
            var current = entry.Fields.SingleOrDefault(f => f.Name == name);
            if (current is not null && policy == DerivedWritePolicy.Skip)
                return new CatalogOutcome(entry, "Derived", name, ResourceFieldAuthority.Enrichment, derivation.Producer, "Skipped");
            if (current is not null && current.Authority > ResourceFieldAuthority.Enrichment)
                return new CatalogOutcome(entry with { History = Trim([.. entry.History, new(entry.Revision, "Derived", name, ResourceFieldAuthority.Enrichment, derivation.Producer, now, "AuthorityConflict")]) },
                    "Derived", name, ResourceFieldAuthority.Enrichment, derivation.Producer, "AuthorityConflict",
                    new ResourceCatalogConflictException($"El campo «{name}» lo fijó {current.Authority}; el contenido derivado no lo sustituye."));
            var text = policy == DerivedWritePolicy.Append && current is not null ? current.Value + "\n" + value : value;
            if (SchemaValueError(field, text) is { } error) throw new InvalidOperationException($"Campo «{name}»: {error}");
            var fields = entry.Fields.Where(f => f.Name != name).ToList();
            fields.Add(new(name, ResourceFieldKind.Text, text, ResourceFieldAuthority.Enrichment, derivation.Producer, revision, now, document.VersionId) { Derivation = stamped });
            return new CatalogOutcome(entry with { Fields = fields.OrderBy(f => f.Name, StringComparer.Ordinal).ToList() }, "Derived", name,
                ResourceFieldAuthority.Enrichment, derivation.Producer, policy.ToString());
        });
    }

    /// <summary>DAT-012, productor extractivo/1: une los primeros fragmentos citados del recurso, verificados contra el original.</summary>
    public ResourceCatalogView DeriveExtractiveSummary(string libraryId, string resourceId, long expectedRevision, string name,
        DerivedWritePolicy policy, int maxSegments)
    {
        Wire.Require(maxSegments is >= 1 and <= 10, "El resumen extractivo usa 1-10 fragmentos.");
        var evidenceIds = ResourceEvidenceIds(libraryId, resourceId).Take(maxSegments).ToList();
        Wire.Require(evidenceIds.Count > 0, "El recurso no tiene fragmentos citables.");
        var texts = evidenceIds.Select(id => ResolveDocumentLibraryCitation(libraryId, id).Segment.Text.Trim()).ToList();
        var summary = string.Join(" ", texts);
        if (summary.Length > 1200) summary = summary[..1200];
        return SetDerivedResourceField(libraryId, resourceId, expectedRevision, name, summary, policy,
            new ResourceDerivation("extractivo", "1", "primeros-fragmentos", "1", evidenceIds, ""));
    }

    private List<string> ResourceEvidenceIds(string libraryId, string resourceId)
    {
        var item = _store.Read(state => VisibleLibraryDocuments(RequireLibrary(state, libraryId)).SingleOrDefault(x => x.Document.ResourceId == resourceId))
            ?? throw new InvalidOperationException("Recurso ajeno a la publicación accesible.");
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        if (IsIndexedLibrary(library)) return IndexedResourceEvidenceIds(library, item);
        return LibraryWorkspace()._store.Read(state =>
        {
            var resource = RequireDocumentResult(state, item.ResultId).Resources.Single();
            var order = item.SegmentIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index, StringComparer.Ordinal);
            return resource.Segments.Where(s => order.ContainsKey(s.Id)).OrderBy(s => order[s.Id]).Select(s => s.EvidenceId).ToList();
        });
    }

    /// <summary>DAT-022: los campos con papel «security» solo se devuelven a quien administra.</summary>
    public ResourceCatalogView ReadResourceCatalog(string libraryId, string resourceId, bool includeRestricted)
    {
        var view = ReadResourceCatalog(libraryId, resourceId);
        if (includeRestricted || ResourceSchemaFor(libraryId) is not { } schema) return view;
        var restricted = schema.Fields.Where(f => (f.Roles ?? []).Contains("security")).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        return view with { Entry = view.Entry with { Fields = view.Entry.Fields.Where(f => !restricted.Contains(f.Name)).ToList(),
            History = view.Entry.History.Where(h => !restricted.Contains(h.Subject)).ToList() } };
    }
}
