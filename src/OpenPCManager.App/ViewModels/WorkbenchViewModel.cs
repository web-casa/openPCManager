using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.App.ViewModels;

public sealed partial class CandidateRow(
    CleanupCandidate candidate,
    double share,
    string command,
    bool isSelected,
    Action<CandidateRow> changed,
    CleanAction action = CleanAction.Delete,
    bool isRuleExcluded = false) : ObservableObject
{
    public CleanupCandidate Candidate { get; } = candidate;
    public CleanAction Action { get; } = action;
    public string Name { get; } = Loc.Get("Item_" + candidate.Id);
    /// <summary>Size against the largest item that can be cleaned; protected items are not compared.</summary>
    public double Share { get; } = share;
    public string SizeText { get; } = Text.Size(candidate.Bytes);
    public Risk Risk => Candidate.Risk;
    public string RiskText { get; } = Loc.Get("Risk_" + candidate.Risk);
    public string GroupName { get; } = Loc.Get("Group_" + candidate.Risk);
    public string OfflineText { get; } = Loc.Get(candidate.NeedsNetwork ? "Offline_Download" : "Offline_None");
    // An empty column is easier to scan than a column of "none".
    public string AfterText => Candidate.NeedsNetwork ? OfflineText : "";
    public Tone Tone => Candidate.Risk switch
    {
        Risk.Low => Tone.Good,
        Risk.Review => Tone.Warn,
        _ => Tone.Neutral,
    };
    public string Impact { get; } = Loc.Get("Impact_" + candidate.Id);
    public string FilesText { get; } = candidate.Files.ToString("N0");
    public string Command { get; } = command;
    public bool CanSelect => Candidate.Risk != Risk.Protected;

    private readonly RuleExplanation _explanation = RuleExplanationCatalog.Resolve(
        candidate.RuleId, candidate.Risk, action, candidate.NeedsNetwork);

    public string WhyCleanable => Loc.Get(_explanation.WhyCleanableKey);
    public string RecoveryMethod => Loc.Get(_explanation.RecoveryKey);
    public IReadOnlyList<string> ProtectedItems => _explanation.ProtectedKeys.Select(Loc.Get).ToList();
    public Tone RecoveryTone => Action == CleanAction.Quarantine ? Tone.Good : Tone.Neutral;

    [ObservableProperty]
    public partial bool IsRuleExcluded { get; set; } = isRuleExcluded;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;

    partial void OnIsSelectedChanged(bool value) => changed(this);

    public override string ToString() => Name;
}

