using System.ComponentModel;
using System.Security;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.Core.Uninstall;

public enum OrphanFolderReason
{
    InstallLocationStillPresent,
    InferredAppFolderStillPresent,
}

public sealed record OrphanFolderCandidate(
    string Path,
    long Bytes,
    int FileCount,
    int DirectoryCount,
    OrphanFolderReason Reason,
    bool Truncated);

public enum RelatedEntryKind
{
    ContextMenu,
    Startup,
}

public sealed record RelatedEntryCandidate(
    RelatedEntryKind Kind,
    string Id,
    string Name,
    string Location,
    string TargetPath);

public sealed record UninstallPreSnapshot(
    InstalledSoftware TargetApp,
    DateTimeOffset CapturedAt,
    IReadOnlySet<string> ExistingLeftoverIds,
    IReadOnlySet<string> ExistingContextMenuIds,
    IReadOnlySet<string> ExistingStartupIds,
    IReadOnlyList<(string Path, OrphanFolderReason Reason)> CandidateFolders,
    bool LeftoverBaselineReliable = true);

public sealed record UninstallDiffReport(
    InstalledSoftware TargetApp,
    DateTimeOffset CapturedAt,
    bool AppRemovedFromInventory,
    IReadOnlyList<LeftoverItem> NewBrokenLeftovers,
    IReadOnlyList<OrphanFolderCandidate> OrphanFolders,
    IReadOnlyList<RelatedEntryCandidate> RelatedEntries,
    bool LeftoverDiffReliable = true,
    IReadOnlyList<LeftoverItem>? UnattributedNewLeftovers = null)
{
    public IReadOnlyList<LeftoverItem> UnattributedItems => UnattributedNewLeftovers ?? [];

    public IReadOnlyList<LeftoverItem> RemovableUserLeftovers =>
        !LeftoverDiffReliable || !AppRemovedFromInventory
            ? []
            : NewBrokenLeftovers
                .Where(i => i.Scope == LeftoverScope.CurrentUser
                    && !i.RequiresElevation
                    && !LeftoverPolicy.IsProtectedTargetOrName(i.Name, i.MissingTarget, i.ServiceName ?? i.TaskPath))
                .ToList();

    public IReadOnlyList<LeftoverItem> ElevatedOrReadOnlyLeftovers =>
        NewBrokenLeftovers
            .Where(i => i.Scope != LeftoverScope.CurrentUser
                || i.RequiresElevation
                || LeftoverPolicy.IsProtectedTargetOrName(i.Name, i.MissingTarget, i.ServiceName ?? i.TaskPath))
            .ToList();

    public int TotalFindingCount => NewBrokenLeftovers.Count + OrphanFolders.Count + RelatedEntries.Count;
    public bool HasAnyFindings => TotalFindingCount > 0;
}

/// <summary>
/// Configurable folder guard rails for post-uninstall orphan folder detection.
/// Exact-blocked container roots cannot be flagged themselves (or as ancestors), while dedicated
/// app subfolders underneath them may be inspected. Subtree-blocked roots reject themselves,
/// all ancestors, and all descendants.
/// </summary>
public sealed class ProtectedFolderSet
{
    public ProtectedFolderSet(IEnumerable<string> exactBlockedRoots, IEnumerable<string> subtreeBlockedRoots)
    {
        ExactBlockedRoots = NormalizeAll(exactBlockedRoots);
        SubtreeBlockedRoots = NormalizeAll(subtreeBlockedRoots);
    }

    public IReadOnlyList<string> ExactBlockedRoots { get; }
    public IReadOnlyList<string> SubtreeBlockedRoots { get; }

    public static ProtectedFolderSet CreateDefault()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var commonFiles = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        var commonFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var exact = new List<string>
        {
            programFiles,
            programFilesX86,
            commonFiles,
            commonFilesX86,
            programData,
            userProfile,
            localAppData,
            CombineIfNotEmpty(localAppData, "Programs"),
            appData,
        };

        var subtree = new List<string>
        {
            windows,
            CombineIfNotEmpty(programFiles, "WindowsApps"),
            CombineIfNotEmpty(programFiles, "Windows Defender"),
            CombineIfNotEmpty(programFilesX86, "Windows Defender"),
            CombineIfNotEmpty(userProfile, "Desktop"),
            CombineIfNotEmpty(userProfile, "Documents"),
            CombineIfNotEmpty(userProfile, "Downloads"),
            CombineIfNotEmpty(userProfile, "Pictures"),
            CombineIfNotEmpty(userProfile, "Music"),
            CombineIfNotEmpty(userProfile, "Videos"),
            CombineIfNotEmpty(userProfile, "OneDrive"),
            CombineIfNotEmpty(localAppData, "Temp"),
            CombineIfNotEmpty(localAppData, "Microsoft"),
            CombineIfNotEmpty(appData, "Microsoft"),
            CombineIfNotEmpty(localAppData, "Packages"),
            CombineIfNotEmpty(localAppData, "openPCManager"),
            CombineIfNotEmpty(programData, "openPCManager"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
            CombinePublicProfile(userProfile),
        };

        return new ProtectedFolderSet(exact, subtree);
    }

