using System.Text;

namespace Rag.Core;

public sealed partial class Workspace
{
    public List<LibraryUploadReceipt> UploadDocumentBatch(string id, string authorizedRoot, Guid batch, List<LibraryUploadFile> files,
        bool allowPdf, CancellationToken cancellation = default)
    {
        Wire.Require(batch != Guid.Empty && files is { Count: >= 1 and <= LibraryMaximumDocuments }
            && files.Select(file => file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == files.Count,
            "El lote admite hasta ocho nombres de archivo distintos.");
        var folder = "inbox-" + batch.ToString("N");
        var receipts = new List<LibraryUploadReceipt>();
        foreach (var file in files.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            receipts.Add(ValidateUploadFile(folder, file, allowPdf, cancellation));
        }

        using var synchronization = OpenLibraryLock("sync", create: true);
        var library = _store.Read(state => MaintenanceLibrary(state, id, authorizedRoot));
        Wire.Require(library.Maintenance is { Active: true }, "Registra y activa la fuente antes de cargar documentos.");
        Paths.NoLinks(library.Root);
        Wire.Require(Directory.Exists(library.Root), "La carpeta documental no está disponible.");
        var target = Paths.Full(Path.Combine(library.Root, folder));
        Wire.Require(Paths.Within(target, library.Root), "El lote sale de la carpeta documental.");
        Paths.NoLinks(target);
        const string manifest = ".rag-upload.json";
        var content = Wire.Encode(receipts);
        if (Directory.Exists(target))
        {
            var marker = new FileInfo(Path.Combine(target, manifest));
            Wire.Require(marker.Exists && !marker.Attributes.HasFlag(FileAttributes.ReparsePoint) && marker.Length <= 8192
                && File.ReadAllText(marker.FullName) == content, "El identificador de lote ya corresponde a otra carga.");
            foreach (var item in receipts)
                VerifyUploaded(item);
            return receipts;
        }

        var observed = ReadMaintenanceSource(library, cancellation);
        Wire.Require(observed.Count + files.Count <= LibraryCapacity(library), LibraryFolderLimitMessage(library));
        StoreUploadFolder(library.Root, target, files, manifest, content, cancellation);
        foreach (var item in receipts)
            VerifyUploaded(item);
        return receipts;

        void VerifyUploaded(LibraryUploadReceipt item)
        {
            try { ReadLibraryBytes(library.Root, new("", "", item.Path, item.Bytes, item.Sha256), item.Path, cancellation); }
            catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        }
    }

    private static LibraryUploadReceipt ValidateUploadFile(string folder, LibraryUploadFile file, bool allowPdf,
        CancellationToken cancellation = default)
    {
        Wire.Require(ValidUploadName(file.Name) && file.Bytes is not null
            && file.Language is { Length: >= 2 and <= 35 } && char.IsAsciiLetter(file.Language[0])
            && file.Language.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'), "Nombre, idioma o tamaño de archivo inválido.");
        var extension = Path.GetExtension(file.Name).ToLowerInvariant();
        if (extension == ".docx")
        {
            if (file.Bytes.Length > LibraryMaximumBytes)
                throw new DocumentDocxInputException("DOCX_BUDGET_EXCEEDED");
            DocumentDocxValidation.RequireValidPackage(file.Bytes, cancellation);
        }
        else if (extension == ".xlsx")
            DocumentXlsxValidation.RequireValidContent(file.Bytes, cancellation);
        else if (extension == ".csv")
        {
            if (file.Bytes.Length > LibraryMaximumBytes)
                throw new DocumentCsvInputException("CSV_BUDGET_EXCEEDED");
            if (file.Bytes.Length == 0)
                throw new DocumentCsvInputException("CSV_INVALID_FORMAT");
            DocumentCsvValidation.RequireValidContent(file.Bytes, cancellation);
        }
        else
            Wire.Require(file.Bytes.Length is > 0 and <= LibraryMaximumBytes, "Nombre, idioma o tamaño de archivo inválido.");
        if (extension == ".pdf")
            Wire.Require(allowPdf && file.Bytes.AsSpan().StartsWith("%PDF-"u8), "El PDF requiere Docling configurado y una cabecera PDF.");
        else if (extension is not (".docx" or ".csv" or ".xlsx"))
        {
            Wire.Require(extension is ".md" or ".txt", "La fuente admite texto UTF-8, Markdown, CSV, DOCX local y PDF cuando Docling está configurado.");
            try { Wire.Require(!new UTF8Encoding(false, true).GetString(file.Bytes).Contains('\0'), "El archivo de texto contiene caracteres nulos."); }
            catch (DecoderFallbackException ex) { throw new InvalidOperationException("El archivo no es texto UTF-8 válido.", ex); }
        }
        return new(folder + "/" + file.Name, file.Bytes.LongLength,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file.Bytes)), file.Language);
    }

    private static void StoreUploadFolder(string root, string target, IReadOnlyList<LibraryUploadFile> files,
        string marker, string content, CancellationToken cancellation)
    {
        var temporary = Paths.Full(Path.Combine(root, ".rag-state", "upload-" + Guid.NewGuid().ToString("N")));
        Wire.Require(Paths.Within(temporary, root), "El área temporal sale de la carpeta documental.");
        Paths.NoLinks(temporary);
        Directory.CreateDirectory(temporary);
        Paths.NoLinks(temporary);
        foreach (var file in files)
        {
            cancellation.ThrowIfCancellationRequested();
            WriteNew(Path.Combine(temporary, file.Name), file.Bytes);
        }
        WriteNew(Path.Combine(temporary, marker), Encoding.UTF8.GetBytes(content));
        cancellation.ThrowIfCancellationRequested();
        Paths.NoLinks(temporary);
        Paths.NoLinks(target);
        Directory.Move(temporary, target);
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static bool ValidUploadName(string name)
    {
        if (!ValidDocumentPath(name) || name.Contains('/') || name.Length > 120 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        var stem = name.Split('.')[0].Trim().ToUpperInvariant();
        return stem.Length > 0 && stem is not ("CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$")
            && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³'));
    }
}
