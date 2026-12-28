using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core.Popups;

namespace OpenPCManager.App.ViewModels;

public sealed record PopupEventRow(
    string Id,
    string AppName,
    string SubtitlePath,
    string WindowTitle,
    string WindowClass,
    string SizeText,
    string TimeText,
    string ActionLabel,
    Tone ActionTone,
    string ConfidenceLabel,
    Tone ConfidenceTone,
    string SignalsText,
    bool CanBlock,
    bool IsCovered,
    PopupRuleChangeRequest? Request);

public sealed record PopupRuleRow(
    string RuleId,
    string AppName,
    string ExecutablePath,
    string ScopeText,
    string BlockedCountText,
    PopupRuleChangeRequest Request);

/// <summary>ViewModel for the Popup Guard page (observer + user-approved process-level blocking).</summary>
public sealed partial class PopupsViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly PopupEngine? _engine;
    private readonly IPopupMonitor? _monitor;
    private readonly Func<bool>? _getMonitorSetting;
    private readonly Action<bool>? _setMonitorSetting;
    private readonly Func<bool>? _getBlockingSetting;
    private readonly Action<bool>? _setBlockingSetting;
    private readonly Func<CancellationToken, Task<(PickedWindowInfo? Info, WindowPickerDecision? Decision)>>? _pickWindowAfterDelay;

    public PopupsViewModel(
        OverlayViewModel overlay,
        PopupEngine? engine = null,
        IPopupMonitor? monitor = null,
        Func<bool>? getMonitorSetting = null,
        Action<bool>? setMonitorSetting = null,
        Func<bool>? getBlockingSetting = null,
        Action<bool>? setBlockingSetting = null,
        Func<CancellationToken, Task<(PickedWindowInfo? Info, WindowPickerDecision? Decision)>>? pickWindowAfterDelay = null)
    {
        _overlay = overlay;
        _engine = engine;
        _monitor = monitor;
        _getMonitorSetting = getMonitorSetting;
        _setMonitorSetting = setMonitorSetting;
        _getBlockingSetting = getBlockingSetting;
        _setBlockingSetting = setBlockingSetting;
        _pickWindowAfterDelay = pickWindowAfterDelay;
        Refresh();
    }

    public bool CanPickWindow => _pickWindowAfterDelay is not null && _engine is not null;

    [ObservableProperty]
    public partial bool IsPickingWindow { get; private set; }

    [ObservableProperty]
    public partial string PickerStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasPickerStatus { get; private set; }

    [RelayCommand(CanExecute = nameof(CanPickWindow))]
    private async Task PickWindowAsync()
    {
        if (_pickWindowAfterDelay is null || _engine is null || IsPickingWindow)
        {
            return;
        }

        IsPickingWindow = true;
        PickerStatusText = Loc.Get("Popups_PickerCountdown");
        HasPickerStatus = true;
        try
        {
            var (info, decision) = await _pickWindowAfterDelay(CancellationToken.None);
            if (info is null || decision is null)
            {
                PickerStatusText = Loc.Get("Popups_PickerNone");
                return;
            }

            if (!decision.Allowed)
            {
                PickerStatusText = Loc.Format("Popups_PickerRefused", info.ProcessName, Loc.Get("Popups_PickerReason_" + decision.Reason));
                return;
            }

            PickerStatusText = Loc.Format("Popups_PickerPicked", info.ProcessName, info.WindowClass);
            if (!string.IsNullOrWhiteSpace(info.ExecutablePath))
            {
                var ruleId = PopupPolicy.MakeRuleId(info.ExecutablePath, info.WindowClass);
                var req = new PopupRuleChangeRequest(
                    PopupRuleChangeKind.Add,
                    ruleId,
                    info.ProcessName,
                    info.ExecutablePath,
                    string.IsNullOrWhiteSpace(info.WindowClass) ? null : info.WindowClass);
                _overlay.RequestPopupRuleChange(req, info.ProcessName, approved => _engine.ApplyRuleChange(approved), Refresh);
            }
        }
        finally
        {
            IsPickingWindow = false;
        }
    }

    public bool IsReal => _engine is not null;
    public bool CanScanNow => _engine is not null && _monitor is not null;

    public bool IsMonitoring
    {
        get => _monitor is not null ? _monitor.IsRunning : (_getMonitorSetting?.Invoke() ?? false);
        set
        {
            if (_monitor is null && _setMonitorSetting is null)
            {
                return;
            }

            if (value == IsMonitoring)
            {
                return;
            }

            if (_monitor is not null)
            {
                var actual = value ? _monitor.Start() : false;
                if (!value)
                {
                    _monitor.Stop();
                }

                _setMonitorSetting?.Invoke(actual);
            }
            else
            {
                _setMonitorSetting?.Invoke(value);
            }

            OnPropertyChanged();
        }
    }

    public bool BlockingEnabled
    {
        get => _getBlockingSetting?.Invoke() ?? _engine?.BlockingEnabled ?? true;
        set
        {
            if (_engine is null && _setBlockingSetting is null)
            {
                return;
            }

            if (value == BlockingEnabled)
            {
                return;
            }

            _setBlockingSetting?.Invoke(value);
            if (_engine is not null)
            {
                _engine.BlockingEnabled = value;
            }

            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    public partial int RecordedCount { get; private set; }

    [ObservableProperty]
    public partial int BlockedCount { get; private set; }

    [ObservableProperty]
    public partial int RuleCount { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PopupEventRow> Events { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PopupRuleRow> Rules { get; private set; } = [];

    public bool HasEvents => Events.Count > 0;
    public bool IsEventsEmpty => Events.Count == 0;
    public bool HasRules => Rules.Count > 0;
    public bool IsRulesEmpty => Rules.Count == 0;

    public void Refresh()
    {
        if (_engine is null)
        {
            RecordedCount = 0;
            BlockedCount = 0;
            RuleCount = 0;
            Events = [];
            Rules = [];
            NotifyDerived();
            return;
        }

        var ruleSnapshot = _engine.Rules;
        var eventSnapshot = _engine.Events;

        Rules = ruleSnapshot.Select(r => new PopupRuleRow(
            RuleId: r.Id,
            AppName: r.ImageName,
            ExecutablePath: r.ExecutablePath,
            ScopeText: string.IsNullOrWhiteSpace(r.WindowClass)
                ? Loc.Get("Popups_ScopeProcess")
                : Loc.Format("Popups_ScopeClass", r.WindowClass),
            BlockedCountText: Loc.Format("Popups_BlockedCount", r.BlockedCount),
            Request: new PopupRuleChangeRequest(PopupRuleChangeKind.Remove, r.Id, r.ImageName, r.ExecutablePath, r.WindowClass)))
            .ToList();

        var rulePaths = ruleSnapshot
            .Where(r => r.Enabled)
            .ToList();

        Events = eventSnapshot.Select(e =>
        {
            var isCovered = e.MatchedRuleId is not null || rulePaths.Any(r =>
                string.Equals(r.ExecutablePath, e.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(r.WindowClass)
                    || string.Equals(r.WindowClass, e.WindowClass, StringComparison.OrdinalIgnoreCase)));
            var canBlock = !isCovered
                && !string.IsNullOrWhiteSpace(e.ExecutablePath)
                && System.IO.Path.IsPathFullyQualified(e.ExecutablePath)
                && !PopupPolicy.IsProtectedRuleTarget(e.ImageName, e.ExecutablePath, e.WindowClass);
            var req = canBlock
                ? new PopupRuleChangeRequest(
                    PopupRuleChangeKind.Add,
                    PopupPolicy.MakeRuleId(e.ExecutablePath, null),
                    e.ImageName,
                    e.ExecutablePath,
                    null)
                : null;
            var signalText = string.Join(" · ", e.Signals.Select(s => Loc.Get("Popups_Signal_" + s)));
            var actionTone = e.Action switch
            {
                PopupAction.Blocked => Tone.Good,
                PopupAction.CloseFailed => Tone.Warn,
                _ => Tone.Neutral,
            };
            var confidenceTone = e.Confidence switch
            {
                PopupConfidence.High => Tone.Danger,
                PopupConfidence.Medium => Tone.Warn,
                _ => Tone.Neutral,
            };
            return new PopupEventRow(
                Id: e.Id,
                AppName: string.IsNullOrWhiteSpace(e.Publisher) ? e.ImageName : $"{e.ImageName} · {e.Publisher}",
                SubtitlePath: e.ExecutablePath,
                WindowTitle: string.IsNullOrWhiteSpace(e.WindowTitle) ? Loc.Get("Popups_Untitled") : e.WindowTitle,
                WindowClass: e.WindowClass,
                SizeText: $"{e.Width}×{e.Height}",
                TimeText: e.ObservedAt.ToLocalTime().ToString("t"),
                ActionLabel: Loc.Get("Popups_Action_" + e.Action),
                ActionTone: actionTone,
                ConfidenceLabel: Loc.Get("Popups_Conf_" + e.Confidence),
                ConfidenceTone: confidenceTone,
                SignalsText: signalText,
                CanBlock: canBlock,
                IsCovered: isCovered,
                Request: req);
        }).ToList();

        RecordedCount = _engine.TotalRecordedCount;
        BlockedCount = _engine.TotalBlockedCount;
        RuleCount = ruleSnapshot.Count;
        NotifyDerived();
    }

    private void NotifyDerived()
    {
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(IsEventsEmpty));
        OnPropertyChanged(nameof(HasRules));
        OnPropertyChanged(nameof(IsRulesEmpty));
        OnPropertyChanged(nameof(IsMonitoring));
        OnPropertyChanged(nameof(BlockingEnabled));
        ClearLogCommand.NotifyCanExecuteChanged();
        ScanOpenWindowsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanScanNow))]
    private void ScanOpenWindows()
    {
        if (_engine is null || _monitor is null)
        {
            return;
        }

        foreach (var win in _monitor.SnapshotOpenWindows())
        {
            _engine.HandleObserved(win, allowBlock: false, deduplicate: false);
        }

        Refresh();
    }

    [RelayCommand(CanExecute = nameof(HasEvents))]
    private void ClearLog()
    {
        _engine?.ClearEvents();
        Refresh();
    }

    [RelayCommand]
    private void BlockEvent(PopupEventRow? row)
    {
        if (_engine is null || row?.Request is not { } req)
        {
            return;
        }

        _overlay.RequestPopupRuleChange(
            req,
            req.ImageName,
            approved => _engine.ApplyRuleChange(approved),
            Refresh);
    }

    [RelayCommand]
    private void RemoveRule(PopupRuleRow? row)
    {
        if (_engine is null || row is null)
        {
            return;
        }

        _overlay.RequestPopupRuleChange(
            row.Request,
            row.AppName,
            approved => _engine.ApplyRuleChange(approved),
            Refresh);
    }
}
