using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.Windows;

/// <summary>
/// Handle-verified deletion, quarantine and restoration. Each file is opened without following
/// links or recalling cloud placeholders, excludes concurrent writers and renamers, checks for
/// extra NTFS data streams before quarantine, and deletes or rolls back through that same handle.
/// </summary>
public sealed class FileCleaner : IFileCleaner, IFileRestorer
{
    private const int CopyBufferBytes = 64 * 1024;
    private const long SpaceMarginBytes = 64 * 1024;
    private const int MaxStreamBufferBytes = 64 * 1024;

    /// <summary>Creates a <see cref="CleanScope"/> that canonicalizes Win32 final paths (including 8.3 aliases).</summary>
    public static CleanScope CreateScope(string constructedRoot) =>
        CleanScope.OnlyUnder(constructedRoot, NativeFiles.CanonicalPath);

    /// <summary>
    /// Validates a <c>--scan-root</c> test directory: it must live strictly inside the trusted temp
    /// folder and carry a non-link <c>.openpcmanager-test-root</c> ownership marker.
    /// </summary>
    public static bool TryCreateTestScope(string rawRoot, out CleanScope? scope)
    {
        scope = null;
        try
        {
            var cleaner = new FileCleaner();
            scope = CleanScope.ForValidatedTestRoot(
                rawRoot,
                NativeFiles.CanonicalPath,
                (markerPath, validated) => cleaner.ReadVerifiedFile(markerPath, validated, 64));
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            scope = null;
            return false;
        }
    }

    /// <summary>Creates the alpha 1 real-user <see cref="CleanScope"/> restricted to low-risk rules only.</summary>
    public static CleanScope CreateRealUserScope(
        IReadOnlyList<ScanRule> allowedRules, string journalDir, string quarantineDir,
        Func<string, string?>? knownFolder = null, string? startupBackupsDir = null, string? puaBackupDir = null,
        string? leftoverBackupsDir = null, string? hardeningBackupsDir = null, string? contextMenuBackupsDir = null) =>
        CleanScope.ForRealUser(knownFolder ?? FileReader.KnownFolder, allowedRules, journalDir, quarantineDir, NativeFiles.CanonicalPath,
            startupBackupsDir, puaBackupDir, leftoverBackupsDir, hardeningBackupsDir, contextMenuBackupsDir);

