using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using OpenPCManager.Core.Space;
using OpenPCManager.Core.Tidy;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only Windows <c>.lnk</c> resolver backed by COM <c>IShellLinkW</c> + <c>IPersistFile</c>
/// (<c>STGM_READ</c>). Never uses <c>WScript.Shell</c> and never executes shortcuts.
/// </summary>
public sealed class ShellShortcutResolver : IShortcutTargetResolver
{
    private const int StgmRead = 0x00000000;
    private const int SlgpRawPath = 0x0004;
    private const int MaxPathChars = 1024;
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    public ShortcutTargetInfo Resolve(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath)
            || !lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            || !UserFileSafetyPolicy.TryNormalizeLocalPath(lnkPath, out var normalized))
        {
            return new(false, null, true);
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return ResolveOnSta(normalized);
        }

        ShortcutTargetInfo result = new(false, null, true);
        var thread = new Thread(() => result = ResolveOnSta(normalized))
        {
            IsBackground = true,
            Name = "openPCManager-LnkRead",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static ShortcutTargetInfo ResolveOnSta(string normalizedPath)
    {
        object? comObj = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidShellLink, throwOnError: false);
            if (type is null)
            {
                return new(false, null, true);
            }

            comObj = Activator.CreateInstance(type);
            if (comObj is not IPersistFile persistFile || comObj is not IShellLinkW shellLink)
            {
                return new(false, null, true);
            }

            persistFile.Load(normalizedPath, StgmRead);

            var buffer = new StringBuilder(MaxPathChars);
            var hr = shellLink.GetPath(buffer, buffer.Capacity, IntPtr.Zero, SlgpRawPath);
            if (hr != 0)
            {
                return new(false, null, true);
            }

            var raw = buffer.ToString().Trim();
            if (raw.Length == 0)
            {
                return new(false, null, true);
            }

            var expanded = Environment.ExpandEnvironmentVariables(raw).Trim();
            // Reject unexpanded variables, UNC paths, URLs, or MSI/special shell targets.
            if (expanded.Contains('%')
                || expanded.StartsWith(@"\\", StringComparison.Ordinal)
                || expanded.StartsWith("//", StringComparison.Ordinal)
                || expanded.Contains("://", StringComparison.Ordinal)
                || !UserFileSafetyPolicy.TryNormalizeLocalPath(expanded, out var target))
            {
                return new(false, null, true);
            }

            var root = Path.GetPathRoot(target);
            if (string.IsNullOrEmpty(root))
            {
                return new(false, null, true);
            }

            try
            {
                var drive = new DriveInfo(root);
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                {
                    return new(false, null, true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return new(false, null, true);
            }

            return new(true, target, false);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return new(false, null, true);
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
            {
                Marshal.FinalReleaseComObject(comObj);
            }
        }
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
        [PreserveSig] int GetIDList(out IntPtr ppidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        [PreserveSig] int GetHotkey(out short pwHotkey);
        [PreserveSig] int SetHotkey(short wHotkey);
        [PreserveSig] int GetShowCmd(out int piShowCmd);
        [PreserveSig] int SetShowCmd(int iShowCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        [PreserveSig] int Resolve(IntPtr hwnd, int fFlags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
