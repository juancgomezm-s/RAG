using Rag.Core;

namespace Rag.Mcp.LocalReadOnly;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var legacy = args.Length is 8 or 12 && args[2] == "--rag-web" && args[^2] == "--protocol" && args[^1] == "2025-11-25";
            if (legacy) args = args[..^2];
            McpProtocolServer server;
            if (args.Length > 2 && args[2] == "--rag-web") server = new McpProtocolServer(ReadOnlyRagWebAdapter.FromArguments(args), legacy);
            else if (args.Length > 6 && args[6] == "--code-state") server = new McpProtocolServer(ReadOnlyProjectAdapter.FromArguments(args));
            else if (args.Length > 4 && args[4] == "--code-source") server = new McpProtocolServer(ReadOnlyCodeAdapter.FromArguments(args));
            else
            {
                var configuration = ReadOnlyWorkspaceGuard.ParseAndValidateArguments(args);
                var workspace = Workspace.OpenReadOnly(configuration.StateDirectory);
                server = configuration.LibraryIds.Length == 1
                    ? new McpProtocolServer(new ReadOnlyDocumentLibraryAdapter(workspace, configuration.StateDirectory, configuration.LibraryIds[0]))
                    : new McpProtocolServer(new ReadOnlyLibrarySetAdapter(workspace, configuration.StateDirectory, configuration.LibraryIds));
            }
            await server.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), Console.Error,
                CancellationToken.None).ConfigureAwait(false);
            return 0;
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine("Usage: --scope personal-local --rag-web <https-origin|http://127.0.0.1:port> --token-env <variable-name> [--trust-ca <public-CA-file> --trust-ca-sha256 <SHA256>] [--protocol 2025-11-25]; or --scope personal-local --state <existing-workspace> --library <fixed-id> | --libraries <id1,id2,...> (2-8 fixed ids); or --scope personal-local --state <existing-workspace> --code-source <fixed-id> --snapshot <fixed-hash> --generation <fixed-number>.");
            return 2;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Could not start local read-only MCP. Check the existing workspace and its preconditions.");
            return 2;
        }
    }
}
