namespace Rag.Core;

/// <summary>
/// FUN-018: prefiltro de una consulta. Delimita qué recursos de la biblioteca participan, sin aportar evidencia propia;
/// se distingue de una preconsulta, que sí aportaría candidatos. Se aplica junto con permisos y audiencias, nunca los amplía.
/// </summary>
public sealed record DocumentQueryPrefilter(IReadOnlySet<string> ResourceIds)
{
    private static readonly AsyncLocal<DocumentQueryPrefilter?> CurrentFilter = new();
    public static DocumentQueryPrefilter? Current => CurrentFilter.Value;

    public static IDisposable Enter(DocumentQueryPrefilter filter)
    {
        var previous = CurrentFilter.Value;
        CurrentFilter.Value = filter;
        return new Restore(previous);
    }

    private sealed class Restore(DocumentQueryPrefilter? previous) : IDisposable
    {
        public void Dispose() => CurrentFilter.Value = previous;
    }

    public static bool Allows(string resourceId) => Current is not { } filter || filter.ResourceIds.Contains(resourceId);
}
