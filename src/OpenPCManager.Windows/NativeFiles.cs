using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenPCManager.Windows;

/// <summary>Shared Win32 file helpers used by both the read-only scanner and the handle-verified cleaner.</summary>
internal static class NativeFiles
{
    // Offline, recall-on-open and recall-on-data-access: the content is not on this disk.
    public const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    public const uint FileReadData = 0x0001;
    public const uint FileReadAttributes = 0x0080;
    public const uint DeleteAccess = 0x00010000;
    public const uint ReadControl = 0x00020000;
    public const uint WriteDac = 0x00040000;
    public const uint Synchronize = 0x00100000;
    public const uint GenericWrite = 0x40000000;
    public const uint CreateNew = 1;
    public const uint OpenExisting = 3;
    public const uint OpenAlways = 4;
    public const uint OpenReparsePoint = 0x00200000;
    public const uint OpenNoRecall = 0x00100000;
    public const uint BackupSemantics = 0x02000000;

    public const uint ObjCaseInsensitive = 0x00000040;
    public const uint FileDirectoryFile = 0x00000001;
    public const uint FileSynchronousIoNonAlert = 0x00000020;
    public const uint FileNonDirectoryFile = 0x00000040;
    public const uint FileOpenForBackupIntent = 0x00004000;
    public const uint FileOpenReparsePointNt = 0x00200000;
    public const uint FileOpenNoRecallNt = 0x00400000;

    public const int StatusObjectNameNotFound = unchecked((int)0xC0000034);
    public const int StatusDeletePending = unchecked((int)0xC0000056);

    public const uint OwnerSecurityInformation = 0x00000001;
    public const uint DaclSecurityInformation = 0x00000004;
    public const uint ProtectedDaclSecurityInformation = 0x80000000;
    public const uint UnprotectedDaclSecurityInformation = 0x20000000;
    public const int SeFileObject = 1;
    public const uint SddlRevision1 = 1;
    public const ushort SeDaclProtected = 0x1000;

    public const int FileDispositionInfoClass = 4;
    public const int FileStreamInfoClass = 7;
    public const int FileFullDirectoryInfoClass = 14;
    public const int FileFullDirectoryRestartInfoClass = 15;
    public const int FileIdInfoClass = 18;
    public const int FileDispositionInfoExClass = 21;

