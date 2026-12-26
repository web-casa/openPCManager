using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.App.ViewModels;

public sealed record WizardStep(string Title, bool IsReached, bool IsCurrent)
{
    public override string ToString() => Title;
}

/// <summary>Check, clean, startup, done. Each question screen lists exactly what its button will do.</summary>
public sealed partial class WizardViewModel : ObservableObject
{
    private readonly ApprovalGate _gate;
    private readonly ScanSession? _scan;
    private readonly Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? _executeClean;
    private readonly Risk _maxExecutableRisk;
    private readonly IStartupReader? _startupReader;
    private readonly Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary>? _executeStartup;
    private readonly OperationPlan _sampleCleanPlan = Planner.Build(SampleCatalog.Candidates);
    private OperationPlan? _realCleanPlan;
    private ScanSnapshot? _realSnapshot;
    private long _cleanedBytes;
    private double _cleanedGb;
    private int _disabled;

    public WizardViewModel(
        ScanSession? scan = null,
        Func<ApprovedExecution, IProgress<CleanProgress>, CancellationToken, CleanSummary>? executeClean = null,
        Risk maxExecutableRisk = Risk.Low,
        IStartupReader? startupReader = null,
        Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary>? executeStartup = null)
    {
        _scan = scan;
        _executeClean = executeClean;
        _maxExecutableRisk = maxExecutableRisk;
        _startupReader = startupReader;
        _executeStartup = executeStartup;
        _gate = new ApprovalGate(maxRisk: maxExecutableRisk);
        LoadSample();
    }

    public bool IsReal => _scan is not null && _executeClean is not null;

    [ObservableProperty]
    public partial IReadOnlyList<ResultLine> CleanLines { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<CheckRow> StartupRows { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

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

    public string CleanTitle => IsReal
        ? Loc.Format("Wizard_CleanTitle", Text.Size(_realCleanPlan?.ExactBytes ?? 0))
        : Loc.Format("Wizard_CleanTitle", Text.Gb(SampleCatalog.TotalOf(Risk.Low)));

    public string DoneText => IsReal
        ? (_cleanedBytes == 0 && _disabled == 0
            ? Loc.Get("Wizard_DoneNothing")
            : Loc.Format("Wizard_DoneText", Text.Size(_cleanedBytes), _disabled))
        : (_cleanedGb == 0 && _disabled == 0
            ? Loc.Get("Wizard_DoneNothing")
            : Loc.Format("Wizard_DoneText", Text.Gb(_cleanedGb), _disabled));

    partial void OnStepChanged(int value) => OnPropertyChanged(string.Empty);

    private void LoadSample()
    {
        CleanLines = _sampleCleanPlan.Entries
            .Select(e => new ResultLine(Text.NameOf(e), Text.Gb(e.SizeGb))).ToList();
        StartupRows = SampleCatalog.Startup
            .Select(e => new CheckRow(Text.App(e.Id), "", "", [e], false, () => DisableCommand?.NotifyCanExecuteChanged()))
            .ToList();
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (!IsReal)
        {
            Step = 1;
            return;
        }

        IsBusy = true;
        try
        {
            if (_scan!.Snapshot is null)
            {
                await _scan.StartAsync();
            }

            if (_scan.Snapshot is { } snapshot)
            {
                _realSnapshot = snapshot;
                var eligible = snapshot.Candidates
                    .Where(c => c.Rule.Risk <= _maxExecutableRisk && c.Rule.Risk != Risk.Protected)
                    .Select(c => c.Rule.Id)
                    .ToHashSet(StringComparer.Ordinal);
                _realCleanPlan = eligible.Count > 0 ? ScanPlans.Plan(snapshot, eligible) : null;
                CleanLines = _realCleanPlan is { } p
                    ? p.Entries.Select(e => new ResultLine(Text.NameOf(e), Text.Size(e.Bytes))).ToList()
                    : [];
            }

            if (_startupReader is not null && _executeStartup is not null)
            {
                var entries = await Task.Run(_startupReader.ListAll);
                StartupRows = entries
                    .Where(e => !e.IsProtected && !e.RequiresElevation && e.Scope == StartupScope.CurrentUser && e.State == StartupEntryState.Enabled)
                    .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(e => new CheckRow(e.Name, "", "", [new PlanEntry(e.Id, ActionKind.DisableStartup)], false, () => DisableCommand?.NotifyCanExecuteChanged()))
                    .ToList();
            }
            else
            {
                StartupRows = [];
            }
        }
        finally
        {
            IsBusy = false;
        }

        Step = 1;
    }

    private bool CanClean() => !IsReal || _realCleanPlan is { Entries.Count: > 0 };

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        if (!IsReal)
        {
            _gate.Propose(_sampleCleanPlan);
            _cleanedGb = _gate.Approve()?.TotalGb ?? 0;
            Step = 2;
            return;
        }

        if (_realCleanPlan is not { } plan || _realSnapshot is not { } snapshot)
        {
            Step = 2;
            return;
        }

        IsBusy = true;
        try
        {
            if (_gate.Propose(plan, snapshot) && _gate.Approve(plan, snapshot) is { } approval)
            {
                var summary = await Task.Run(() => _executeClean!(approval, new Progress<CleanProgress>(), CancellationToken.None));
                _cleanedBytes = summary.ProcessedBytes;
            }
        }
        finally
        {
            IsBusy = false;
        }

        Step = 2;
    }

    [RelayCommand]
    private void SkipClean()
    {
        _cleanedGb = 0;
        _cleanedBytes = 0;
        Step = 2;
    }

    private bool CanDisable() => StartupRows?.Any(r => r.IsChecked) ?? false;

    [RelayCommand(CanExecute = nameof(CanDisable))]
    private async Task DisableAsync()
    {
        var entries = StartupRows.Where(r => r.IsChecked).SelectMany(r => r.Entries).ToList();
        if (!IsReal || _executeStartup is null)
        {
            _gate.Propose(new OperationPlan(entries));
            _disabled = _gate.Approve()?.Entries.Count ?? 0;
            Step = 3;
            return;
        }

        var changes = entries.Select(e => new StartupChangeRequest(e.Id, StartupEntryState.Disabled)).ToList();
        IsBusy = true;
        try
        {
            if (_gate.ProposeStartupChange(changes) && _gate.ApproveStartupChange(changes) is { } approval)
            {
                var summary = await Task.Run(() => _executeStartup(approval, CancellationToken.None));
                _disabled = summary.SucceededCount;
            }
        }
        finally
        {
            IsBusy = false;
        }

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
        _cleanedBytes = 0;
        _disabled = 0;
        foreach (var row in StartupRows)
        {
            row.IsChecked = false;
        }

        Step = 0;
    }
}
