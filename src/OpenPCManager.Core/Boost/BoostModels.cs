using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Boost;

public sealed record ProcessInstance(
    int Pid, DateTime StartTimeUtc, string ImageName, string ExecutablePath,
    long WorkingSetBytes, bool HasMainWindow);

public sealed record BackgroundAppGroup(
    string Id, string DisplayName, string ExecutablePath,
    long TotalWorkingSetBytes, int ProcessCount, bool HasMainWindow,
    IReadOnlyList<ProcessInstance> Instances);

public sealed record ProcessTarget(int Pid, DateTime StartTimeUtc, string ImageName, string ExecutablePath);

public enum ProcessCloseStatus
{
    Closed,
    StillRunning,
    AlreadyExited,
    Protected,
    Mismatch,
    AccessDenied,
    Failed,
}

public sealed record ProcessCloseItemResult(
    string GroupId, string DisplayName, int ClosedCount, int StillRunningCount,
    int SkippedCount, long FreedBytes, ProcessCloseStatus Status);

public sealed record ProcessCloseSummary(
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, bool Cancelled,
    int ClosedGroups, int StillRunningGroups, long EstimatedFreedBytes,
    IReadOnlyList<ProcessCloseItemResult> Results);

/// <summary>Read-only view of background apps belonging to the current user session.</summary>
public interface IProcessReader
{
    IReadOnlyList<ProcessInstance> ListCurrentUserProcesses();
}

/// <summary>Gracefully asks a verified process instance to exit. Must never force-kill.</summary>
public interface IProcessCloser
{
    ProcessCloseStatus CloseGracefully(ProcessInstance instance, TimeSpan timeout, CancellationToken cancel = default);
}

