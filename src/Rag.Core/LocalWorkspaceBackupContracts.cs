namespace Rag.Core;

public sealed record LocalWorkspaceBackupFile(string RelativePath, long Bytes, string Sha256);

public sealed record LocalWorkspaceBackupIssue(string Code, string? RelativePath);

public sealed record LocalWorkspaceBackupInspection(
    bool Ready,
    string StateDirectory,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<LocalWorkspaceBackupFile> Files,
    IReadOnlyList<string> LockFiles,
    IReadOnlyList<LocalWorkspaceBackupIssue> Issues,
    IReadOnlyList<string> ExternalDependencies,
    IReadOnlyList<string> Limitations);

public sealed record LocalWorkspaceBackupCreateResult(
    string PackagePath,
    string PackageSha256,
    string ManifestSha256,
    string StateDirectory,
    DateTimeOffset CreatedUtc,
    int FileCount,
    long TotalBytes,
    int LockFileCount,
    bool OfflineConfirmed,
    IReadOnlyList<string> ExternalDependencies,
    IReadOnlyList<string> Limitations);

public sealed record LocalWorkspaceBackupVerifyResult(
    bool Valid,
    string? PackageSha256,
    string? ManifestSha256,
    string? StateDirectory,
    DateTimeOffset? CreatedUtc,
    int FileCount,
    long TotalBytes,
    int LockFileCount,
    bool OfflineConfirmedAtCreate,
    IReadOnlyList<LocalWorkspaceBackupFile> Files,
    IReadOnlyList<string> LockFiles,
    IReadOnlyList<LocalWorkspaceBackupIssue> Issues,
    IReadOnlyList<string> ExternalDependencies,
    IReadOnlyList<string> Limitations);

public sealed record LocalWorkspaceBackupRestoreResult(
    string StateDirectory,
    string PackageSha256,
    string ManifestSha256,
    DateTimeOffset CreatedUtc,
    int RestoredFileCount,
    long RestoredBytes,
    int CreatedLockFiles,
    bool OfflineConfirmed,
    IReadOnlyList<string> Limitations);

/// <summary>
/// A local backup operation stopped without overwriting source data or a destination.
/// Code is stable for CLI and test assertions; paths, when present, are relative to state or
/// name an operation-owned partial artifact. No file contents are exposed.
/// </summary>
public sealed class LocalWorkspaceBackupException : IOException
{
    public string Code { get; }
    public string? RelativePath { get; }
    public string? ArtifactPath { get; }

    public LocalWorkspaceBackupException(string code, string message,
        string? relativePath = null, string? artifactPath = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        RelativePath = relativePath;
        ArtifactPath = artifactPath;
    }
}