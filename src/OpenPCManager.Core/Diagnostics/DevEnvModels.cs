using System.Text;

namespace OpenPCManager.Core.Diagnostics;

public sealed record DevRuntimeInfo(
    string Name,
    string Executable,
    bool IsInstalled,
    string? Version,
    string? Path);

public sealed record VirtualDiskInfo(
    string Source,
    string Name,
    string Path,
    long Bytes,
    string SuggestedReclaimCommand);

public sealed record DevCacheFolderInfo(
    string Id,
    string DisplayName,
    string Path,
    long Bytes,
    int FileCount,
    bool Exists,
    bool IsRebuildable);

public sealed record DevEnvSnapshot(
    DateTimeOffset ScannedAtUtc,
    IReadOnlyList<DevRuntimeInfo> Runtimes,
    IReadOnlyList<VirtualDiskInfo> VirtualDisks,
    IReadOnlyList<DevCacheFolderInfo> Caches,
    long TotalVirtualDiskBytes,
    long TotalCacheBytes);

/// <summary>Strictly read-only inspector for local dev toolchains, WSL/Docker VHDX files, and rebuildable caches.</summary>
public interface IDevEnvInspector
{
    Task<DevEnvSnapshot> InspectAsync(CancellationToken cancellationToken = default);
}

public static class DevEnvReportFormatter
{
    public static string FormatSummary(DevEnvSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder();
        sb.AppendLine($"OpenPCManager Dev Environment Summary ({snapshot.ScannedAtUtc:yyyy-MM-dd HH:mm}Z)");
        sb.AppendLine();
        sb.AppendLine("Runtimes:");
        foreach (var r in snapshot.Runtimes.Where(x => x.IsInstalled))
        {
            sb.AppendLine($"- {r.Name}: {r.Version ?? "installed"}");
        }

        sb.AppendLine();
        sb.AppendLine($"Virtual Disks (Total: {FormatBytes(snapshot.TotalVirtualDiskBytes)}):");
        foreach (var v in snapshot.VirtualDisks)
        {
            sb.AppendLine($"- [{v.Source}] {v.Name}: {FormatBytes(v.Bytes)}");
        }

        sb.AppendLine();
        sb.AppendLine($"Rebuildable Dev Caches (Total: {FormatBytes(snapshot.TotalCacheBytes)}):");
        foreach (var c in snapshot.Caches.Where(x => x.Exists && x.Bytes > 0))
        {
            sb.AppendLine($"- {c.DisplayName}: {FormatBytes(c.Bytes)} ({c.FileCount:N0} files)");
        }

        return sb.ToString();
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double val = bytes;
        var idx = 0;
        while (val >= 1024 && idx < units.Length - 1)
        {
            val /= 1024;
            idx++;
        }

        return $"{val:0.#} {units[idx]}";
    }
}
