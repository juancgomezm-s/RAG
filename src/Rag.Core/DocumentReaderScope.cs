namespace Rag.Core;

/// <summary>
/// Audiencias del lector de la petición en curso (SEG-010). Lo fija el servidor tras autenticar; fluye por la
/// petición con su contexto de ejecución. Sin ámbito (modo local sin identidad) no se aplica restricción por audiencia.
/// </summary>
public sealed record DocumentReaderScope(IReadOnlySet<string> Audiences)
{
    private static readonly AsyncLocal<DocumentReaderScope?> CurrentScope = new();
    public static DocumentReaderScope? Current => CurrentScope.Value;

    public static IDisposable Enter(DocumentReaderScope scope)
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = scope;
        return new Restore(previous);
    }

    /// <summary>Comprobaciones del propio servidor sobre toda la biblioteca. Quien lo use no devuelve texto a la petición en curso.</summary>
    internal static IDisposable EnterServer()
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = null;
        return new Restore(previous);
    }

    private sealed class Restore(DocumentReaderScope? previous) : IDisposable
    {
        public void Dispose() => CurrentScope.Value = previous;
    }

    public static bool ValidAudience(string value) => value.Length is >= 1 and <= 40
        && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');

    /// <summary>Un documento sin audiencias declaradas es legible por cualquier lector de la biblioteca.</summary>
    public static bool Allows(IReadOnlyList<string>? documentAudiences) =>
        Current is not { } scope || documentAudiences is not { Count: > 0 } || documentAudiences.Any(scope.Audiences.Contains);
}
