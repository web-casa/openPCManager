using System.Text.Json;
using System.Text.Json.Serialization;

using OpenPCManager.Core.Theming;

namespace OpenPCManager.Core;

public enum ShellMode { Simple, Classic }

public enum AppTheme { System, Light, Dark }

public sealed class AppSettings
{
    /// <summary>Null until the user picks an interface on first launch.</summary>
    public ShellMode? Shell { get; set; }

    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>Theme style pack identifier (built-in or external folder name under themes/).</summary>
    public string ThemeStyle { get; set; } = ThemeStyleRegistry.DefaultId;

    /// <summary>Larger text in the classic interface.</summary>
    public bool LargeText { get; set; }

    /// <summary>Animations and the frosted glass behind dialogs. Windows accessibility settings still win.</summary>
    public bool Effects { get; set; } = true;

    /// <summary>Culture name, or null to follow Windows.</summary>
    public string? Language { get; set; }

    /// <summary>Whether to display the system tray icon and quick panel.</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>When closing the main window, hide to tray instead of exiting. Off by default.</summary>
    public bool MinimizeToTray { get; set; } = false;

    /// <summary>Whether the popup guard listens for newly shown popup windows.</summary>
    public bool PopupMonitorEnabled { get; set; } = true;

    /// <summary>Whether approved popup-blocking rules actively close matching popups.</summary>
    public bool PopupBlockingEnabled { get; set; } = true;

    /// <summary>Whether manual online rule-pack update checks are allowed. Off (offline-only) by default.</summary>
    public bool AllowOnlineRuleCheck { get; set; } = false;

    /// <summary>Whether optional multi-engine antivirus enhancement is enabled. Off (Defender-only) by default.</summary>
    public bool MultiEngineScanEnabled { get; set; } = false;

    /// <summary>Whether manual online app release update checks are allowed. Off (offline-only) by default.</summary>
    public bool AllowOnlineUpdateCheck { get; set; } = false;

    /// <summary>Optional local path to a user-provided YARA-X rules file or folder. Null by default.</summary>
    public string? YaraXRulesPath { get; set; }

    /// <summary>Whether optional read-only tray reminders for low disk space or periodic scans are enabled. Off by default.</summary>
    public bool CleanupReminderEnabled { get; set; } = false;

    /// <summary>System-drive free space threshold (GiB) that triggers a read-only reminder when reminders are enabled.</summary>
    public int LowDiskReminderThresholdGb { get; set; } = 20;

    /// <summary>Days between periodic read-only scan reminders (0 disables periodic reminders).</summary>
    public int PeriodicReminderDays { get; set; } = 14;

    /// <summary>UTC timestamp of the last tray cleanup reminder notification (24h cooldown).</summary>
    public DateTimeOffset? LastReminderShownUtc { get; set; }

    /// <summary>Whether to show a one-time boot duration tray notification after startup. Off by default.</summary>
    public bool BootTimeNotificationEnabled { get; set; } = false;

    /// <summary>Machine-local instance key of the most recent boot notification already shown.</summary>
    public string? LastBootNotifiedKey { get; set; }

    /// <summary>Optional floating desktop status monitor widget. Off by default.</summary>
    public DesktopMonitorSettings DesktopMonitor { get; set; } = new();

    public static IReadOnlyList<string> Languages { get; } = ["en", "zh-Hans", "zh-Hant", "de", PseudoText.Code];

    /// <summary>Drops values this version does not understand, keeping the rest.</summary>
    public AppSettings Sanitize()
    {
        if (Shell is { } shell && !Enum.IsDefined(shell)) Shell = null;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!ThemeStyleRegistry.IsValidId(ThemeStyle)) ThemeStyle = ThemeStyleRegistry.DefaultId;
        if (Language is not null && !Languages.Contains(Language)) Language = null;
        LowDiskReminderThresholdGb = Math.Clamp(LowDiskReminderThresholdGb, 5, 200);
        PeriodicReminderDays = Math.Clamp(PeriodicReminderDays, 0, 90);
        DesktopMonitor = (DesktopMonitor ?? new DesktopMonitorSettings()).Sanitize();
        return this;
    }
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "settings.json");

    /// <summary>A missing, unreadable or corrupt file yields defaults instead of a crash.</summary>
    public AppSettings Load()
    {
        try
        {
            return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new()).Sanitize();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    /// <summary>Returns false when the settings could not be written.</summary>
    /// <remarks>Virus scanners, indexers and other readers can hold the file for a moment, so a
    /// refused replace is retried for about half a second before it counts as a failure.</remarks>
    public bool Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temp, path, overwrite: true);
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
    }
}