/// <summary>The files a scan found, as a list to tick and look into.</summary>
public sealed partial class WorkbenchViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly ScanSession _session;
    private readonly Func<string, string, bool>? _excludeRule;
    private readonly Func<string, bool>? _isRuleExcluded;

    public WorkbenchViewModel(
        OverlayViewModel overlay,
        ScanSession session,
        Func<string, string, bool>? excludeRule = null,
        Func<string, bool>? isRuleExcluded = null)
    {
        _overlay = overlay;
        _session = session;
        _excludeRule = excludeRule;
        _isRuleExcluded = isRuleExcluded;
        Load();
    }

    [ObservableProperty]
    public partial IReadOnlyList<CandidateRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial ICollectionView? View { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExcludeCurrentRuleCommand))]
    public partial CandidateRow? Current { get; set; }

    partial void OnCurrentChanged(CandidateRow? value)
    {
        ExcludeStatusMessage = "";
        OnPropertyChanged(nameof(CanExcludeCurrentRule));
        ExcludeCurrentRuleCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExcludeStatus))]
    public partial string ExcludeStatusMessage { get; private set; } = "";

    public bool HasExcludeStatus => ExcludeStatusMessage.Length > 0;

    public bool CanExcludeCurrentRule =>
        _excludeRule is not null && Current is { IsRuleExcluded: false };

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    public string SelectedText => Loc.Format("Work_Selected", Loc.Format("Work_Items", _plan?.Entries.Count ?? 0));
    public string PreviewText => Loc.Format(_overlay.CanExecutePlan(_plan) ? "Work_Clean" : "Work_Preview", Text.Size(_plan?.ExactBytes ?? 0));

    // Kept from the last change: working it out walks every file of the scan.
    private OperationPlan? _plan;

    /// <summary>Takes the rows from the session's scan. Called again after each new scan.</summary>
    public void Load()
    {
        var snapshot = _session.Snapshot;
        var candidates = snapshot is null ? [] : ScanPlans.Candidates(snapshot);
        var actionLookup = snapshot is null
            ? new Dictionary<string, CleanAction>(StringComparer.OrdinalIgnoreCase)
            : snapshot.Candidates.ToDictionary(c => c.Rule.Id, c => c.Rule.Action, StringComparer.OrdinalIgnoreCase);
        var largest = candidates.Where(c => c.Risk != Risk.Protected).Select(c => c.Bytes).DefaultIfEmpty(0).Max();
        // A command that could not work is worse than saying why there is none.
        var unsaved = snapshot is { Unsaved: true } ? Loc.Get("Work_NotSaved") : null;
        Rows = candidates
            .OrderBy(c => c.Risk).ThenByDescending(c => c.Bytes)
            .Select(c => new CandidateRow(
                c,
                largest > 0 ? (double)c.Bytes / largest : 0,
                unsaved ?? $"pcctl clean inspect --scan-id {snapshot!.ScanId:N} --candidate-id {ScanCandidate.PublicId(snapshot.ScanId, c.Id)}",
                _session.Chosen.Contains(c.Id),
                Tick,
                actionLookup.TryGetValue(c.RuleId, out var act) ? act : CleanAction.Delete,
                _isRuleExcluded?.Invoke(c.RuleId) ?? false))
            .ToList();
        var view = new ListCollectionView(Rows.ToList()) { Filter = Matches };
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CandidateRow.GroupName)));
        View = view;
        Current = Rows.FirstOrDefault();
        Update();
    }

    [RelayCommand(CanExecute = nameof(CanExcludeCurrentRule))]
    private void ExcludeCurrentRule()
    {
        if (_excludeRule is null || Current is not { IsRuleExcluded: false } row)
        {
            return;
        }

        if (_excludeRule(row.Candidate.RuleId, row.Name))
        {
            row.IsRuleExcluded = true;
            if (row.IsSelected)
            {
                row.IsSelected = false;
            }

            ExcludeStatusMessage = Loc.Format("Work_ExcludedStatus", row.Name);
            OnPropertyChanged(nameof(CanExcludeCurrentRule));
            ExcludeCurrentRuleCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnFilterChanged(string value) => View?.Refresh();

    private bool Matches(object item)
    {
        var row = (CandidateRow)item;
        var text = Filter.Trim();
        return text.Length == 0
            || row.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || row.Candidate.Path.Contains(text, StringComparison.OrdinalIgnoreCase)
            || row.Candidate.RuleId.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private void Tick(CandidateRow row)
    {
        if (row.IsSelected)
        {
            _session.Chosen.Add(row.Candidate.Id);
        }
        else
        {
            _session.Chosen.Remove(row.Candidate.Id);
        }

        Update();
    }

    private void Update()
    {
        _plan = _session.Snapshot is { } snapshot ? ScanPlans.Plan(snapshot, _session.Chosen) : null;
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(SelectedText));
        PreviewCommand.NotifyCanExecuteChanged();
    }

    private bool CanPreview() => _plan is { Entries.Count: > 0 };

    [RelayCommand(CanExecute = nameof(CanPreview))]
    private void Preview()
    {
        if (_plan is { } plan)
        {
            if (_overlay.CanExecuteReal && _session.Snapshot is { } snapshot)
            {
                _overlay.RequestReal(plan, snapshot);
            }
            else
            {
                _overlay.Preview(plan);
            }
        }
    }
}
