namespace OpenPCManager.Core;

public enum CleanupReminderKind
{
    None,
    LowDiskSpace,
    PeriodicScan,
}

public sealed record CleanupReminderDecision(
    bool ShouldNotify,
    CleanupReminderKind Kind,
    long? FreeBytes,
    int? DaysSinceLastScan);

/// <summary>
/// Strictly read-only advisory evaluator for optional tray cleanup reminders.
/// Never initiates scanning, deletion, or recycling on its own.
/// </summary>
public static class CleanupReminderEvaluator
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);
    private const long BytesPerGiB = 1024L * 1024 * 1024;

    public static CleanupReminderDecision Evaluate(
        AppSettings settings,
        long? systemDriveFreeBytes,
        DateTimeOffset? lastScanUtc,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.CleanupReminderEnabled || !settings.ShowTrayIcon)
        {
            return new(false, CleanupReminderKind.None, systemDriveFreeBytes, null);
        }

        if (settings.LastReminderShownUtc is { } lastShown && nowUtc - lastShown < Cooldown)
        {
            return new(false, CleanupReminderKind.None, systemDriveFreeBytes, null);
        }

        var thresholdBytes = Math.Clamp(settings.LowDiskReminderThresholdGb, 5, 200) * BytesPerGiB;
        if (systemDriveFreeBytes is { } free && free >= 0 && free < thresholdBytes)
        {
            return new(true, CleanupReminderKind.LowDiskSpace, free, null);
        }

        var days = Math.Clamp(settings.PeriodicReminderDays, 0, 90);
        if (days > 0)
        {
            int? elapsed = lastScanUtc is { } last
                ? Math.Max(0, (int)Math.Floor((nowUtc - last).TotalDays))
                : null;
            if (elapsed is null || elapsed >= days)
            {
                return new(true, CleanupReminderKind.PeriodicScan, systemDriveFreeBytes, elapsed);
            }
        }

        return new(false, CleanupReminderKind.None, systemDriveFreeBytes, null);
    }
}
