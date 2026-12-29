using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Scan;

using OpenPCManager.Core.Theming;

namespace OpenPCManager.Core;

/// <summary>Options controlling what is included and redacted when building a portable config bundle.</summary>
public sealed record ConfigExportOptions(
    bool IncludeHistory = true,
    bool RedactPaths = true);

/// <summary>
/// Portable subset of <see cref="DesktopMonitorSettings"/>.
/// Screen coordinates (<c>Left</c>/<c>Top</c>) are machine-specific and intentionally omitted.
/// </summary>
public sealed record ExportedDesktopMonitorSettings(
    bool Enabled = false,
    bool TopMost = false,
    double Opacity = DesktopMonitorSettings.DefaultOpacity,
    DesktopMonitorEdge AutoHideEdge = DesktopMonitorEdge.None,
    bool ShowCpu = true,
    bool ShowRam = true,
    bool ShowNet = true,
    bool ShowTemp = true,
    DesktopMonitorMode Mode = DesktopMonitorMode.Memory)
{
    public static ExportedDesktopMonitorSettings FromSettings(DesktopMonitorSettings? source)
    {
        var safe = (source ?? new DesktopMonitorSettings()).Sanitize();
        return new ExportedDesktopMonitorSettings(
            Enabled: safe.Enabled,
            TopMost: safe.TopMost,
            Opacity: safe.Opacity,
            AutoHideEdge: safe.AutoHideEdge,
            ShowCpu: safe.ShowCpu,
            ShowRam: safe.ShowRam,
            ShowNet: safe.ShowNet,
            ShowTemp: safe.ShowTemp,
            Mode: safe.Mode);
    }

    public DesktopMonitorSettings ApplyTo(DesktopMonitorSettings? existing)
    {
        var target = existing ?? new DesktopMonitorSettings();
        target.Enabled = Enabled;
        target.TopMost = TopMost;
        target.Opacity = Opacity;
        target.AutoHideEdge = AutoHideEdge;
        target.ShowCpu = ShowCpu;
        target.ShowRam = ShowRam;
        target.ShowNet = ShowNet;
        target.ShowTemp = ShowTemp;
        target.Mode = Mode;
        return target.Sanitize();
    }
}

