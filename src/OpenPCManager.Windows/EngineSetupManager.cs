using System.IO.Compression;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Auto-detects optional external scan engines and performs hardened offline archive/binary imports
/// into <c>%LOCALAPPDATA%\openPCManager\engines\&lt;id&gt;</c> with strict Zip-Slip, symlink/reparse-point,
/// file count, and uncompressed byte caps. Never downloads files or silently accepts agreements.
/// </summary>
public sealed class EngineSetupManager : IEngineSetupManager
{
    public const int MaxExtractedFiles = 500;
    public const long MaxExtractedBytes = 250L * 1024 * 1024; // 250 MB

    private const int CopyBufferSize = 64 * 1024;
    private const uint UnixFileTypeMask = 0xF000;
    private const uint UnixSymLinkMode = 0xA000;
    private const int ZipWindowsReparsePointFlag = (int)FileAttributes.ReparsePoint;

    private readonly string _enginesBaseDirectory;

    public EngineSetupManager(string? enginesBaseDirectory = null)
    {
        _enginesBaseDirectory = !string.IsNullOrWhiteSpace(enginesBaseDirectory)
            ? Path.GetFullPath(enginesBaseDirectory)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "openPCManager",
                "engines");
    }

    public string EnginesBaseDirectory => _enginesBaseDirectory;

    public IReadOnlyList<EngineAvailability> DetectAll(IReadOnlyDictionary<ScanEngineKind, string>? customPaths = null)
    {
        var results = new List<EngineAvailability>(ExternalEngineCatalog.All.Count);
        foreach (var descriptor in ExternalEngineCatalog.All)
        {
            string? custom = null;
            customPaths?.TryGetValue(descriptor.Kind, out custom);
            results.Add(Detect(descriptor.Kind, custom));
        }

        return results;
    }

    public EngineAvailability Detect(ScanEngineKind kind, string? customPath = null)
    {
        if (kind == ScanEngineKind.PeHeuristic)
        {
            return new EngineAvailability(kind, IsAvailable: true, Detail: "Built-in pure-managed advisory PE scorer.");
        }

        if (kind == ScanEngineKind.Defender)
        {
            var mpCmdRun = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Windows Defender",
                "MpCmdRun.exe");
            var available = IsSafeExistingFile(mpCmdRun);
            return new EngineAvailability(
                kind,
                available,
                available ? mpCmdRun : null,
                Detail: available ? "Microsoft Defender MpCmdRun.exe found." : "MpCmdRun.exe not found.");
        }

        if (!ExternalEngineCatalog.TryGet(kind, out var descriptor) || descriptor is null)
        {
            return new EngineAvailability(kind, IsAvailable: false, Detail: "Unknown engine kind.");
        }

        // 1. Explicit custom path override.
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            if (IsSafeExistingFile(customPath))
            {
                return new EngineAvailability(kind, IsAvailable: true, ExecutablePath: Path.GetFullPath(customPath), Detail: "Found via custom path.");
            }

            if (Directory.Exists(customPath) && !FileCleaner.HasReparsePointOnPath(customPath))
            {
                var foundInCustomDir = FindExecutableInDirectory(customPath, descriptor.ExecutableNames, maxDepth: 2);
                if (foundInCustomDir is not null)
                {
                    return new EngineAvailability(kind, IsAvailable: true, ExecutablePath: foundInCustomDir, Detail: "Found in custom directory.");
                }
            }

            return new EngineAvailability(kind, IsAvailable: false, Detail: $"Configured path for {descriptor.DisplayName} was not found or is unsafe.");
        }

        // 2. Managed engines directory: %LOCALAPPDATA%\openPCManager\engines\<id>
        var managedDir = Path.Combine(_enginesBaseDirectory, descriptor.Id);
        if (Directory.Exists(managedDir) && !FileCleaner.HasReparsePointOnPath(managedDir))
        {
            var foundManaged = FindExecutableInDirectory(managedDir, descriptor.ExecutableNames, maxDepth: 2);
            if (foundManaged is not null)
            {
                return new EngineAvailability(kind, IsAvailable: true, ExecutablePath: foundManaged, Detail: "Found in managed engines directory.");
            }
        }

        // 3. Well-known install locations.
        foreach (var dir in GetWellKnownDirectories(kind))
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || FileCleaner.HasReparsePointOnPath(dir))
            {
                continue;
            }

            var found = FindExecutableInDirectory(dir, descriptor.ExecutableNames, maxDepth: 1);
            if (found is not null)
            {
                return new EngineAvailability(kind, IsAvailable: true, ExecutablePath: found, Detail: $"Found in {dir}.");
            }
        }

        // 4. PATH entries (excluding volatile user drop zones such as %TEMP% and Downloads).
        var tempRoot = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var userProfileDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloadsDir = string.IsNullOrWhiteSpace(userProfileDir)
            ? null
            : Path.Combine(userProfileDir, "Downloads").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir)
                    || dir.StartsWith(@"\\", StringComparison.Ordinal)
                    || !Path.IsPathFullyQualified(dir)
                    || !Directory.Exists(dir))
                {
                    continue;
                }

                var normalizedDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (IsUnderDirectory(normalizedDir, tempRoot)
                    || (downloadsDir is not null && IsUnderDirectory(normalizedDir, downloadsDir)))
                {
                    continue;
                }

                if (FileCleaner.HasReparsePointOnPath(normalizedDir))
                {
                    continue;
                }

                foreach (var exeName in descriptor.ExecutableNames)
                {
                    var candidate = Path.Combine(normalizedDir, exeName);
                    if (IsSafeExistingFile(candidate))
                    {
                        return new EngineAvailability(kind, IsAvailable: true, ExecutablePath: Path.GetFullPath(candidate), Detail: "Found in PATH.");
                    }
                }
            }
        }

        return new EngineAvailability(
            kind,
            IsAvailable: false,
            Detail: $"{descriptor.DisplayName} is not installed. Official download: {descriptor.OfficialDownloadUrl ?? "N/A"}");
    }

    public EngineImportResult ImportEngineArchiveOrBinary(
        ScanEngineKind kind,
        string sourcePath,
        string? targetBaseDirectory = null)
    {
        if (!ExternalEngineCatalog.TryGet(kind, out var descriptor)
            || descriptor is null
            || descriptor.ExecutableNames.Count == 0)
        {
            return new EngineImportResult(false, kind, Error: $"Engine '{kind}' does not support external archive/binary import.");
        }

        if (string.IsNullOrWhiteSpace(sourcePath)
            || sourcePath.StartsWith(@"\\", StringComparison.Ordinal)
            || sourcePath.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(sourcePath))
        {
            return new EngineImportResult(false, kind, Error: "Source path must be a local fully qualified path.");
        }

        string fullSource;
        try
        {
            fullSource = Path.GetFullPath(sourcePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new EngineImportResult(false, kind, Error: "Source path is invalid.");
        }

        if (!File.Exists(fullSource) || FileCleaner.HasReparsePointOnPath(fullSource))
        {
            return new EngineImportResult(false, kind, Error: "Source file does not exist or traverses a symlink/reparse point.");
        }

        var baseDir = !string.IsNullOrWhiteSpace(targetBaseDirectory)
            ? Path.GetFullPath(targetBaseDirectory)
            : _enginesBaseDirectory;

        if (baseDir.StartsWith(@"\\", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(baseDir)
            || HasReparsePointOnExistingAncestor(baseDir))
        {
            return new EngineImportResult(false, kind, Error: "Target base directory is invalid or traverses a reparse point.");
        }

        var ext = Path.GetExtension(fullSource);
        if (!ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineImportResult(false, kind, Error: "Only .zip release archives or single .exe binaries are supported.");
        }

        var targetDir = Path.Combine(baseDir, descriptor.Id);
        var stagingDir = Path.Combine(baseDir, $".staging-{descriptor.Id}-{Guid.NewGuid():N}");
        var backupDir = Path.Combine(baseDir, $".backup-{descriptor.Id}-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(baseDir);
            if (FileCleaner.HasReparsePointOnPath(baseDir))
            {
                return new EngineImportResult(false, kind, Error: "Target base directory is a reparse point.");
            }

            Directory.CreateDirectory(stagingDir);

            int filesExtracted;
            long bytesExtracted;
            if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var extractError = ExtractZipSafely(fullSource, stagingDir, out filesExtracted, out bytesExtracted);
                if (extractError is not null)
                {
                    return new EngineImportResult(false, kind, Error: extractError);
                }
            }
            else
            {
                var info = new FileInfo(fullSource);
                if (info.Length > MaxExtractedBytes)
                {
                    return new EngineImportResult(false, kind, Error: $"Executable exceeds maximum allowed size of {MaxExtractedBytes / (1024 * 1024)} MB.");
                }

                var fileName = Path.GetFileName(fullSource);
                if (!descriptor.ExecutableNames.Any(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
                {
                    return new EngineImportResult(
                        false,
                        kind,
                        Error: $"Executable name '{fileName}' does not match expected binary ({string.Join(", ", descriptor.ExecutableNames)}).");
                }

                var destFile = Path.Combine(stagingDir, fileName);
                File.Copy(fullSource, destFile, overwrite: false);
                filesExtracted = 1;
                bytesExtracted = info.Length;
            }

            var stagedExe = FindExecutableInDirectory(stagingDir, descriptor.ExecutableNames, maxDepth: 3);
            if (stagedExe is null)
            {
                return new EngineImportResult(
                    false,
                    kind,
                    Error: $"Imported archive does not contain the expected executable ({string.Join(", ", descriptor.ExecutableNames)}).");
            }

            var relativeExe = Path.GetRelativePath(stagingDir, stagedExe);

            // Swap staging into final target directory cleanly.
            var movedOld = false;
            try
            {
                if (Directory.Exists(targetDir))
                {
                    if (FileCleaner.HasReparsePointOnPath(targetDir))
                    {
                        return new EngineImportResult(false, kind, Error: "Existing engine directory is a reparse point.");
                    }

                    Directory.Move(targetDir, backupDir);
                    movedOld = true;
                }

                Directory.Move(stagingDir, targetDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (movedOld && !Directory.Exists(targetDir) && Directory.Exists(backupDir))
                {
                    try
                    {
                        Directory.Move(backupDir, targetDir);
                    }
                    catch (IOException)
                    {
                    }
                }

                return new EngineImportResult(false, kind, Error: $"Failed to finalize engine installation: {ex.Message}");
            }

            if (movedOld)
            {
                TryDeleteDirectory(backupDir);
            }

            var finalExe = Path.Combine(targetDir, relativeExe);
            AuthenticodeStatus? sigStatus = null;
            try
            {
                sigStatus = AuthenticodeHelper.VerifyFile(finalExe);
            }
            catch (Exception)
            {
                sigStatus = AuthenticodeStatus.Unavailable;
            }

            return new EngineImportResult(
                Succeeded: true,
                Kind: kind,
                InstalledDirectory: targetDir,
                ExecutablePath: finalExe,
                FilesExtracted: filesExtracted,
                BytesExtracted: bytesExtracted,
                SignatureStatus: sigStatus);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new EngineImportResult(false, kind, Error: ex.Message);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                TryDeleteDirectory(stagingDir);
            }
        }
    }

    public string[] BuildClamAvWinGetInstallArgs(
        bool acceptPackageAgreements = false,
        bool acceptSourceAgreements = false)
    {
        if (!WinGetPolicy.IsValidPackageId(ExternalEngineCatalog.ClamAvWinGetId))
        {
            throw new InvalidOperationException("Configured ClamAV WinGet package ID failed policy validation.");
        }

        var args = new List<string>(7)
        {
            "install",
            "--id",
            ExternalEngineCatalog.ClamAvWinGetId,
            "--exact",
            "--disable-interactivity",
        };

        if (acceptSourceAgreements)
        {
            args.Add("--accept-source-agreements");
        }

        if (acceptPackageAgreements)
        {
            args.Add("--accept-package-agreements");
        }

        return [.. args];
    }

    public string? GetOfficialDownloadUrl(ScanEngineKind kind) =>
        ExternalEngineCatalog.TryGet(kind, out var descriptor) ? descriptor?.OfficialDownloadUrl : null;

    public string? GetScoopInstallCommand(ScanEngineKind kind) =>
        ExternalEngineCatalog.TryGet(kind, out var descriptor) ? descriptor?.ScoopInstallCommand : null;

    internal static string? ExtractZipSafely(
        string zipPath,
        string destinationDirectory,
        out int filesExtracted,
        out long bytesExtracted)
    {
        filesExtracted = 0;
        bytesExtracted = 0;

        var fullDestRoot = Path.GetFullPath(destinationDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var destPrefix = fullDestRoot + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxExtractedFiles)
        {
            return $"Archive exceeds maximum allowed entry count ({MaxExtractedFiles}).";
        }

        long declaredTotal = 0;
        var fileCount = 0;
        var buffer = new byte[CopyBufferSize];

        foreach (var entry in archive.Entries)
        {
            if (IsSymlinkOrReparseEntry(entry))
            {
                return $"Archive contains disallowed symlink or reparse entry: '{entry.FullName}'.";
            }

            var rawEntryName = entry.FullName;
            if (string.IsNullOrEmpty(rawEntryName))
            {
                continue;
            }

            if (rawEntryName.Contains('\0')
                || rawEntryName.Contains(':')
                || rawEntryName.StartsWith('/')
                || rawEntryName.StartsWith('\\')
                || Path.IsPathRooted(rawEntryName))
            {
                return $"Archive contains disallowed absolute or invalid path: '{rawEntryName}'.";
            }

            var normalized = rawEntryName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            var segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in segments)
            {
                if (seg == "..")
                {
                    return $"Archive contains path traversal entry (Zip-Slip rejected): '{rawEntryName}'.";
                }
            }

            var candidatePath = Path.GetFullPath(Path.Combine(fullDestRoot, normalized));
            if (!candidatePath.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase)
                && !candidatePath.Equals(fullDestRoot, StringComparison.OrdinalIgnoreCase))
            {
                return $"Archive entry escapes destination directory (Zip-Slip rejected): '{rawEntryName}'.";
            }

            // Directory entry.
            if (rawEntryName.EndsWith('/') || rawEntryName.EndsWith('\\'))
            {
                if (!candidatePath.Equals(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(candidatePath);
                    if (FileCleaner.HasReparsePointOnPath(candidatePath))
                    {
                        return $"Extracted directory is a reparse point: '{rawEntryName}'.";
                    }
                }

                continue;
            }

            fileCount++;
            if (fileCount > MaxExtractedFiles)
            {
                return $"Archive exceeds maximum allowed file count ({MaxExtractedFiles}).";
            }

            declaredTotal += entry.Length;
            if (entry.Length < 0 || declaredTotal > MaxExtractedBytes)
            {
                return $"Archive exceeds maximum allowed uncompressed size ({MaxExtractedBytes / (1024 * 1024)} MB).";
            }

            var parentDir = Path.GetDirectoryName(candidatePath);
            if (string.IsNullOrEmpty(parentDir)
                || (!parentDir.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase)
                    && !parentDir.Equals(fullDestRoot, StringComparison.OrdinalIgnoreCase)))
            {
                return $"Archive entry parent escapes destination directory: '{rawEntryName}'.";
            }

            Directory.CreateDirectory(parentDir);
            if (FileCleaner.HasReparsePointOnPath(parentDir))
            {
                return $"Parent directory for archive entry is a reparse point: '{rawEntryName}'.";
            }

            using var entryStream = entry.Open();
            using var outputStream = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);

            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                bytesExtracted += read;
                if (bytesExtracted > MaxExtractedBytes)
                {
                    return $"Archive exceeded maximum allowed uncompressed size ({MaxExtractedBytes / (1024 * 1024)} MB) while extracting.";
                }

                outputStream.Write(buffer, 0, read);
            }

            filesExtracted++;
        }

        return null;
    }

    internal static bool IsSymlinkOrReparseEntry(ZipArchiveEntry entry)
    {
        var extAttrs = unchecked((uint)entry.ExternalAttributes);
        var unixMode = (extAttrs >> 16) & UnixFileTypeMask;
        if (unixMode == UnixSymLinkMode)
        {
            return true;
        }

        if ((entry.ExternalAttributes & ZipWindowsReparsePointFlag) != 0)
        {
            return true;
        }

        return false;
    }

    private static IEnumerable<string> GetWellKnownDirectories(ScanEngineKind kind)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        switch (kind)
        {
            case ScanEngineKind.ClamAv:
                if (!string.IsNullOrWhiteSpace(programFiles))
                {
                    yield return Path.Combine(programFiles, "ClamAV");
                }

                if (!string.IsNullOrWhiteSpace(programFilesX86))
                {
                    yield return Path.Combine(programFilesX86, "ClamAV");
                }

                break;

            case ScanEngineKind.SylvodeSd:
            case ScanEngineKind.LokiRs:
            case ScanEngineKind.YaraX:
                if (!string.IsNullOrWhiteSpace(userProfile))
                {
                    yield return Path.Combine(userProfile, "scoop", "shims");
                }

                break;
        }
    }

    private static string? FindExecutableInDirectory(string rootDir, IReadOnlyList<string> executableNames, int maxDepth)
    {
        if (executableNames.Count == 0 || !Directory.Exists(rootDir))
        {
            return null;
        }

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((Path.GetFullPath(rootDir), 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();
            if (FileCleaner.HasReparsePointOnPath(currentDir))
            {
                continue;
            }

            foreach (var exeName in executableNames)
            {
                var candidate = Path.Combine(currentDir, exeName);
                if (IsSafeExistingFile(candidate))
                {
                    return candidate;
                }
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    var attrs = File.GetAttributes(subDir);
                    if (!attrs.HasFlag(FileAttributes.ReparsePoint))
                    {
                        queue.Enqueue((subDir, depth + 1));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private static bool IsSafeExistingFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            return File.Exists(path) && !FileCleaner.HasReparsePointOnPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool HasReparsePointOnExistingAncestor(string path)
    {
        var current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current))
        {
            var probe = current.Length == 2 && current[1] == ':' ? current + "\\" : current;
            if (Directory.Exists(probe) || File.Exists(probe))
            {
                return FileCleaner.HasReparsePointOnPath(probe);
            }

            var parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent ?? "";
        }

        return false;
    }

    private static bool IsUnderDirectory(string candidateDir, string rootDir)
    {
        if (string.IsNullOrEmpty(rootDir))
        {
            return false;
        }

        return candidateDir.Equals(rootDir, StringComparison.OrdinalIgnoreCase)
            || candidateDir.StartsWith(rootDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
