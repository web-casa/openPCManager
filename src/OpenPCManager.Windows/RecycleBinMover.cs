using System.Runtime.InteropServices;
using OpenPCManager.Core.Space;

namespace OpenPCManager.Windows;

/// <summary>
/// Moves validated local user files strictly to the Windows Recycle Bin using Shell COM
/// <c>IFileOperation</c>. Aborts inside <c>PreDeleteItem</c> if Windows cannot guarantee recycling,
/// so files are never silently deleted permanently.
/// </summary>
public sealed class RecycleBinMover(IReadOnlyList<string>? protectedPrefixes = null) : IRecycleBinMover
{
    private const uint FofSilent = 0x0004;
    private const uint FofNoConfirmation = 0x0010;
    private const uint FofAllowUndo = 0x0040;
    private const uint FofNoErrorUi = 0x0400;
    private const uint FofNoRecursion = 0x1000;
    private const uint FofxRecycleOnDelete = 0x00080000;
    private const uint FofxEarlyFailure = 0x00100000;
    private const uint TsfDeleteRecycleIfPossible = 0x00000080;

    private const int EAbort = unchecked((int)0x80004004);
    internal const int CopyEngineSDontProcessChildren = 0x00270008;
    private const int CopyEngineERecycleUnknown = unchecked((int)0x80270035);
    private const int CopyEngineERecycleForceNuke = unchecked((int)0x80270036);
    private const int CopyEngineERecycleSizeTooBig = unchecked((int)0x80270037);
    private const int CopyEngineERecyclePathTooLong = unchecked((int)0x80270038);
    private const int CopyEngineERecycleBinNotFound = unchecked((int)0x80270039);
    private const int CopyEngineERecycleReserved3A = unchecked((int)0x8027003A);
    private const int HrAccessDenied = unchecked((int)0x80070005);
    private const int HrFileNotFound = unchecked((int)0x80070002);
    private const int HrPathNotFound = unchecked((int)0x80070003);
    private const int HrSharingViolation = unchecked((int)0x80070020);
    private const int HrLockViolation = unchecked((int)0x80070021);

    private static readonly Guid ClsidFileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    private readonly IReadOnlyList<string> _protectedPrefixes = protectedPrefixes ?? BuildDefaultProtectedPrefixes();