/// <summary>
/// Portable, sanitized snapshot of <see cref="AppSettings"/>.
/// Machine-specific state such as <c>LastReminderShownUtc</c> and widget window coordinates are stripped.
/// </summary>
public sealed record ExportedSettings(
    ShellMode? Shell = null,
    AppTheme Theme = AppTheme.System,
    bool LargeText = false,
    bool Effects = true,
    string? Language = null,
    bool ShowTrayIcon = true,
    bool MinimizeToTray = false,
    bool PopupMonitorEnabled = true,
    bool PopupBlockingEnabled = true,
    bool AllowOnlineRuleCheck = false,
    bool CleanupReminderEnabled = false,
    int LowDiskReminderThresholdGb = 20,
    int PeriodicReminderDays = 14,
    ExportedDesktopMonitorSettings? DesktopMonitor = null,
    string? ThemeStyle = null,
    bool BootTimeNotificationEnabled = false)
{
    public const int PortableFieldCount = 24;

    public static ExportedSettings FromAppSettings(AppSettings source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var safe = new AppSettings
        {
            Shell = source.Shell,
            Theme = source.Theme,
            ThemeStyle = source.ThemeStyle,
            LargeText = source.LargeText,
            Effects = source.Effects,
            Language = source.Language,
            ShowTrayIcon = source.ShowTrayIcon,
            MinimizeToTray = source.MinimizeToTray,
            PopupMonitorEnabled = source.PopupMonitorEnabled,
            PopupBlockingEnabled = source.PopupBlockingEnabled,
            AllowOnlineRuleCheck = source.AllowOnlineRuleCheck,
            CleanupReminderEnabled = source.CleanupReminderEnabled,
            LowDiskReminderThresholdGb = source.LowDiskReminderThresholdGb,
            PeriodicReminderDays = source.PeriodicReminderDays,
            BootTimeNotificationEnabled = source.BootTimeNotificationEnabled,
            DesktopMonitor = ExportedDesktopMonitorSettings.FromSettings(source.DesktopMonitor).ApplyTo(null),
        }.Sanitize();

        return new ExportedSettings(
            Shell: safe.Shell,
            Theme: safe.Theme,
            LargeText: safe.LargeText,
            Effects: safe.Effects,
            Language: safe.Language,
            ShowTrayIcon: safe.ShowTrayIcon,
            MinimizeToTray: safe.MinimizeToTray,
            PopupMonitorEnabled: safe.PopupMonitorEnabled,
            PopupBlockingEnabled: safe.PopupBlockingEnabled,
            AllowOnlineRuleCheck: safe.AllowOnlineRuleCheck,
            CleanupReminderEnabled: safe.CleanupReminderEnabled,
            LowDiskReminderThresholdGb: safe.LowDiskReminderThresholdGb,
            PeriodicReminderDays: safe.PeriodicReminderDays,
            DesktopMonitor: ExportedDesktopMonitorSettings.FromSettings(safe.DesktopMonitor),
            ThemeStyle: safe.ThemeStyle,
            BootTimeNotificationEnabled: safe.BootTimeNotificationEnabled);
    }

    /// <summary>Applies portable settings onto <paramref name="target"/> while preserving machine-local state.</summary>
    public int ApplyTo(AppSettings target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Shell = Shell;
        target.Theme = Theme;
        target.ThemeStyle = ThemeStyleRegistry.IsValidId(ThemeStyle) ? ThemeStyle! : ThemeStyleRegistry.DefaultId;
        target.LargeText = LargeText;
        target.Effects = Effects;
        target.Language = Language;
        target.ShowTrayIcon = ShowTrayIcon;
        target.MinimizeToTray = MinimizeToTray;
        target.PopupMonitorEnabled = PopupMonitorEnabled;
        target.PopupBlockingEnabled = PopupBlockingEnabled;
        target.AllowOnlineRuleCheck = AllowOnlineRuleCheck;
        target.CleanupReminderEnabled = CleanupReminderEnabled;
        target.LowDiskReminderThresholdGb = LowDiskReminderThresholdGb;
        target.PeriodicReminderDays = PeriodicReminderDays;
        target.BootTimeNotificationEnabled = BootTimeNotificationEnabled;
        target.DesktopMonitor = (DesktopMonitor ?? new ExportedDesktopMonitorSettings()).ApplyTo(target.DesktopMonitor);
        target.Sanitize();
        return PortableFieldCount;
    }
}

/// <summary>Portable popup-blocking rule definition without machine-local hit counters.</summary>
public sealed record PopupRuleExportEntry(
    string Id,
    string ImageName,
    string ExecutablePath,
    string? WindowClass,
    bool Enabled,
    DateTimeOffset? CreatedAt = null);

/// <summary>Versioned portable configuration bundle for export/import across machines.</summary>
public sealed record ConfigBundle(
    int SchemaVersion,
    DateTimeOffset ExportedAtUtc,
    string AppVersion,
    ExportedSettings Settings,
    IReadOnlyList<PopupRuleExportEntry> PopupRules,
    IReadOnlyList<CleanupExclusionEntry> CleanupExclusions,
    IReadOnlyList<HardwareHistorySample>? HardwareHistory = null)
{
    public const int CurrentSchemaVersion = 1;
}

/// <summary>Result of validating and parsing an imported JSON configuration bundle.</summary>
public sealed record ConfigParseResult(
    bool Succeeded,
    ConfigBundle? Bundle,
    IReadOnlyList<string> Warnings,
    string? Error = null);

/// <summary>Summary returned after applying a validated <see cref="ConfigBundle"/> to in-memory targets.</summary>
public sealed record ConfigImportResult(
    bool Succeeded,
    int AppliedSettingsCount,
    int ImportedRulesCount,
    int ImportedExclusionsCount,
    int ImportedHistoryCount,
    IReadOnlyList<string> Warnings,
    string? Error = null);
