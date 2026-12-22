using Rag.Core;
namespace Rag.Web;
internal sealed partial class LocalWorkbench
{
    internal void RequireMigrationLibrary(string id)
    {
        Wire.Require(_library is not null&&id==_library,"Elige la biblioteca configurada en este espacio.");
        Wire.Require(ManagesLibrary,"Este host sólo consulta la biblioteca; la migración requiere mantenimiento habilitado por el operador.");
    }
    internal object LibraryMigrationStatus()=>_library is null||_workspace.GetDocumentLibraryAdministration(_library) is null
        ?new{configured=false}:new{configured=true,writable=ManagesLibrary,status=_workspace.DocumentLibraryMigrationStatus(_library),catalog=_workspace.DocumentLibraryCatalogStatus(_library)};
    internal object LibraryMigrationPreview(string id,bool rollback,CancellationToken ct)
    {RequireMigrationLibrary(id);return _workspace.PreviewDocumentLibraryMigration(id,rollback,ct);}
    internal object LibraryMigrationApply(string id,string preview,bool confirm,bool rollback,CancellationToken ct)
    {RequireMigrationLibrary(id);return _workspace.ApplyDocumentLibraryMigration(id,preview,confirm,rollback,ct);}
    internal object LibraryCatalogPreview(string id,bool rollback,CancellationToken ct)
    {RequireMigrationLibrary(id);return _workspace.PreviewDocumentLibraryCatalog(id,rollback,ct);}
    internal object LibraryCatalogApply(string id,string preview,bool confirm,bool rollback,CancellationToken ct)
    {RequireMigrationLibrary(id);return _workspace.ApplyDocumentLibraryCatalog(id,preview,confirm,rollback,ct);}
}
