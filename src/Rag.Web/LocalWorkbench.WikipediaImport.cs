using System.Text.Json;
using Rag.Core;
namespace Rag.Web;

internal sealed record WikipediaImportInput(string? Id, bool Visible = false);
internal sealed record WikipediaUploadFile(string Path, byte[] Bytes);

internal sealed partial class LocalWorkbench
{
    internal const int WikipediaUploadMaximumBytes = 24 * 1024 * 1024;
    private sealed record WikiFile(string Path, string Sha256);
    private sealed record WikiPreview(Guid Batch, string Library, string BasePlan, string? PreviousPublication,
        string Profile, string ManifestSha256, List<WikiFile> Files);
    private string WikiStaging => Path.Combine(_store.DirectoryPath, "wikipedia-imports");
    private string WikiStage(string id) { ValidateId(id); return WikipediaOffline.Child(WikiStaging, id); }
    private static void WikiName(string name)
    {
        Wire.Require(name.Length is > 0 and <= 220 && !Path.IsPathRooted(name) && !name.Contains('\\') && !name.Contains(':')
            && !name.Any(char.IsControl) && name.Split('/').Length <= 4
            && !name.Split('/').Any(p => p is "" or "." or ".." || p != p.TrimEnd(' ', '.'))
            && (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)), "Nombre, profundidad o formato de archivo no admitido.");
    }

    public object PreviewWikipediaImport(List<WikipediaUploadFile> files, CancellationToken token)
    {
        Wire.Require(ProductManageable && _embeddings is not null, "Configura una biblioteca administrada y su perfil de embeddings antes de cargar el paquete.");
        Wire.Require(files.Count is > 0 and <= 64 && files.Sum(f => (long)f.Bytes.Length) <= WikipediaUploadMaximumBytes
            && files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == files.Count, "Paquete fuera del límite de 64 archivos/24 MiB o con nombres duplicados.");
        foreach (var file in files)
        {
            WikiName(file.Path); Wire.Require(file.Bytes.Length is > 0 and <= 8 * 1024 * 1024, "Archivo del paquete vacío o demasiado grande.");
            if (file.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                using (JsonDocument.Parse(file.Bytes, new JsonDocumentOptions { MaxDepth = 16 })) { }
        }
        var packageFile = files.SingleOrDefault(f => f.Path == "package.json");
        Wire.Require(packageFile is not null, "La carpeta debe contener package.json en su raíz.");
        var package = Wire.Decode<WikipediaCapturePackage>(WikipediaOffline.Utf8.GetString(packageFile.Bytes));
        Wire.Require(package.Articles is { Count: > 0 and <= 10 }, "Paquete sin artículos o con demasiados artículos.");
        var expected = new HashSet<string>(StringComparer.Ordinal) { "package.json" };
        foreach (var article in package.Articles)
        {
            Wire.Require(article is not null && (article.Figures?.Count ?? 0) <= 8, "Artículo o lista de figuras no admitidos.");
            WikiName(article.File); expected.Add(article.File);
            foreach (var figure in article.Figures ?? [])
            { Wire.Require(figure is not null && figure.CommonsCaptureFile is not null, "Falta la captura Commons."); WikiName(figure.File); WikiName(figure.CommonsCaptureFile); expected.Add(figure.File); expected.Add(figure.CommonsCaptureFile); }
        }
        Wire.Require(expected.SetEquals(files.Select(f => f.Path)), "La carpeta contiene archivos ajenos al paquete o faltan archivos referenciados.");
        Paths.NoLinks(WikiStaging); Directory.CreateDirectory(WikiStaging);
        Wire.Require(Directory.EnumerateDirectories(WikiStaging).Take(17).Count() < 16, "Hay 16 preparaciones guardadas; retira las que ya no necesites.");
        var batch = Guid.NewGuid(); var temporary = Path.Combine(WikiStaging, "tmp-" + batch.ToString("N"));
        Directory.CreateDirectory(Path.Combine(temporary, "input"));
        try
        {
            foreach (var file in files) { token.ThrowIfCancellationRequested(); var path = WikipediaOffline.Child(Path.Combine(temporary, "input"), file.Path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, file.Bytes); }
            var prepared = WikipediaOffline.Prepare(Path.Combine(temporary, "input", "package.json"), Path.Combine(temporary, "prepared"));
            var preview = new WikiPreview(batch, _library!, Plan(token).PlanId, _workspace.GetDocumentLibraryStatus(_library!)?.PublishedId,
                ProductPublishProfile, WikipediaOffline.Sha(WikipediaOffline.Bytes(Path.Combine(temporary, "prepared", "wikipedia.json"))),
                files.Select(f => new WikiFile(f.Path, WikipediaOffline.Sha(f.Bytes))).OrderBy(f => f.Path, StringComparer.Ordinal).ToList());
            var id = Wire.Id(Wire.Encode(preview)); File.WriteAllText(Path.Combine(temporary, "receipt.json"), Wire.Encode(preview));
            token.ThrowIfCancellationRequested(); Directory.Move(temporary, WikiStage(id));
            return WikipediaImportPlan(id, token);
        }
        finally { if (Directory.Exists(temporary)) RemoveWikiStage(temporary); }
    }

    private (WikiPreview Receipt, WikipediaPrepared Prepared, string Root) WikiRead(string id)
    {
        var root = WikiStage(id); var receipt = Wire.Decode<WikiPreview>(WikipediaOffline.Utf8.GetString(WikipediaOffline.Bytes(Path.Combine(root, "receipt.json"))));
        Wire.Require(Wire.Id(Wire.Encode(receipt)) == id && receipt.Library == _library && receipt.Files.Count <= 64, "La preparación no coincide con la biblioteca o fue alterada.");
        foreach (var file in receipt.Files) { WikiName(file.Path); Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(WikipediaOffline.Child(Path.Combine(root, "input"), file.Path))) == file.Sha256, "Los archivos del paquete cambiaron desde la vista previa."); }
        var manifest = Path.Combine(root, "prepared", "wikipedia.json");
        Wire.Require(WikipediaOffline.Sha(WikipediaOffline.Bytes(manifest)) == receipt.ManifestSha256, "La preparación cambió desde la vista previa.");
        return (receipt, WikipediaOffline.ValidatePrepared(manifest), root);
    }

    public object WikipediaImportPlan(string id, CancellationToken token)
    {
        Wire.Require(ProductManageable && _embeddings is not null, "La biblioteca necesita administración y un perfil de embeddings configurado.");
        var (receipt, prepared, _) = WikiRead(id); var pending = _workspace.ReadWikipediaImport(_library!);
        var own = pending?.Id == receipt.Batch && pending.State == "Ready";
        var plan = Plan(token); var blockers = new List<string>();
        if (!_workspace.IsIndexedDocumentLibrary(_library!)) blockers.Add("La publicación atómica del paquete requiere SQLite. Revisa primero la migración opcional en Administración; no se migrará al confirmar.");
        if (!own && (plan.PlanId != receipt.BasePlan || _workspace.GetDocumentLibraryStatus(_library!)?.PublishedId != receipt.PreviousPublication)) blockers.Add("La biblioteca o carpeta cambió desde la vista previa; prepara un plan nuevo.");
        if (!own && plan.Add.Count + plan.Update.Count + plan.Remove.Count != 0) blockers.Add("Publica o retira los cambios documentales pendientes antes de importar otro paquete.");
        if (prepared.Sections.Count > Workspace.LibraryDocumentLimit) blockers.Add("La carga Web admite hasta ocho secciones por paquete.");
        if (!own && _workspace.PreviewDocumentSource(_library!, _librarySource!, token).Count + prepared.Sections.Count > LibraryCapacity) blockers.Add("El paquete supera la capacidad disponible de esta biblioteca.");
        if (receipt.Profile != ProductPublishProfile) blockers.Add("Cambió el perfil de embeddings; prepara un plan nuevo.");
        var job = _workspace.ReadDocumentLibraryPublishJob(_library!);
        if (job is { State: "Running" or "Failed" } && (!own || job.Id != pending!.JobId)) blockers.Add("Resuelve la publicación guardada antes de importar otro paquete.");
        return new { id, canConfirm = blockers.Count == 0 && (!own || pending!.JobId is null), blockers,
            originalVisible = own ? pending!.MakeVisible : (bool?)null, hasJob = own && pending!.JobId is not null,
            articles = prepared.Sections.GroupBy(s => s.CaptureSha256).Select(g => new { title = g.First().Title, revision = g.First().OldId }).ToList(),
            sections = prepared.Sections.Select(s => new { path = s.Path, title = s.Title, section = s.Anchor.Length == 0 ? "Introducción" : s.Anchor,
                figure = s.Figure?.Metadata }).ToList(),
            warnings = new[] { "Solo se publican las secciones verificadas; no se descarga contenido al consultar.", "Este paquete se añade como un lote nuevo: no retira revisiones anteriores automáticamente." } };
    }

    public async Task<object> ConfirmWikipediaImport(WikipediaImportInput input, CancellationToken token)
    {
        Wire.Require(input.Id is not null && ProductManageable && _embeddings is not null, "Revisa una preparación y un perfil de embeddings antes de confirmar.");
        var (receipt, prepared, root) = WikiRead(input.Id);
        Wire.Require(_workspace.IsIndexedDocumentLibrary(_library!), "Requiere SQLite; no se migrará la biblioteca automáticamente.");
        IDisposable? lease = _workspace.HoldDocumentLibraryPublish(_library!);
        try
        {
            var pending = _workspace.ReadWikipediaImport(_library!);
            if (pending?.Id == receipt.Batch && pending.State == "Published") return new { message = "Este paquete ya está publicado; no se duplicó el lote." };
            var own = pending?.Id == receipt.Batch && pending.State == "Ready";
            Wire.Require(!own || pending!.MakeVisible == input.Visible, "Conserva la opción original del paquete pendiente.");
            var plan = Plan(token);
            Wire.Require(receipt.Profile == ProductPublishProfile && (own || plan.PlanId == receipt.BasePlan && plan.Add.Count + plan.Update.Count + plan.Remove.Count == 0
                && _workspace.GetDocumentLibraryStatus(_library!)?.PublishedId == receipt.PreviousPublication), "El plan quedó obsoleto. Revisa los cambios antes de confirmar.");
            Wire.Require(prepared.Sections.Count <= Workspace.LibraryDocumentLimit, "La carga Web admite ocho secciones.");
            EnsureProductSourceRegistered(token);
            _workspace.BeginWikipediaImport(_library!, receipt.Batch, Path.Combine(root, "prepared", "wikipedia.json"), receipt.ManifestSha256, input.Visible);
            var files = prepared.Sections.Select(s => new LibraryUploadFile(s.Path, "es", WikipediaOffline.Bytes(WikipediaOffline.Child(Path.Combine(root, "prepared", "documents"), s.Path)))).ToList();
            Upload(receipt.Batch, files, token);
            plan = Plan(token);
            var result = StartIndexedPublish(plan, input.Visible, token, lease, receipt.Batch); lease = null;
            return await Task.FromResult(result);
        }
        finally { lease?.Dispose(); }
    }

    public object WikipediaImportList()
    {
        if (!ProductManageable || !Directory.Exists(WikiStaging)) return new { items = Array.Empty<object>() };
        var items = new List<object>();
        foreach (var directory in Directory.EnumerateDirectories(WikiStaging).Take(16))
        {
            var id = Path.GetFileName(directory); if (!WikipediaOffline.Digest(id)) continue;
            try { var data = WikiRead(id); items.Add(new { id, title = string.Join(", ", data.Prepared.Sections.Select(s => s.Title).Distinct()) }); }
            catch (Exception e) when (e is IOException or InvalidOperationException or JsonException) { items.Add(new { id, title = "Preparación no disponible; revisa los archivos locales." }); }
        }
        return new { items };
    }

    public object DiscardWikipediaImport(string id, CancellationToken token)
    {
        var (receipt, prepared, root) = WikiRead(id);
        using var lease = _workspace.HoldDocumentLibraryPublish(_library!);
        var pending = _workspace.ReadWikipediaImport(_library!);
        if (pending?.Id == receipt.Batch && pending.State == "Ready")
        {
            Wire.Require(_workspace.ReadDocumentLibraryPublishJob(_library!) is not { State: "Running" }, "Cancela primero la publicación guardada y espera a que termine.");
            var folder = Path.Combine(_librarySource!, "inbox-" + receipt.Batch.ToString("N"));
            if (Directory.Exists(folder))
            {
                var files = prepared.Sections.Select(s => new LibraryUploadFile(s.Path, "es", WikipediaOffline.Bytes(WikipediaOffline.Child(Path.Combine(root, "prepared", "documents"), s.Path)))).ToList();
                Upload(receipt.Batch, files, token); // existing idempotent upload verifies its ownership marker and bytes
                Wire.Require(Directory.GetDirectories(folder).Length == 0 && Directory.GetFiles(folder).Length == files.Count + 1
                    && Paths.Within(folder, _librarySource!), "El lote contiene archivos ajenos; no se retira.");
                Paths.NoLinks(folder); Directory.Move(folder, Path.Combine(root, "withdrawn"));
            }
            _workspace.CancelWikipediaImport(_library!, receipt.Batch);
        }
        RemoveWikiStage(root);
        return new { message = "Preparación retirada. Se conserva la publicación vigente y sus permisos." };
    }

    private void RemoveWikiStage(string root)
    {
        Wire.Require(Paths.Within(root, WikiStaging) && Paths.Full(root) != Paths.Full(WikiStaging), "Limpieza fuera de la preparación privada.");
        Paths.NoLinks(root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
            Wire.Require((File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0, "La preparación contiene enlaces; no se retira automáticamente.");
        Directory.Delete(root, recursive: true);
    }
}
