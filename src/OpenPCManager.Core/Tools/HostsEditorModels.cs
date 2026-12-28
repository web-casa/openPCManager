using System.Net;

namespace OpenPCManager.Core.Tools;

/// <summary>
/// Classification of a single line inside a Windows <c>hosts</c> file.
/// </summary>
public enum HostsLineKind
{
    Blank,
    Comment,
    Entry,
    Unparsed,
}

/// <summary>
/// Structured representation of one line in a <c>hosts</c> file, preserving raw content for comments
/// and blank lines.
/// </summary>
public sealed record HostsLineItem(
    int LineNumber,
    HostsLineKind Kind,
    string RawLine,
    bool Enabled = true,
    string? IpAddress = null,
    IReadOnlyList<string>? Hostnames = null,
    string? InlineComment = null,
    bool HasCriticalDomainWarning = false,
    IReadOnlyList<string>? Warnings = null);

/// <summary>
/// Parsed <c>hosts</c> file document preserving line ordering, comments, blank lines, and line endings.
/// </summary>
public sealed record HostsDocument(
    IReadOnlyList<HostsLineItem> Lines,
    string NewLine = "\r\n",
    bool HasTrailingNewLine = true)
{
    public int EntryCount => Lines.Count(l => l.Kind == HostsLineKind.Entry);
    public int EnabledEntryCount => Lines.Count(l => l.Kind == HostsLineKind.Entry && l.Enabled);
    public int WarningCount => Lines.Count(l => l.HasCriticalDomainWarning);
    public bool HasCriticalWarnings => Lines.Any(l => l.HasCriticalDomainWarning && l.Enabled);
}

/// <summary>
/// Metadata for a timestamped backup snapshot of a <c>hosts</c> file.
/// </summary>
public sealed record HostsSnapshotInfo(
    string SnapshotId,
    string FilePath,
    DateTimeOffset CreatedAtUtc,
    long SizeBytes,
    string Sha256);

/// <summary>
/// Outcome of creating a <c>hosts</c> file backup snapshot.
/// </summary>
public sealed record HostsSnapshotResult(
    bool Succeeded,
    HostsSnapshotInfo? Snapshot,
    string? Error = null);

/// <summary>
/// Outcome of saving or restoring a <c>hosts</c> file.
/// </summary>
public sealed record HostsSaveResult(
    bool Succeeded,
    HostsSnapshotInfo? BackupSnapshot,
    IReadOnlyList<string> Warnings,
    string? Error = null);

/// <summary>
/// Detects edits that target security-sensitive, OS update, developer, banking, loopback, or
/// Defender/telemetry hostnames.
/// </summary>
public static class HostsCriticalDomainPolicy
{
    private static readonly string[] ExactOrSuffixDomains =
    [
        "windowsupdate.com",
        "update.microsoft.com",
        "windowsupdate.microsoft.com",
        "microsoft.com",
        "microsoftonline.com",
        "github.com",
        "githubusercontent.com",
        "githubassets.com",
        "smartscreen.microsoft.com",
        "vortex.data.microsoft.com",
        "settings-win.data.microsoft.com",
        "telemetry.microsoft.com",
        "watson.telemetry.microsoft.com",
        "events.data.microsoft.com",
        "wdcp.microsoft.com",
        "wdcpalt.microsoft.com",
        "definitionupdates.microsoft.com",
        "mp.microsoft.com",
        "wns.windows.com",
    ];

    public static IReadOnlyList<string> EvaluateWarnings(string? ipAddress, IReadOnlyList<string>? hostnames)
    {
        if (hostnames is null || hostnames.Count == 0)
        {
            return [];
        }

        var isLoopback = false;
        if (!string.IsNullOrWhiteSpace(ipAddress) && IPAddress.TryParse(ipAddress, out var parsedIp))
        {
            isLoopback = IPAddress.IsLoopback(parsedIp);
        }

        var warnings = new List<string>();
        foreach (var rawHost in hostnames)
        {
            var host = rawHost.Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0)
            {
                continue;
            }

            if (host == "localhost")
            {
                if (!isLoopback)
                {
                    AddUnique(warnings, $"Critical domain warning: 'localhost' is mapped to non-loopback address '{ipAddress}'.");
                }

                continue;
            }

            if (MatchesDomain(host, "windowsupdate") || host.Contains("windowsupdate", StringComparison.Ordinal))
            {
                AddUnique(warnings, $"Critical domain warning: '{host}' affects Windows Update.");
                continue;
            }

            if (host.Contains("defender", StringComparison.Ordinal)
                || host.Contains("smartscreen", StringComparison.Ordinal)
                || host.Contains("telemetry", StringComparison.Ordinal)
                || host.EndsWith(".data.microsoft.com", StringComparison.Ordinal)
                || host.StartsWith("wdcp", StringComparison.Ordinal) && host.EndsWith(".microsoft.com", StringComparison.Ordinal))
            {
                AddUnique(warnings, $"Critical domain warning: '{host}' is a Defender or telemetry endpoint.");
                continue;
            }

            if (MatchesDomain(host, "microsoft.com") || host.Contains("microsoft", StringComparison.Ordinal))
            {
                AddUnique(warnings, $"Critical domain warning: '{host}' belongs to Microsoft.");
                continue;
            }

            if (MatchesDomain(host, "github.com") || host.Contains("github", StringComparison.Ordinal))
            {
                AddUnique(warnings, $"Critical domain warning: '{host}' belongs to GitHub.");
                continue;
            }

            if (IsBankDomain(host))
            {
                AddUnique(warnings, $"Critical domain warning: '{host}' appears to be a banking domain.");
                continue;
            }

            foreach (var protectedDomain in ExactOrSuffixDomains)
            {
                if (MatchesDomain(host, protectedDomain))
                {
                    AddUnique(warnings, $"Critical domain warning: '{host}' matches protected domain '{protectedDomain}'.");
                    break;
                }
            }
        }

        return warnings.AsReadOnly();
    }

    private static bool MatchesDomain(string host, string domain)
        => host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool IsBankDomain(string host)
    {
        var labels = host.Split('.');
        foreach (var label in labels)
        {
            if (label.Contains("bank", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddUnique(List<string> list, string message)
    {
        if (!list.Contains(message, StringComparer.Ordinal))
        {
            list.Add(message);
        }
    }
}

/// <summary>
/// Manages structured parsing, editing, critical-domain checks, atomic timestamped snapshots, and
/// snapshot restoration for a Windows <c>hosts</c> file.
/// </summary>
public interface IHostsEditorManager
{
    HostsDocument Load();

    HostsSnapshotResult CreateSnapshot();

    IReadOnlyList<HostsSnapshotInfo> ListSnapshots();

    HostsSaveResult Save(HostsDocument document, bool createBackupFirst = true, bool allowCriticalDomains = false);

    HostsSaveResult RestoreSnapshot(string snapshotId, bool createBackupBeforeRestore = true);
}
