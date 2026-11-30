using Rag.Core;
namespace Rag.Web;
internal sealed record BusinessPackageFile(string Path,string Sha256,string Text);
internal sealed record BusinessPackageProfile(string Id,AnalysisProfile Profile);
internal sealed record BusinessPackageSource(string Id,string Title,string Version,string ProfileId,List<BusinessPackageFile> Files);
internal sealed record BusinessPackageScreenTarget(string SourceId,string SourceVersion,string ProfileId,string MenuUnit,string MenuName,string MenuItem);
internal sealed record BusinessPackageScreenDocument(string Version,string ApplicationId,string ApplicationVersion,string ScreenId,string ScreenName,BusinessPackageScreenTarget Menu);
internal sealed record BusinessPackageScreen(string SourceId,string SourceVersion,string Unit,string ApplicationId,string ApplicationVersion,string ScreenId);
internal sealed record BusinessPackageCase(string Id,string Title,string Question,string DeclaredExplanation,string SourceId,string SourceVersion,
    string ProfileId,List<string> Schemas,string MenuUnit,string MenuName,string MenuItem,string FacadeUnit,string ProcedureUnit,
    string DataField,string Statement,BusinessPackageScreen Screen);
internal sealed record BusinessPackageInput(string Format,string Id,string Version,string Classification,string SanitizationDeclaration,
    List<BusinessPackageProfile> Profiles,List<BusinessPackageSource> Sources,List<BusinessPackageCase> Cases);
internal sealed record ImportedScreenBinding(CodeScreenSelection Selection,BusinessPackageScreenTarget Target);
internal sealed record ImportedBusinessCase(string Id,string Title,string Question,string DeclaredExplanation,CodeRulePathSelection Path,
    string FacadeUnit,ImportedScreenBinding Screen,string PackageId,string PackageVersion,string PackageSha256);
internal sealed record BusinessPackageReceipt(string Format,string InputSha256,string Id,string Version,string State,string Scope,string Mounts,
    List<ImportedBusinessCase> Cases,Dictionary<string,string> SourceStates,Dictionary<string,string> SourceVersions);
