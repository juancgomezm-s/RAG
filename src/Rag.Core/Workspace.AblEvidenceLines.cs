namespace Rag.Core;

public sealed partial class Workspace
{
    // Only call after the complete original bytes and every requested range were verified.
    // UTF-8 and single-byte encodings share ASCII newline bytes. Never guess UTF-16 positions.
    private static List<int>? VerifiedLineStarts(byte[] bytes, bool supported)
    {
        if (!supported) return null;
        var starts = new List<int> { 0 };
        for (var i = 0; i < bytes.Length; i++)
            if (bytes[i] == 10 || bytes[i] == 13 && (i + 1 == bytes.Length || bytes[i + 1] != 10))
            {
                if (starts.Count == 200000) return null; // optional preview metadata has its own bounded budget
                starts.Add(i + 1);
            }
        return starts;
    }
    private static int? VerifiedLineAt(List<int>? starts, long offset)
    {
        if (starts is null) return null;
        var index = starts.BinarySearch(checked((int)offset));
        return index >= 0 ? index + 1 : ~index;
    }
}
