using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed partial class PlansViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;

    public PlansViewModel(OverlayViewModel overlay)
    {
        _overlay = overlay;
        ConservativeLines = Conservative.Entries.Select(e => new ResultLine(Text.NameOf(e), Text.Gb(e.SizeGb))).ToList();
        ReviewRows = SampleCatalog.Candidates
            .Where(c => c.Risk == Risk.Review)
            .Select(c => new CheckRow(Loc.Get("Item_" + c.Id), Loc.Get("Impact_" + c.Id), Text.Gb(c.SizeGb),
                [new PlanEntry(c.Id, ActionKind.Clean, c.SizeGb, c.NeedsNetwork)], false, Update))
            .ToList();
    }

    public IReadOnlyList<ResultLine> ConservativeLines { get; }
    public IReadOnlyList<CheckRow> ReviewRows { get; }

    private static OperationPlan Conservative => Planner.Build(SampleCatalog.Candidates);

    private OperationPlan Balanced => Planner.Build(SampleCatalog.Candidates,
        (ReviewRows ?? []).Where(r => r.IsChecked).SelectMany(r => r.Entries).Select(e => e.Id).ToHashSet());

    [ObservableProperty]
    public partial string TargetText { get; set; } = "20";

    [ObservableProperty]
    public partial bool RequireOffline { get; set; } = true;

    public double Target => SpaceGoal.TryParse(TargetText, CultureInfo.CurrentCulture, out var gb) ? gb : 0;
    public bool IsTargetInvalid => Target <= 0;

    public string Heading => IsTargetInvalid ? Loc.Get("Title_Plans") : Loc.Format("Plans_Heading", Text.Gb(Target));
    public string ConservativeTotal => Text.Gb(Conservative.TotalGb);
    public string BalancedTotal => Text.Gb(Balanced.TotalGb);
    public string ConservativeShortfall => Shortfall(Conservative);
    public string BalancedShortfall => Shortfall(Balanced);
    public double ConservativeProgress => Progress(Conservative);
    public double BalancedProgress => Progress(Balanced);
    public double ConservativeShare => ConservativeProgress / 100;
    public double BalancedShare => BalancedProgress / 100;
    public bool BalancedNeedsNetwork => Balanced.NeedsNetwork;
    public bool BalancedWorksOffline => !BalancedNeedsNetwork;
    public bool IsBlocked => RequireOffline && Balanced.NeedsNetwork;
    public string ConservativeId => Loc.Format("Confirm_PlanId", Conservative.Id);
    public string BalancedId => Loc.Format("Confirm_PlanId", Balanced.Id);

    /// <summary>A new request starts over: nothing ticked earlier carries into it.</summary>
    public void Request(double gb)
    {
        foreach (var row in ReviewRows)
        {
            row.IsChecked = false;
        }

        RequireOffline = true;
        TargetText = gb.ToString("0.###", CultureInfo.CurrentCulture);
    }

    partial void OnTargetTextChanged(string value) => Update();

    partial void OnRequireOfflineChanged(bool value) => Update();

    private string Shortfall(OperationPlan plan) =>
        IsTargetInvalid ? Loc.Get("Plans_InvalidTarget")
        : plan.ShortfallGb(Target) is var gap && gap > 0 ? Loc.Format("Plans_Shortfall", Text.Gb(gap))
        : Loc.Get("Plans_Reached");

    private double Progress(OperationPlan plan) => IsTargetInvalid ? 0 : Math.Min(100, plan.TotalGb / Target * 100);

    private void Update()
    {
        OnPropertyChanged(string.Empty);
        ApproveConservativeCommand.NotifyCanExecuteChanged();
        ApproveBalancedCommand.NotifyCanExecuteChanged();
    }

    private bool CanApproveConservative() => !IsTargetInvalid;

    [RelayCommand(CanExecute = nameof(CanApproveConservative))]
    private void ApproveConservative() => _overlay.Request(Conservative);

    private bool CanApproveBalanced() => !IsTargetInvalid && !IsBlocked && (ReviewRows?.Any(r => r.IsChecked) ?? false);

    [RelayCommand(CanExecute = nameof(CanApproveBalanced))]
    private void ApproveBalanced() => _overlay.Request(Balanced);
}
