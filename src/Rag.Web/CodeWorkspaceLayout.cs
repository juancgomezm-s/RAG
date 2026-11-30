using Rag.Core;

namespace Rag.Web;

internal sealed record CodeWorkspaceLayout(string Folders, string Uploads, string Repositories)
{
    public static CodeWorkspaceLayout? Open(string? root, string state, string? documents, string? legacy)
    {
        if (root is null) return null;
        Wire.Require(Path.IsPathFullyQualified(root) && !root.StartsWith(@"\\", StringComparison.Ordinal),
            "El espacio de código requiere una carpeta local absoluta.");
        root = Paths.Full(root);
        var volume = Path.GetPathRoot(root)!;
        Wire.Require(root != volume && new DriveInfo(volume).DriveType != DriveType.Network,
            "El espacio de código debe estar en una carpeta concreta de una unidad local.");
        Paths.Separate(root, state);
        if (documents is not null) Paths.Separate(root, documents);
        if (legacy is not null) Paths.Separate(root, legacy);
        return new(Lane("carpetas"), Lane("cargas"), Lane("repositorios"));

        string Lane(string name)
        {
            var path = Path.Combine(root, name);
            Paths.NoLinks(path);
            Directory.CreateDirectory(path);
            Paths.NoLinks(path);
            return path;
        }
    }
}
