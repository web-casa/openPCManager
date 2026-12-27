using System.Text.RegularExpressions;
using FluentCleaner.Models;
using FluentCleaner.Services;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>One entry of the reviewed file that this build offers, and how it is treated.</summary>
public sealed record Winapp2Choice(string Entry, string Id, Risk Risk, bool NeedsNetwork);

/// <summary>
/// Turns Winapp2 entries into scan rules. FluentCleaner reads the format; it skips whatever it
/// does not know, which could widen a rule, so an entry is taken only if every line of it is
/// understood here. Risk and the network flag are our own review, never the file's.
/// </summary>
public static partial class Winapp2Rules
{
    private static readonly string[] Tokens = ["%LocalAppData%", "%AppData%", "%UserProfile%"];

    public static IReadOnlyList<ScanRule> Read(string text, IReadOnlyList<Winapp2Choice> choices)
    {
        var entries = new Winapp2Parser().Parse(text).ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var rules = new List<ScanRule>();
        foreach (var choice in choices)
        {
            // An entry given twice is ambiguous, so it is as good as missing.
            if (entries[choice.Entry].ToList() is [var entry] && Unsupported(entry) is null)
            {
                var targets = entry.FileKeys.Select(Target).ToList();
                var excludes = ParseExcludes(entry);
                rules.Add(new(choice.Id, choice.Risk, choice.NeedsNetwork, targets, 0,
                    Excludes: excludes.Count > 0 ? excludes : null));
            }
        }

        return rules;
    }

    /// <summary>
    /// Strict whole-pack Winapp2 parser for signed rule packs. Rejects the entire pack if any
    /// section is duplicated, unreferenced, or contains any unsupported key or malformed target.
    /// </summary>
    public static bool TryReadStrict(
        string text,
        IReadOnlyList<RulePackChoice> choices,
        out IReadOnlyList<ScanRule> rules,
        out string? error)
    {
        rules = [];
        error = null;
        if (string.IsNullOrWhiteSpace(text) || choices is null || choices.Count == 0)
        {
            error = "Empty rule pack INI or choices.";
            return false;
        }

        var rawSectionCount = text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Count(l => l[0] != ';' && l[0] != '#' && l.StartsWith('[') && l.EndsWith(']'));
        if (rawSectionCount != choices.Count)
        {
            error = "INI raw section count does not match declared rule choices.";
            return false;
        }

        var parsed = new Winapp2Parser().Parse(text);
        if (parsed.Count == 0)
        {
            error = "No Winapp2 sections found.";
            return false;
        }

        var byName = new Dictionary<string, CleanerEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in parsed)
        {
            if (string.IsNullOrWhiteSpace(entry.Name) || !byName.TryAdd(entry.Name.Trim(), entry))
            {
                error = $"Duplicate section '{entry.Name}'.";
                return false;
            }

            if (Unsupported(entry) is { } badLine)
            {
                error = $"Unsupported line in '{entry.Name}': {badLine}";
                return false;
            }
        }

        if (byName.Count != choices.Count)
        {
            error = "INI section count does not match declared rule choices.";
            return false;
        }

        var built = new List<ScanRule>(choices.Count);
        foreach (var choice in choices)
        {
            if (!byName.TryGetValue(choice.Entry.Trim(), out var entry))
            {
                error = $"Missing section '{choice.Entry}'.";
                return false;
            }

            var targets = entry.FileKeys.Select(Target).ToList();
            var excludes = ParseExcludes(entry);
            built.Add(new ScanRule(
                choice.Id,
                choice.Risk,
                choice.NeedsNetwork,
                targets,
                choice.MinAgeDays,
                choice.Action,
                excludes.Count > 0 ? excludes : null));
        }