/// <summary>Hard protection rules ensuring system, shell, security, self and ancestor processes cannot be targeted.</summary>
public static class ProcessPolicy
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "fontdrvhost", "sihost",
        "explorer", "ctfmon", "taskhostw", "runtimebroker", "shellexperiencehost",
        "startmenuexperiencehost", "searchhost", "searchindexer", "textinputhost",
        "lockapp", "applicationframehost", "conhost", "openconsole", "audiodg",
        "spoolsv", "msmpeng", "securityhealthservice", "securityhealthsystray",
        "nissrv", "mpdefendercoreservice", "wmiprvse", "dllhost", "msiexec",
        "tiworker", "trustedinstaller", "wuauclt", "mousocoreworker", "taskmgr",
        "openpcmanager", "pcctl",
    };

    public static bool IsProtected(
        string imageName, string? executablePath, int pid, int currentPid,
        IReadOnlySet<int>? protectedPids = null)
    {
        if (pid <= 4 || pid == currentPid || (protectedPids is not null && protectedPids.Contains(pid)))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(imageName))
        {
            return true;
        }

        var stem = Path.GetFileNameWithoutExtension(imageName.Trim());
        if (ProtectedNames.Contains(stem))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            var normalized = executablePath.Trim().Replace('/', '\\');
            var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(systemRoot))
            {
                systemRoot = systemRoot.TrimEnd('\\');
                foreach (var folder in new[] { "System32", "SysWOW64", "WinSxS", "SystemApps" })
                {
                    var prefix = systemRoot + "\\" + folder + "\\";
                    if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static IReadOnlyList<BackgroundAppGroup> GroupUserApps(
        IReadOnlyList<ProcessInstance> raw, int currentPid,
        IReadOnlySet<int>? protectedPids = null, long minBytes = 10L * 1024 * 1024)
    {
        var eligible = raw
            .Where(p => !IsProtected(p.ImageName, p.ExecutablePath, p.Pid, currentPid, protectedPids))
            .ToList();

        var groups = eligible
            .GroupBy(
                p => string.IsNullOrWhiteSpace(p.ExecutablePath) ? p.ImageName.Trim().ToLowerInvariant() : p.ExecutablePath.Trim().ToLowerInvariant(),
                StringComparer.Ordinal)
            .Select(g =>
            {
                var instances = g.OrderByDescending(i => i.WorkingSetBytes).ToList();
                var rep = instances[0];
                var display = Path.GetFileNameWithoutExtension(rep.ImageName);
                if (string.IsNullOrWhiteSpace(display))
                {
                    display = rep.ImageName;
                }

                var total = instances.Sum(i => Math.Max(0, i.WorkingSetBytes));
                var hasWindow = instances.Any(i => i.HasMainWindow);
                var id = "proc-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(g.Key)))[..12];
                return new BackgroundAppGroup(id, display, rep.ExecutablePath, total, instances.Count, hasWindow, instances);
            })
            .Where(g => g.HasMainWindow || g.TotalWorkingSetBytes >= minBytes)
            .OrderByDescending(g => g.TotalWorkingSetBytes)
            .ToList();

        return groups;
    }
}

/// <summary>Executes an approved graceful close plan for non-protected user processes.</summary>
public sealed class BoostEngine(
    IProcessCloser closer, int currentPid, IReadOnlySet<int>? protectedPids, TimeProvider clock, TimeSpan? closeTimeout = null)
{
    private readonly TimeSpan _timeout = closeTimeout ?? TimeSpan.FromSeconds(5);

    public ProcessCloseSummary Execute(
        ApprovedProcessClose approval, IReadOnlyList<BackgroundAppGroup> groups,
        CancellationToken cancel = default, IProgress<(int Completed, int Total, string Name)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(groups);
        var startedAt = clock.GetUtcNow();
        if (approval.IsConsumed || startedAt > approval.ExpiresAt || approval.Targets.Count == 0)
        {
            throw new InvalidOperationException("The process close approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashProcessTargets(approval.Targets);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.TargetsHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The process close approval is no longer valid.");
        }

        var allowed = approval.Targets.ToDictionary(t => (t.Pid, t.StartTimeUtc), t => t);
        var selectedGroups = groups
            .Select(g => (Group: g, Instances: g.Instances.Where(i => allowed.ContainsKey((i.Pid, i.StartTimeUtc))).ToList()))
            .Where(x => x.Instances.Count > 0)
            .ToList();

        var totalInstances = selectedGroups.Sum(x => x.Instances.Count);
        var completed = 0;
        var cancelled = false;
        var results = new List<ProcessCloseItemResult>(selectedGroups.Count);
        long freedBytes = 0;
        var closedGroups = 0;
        var stillRunningGroups = 0;

        foreach (var (group, instances) in selectedGroups)
        {
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var closed = 0;
            var stillRunning = 0;
            var skipped = 0;
            long groupFreed = 0;

            foreach (var instance in instances)
            {
                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var target = allowed[(instance.Pid, instance.StartTimeUtc)];
                ProcessCloseStatus status;
                if (!string.Equals(target.ImageName, instance.ImageName, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(target.ExecutablePath, instance.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                {
                    status = ProcessCloseStatus.Mismatch;
                }
                else if (ProcessPolicy.IsProtected(instance.ImageName, instance.ExecutablePath, instance.Pid, currentPid, protectedPids))
                {
                    status = ProcessCloseStatus.Protected;
                }
                else
                {
                    status = closer.CloseGracefully(instance, _timeout, cancel);
                }

                if (status == ProcessCloseStatus.Closed)
                {
                    closed++;
                    groupFreed += Math.Max(0, instance.WorkingSetBytes);
                }
                else if (status == ProcessCloseStatus.StillRunning)
                {
                    stillRunning++;
                }
                else
                {
                    skipped++;
                }

                completed++;
                progress?.Report((completed, totalInstances, group.DisplayName));
            }

            var groupStatus = stillRunning > 0 ? ProcessCloseStatus.StillRunning
                : closed > 0 ? ProcessCloseStatus.Closed
                : ProcessCloseStatus.Failed;
            if (stillRunning > 0)
            {
                stillRunningGroups++;
            }
            else if (closed > 0)
            {
                closedGroups++;
            }

            freedBytes += groupFreed;
            results.Add(new(group.Id, group.DisplayName, closed, stillRunning, skipped, groupFreed, groupStatus));
        }

        return new(startedAt, clock.GetUtcNow(), cancelled, closedGroups, stillRunningGroups, freedBytes, results);
    }
}
