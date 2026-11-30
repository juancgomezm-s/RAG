using Rag.Core;

namespace Rag.Mcp.LocalReadOnly;

internal static class ReadOnlyWorkspaceGuard
{
    public sealed record Configuration(string StateDirectory, string[] LibraryIds);

    public static Configuration ParseAndValidateArguments(string[] args)
    {
        if (args.Length != 6 || args[0] != "--scope" || args[1] != "personal-local" || args[2] != "--state"
            || args[4] is not ("--library" or "--libraries")) throw new ArgumentException("Invalid startup arguments.");
        var rawState = args[3];
        var ids = args[5].Split(',');
        if (string.IsNullOrWhiteSpace(rawState) || !Path.IsPathFullyQualified(rawState)
            || ids.Any(id => !ValidLibraryId(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length
            || (args[4] == "--library" ? ids.Length != 1 : ids.Length is < 2 or > 8))
            throw new ArgumentException("Invalid startup arguments.");

        var state = Paths.Full(rawState);
        ValidateStateDirectory(state);
        return new(state, ids);
    }

    public static bool ValidLibraryId(string? id) => id is { Length: >= 1 and <= 64 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static void ValidateStateDirectory(string stateDirectory)
    {
        if (!Directory.Exists(stateDirectory))
            throw new DirectoryNotFoundException("Selected workspace does not exist; automatic initialization is disabled.");

        Paths.NoLinks(stateDirectory);
        RequireRegularFile(Path.Combine(stateDirectory, "workspace.json"), "Workspace state is missing or not a regular file.");
        RequireRegularFile(Path.Combine(stateDirectory, ".workspace.lock"),
            "Existing workspace lock is required; the read-only adapter will not create it.");
    }

    public static void ValidateCitationLocks(string stateDirectory)
    {
        ValidateStateDirectory(stateDirectory);
        var libraryStorage = Path.Combine(stateDirectory, "document-library");
        var libraryState = Path.Combine(libraryStorage, "state");
        if (!Directory.Exists(libraryStorage) || !Directory.Exists(libraryState))
            throw new InvalidOperationException("The configured library has no existing local storage.");
        Paths.NoLinks(libraryStorage);
        Paths.NoLinks(libraryState);
        RequireRegularFile(Path.Combine(libraryStorage, "access.lock"),
            "Existing library access lock is required; the read-only adapter will not create it.");
        RequireRegularFile(Path.Combine(libraryState, ".workspace.lock"),
            "Existing published-library state lock is required; the read-only adapter will not create it.");
    }

    private static void RequireRegularFile(string path, string message)
    {
        if (!File.Exists(path)) throw new InvalidOperationException(message);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Linked local storage files are not supported.");
    }
}
