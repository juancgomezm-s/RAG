using Microsoft.Net.Http.Headers;

namespace Rag.Web;

/// <summary>
/// The verified original behind a citation: in memory up to 1 MiB and as a file of the protected copy above that, so a
/// large document is sent from disk.
/// </summary>
internal sealed record CitedOriginal(byte[]? Bytes, string? Path)
{
    internal static CitedOriginal? From(byte[]? bytes, string? path) => bytes is null && path is null ? null : new(bytes, path);

    internal long Length => Bytes?.LongLength ?? new FileInfo(Path!).Length;

    internal byte[]? Range(long offset, long length)
    {
        if (offset < 0 || length is < 0 or > 1024 * 1024 || offset > Length - length) return null;
        if (Bytes is not null) return Bytes.AsSpan((int)offset, (int)length).ToArray();
        using var stream = new FileStream(Path!, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        stream.Position = offset;
        var range = new byte[length];
        stream.ReadExactly(range);
        return range;
    }

    internal IResult File(string contentType, string? downloadName = null, EntityTagHeaderValue? tag = null) => Bytes is not null
        ? Results.File(Bytes, contentType, downloadName, enableRangeProcessing: tag is not null, entityTag: tag)
        : Results.File(Path!, contentType, downloadName, entityTag: tag, enableRangeProcessing: true);
}
