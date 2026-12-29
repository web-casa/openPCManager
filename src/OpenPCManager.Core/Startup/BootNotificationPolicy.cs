namespace OpenPCManager.Core.Startup;

public sealed record BootNotificationDecision(
    bool ShouldNotify,
    string? BootInstanceKey,
    int DurationMs,
    int? DeltaVsPriorAvgMs);

/// <summary>
/// Pure policy deciding whether to show a one-time boot duration tray notification
/// for the most recent boot record.
/// </summary>
public static class BootNotificationPolicy
{
    public static readonly TimeSpan MaxBootAge = TimeSpan.FromHours(6);
    public static readonly TimeSpan MaxClockSkewAhead = TimeSpan.FromMinutes(5);

    public static BootNotificationDecision Evaluate(
        bool enabled,
        bool trayAvailable,
        BootTimeSnapshot? snapshot,
        string? lastNotifiedKey,
        DateTimeOffset nowUtc)
    {
        if (!enabled || !trayAvailable || snapshot is null || snapshot.RecentBoots.Count == 0)
        {
            return new(false, null, 0, null);
        }

        var latest = snapshot.RecentBoots
            .OrderByDescending(static b => b.BootStartUtc)
            .First();

        if (latest.DurationMs <= 0
            || string.IsNullOrWhiteSpace(latest.BootInstanceKey)
            || string.Equals(latest.BootInstanceKey, lastNotifiedKey, StringComparison.Ordinal))
        {
            return new(false, null, 0, null);
        }

        var age = nowUtc - latest.BootStartUtc;
        if (age > MaxBootAge || age < -MaxClockSkewAhead)
        {
            return new(false, null, 0, null);
        }

        return new(true, latest.BootInstanceKey, latest.DurationMs, snapshot.Trend?.DeltaVsPriorAvgMs);
    }
}
