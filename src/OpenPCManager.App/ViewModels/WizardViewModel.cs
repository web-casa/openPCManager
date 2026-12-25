using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed record WizardStep(string Title, bool IsReached, bool IsCurrent)
{
    public override string ToString() => Title;
}

/// <summary>Check, clean, startup, done. Each question screen lists exactly what its button will do.</summary>
public sealed partial class WizardViewModel : ObservableObject
{
    private readonly ApprovalGate _gate = new();
    private readonly OperationPlan _cleanPlan = Planner.Build(SampleCatalog.Candidates);
    private double _cleanedGb;
    private int _disabled;

    public WizardViewModel()
    {
        CleanLines = _cleanPlan.Entries
            .Select(e => new ResultLine(Text.NameOf(e), Text.Gb(e.SizeGb))).ToList();
        StartupRows = SampleCatalog.Startup
            .Select(e => new CheckRow(Text.App(e.Id), "", "", [e], false, () => DisableCommand?.NotifyCanExecuteChanged()))
            .ToList();
    }

    public IReadOnlyList<ResultLine> CleanLines { get; }
    public IReadOnlyList<CheckRow> StartupRows { get; }

    [ObservableProperty]
    public partial int Step { get; set; }

    public IReadOnlyList<WizardStep> Steps =>
        [.. new[] { "Check", "Clean", "Startup", "Done" }.Select((s, i) => new WizardStep(Loc.Get("Wizard_Step" + s), i <= Step, i == Step))];

    public string Picture => Step switch { 0 => "step-check", 1 => "step-clean", 2 => "step-startup", _ => "step-done" };

    public bool IsCheck => Step == 0;
    public bool IsClean => Step == 1;
    public bool IsStartup => Step == 2;
    public bool IsDone => Step == 3;
    public bool CanGoBack => Step is 1 or 2;

    public string CleanTitle => Loc.Format("Wizard_CleanTitle", Text.Gb(SampleCatalog.TotalOf(Risk.Low)));
    public string DoneText => _cleanedGb == 0 && _disabled == 0
        ? Loc.Get("Wizard_DoneNothing")
        : Loc.Format("Wizard_DoneText", Text.Gb(_cleanedGb), _disabled);

    partial void OnStepChanged(int value) => OnPropertyChanged(string.Empty);

    [RelayCommand]
    private void Start() => Step = 1;

    [RelayCommand]
    private void Clean()
    {
        // The question screen lists the plan, so its button is the approval.
        _gate.Propose(_cleanPlan);
        _cleanedGb = _gate.Approve()?.TotalGb ?? 0;
        Step = 2;
    }

    [RelayCommand]
    private void SkipClean()
    {
        _cleanedGb = 0;
        Step = 2;
    }

    private bool CanDisable() => StartupRows?.Any(r => r.IsChecked) ?? false;

    [RelayCommand(CanExecute = nameof(CanDisable))]
    private void Disable()
    {
        _gate.Propose(new OperationPlan(StartupRows.Where(r => r.IsChecked).SelectMany(r => r.Entries).ToList()));
        _disabled = _gate.Approve()?.Entries.Count ?? 0;
        Step = 3;
    }

    [RelayCommand]
    private void SkipStartup()
    {
        _disabled = 0;
        Step = 3;
    }

    [RelayCommand]
    private void Back() => Step--;

    public void Restart()
    {
        _cleanedGb = 0;
        _disabled = 0;
        foreach (var row in StartupRows)
        {
            row.IsChecked = false;
        }

        Step = 0;
    }
}
