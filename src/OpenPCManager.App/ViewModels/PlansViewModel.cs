using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.App.ViewModels;

/// <summary>Two ways to free a wanted amount of space, built from what the last scan found.</summary>
public sealed partial class PlansViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private IReadOnlyList<CleanupCandidate> _candidates = [];
    private ScanSnapshot? _snapshot;
    private readonly Func<string, PlanFileResult>? _open;
    // Kept from the last change: with a real scan, working a plan out walks every file.
    private OperationPlan _conservative = new([]);
    private OperationPlan _balanced = new([]);

    public PlansViewModel(OverlayViewModel overlay, Func<string, PlanFileResult>? open = null)
    {
        _overlay = overlay;
        _open = open;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsReading { get; private set; }

    public bool IsIdle => !IsReading;

    /// <summary>What is being done with the plan file, or why it was not opened.</summary>
    [ObservableProperty]
    public partial string FileMessage { get; private set; } = "";

    public bool CanOpenFile => _open is not null;

    /// <summary>Shows what a pcctl plan asks for, worked out again from the scan on this PC.</summary>
    public async Task OpenFileAsync(string path)
    {
        if (_open is null || IsReading)
        {
            return;
        }

        IsReading = true;
        FileMessage = Loc.Get("Plan_Reading");
        try
        {
            // The stored scan lists every file it found, so reading it can take a while.
            var result = await Task.Run(() => _open(path));
            FileMessage = result.Plan is null ? Loc.Get("Plan_" + result.Problem) : "";

            // A dialog opened in the meantime stays, and the page says the plan was not shown.
            if (result.Plan is { } plan)
            {
                if (_overlay.IsOpen)
                {
                    FileMessage = Loc.Get("Plan_Busy");
                }
                else
                {
                    if (_overlay.CanExecuteReal && result.Snapshot is { } snapshot)
                    {
                        _overlay.RequestReal(plan, snapshot, fromFile: true);
                    }
                    else
                    {
                        _overlay.Preview(plan, fromFile: true);
                    }
                }
            }
        }
        finally
        {
            IsReading = false;
        }
    }

    public IReadOnlyList<ResultLine> ConservativeLines { get; private set; } = [];
    public IReadOnlyList<CheckRow> ReviewRows { get; private set; } = [];
    public bool HasScan => _candidates.Count > 0;
    public bool NeedsScan => !HasScan;

    /// <summary>Plans from a scan of this PC.</summary>
    public void Load(ScanSnapshot snapshot) => Load(ScanPlans.Candidates(snapshot), snapshot);

    public void Load(IReadOnlyList<CleanupCandidate> candidates, ScanSnapshot? snapshot = null)
    {
        _candidates = candidates;
        _snapshot = snapshot;
        ReviewRows = candidates
            .Where(c => c.Risk == Risk.Review)
            .Select(c => new CheckRow(Loc.Get("Item_" + c.Id), Loc.Get("Impact_" + c.Id), Size(c.Bytes, c.SizeGb),
                [new PlanEntry(c.Id, ActionKind.Clean, c.SizeGb, c.NeedsNetwork) { Bytes = c.Bytes }], false, Tick))
            .ToList();
        _conservative = Plan(new HashSet<string>());
        _balanced = _conservative;
        ConservativeLines = _conservative.Entries.Select(e => new ResultLine(Text.NameOf(e), Size(e.Bytes, e.SizeGb))).ToList();
        Update();
    }

    private void Tick()
    {
        _balanced = Plan(ReviewRows.Where(r => r.IsChecked).SelectMany(r => r.Entries).Select(e => e.Id).ToHashSet());
        Update();
    }

    private OperationPlan Plan(IReadOnlySet<string> ticked)
    {
        if (_snapshot is null)
        {
            return Planner.Build(_candidates, ticked);
        }

        var chosen = _candidates.Where(c => c.Risk == Risk.Low || (c.Risk == Risk.Review && ticked.Contains(c.Id)));
        return ScanPlans.Plan(_snapshot, chosen.Select(c => c.Id).ToHashSet());
    }

    [ObservableProperty]
    public partial string TargetText { get; set; } = "20";

    [ObservableProperty]
    public partial bool RequireOffline { get; set; } = true;

    public double Target => SpaceGoal.TryParse(TargetText, CultureInfo.CurrentCulture, out var gb) ? gb : 0;
    public bool IsTargetInvalid => Target <= 0;

    public string Heading => IsTargetInvalid ? Loc.Get("Title_Plans") : Loc.Format("Plans_Heading", Text.Gb(Target));
    public string ConservativeTotal => Total(_conservative);
    public string BalancedTotal => Total(_balanced);
    public string ConservativeShortfall => Shortfall(_conservative);
    public string BalancedShortfall => Shortfall(_balanced);
    public double ConservativeProgress => Progress(_conservative);
    public double BalancedProgress => Progress(_balanced);
    public double ConservativeShare => ConservativeProgress / 100;
    public double BalancedShare => BalancedProgress / 100;
    public bool BalancedNeedsNetwork => _balanced.NeedsNetwork;
    public bool BalancedWorksOffline => !BalancedNeedsNetwork;
    public bool IsBlocked => RequireOffline && _balanced.NeedsNetwork;
    public string ConservativeId => Loc.Format("Confirm_PlanId", _conservative.Id);
    public string BalancedId => Loc.Format("Confirm_PlanId", _balanced.Id);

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

    private string Size(long bytes, double gb) => _snapshot is not null ? Text.Size(bytes) : Text.Gb(gb);

    private static string Total(OperationPlan plan) => plan.ExactBytes is { } bytes ? Text.Size(bytes) : Text.Gb(plan.TotalGb);

    private string Shortfall(OperationPlan plan) =>
        IsTargetInvalid ? Loc.Get("Plans_InvalidTarget")
        : plan.ShortfallGb(Target) is var gap && gap > 0 ? Loc.Format("Plans_Shortfall", Text.Gb(gap))
        : Loc.Get("Plans_Reached");

    private double Progress(OperationPlan plan) => IsTargetInvalid ? 0 : Math.Min(100, plan.UnroundedGb / Target * 100);

    private void Update()
    {
        OnPropertyChanged(string.Empty);
        ApproveConservativeCommand.NotifyCanExecuteChanged();
        ApproveBalancedCommand.NotifyCanExecuteChanged();
    }

    public string ConservativeButtonText => Loc.Get(_overlay.CanExecutePlan(_conservative) ? "Plans_CleanConservative" : "Plans_ApproveConservative");
    public string BalancedButtonText => Loc.Get(_overlay.CanExecutePlan(_balanced) ? "Plans_CleanBalanced" : "Plans_ApproveBalanced");

    private bool CanApproveConservative() => !IsTargetInvalid && _conservative.Entries.Count > 0;

    [RelayCommand(CanExecute = nameof(CanApproveConservative))]
    private void ApproveConservative()
    {
        if (_overlay.CanExecuteReal && _snapshot is { } snapshot)
        {
            _overlay.RequestReal(_conservative, snapshot);
        }
        else
        {
            _overlay.Preview(_conservative);
        }
    }

    private bool CanApproveBalanced() => !IsTargetInvalid && !IsBlocked && ReviewRows.Any(r => r.IsChecked);

    [RelayCommand(CanExecute = nameof(CanApproveBalanced))]
    private void ApproveBalanced()
    {
        if (_overlay.CanExecuteReal && _snapshot is { } snapshot)
        {
            _overlay.RequestReal(_balanced, snapshot);
        }
        else
        {
            _overlay.Preview(_balanced);
        }
    }
}
