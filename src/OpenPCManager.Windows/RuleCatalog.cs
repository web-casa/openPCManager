using FluentCleaner.Services;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Windows;

/// <summary>
/// Every rule this build scans with: the ones written for this project and the Winapp2 entries
/// that were read one by one. Entries not listed here are never used.
/// </summary>
public static class RuleCatalog
{
    /// <summary>What was looked at for each entry is in docs/rules.md.</summary>
    public static IReadOnlyList<Winapp2Choice> Choices { get; } =
    [
        new("Microsoft DirectX Shader Cache", "windows.shadercache", Risk.Low, false),
        new("NVIDIA Shader Cache", "gpu.nvidia.cache", Risk.Low, false),
        new("Mozilla Firefox Caches", "browser.firefox.cache", Risk.Low, false),
        new("Discord", "app.discord.cache", Risk.Low, false),
        new("Slack", "app.slack.cache", Risk.Low, false),
        new("Microsoft Teams (new)", "app.teams.cache", Risk.Review, false),
        new("Tencent WeChat", "app.wechat.logs", Risk.Low, false),
        new("Tencent WeChat Work", "app.wxwork.logs", Risk.Low, false),
        new("Microsoft VS Code", "dev.vscode.cache", Risk.Review, false),
        new("Cursor Cache", "dev.cursor.cache", Risk.Review, false),
        new("JetBrains IDE Logs", "dev.jetbrains.logs", Risk.Low, false),
        new("pip Cache", "dev.pip.cache", Risk.Review, true),
        new("Yarn Cache", "dev.yarn.cache", Risk.Review, true),
        new("pnpm Store", "dev.pnpm.store", Risk.Review, true),
        new("Cargo Download Cache", "dev.cargo.cache", Risk.Review, true),
        new("Go Build Cache", "dev.go.cache", Risk.Review, false),
        new("Electron Download Cache", "dev.electron.cache", Risk.Review, true),
        new("Bun Cache", "dev.bun.cache", Risk.Review, true),
        new("Deno Cache", "dev.deno.cache", Risk.Review, true),
    ];

    /// <summary>The reviewed entries, as shipped inside this assembly.</summary>
    public static string ReviewedText()
    {
        using var stream = typeof(RuleCatalog).Assembly.GetManifestResourceStream("winapp2-reviewed.ini")
            ?? throw new InvalidOperationException("The reviewed rules are missing from the build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static readonly Lazy<IReadOnlyList<Winapp2Rule>> Imported = new(() => Winapp2Rules.Read(ReviewedText(), Choices));

    private static readonly Lazy<IReadOnlyList<ScanRule>> Everything =
        new(() => [.. ScanRules.Default, .. Imported.Value.Select(r => r.Rule)]);

    /// <summary>All rules, installed or not: what a stored scan is checked against.</summary>
    public static IReadOnlyList<ScanRule> All => Everything.Value;

    /// <summary>
    /// For one scan of this PC: leaves out entries whose program is not found. It reads the
    /// registry and looks for files. Make a new one for each scan, as it remembers what it saw.
    /// </summary>
    public static Func<ScanRule, bool> InstalledOnThisPc()
    {
        var detection = new DetectionService();
        var entries = Imported.Value.ToDictionary(r => r.Rule.Id, r => r.Entry);
        return rule => !entries.TryGetValue(rule.Id, out var entry) || detection.IsInstalled(entry);
    }
}
