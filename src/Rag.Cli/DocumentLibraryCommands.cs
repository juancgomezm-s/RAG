using Rag.Core;

namespace Rag.Cli;

public static partial class Program
{
    private static object RunDocumentLibrary(string command, Arguments args, Workspace workspace,
        Func<string, IDocumentEmbeddings> embeddingsFactory,
        Func<string, DocumentGeneration> generationFactory, CancellationToken cancellation)
    {
        if (command == "documents library status")
        {
            args.Allow("state", "library");
            return args.Optional("library") is { } id ? workspace.GetDocumentLibraryStatus(id) : workspace.DocumentLibraries();
        }
        if (command == "documents library preview")
        {
            args.Allow("state", "library", "structured-pdf");
            return workspace.PreviewLibraryRefresh(args.Required("library"), cancellation, args.Boolean("structured-pdf", false));
        }
        var library = args.Required("library");
        switch (command)
        {
            case "documents library seal-wikipedia":
                args.Allow("state", "library", "manifest");
                return new { SealSha256 = workspace.SealWikipediaEvidence(library, args.Required("manifest"), cancellation) };
            case "documents library register-indexed":
                args.Allow("state", "library", "root");
                return workspace.RegisterIndexedDocumentLibrary(library, args.Required("root"));
            case "documents library migrate-index":
                args.Allow("state", "library");
                return workspace.MigrateDocumentLibraryToIndex(library, cancellation);
            case "documents library catalog":
                args.Allow("state", "library", "rollback");
                return new { status = workspace.DocumentLibraryCatalogStatus(library),
                    preview = workspace.PreviewDocumentLibraryCatalog(library, args.Boolean("rollback", false), cancellation) };
            case "documents library migrate-catalog":
                args.Allow("state", "library", "preview-id", "confirm", "rollback");
                return workspace.ApplyDocumentLibraryCatalog(library, args.Required("preview-id"), args.Boolean("confirm", false),
                    args.Boolean("rollback", false), cancellation);
            case "documents library page":
                args.Allow("state", "library", "offset", "limit");
                return workspace.ListDocumentLibraryPage(library, args.Integer("offset", 0), args.Integer("limit", 50));
            case "documents library list":
                args.Allow("state", "library");
                return workspace.DocumentLibraryDocuments(library);
            case "documents library access":
                args.Allow("state", "library", "path", "allowed");
                args.Required("allowed");
                return workspace.SetDocumentLibraryAccess(library, args.Required("path"), args.Boolean("allowed", false));
            case "documents library cite":
                args.Allow("state", "library", "evidence");
                var citation = workspace.ResolveDocumentLibraryCitation(library, args.Required("evidence"), cancellation);
                return new { citation.Generation, citation.Document, citation.Segment, citation.CsvOrigin,
                    PdfBytes = citation.PdfBytes?.Length, CsvBytes = citation.CsvBytes?.Length };
            case "documents library sync":
            {
                args.Allow("state", "library", "root", "provider", "max-documents", "python", "worker", "structured-pdf", "preview-id");
                var python = args.Optional("python");
                var worker = args.Optional("worker");
                Wire.Require((python is null) == (worker is null), "Configure juntos el intérprete aislado y el worker Docling.");
                var structuredPdf = args.Boolean("structured-pdf", false);
                Wire.Require(!structuredPdf || python is not null, "El modo PDF estructurado requiere configurar el worker Docling.");
                var previewId = args.Optional("preview-id");
                using var embeddings = embeddingsFactory(ReadJsonInput(args.Required("provider")));
                var defaultBatch = workspace.DocumentLibraryCapacity(library) == Workspace.IndexedLibraryDocumentLimit
                    ? Workspace.IndexedLibraryDocumentLimit : Workspace.LibraryDocumentLimit;
                if (python is null)
                    return workspace.SyncDocumentLibraryAsync(library, args.Required("root"), embeddings,
                        maxDocuments: args.Integer("max-documents", defaultBatch), cancellation: cancellation, previewId: previewId).GetAwaiter().GetResult();
                return workspace.SyncDocumentLibraryWithExtractionAsync(library, args.Required("root"), embeddings,
                    (path, extractor, token) => LocalDoclingWorker.ExtractPdfAsync(python, worker!, path, token,
                        extractor == LocalDoclingWorker.StructuredExtractor),
                    args.Integer("max-documents", defaultBatch), cancellation, previewId, structuredPdf,
                    extractPdfWindows: (path, extractor, fromPage, token) => LocalDoclingWorker.ExtractPdfWindowsAsync(python, worker!, path, fromPage,
                        extractor == LocalDoclingWorker.StructuredExtractor, token)).GetAwaiter().GetResult();
            }
            default:
            {
                var answer = command == "documents library answer";
                if (answer) args.Allow("state", "library", "spec", "provider", "generator");
                else args.Allow("state", "library", "spec", "provider");
                var spec = ReadHypothesisInput<DocumentHybridContextSpec>(args.Required("spec"));
                using var embeddings = embeddingsFactory(ReadJsonInput(args.Required("provider")));
                if (!answer) return workspace.SearchDocumentLibraryAsync(library, spec, embeddings, cancellation).GetAwaiter().GetResult();
                using var generator = generationFactory(ReadJsonInput(args.Required("generator")));
                return workspace.AnswerDocumentLibraryAsync(library, spec, embeddings, generator, cancellation).GetAwaiter().GetResult();
            }
        }
    }
}
