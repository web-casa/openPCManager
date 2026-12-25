using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed record ResultLine(string Name, string SizeText);

/// <summary>
/// The one confirm-then-execute path shared by every flow. In this prototype
/// "execute" only reports what would have happened.
/// </summary>
public sealed partial class OverlayViewModel : ObservableObject
{
    private OperationPlan? _pending;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial bool IsResult { get; private set; }

    public bool IsConfirm => !IsResult;

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial bool NeedsNetwork { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<ResultLine> Lines { get; private set; } = [];

    partial void OnIsResultChanged(bool value) => OnPropertyChanged(nameof(IsConfirm));

    public void Request(OperationPlan plan)
    {
        if (plan.Entries.Count == 0)
        {
            return;
        }

        _pending = plan;
        Lines = Describe(plan);
        Summary = Loc.Format("Confirm_Summary", plan.Entries.Count, Text.Gb(plan.TotalGb));
        NeedsNetwork = plan.NeedsNetwork;
        IsResult = false;
        IsOpen = true;
    }

    [RelayCommand]
    private void Confirm()
    {
        // Single use: the pending plan is consumed before anything runs.
        if (_pending is not { } plan)
        {
            return;
        }

        _pending = null;
        Summary = Loc.Format("Result_Text", plan.Entries.Count, Text.Gb(plan.TotalGb));
        NeedsNetwork = false;
        IsResult = true;
    }

    [RelayCommand]
    private void Close()
    {
        _pending = null;
        IsOpen = false;
    }

    private static List<ResultLine> Describe(OperationPlan plan) => plan.Entries
        .Select(e => new ResultLine(Text.NameOf(e), e.Kind == ActionKind.Clean ? Text.Gb(e.SizeGb) : ""))
        .ToList();
}
