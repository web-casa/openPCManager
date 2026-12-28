using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Diagnostics;

public enum DiagnosticSymptom
{
    SlowBoot,
    DiskFull,
    NoInternet,
    AppWontOpen,
    FileCantDelete,
    SystemLag,
    BatteryDrain,
}

public enum DiagnosticSeverity
{
    Ok,
    Attention,
    ActionNeeded,
    Info,
}

public sealed record DiagnosticFinding(
    string Title,
    string Detail,
    DiagnosticSeverity Severity,
    string? ActionLabel = null,
    string? ActionPageKey = null);

public sealed record DiagnosticRunResult(
    DiagnosticSymptom Symptom,
    DateTimeOffset RanAtUtc,
    string Summary,
    IReadOnlyList<DiagnosticFinding> Findings);

public sealed record RedactedDiagnosticSnapshot(
    DateTimeOffset GeneratedAtUtc,
    string AppVersion,
    string OsDescription,
    string Architecture,
    int HealthScore,
    long SystemDriveFreeBytes,
    long SystemDriveTotalBytes,
    double? CpuPercent,
    long MemoryUsedBytes,
    long MemoryTotalBytes,
    int StartupEnabledCount,
    int HighImpactStartupCount,
    int BackgroundAppCount,
    long BackgroundMemoryBytes,
    string SecuritySummary,
    string NetworkSummary,
    string HardwareSummary,
    IReadOnlyList<string> DevToolSummaries);

