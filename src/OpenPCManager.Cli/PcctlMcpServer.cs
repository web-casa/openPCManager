using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace OpenPCManager.Cli;

/// <summary>
/// Read-only local stdio MCP server exposing safe system diagnostics and cleanup-plan proposals.
/// Exposes zero write, delete, recycle, elevation, approval, or network-listening capabilities.
/// </summary>
public static class PcctlMcpServer
{
    public const string ServerName = "openpcmanager-pcctl";
    public const string ServerVersion = "0.7.0";

    public const string Instructions =
        "openPCManager read-only local diagnostics server. All tools only read local status or propose " +
        "cleanup plans; they cannot delete, modify, recycle, elevate, or approve anything. User names and " +
        "full file paths are redacted by default. To act on a cleanup plan, save the proposed JSON to a " +
        "file and ask the user to open and approve it in the openPCManager desktop app.";

    public static McpServerOptions CreateOptions(ReadOnlyPcctlService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        return new McpServerOptions
        {
            ServerInfo = new Implementation
            {
                Name = ServerName,
                Version = ServerVersion,
            },
            ServerInstructions = Instructions,
            ToolCollection =
            [
                McpServerTool.Create(
                    () => ToResult(service.GetSystemHealth()),
                    ReadOnlyOptions(
                        "get_system_health",
                        "Get System Health",
                        "Reads current security checks (antivirus, firewall, Defender, UAC, SmartScreen, updates) and resource usage.",
                        idempotent: true)),

                McpServerTool.Create(
                    () => ToResult(service.ListCleanRules()),
                    ReadOnlyOptions(
                        "list_clean_rules",
                        "List Clean Rules",
                        "Lists all active built-in cleanup rules with risk level, minimum age, action, and tokenized locations.",
                        idempotent: true)),

                McpServerTool.Create(
                    ([Description("Maximum number of recent scans to return (1-50).")] int limit = 10) =>
                        ToResult(service.ListRecentScans(limit)),
                    ReadOnlyOptions(
                        "list_recent_scans",
                        "List Recent Scans",
                        "Lists valid, non-expired cleanup scan snapshots for the current user, newest first.",
                        idempotent: true)),

                McpServerTool.Create(
                    (CancellationToken cancel) => ToResult(service.RunCleanScan(cancel)),
                    ReadOnlyOptions(
                        "run_clean_scan",
                        "Run Clean Scan",
                        "Runs a read-only cleanup scan, stores the snapshot locally, and returns a redacted summary.",
                        idempotent: false)),

                McpServerTool.Create(
                    (
                        [Description("Scan UUID from run_clean_scan or list_recent_scans.")] string scanId,
                        [Description("Candidate id (e.g. c-0123456789) from the scan result.")] string candidateId,
                        [Description("When true, returns tokenized paths with username redacted. Defaults to false (null paths).")] bool includePaths = false,
                        [Description("Maximum number of files to return (0-500).")] int limit = 50) =>
                        ToResult(service.InspectCleanCandidate(scanId, candidateId, includePaths, limit)),
                    ReadOnlyOptions(
                        "inspect_clean_candidate",
                        "Inspect Clean Candidate",
                        "Inspects files belonging to one cleanup candidate from a stored scan. Paths are omitted by default.",
                        idempotent: true)),

                McpServerTool.Create(
                    (
                        [Description("Scan UUID from run_clean_scan or list_recent_scans.")] string scanId,
                        [Description("Optional target space to free in GB.")] decimal? freeGb = null,
                        [Description("Optional review candidate ids to include explicitly. Protected items are always refused.")] string[]? includeCandidateIds = null,
                        [Description("When true, excludes rules that require network re-downloads.")] bool offline = false) =>
                        ToResult(service.ProposeCleanPlan(scanId, freeGb, includeCandidateIds, offline)),
                    ReadOnlyOptions(
                        "propose_clean_plan",
                        "Propose Clean Plan",
                        "Builds a read-only cleanup plan JSON matching pcctl.schema.json. Cannot approve or execute cleaning.",
                        idempotent: true)),

                McpServerTool.Create(
                    (
                        [Description("Optional filter: 'all', 'currentUser', or 'machine'.")] string? scope = null,
                        [Description("Maximum number of startup items to return (1-500).")] int limit = 100) =>
                        ToResult(service.ListStartupItems(scope, limit)),
                    ReadOnlyOptions(
                        "list_startup_items",
                        "List Startup Items",
                        "Lists startup entries without exposing raw command lines, file locations, or scheduled task paths.",
                        idempotent: true)),

                McpServerTool.Create(
                    (
                        [Description("Optional case-insensitive filter matching app name or publisher.")] string? query = null,
                        [Description("Maximum number of installed applications to return (1-500).")] int limit = 100) =>
                        ToResult(service.ListInstalledApps(query, limit)),
                    ReadOnlyOptions(
                        "list_installed_apps",
                        "List Installed Apps",
                        "Lists installed desktop and Store apps without exposing install folders or uninstall commands.",
                        idempotent: true)),

                McpServerTool.Create(
                    () => ToResult(service.GetNetworkStatus()),
                    ReadOnlyOptions(
                        "get_network_status",
                        "Get Network Status",
                        "Reads offline local network status (active adapters, proxy flags, hosts summary, connection counts). Never sends outbound probe packets.",
                        idempotent: true)),

                McpServerTool.Create(
                    () => ToResult(service.GetHardwareHealth()),
                    ReadOnlyOptions(
                        "get_hardware_health",
                        "Get Hardware Health",
                        "Reads driverless standard-user hardware overview (CPU, memory, GPU, motherboard/BIOS, disk health, battery health). Zero kernel drivers and zero elevation.",
                        idempotent: true)),

                McpServerTool.Create(
                    (CancellationToken cancel) => ToResult(service.GetDefenderExclusions(cancel)),
                    ReadOnlyOptions(
                        "get_defender_exclusions",
                        "Get Defender Exclusions",
                        "Reads Microsoft Defender exclusions (paths, extensions, processes, IPs) with risk classification. Strictly read-only with username redaction.",
                        idempotent: true)),

                McpServerTool.Create(
                    (
                        [Description("Maximum number of firewall rules to scan (1-200).")] int limit = 50,
                        CancellationToken cancel = default) =>
                        ToResult(service.GetFirewallSummary(limit, cancel)),
                    ReadOnlyOptions(
                        "get_firewall_summary",
                        "Get Firewall Summary",
                        "Reads Windows Firewall profile states and highlights medium/high-risk inbound allow rules. Strictly read-only with username redaction.",
                        idempotent: true)),

                McpServerTool.Create(
                    (
                        [Description("Maximum number of recent Defender events to return (1-500).")] int limit = 50,
                        CancellationToken cancel = default) =>
                        ToResult(service.GetDefenderEvents(limit, cancel)),
                    ReadOnlyOptions(
                        "get_defender_events",
                        "Get Defender Events",
                        "Reads recent Microsoft Defender Operational ASR/CFA block and audit events (IDs 1121-1124, 5007). Strictly read-only and redacted.",
                        idempotent: true)),

                McpServerTool.Create(
                    (CancellationToken cancel) => ToResult(service.GetPersistenceAudit(cancel)),
                    ReadOnlyOptions(
                        "get_persistence_audit",
                        "Get Persistence Audit",
                        "Reads IFEO debugger counts, non-Microsoft Root CA counts, and browser extension metadata inventory. Strictly read-only.",
                        idempotent: true)),

                McpServerTool.Create(
                    (CancellationToken cancel) => ToResult(service.GetPowerDiagnostics(cancel)),
                    ReadOnlyOptions(
                        "get_power_diagnostics",
                        "Get Power Diagnostics",
                        "Reads active power scheme, last wake source, and supported sleep states without changing power settings.",
                        idempotent: true)),

                McpServerTool.Create(
                    (CancellationToken cancel) => ToResult(service.GetSystemAudit(cancel)),
                    ReadOnlyOptions(
                        "get_system_audit",
                        "Get System Audit",
                        "Builds a sanitized aggregate health, security, Defender exclusion, firewall, network, and hardware audit summary. Strictly read-only.",
                        idempotent: true)),
            ],
        };
    }

