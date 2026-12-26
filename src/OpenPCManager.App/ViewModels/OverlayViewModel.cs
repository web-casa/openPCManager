using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed record ResultLine(string Name, string SizeText)
{
    public override string ToString() => Name;
}

/// <summary>
/// The one confirm-then-execute path shared by every flow. In this prototype
/// "execute" only reports what would have happened.
/// </summary>
public sealed partial class OverlayViewModel : ObservableObject
{
    private readonly ApprovalGate _gate = new();

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial bool IsResult { get; private set; }

    public bool IsConfirm => !IsResult && !IsPreview;

    /// <summary>A list to look at. There is nothing to approve, only to close.</summary>
    [ObservableProperty]
    public partial bool IsPreview { get; private set; }

    public bool CanClose => IsResult || IsPreview;

    private bool _fromFile;

    /// <summary>Said with a list that came from a scan which did not read everything.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    public partial string Warning { get; private set; } = "";

    public bool HasWarning => Warning.Length > 0;

    public string Note => Loc.Get(!IsPreview ? "Result_Note" : _fromFile ? "Preview_FromFile" : "Preview_Note");

    /// <summary>The sky over the dialog clears once the work is done.</summary>
    public Weather Weather => IsResult ? Weather.Clear : HealthSnapshot.Sample.Weather;

    [ObservableProperty]
    public partial string PlanId { get; private set; } = "";

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial bool NeedsNetwork { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<ResultLine> Lines { get; private set; } = [];

    partial void OnIsResultChanged(bool value)
    {
        OnPropertyChanged(nameof(IsConfirm));
        OnPropertyChanged(nameof(CanClose));
        OnPropertyChanged(nameof(Weather));
    }

    partial void OnIsPreviewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsConfirm));
        OnPropertyChanged(nameof(CanClose));
        OnPropertyChanged(nameof(Note));
    }

    /// <summary>
    /// Shows what a plan from a real scan contains. It never reaches the approval gate, because
    /// this build cannot clean and must not look as if it had.
    /// </summary>
    public void Preview(OperationPlan plan, bool fromFile = false)
    {
        _gate.Cancel();
        if (plan.Entries.Count == 0)
        {
            return;
        }

        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        Summary = Describe("Confirm_Summary", plan);
        NeedsNetwork = plan.NeedsNetwork;
        IsResult = false;
        IsPreview = true;
        _fromFile = fromFile;
        Warning = plan.ScanStatus switch
        {
            Core.Scan.ScanStatus.Cancelled => Loc.Get("Scan_Cancelled"),
            Core.Scan.ScanStatus.Partial => Loc.Get("Scan_Partial"),
            _ => "",
        };
        OnPropertyChanged(nameof(Note));
        IsOpen = true;
    }

    public void Request(OperationPlan plan)
    {
        if (!_gate.Propose(plan))
        {
            return;
        }

        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        Summary = Describe("Confirm_Summary", plan);
        NeedsNetwork = plan.NeedsNetwork;
        IsResult = false;
        IsPreview = false;
        Warning = "";
        IsOpen = true;
    }

    [RelayCommand]
    private void Confirm()
    {
        if (_gate.Approve() is { } plan)
        {
            ShowResult(plan);
        }
    }

    /// <summary>Draws the result screen for screenshots. Nothing is proposed or approved.</summary>
    public void PreviewResult(OperationPlan plan)
    {
        _gate.Cancel();
        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        IsPreview = false;
        Warning = "";
        ShowResult(plan);
        IsOpen = true;
    }

    private void ShowResult(OperationPlan plan)
    {
        Summary = Describe("Result_Text", plan);
        NeedsNetwork = false;
        IsResult = true;
    }

    [RelayCommand]
    private void Close()
    {
        _gate.Cancel();
        IsOpen = false;
    }

    // Only plans that free disk space mention a size.
    private static string Describe(string key, OperationPlan plan) =>
        plan.ExactBytes is { } bytes ? Loc.Format(key, plan.Entries.Count, Text.Size(bytes))
        : plan.TotalGb > 0 ? Loc.Format(key, plan.Entries.Count, Text.Gb(plan.TotalGb))
        : Loc.Format(key + "Plain", plan.Entries.Count);

    private static List<ResultLine> Describe(OperationPlan plan) => plan.Entries
        .Select(e => new ResultLine(Text.NameOf(e),
            e.Kind != ActionKind.Clean ? "" : plan.ScanId is null ? Text.Gb(e.SizeGb) : Text.Size(e.Bytes)))
        .ToList();
}
