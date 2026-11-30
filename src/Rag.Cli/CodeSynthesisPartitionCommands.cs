using Rag.Core;

namespace Rag.Cli;

public static partial class Program
{
    // Reading the explicit local generation profile validates and fingerprints it;
    // it does not create a generator or acquire/start a runtime lease.
    private static AblCodeSynthesisConfiguration ReadPartitionGenerator(Arguments parsed,
        Func<string, AblCodeSynthesisConfiguration>? readConfiguration)
    {
        Wire.Require(readConfiguration is not null,
            "Este comando requiere el proveedor local OmniIk explícito disponible en la CLI normal.");
        return readConfiguration!(ReadJsonInput(parsed.Required("generator")));
    }

    private static AblCodeSynthesisLimits ReadPartitionLimits(Arguments parsed) => new(
        parsed.Integer("max-candidates", 24),
        parsed.Integer("max-evidence-references", 256),
        parsed.Integer("max-context-utf8-bytes", 32768),
        parsed.Integer("max-output-utf8-bytes", 4096));

    private static object RunAblCodeSynthesisPartitionCommand(string command, Arguments parsed,
        Workspace workspace, Func<string, AblCodeSynthesisConfiguration>? readConfiguration,
        CancellationToken cancellation)
    {
        switch (command)
        {
            case "code synthesis partitions preview":
            {
                parsed.Allow("state", "result", "report", "generator", "member-assignment-map",
                    "max-candidates", "max-evidence-references", "max-context-utf8-bytes", "max-output-utf8-bytes");
                var config = ReadPartitionGenerator(parsed, readConfiguration);
                return workspace.BuildAblCodeSynthesisPartitionManifest(
                    parsed.Required("result"), parsed.Required("report"), config, ReadPartitionLimits(parsed),
                    cancellation, parsed.Optional("member-assignment-map"));
            }

            case "code synthesis partitions prepare":
            {
                parsed.Allow("state", "result", "report", "generator", "member-assignment-map",
                    "expected-manifest", "partition", "protocol", "variant", "expected-input-sha",
                    "max-candidates", "max-evidence-references", "max-context-utf8-bytes", "max-output-utf8-bytes");
                var config = ReadPartitionGenerator(parsed, readConfiguration);
                var manifest = workspace.BuildAblCodeSynthesisPartitionManifest(
                    parsed.Required("result"), parsed.Required("report"), config, ReadPartitionLimits(parsed),
                    cancellation, parsed.Optional("member-assignment-map"));
                Wire.Require(string.Equals(manifest.Id, parsed.Required("expected-manifest"), StringComparison.Ordinal),
                    "El manifiesto reconstruido ya no coincide con --expected-manifest; genere un preview nuevo.");
                return workspace.PrepareAblCodeSynthesisPartition(manifest, parsed.Required("partition"),
                    parsed.Required("protocol"), parsed.Required("variant"), config, ReadPartitionLimits(parsed),
                    parsed.Optional("expected-input-sha"));
            }

            case "code synthesis partitions run":
            {
                parsed.Allow("state", "plan", "generator", "owner", "lease-seconds");
                var config = ReadPartitionGenerator(parsed, readConfiguration);
                using var generator = config.Create();
                return workspace.RunAblCodeSynthesisAsync(parsed.Required("plan"), generator,
                    parsed.Optional("owner") ?? "abl-code-synthesis-local", parsed.Integer("lease-seconds", 300),
                    cancellation).GetAwaiter().GetResult();
            }

            case "code synthesis partitions reports":
                parsed.Allow("state", "plan", "all");
                return workspace.AblCodeSynthesisReports(parsed.Required("plan"), parsed.Boolean("all", false));

            case "code synthesis partitions report":
                parsed.Allow("state", "report", "historical");
                return workspace.AblCodeSynthesisReportView(parsed.Required("report"), parsed.Boolean("historical", false));

            default:
                throw new ArgumentException("Subcomando de particiones de síntesis ABL desconocido. Utilice --help.");
        }
    }
}
