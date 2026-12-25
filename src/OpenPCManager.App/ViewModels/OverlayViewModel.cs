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

    public bool IsConfirm => !IsResult;

    [ObservableProperty]
    public partial string PlanId { get; private set; } = "";

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial bool NeedsNetwork { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<ResultLine> Lines { get; private set; } = [];

    partial void OnIsResultChanged(bool value) => OnPropertyChanged(nameof(IsConfirm));

    public void Request(OperationPlan plan)
    {
        if (!_gate.Propose(plan))
        {
            return;
        }

        PlanId = Loc.Format("Confirm_PlanId", plan.Id);
        Lines = Describe(plan);
        Summary = Loc.Format("Confirm_Summary", plan.Entries.Count, Text.Gb(plan.TotalGb));
        NeedsNetwork = plan.NeedsNetwork;
        IsResult = false;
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
        ShowResult(plan);
        IsOpen = true;
    }

    private void ShowResult(OperationPlan plan)
    {
        Summary = Loc.Format("Result_Text", plan.Entries.Count, Text.Gb(plan.TotalGb));
        NeedsNetwork = false;
        IsResult = true;
    }

    [RelayCommand]
    private void Close()
    {
        _gate.Cancel();
        IsOpen = false;
    }

    private static List<ResultLine> Describe(OperationPlan plan) => plan.Entries
        .Select(e => new ResultLine(Text.NameOf(e), e.Kind == ActionKind.Clean ? Text.Gb(e.SizeGb) : ""))
        .ToList();
}
