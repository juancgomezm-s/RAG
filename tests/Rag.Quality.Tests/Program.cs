using System.Diagnostics;

// Banco de preguntas y revisión de los documentos. Textos ficticios, modelo de prueba local y ninguna salida a la red.
var mode = args[0]; var root = Path.GetFullPath(args[1]);
if (Directory.Exists(root)) throw new InvalidOperationException("Usa una carpeta nueva.");
Directory.CreateDirectory(root);
var clock = Stopwatch.StartNew(); var checks = 0;
void Check(string name, bool pass, string? detail = null)
{
    if (!pass) throw new InvalidOperationException("FAIL " + name + (detail is null ? "" : " · " + detail));
    checks++;
    Console.WriteLine($"PASS {clock.Elapsed.TotalSeconds,6:0.0} s {name}{(detail is null ? "" : " · " + detail)}");
}
if (mode == "reglas") Rules.Run(root, Check);
else if (mode == "panel") await Panel.Run(root, Check);
else throw new ArgumentException("Modo desconocido: reglas o panel.");
Console.WriteLine($"PASS {checks} comprobaciones");