    public const uint FileDispositionFlagDelete = 0x00000001;
    public const uint FileDispositionFlagPosixSemantics = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    public struct BasicInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IdInfo
    {
        public ulong Volume;
        public ulong IdLow, IdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DispositionInfo
    {
        public byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DispositionInfoEx
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityAttributes
    {
        public uint Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr StatusOrPointer;
        public IntPtr Information;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtOpenFile(
        out SafeFileHandle fileHandle, uint desiredAccess, ref ObjectAttributes objectAttributes,
        out IoStatusBlock ioStatusBlock, uint shareAccess, uint openOptions);

    /// <summary>
    /// Opens a direct child relative to an already-pinned directory handle via <c>NtOpenFile</c>
    /// without resolving the parent path again. Rejects separators, colons and dot entries.
    /// </summary>
    public static int OpenRelative(
        SafeFileHandle rootDir, string childName, uint desiredAccess, FileShare share, uint openOptions,
        out SafeFileHandle handle)
    {
        handle = new SafeFileHandle(IntPtr.Zero, ownsHandle: true);
        if (string.IsNullOrEmpty(childName)
            || childName is "." or ".."
            || childName.IndexOfAny(['\\', '/', ':']) >= 0
            || childName.Length * 2 > ushort.MaxValue - 2)
        {
            return unchecked((int)0xC0000033); // STATUS_OBJECT_NAME_INVALID
        }

        var nameBuffer = IntPtr.Zero;
        var unicodePtr = IntPtr.Zero;
        try
        {
            nameBuffer = Marshal.StringToHGlobalUni(childName);
            var byteLen = checked((ushort)(childName.Length * 2));
            var unicode = new UnicodeString
            {
                Length = byteLen,
                MaximumLength = checked((ushort)(byteLen + 2)),
                Buffer = nameBuffer,
            };
            unicodePtr = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            Marshal.StructureToPtr(unicode, unicodePtr, fDeleteOld: false);

            var attrs = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = rootDir.DangerousGetHandle(),
                ObjectName = unicodePtr,
                Attributes = ObjCaseInsensitive,
            };
            return NtOpenFile(out handle, desiredAccess, ref attrs, out _, (uint)share, openOptions);
        }
        finally
        {
            if (unicodePtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(unicodePtr);
            }

            if (nameBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(nameBuffer);
            }
        }
    }

    /// <summary>
    /// Enumerates direct child entries strictly from an open directory handle using
    /// <c>FILE_FULL_DIR_INFO</c>. Returns null on any unexpected error.
    /// </summary>
    public static List<(string Name, FileAttributes Attributes)>? EnumerateDirectoryChildren(SafeFileHandle dirHandle)
    {
        var results = new List<(string Name, FileAttributes Attributes)>();
        var bufferSize = 16 * 1024;
        var buffer = new byte[bufferSize];
        var first = true;

        while (true)
        {
            var infoClass = first ? FileFullDirectoryRestartInfoClass : FileFullDirectoryInfoClass;
            if (!GetFileInformationByHandleEx(dirHandle, infoClass, buffer, (uint)buffer.Length))
            {
                var err = Marshal.GetLastWin32Error();
                if (err is 18 or 2) // ERROR_NO_MORE_FILES, ERROR_FILE_NOT_FOUND
                {
                    return results;
                }

                if (err is 234 or 122 && bufferSize < 256 * 1024) // ERROR_MORE_DATA, ERROR_INSUFFICIENT_BUFFER
                {
                    bufferSize *= 2;
                    buffer = new byte[bufferSize];
                    continue;
                }

                return null;
            }

            first = false;
            var offset = 0;
            while (offset + 68 <= buffer.Length)
            {
                var nextOffset = BitConverter.ToUInt32(buffer, offset);
                var attributes = (FileAttributes)BitConverter.ToUInt32(buffer, offset + 56);
                var nameLenBytes = BitConverter.ToInt32(buffer, offset + 60);
                if (nameLenBytes < 0 || offset + 68 + nameLenBytes > buffer.Length)
                {
                    return null;
                }

                var name = System.Text.Encoding.Unicode.GetString(buffer, offset + 68, nameLenBytes);
                if (name is not "." and not "..")
                {
                    results.Add((name, attributes));
                }

                if (nextOffset == 0)
                {
                    break;
                }

                if (nextOffset > buffer.Length - offset)
                {
                    return null;
                }

                offset += (int)nextOffset;
            }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(
        string name, uint access, FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(
        string name, uint access, FileShare share, ref SecurityAttributes security, uint disposition, uint flags, IntPtr template);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern uint GetSecurityInfo(
        SafeFileHandle handle, int objectType, uint securityInfo,
        out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr securityDescriptor);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern uint SetSecurityInfo(
        SafeFileHandle handle, int objectType, uint securityInfo,
        IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(
        IntPtr securityDescriptor, uint requestedStringSDRevision, uint securityInformation,
        out IntPtr stringSecurityDescriptor, out uint stringSecurityDescriptorLen);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor, uint stringSDRevision,
        out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetSecurityDescriptorDacl(
        IntPtr securityDescriptor, out int daclPresent, out IntPtr dacl, out int daclDefaulted);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetSecurityDescriptorControl(
        IntPtr securityDescriptor, out ushort control, out uint revision);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr LocalFree(IntPtr mem);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandle(SafeFileHandle file, out BasicInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out IdInfo info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, [Out] byte[] buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint GetLongPathNameW(string path, [Out] char[] longPath, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref DispositionInfo info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref DispositionInfoEx info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadFile(SafeFileHandle file, [Out] byte[] buffer, uint bytesToRead, out uint bytesRead, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteFile(SafeFileHandle file, byte[] buffer, uint bytesToWrite, out uint bytesWritten, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FlushFileBuffers(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetFileTime(SafeFileHandle file, IntPtr creation, IntPtr access, ref System.Runtime.InteropServices.ComTypes.FILETIME written);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateDirectoryW(string path, IntPtr security);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetDiskFreeSpaceExW(
        string directoryName, out ulong freeBytesAvailable, out ulong totalBytes, out ulong totalFreeBytes);

    /// <summary>Keeps trailing dots and spaces intact instead of letting Win32 normalise to a neighbour.</summary>
    public static string Extended(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    public static bool IsAt(SafeFileHandle handle, string expected)
    {
        var buffer = new char[expected.Length + 260];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return false;
        }

        var actual = buffer.AsSpan(0, (int)length);
        if (actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // The expected path may use short 8.3 names; the answer never does.
        var longer = new char[buffer.Length];
        var found = GetLongPathNameW(expected, longer, (uint)longer.Length);
        return found > 0 && found < longer.Length && actual.Equals(longer.AsSpan(0, (int)found), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDiskFullError(int win32OrHResult) => (win32OrHResult & 0xFFFF) is 112 or 39;

    public static DateTime ModifiedUtc(in BasicInfo basic)
    {
        var written = ((long)(uint)basic.Written.dwHighDateTime << 32) | (uint)basic.Written.dwLowDateTime;
        return DateTime.FromFileTimeUtc(written);
    }

    public static long Size(in BasicInfo basic) => ((long)basic.SizeHigh << 32) | basic.SizeLow;

    public static string? FinalPath(SafeFileHandle handle, int initialCapacity = 512)
    {
        var capacity = Math.Max(initialCapacity, 260);
        while (capacity <= 32768)
        {
            var buffer = new char[capacity];
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                return new string(buffer, 0, (int)length);
            }

            capacity = Math.Max((int)length + 1, capacity * 2);
        }

        return null;
    }

    public static System.Runtime.InteropServices.ComTypes.FILETIME ToFileTime(DateTime utc)
    {
        var ft = utc.ToFileTimeUtc();
        return new System.Runtime.InteropServices.ComTypes.FILETIME
        {
            dwLowDateTime = unchecked((int)(uint)ft),
            dwHighDateTime = unchecked((int)(uint)(ft >> 32)),
        };
    }

    /// <summary>
    /// Resolves 8.3 short-name aliases and case to the filesystem's canonical path by opening the
    /// deepest existing ancestor without following links.
    /// </summary>
    public static string? CanonicalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        var current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var tail = new Stack<string>();
        while (current.Length > 0)
        {
            var probe = current.Length == 2 && current[1] == ':' ? current + "\\" : current;
            var extended = Extended(probe);
            if (Directory.Exists(extended) || File.Exists(extended))
            {
                using var handle = CreateFileW(
                    extended,
                    FileReadAttributes,
                    FileShare.ReadWrite | FileShare.Delete,
                    IntPtr.Zero,
                    OpenExisting,
                    BackupSemantics | OpenReparsePoint,
                    IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    return null;
                }

                var final = FinalPath(handle);
                if (final is null)
                {
                    return null;
                }

                var resolved = final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + final[8..]
                    : final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..]
                    : final;
                resolved = resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                while (tail.TryPop(out var segment))
                {
                    resolved = Path.Join(resolved, segment);
                }

                return resolved;
            }

            var name = Path.GetFileName(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (name.Length > 0)
            {
                tail.Push(name);
            }

            current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return null;
    }

    public static string? ReadDaclSddl(SafeFileHandle handle)
    {
        if (GetSecurityInfo(handle, SeFileObject, DaclSecurityInformation,
                out _, out _, out _, out _, out var sd) != 0 || sd == IntPtr.Zero)
        {
            return null;
        }

        var sddlPtr = IntPtr.Zero;
        try
        {
            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
                    sd, SddlRevision1, DaclSecurityInformation, out sddlPtr, out _) || sddlPtr == IntPtr.Zero)
            {
                return null;
            }

            return Marshal.PtrToStringUni(sddlPtr);
        }
        finally
        {
            if (sddlPtr != IntPtr.Zero)
            {
                LocalFree(sddlPtr);
            }

            LocalFree(sd);
        }
    }

    public static string? ReadOwnerAndDaclSddl(SafeFileHandle handle)
    {
        const uint info = OwnerSecurityInformation | DaclSecurityInformation;
        if (GetSecurityInfo(handle, SeFileObject, info,
                out _, out _, out _, out _, out var sd) != 0 || sd == IntPtr.Zero)
        {
            return null;
        }

        var sddlPtr = IntPtr.Zero;
        try
        {
            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
                    sd, SddlRevision1, info, out sddlPtr, out _) || sddlPtr == IntPtr.Zero)
            {
                return null;
            }

            return Marshal.PtrToStringUni(sddlPtr);
        }
        finally
        {
            if (sddlPtr != IntPtr.Zero)
            {
                LocalFree(sddlPtr);
            }

            LocalFree(sd);
        }
    }

    public static bool TryParseDacl(string sddl, out IntPtr securityDescriptor, out IntPtr dacl, out bool isProtected)
    {
        securityDescriptor = IntPtr.Zero;
        dacl = IntPtr.Zero;
        isProtected = false;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SddlRevision1, out securityDescriptor, out _)
            || securityDescriptor == IntPtr.Zero)
        {
            return false;
        }

        if (!GetSecurityDescriptorDacl(securityDescriptor, out var present, out dacl, out _) || present == 0
            || !GetSecurityDescriptorControl(securityDescriptor, out var control, out _))
        {
            LocalFree(securityDescriptor);
            securityDescriptor = IntPtr.Zero;
            dacl = IntPtr.Zero;
            return false;
        }

        isProtected = (control & SeDaclProtected) != 0;
        return true;
    }
}
