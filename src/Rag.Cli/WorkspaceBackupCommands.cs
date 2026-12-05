using Rag.Core;

namespace Rag.Cli;

public static partial class Program
{
    private static bool IsWorkspaceBackupInvocation(string[] args) =>
        args.Length != 0 && (string.Equals(args[0], "backup", StringComparison.Ordinal) || string.Equals(args[0], "pilot", StringComparison.Ordinal));

    /// <summary>
    /// F6-H1: «pilot backup» respalda estado y configuraciones declaradas (--config "rol=ruta;rol=ruta", roles politica-acceso,
    /// perfil-embeddings, perfil-generacion, configuracion). «pilot restore-check» restaura en un destino controlado y contrasta
    /// (--queries "a|b"); --apply-current-revocations true reaplica en la copia las revocaciones vigentes.
    /// </summary>
    private static (object Result, int ExitCode) RunPilotContinuity(string command, Arguments args, CancellationToken cancellation)
    {
        switch (command)
        {
            case "pilot generation-batch-plan":
                args.Allow("state","library");
                return (new Workspace(args.Required("state")).PlanDocumentLibraryRetirementBatch(args.Required("library"),cancellation),0);
            case "pilot generation-batch-prepare":
                args.Allow("state","library","plan","confirm-no-moves","offline-confirmed");
                return (new Workspace(args.Required("state")).PrepareDocumentLibraryRetirementBatch(args.Required("library"),args.Required("plan"),args.Required("confirm-no-moves")=="true",RequireOfflineConfirmation(args),cancellation),0);
            case "pilot generation-batch-verify":
                args.Allow("state","library","operation","receipt-sha256");
                return (Workspace.OpenReadOnly(args.Required("state")).VerifyDocumentLibraryRetirementBatch(args.Required("library"),args.Required("operation"),args.Required("receipt-sha256"),cancellation),0);
            case "pilot generation-batch-rollback":
                args.Allow("state","library","operation","receipt-sha256","confirm-no-moves","offline-confirmed");
                RequireOfflineConfirmation(args);
                new Workspace(args.Required("state")).RollbackDocumentLibraryRetirementBatch(args.Required("library"),args.Required("operation"),args.Required("receipt-sha256"),args.Required("confirm-no-moves")=="true",cancellation);
                return (new{state="IntentRemoved",movedBytes=0},0);
            case "pilot portable-register":
                args.Allow("state","package","sha256","preview","offline-confirmed");
                return (PortableWorkspaceRecovery.RegisterReferences(args.Required("state"),args.Required("package"),args.Required("sha256"),args.Required("preview"),RequireOfflineConfirmation(args),cancellation),0);
            case "pilot portable-preview":
            case "pilot portable-create":
            {
                args.Allow("state","config","output","preview","offline-confirmed");
                var configs=(args.Optional("config")??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                    .Select(item=>item.Split('=',2) is[var role,var path]?new PortableConfiguration(role.Trim(),path.Trim()):throw new ArgumentException("--config usa rol=ruta." )).ToList();
                if(command.EndsWith("preview",StringComparison.Ordinal)){var p=PortableWorkspaceRecovery.Preview(args.Required("state"),configs,cancellation);return(p,p.Ready?0:2);}
                return(PortableWorkspaceRecovery.Create(args.Required("state"),args.Required("output"),configs,args.Required("preview"),RequireOfflineConfirmation(args),cancellation),0);
            }
            case "pilot portable-check":
                args.Allow("package","destination","sha256","root-map");
                var check=PortableWorkspaceRecovery.PreviewRestore(args.Required("package"),args.Required("destination"),args.Required("sha256"),cancellation,ReadRootMappings(args));
                return(check,check.Ready?0:2);
            case "pilot portable-restore":
                args.Allow("package","destination","sha256","offline-confirmed","root-map");
                return(PortableWorkspaceRecovery.Restore(args.Required("package"),args.Required("destination"),args.Required("sha256"),RequireOfflineConfirmation(args),cancellation,ReadRootMappings(args)),0);
            case "pilot portable-rollback":
                args.Allow("destination","quarantine","receipt-sha256","offline-confirmed");
                PortableWorkspaceRecovery.Rollback(args.Required("destination"),args.Required("quarantine"),args.Required("receipt-sha256"),RequireOfflineConfirmation(args));
                return(new{state="Quarantined",sourceChanged=false},0);
            case "pilot backup":
            {
                args.Allow("state", "output", "config", "offline-confirmed");
                var config = (args.Optional("config") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(item => item.Split('=', 2) is [var role, var path] ? (role.Trim(), path.Trim()) : throw new ArgumentException("--config usa rol=ruta separados por punto y coma."))
                    .ToList();
                return (PilotContinuity.CreateBackup(args.Required("state"), args.Required("output"), config, RequireOfflineConfirmation(args), cancellation), 0);
            }
            case "pilot restore-check":
            {
                args.Allow("backup", "state", "destination", "queries", "apply-current-revocations");
                var apply = args.Optional("apply-current-revocations") is { } text
                    ? bool.TryParse(text, out var value) ? value : throw new ArgumentException("--apply-current-revocations requiere true o false.") : false;
                var report = PilotContinuity.VerifyRestore(args.Required("backup"), args.Required("state"), args.Required("destination"),
                    args.Required("queries").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), apply, cancellation);
                return (report, report.Accepted ? 0 : 2);
            }
            default:
                throw new ArgumentException("Subcomando de piloto desconocido. Utilice pilot backup o pilot restore-check.");
        }
    }

    private static (object Result, int ExitCode) RunWorkspaceBackup(string command, Arguments args, CancellationToken cancellation)
    {
        switch (command)
        {
            case "backup inspect":
            {
                args.Allow("state");
                var inspection = LocalWorkspaceBackup.Inspect(args.Required("state"), cancellation);
                return (inspection, inspection.Ready ? 0 : 2);
            }

            case "backup create":
                args.Allow("state", "output", "offline-confirmed");
                return (LocalWorkspaceBackup.Create(args.Required("state"), args.Required("output"),
                    RequireOfflineConfirmation(args), cancellation), 0);

            case "backup verify":
            {
                args.Allow("package");
                var verification = LocalWorkspaceBackup.Verify(args.Required("package"), cancellation);
                return (verification, verification.Valid ? 0 : 2);
            }

            case "backup restore":
                args.Allow("package", "destination", "offline-confirmed");
                return (LocalWorkspaceBackup.Restore(args.Required("package"), args.Required("destination"),
                    RequireOfflineConfirmation(args), cancellation), 0);

            default:
                throw new ArgumentException("Subcomando de respaldo desconocido. Utilice --help.");
        }
    }

    private static IReadOnlyList<PortableRootMapping> ReadRootMappings(Arguments args)
    {
        var file=args.Optional("root-map");if(file is null)return [];
        Paths.NoLinks(Paths.Full(file));Wire.Require(new FileInfo(file).Length<=65536,"Mapa de raíces fuera de presupuesto.");
        return Wire.Decode<List<PortableRootMapping>>(File.ReadAllText(file));
    }

    private static bool RequireOfflineConfirmation(Arguments args)
    {
        var value = args.Required("offline-confirmed");
        if (!bool.TryParse(value, out var confirmed))
            throw new ArgumentException("--offline-confirmed requiere true o false.");
        if (!confirmed)
            throw new ArgumentException("La operación requiere --offline-confirmed true.");
        return true;
    }
}
