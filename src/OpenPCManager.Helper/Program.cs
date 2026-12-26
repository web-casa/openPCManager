using System.IO.Pipes;
using System.Security.Principal;
using OpenPCManager.Core.Helper;
using OpenPCManager.Windows;

namespace OpenPCManager.Helper;

internal static class Program
{
    private const int ConnectTimeoutMs = 10_000;

    public static int Main(string[] args)
    {
        if (args.Length != 2
            || !string.Equals(args[0], "--pipe", StringComparison.Ordinal)
            || !HelperPipeProtocol.IsValidPipeName(args[1]))
        {
            Console.Error.WriteLine("Usage: OpenPCManager.Helper --pipe <valid-pipe-name>");
            return 2;
        }

        if (!RuntimeEnvironmentDetector.IsCurrentProcessElevated())
        {
            Console.Error.WriteLine("OpenPCManager.Helper must run elevated.");
            return 3;
        }

        if (!RuntimeEnvironmentDetector.IsTrustedCurrentHelper())
        {
            Console.Error.WriteLine("OpenPCManager.Helper may only run from the installed Program Files directory.");
            return 3;
        }

        try
        {
            using var client = new NamedPipeClientStream(
                ".", args[1], PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
            client.Connect(ConnectTimeoutMs);

            if (!RuntimeEnvironmentDetector.VerifyPipeServerIsInstalledApp(client.SafePipeHandle))
            {
                Console.Error.WriteLine("OpenPCManager.Helper rejected an untrusted pipe server.");
                return 4;
            }

            var payload = HelperPipeProtocol.ReadFramed(client);
            var dispatcher = new HelperDispatcher(new WindowsHelperBackend(), TimeProvider.System);
            var response = dispatcher.DispatchRawJson(payload);
            HelperPipeProtocol.WriteFramed(client, HelperPipeProtocol.SerializeResponse(response));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