    public static IReadOnlyList<string> BuildDefaultProtectedPrefixes()
    {
        var list = new List<string>();
        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                list.Add(path);
            }
        }

        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(local))
        {
            Add(Path.Combine(local, "openPCManager"));
            Add(Path.Combine(local, "Programs"));
            Add(Path.Combine(local, "Packages"));
            Add(Path.Combine(local, "Microsoft", "Windows"));
            Add(Path.Combine(local, "Microsoft", "WindowsApps"));
            Add(Path.Combine(local, "Microsoft", "Edge", "User Data"));
            Add(Path.Combine(local, "Google", "Chrome", "User Data"));
            Add(Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"));
            Add(Path.Combine(local, "Vivaldi", "User Data"));
            Add(Path.Combine(local, "Opera Software"));
            Add(Path.Combine(local, "Arc", "User Data"));
            Add(Path.Combine(local, "LibreWolf", "Profiles"));
        }

        if (!string.IsNullOrWhiteSpace(roaming))
        {
            Add(Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"));
            Add(Path.Combine(roaming, "Tencent"));
            Add(Path.Combine(roaming, "Telegram Desktop", "tdata"));
            Add(Path.Combine(roaming, "Discord"));
            Add(Path.Combine(roaming, "Slack"));
        }

        if (!string.IsNullOrWhiteSpace(profile))
        {
            Add(Path.Combine(profile, "Documents", "WeChat Files"));
            Add(Path.Combine(profile, "Documents", "Tencent Files"));
        }

        return list;
    }

    public bool IsProtectedUserFilePath(string fullPath)
    {
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(fullPath, out var normalized))
        {
            return true;
        }

        if (UserFileSafetyPolicy.IsProtectedPath(normalized, _protectedPrefixes))
        {
            return true;
        }

        // Expand 8.3 short-name aliases when possible so short paths like USERDA~1 cannot bypass protected prefixes.
        if (NativeFiles.CanonicalPath(normalized) is { } canonical)
        {
            return UserFileSafetyPolicy.IsProtectedPath(canonical, _protectedPrefixes);
        }

        return File.Exists(NativeFiles.Extended(normalized)) || Directory.Exists(NativeFiles.Extended(normalized));
    }

    public bool HasReparsePointOnPath(string fullPath) =>
        FileCleaner.HasReparsePointOnPath(fullPath);

    public bool IsCloudOnly(string fullPath)
    {
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(fullPath, out var normalized))
        {
            return true;
        }

        try
        {
            var attrs = File.GetAttributes(NativeFiles.Extended(normalized));
            return (attrs & NativeFiles.CloudOnly) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public long? TryGetVolumeFreeBytes(string fullPath)
    {
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(fullPath, out var normalized))
        {
            return null;
        }

        try
        {
            var root = Path.GetPathRoot(normalized);
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public RecycleFileOutcome TryMoveToRecycleBin(string fullPath, out RecycleFileReason reason) =>
        TryMoveInternal(fullPath, expectedFacts: null, out reason);

    public RecycleFileOutcome TryMoveVerifiedToRecycleBin(string fullPath, OpenPCManager.Core.Scan.FileFacts expected, out RecycleFileReason reason) =>
        TryMoveInternal(fullPath, expected, out reason);

    public RecycleFileOutcome TryMoveEmptyDirectoryToRecycleBin(string fullPath, out RecycleFileReason reason)
    {
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(fullPath, out var normalized))
        {
            reason = RecycleFileReason.ProtectedPath;
            return RecycleFileOutcome.Skipped;
        }

        if (IsProtectedUserFilePath(normalized))
        {
            reason = RecycleFileReason.ProtectedPath;
            return RecycleFileOutcome.Skipped;
        }

        if (!Directory.Exists(NativeFiles.Extended(normalized)))
        {
            reason = RecycleFileReason.Missing;
            return RecycleFileOutcome.Skipped;
        }

        if (HasReparsePointOnPath(normalized))
        {
            reason = RecycleFileReason.ReparsePoint;
            return RecycleFileOutcome.Skipped;
        }

        if (IsCloudOnly(normalized))
        {
            reason = RecycleFileReason.CloudOnly;
            return RecycleFileOutcome.Skipped;
        }

        try
        {
            var root = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType != DriveType.Fixed)
            {
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            reason = RecycleFileReason.RecycleBinUnsupported;
            return RecycleFileOutcome.Skipped;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return ExecuteOnSta(normalized, expectedFacts: null, out reason, requireEmptyDirectory: true);
        }

        RecycleFileOutcome outcome = RecycleFileOutcome.Failed;
        RecycleFileReason staReason = RecycleFileReason.Unreadable;
        var thread = new Thread(() => outcome = ExecuteOnSta(normalized, expectedFacts: null, out staReason, requireEmptyDirectory: true))
        {
            IsBackground = true,
            Name = "openPCManager-RecycleBinDir",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        reason = staReason;
        return outcome;
    }

    private RecycleFileOutcome TryMoveInternal(string fullPath, OpenPCManager.Core.Scan.FileFacts? expectedFacts, out RecycleFileReason reason)
    {
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(fullPath, out var normalized))
        {
            reason = RecycleFileReason.ProtectedPath;
            return RecycleFileOutcome.Skipped;
        }

        if (IsProtectedUserFilePath(normalized))
        {
            reason = RecycleFileReason.ProtectedPath;
            return RecycleFileOutcome.Skipped;
        }

        if (!File.Exists(NativeFiles.Extended(normalized)))
        {
            reason = RecycleFileReason.Missing;
            return RecycleFileOutcome.Skipped;
        }

        if (HasReparsePointOnPath(normalized))
        {
            reason = RecycleFileReason.ReparsePoint;
            return RecycleFileOutcome.Skipped;
        }

        if (IsCloudOnly(normalized))
        {
            reason = RecycleFileReason.CloudOnly;
            return RecycleFileOutcome.Skipped;
        }

        try
        {
            var root = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType != DriveType.Fixed)
            {
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            reason = RecycleFileReason.RecycleBinUnsupported;
            return RecycleFileOutcome.Skipped;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return ExecuteOnSta(normalized, expectedFacts, out reason);
        }

        RecycleFileOutcome outcome = RecycleFileOutcome.Failed;
        RecycleFileReason staReason = RecycleFileReason.Unreadable;
        var thread = new Thread(() => outcome = ExecuteOnSta(normalized, expectedFacts, out staReason))
        {
            IsBackground = true,
            Name = "openPCManager-RecycleBin",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        reason = staReason;
        return outcome;
    }

    private RecycleFileOutcome ExecuteOnSta(string normalizedPath, OpenPCManager.Core.Scan.FileFacts? expectedFacts, out RecycleFileReason reason, bool requireEmptyDirectory = false)
    {
        if (requireEmptyDirectory)
        {
            try
            {
                var extended = NativeFiles.Extended(normalizedPath);
                if (!Directory.Exists(extended))
                {
                    reason = RecycleFileReason.Missing;
                    return RecycleFileOutcome.Skipped;
                }

                if (Directory.EnumerateFileSystemEntries(extended).Any())
                {
                    reason = RecycleFileReason.Modified;
                    return RecycleFileOutcome.Skipped;
                }
            }
            catch (UnauthorizedAccessException)
            {
                reason = RecycleFileReason.AccessDenied;
                return RecycleFileOutcome.Skipped;
            }
            catch (IOException)
            {
                reason = RecycleFileReason.Unreadable;
                return RecycleFileOutcome.Failed;
            }
        }

        if (expectedFacts is not null)
        {
            try
            {
                var actual = new FileReader().Identify(normalizedPath);
                if (actual.Identity != expectedFacts.Identity)
                {
                    reason = RecycleFileReason.IdentityMismatch;
                    return RecycleFileOutcome.Skipped;
                }

                if (actual.Bytes != expectedFacts.Bytes || actual.ModifiedUtc != expectedFacts.ModifiedUtc)
                {
                    reason = RecycleFileReason.Modified;
                    return RecycleFileOutcome.Skipped;
                }
            }
            catch (OpenPCManager.Core.Scan.LinkedPathException)
            {
                reason = RecycleFileReason.ReparsePoint;
                return RecycleFileOutcome.Skipped;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                reason = RecycleFileReason.Missing;
                return RecycleFileOutcome.Skipped;
            }
            catch (UnauthorizedAccessException)
            {
                reason = RecycleFileReason.AccessDenied;
                return RecycleFileOutcome.Skipped;
            }
            catch (IOException)
            {
                reason = RecycleFileReason.Unreadable;
                return RecycleFileOutcome.Failed;
            }
        }

        object? opObj = null;
        IShellItem? item = null;
        IFileOperation? fileOp = null;
        uint adviseCookie = 0;
        var advised = false;
        try
        {
            var opType = Type.GetTypeFromCLSID(ClsidFileOperation);
            if (opType is null)
            {
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            }

            opObj = Activator.CreateInstance(opType);
            fileOp = opObj as IFileOperation;
            if (fileOp is null)
            {
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            }

            var flags = FofxRecycleOnDelete | FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent | FofNoRecursion | FofxEarlyFailure;
            var hr = fileOp.SetOperationFlags(flags);
            if (hr < 0)
            {
                return MapFailure(hr, abortedNonRecyclable: false, out reason);
            }

            var iid = IidShellItem;
            hr = SHCreateItemFromParsingName(normalizedPath, IntPtr.Zero, ref iid, out item);
            if (hr < 0 || item is null)
            {
                return MapFailure(hr, abortedNonRecyclable: false, out reason);
            }

            var sink = new StrictRecycleProgressSink();
            hr = fileOp.Advise(sink, out adviseCookie);
            if (hr < 0)
            {
                return MapFailure(hr, abortedNonRecyclable: true, out reason);
            }

            advised = true;
            hr = fileOp.DeleteItem(item, null);
            if (hr < 0)
            {
                return MapFailure(hr, sink.AbortedNonRecyclable, out reason);
            }

            hr = fileOp.PerformOperations();
            _ = fileOp.GetAnyOperationsAborted(out var anyAborted);
            if (sink.AbortedNonRecyclable)
            {
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            }

            if (sink.RecycledOk && !anyAborted)
            {
                reason = RecycleFileReason.None;
                return RecycleFileOutcome.Recycled;
            }

            var effectiveHr = sink.DeleteHResult != 0 ? sink.DeleteHResult : (anyAborted ? EAbort : hr);
            return MapFailure(effectiveHr, sink.AbortedNonRecyclable, out reason);
        }
        catch (COMException ex)
        {
            return MapFailure(ex.HResult, abortedNonRecyclable: false, out reason);
        }
        catch (UnauthorizedAccessException)
        {
            reason = RecycleFileReason.AccessDenied;
            return RecycleFileOutcome.Skipped;
        }
        catch (Exception e) when (e is IOException or NotSupportedException)
        {
            reason = RecycleFileReason.Unreadable;
            return RecycleFileOutcome.Failed;
        }
        finally
        {
            if (advised && fileOp is not null)
            {
                try { _ = fileOp.Unadvise(adviseCookie); }
                catch (COMException) { }
            }

            if (item is not null && Marshal.IsComObject(item))
            {
                Marshal.FinalReleaseComObject(item);
            }

            if (opObj is not null && Marshal.IsComObject(opObj))
            {
                Marshal.FinalReleaseComObject(opObj);
            }
        }
    }

    internal static bool IsRecycledSuccess(bool preDeleteCalled, bool abortedNonRecyclable, int hrDelete, bool hasNewlyCreatedItem) =>
        preDeleteCalled && !abortedNonRecyclable && hasNewlyCreatedItem && hrDelete is 0 or CopyEngineSDontProcessChildren;

    private static RecycleFileOutcome MapFailure(int hr, bool abortedNonRecyclable, out RecycleFileReason reason)
    {
        if (abortedNonRecyclable
            || hr is CopyEngineERecycleUnknown
                or CopyEngineERecycleForceNuke
                or CopyEngineERecycleSizeTooBig
                or CopyEngineERecyclePathTooLong
                or CopyEngineERecycleBinNotFound
                or CopyEngineERecycleReserved3A)
        {
            reason = RecycleFileReason.RecycleBinUnsupported;
            return RecycleFileOutcome.Skipped;
        }

        switch (hr)
        {
            case HrSharingViolation or HrLockViolation:
                reason = RecycleFileReason.InUse;
                return RecycleFileOutcome.Skipped;
            case HrAccessDenied:
                reason = RecycleFileReason.AccessDenied;
                return RecycleFileOutcome.Skipped;
            case HrFileNotFound or HrPathNotFound:
                reason = RecycleFileReason.Missing;
                return RecycleFileOutcome.Skipped;
            case EAbort:
                reason = RecycleFileReason.RecycleBinUnsupported;
                return RecycleFileOutcome.Skipped;
            default:
                reason = RecycleFileReason.Unreadable;
                return RecycleFileOutcome.Failed;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    private sealed class StrictRecycleProgressSink : IFileOperationProgressSink
    {
        public bool AbortedNonRecyclable { get; private set; }
        public bool PreDeleteCalled { get; private set; }
        public bool RecycledOk { get; private set; }
        public int DeleteHResult { get; private set; }

        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName) => 0;
        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName, int hrRename, IShellItem? psiNewlyCreated) => 0;
        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated) => 0;
        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated) => 0;

        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            PreDeleteCalled = true;
            // Refuse any deletion where Windows cannot guarantee moving to the Recycle Bin.
            if ((dwFlags & TsfDeleteRecycleIfPossible) == 0)
            {
                AbortedNonRecyclable = true;
                return EAbort;
            }

            return 0;
        }

        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            DeleteHResult = hrDelete;
            RecycledOk = IsRecycledSuccess(PreDeleteCalled, AbortedNonRecyclable, hrDelete, psiNewlyCreated is not null);
            return 0;
        }

        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName) => 0;
        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) => 0;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrRename, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrMove, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        [PreserveSig] int SetProgressDialog([MarshalAs(UnmanagedType.IUnknown)] object popd);
        [PreserveSig] int SetProperties([MarshalAs(UnmanagedType.IUnknown)] object pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int RenameItems([MarshalAs(UnmanagedType.IUnknown)] object pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int MoveItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int CopyItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }
}
