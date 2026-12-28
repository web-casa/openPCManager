using System.Security.Principal;
using System.Text;
using OpenPCManager.Cli;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
using OpenPCManager.Windows;

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
// Never emit a UTF-8 BOM onto stdout, which breaks strict JSON-RPC framing in MCP stdio mode.
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

var userId = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
var userName = Environment.UserName;
var activeRules = RuleCatalog.LoadActive();
var scanner = new Scanner(new FileReader(), FileReader.KnownFolder, TimeProvider.System);
var store = new SnapshotStore(SnapshotStore.DefaultFolder, TimeProvider.System, FileReader.KnownFolder);

if (args is ["mcp"])
{
    var service = new ReadOnlyPcctlService(
        scanner,
        store,
        activeRules.Rules,
        userId,
        userName,
        new SecurityReader(),
        new SystemMeter(),
        (IStartupReader)new StartupManager(),
        (IInstalledAppReader)new InstalledAppManager(),
        TimeProvider.System,
        activeRules.RulesVersion,
        new NetworkDiagnosticsManager(),
        new HardwareReader(),
        new DefenderAdvancedReader(),
        new FirewallAuditor());
    await PcctlMcpServer.RunStdioAsync(service, cancel.Token);
    return CliRunner.Ok;
}

if (args is ["mcp", ..])
{
    Console.Error.WriteLine("pcctl mcp takes no arguments (stdio transport only).");
    return CliRunner.BadArguments;
}

var runner = new CliRunner(scanner, store, activeRules.Rules, userId, userName, Console.Out, Console.Error, activeRules.RulesVersion);
return runner.Run(args, cancel.Token);
