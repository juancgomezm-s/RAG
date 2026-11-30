using Rag.Core;

namespace Rag.Cli;

public static partial class Program
{
    private static object RunMemberAssignmentsCommand(string command, Arguments parsed, Workspace workspace,
        CancellationToken cancellation)
    {
        switch (command)
        {
            case "member-assignments prepare":
                parsed.Allow("state", "source", "control-map", "max-statements", "max-assignments",
                    "max-map-assignments", "snapshot", "generation");
                return workspace.PrepareMemberAssignments(parsed.Required("source"), parsed.Required("control-map"),
                    MemberAssignmentLimits(parsed), parsed.Optional("snapshot"),
                    parsed.Optional("generation") is null ? null : parsed.Long("generation"));

            case "member-assignments run":
                parsed.Allow("state", "source", "control-map", "owner", "lease-seconds", "max-tasks",
                    "max-statements", "max-assignments", "max-map-assignments", "snapshot", "generation");
                return workspace.RunMemberAssignments(parsed.Required("source"), parsed.Required("control-map"),
                    parsed.Integer("max-tasks", 100), MemberAssignmentLimits(parsed),
                    parsed.Optional("owner") ?? "member-assignment-local", parsed.Integer("lease-seconds", 300),
                    cancellation, parsed.Optional("snapshot"),
                    parsed.Optional("generation") is null ? null : parsed.Long("generation"));

            case "member-assignments results":
                parsed.Allow("state", "all");
                return workspace.MemberAssignmentUnits(parsed.Boolean("all", false));

            case "member-assignments maps":
                parsed.Allow("state", "all");
                return workspace.MemberAssignmentMaps(parsed.Boolean("all", false));

            default:
                throw new ArgumentException("Subcomando de asignaciones a miembros desconocido. Utilice --help.");
        }
    }

    private static AblMemberAssignmentLimits MemberAssignmentLimits(Arguments parsed) => new(
        parsed.Integer("max-statements", 10000),
        parsed.Integer("max-assignments", 10000),
        parsed.Integer("max-map-assignments", 100000));
}