        rules = built;
        return true;
    }

    /// <summary>The first line that keeps an entry from being used, or null when all of it is understood.</summary>
    public static string? Unsupported(CleanerEntry entry)
    {
        var lines = entry.RawText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines.Skip(1))
        {
            var split = line.IndexOf('=');
            var key = split < 0 ? "" : line[..split].Trim();
            var value = split < 0 ? "" : line[(split + 1)..].Trim();
            var understood = value.Length > 0 && key switch
            {
                _ when FileKey().IsMatch(key) => IsFileKey(value),
                _ when ExcludeKey().IsMatch(key) => TryParseExcludeKey(value, out _),
                _ when Detect().IsMatch(key) => true,
                "Section" or "LangSecRef" or "Default" or "Warning" => true,
                _ => false,
            };
            if (!understood)
            {
                return line;
            }
        }

        return entry.FileKeys.Count > 0 ? null : "no FileKey";
    }

    private static List<ScanExclude> ParseExcludes(CleanerEntry entry)
    {
        var list = new List<ScanExclude>();
        var lines = entry.RawText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines.Skip(1))
        {
            var split = line.IndexOf('=');
            if (split <= 0)
            {
                continue;
            }

            var key = line[..split].Trim();
            var value = line[(split + 1)..].Trim();
            if (ExcludeKey().IsMatch(key) && TryParseExcludeKey(value, out var exclude) && exclude is not null)
            {
                list.Add(exclude);
            }
        }

        return list;
    }

    private static bool TryParseExcludeKey(string value, out ScanExclude? exclude)
    {
        exclude = null;
        var parts = value.Split('|').Select(p => p.Trim()).ToArray();
        if (parts.Length != 3)
        {
            return false;
        }

        var kind = parts[0].ToUpperInvariant();
        if (kind is not ("FILE" or "PATH"))
        {
            return false;
        }

        var root = parts[1].TrimEnd('\\');
        var pattern = parts[2];
        var folders = root.Split('\\');
        if (folders.Length < 2
            || !Tokens.Contains(folders[0], StringComparer.OrdinalIgnoreCase)
            || !ScanRules.NamesEnough(folders[1])
            || !folders.Skip(1).All(f => f.Length > 0 && f is not ("." or "..") && f.IndexOfAny(['/', ':', '%']) < 0)
            || pattern.Length == 0
            || pattern.IndexOfAny(['\\', '/', ':', '"', '<', '>', '%']) >= 0)
        {
            return false;
        }

        var normalizedPattern = string.Join(';', pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p == "*.*" ? "*" : p));
        if (normalizedPattern.Length == 0)
        {
            return false;
        }

        exclude = new ScanExclude(root, normalizedPattern, IsPath: kind == "PATH");
        return true;
    }

    // path|patterns or path|patterns|flag, below one of the current user's folders.
    private static bool IsFileKey(string value)
    {
        var parts = value.Split('|').Select(p => p.Trim()).ToArray();
        if (parts.Length is < 2 or > 3 || (parts.Length == 3 && parts[2].ToUpperInvariant() is not ("RECURSE" or "REMOVESELF")))
        {
            return false;
        }

        var folders = parts[0].Split('\\');
        return folders.Length >= 2
            && Tokens.Contains(folders[0], StringComparer.OrdinalIgnoreCase)
            && ScanRules.NamesEnough(folders[1])
            && folders.Skip(1).All(f => f.Length > 0 && f is not ("." or "..") && f.IndexOfAny(['/', ':', '%']) < 0)
            // A flag in the pattern's place would be read as a file name by anyone but FluentCleaner.
            && parts[1].Length > 0
            && parts[1].ToUpperInvariant() is not ("RECURSE" or "REMOVESELF")
            && parts[1].IndexOfAny(['\\', '/', ':', '"', '<', '>', '%']) < 0;
    }

    // "*.*" means every file in Windows, also one without a dot; the scanner matches the text.
    private static ScanTarget Target(FileKeyEntry key) => new(
        key.Path,
        string.Join(';', key.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p == "*.*" ? "*" : p)),
        key.Flag != FileKeyFlag.None);

    [GeneratedRegex(@"^FileKey\d+$")]
    private static partial Regex FileKey();

    [GeneratedRegex(@"^ExcludeKey\d+$")]
    private static partial Regex ExcludeKey();

    [GeneratedRegex(@"^Detect(File)?\d*$")]
    private static partial Regex Detect();
}
