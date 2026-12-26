using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.App.ViewModels;

public sealed partial class CandidateRow(CleanupCandidate candidate, double share, string command, bool isSelected, Action<CandidateRow> changed) : ObservableObject
{
    public CleanupCandidate Candidate { get; } = candidate;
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

    public WorkbenchViewModel(OverlayViewModel overlay, ScanSession session)
    {
        _overlay = overlay;
        _session = session;
        Load();
    }

    [ObservableProperty]
    public partial IReadOnlyList<CandidateRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial ICollectionView? View { get; private set; }

    [ObservableProperty]
    public partial CandidateRow? Current { get; set; }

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
                Tick))
            .ToList();
        var view = new ListCollectionView(Rows.ToList()) { Filter = Matches };
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CandidateRow.GroupName)));
        View = view;
        Current = Rows.FirstOrDefault();
        Update();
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