/// <summary>
/// Exports a self-contained, redacted diagnostic snapshot in Markdown, JSON, or HTML
/// with no external assets and automatic user-profile / username scrubbing.
/// </summary>
public static class DiagnosticReportExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static RedactedDiagnosticSnapshot Redact(
        RedactedDiagnosticSnapshot snapshot,
        string? userProfile = null,
        string? userName = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var profile = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var name = userName ?? Environment.UserName;

        string Scrub(string text) => ConfigTransferService.RedactText(text ?? "", profile, name);

        return snapshot with
        {
            OsDescription = Scrub(snapshot.OsDescription),
            SecuritySummary = Scrub(snapshot.SecuritySummary),
            NetworkSummary = Scrub(snapshot.NetworkSummary),
            HardwareSummary = Scrub(snapshot.HardwareSummary),
            DevToolSummaries = snapshot.DevToolSummaries.Select(Scrub).ToList(),
        };
    }

    public static string ToJson(
        RedactedDiagnosticSnapshot snapshot,
        string? userProfile = null,
        string? userName = null) =>
        JsonSerializer.Serialize(Redact(snapshot, userProfile, userName), JsonOptions);

    public static string ToMarkdown(
        RedactedDiagnosticSnapshot snapshot,
        string? userProfile = null,
        string? userName = null)
    {
        var s = Redact(snapshot, userProfile, userName);
        var sb = new StringBuilder();
        sb.AppendLine("# OpenPCManager Diagnostic Report (Redacted)");
        sb.AppendLine();
        sb.AppendLine($"- **Generated (UTC)**: {s.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"- **App Version**: {s.AppVersion}");
        sb.AppendLine($"- **OS**: {s.OsDescription} ({s.Architecture})");
        sb.AppendLine($"- **Health Score**: {s.HealthScore} / 100");
        sb.AppendLine();
        sb.AppendLine("## System Overview");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| CPU | {(s.CpuPercent is double cpu ? $"{cpu:0.#}%" : "—")} |");
        sb.AppendLine($"| Memory | {FormatBytes(s.MemoryUsedBytes)} / {FormatBytes(s.MemoryTotalBytes)} |");
        sb.AppendLine($"| System Drive Free | {FormatBytes(s.SystemDriveFreeBytes)} / {FormatBytes(s.SystemDriveTotalBytes)} |");
        sb.AppendLine($"| Startup Items (Enabled / High) | {s.StartupEnabledCount} / {s.HighImpactStartupCount} |");
        sb.AppendLine($"| Background Apps | {s.BackgroundAppCount} ({FormatBytes(s.BackgroundMemoryBytes)}) |");
        sb.AppendLine();
        sb.AppendLine("## Module Summaries");
        sb.AppendLine();
        sb.AppendLine($"- **Security**: {s.SecuritySummary}");
        sb.AppendLine($"- **Network**: {s.NetworkSummary}");
        sb.AppendLine($"- **Hardware**: {s.HardwareSummary}");

        if (s.DevToolSummaries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Developer Toolchains");
            sb.AppendLine();
            foreach (var line in s.DevToolSummaries)
            {
                sb.AppendLine($"- {line}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("> User profile paths and account names were automatically redacted before export.");
        return sb.ToString();
    }

    public static string ToHtml(
        RedactedDiagnosticSnapshot snapshot,
        string? userProfile = null,
        string? userName = null)
    {
        var s = Redact(snapshot, userProfile, userName);
        static string H(string value) => WebUtility.HtmlEncode(value);

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"utf-8\" />");
        sb.AppendLine("<title>OpenPCManager Diagnostic Report</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:'Segoe UI','Microsoft YaHei UI',sans-serif;background:#f2f6fb;color:#0e1b2c;margin:0;padding:32px;}");
        sb.AppendLine(".wrap{max-width:860px;margin:0 auto;}");
        sb.AppendLine(".card{background:#fff;border:1px solid #dde6f0;border-radius:12px;padding:22px 26px;margin-bottom:16px;}");
        sb.AppendLine("h1{font-size:24px;margin:0 0 6px;}h2{font-size:16px;margin:0 0 12px;color:#1257b5;}");
        sb.AppendLine(".meta{color:#4f6078;font-size:13px;}");
        sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:14px;}");
        sb.AppendLine("td,th{text-align:left;padding:8px 10px;border-bottom:1px solid #e6edf5;}");
        sb.AppendLine(".pill{display:inline-block;background:#e4effc;color:#1257b5;border-radius:999px;padding:3px 10px;font-size:12px;font-weight:600;}");
        sb.AppendLine("ul{margin:6px 0 0;padding-left:20px;line-height:1.7;}");
        sb.AppendLine("</style></head><body><div class=\"wrap\">");
        sb.AppendLine("<div class=\"card\">");
        sb.AppendLine($"<h1>OpenPCManager Diagnostic Report <span class=\"pill\">Score {s.HealthScore}/100</span></h1>");
        sb.AppendLine($"<div class=\"meta\">Generated (UTC): {H($"{s.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss}Z")} · Version {H(s.AppVersion)} · {H(s.OsDescription)} ({H(s.Architecture)})</div>");
        sb.AppendLine("</div>");
        sb.AppendLine("<div class=\"card\"><h2>System Overview</h2><table>");
        sb.AppendLine($"<tr><th>CPU</th><td>{H(s.CpuPercent is double cpu ? $"{cpu:0.#}%" : "—")}</td></tr>");
        sb.AppendLine($"<tr><th>Memory</th><td>{H($"{FormatBytes(s.MemoryUsedBytes)} / {FormatBytes(s.MemoryTotalBytes)}")}</td></tr>");
        sb.AppendLine($"<tr><th>System Drive Free</th><td>{H($"{FormatBytes(s.SystemDriveFreeBytes)} / {FormatBytes(s.SystemDriveTotalBytes)}")}</td></tr>");
        sb.AppendLine($"<tr><th>Startup Items (Enabled / High)</th><td>{s.StartupEnabledCount} / {s.HighImpactStartupCount}</td></tr>");
        sb.AppendLine($"<tr><th>Background Apps</th><td>{s.BackgroundAppCount} ({H(FormatBytes(s.BackgroundMemoryBytes))})</td></tr>");
        sb.AppendLine("</table></div>");
        sb.AppendLine("<div class=\"card\"><h2>Module Summaries</h2><ul>");
        sb.AppendLine($"<li><strong>Security:</strong> {H(s.SecuritySummary)}</li>");
        sb.AppendLine($"<li><strong>Network:</strong> {H(s.NetworkSummary)}</li>");
        sb.AppendLine($"<li><strong>Hardware:</strong> {H(s.HardwareSummary)}</li>");
        sb.AppendLine("</ul></div>");

        if (s.DevToolSummaries.Count > 0)
        {
            sb.AppendLine("<div class=\"card\"><h2>Developer Toolchains</h2><ul>");
            foreach (var line in s.DevToolSummaries)
            {
                sb.AppendLine($"<li>{H(line)}</li>");
            }

            sb.AppendLine("</ul></div>");
        }

        sb.AppendLine("<div class=\"meta\">User profile paths and account names were automatically redacted before export.</div>");
        sb.AppendLine("</div></body></html>");
        return sb.ToString();
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }
}
