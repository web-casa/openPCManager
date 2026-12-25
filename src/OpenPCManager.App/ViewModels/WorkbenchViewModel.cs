using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed partial class CandidateRow(CleanupCandidate candidate, Action changed) : ObservableObject
{
    public CleanupCandidate Candidate { get; } = candidate;
    public string Name { get; } = Loc.Get("Item_" + candidate.Id);
    public string SizeText { get; } = Text.Gb(candidate.SizeGb);
    public string RiskText { get; } = Loc.Get("Risk_" + candidate.Risk);
    public string OfflineText { get; } = Loc.Get(candidate.NeedsNetwork ? "Offline_Download" : "Offline_None");
    public string Impact { get; } = Loc.Get("Impact_" + candidate.Id);
    public string FilesText { get; } = candidate.Files.ToString("N0");
    public string Command { get; } = $"pcctl clean inspect --scan-id 7f3a --candidate-id {candidate.Id} --json";
    public bool CanSelect => Candidate.Risk != Risk.Protected;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = candidate.Risk == Risk.Low;

    partial void OnIsSelectedChanged(bool value) => changed();

    public override string ToString() => Name;
}

public sealed partial class WorkbenchViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;

    public WorkbenchViewModel(OverlayViewModel overlay)
    {
        _overlay = overlay;
        Rows = SampleCatalog.Candidates.Select(c => new CandidateRow(c, Update)).ToList();
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = Matches;
        Current = Rows.First(r => r.Candidate.Id == "browser");
    }

    public IReadOnlyList<CandidateRow> Rows { get; }
    public ICollectionView View { get; }

    [ObservableProperty]
    public partial CandidateRow? Current { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    public string PreviewText => Loc.Format("Work_Preview", Text.Gb(Plan.TotalGb));

    private OperationPlan Plan => Planner.FromSelection(
        SampleCatalog.Candidates, Rows.Where(r => r.IsSelected && r.CanSelect).Select(r => r.Candidate.Id).ToHashSet());

    partial void OnFilterChanged(string value) => View.Refresh();

    private bool Matches(object item)
    {
        var row = (CandidateRow)item;
        var text = Filter.Trim();
        return text.Length == 0
            || row.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || row.Candidate.Path.Contains(text, StringComparison.OrdinalIgnoreCase)
            || row.Candidate.RuleId.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private void Update() => OnPropertyChanged(nameof(PreviewText));

    [RelayCommand]
    private void Preview() => _overlay.Request(Plan);
}
