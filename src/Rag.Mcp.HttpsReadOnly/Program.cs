using Rag.Mcp.HttpsReadOnly;
using System.Text.Json;

if (!OperatingSystem.IsWindows()) return 2;
try
{
    if (args.Length == 4 && args[0] == "--create-reader" && args[2] == "--name")
    {
        if (!Console.IsOutputRedirected) return 2; // Secret goes only to the protected local provisioning pipe.
        Console.WriteLine(JsonSerializer.Serialize(ReadOnlyHttpsHost.IssueReader(args[1], args[3])));
        return 0;
    }
    if (args.Length == 4 && args[0] == "--revoke-reader" && args[2] == "--id")
    {
        Console.WriteLine(JsonSerializer.Serialize(ReadOnlyHttpsHost.RevokeReader(args[1], args[3])));
        return 0;
    }
    if (args.Length != 2 || args[0] != "--config") return 2;
    var (options, certificate) = ReadOnlyHttpsHost.Load(args[1]);
    using (certificate)
    await using (var app = ReadOnlyHttpsHost.Build(options, certificate))
    {
        if (Console.IsInputRedirected) _ = Task.Run(async () => { if (await Console.In.ReadLineAsync() == "stop") app.Lifetime.StopApplication(); });
        await app.RunAsync();
    }
    return 0;
}
catch (Exception)
{
    Console.Error.WriteLine("MCP read-only HTTPS preflight failed. Check the local configuration, publication, TLS and reader credential.");
    return 2;
}
