using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Helper;

namespace OpenPCManager.Windows;

/// <summary>
/// Launches the installed <c>OpenPCManager.Helper.exe</c> on demand via UAC (<c>runas</c>) over a
/// single-use, ACL-protected named pipe and verifies the connected client's PID and image path.
/// </summary>
public sealed class HelperClient(string? helperPath) : IHelperTransport
{
    private const int ErrorCancelled = 1223;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    public bool IsAvailable =>
        !string.IsNullOrEmpty(helperPath)
        && RuntimeEnvironmentDetector.IsTrustedHelperPath(helperPath)
        && File.Exists(helperPath);

    public HelperResponse Send(HelperRequest request, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Validate(out var reason))
        {
            return new(HelperStatus.Rejected, reason);
        }

        if (!IsAvailable)
        {
            return new(HelperStatus.NotInstalled);
        }

        var canonicalHelper = NativeFiles.CanonicalPath(helperPath!);
        if (string.IsNullOrEmpty(canonicalHelper))
        {
            return new(HelperStatus.NotInstalled);
        }

        var pipeName = HelperPipeProtocol.CreatePipeName();
        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));

        using var server = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 4096,
            outBufferSize: 4096,
            security);

        Process? process = null;
        try
        {
            try
            {
                process = Process.Start(new ProcessStartInfo(canonicalHelper, $"--pipe {pipeName}")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return new(HelperStatus.Cancelled);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                return new(HelperStatus.Failed, ex.Message);
            }

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            connectCts.CancelAfter(ConnectTimeout);

            var waitPipe = server.WaitForConnectionAsync(connectCts.Token);
            if (process is not null)
            {
                var waitExit = process.WaitForExitAsync(connectCts.Token);
                var finished = Task.WhenAny(waitPipe, waitExit).GetAwaiter().GetResult();
                if (finished == waitExit && !waitPipe.IsCompleted)
                {
                    connectCts.Cancel();
                    return cancel.IsCancellationRequested
                        ? new(HelperStatus.Cancelled)
                        : new(HelperStatus.Failed, $"Helper exited early (code {process.ExitCode}).");
                }
            }

            try
            {
                waitPipe.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return cancel.IsCancellationRequested
                    ? new(HelperStatus.Cancelled)
                    : new(HelperStatus.Failed, "Timed out waiting for helper connection.");
            }

            if (!VerifyConnectedClient(server.SafePipeHandle, process, canonicalHelper))
            {
                return new(HelperStatus.Rejected, "Connected helper process failed identity verification.");
            }

            var payload = HelperPipeProtocol.SerializeRequest(request);
            HelperPipeProtocol.WriteFramed(server, payload);
            byte[] responseBytes;
            using (cancel.Register(() =>
            {
                try { server.Dispose(); } catch { }
            }))
            {
                responseBytes = HelperPipeProtocol.ReadFramedAsync(server, cancel).GetAwaiter().GetResult();
            }

            return HelperPipeProtocol.DeserializeResponse(responseBytes)
                ?? new(HelperStatus.Failed, "Helper returned an invalid response.");
        }
        catch (OperationCanceledException)
        {
            return new(HelperStatus.Cancelled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(HelperStatus.Failed, ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static bool VerifyConnectedClient(SafePipeHandle pipeHandle, Process? launched, string expectedCanonicalHelper)
    {
        if (!GetNamedPipeClientProcessId(pipeHandle, out var clientPid) || clientPid == 0)
        {
            return false;
        }

        if (launched is not null && clientPid != (uint)launched.Id)
        {
            return false;
        }

        var clientImage = TryGetProcessImagePath(clientPid);
        if (string.IsNullOrEmpty(clientImage))
        {
            return false;
        }

        var canonicalClient = NativeFiles.CanonicalPath(clientImage);
        return !string.IsNullOrEmpty(canonicalClient)
            && string.Equals(canonicalClient, expectedCanonicalHelper, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? TryGetProcessImagePath(uint pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size)
                ? buffer.ToString(0, (int)size)
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
