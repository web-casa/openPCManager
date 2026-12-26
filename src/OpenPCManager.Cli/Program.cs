using System.Security.Principal;
using OpenPCManager.Cli;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
Console.OutputEncoding = System.Text.Encoding.UTF8;

var runner = new CliRunner(
    new Scanner(new FileReader(), FileReader.KnownFolder, TimeProvider.System, RuleCatalog.InstalledOnThisPc()),
    new SnapshotStore(SnapshotStore.DefaultFolder, TimeProvider.System),
    RuleCatalog.All,
    WindowsIdentity.GetCurrent().User?.Value ?? "unknown",
    Environment.UserName,
    Console.Out,
    Console.Error);
return runner.Run(args, cancel.Token);
