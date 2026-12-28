using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Scan;

public enum CleanupExclusionKind
{
    ExactPath,
    PrefixPath,
    Extension,
    RuleId,
    GlobPattern,
}

public sealed record CleanupExclusionEntry(
    string Id,
    CleanupExclusionKind Kind,
    string Pattern,
    bool Enabled = true,
    string? Note = null,
    DateTimeOffset? CreatedAt = null);

/// <summary>
/// Atomically persists user-defined cleanup exclusions (temp file + replace) and safely returns
/// an empty list when the file is missing, unreadable, or corrupt.
/// </summary>
public sealed class CleanupExclusionStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "cleanup-exclusions.json");

    public IReadOnlyList<CleanupExclusionEntry> Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            var raw = JsonSerializer.Deserialize<List<CleanupExclusionEntry>>(File.ReadAllText(path), Options);
            if (raw is null)
            {
                return [];
            }

            return raw
                .Where(IsValidEntry)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public bool Save(IReadOnlyList<CleanupExclusionEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        string? temp = null;
        var moved = false;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(dir);
            var valid = entries.Where(IsValidEntry).ToList();
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            temp = tempPath;
            File.WriteAllText(tempPath, JsonSerializer.Serialize(valid, Options));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    moved = true;
                    return true;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (!moved && temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static bool IsValidEntry(CleanupExclusionEntry? entry) =>
        entry is not null
        && Enum.IsDefined(entry.Kind)
        && !string.IsNullOrWhiteSpace(entry.Id)
        && !string.IsNullOrWhiteSpace(entry.Pattern)
        && !entry.Pattern.Contains('\0');
}

/// <summary>
/// Pure, case-insensitive Windows exclusion matcher. Never accesses the filesystem or traverses
/// symlinks/reparse points.
/// </summary>
public static class CleanupExclusionMatcher
{
    public static bool IsExcluded(
        IReadOnlyList<CleanupExclusionEntry> entries,
        string? path,
        string? ruleId = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return false;
        }

        var normalizedPath = string.IsNullOrWhiteSpace(path) ? "" : NormalizeWindowsPath(path);
        var normalizedRuleId = string.IsNullOrWhiteSpace(ruleId) ? "" : ruleId.Trim();

        foreach (var entry in entries)
        {
            if (MatchesNormalized(entry, normalizedPath, normalizedRuleId))
            {
                return true;
            }
        }

        return false;
    }

    public static bool Matches(CleanupExclusionEntry entry, string? path, string? ruleId = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalizedPath = string.IsNullOrWhiteSpace(path) ? "" : NormalizeWindowsPath(path);
        var normalizedRuleId = string.IsNullOrWhiteSpace(ruleId) ? "" : ruleId.Trim();
        return MatchesNormalized(entry, normalizedPath, normalizedRuleId);
    }

    /// <summary>
    /// Lexically normalizes a Windows path without disk I/O or symlink traversal:
    /// converts <c>/</c> to <c>\</c>, strips <c>\\?\</c> prefixes, collapses redundant separators,
    /// resolves <c>.</c> and <c>..</c> segments, and trims trailing backslashes (except roots).
    /// </summary>
    public static string NormalizeWindowsPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0'))
        {
            return "";
        }

        var p = rawPath.Trim().Replace('/', '\\');
        if (p.Any(c => c < ' '))
        {
            return "";
        }

        var isUnc = false;
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            p = p[8..];
            isUnc = true;
        }
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            p = p[4..];
        }
        else if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            p = p[2..];
            isUnc = true;
        }

        string root;
        string rest;
        if (isUnc)
        {
            var parts = p.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return parts.Length == 1 ? @"\\" + parts[0] : "";
            }

            root = @"\\" + parts[0] + @"\" + parts[1];
            rest = parts.Length > 2 ? string.Join('\\', parts[2..]) : "";
        }
        else if (p.Length >= 2 && char.IsAsciiLetter(p[0]) && p[1] == ':')
        {
            var drive = char.ToUpperInvariant(p[0]);
            var hasRootSlash = p.Length >= 3 && p[2] == '\\';
            root = hasRootSlash ? $"{drive}:\\" : $"{drive}:";
            rest = p.Length > 2 ? p[2..].TrimStart('\\') : "";
        }
        else if (p.StartsWith('\\'))
        {
            root = @"\";
            rest = p.TrimStart('\\');
        }
        else
        {
            root = "";
            rest = p;
        }

        var stack = new List<string>();
        foreach (var segment in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0 && stack[^1] != "..")
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                else if (string.IsNullOrEmpty(root))
                {
                    stack.Add("..");
                }

                continue;
            }

            stack.Add(segment);
        }

        if (stack.Count == 0)
        {
            return root;
        }

        var joined = string.Join('\\', stack);
        if (string.IsNullOrEmpty(root))
        {
            return joined;
        }

        return root.EndsWith('\\') ? root + joined : root + @"\" + joined;
    }

    public static string NormalizeExtension(string? rawExtension)
    {
        if (string.IsNullOrWhiteSpace(rawExtension))
        {
            return "";
        }

        var ext = rawExtension.Trim();
        if (ext.IndexOfAny(['\\', '/', '\0', '*', '?']) >= 0)
        {
            return "";
        }

        ext = ext.TrimStart('.');
        if (ext.Length == 0 || ext.Contains('.'))
        {
            return "";
        }

        return "." + ext.ToLowerInvariant();
    }

    private static bool MatchesNormalized(CleanupExclusionEntry entry, string normalizedPath, string normalizedRuleId)
    {
        if (!entry.Enabled || !CleanupExclusionStore.IsValidEntry(entry))
        {
            return false;
        }

        switch (entry.Kind)
        {
            case CleanupExclusionKind.RuleId:
                return normalizedRuleId.Length > 0
                    && string.Equals(normalizedRuleId, entry.Pattern.Trim(), StringComparison.OrdinalIgnoreCase);

            case CleanupExclusionKind.ExactPath:
            {
                if (normalizedPath.Length == 0)
                {
                    return false;
                }

                var target = NormalizeWindowsPath(entry.Pattern);
                return target.Length > 0 && string.Equals(normalizedPath, target, StringComparison.OrdinalIgnoreCase);
            }

            case CleanupExclusionKind.PrefixPath:
            {
                if (normalizedPath.Length == 0)
                {
                    return false;
                }

                var prefix = NormalizeWindowsPath(entry.Pattern);
                if (prefix.Length == 0)
                {
                    return false;
                }

                if (string.Equals(normalizedPath, prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var boundary = prefix.EndsWith('\\') ? prefix : prefix + @"\";
                return normalizedPath.StartsWith(boundary, StringComparison.OrdinalIgnoreCase);
            }

            case CleanupExclusionKind.Extension:
            {
                if (normalizedPath.Length == 0)
                {
                    return false;
                }

                var want = NormalizeExtension(entry.Pattern);
                if (want.Length == 0)
                {
                    return false;
                }

                var lastSep = normalizedPath.LastIndexOf('\\');
                var fileName = lastSep >= 0 ? normalizedPath[(lastSep + 1)..] : normalizedPath;
                var dot = fileName.LastIndexOf('.');
                if (dot < 0 || dot == fileName.Length - 1)
                {
                    return false;
                }

                return string.Equals(fileName[dot..], want, StringComparison.OrdinalIgnoreCase);
            }

            case CleanupExclusionKind.GlobPattern:
            {
                if (normalizedPath.Length == 0)
                {
                    return false;
                }

                var pattern = NormalizeGlobPattern(entry.Pattern);
                if (pattern.Length == 0)
                {
                    return false;
                }

                if (!pattern.Contains('\\'))
                {
                    var lastSep = normalizedPath.LastIndexOf('\\');
                    var fileName = lastSep >= 0 ? normalizedPath[(lastSep + 1)..] : normalizedPath;
                    return MatchGlob(fileName, pattern);
                }

                return MatchGlob(normalizedPath, pattern);
            }

            default:
                return false;
        }
    }

    private static string NormalizeGlobPattern(string raw)
    {
        var p = raw.Trim().Replace('/', '\\');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            p = @"\\" + p[8..];
        }
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        // Collapse duplicate backslashes except leading UNC prefix.
        var isUnc = p.StartsWith(@"\\", StringComparison.Ordinal);
        var segments = p.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return "";
        }

        return (isUnc ? @"\\" : "") + string.Join('\\', segments);
    }

    /// <summary>
    /// Case-insensitive, non-backtracking wildcard matcher supporting <c>**</c> (cross-separator),
    /// <c>*</c> (single segment), and <c>?</c> (single non-separator character).
    /// </summary>
    private static bool MatchGlob(string text, string pattern)
    {
        var tLen = text.Length;
        var pLen = pattern.Length;
        var dp = new bool[tLen + 1, pLen + 1];
        dp[0, 0] = true;

        for (var j = 1; j <= pLen; j++)
        {
            if (pattern[j - 1] == '*')
            {
                dp[0, j] = dp[0, j - 1];
            }
            else if (pattern[j - 1] == '\\' && j >= 3 && pattern[j - 2] == '*' && pattern[j - 3] == '*')
            {
                dp[0, j] = dp[0, j - 3];
            }
        }

        for (var i = 1; i <= tLen; i++)
        {
            var tc = char.ToUpperInvariant(text[i - 1]);
            for (var j = 1; j <= pLen; j++)
            {
                var pc = pattern[j - 1];
                if (pc == '*')
                {
                    var isDoubleStar = (j >= 2 && pattern[j - 2] == '*') || (j < pLen && pattern[j] == '*');
                    var matchChar = isDoubleStar || tc != '\\';
                    dp[i, j] = dp[i, j - 1] || (matchChar && dp[i - 1, j]);
                }
                else if (pc == '?')
                {
                    dp[i, j] = tc != '\\' && dp[i - 1, j - 1];
                }
                else
                {
                    dp[i, j] = tc == char.ToUpperInvariant(pc) && dp[i - 1, j - 1];
                    if (pc == '\\' && j >= 3 && pattern[j - 2] == '*' && pattern[j - 3] == '*')
                    {
                        dp[i, j] |= dp[i, j - 3];
                    }
                }
            }
        }

        return dp[tLen, pLen];
    }
}
