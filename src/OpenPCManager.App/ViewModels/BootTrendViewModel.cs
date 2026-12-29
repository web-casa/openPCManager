using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.App.ViewModels;

public sealed record BootRecordRow(
    string TimeText,
    string KindLabel,
    Tone KindTone,
    string DurationText,
    string MetricLabel,
    bool HasPhaseBreakdown,
    double MainPathShare,
    double PostBootShare,
    double TotalShare,
    string PhaseDetailText);

public sealed record BootSlowAppRow(
    string DisplayName,
    string FileName,
    string TotalTimeText,
    string DegradationText);

/// <summary>Sub-ViewModel for the read-only Boot Time History &amp; Trend tab inside <c>StartupViewModel</c>.</summary>
public sealed partial class BootTrendViewModel : ObservableObject
{
    private readonly BootHistorySession _session;
    private readonly SynchronizationContext? _uiContext;
    private readonly Action _openStartupItems;
    private bool _initialLoadStarted;
    private bool _detached;

    public BootTrendViewModel(BootHistorySession session, Action openStartupItems)
    {
        _session = session;
        _uiContext = SynchronizationContext.Current;
        _openStartupItems = openStartupItems;
        _session.Changed += OnSessionChanged;
        ApplyState();
    }

    public ObservableCollection<BootRecordRow> BootRows { get; } = [];

    public ObservableCollection<BootSlowAppRow> SlowApps { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial bool HasData { get; private set; }

    public bool ShowEmptyState => !IsLoading && !HasData;

    [ObservableProperty]
    public partial bool HasSlowApps { get; private set; }

    [ObservableProperty]
    public partial bool ShowAccessDeniedNote { get; private set; }

    [ObservableProperty]
    public partial bool HasDeltaChip { get; private set; }

    [ObservableProperty]
    public partial string LatestDurationText { get; private set; } = "—";

    [ObservableProperty]
    public partial string DeltaChipText { get; private set; } = "";

    [ObservableProperty]
    public partial Tone DeltaTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string AverageText { get; private set; } = "—";

    [ObservableProperty]
    public partial string FirmwarePostText { get; private set; } = "—";

    [ObservableProperty]
    public partial string FastStartupText { get; private set; } = "—";

    [ObservableProperty]
    public partial string SourceBadgeText { get; private set; } = "";

    [ObservableProperty]
    public partial Tone SourceTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string MetricCaptionText { get; private set; } = "";

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<double> SparklineValues { get; private set; } = [];

    [ObservableProperty]
    public partial string SampleRangeText { get; private set; } = "";

    [ObservableProperty]
    public partial string? LatestCompactText { get; private set; }

    public Task EnsureLoadedAsync()
    {
        if (_initialLoadStarted || _session.Phase is BootSessionPhase.Loading or BootSessionPhase.Ready)
        {
            return Task.CompletedTask;
        }

        _initialLoadStarted = true;
        return _session.RefreshAsync();
    }

    [RelayCommand]
    public Task RefreshAsync()
    {
        _initialLoadStarted = true;
        return _session.RefreshAsync();
    }

    [RelayCommand]
    private void OpenStartupItems() => _openStartupItems();

    /// <summary>Compact read-only summary for the Diagnostic Wizard without triggering a scan.</summary>
    public (string Status, string Detail) GetDiagnosticSummary()
    {
        var snap = _session.Snapshot;
        if (snap is null)
        {
            return ("NotScanned", "");
        }

        if (snap.Trend is { } trend)
        {
            var metricName = MetricLabel(trend.MetricKind);
            var delta = trend.DeltaVsPriorAvgMs is { } d
                ? (d >= 0 ? $"+{FormatSeconds(d)}" : $"-{FormatSeconds(-d)}")
                : "";
            var detail = delta.Length > 0
                ? $"{FormatSeconds(trend.LatestMs)} ({metricName}, {delta})"
                : $"{FormatSeconds(trend.LatestMs)} ({metricName})";
            return (snap.Source == BootTelemetrySource.DiagnosticsPerformance ? "Available" : "Partial", detail);
        }

        if (snap.DiagnosticsChannel.Status == BootChannelStatus.AccessDenied)
        {
            return ("AccessDenied", "");
        }

        return ("Unavailable", snap.UnavailableReason ?? "");
    }

    public void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _session.Changed -= OnSessionChanged;
    }

