using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;

namespace OpenPCManager.Core.Tidy;

/// <summary>
/// Read-only scanner for strictly empty leaf directories and broken local <c>.lnk</c> shortcuts.
/// Never follows reparse points/links, skips cloud-only placeholders, and excludes dev/system folders.
/// </summary>
public sealed class TidyScanner(
    IFileReader reader,
    IShortcutTargetResolver? shortcutResolver,
    TimeProvider clock,
    IReadOnlyList<string>? protectedPrefixes = null,
    Func<string, bool>? targetExists = null)
{
    public const int MaxResults = 500;
    public const int MaxEmptyDirDepth = 32;
    public const int MaxShortcutDepth = 8;

    private static readonly HashSet<string> ExcludedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".vscode", ".idea",
        "node_modules", "bin", "obj", "__pycache__", ".venv", "venv",
    };

    private readonly IReadOnlyList<string> _protectedPrefixes = protectedPrefixes ?? [];
    private readonly Func<string, bool> _targetExists = targetExists ?? (p => File.Exists(p) || Directory.Exists(p));

    public TidyScanSnapshot ScanEmptyDirectories(string rootPath, CancellationToken cancel = default)
    {
        var now = clock.GetUtcNow();
        if (!UserFileSafetyPolicy.TryNormalizeLocalPath(rootPath, out var root))
        {
            return new(now, rootPath ?? "", TidyItemKind.EmptyDirectory, [], 1, 0, 0, false);
        }

        // Refuse fixed drive roots (e.g. C:\) as empty-directory roots; user must pick a subfolder.
        var pathRoot = Path.GetPathRoot(root);
        if (!string.IsNullOrEmpty(pathRoot) && string.Equals(root, pathRoot, StringComparison.OrdinalIgnoreCase))
        {
            return new(now, root, TidyItemKind.EmptyDirectory, [], 1, 0, 0, false);
        }

        if (UserFileSafetyPolicy.IsProtectedPath(root, _protectedPrefixes))
        {
            return new(now, root, TidyItemKind.EmptyDirectory, [], 1, 0, 0, false);
        }

        var items = new List<TidyCandidate>();
        var skippedProtected = 0;
        var skippedLinks = 0;
        var skippedInaccessible = 0;
        var truncated = false;

        var probe = reader.Probe(root);
        if (probe == RootState.ReparsePoint)
        {
            return new(now, root, TidyItemKind.EmptyDirectory, [], 0, 1, 0, false);
        }

        if (probe != RootState.Directory)
        {
            return new(now, root, TidyItemKind.EmptyDirectory, [], 0, 0, 1, false);
        }

        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            if (items.Count >= MaxResults)
            {
                truncated = true;
                break;
            }

            var (dir, depth) = stack.Pop();
            IReadOnlyList<DirectoryEntry> entries;
            try
            {
                entries = reader.List(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skippedInaccessible++;
                continue;
            }

            if (entries.Count == 0)
            {
                if (!string.Equals(dir, root, StringComparison.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(dir);
                    var parent = Path.GetDirectoryName(dir) ?? "";
                    DateTimeOffset modified = DateTimeOffset.MinValue;
                    try { modified = Directory.GetLastWriteTimeUtc(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
                    items.Add(new(MakeId(TidyItemKind.EmptyDirectory, dir), TidyItemKind.EmptyDirectory, name, dir, parent, null, modified));
                }

                continue;
            }

            if (depth >= MaxEmptyDirDepth)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry.Kind == EntryKind.ReparsePoint)
                {
                    skippedLinks++;
                    continue;
                }

                if (entry.Kind == EntryKind.CloudOnly)
                {
                    skippedProtected++;
                    continue;
                }

                if (entry.Kind != EntryKind.Directory)
                {
                    continue;
                }

                var entryPath = Path.Combine(dir, entry.Name);
                if (ExcludedFolderNames.Contains(entry.Name)
                    || UserFileSafetyPolicy.IsProtectedPath(entryPath, _protectedPrefixes))
                {
                    skippedProtected++;
                    continue;
                }

                stack.Push((entryPath, depth + 1));
            }
        }

        items.Sort((a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));
        return new(now, root, TidyItemKind.EmptyDirectory, items, skippedProtected, skippedLinks, skippedInaccessible, truncated);
    }

    public TidyScanSnapshot ScanBrokenShortcuts(IReadOnlyList<string> roots, CancellationToken cancel = default)
    {
        var now = clock.GetUtcNow();
        if (shortcutResolver is null || roots is null || roots.Count == 0)
        {
            return new(now, "", TidyItemKind.BrokenShortcut, [], 0, 0, 0, false);
        }

        var items = new List<TidyCandidate>();
        var skippedProtected = 0;
        var skippedLinks = 0;
        var skippedInaccessible = 0;
        var truncated = false;
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in roots)
        {
            cancel.ThrowIfCancellationRequested();
            if (!UserFileSafetyPolicy.TryNormalizeLocalPath(rawRoot, out var root))
            {
                skippedProtected++;
                continue;
            }

            if (UserFileSafetyPolicy.IsProtectedPath(root, _protectedPrefixes))
            {
                skippedProtected++;
                continue;
            }

            var probe = reader.Probe(root);
            if (probe == RootState.ReparsePoint)
            {
                skippedLinks++;
                continue;
            }

            if (probe != RootState.Directory)
            {
                skippedInaccessible++;
                continue;
            }

            var stack = new Stack<(string Path, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                if (items.Count >= MaxResults)
                {
                    truncated = true;
                    break;
                }

                var (dir, depth) = stack.Pop();
                IReadOnlyList<DirectoryEntry> entries;
                try
                {
                    entries = reader.List(dir);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    skippedInaccessible++;
                    continue;
                }

                foreach (var entry in entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (entry.Kind == EntryKind.ReparsePoint)
                    {
                        skippedLinks++;
                        continue;
                    }

                    if (entry.Kind == EntryKind.CloudOnly)
                    {
                        skippedProtected++;
                        continue;
                    }

                    var entryPath = Path.Combine(dir, entry.Name);
                    if (entry.Kind == EntryKind.Directory)
                    {
                        if (depth < MaxShortcutDepth
                            && !ExcludedFolderNames.Contains(entry.Name)
                            && !UserFileSafetyPolicy.IsProtectedPath(entryPath, _protectedPrefixes))
                        {
                            stack.Push((entryPath, depth + 1));
                        }

                        continue;
                    }

                    if (!entry.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!seenFiles.Add(entryPath))
                    {
                        continue;
                    }

                    if (UserFileSafetyPolicy.IsProtectedPath(entryPath, _protectedPrefixes))
                    {
                        skippedProtected++;
                        continue;
                    }

                    ShortcutTargetInfo info;
                    try
                    {
                        info = shortcutResolver.Resolve(entryPath);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                    {
                        skippedInaccessible++;
                        continue;
                    }

                    if (!info.IsLocalPath || info.IsUnsupportedOrSpecial || string.IsNullOrWhiteSpace(info.TargetPath))
                    {
                        continue;
                    }

                    if (_targetExists(info.TargetPath))
                    {
                        continue;
                    }

                    if (items.Count >= MaxResults)
                    {
                        truncated = true;
                        break;
                    }

                    items.Add(new(
                        MakeId(TidyItemKind.BrokenShortcut, entryPath),
                        TidyItemKind.BrokenShortcut,
                        entry.Name,
                        entryPath,
                        Path.GetDirectoryName(entryPath) ?? "",
                        info.TargetPath,
                        new DateTimeOffset(DateTime.SpecifyKind(entry.ModifiedUtc, DateTimeKind.Utc))));
                }
            }

            if (truncated)
            {
                break;
            }
        }

        items.Sort((a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));
        var rootLabel = roots.Count == 1 ? roots[0] : string.Join(" · ", roots);
        return new(now, rootLabel, TidyItemKind.BrokenShortcut, items, skippedProtected, skippedLinks, skippedInaccessible, truncated);
    }

    public static string MakeId(TidyItemKind kind, string fullPath)
    {
        var input = $"{kind}:{(fullPath ?? "").ToLowerInvariant()}";
        return "td-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..16];
    }
}