    public static async Task RunStdioAsync(ReadOnlyPcctlService service, CancellationToken cancel = default)
    {
        var options = CreateOptions(service);
        await using var transport = new StdioServerTransport(options, loggerFactory: null);
        await using var server = McpServer.Create(transport, options, loggerFactory: null);
        await server.RunAsync(cancel).ConfigureAwait(false);
    }

    public static async Task RunStreamAsync(
        ReadOnlyPcctlService service,
        Stream input,
        Stream output,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        var options = CreateOptions(service);
        await using var transport = new StreamServerTransport(input, output, ServerName, loggerFactory: null);
        await using var server = McpServer.Create(transport, options, loggerFactory: null);
        await server.RunAsync(cancel).ConfigureAwait(false);
    }

    private static McpServerToolCreateOptions ReadOnlyOptions(string name, string title, string description, bool idempotent) =>
        new()
        {
            Name = name,
            Title = title,
            Description = description,
            ReadOnly = true,
            Destructive = false,
            Idempotent = idempotent,
            OpenWorld = false,
        };

    private static CallToolResult ToResult(PcctlResult result) =>
        result.Ok
            ? new CallToolResult
            {
                Content = [new TextContentBlock { Text = result.JsonPayload ?? "{}" }],
            }
            : new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = result.ErrorMessage ?? "Request failed." }],
            };
}