    private void OnSessionChanged()
    {
        if (_detached)
        {
            return;
        }

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(_ =>
            {
                if (!_detached)
                {
                    ApplyState();
                }
            }, null);
        }
        else
        {
            ApplyState();
        }
    }

    private void ApplyState()
    {
        IsLoading = _session.Phase == BootSessionPhase.Loading;
        var snap = _session.Snapshot;
        if (snap is null)
        {
            HasData = false;
            HasSlowApps = false;
            ShowAccessDeniedNote = false;
            StatusMessage = IsLoading ? Loc.Get("Boot_Loading")
                : _session.Phase == BootSessionPhase.Failed ? (_session.ErrorMessage ?? Loc.Get("Boot_EmptyDesc"))
                : Loc.Get("Boot_EmptyDesc");
            return;
        }

        ShowAccessDeniedNote = snap.DiagnosticsChannel.Status == BootChannelStatus.AccessDenied;
        FastStartupText = snap.FastStartupConfigured switch
        {
            true => Loc.Get("Boot_FastStartup_On"),
            false => Loc.Get("Boot_FastStartup_Off"),
            null => Loc.Get("Boot_Unknown"),
        };
        FirmwarePostText = snap.LastReportedFirmwarePostMs is { } fw and > 0
            ? FormatSeconds((int)Math.Min(fw, int.MaxValue))
            : Loc.Get("Boot_Unknown");

        (SourceBadgeText, SourceTone) = snap.Source switch
        {
            BootTelemetrySource.DiagnosticsPerformance => (Loc.Get("Boot_Source_Diag"), Tone.Good),
            BootTelemetrySource.SystemEventEstimate => (Loc.Get("Boot_Source_Estimate"), Tone.Warn),
            _ => (Loc.Get("Boot_Source_Unavailable"), Tone.Neutral),
        };

        var boots = snap.RecentBoots;
        HasData = boots.Count > 0;
        if (!HasData)
        {
            BootRows.Clear();
            SlowApps.Clear();
            HasSlowApps = false;
            SparklineValues = [];
            LatestDurationText = "—";
            LatestCompactText = null;
            AverageText = "—";
            HasDeltaChip = false;
            DeltaChipText = "";
            SampleRangeText = "";
            MetricCaptionText = "";
            StatusMessage = ShowAccessDeniedNote ? Loc.Get("Boot_AccessDeniedDesc") : Loc.Get("Boot_EmptyDesc");
            return;
        }

        if (snap.Trend is { } trend)
        {
            LatestDurationText = FormatSeconds(trend.LatestMs);
            LatestCompactText = LatestDurationText;
            AverageText = trend.AveragePriorMs is { } avg ? FormatSeconds(avg) : "—";
            if (trend.DeltaVsPriorAvgMs is { } delta)
            {
                HasDeltaChip = true;
                var sign = delta > 0 ? "+" : delta < 0 ? "-" : "";
                DeltaChipText = Loc.Format("Boot_DeltaVsAvg", $"{sign}{FormatSeconds(Math.Abs(delta))}");
                DeltaTone = delta > 3000 ? Tone.Warn : delta < -1500 ? Tone.Good : Tone.Neutral;
            }
            else
            {
                HasDeltaChip = false;
                DeltaChipText = "";
                DeltaTone = Tone.Neutral;
            }

            MetricCaptionText = trend.BootKind == BootKind.Unknown
                ? MetricLabel(trend.MetricKind)
                : $"{MetricLabel(trend.MetricKind)} · {KindLabel(trend.BootKind)}";
            var comparable = boots
                .Where(r => r.MetricKind == trend.MetricKind && r.Kind == trend.BootKind && r.DurationMs > 0)
                .OrderBy(r => r.BootStartUtc)
                .TakeLast(30)
                .ToList();
            SparklineValues = comparable.Select(r => Math.Round(r.DurationMs / 1000.0, 2)).ToList();
            SampleRangeText = FormatSampleCount(comparable.Count);
        }
        else
        {
            var latest = boots[^1];
            LatestDurationText = FormatSeconds(latest.DurationMs);
            LatestCompactText = LatestDurationText;
            AverageText = "—";
            HasDeltaChip = false;
            DeltaChipText = "";
            MetricCaptionText = MetricLabel(latest.MetricKind);
            SparklineValues = boots.Select(r => Math.Round(r.DurationMs / 1000.0, 2)).ToList();
            SampleRangeText = FormatSampleCount(boots.Count);
        }

        var maxDuration = Math.Max(1, boots.Max(b => b.DurationMs));
        BootRows.Clear();
        foreach (var b in boots.OrderByDescending(x => x.BootStartUtc).Take(20))
        {
            var hasPhases = b.MetricKind == BootMetricKind.DiagnosticsBootDuration
                && b.MainPathMs is > 0 && b.PostBootMs is >= 0;
            var mainShare = hasPhases ? Math.Clamp((double)b.MainPathMs!.Value / maxDuration, 0, 1) : 0;
            var postShare = hasPhases ? Math.Clamp((double)b.PostBootMs!.Value / maxDuration, 0, 1 - mainShare) : 0;
            var totalShare = Math.Clamp((double)b.DurationMs / maxDuration, 0, 1);
            var phaseDetail = hasPhases
                ? Loc.Format("Boot_PhaseDetail", FormatSeconds(b.MainPathMs!.Value), FormatSeconds(b.PostBootMs!.Value))
                : MetricLabel(b.MetricKind);

            BootRows.Add(new BootRecordRow(
                TimeText: b.BootStartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                KindLabel: KindLabel(b.Kind),
                KindTone: b.Kind switch
                {
                    BootKind.ColdBoot => Tone.Brand,
                    BootKind.FastStartup => Tone.Good,
                    BootKind.HibernateResume => Tone.Warn,
                    _ => Tone.Neutral,
                },
                DurationText: FormatSeconds(b.DurationMs),
                MetricLabel: MetricLabel(b.MetricKind),
                HasPhaseBreakdown: hasPhases,
                MainPathShare: mainShare,
                PostBootShare: postShare,
                TotalShare: totalShare,
                PhaseDetailText: phaseDetail));
        }

        SlowApps.Clear();
        foreach (var item in snap.SlowApps.Take(10))
        {
            SlowApps.Add(new BootSlowAppRow(
                DisplayName: item.DisplayName,
                FileName: item.FileName,
                TotalTimeText: FormatSeconds(item.TotalTimeMs),
                DegradationText: "+" + FormatSeconds(item.DegradationTimeMs)));
        }

        HasSlowApps = SlowApps.Count > 0;
        StatusMessage = "";
    }

    private static string FormatSampleCount(int count) =>
        count == 1 ? Loc.Get("Boot_SampleCountOne") : Loc.Format("Boot_SampleCount", count);

    private static string FormatSeconds(int ms) => $"{ms / 1000.0:0.0} s";

    private static string MetricLabel(BootMetricKind kind) => kind switch
    {
        BootMetricKind.DiagnosticsBootDuration => Loc.Get("Boot_Metric_Diag"),
        BootMetricKind.SystemToShell => Loc.Get("Boot_Metric_Shell"),
        BootMetricKind.SystemToEventLogReady => Loc.Get("Boot_Metric_EventLog"),
        _ => Loc.Get("Boot_Unknown"),
    };

    private static string KindLabel(BootKind kind) => kind switch
    {
        BootKind.ColdBoot => Loc.Get("Boot_Kind_Cold"),
        BootKind.FastStartup => Loc.Get("Boot_Kind_Fast"),
        BootKind.HibernateResume => Loc.Get("Boot_Kind_Hibernate"),
        _ => Loc.Get("Boot_Unknown"),
    };
}
