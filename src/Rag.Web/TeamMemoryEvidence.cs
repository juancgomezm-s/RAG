using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Rag.Core;

namespace Rag.Web;

/// <summary>Un archivo en una fuente de código registrada; sin texto si esa fuente ya no lo tiene.</summary>
internal sealed record TeamCodeFile(string Source, string? Text);

/// <summary>
/// El código que esta instalación tiene registrado: la carpeta fija, las carpetas gestionadas y la copia publicada de cada
/// repositorio. Cada fuente se lee solo si quien pide tiene permiso sobre ella.
/// </summary>
internal sealed class TeamCodeSources(string? root, ManagedCodeSources? folders, RepositoryCodeOperations? repositories, Func<HttpContext, string, bool> canRead)
{
    private const int MaximumBytes = 8 * 1024 * 1024;
    private const string Fixed = "carpeta", Folder = "carpeta:", Repository = "repositorio:";

    public IEnumerable<TeamCodeFile> Open(HttpContext http, string path, string? only)
    {
        if (!Paths.SafeRelative(path) || path.Contains(':')) yield break;
        if (root is not null && only is null or Fixed) yield return new(Fixed, Read(root, path));
        if (folders is not null)
            foreach (var (id, folder) in folders.ReadableFolders(id => (only is null || only == Folder + id) && canRead(http, id)))
                yield return new(Folder + id, Read(folder, path));
        if (repositories is not null)
            foreach (var (id, bytes) in repositories.CurrentFiles(path, id => (only is null || only == Repository + id) && canRead(http, id)))
                yield return new(Repository + id, bytes is null || bytes.Length > MaximumBytes ? null : TeamMemoryText.Decode(bytes));
    }

    private static string? Read(string folder, string path)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > MaximumBytes) return null;
            Paths.NoLinks(file.DirectoryName!);
            return TeamMemoryText.Decode(File.ReadAllBytes(file.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }
}

/// <summary>Una evidencia tal como la ve quien pide, con su estado ahora.</summary>
/// <param name="Estado">
/// vigente: se comprobó y sigue igual; cambio: el documento o el archivo está, pero ya no lo dice; no-encontrado: el archivo ya no está en
/// su fuente; no-disponible: el documento no está o no se puede abrir; sin-comprobar: no hay con qué compararla.
/// </param>
internal sealed record TeamEvidenceView(string Tipo, string Referencia, string? Revision, string? Nota)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Texto { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Estado { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Documento { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Pagina { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Enlace { get; init; }
    /// <summary>Dónde está ahora el texto citado, si se movió dentro del archivo.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Lineas { get; init; }
    [JsonIgnore] public bool PorRevisar => Estado is "cambio" or "no-encontrado";
}

/// <summary>Comprueba las evidencias de una respuesta con los permisos de quien pide. Cada una se mira una vez y hay un máximo por respuesta.</summary>
internal sealed partial class TeamEvidenceCheck(LocalWorkbench workbench, TeamCodeSources? code, HttpContext http, int limit)
{
    private readonly Dictionary<string, TeamEvidenceView> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _readable = new(StringComparer.Ordinal);
    private readonly Lazy<string?> _publication = new(() => workbench.Publication);
    private CancellationToken Token => http.RequestAborted;
    /// <summary>La publicación vigente al empezar la respuesta.</summary>
    public string? Publication => _publication.Value;
    /// <summary>Ya se comprobaron tantas como admite una respuesta.</summary>
    public bool Exhausted => _known.Count >= limit;

    [GeneratedRegex(@"^(?<path>.+?)(?::(?<from>\d{1,7})(?:-(?<to>\d{1,7}))?)?$", RegexOptions.CultureInvariant, 500)]
    private static partial Regex CodeReference();

    /// <summary>«src/A.cs:10-20» como ruta y primera línea.</summary>
    internal static (string Path, int Line, string? Lines) Code(string reference)
    {
        var match = CodeReference().Match(reference.Trim()); var from = match.Groups["from"]; var to = match.Groups["to"];
        return (match.Groups["path"].Value.Replace('\\', '/'), from.Success ? int.Parse(from.Value, CultureInfo.InvariantCulture) : 0,
            from.Success ? Range(int.Parse(from.Value, CultureInfo.InvariantCulture), int.Parse((to.Success ? to : from).Value, CultureInfo.InvariantCulture)) : null);
    }

    private static string Range(int from, int to) => from == to ? from.ToString(CultureInfo.InvariantCulture) : $"{from}-{to}";

    /// <summary>Si quien pide puede abrir hoy ese documento.</summary>
    public bool CanRead(string document)
    {
        if (!_readable.TryGetValue(document, out var known)) _readable[document] = known = workbench.CanReadDocument(document, Token);
        return known;
    }

    public TeamEvidenceView View(TeamMemoryEvidence evidence)
    {
        var plain = new TeamEvidenceView(evidence.Type, evidence.Reference, evidence.Revision, evidence.Note) { Texto = evidence.Quote };
        if (evidence.Type != "documento" && (evidence.Type != "codigo" || evidence.Quote is null)) return plain;
        var key = string.Join('\n', evidence.Type, evidence.Reference, evidence.Source, evidence.Quote, evidence.Passage);
        if (!_known.TryGetValue(key, out var found))
        {
            if (Exhausted) return plain with { Estado = "sin-comprobar" };
            Token.ThrowIfCancellationRequested();
            _known[key] = found = evidence.Type == "documento" ? Document(evidence, plain) : Code(evidence, plain);
        }
        return found with { Revision = evidence.Revision, Nota = evidence.Note };
    }

    private TeamEvidenceView Document(TeamMemoryEvidence evidence, TeamEvidenceView plain)
    {
        var current = TeamMemoryStore.DocumentCitation(evidence.Reference) is { } citation ? workbench.FindCurrentCitation(citation.CitationId, Token) : null;
        if (current is null && evidence is { Document: { } document, Passage: { } passage })
        {
            // El documento se publicó con cambios: la cita es otra aunque el pasaje siga igual.
            var (readable, moved) = workbench.FindPassage(document, passage, Token);
            if (readable && moved is null) return plain with { Estado = "cambio", Documento = document };
            current = moved;
        }
        return current is null ? plain with { Estado = "no-disponible" }
            : plain with { Referencia = current.ResultId + "/" + current.CitationId, Estado = "vigente", Documento = current.Document, Pagina = current.Page, Enlace = current.Link };
    }

    private TeamEvidenceView Code(TeamMemoryEvidence evidence, TeamEvidenceView plain)
    {
        var (path, line, lines) = Code(evidence.Reference);
        foreach (var file in code?.Open(http, path, evidence.Source) ?? [])
        {
            if (file.Text is not null && TeamMemoryText.Lines(file.Text, evidence.Quote!, line) is { } place)
                return plain with { Estado = "vigente", Lineas = Range(place.From, place.To) is var now && now != lines ? now : null };
            // Solo se puede decir que cambió lo que antes se encontró en esa misma fuente.
            if (evidence.Source is not null) return plain with { Estado = file.Text is null ? "no-encontrado" : "cambio" };
        }
        return plain with { Estado = "sin-comprobar" };
    }

    /// <summary>La fuente registrada que tiene ahora el texto citado, para poder avisar cuando deje de tenerlo.</summary>
    public string? SourceOf(TeamMemoryEvidence evidence)
    {
        var (path, line, _) = Code(evidence.Reference);
        return code?.Open(http, path, null).FirstOrDefault(file => file.Text is not null && TeamMemoryText.Lines(file.Text, evidence.Quote!, line) is not null)?.Source;
    }
}