    private static string CombinePublicProfile(string userProfile)
    {
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            return "";
        }

        try
        {
            var usersDir = Directory.GetParent(userProfile)?.FullName;
            return string.IsNullOrWhiteSpace(usersDir) ? "" : Path.Combine(usersDir, "Public");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string CombineIfNotEmpty(string parent, string child) =>
        string.IsNullOrWhiteSpace(parent) ? "" : Path.Combine(parent, child);

    private static List<string> NormalizeAll(IEnumerable<string> paths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            if (UninstallDiffPolicy.TryNormalizeAbsolutePath(raw, out var normalized) && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }
}

public static class UninstallDiffPolicy
{
    private static readonly string[] BlockedShellHosts =
    [
        "cmd.exe", "powershell.exe", "pwsh.exe", "mshta.exe", "wscript.exe", "cscript.exe",
        "rundll32.exe", "regsvr32.exe", "reg.exe", "wmic.exe", "msbuild.exe",
        "installutil.exe", "certutil.exe", "bitsadmin.exe", "msiexec.exe",
    ];

    public static bool TryNormalizeAbsolutePath(string? rawPath, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        var trimmed = rawPath.Trim().Trim('"');
        if (trimmed.Length < 3 || trimmed.Any(char.IsControl))
        {
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        if (trimmed.Contains("..", StringComparison.Ordinal))
        {
            var segments = trimmed.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => s == ".."))
            {
                return false;
            }
        }

        if (!IsDriveLetterPath(trimmed))
        {
            return false;
        }

        try
        {
            var full = Path.GetFullPath(trimmed).TrimEnd('\\', '/');
            if (full.Length <= 2 || !IsDriveLetterPath(full + "\\"))
            {
                return false;
            }

            normalized = full;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool TryNormalizeLocalDirectory(string? rawPath, out string normalized)
    {
        normalized = "";
        if (!TryNormalizeAbsolutePath(rawPath, out var candidate))
        {
            return false;
        }

        // Require at least 2 segments beneath the drive root (e.g. C:\Program Files\AcmeApp).
        var segments = candidate.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 3)
        {
            return false;
        }

        normalized = candidate;
        return true;
    }

    public static bool TryInferAppFolderFromCommand(
        string? uninstallCommand,
        Func<string, string?> expandEnv,
        out string folder)
    {
        ArgumentNullException.ThrowIfNull(expandEnv);
        folder = "";

        if (string.IsNullOrWhiteSpace(uninstallCommand))
        {
            return false;
        }

        var trimmed = uninstallCommand.Trim();
        if (trimmed.Any(char.IsControl))
        {
            return false;
        }

        string exePath;
        if (trimmed.StartsWith('"'))
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote <= 1)
            {
                return false;
            }

            exePath = trimmed[1..closeQuote].Trim();
        }
        else
        {
            var exeIdx = FindUnquotedExeBoundary(trimmed);
            if (exeIdx < 0)
            {
                return false;
            }

            exePath = trimmed[..(exeIdx + 4)].Trim();
        }

        var expanded = expandEnv(exePath);
        if (string.IsNullOrWhiteSpace(expanded) || expanded.Contains('%'))
        {
            return false;
        }

        if (!expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = Path.GetFileName(expanded);
        if (BlockedShellHosts.Any(h => fileName.Equals(h, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!TryNormalizeAbsolutePath(expanded, out var normalizedExe))
        {
            return false;
        }

        var dir = Path.GetDirectoryName(normalizedExe);
        return TryNormalizeLocalDirectory(dir, out folder);
    }

    public static bool IsSafeOrphanFolderCandidate(
        string? rawPath,
        string targetAppId,
        IReadOnlyList<InstalledSoftware> otherApps,
        ProtectedFolderSet protectedFolders,
        Func<string, string?>? expandEnv = null)
    {
        ArgumentNullException.ThrowIfNull(otherApps);
        ArgumentNullException.ThrowIfNull(protectedFolders);
        var env = expandEnv ?? Environment.ExpandEnvironmentVariables;

        if (!TryNormalizeLocalDirectory(rawPath, out var candidate))
        {
            return false;
        }

        foreach (var exact in protectedFolders.ExactBlockedRoots)
        {
            if (IsEqualOrAncestor(candidate, exact))
            {
                return false;
            }
        }

        foreach (var subtree in protectedFolders.SubtreeBlockedRoots)
        {
            if (IsEqualOrAncestor(candidate, subtree) || IsEqualOrAncestor(subtree, candidate))
            {
                return false;
            }
        }

        foreach (var other in otherApps)
        {
            if (string.Equals(other.Id, targetAppId, StringComparison.Ordinal))
            {
                continue;
            }

            if (TryNormalizeAbsolutePath(other.InstallLocation, out var otherDir)
                && (IsEqualOrAncestor(candidate, otherDir) || IsEqualOrAncestor(otherDir, candidate)))
            {
                return false;
            }

            if (other.Kind == AppInstallKind.Desktop
                && TryInferAppFolderFromCommand(other.UninstallCommand, env, out var otherInferred)
                && (IsEqualOrAncestor(candidate, otherInferred) || IsEqualOrAncestor(otherInferred, candidate)))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsPathInsideFolder(string? commandOrPath, string folderNormalized)
    {
        if (string.IsNullOrWhiteSpace(commandOrPath) || !TryNormalizeLocalDirectory(folderNormalized, out var folder))
        {
            return false;
        }

        var candidate = ExtractCommandPath(commandOrPath);
        if (candidate is null)
        {
            return false;
        }

        if (candidate.Equals(folder, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return candidate.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEqualOrAncestor(string ancestor, string path)
    {
        if (ancestor.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return path.StartsWith(ancestor + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDriveLetterPath(string path) =>
        path.Length >= 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && path[2] is '\\' or '/';

    private static int FindUnquotedExeBoundary(string input)
    {
        var idx = 0;
        while (idx < input.Length)
        {
            var found = input.IndexOf(".exe", idx, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return -1;
            }

            var end = found + 4;
            if (end == input.Length || char.IsWhiteSpace(input[end]))
            {
                return found;
            }

            idx = end;
        }

        return -1;
    }

    private static string? ExtractCommandPath(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('"'))
        {
            var close = trimmed.IndexOf('"', 1);
            if (close <= 1)
            {
                return null;
            }

            return TryNormalizeAbsolutePath(trimmed[1..close], out var quoted) ? quoted : null;
        }

        var exeIdx = FindUnquotedExeBoundary(trimmed);
        if (exeIdx >= 0)
        {
            return TryNormalizeAbsolutePath(trimmed[..(exeIdx + 4)], out var exe) ? exe : null;
        }

        var space = trimmed.IndexOfAny([' ', '\t']);
        var first = space > 0 ? trimmed[..space] : trimmed;
        return TryNormalizeAbsolutePath(first, out var direct) ? direct : null;
    }
}

/// <summary>
/// Strictly read-only pre/post-uninstall snapshot and diff analyzer.
/// Never deletes files or registry keys and never runs uninstallers.
/// </summary>
public sealed class UninstallDiffEngine(
    IInstalledAppReader appReader,
    ILeftoverReader? leftoverReader,
    IContextMenuReader? contextMenuReader,
    IStartupReader? startupReader,
    IFileReader fileReader,
    Func<string, bool>? hasReparsePointOnAncestors,
    TimeProvider clock,
    ProtectedFolderSet? protectedFolders = null,
    Func<string, string?>? expandEnv = null,
    int maxOrphanScanEntries = 10_000)
{
    private readonly ProtectedFolderSet _protectedFolders = protectedFolders ?? ProtectedFolderSet.CreateDefault();
    private readonly Func<string, string?> _expandEnv = expandEnv ?? Environment.ExpandEnvironmentVariables;
    private readonly int _maxOrphanScanEntries = Math.Max(1, maxOrphanScanEntries);

    public UninstallPreSnapshot CapturePreSnapshot(InstalledSoftware targetApp)
    {
        ArgumentNullException.ThrowIfNull(targetApp);

        var currentApps = ReadSafely(() => appReader.ListAll()) ?? [];
        var rawLeftovers = leftoverReader is null ? [] : ReadSafely(leftoverReader.ListAll);
        var leftoverBaselineReliable = rawLeftovers is not null;
        var leftoverIds = (rawLeftovers ?? [])
            .Select(i => i.Id)
            .ToHashSet(StringComparer.Ordinal);
        var contextMenuIds = (contextMenuReader is null ? [] : ReadSafely(() => contextMenuReader.ListAll(_ => false, _ => false)) ?? [])
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        var startupIds = (startupReader is null ? [] : ReadSafely(startupReader.ListAll) ?? [])
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);

        var candidates = new List<(string Path, OrphanFolderReason Reason)>();
        if (targetApp.Kind == AppInstallKind.Desktop)
        {
            if (UninstallDiffPolicy.TryNormalizeLocalDirectory(targetApp.InstallLocation, out var installDir)
                && UninstallDiffPolicy.IsSafeOrphanFolderCandidate(installDir, targetApp.Id, currentApps, _protectedFolders, _expandEnv))
            {
                candidates.Add((installDir, OrphanFolderReason.InstallLocationStillPresent));
            }
            else if (UninstallDiffPolicy.TryInferAppFolderFromCommand(targetApp.UninstallCommand, _expandEnv, out var inferredDir)
                && UninstallDiffPolicy.IsSafeOrphanFolderCandidate(inferredDir, targetApp.Id, currentApps, _protectedFolders, _expandEnv))
            {
                candidates.Add((inferredDir, OrphanFolderReason.InferredAppFolderStillPresent));
            }
        }

        return new UninstallPreSnapshot(
            targetApp,
            clock.GetUtcNow(),
            leftoverIds,
            contextMenuIds,
            startupIds,
            candidates,
            LeftoverBaselineReliable: leftoverBaselineReliable);
    }

    public UninstallDiffReport Compare(UninstallPreSnapshot pre, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(pre);

        var liveApps = ReadSafely(() => appReader.ListAll());
        if (liveApps is null)
        {
            return new UninstallDiffReport(
                pre.TargetApp,
                clock.GetUtcNow(),
                AppRemovedFromInventory: false,
                NewBrokenLeftovers: [],
                OrphanFolders: [],
                RelatedEntries: [],
                LeftoverDiffReliable: pre.LeftoverBaselineReliable);
        }

        var currentApps = liveApps;
        var appRemoved = !currentApps.Any(a => string.Equals(a.Id, pre.TargetApp.Id, StringComparison.Ordinal));
        if (!appRemoved)
        {
            return new UninstallDiffReport(
                pre.TargetApp,
                clock.GetUtcNow(),
                AppRemovedFromInventory: false,
                NewBrokenLeftovers: [],
                OrphanFolders: [],
                RelatedEntries: [],
                LeftoverDiffReliable: pre.LeftoverBaselineReliable);
        }

        var rawCurrentLeftovers = leftoverReader is null ? [] : ReadSafely(leftoverReader.ListAll);
        var leftoverDiffReliable = pre.LeftoverBaselineReliable && rawCurrentLeftovers is not null;
        var newBrokenLeftovers = new List<LeftoverItem>();
        var unattributedLeftovers = new List<LeftoverItem>();
        if (leftoverDiffReliable)
        {
            foreach (var item in rawCurrentLeftovers!)
            {
                if (pre.ExistingLeftoverIds.Contains(item.Id))
                {
                    continue;
                }

                if (IsLeftoverAttributedToApp(item, pre.TargetApp, pre.CandidateFolders))
                {
                    newBrokenLeftovers.Add(item);
                }
                else
                {
                    unattributedLeftovers.Add(item);
                }
            }
        }

        var orphanFolders = new List<OrphanFolderCandidate>();
        foreach (var (folderPath, reason) in pre.CandidateFolders)
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }

            if (!UninstallDiffPolicy.IsSafeOrphanFolderCandidate(folderPath, pre.TargetApp.Id, currentApps, _protectedFolders, _expandEnv))
            {
                continue;
            }

            if (hasReparsePointOnAncestors?.Invoke(folderPath) == true)
            {
                continue;
            }

            if (fileReader.Probe(folderPath) != RootState.Directory)
            {
                continue;
            }

            var measured = MeasureFolderReadOnly(folderPath, reason, cancel);
            orphanFolders.Add(measured);
        }

        var relatedEntries = new List<RelatedEntryCandidate>();
        if (pre.CandidateFolders.Count > 0)
        {
            var brokenSubKeys = newBrokenLeftovers
                .Select(i => i.RegistrySubKey)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var contextMenus = contextMenuReader is null ? [] : ReadSafely(() => contextMenuReader.ListAll(_ => false, _ => false)) ?? [];
            foreach (var entry in contextMenus)
            {
                if (entry.IsProtected || brokenSubKeys.Contains(entry.RegistrySubKey))
                {
                    continue;
                }

                if (pre.CandidateFolders.Any(c => UninstallDiffPolicy.IsPathInsideFolder(entry.Command, c.Path)))
                {
                    relatedEntries.Add(new RelatedEntryCandidate(
                        RelatedEntryKind.ContextMenu,
                        entry.Id,
                        entry.Name,
                        entry.RegistrySubKey,
                        entry.Command));
                }
            }

            var startups = startupReader is null ? [] : ReadSafely(startupReader.ListAll) ?? [];
            foreach (var entry in startups)
            {
                if (entry.IsProtected)
                {
                    continue;
                }

                if (pre.CandidateFolders.Any(c => UninstallDiffPolicy.IsPathInsideFolder(entry.Command, c.Path)))
                {
                    relatedEntries.Add(new RelatedEntryCandidate(
                        RelatedEntryKind.Startup,
                        entry.Id,
                        entry.Name,
                        entry.Location,
                        entry.Command));
                }
            }
        }

        return new UninstallDiffReport(
            pre.TargetApp,
            clock.GetUtcNow(),
            AppRemovedFromInventory: true,
            newBrokenLeftovers,
            orphanFolders,
            relatedEntries,
            LeftoverDiffReliable: leftoverDiffReliable,
            UnattributedNewLeftovers: unattributedLeftovers);
    }

    private static bool IsLeftoverAttributedToApp(
        LeftoverItem item,
        InstalledSoftware app,
        IReadOnlyList<(string Path, OrphanFolderReason Reason)> candidateFolders)
    {
        if (candidateFolders.Any(c => UninstallDiffPolicy.IsPathInsideFolder(item.MissingTarget, c.Path)))
        {
            return true;
        }

        var haystack = $"{item.Name} {item.MissingTarget} {item.Location}";
        if (IsStrongAppToken(app.Name) && haystack.Contains(app.Name.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var keyName = app.RegistryKeyName?.Trim();
        if (IsStrongAppToken(keyName)
            && !Guid.TryParse(keyName, out _)
            && haystack.Contains(keyName!, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var raw in (app.Name ?? "").Split([' ', '-', '_', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Length >= 5 && IsStrongAppToken(raw) && haystack.Contains(raw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStrongAppToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var t = token.Trim();
        if (t.Length < 4)
        {
            return false;
        }

        return t.ToLowerInvariant() is not ("microsoft" or "windows" or "google" or "adobe" or "intel" or "nvidia"
            or "oracle" or "apple" or "update" or "updater" or "helper" or "service" or "client" or "studio"
            or "desktop" or "setup" or "install" or "installer" or "launcher" or "player" or "reader"
            or "viewer" or "manager" or "tools" or "runtime" or "driver" or "agent" or "server");
    }

    private OrphanFolderCandidate MeasureFolderReadOnly(string rootPath, OrphanFolderReason reason, CancellationToken cancel)
    {
        var stack = new Stack<string>();
        var seenIdentities = new HashSet<FileIdentity>();
        var totalBytes = 0L;
        var fileCount = 0;
        var dirCount = 0;
        var visitedEntries = 0;
        var truncated = false;

        stack.Push(rootPath);
        while (stack.TryPop(out var current))
        {
            if (cancel.IsCancellationRequested)
            {
                truncated = true;
                break;
            }

            IReadOnlyList<DirectoryEntry> entries;
            try
            {
                entries = fileReader.List(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (cancel.IsCancellationRequested)
                {
                    truncated = true;
                    break;
                }

                if (visitedEntries >= _maxOrphanScanEntries)
                {
                    truncated = true;
                    break;
                }

                visitedEntries++;
                var childPath = Path.Join(current, entry.Name);
                switch (entry.Kind)
                {
                    case EntryKind.ReparsePoint:
                    case EntryKind.CloudOnly:
                        break;

                    case EntryKind.Directory:
                        dirCount++;
                        stack.Push(childPath);
                        break;

                    case EntryKind.File:
                        try
                        {
                            var facts = fileReader.Identify(childPath);
                            fileCount++;
                            if (seenIdentities.Add(facts.Identity))
                            {
                                totalBytes += Math.Max(0L, facts.Bytes);
                            }
                        }
                        catch (Exception ex) when (ex is LinkedPathException or IOException or UnauthorizedAccessException or SecurityException)
                        {
                        }

                        break;
                }
            }

            if (truncated)
            {
                break;
            }
        }

        return new OrphanFolderCandidate(rootPath, totalBytes, fileCount, dirCount, reason, truncated);
    }

    private static T? ReadSafely<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            return null;
        }
    }
}
