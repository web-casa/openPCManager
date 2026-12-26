using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.App.ViewModels;

/// <summary>What both interfaces show before, during and after a scan.</summary>
public sealed partial class ScanViewModel(ScanSession session) : ObservableObject
{
    public ScanSession Session { get; } = session;

    public bool IsScanning => Session.Phase == ScanPhase.Scanning;
    public bool IsFailed => Session.Phase == ScanPhase.Failed;
    public bool IsIdle => Session.Phase == ScanPhase.Idle;

    /// <summary>A finished scan that found something. While the next one runs, its progress is shown instead.</summary>
    public bool HasResult => Session.Snapshot is { Candidates.Count: > 0 } && Session.Phase == ScanPhase.Done;

    public bool IsNothing => Session.Snapshot is { Candidates.Count: 0 } && Session.Phase == ScanPhase.Done;
    public bool ShowState => !HasResult;
    public bool CanStart => !IsScanning;

    public string Title => Loc.Get(Session.Phase switch
    {
        ScanPhase.Scanning => "Scan_Running",
        ScanPhase.Failed => "Scan_Failed",
        ScanPhase.Done => HasWarning ? "Scan_Incomplete" : "Scan_Nothing",
        _ => "Scan_Title",
    });

    public string Message => Session.Phase switch
    {
        ScanPhase.Scanning when Session.Progress.RuleId.Length > 0 =>
            Loc.Format("Scan_Looking", Loc.Get("Item_" + Session.Progress.RuleId), Session.Progress.Files),
        ScanPhase.Scanning => "",
        ScanPhase.Failed => Loc.Get("Scan_FailedNote"),
        ScanPhase.Done => Warning.Length > 0 ? Warning : Loc.Get("Scan_NothingNote"),
        _ => Loc.Get("Scan_Note"),
    };

    public string StartText => Loc.Get(IsIdle ? "Scan_Start" : "Scan_Again");

    /// <summary>Said whenever a result is not the whole picture.</summary>
    public string Warning => Session.Snapshot?.Status switch
    {
        ScanStatus.Cancelled => Loc.Get("Scan_Cancelled"),
        ScanStatus.Partial => Loc.Get("Scan_Partial"),
        _ => "",
    };

    public bool HasWarning => Warning.Length > 0;

    public string Status => Session.Snapshot is { } snapshot
        ? Loc.Format("Scan_Status", snapshot.StartedAt.ToLocalTime().ToString("t"), snapshot.Candidates.Sum(c => c.Files.Count))
            + (snapshot.Skipped.Count > 0 ? " · " + Loc.Format("Scan_Skipped", snapshot.Skipped.Count) : "")
        : "";

    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        StartCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Start() => Session.StartAsync();

    [RelayCommand]
    private void Cancel() => Session.Cancel();
}
