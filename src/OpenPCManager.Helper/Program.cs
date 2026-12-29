using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Helper;
using OpenPCManager.Windows;

namespace OpenPCManager.Helper;

internal static class Program
{
    private const int ConnectTimeoutMs = 10_000;
    private const int ErrorBrokenPipe = 109;
    private const int ErrorPipeNotConnected = 233;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekNamedPipe(
        SafePipeHandle namedPipe,
        IntPtr buffer,
        uint bufferSize,
        IntPtr bytesRead,
        out uint totalBytesAvail,
        IntPtr bytesLeftThisMessage);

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
            using var runCts = new CancellationTokenSource();
            var dispatchTask = Task.Run(() => dispatcher.DispatchRawJsonCancellable(payload, runCts.Token));

            // Monitor parent pipe health so cancelling or closing the client terminates long-running repair trees promptly.
            while (!dispatchTask.Wait(250))
            {
                if (!client.IsConnected)
                {
                    runCts.Cancel();
                    break;
                }

                if (!PeekNamedPipe(client.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out _, IntPtr.Zero))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err is ErrorBrokenPipe or ErrorPipeNotConnected)
                    {
                        runCts.Cancel();
                        break;
                    }
                }
            }

            if (!dispatchTask.Wait(TimeSpan.FromSeconds(5)))
            {
                // Client disconnected and operation did not respond to cooperative cancel within grace period.
                return 5;
            }

            var response = dispatchTask.GetAwaiter().GetResult();
            if (client.IsConnected)
            {
                HelperPipeProtocol.WriteFramed(client, HelperPipeProtocol.SerializeResponse(response));
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
