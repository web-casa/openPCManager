using System.Text.RegularExpressions;
using FluentCleaner.Models;
using FluentCleaner.Services;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>One entry of the reviewed file that this build offers, and how it is treated.</summary>
public sealed record Winapp2Choice(string Entry, string Id, Risk Risk, bool NeedsNetwork);

/// <summary>An entry ready to scan, with what tells whether its program is installed.</summary>
public sealed record Winapp2Rule(ScanRule Rule, CleanerEntry Entry);

/// <summary>
/// Turns Winapp2 entries into scan rules. FluentCleaner reads the format; it skips whatever it
/// does not know, which could widen a rule, so an entry is taken only if every line of it is
/// understood here. Risk and the network flag are our own review, never the file's.
/// </summary>
public static partial class Winapp2Rules
{
    private static readonly string[] Tokens = ["%LocalAppData%", "%AppData%", "%UserProfile%"];

    public static IReadOnlyList<Winapp2Rule> Read(string text, IReadOnlyList<Winapp2Choice> choices)
    {
        var entries = new Winapp2Parser().Parse(text).ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var rules = new List<Winapp2Rule>();
        foreach (var choice in choices)
        {
            // An entry given twice is ambiguous, so it is as good as missing.
            if (entries[choice.Entry].ToList() is [var entry] && Unsupported(entry) is null)
            {
                var targets = entry.FileKeys.Select(Target).ToList();
                rules.Add(new(new ScanRule(choice.Id, choice.Risk, choice.NeedsNetwork, targets, 0), entry));
            }
        }

        return rules;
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

    [GeneratedRegex(@"^Detect(File)?\d*$")]
    private static partial Regex Detect();
}
