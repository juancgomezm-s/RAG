namespace Rag.Core;

/// <summary>Declared static include comparison, not proof of a filesystem or runtime.</summary>
public static class AblIncludePathPolicy
{
    public const string Ordinal = "ordinal";
    public const string WindowsAsciiIgnoreCase = "windows-ascii-ignore-case";
    public static void Validate(string? value) => Wire.Require(value is null or Ordinal or WindowsAsciiIgnoreCase,
        "Politica de comparacion de includes no admitida; declare ordinal o windows-ascii-ignore-case.");
}
