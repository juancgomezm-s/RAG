namespace Rag.Core;

public static class Paths
{
    private static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Within(string candidate, string parent)
    {
        candidate = Full(candidate);
        parent = Full(parent);
        return candidate.Equals(parent, Comparison)
            || candidate.StartsWith(parent + Path.DirectorySeparatorChar, Comparison);
    }
    public static void Separate(string source, string state)
        => Wire.Require(!Within(source, state) && !Within(state, source),
            "Fuente y almacenamiento no pueden contenerse: evita escribir estado dentro del corpus.");
    public static void NoLinks(string path)
    {
        var cursor = new DirectoryInfo(Full(path));
        while (cursor is not null)
        {
            if (cursor.Exists && (cursor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("No se permiten directorios enlazados en la ruta de almacenamiento/fuente.");
            cursor = cursor.Parent;
        }
    }
    public static string Relative(string root, string path)
    {
        Wire.Require(Within(path, root), "La ruta sale de la fuente autorizada.");
        return Path.GetRelativePath(root, path).Replace('\\', '/');
    }
    public static bool SafeRelative(string path)
        => !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path)
            && !path.Contains('\\') && !path.Split('/').Any(x => x is ".." or "." or "");
}
