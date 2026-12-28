namespace OpenPCManager.Core.Network;

/// <summary>Result of evaluating whether closing a port-owning process is permitted.</summary>
public sealed record PortProcessCloseDecision(bool Allowed, string? RefusalReason = null);

/// <summary>Hard fail-closed policy preventing termination of system, self, ancestor, or critical OS processes.</summary>
public static class PortProcessPolicy
{
    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "csrss",
        "lsass",
        "winlogon",
        "services",
        "smss",
        "dwm",
        "svchost",
        "wininit",
        "system",
        "idle",
        "registry",
        "fontdrvhost",
        "audiodg",
        "spoolsv",
        "msmpeng",
        "nissrv",
        "securityhealthservice",
    };

    public static PortProcessCloseDecision EvaluateClose(
        int pid,
        string? imageName,
        int currentPid,
        IReadOnlySet<int>? ancestorPids = null)
    {
        if (pid <= 4)
        {
            return new PortProcessCloseDecision(false, $"PID {pid} is a system or invalid process and cannot be closed.");
        }

        if (pid == currentPid)
        {
            return new PortProcessCloseDecision(false, "The current process cannot be closed.");
        }

        if (ancestorPids is not null && ancestorPids.Contains(pid))
        {
            return new PortProcessCloseDecision(false, $"PID {pid} is an ancestor process and cannot be closed.");
        }

        if (string.IsNullOrWhiteSpace(imageName))
        {
            return new PortProcessCloseDecision(false, "Process image name is unknown and cannot be closed.");
        }

        var normalized = imageName.Trim().Replace('/', '\\').TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return new PortProcessCloseDecision(false, "Process image name is invalid and cannot be closed.");
        }

        var stem = Path.GetFileNameWithoutExtension(normalized).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(stem))
        {
            return new PortProcessCloseDecision(false, "Process image name is invalid and cannot be closed.");
        }

        if (CriticalProcessNames.Contains(stem))
        {
            return new PortProcessCloseDecision(false, $"Critical OS process '{stem}' cannot be closed.");
        }

        return new PortProcessCloseDecision(true);
    }
}