    /// <summary>Returns true if <paramref name="path"/> or any existing ancestor down to the drive root is a reparse point.</summary>
    public static bool HasReparsePointOnPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return true;
        }

        var current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                // Preserve trailing backslash for drive roots ("C:\") because "\\?\C:" is invalid.
                var probe = current.Length == 2 && current[1] == ':' ? current + "\\" : current;
                var attrs = File.GetAttributes(NativeFiles.Extended(probe));
                if (attrs.HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }

            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = Path.GetDirectoryName(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        return false;
    }

    /// <summary>Applies a protected ACL allowing only the current user, SYSTEM and Administrators.</summary>
    public static void RestrictDirectoryToCurrentUser(string path)
    {
        var currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Could not determine the current user identity.");
        var sddl = $"D:P(A;OICI;FA;;;{currentUser.Value})(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";
        RestrictDirectoryWithSddl(path, sddl, requireAdminOwner: false);
    }

    /// <summary>
    /// Applies a protected ACL writable only by SYSTEM/Administrators and readable by standard users.
    /// Refuses pre-existing directories not already owned by SYSTEM/Administrators.
    /// </summary>
    public static void RestrictDirectoryToAdminsReadByUsers(string path) =>
        RestrictDirectoryWithSddl(path, "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FR;;;BU)", requireAdminOwner: true);

    /// <summary>Returns true if <paramref name="path"/> exists, is not a link, is admin-owned, and is not user-writable.</summary>
    public static bool IsPathAdminProtected(string path, bool requireProtectedDacl = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(full) || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var extended = NativeFiles.Extended(full);
        using var handle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.ReadControl | NativeFiles.FileReadAttributes,
            FileShare.Read | FileShare.Write,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return false;
        }

        if (!NativeFiles.GetFileInformationByHandle(handle, out var info)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || !NativeFiles.IsAt(handle, extended))
        {
            return false;
        }

        return AdminSecurityPolicy.IsAdminOnlyWritableSddl(NativeFiles.ReadOwnerAndDaclSddl(handle), requireProtectedDacl);
    }

    private static void RestrictDirectoryWithSddl(string path, string sddl, bool requireAdminOwner)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(full) || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("A drive root cannot be used as a protected directory.");
        }

        if (!NativeFiles.TryParseDacl(sddl, out var sd, out var pDacl, out _))
        {
            throw new IOException("Could not construct protected ACL for protected directory.");
        }

        var existedBefore = Directory.Exists(NativeFiles.Extended(full));
        var pinned = new List<SafeFileHandle>();
        try
        {
            // Keep every directory segment from below the drive root through the protected directory
            // pinned without FILE_SHARE_DELETE so no ancestor or target can be swapped while securing it.
            if (!EnsureParentChain(full, pinned, out var parentStatus))
            {
                throw new IOException(parentStatus == RestoreStatus.TargetIsLink
                    ? "Protected directory cannot be or sit beneath a link."
                    : "Could not create or open protected directory.");
            }

            var extended = NativeFiles.Extended(full);
            using var dirHandle = NativeFiles.CreateFileW(
                extended,
                NativeFiles.ReadControl | NativeFiles.WriteDac | NativeFiles.FileReadAttributes,
                FileShare.Read | FileShare.Write,
                IntPtr.Zero,
                NativeFiles.OpenExisting,
                NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                IntPtr.Zero);
            if (dirHandle.IsInvalid)
            {
                throw new IOException($"Could not open protected directory to apply ACL (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            if (!IsDirectoryWithoutLink(dirHandle, extended))
            {
                throw new IOException("Protected directory cannot be or sit beneath a link.");
            }

            if (requireAdminOwner && existedBefore)
            {
                var beforeSddl = NativeFiles.ReadOwnerAndDaclSddl(dirHandle);
                if (string.IsNullOrEmpty(beforeSddl)
                    || !AdminSecurityPolicy.IsAdminSid(new System.Security.AccessControl.RawSecurityDescriptor(beforeSddl).Owner))
                {
                    throw new IOException("Existing directory is not owned by SYSTEM or Administrators.");
                }
            }

            var setErr = NativeFiles.SetSecurityInfo(
                dirHandle,
                NativeFiles.SeFileObject,
                NativeFiles.DaclSecurityInformation | NativeFiles.ProtectedDaclSecurityInformation,
                IntPtr.Zero, IntPtr.Zero, pDacl, IntPtr.Zero);
            if (setErr != 0)
            {
                throw new IOException($"Could not apply protected ACL to protected directory (Win32 error {setErr}).");
            }

            if (requireAdminOwner)
            {
                var actualOwnerDacl = NativeFiles.ReadOwnerAndDaclSddl(dirHandle);
                if (!AdminSecurityPolicy.IsAdminOnlyWritableSddl(actualOwnerDacl))
                {
                    throw new IOException("Could not verify admin-only protected ACL on directory.");
                }
            }
            else
            {
                var actualSddl = NativeFiles.ReadDaclSddl(dirHandle);
                if (actualSddl is null || !actualSddl.StartsWith("D:P", StringComparison.Ordinal))
                {
                    throw new IOException("Could not verify protected ACL on protected directory.");
                }
            }
        }
        finally
        {
            foreach (var handle in pinned)
            {
                handle.Dispose();
            }

            NativeFiles.LocalFree(sd);
        }
    }

    public QuarantineStore CreateQuarantineStore(string folder, TimeProvider clock, CleanScope? scope = null) =>
        new(folder, clock, this, RestrictDirectoryToCurrentUser, scope);

    public OperationJournal CreateOperationJournal(string folder, CleanScope? scope = null) =>
        new(folder, this, RestrictDirectoryToCurrentUser, scope);

    public StartupBackupStore CreateStartupBackupStore(string folder, CleanScope? scope = null) =>
        new(folder, this, RestrictDirectoryToCurrentUser, scope);

    public StartupBackupStore CreateAdminStartupBackupStore(string folder) =>
        new(folder, this, RestrictDirectoryToAdminsReadByUsers);

    public DefenderPuaBackupStore CreatePuaBackupStore(string folder, CleanScope? scope = null) =>
        new(folder, this, RestrictDirectoryToCurrentUser, scope);

    public DefenderPuaBackupStore CreateAdminPuaBackupStore(string folder) =>
        new(folder, this, RestrictDirectoryToAdminsReadByUsers);

    public LeftoverBackupStore CreateLeftoverBackupStore(string folder, TimeProvider clock, CleanScope? scope = null) =>
        new(folder, clock, this, RestrictDirectoryToCurrentUser, scope);

    public LeftoverBackupStore CreateAdminLeftoverBackupStore(string folder, TimeProvider clock) =>
        new(folder, clock, this, RestrictDirectoryToAdminsReadByUsers);

    public HardeningBackupStore CreateHardeningBackupStore(string folder, CleanScope? scope = null) =>
        new(folder, this, RestrictDirectoryToCurrentUser, scope);

    public HardeningBackupStore CreateAdminHardeningBackupStore(string folder) =>
        new(folder, this, RestrictDirectoryToAdminsReadByUsers);

    public ContextMenuBackupStore CreateContextMenuBackupStore(string folder, CleanScope? scope = null) =>
        new(folder, this, RestrictDirectoryToCurrentUser, scope);

    public ContextMenuBackupStore CreateAdminContextMenuBackupStore(string folder) =>
        new(folder, this, RestrictDirectoryToAdminsReadByUsers);

    public CleanFileOutcome DeleteVerified(string path, FileFacts expected, DateTime? maxModifiedUtc)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return new(CleanOutcome.Skipped, CleanReason.OutsideRule);
        }

        var extended = NativeFiles.Extended(path);
        // Exclude concurrent writers and renamers for the lifetime of verification and deletion.
        using var handle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes,
            FileShare.Read,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return new(CleanOutcome.Skipped, MapOpenError(Marshal.GetLastWin32Error()));
        }

        if (!TryVerify(handle, extended, expected, maxModifiedUtc, out var failReason, out var actualBytes, out var actualLinks))
        {
            return new(CleanOutcome.Skipped, failReason, actualLinks, actualBytes);
        }

        var (outcome, reason) = DeleteByHandle(handle);
        return new(outcome, reason, actualLinks, actualBytes);
    }

    public QuarantineFileOutcome QuarantineVerified(
        string path, FileFacts expected, DateTime? maxModifiedUtc,
        string destinationPayloadPath, Action<string, string> onPayloadReady)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return new(CleanOutcome.Skipped, CleanReason.OutsideRule);
        }

        var extended = NativeFiles.Extended(path);
        // Exclude concurrent writers and renamers until payload copy, metadata commit and delete finish.
        using var handle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes | NativeFiles.FileReadData | NativeFiles.ReadControl,
            FileShare.Read,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return new(CleanOutcome.Skipped, MapOpenError(Marshal.GetLastWin32Error()));
        }

        if (!TryVerify(handle, extended, expected, maxModifiedUtc, out var failReason, out var actualBytes, out var actualLinks))
        {
            return new(CleanOutcome.Skipped, failReason, null, actualLinks, actualBytes);
        }

        if (HasExtraDataStreams(handle, out var streamCheckFailed))
        {
            return new(CleanOutcome.Skipped, CleanReason.HasExtraStreams, null, actualLinks, actualBytes);
        }

        if (streamCheckFailed)
        {
            return new(CleanOutcome.Failed, CleanReason.QuarantineFailed, null, actualLinks, actualBytes);
        }

        var daclSddl = NativeFiles.ReadDaclSddl(handle);
        if (string.IsNullOrWhiteSpace(daclSddl))
        {
            return new(CleanOutcome.Failed, CleanReason.QuarantineFailed, null, actualLinks, actualBytes);
        }

        var destinationDir = Path.GetDirectoryName(destinationPayloadPath);
        if (string.IsNullOrEmpty(destinationDir))
        {
            return new(CleanOutcome.Failed, CleanReason.QuarantineFailed, null, actualLinks, actualBytes);
        }

        var free = AvailableFreeBytes(destinationDir);
        if (free is not null && free.Value < actualBytes + SpaceMarginBytes)
        {
            return new(CleanOutcome.Failed, CleanReason.InsufficientSpace, null, actualLinks, actualBytes);
        }

        // Write directly to the final payload path while holding FileShare.Read + DeleteAccess so
        // no concurrent process can modify, replace or delete the payload before the original is removed.
        var extendedPayload = NativeFiles.Extended(destinationPayloadPath);
        using var payloadHandle = NativeFiles.CreateFileW(
            extendedPayload,
            NativeFiles.GenericWrite | NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes,
            FileShare.Read,
            IntPtr.Zero,
            NativeFiles.CreateNew,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (payloadHandle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            return new(CleanOutcome.Failed,
                NativeFiles.IsDiskFullError(err) ? CleanReason.InsufficientSpace : CleanReason.QuarantineFailed,
                null, actualLinks, actualBytes);
        }

        if (!NativeFiles.IsAt(payloadHandle, extendedPayload))
        {
            DeleteByHandle(payloadHandle);
            return new(CleanOutcome.Failed, CleanReason.QuarantineFailed, null, actualLinks, actualBytes);
        }

        string sha256;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buffer = new byte[CopyBufferBytes];
            long copied = 0;
            while (true)
            {
                if (!NativeFiles.ReadFile(handle, buffer, (uint)buffer.Length, out var bytesRead, IntPtr.Zero))
                {
                    var readErr = Marshal.GetLastWin32Error();
                    DeleteByHandle(payloadHandle);
                    return new(CleanOutcome.Failed,
                        NativeFiles.IsDiskFullError(readErr) ? CleanReason.InsufficientSpace : CleanReason.QuarantineFailed,
                        null, actualLinks, actualBytes);
                }

                if (bytesRead == 0)
                {
                    break;
                }

                var offset = 0;
                var total = (int)bytesRead;
                while (offset < total)
                {
                    var chunk = offset == 0 && total == buffer.Length ? buffer : buffer.AsSpan(offset, total - offset).ToArray();
                    if (!NativeFiles.WriteFile(payloadHandle, chunk, (uint)chunk.Length, out var written, IntPtr.Zero) || written == 0)
                    {
                        var writeErr = Marshal.GetLastWin32Error();
                        DeleteByHandle(payloadHandle);
                        return new(CleanOutcome.Failed,
                            NativeFiles.IsDiskFullError(writeErr) ? CleanReason.InsufficientSpace : CleanReason.QuarantineFailed,
                            null, actualLinks, actualBytes);
                    }

                    offset += (int)written;
                }

                hash.AppendData(buffer, 0, total);
                copied += bytesRead;
            }

            if (copied != actualBytes)
            {
                DeleteByHandle(payloadHandle);
                return new(CleanOutcome.Skipped, CleanReason.Changed, null, actualLinks, actualBytes);
            }

            sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        var writeTime = NativeFiles.ToFileTime(expected.ModifiedUtc);
        if (!NativeFiles.FlushFileBuffers(payloadHandle)
            || !NativeFiles.SetFileTime(payloadHandle, IntPtr.Zero, IntPtr.Zero, ref writeTime))
        {
            DeleteByHandle(payloadHandle);
            return new(CleanOutcome.Failed, CleanReason.QuarantineFailed, null, actualLinks, actualBytes);
        }

        try
        {
            // Commit metadata BEFORE removing the original file so a crash or failure never loses data.
            onPayloadReady(sha256, daclSddl);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DeleteByHandle(payloadHandle);
            var reason = NativeFiles.IsDiskFullError(e.HResult) ? CleanReason.InsufficientSpace : CleanReason.QuarantineFailed;
            return new(CleanOutcome.Failed, reason, null, actualLinks, actualBytes);
        }

        // Confirm the pinned payload still lives at the expected path and the source handle is unchanged.
        if (!NativeFiles.IsAt(payloadHandle, extendedPayload))
        {
            DeleteByHandle(payloadHandle);
            return new(CleanOutcome.Failed, CleanReason.QuarantineFailed, null, actualLinks, actualBytes);
        }

        if (!TryVerify(handle, extended, expected, maxModifiedUtc, out var recheckReason, out _, out _))
        {
            DeleteByHandle(payloadHandle);
            return new(CleanOutcome.Skipped, recheckReason, null, actualLinks, actualBytes);
        }

        var (outcome, deleteReason) = DeleteByHandle(handle);
        if (outcome != CleanOutcome.Deleted)
        {
            DeleteByHandle(payloadHandle);
            return new(outcome, deleteReason, null, actualLinks, actualBytes);
        }

        return new(CleanOutcome.Quarantined, CleanReason.None, sha256, actualLinks, actualBytes);
    }

    public RestoreResult RestoreVerified(
        string sourcePayloadPath, string destinationPath, string expectedSha256,
        DateTime originalModifiedUtc, string originalDaclSddl, CleanScope? scope,
        CancellationToken cancel = default)
    {
        if (!Path.IsPathFullyQualified(sourcePayloadPath) || !Path.IsPathFullyQualified(destinationPath))
        {
            return new(RestoreStatus.Failed);
        }

        if (scope is not null && (!scope.Contains(sourcePayloadPath) || !scope.Contains(destinationPath)))
        {
            return new(RestoreStatus.ScopeBlocked);
        }

        var parentPath = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrEmpty(parentPath))
        {
            return new(RestoreStatus.Failed);
        }

        if (string.IsNullOrWhiteSpace(originalDaclSddl)
            || !NativeFiles.TryParseDacl(originalDaclSddl, out var sd, out var pDacl, out var isProtected))
        {
            return new(RestoreStatus.Failed);
        }

        var extendedSource = NativeFiles.Extended(sourcePayloadPath);
        using var sourceHandle = NativeFiles.CreateFileW(
            extendedSource,
            NativeFiles.FileReadData | NativeFiles.FileReadAttributes,
            FileShare.Read,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (sourceHandle.IsInvalid)
        {
            NativeFiles.LocalFree(sd);
            return new(RestoreStatus.Failed);
        }

        if (!NativeFiles.GetFileInformationByHandle(sourceHandle, out var sourceInfo)
            || ((FileAttributes)sourceInfo.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || ((FileAttributes)sourceInfo.Attributes).HasFlag(FileAttributes.Directory)
            || ((FileAttributes)sourceInfo.Attributes & NativeFiles.CloudOnly) != 0
            || !NativeFiles.IsAt(sourceHandle, extendedSource))
        {
            NativeFiles.LocalFree(sd);
            return new(RestoreStatus.TargetIsLink);
        }

        if (scope is not null)
        {
            var srcFinal = NativeFiles.FinalPath(sourceHandle);
            if (srcFinal is null || !scope.Contains(srcFinal))
            {
                NativeFiles.LocalFree(sd);
                return new(RestoreStatus.ScopeBlocked);
            }
        }

        var extendedTarget = NativeFiles.Extended(destinationPath);
        var pinned = new List<SafeFileHandle>();
        try
        {
            // Keep every ancestor directory handle pinned without FILE_SHARE_DELETE from the first
            // segment below the drive root through parentPath so no ancestor can be swapped during restore.
            if (!EnsureParentChain(parentPath, pinned, out var parentStatus))
            {
                return new(parentStatus);
            }

            var securityAttributes = new NativeFiles.SecurityAttributes
            {
                Length = (uint)Marshal.SizeOf<NativeFiles.SecurityAttributes>(),
                SecurityDescriptor = sd,
            };
            using var targetHandle = NativeFiles.CreateFileW(
                extendedTarget,
                NativeFiles.GenericWrite | NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes | NativeFiles.WriteDac | NativeFiles.ReadControl,
                FileShare.None,
                ref securityAttributes,
                NativeFiles.CreateNew,
                NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
                IntPtr.Zero);
            if (targetHandle.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                if (err is 80 or 183 || (err == 5 && Directory.Exists(extendedTarget)))
                {
                    return new(RestoreStatus.TargetExists);
                }

                return new(RestoreStatus.Failed);
            }

            if (!NativeFiles.GetFileInformationByHandle(targetHandle, out var createdInfo)
                || ((FileAttributes)createdInfo.Attributes).HasFlag(FileAttributes.ReparsePoint)
                || ((FileAttributes)createdInfo.Attributes).HasFlag(FileAttributes.Directory)
                || !NativeFiles.IsAt(targetHandle, extendedTarget))
            {
                DeleteByHandle(targetHandle);
                return new(RestoreStatus.TargetIsLink);
            }

            // Explicitly enforce the original DACL (including protection flag) BEFORE writing any bytes.
            var secFlags = NativeFiles.DaclSecurityInformation
                | (isProtected ? NativeFiles.ProtectedDaclSecurityInformation : NativeFiles.UnprotectedDaclSecurityInformation);
            if (NativeFiles.SetSecurityInfo(targetHandle, NativeFiles.SeFileObject, secFlags, IntPtr.Zero, IntPtr.Zero, pDacl, IntPtr.Zero) != 0)
            {
                DeleteByHandle(targetHandle);
                return new(RestoreStatus.Failed);
            }

            if (scope is not null)
            {
                var finalPath = NativeFiles.FinalPath(targetHandle);
                if (finalPath is null || !scope.Contains(finalPath))
                {
                    DeleteByHandle(targetHandle);
                    return new(RestoreStatus.ScopeBlocked);
                }
            }

            string actualHash;
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[CopyBufferBytes];
                while (true)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        DeleteByHandle(targetHandle);
                        return new(RestoreStatus.Cancelled);
                    }

                    if (!NativeFiles.ReadFile(sourceHandle, buffer, (uint)buffer.Length, out var bytesRead, IntPtr.Zero))
                    {
                        DeleteByHandle(targetHandle);
                        return new(RestoreStatus.Failed);
                    }

                    if (bytesRead == 0)
                    {
                        break;
                    }

                    var read = (int)bytesRead;
                    var offset = 0;
                    while (offset < read)
                    {
                        var chunk = offset == 0 && read == buffer.Length ? buffer : buffer.AsSpan(offset, read - offset).ToArray();
                        if (!NativeFiles.WriteFile(targetHandle, chunk, (uint)chunk.Length, out var written, IntPtr.Zero) || written == 0)
                        {
                            DeleteByHandle(targetHandle);
                            return new(RestoreStatus.Failed);
                        }

                        offset += (int)written;
                    }

                    hash.AppendData(buffer, 0, read);
                }

                actualHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DeleteByHandle(targetHandle);
                return new(RestoreStatus.Failed);
            }

            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                DeleteByHandle(targetHandle);
                return new(RestoreStatus.Corrupted);
            }

            var writeTime = NativeFiles.ToFileTime(originalModifiedUtc);
            if (!NativeFiles.FlushFileBuffers(targetHandle)
                || !NativeFiles.SetFileTime(targetHandle, IntPtr.Zero, IntPtr.Zero, ref writeTime))
            {
                DeleteByHandle(targetHandle);
                return new(RestoreStatus.Failed);
            }

            return new(RestoreStatus.Restored, destinationPath, actualHash);
        }
        finally
        {
            foreach (var handle in pinned)
            {
                handle.Dispose();
            }

            NativeFiles.LocalFree(sd);
        }
    }

    public IDisposable? PinVerifiedDirectory(string directoryPath, CleanScope? scope, out bool notFound, bool forDelete = false)
    {
        notFound = false;
        if (string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathFullyQualified(directoryPath))
        {
            return null;
        }

        var full = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return null;
        }

        var relative = full[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var segments = relative.Length == 0 ? [] : relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        var pinned = new List<SafeFileHandle>();
        var current = root;
        for (var i = 0; i <= segments.Length; i++)
        {
            if (i > 0)
            {
                current = Path.Join(current, segments[i - 1]);
            }

            var extended = NativeFiles.Extended(current);
            var share = i == 0
                ? FileShare.Read | FileShare.Write | FileShare.Delete
                : FileShare.Read | FileShare.Write;
            var desiredAccess = forDelete && i == segments.Length
                ? NativeFiles.DeleteAccess | NativeFiles.FileReadData | NativeFiles.FileReadAttributes | NativeFiles.Synchronize
                : NativeFiles.FileReadData | NativeFiles.FileReadAttributes;
            var handle = NativeFiles.CreateFileW(
                extended,
                desiredAccess,
                share,
                IntPtr.Zero,
                NativeFiles.OpenExisting,
                NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                IntPtr.Zero);
            if (handle.IsInvalid && i < segments.Length && Marshal.GetLastWin32Error() == 5)
            {
                handle.Dispose();
                // Ancestors outside the target may grant traverse without list permission.
                handle = NativeFiles.CreateFileW(
                    extended,
                    NativeFiles.FileReadAttributes,
                    share,
                    IntPtr.Zero,
                    NativeFiles.OpenExisting,
                    NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                    IntPtr.Zero);
            }
            if (handle.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                handle.Dispose();
                DisposeAll(pinned);
                if (err is 2 or 3 && (scope is null || scope.Contains(full)))
                {
                    notFound = true;
                }

                return null;
            }

            if (!IsDirectoryWithoutLink(handle, extended))
            {
                handle.Dispose();
                DisposeAll(pinned);
                return null;
            }

            if (i == 0)
            {
                handle.Dispose();
            }
            else
            {
                pinned.Add(handle);
            }
        }

        var finalPath = NativeFiles.FinalPath(pinned[^1]);
        if (finalPath is null || (scope is not null && !scope.Contains(finalPath)))
        {
            DisposeAll(pinned);
            return null;
        }

        return new PinnedHandles(pinned);
    }

    public bool DeleteVerifiedEntryDirectory(string entryDirectoryPath, CleanScope? scope, IDisposable? pinnedEntry = null)
    {
        if (string.IsNullOrWhiteSpace(entryDirectoryPath) || !Path.IsPathFullyQualified(entryDirectoryPath))
        {
            return false;
        }

        var full = Path.GetFullPath(entryDirectoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (pinnedEntry is PinnedHandles existingPin)
        {
            // Reuse the caller's already-pinned DeleteAccess leaf handle: zero close/reopen window.
            return DeleteVerifiedDirectoryHandle(full, existingPin.LeafHandle, scope);
        }

        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent))
        {
            return false;
        }

        using var parentPin = PinVerifiedDirectory(parent, scope, out _);
        return parentPin is not null && DeleteVerifiedDirectoryCore(full, scope);
    }

    private static bool DeleteVerifiedDirectoryCore(string dirPath, CleanScope? scope)
    {
        var extended = NativeFiles.Extended(dirPath);
        using var dirHandle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.DeleteAccess | NativeFiles.FileReadData | NativeFiles.FileReadAttributes | NativeFiles.Synchronize,
            FileShare.Read | FileShare.Write,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
            IntPtr.Zero);
        if (dirHandle.IsInvalid)
        {
            return Marshal.GetLastWin32Error() is 2 or 3;
        }

        return DeleteVerifiedDirectoryHandle(dirPath, dirHandle, scope);
    }

    private static bool DeleteVerifiedDirectoryHandle(string dirPath, SafeFileHandle dirHandle, CleanScope? scope, int depth = 0)
    {
        const int MaxDirectoryDepth = 64;
        if (depth > MaxDirectoryDepth)
        {
            return false;
        }

        var extended = NativeFiles.Extended(dirPath);
        if (!IsDirectoryWithoutLink(dirHandle, extended))
        {
            return false;
        }

        var dirFinalPath = NativeFiles.FinalPath(dirHandle);
        if (dirFinalPath is null)
        {
            return false;
        }

        dirFinalPath = dirFinalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (scope is not null && !scope.Contains(dirFinalPath))
        {
            return false;
        }

        // Enumerate and open every child strictly relative to dirHandle (zero path-based reopen).
        var children = NativeFiles.EnumerateDirectoryChildren(dirHandle);
        if (children is null)
        {
            return false;
        }

        var extras = new List<(string Name, FileAttributes Attributes)>();
        (string Name, FileAttributes Attributes)? payloadEntry = null;
        (string Name, FileAttributes Attributes)? metaEntry = null;
        foreach (var child in children)
        {
            if (child.Name.Equals("payload", StringComparison.OrdinalIgnoreCase))
            {
                payloadEntry = child;
            }
            else if (child.Name.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
            {
                metaEntry = child;
            }
            else
            {
                extras.Add(child);
            }
        }

        foreach (var child in extras)
        {
            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            var isDirectory = child.Attributes.HasFlag(FileAttributes.Directory);
            if (!TryOpenVerifiedRelativeChild(dirHandle, dirFinalPath, child.Name, isDirectory, scope, out var childHandle, out var childFinal))
            {
                return false;
            }

            if (childHandle is null)
            {
                continue;
            }

            using (childHandle)
            {
                if (isDirectory)
                {
                    if (!DeleteVerifiedDirectoryHandle(childFinal!, childHandle, scope, depth + 1))
                    {
                        return false;
                    }
                }
                else if (DeleteByHandle(childHandle).Outcome != CleanOutcome.Deleted)
                {
                    return false;
                }
            }
        }

        SafeFileHandle? payloadHandle = null;
        SafeFileHandle? metaHandle = null;
        try
        {
            if (payloadEntry is { } pEntry)
            {
                if (pEntry.Attributes.HasFlag(FileAttributes.ReparsePoint) || pEntry.Attributes.HasFlag(FileAttributes.Directory))
                {
                    return false;
                }

                if (!TryOpenVerifiedRelativeChild(dirHandle, dirFinalPath, pEntry.Name, expectDirectory: false, scope, out payloadHandle, out _))
                {
                    return false;
                }
            }

            if (metaEntry is { } mEntry)
            {
                if (mEntry.Attributes.HasFlag(FileAttributes.ReparsePoint) || mEntry.Attributes.HasFlag(FileAttributes.Directory))
                {
                    return false;
                }

                if (!TryOpenVerifiedRelativeChild(dirHandle, dirFinalPath, mEntry.Name, expectDirectory: false, scope, out metaHandle, out _))
                {
                    return false;
                }
            }

            if (payloadHandle is not null)
            {
                if (DeleteByHandle(payloadHandle).Outcome != CleanOutcome.Deleted)
                {
                    return false;
                }

                payloadHandle.Dispose();
                payloadHandle = null;
            }

            if (metaHandle is not null)
            {
                if (DeleteByHandle(metaHandle).Outcome != CleanOutcome.Deleted)
                {
                    return false;
                }

                metaHandle.Dispose();
                metaHandle = null;
            }
        }
        finally
        {
            payloadHandle?.Dispose();
            metaHandle?.Dispose();
        }

        return DeleteByHandle(dirHandle).Outcome == CleanOutcome.Deleted;
    }

    private static bool TryOpenVerifiedRelativeChild(
        SafeFileHandle dirHandle, string dirFinalPath, string childName, bool expectDirectory,
        CleanScope? scope, out SafeFileHandle? handle, out string? childFinalPath)
    {
        handle = null;
        childFinalPath = null;
        var access = expectDirectory
            ? NativeFiles.DeleteAccess | NativeFiles.FileReadData | NativeFiles.FileReadAttributes | NativeFiles.Synchronize
            : NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes;
        var share = expectDirectory ? FileShare.Read | FileShare.Write : FileShare.Read;
        var options = expectDirectory
            ? NativeFiles.FileDirectoryFile | NativeFiles.FileOpenReparsePointNt | NativeFiles.FileOpenForBackupIntent | NativeFiles.FileSynchronousIoNonAlert
            : NativeFiles.FileNonDirectoryFile | NativeFiles.FileOpenReparsePointNt | NativeFiles.FileOpenNoRecallNt;

        var status = NativeFiles.OpenRelative(dirHandle, childName, access, share, options, out var candidate);
        if (status is NativeFiles.StatusObjectNameNotFound or NativeFiles.StatusDeletePending)
        {
            candidate.Dispose();
            return true;
        }

        if (status < 0 || candidate.IsInvalid)
        {
            candidate.Dispose();
            return false;
        }

        if (!NativeFiles.GetFileInformationByHandle(candidate, out var fileInfo))
        {
            candidate.Dispose();
            return false;
        }

        var attrs = (FileAttributes)fileInfo.Attributes;
        if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Directory) != expectDirectory)
        {
            candidate.Dispose();
            return false;
        }

        var final = NativeFiles.FinalPath(candidate)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (final is null)
        {
            candidate.Dispose();
            return false;
        }

        var parentOfChild = Path.GetDirectoryName(final)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(parentOfChild, dirFinalPath, StringComparison.OrdinalIgnoreCase))
        {
            candidate.Dispose();
            return false;
        }

        if (scope is not null && !scope.Contains(final))
        {
            candidate.Dispose();
            return false;
        }

        handle = candidate;
        childFinalPath = final;
        return true;
    }

    public IDisposable? TryAcquireVerifiedLock(string locksDirectory, string lockFileName, CleanScope? scope, bool createLocksDir)
    {
        if (createLocksDir)
        {
            if (scope is not null && !scope.Contains(locksDirectory))
            {
                throw new IOException("Locks directory is outside the allowed scope.");
            }

            RestrictDirectoryToCurrentUser(locksDirectory);
        }

        var locksPin = PinVerifiedDirectory(locksDirectory, scope, out var missing);
        if (locksPin is null)
        {
            if (missing && !createLocksDir)
            {
                return null;
            }

            throw new IOException("Locks directory is unsafe or outside the allowed scope.");
        }

        var extendedLock = NativeFiles.Extended(Path.Combine(locksDirectory, lockFileName));
        // Never use DeleteOnClose: verify the handle first and delete by handle only in VerifiedLock.Dispose().
        var lockHandle = NativeFiles.CreateFileW(
            extendedLock,
            NativeFiles.FileReadAttributes | NativeFiles.GenericWrite | NativeFiles.DeleteAccess,
            FileShare.None,
            IntPtr.Zero,
            NativeFiles.OpenAlways,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (lockHandle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            lockHandle.Dispose();
            locksPin.Dispose();
            if (err is 32 or 33)
            {
                return null;
            }

            throw new IOException($"Could not acquire lock (Win32 error {err}).");
        }

        if (!NativeFiles.GetFileInformationByHandle(lockHandle, out var info)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.Directory)
            || !NativeFiles.IsAt(lockHandle, extendedLock)
            || (scope is not null && (NativeFiles.FinalPath(lockHandle) is not { } finalPath || !scope.Contains(finalPath))))
        {
            lockHandle.Dispose();
            locksPin.Dispose();
            throw new IOException("Lock file is unsafe or outside the allowed scope.");
        }

        return new VerifiedLock(locksPin, lockHandle);
    }

    public bool IsVerifiedLockHeld(string locksDirectory, string lockFileName, CleanScope? scope)
    {
        using var locksPin = PinVerifiedDirectory(locksDirectory, scope, out var missing);
        if (locksPin is null)
        {
            if (missing)
            {
                return false;
            }

            throw new IOException("Locks directory is unsafe or outside the allowed scope.");
        }

        var extendedLock = NativeFiles.Extended(Path.Combine(locksDirectory, lockFileName));
        using var probe = NativeFiles.CreateFileW(
            extendedLock,
            NativeFiles.FileReadAttributes | NativeFiles.GenericWrite,
            FileShare.None,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (probe.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            if (err is 2 or 3)
            {
                return false;
            }

            if (err is 32 or 33)
            {
                return true;
            }

            throw new IOException($"Could not inspect lock (Win32 error {err}).");
        }

        if (!NativeFiles.GetFileInformationByHandle(probe, out var info)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.Directory)
            || !NativeFiles.IsAt(probe, extendedLock)
            || (scope is not null && (NativeFiles.FinalPath(probe) is not { } finalPath || !scope.Contains(finalPath))))
        {
            throw new IOException("Lock file is unsafe or outside the allowed scope.");
        }

        return false;
    }

    private sealed class VerifiedLock(IDisposable locksPin, SafeFileHandle lockHandle) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                DeleteByHandle(lockHandle);
            }
            finally
            {
                lockHandle.Dispose();
                locksPin.Dispose();
            }
        }
    }

    public void WriteVerifiedNewFile(string path, byte[] content, CleanScope? scope)
    {
        if (!Path.IsPathFullyQualified(path) || (scope is not null && !scope.Contains(path)))
        {
            throw new IOException("Target file is outside the allowed scope.");
        }

        var extended = NativeFiles.Extended(path);
        using var handle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.GenericWrite | NativeFiles.DeleteAccess | NativeFiles.FileReadAttributes,
            FileShare.None,
            IntPtr.Zero,
            NativeFiles.CreateNew,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException($"Could not create verified file (Win32 error {err}).",
                NativeFiles.IsDiskFullError(err) ? unchecked((int)0x80070070) : 0);
        }

        if (!NativeFiles.GetFileInformationByHandle(handle, out var info)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.Directory)
            || info.Links != 1
            || !NativeFiles.IsAt(handle, extended)
            || (scope is not null && (NativeFiles.FinalPath(handle) is not { } finalPath || !scope.Contains(finalPath))))
        {
            DeleteByHandle(handle);
            throw new IOException("Created file failed safety verification.");
        }

        var offset = 0;
        while (offset < content.Length)
        {
            var chunk = offset == 0 ? content : content.AsSpan(offset).ToArray();
            if (!NativeFiles.WriteFile(handle, chunk, (uint)chunk.Length, out var written, IntPtr.Zero) || written == 0)
            {
                var err = Marshal.GetLastWin32Error();
                DeleteByHandle(handle);
                throw new IOException($"Could not write verified file (Win32 error {err}).",
                    NativeFiles.IsDiskFullError(err) ? unchecked((int)0x80070070) : 0);
            }

            offset += (int)written;
        }

        if (!NativeFiles.FlushFileBuffers(handle))
        {
            var err = Marshal.GetLastWin32Error();
            DeleteByHandle(handle);
            throw new IOException($"Could not flush verified file (Win32 error {err}).",
                NativeFiles.IsDiskFullError(err) ? unchecked((int)0x80070070) : 0);
        }
    }

    public Stream? OpenVerifiedReadStream(string path, CleanScope? scope)
    {
        if (!Path.IsPathFullyQualified(path) || (scope is not null && !scope.Contains(path)))
        {
            return null;
        }

        var extended = NativeFiles.Extended(path);
        var handle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.FileReadData | NativeFiles.FileReadAttributes,
            FileShare.Read,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        if (!NativeFiles.GetFileInformationByHandle(handle, out var info)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.Directory)
            || ((FileAttributes)info.Attributes & NativeFiles.CloudOnly) != 0
            || !NativeFiles.IsAt(handle, extended)
            || (scope is not null && (NativeFiles.FinalPath(handle) is not { } finalPath || !scope.Contains(finalPath))))
        {
            handle.Dispose();
            return null;
        }

        return new FileStream(handle, FileAccess.Read);
    }

    public long? MeasureVerifiedDirectoryBytes(string directoryPath, CleanScope? scope)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathFullyQualified(directoryPath))
        {
            return null;
        }

        const int maxDepth = 32;
        long total = 0;
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), 0));
        while (stack.TryPop(out var current))
        {
            if (current.Depth > maxDepth)
            {
                return null;
            }

            var extended = NativeFiles.Extended(current.Path);
            // Share Delete on the root probe only so it coexists with a caller's pinned DeleteAccess handle
            // (which already excludes external renamers/deleters).
            var share = current.Depth == 0
                ? FileShare.Read | FileShare.Write | FileShare.Delete
                : FileShare.Read | FileShare.Write;
            using var dirHandle = NativeFiles.CreateFileW(
                extended,
                NativeFiles.FileReadData | NativeFiles.FileReadAttributes,
                share,
                IntPtr.Zero,
                NativeFiles.OpenExisting,
                NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                IntPtr.Zero);
            if (dirHandle.IsInvalid || !IsDirectoryWithoutLink(dirHandle, extended))
            {
                return null;
            }

            if (scope is not null)
            {
                var dirFinal = NativeFiles.FinalPath(dirHandle);
                if (dirFinal is null || !scope.Contains(dirFinal))
                {
                    return null;
                }
            }

            List<string> children;
            try
            {
                children = Directory.EnumerateFileSystemEntries(extended, "*", new EnumerationOptions { AttributesToSkip = 0 }).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            foreach (var childExtended in children)
            {
                using var probe = NativeFiles.CreateFileW(
                    childExtended,
                    NativeFiles.FileReadAttributes,
                    FileShare.Read | FileShare.Write,
                    IntPtr.Zero,
                    NativeFiles.OpenExisting,
                    NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                    IntPtr.Zero);
                if (probe.IsInvalid || !NativeFiles.GetFileInformationByHandle(probe, out var info))
                {
                    return null;
                }

                var attrs = (FileAttributes)info.Attributes;
                if (attrs.HasFlag(FileAttributes.ReparsePoint) || !NativeFiles.IsAt(probe, childExtended))
                {
                    return null;
                }

                if (scope is not null)
                {
                    var childFinal = NativeFiles.FinalPath(probe);
                    if (childFinal is null || !scope.Contains(childFinal))
                    {
                        return null;
                    }
                }

                if (attrs.HasFlag(FileAttributes.Directory))
                {
                    stack.Push((childExtended, current.Depth + 1));
                }
                else
                {
                    total += NativeFiles.Size(info);
                }
            }
        }

        return total;
    }

    public byte[]? ReadVerifiedFile(string path, CleanScope? scope, int maxBytes = 1024 * 1024)
    {
        if (!Path.IsPathFullyQualified(path) || (scope is not null && !scope.Contains(path)))
        {
            return null;
        }

        var extended = NativeFiles.Extended(path);
        using var handle = NativeFiles.CreateFileW(
            extended,
            NativeFiles.FileReadData | NativeFiles.FileReadAttributes,
            FileShare.Read,
            IntPtr.Zero,
            NativeFiles.OpenExisting,
            NativeFiles.OpenReparsePoint | NativeFiles.OpenNoRecall,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        if (!NativeFiles.GetFileInformationByHandle(handle, out var info)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
            || ((FileAttributes)info.Attributes).HasFlag(FileAttributes.Directory)
            || ((FileAttributes)info.Attributes & NativeFiles.CloudOnly) != 0
            || !NativeFiles.IsAt(handle, extended)
            || (scope is not null && (NativeFiles.FinalPath(handle) is not { } finalPath || !scope.Contains(finalPath))))
        {
            return null;
        }

        var size = NativeFiles.Size(info);
        if (size < 0 || size > maxBytes)
        {
            return null;
        }

        using var memory = new MemoryStream((int)size);
        var buffer = new byte[Math.Min(CopyBufferBytes, Math.Max(1, maxBytes))];
        while (true)
        {
            if (!NativeFiles.ReadFile(handle, buffer, (uint)buffer.Length, out var bytesRead, IntPtr.Zero))
            {
                return null;
            }

            if (bytesRead == 0)
            {
                break;
            }

            if (memory.Length + bytesRead > maxBytes)
            {
                return null;
            }

            memory.Write(buffer, 0, (int)bytesRead);
        }

        return memory.ToArray();
    }

    private static void DisposeAll(List<SafeFileHandle> handles)
    {
        foreach (var handle in handles)
        {
            handle.Dispose();
        }
    }

    private sealed class PinnedHandles(List<SafeFileHandle> handles) : IDisposable
    {
        internal SafeFileHandle LeafHandle => handles[^1];
        public void Dispose() => DisposeAll(handles);
    }

    public long? AvailableFreeBytes(string path)
    {
        try
        {
            var probe = Path.GetPathRoot(path) ?? path;
            return NativeFiles.GetDiskFreeSpaceExW(probe, out var available, out _, out _)
                ? (long)Math.Min(available, long.MaxValue)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool EnsureParentChain(string parentPath, List<SafeFileHandle> pinned, out RestoreStatus status)
    {
        var root = Path.GetPathRoot(parentPath);
        if (string.IsNullOrEmpty(root))
        {
            status = RestoreStatus.Failed;
            return false;
        }

        var relative = parentPath[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var segments = relative.Length == 0 ? [] : relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (var i = 0; i <= segments.Length; i++)
        {
            if (i > 0)
            {
                current = Path.Join(current, segments[i - 1]);
            }

            var extended = NativeFiles.Extended(current);
            if (i > 0 && !NativeFiles.CreateDirectoryW(extended, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                if (err != 183 && !Directory.Exists(extended)) // ERROR_ALREADY_EXISTS
                {
                    status = RestoreStatus.Failed;
                    return false;
                }
            }

            var share = i == 0
                ? FileShare.Read | FileShare.Write | FileShare.Delete
                : FileShare.Read | FileShare.Write;
            var handle = NativeFiles.CreateFileW(
                extended,
                NativeFiles.FileReadData | NativeFiles.FileReadAttributes,
                share,
                IntPtr.Zero,
                NativeFiles.OpenExisting,
                NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                IntPtr.Zero);
            if (handle.IsInvalid && i < segments.Length && Marshal.GetLastWin32Error() == 5)
            {
                handle.Dispose();
                // Ancestors outside the target may grant traverse without list permission.
                handle = NativeFiles.CreateFileW(
                    extended,
                    NativeFiles.FileReadAttributes,
                    share,
                    IntPtr.Zero,
                    NativeFiles.OpenExisting,
                    NativeFiles.BackupSemantics | NativeFiles.OpenReparsePoint,
                    IntPtr.Zero);
            }
            if (handle.IsInvalid)
            {
                handle.Dispose();
                status = RestoreStatus.Failed;
                return false;
            }

            if (!IsDirectoryWithoutLink(handle, extended))
            {
                handle.Dispose();
                status = RestoreStatus.TargetIsLink;
                return false;
            }

            if (i == 0)
            {
                handle.Dispose();
            }
            else
            {
                pinned.Add(handle);
            }
        }

        status = RestoreStatus.Restored;
        return true;
    }

    private static bool IsDirectoryWithoutLink(SafeFileHandle handle, string extended) =>
        NativeFiles.GetFileInformationByHandle(handle, out var info)
        && ((FileAttributes)info.Attributes).HasFlag(FileAttributes.Directory)
        && !((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint)
        && NativeFiles.IsAt(handle, extended);

    private static bool HasExtraDataStreams(SafeFileHandle handle, out bool checkFailed)
    {
        var size = 4096;
        while (size <= MaxStreamBufferBytes)
        {
            var buffer = new byte[size];
            if (NativeFiles.GetFileInformationByHandleEx(handle, NativeFiles.FileStreamInfoClass, buffer, (uint)buffer.Length))
            {
                checkFailed = false;
                var offset = 0;
                while (offset + 24 <= buffer.Length)
                {
                    var nextOffset = BitConverter.ToInt32(buffer, offset);
                    var nameBytes = BitConverter.ToInt32(buffer, offset + 4);
                    if (nameBytes < 0 || offset + 24 + nameBytes > buffer.Length)
                    {
                        checkFailed = true;
                        return false;
                    }

                    if (nameBytes > 0)
                    {
                        var name = Encoding.Unicode.GetString(buffer, offset + 24, nameBytes);
                        if (!name.Equals("::$DATA", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }

                    if (nextOffset <= 0)
                    {
                        break;
                    }

                    offset += nextOffset;
                }

                return false;
            }

            var err = Marshal.GetLastWin32Error();
            if (err == 234) // ERROR_MORE_DATA
            {
                size *= 2;
                continue;
            }

            if (err is 38 or 1 or 50) // ERROR_HANDLE_EOF or filesystem without ADS support
            {
                checkFailed = false;
                return false;
            }

            checkFailed = true;
            return false;
        }

        checkFailed = true;
        return false;
    }

    private static bool TryVerify(
        SafeFileHandle handle, string extended, FileFacts expected, DateTime? maxModifiedUtc,
        out CleanReason reason, out long actualBytes, out int actualLinks)
    {
        actualBytes = 0;
        actualLinks = 0;
        if (!NativeFiles.GetFileInformationByHandle(handle, out var basic)
            || !NativeFiles.GetFileInformationByHandleEx(handle, NativeFiles.FileIdInfoClass, out var id,
                (uint)Marshal.SizeOf<NativeFiles.IdInfo>()))
        {
            reason = MapOpenError(Marshal.GetLastWin32Error());
            return false;
        }

        var attributes = (FileAttributes)basic.Attributes;
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            reason = CleanReason.Link;
            return false;
        }

        if ((attributes & NativeFiles.CloudOnly) != 0)
        {
            reason = CleanReason.CloudOnly;
            return false;
        }

        if (attributes.HasFlag(FileAttributes.Directory))
        {
            reason = CleanReason.Changed;
            return false;
        }

        if (!NativeFiles.IsAt(handle, extended))
        {
            reason = CleanReason.Link;
            return false;
        }

        var actualIdentity = new FileIdentity(id.Volume, id.IdHigh, id.IdLow);
        actualBytes = NativeFiles.Size(basic);
        var actualModified = NativeFiles.ModifiedUtc(basic);
        actualLinks = (int)basic.Links;

        if (actualIdentity != expected.Identity
            || actualBytes != expected.Bytes
            || actualModified != expected.ModifiedUtc
            || actualLinks != expected.Links)
        {
            reason = CleanReason.Changed;
            return false;
        }

        if (maxModifiedUtc is { } limit && actualModified > limit)
        {
            reason = CleanReason.TooNew;
            return false;
        }

        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            reason = CleanReason.ReadOnly;
            return false;
        }

        reason = CleanReason.None;
        return true;
    }

    private static (CleanOutcome Outcome, CleanReason Reason) DeleteByHandle(SafeFileHandle handle)
    {
        var ex = new NativeFiles.DispositionInfoEx
        {
            Flags = NativeFiles.FileDispositionFlagDelete | NativeFiles.FileDispositionFlagPosixSemantics,
        };
        if (NativeFiles.SetFileInformationByHandle(handle, NativeFiles.FileDispositionInfoExClass, ref ex,
            (uint)Marshal.SizeOf<NativeFiles.DispositionInfoEx>()))
        {
            return (CleanOutcome.Deleted, CleanReason.None);
        }

        var error = Marshal.GetLastWin32Error();
        if (error is 1 or 50 or 87) // ERROR_INVALID_FUNCTION, ERROR_NOT_SUPPORTED, ERROR_INVALID_PARAMETER
        {
            var basic = new NativeFiles.DispositionInfo { DeleteFile = 1 };
            if (NativeFiles.SetFileInformationByHandle(handle, NativeFiles.FileDispositionInfoClass, ref basic,
                (uint)Marshal.SizeOf<NativeFiles.DispositionInfo>()))
            {
                return (CleanOutcome.Deleted, CleanReason.None);
            }

            error = Marshal.GetLastWin32Error();
        }

        return error switch
        {
            5 => (CleanOutcome.Skipped, CleanReason.AccessDenied),
            32 or 33 => (CleanOutcome.Skipped, CleanReason.InUse),
            _ => (CleanOutcome.Failed, CleanReason.Unreadable),
        };
    }

    private static CleanReason MapOpenError(int win32Error) => win32Error switch
    {
        2 or 3 => CleanReason.Vanished,
        5 => CleanReason.AccessDenied,
        32 or 33 => CleanReason.InUse,
        _ => CleanReason.Unreadable,
    };
}
