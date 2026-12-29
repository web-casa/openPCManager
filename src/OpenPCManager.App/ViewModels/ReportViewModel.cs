using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.App.ViewModels;

public sealed partial class ReportViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IReadOnlyList<CheckRow> _cleanup;
    private readonly IReadOnlyList<CheckRow> _others;

    private readonly ScanSession? _session;
    private IReadOnlyList<CheckRow> _scanned = [];

    public ReportViewModel(OverlayViewModel overlay, ScanSession? session = null)
    {
        _overlay = overlay;
        _session = session;
        _cleanup =
        [
            Group("Report_GroupFiles", "Report_GroupFilesNote", Art.Files, "temp", "logs", "appcache", "thumbs"),
            Group("Report_Browser", "Report_BrowserNote", Art.Web, "browser"),
        ];
        _others =
        [
            .. SampleCatalog.Leftovers.Select(e => new CheckRow(
                Text.NameOf(e), Loc.Get(e.NeedsElevation ? "Report_LeftoverAdminNote" : "Report_LeftoverNote"), "",
                [e], Planner.IsSelectedByDefault(e), Update, Art.Leftovers)),
            .. SampleCatalog.Startup.Select(e => new CheckRow(Text.NameOf(e), Loc.Get("Report_StartupNote"), "", [e], Planner.IsSelectedByDefault(e), Update, Art.Startup)),
        ];
        Load();
    }

    /// <summary>Takes the cleanup rows from the session's scan. Called again after each new scan.</summary>
    public void Load()
    {
        _scanned = _session?.Snapshot is not { } snapshot ? [] :
        [
            .. ScanPlans.Candidates(snapshot).Where(c => c.Risk != Risk.Protected).OrderBy(c => c.Risk).ThenByDescending(c => c.Bytes).Select(c =>
            {
                var entry = Planner.FromSelection([c], new HashSet<string> { c.Id }).Entries[0];
                return new CheckRow(
                    Loc.Get("Item_" + c.Id), Loc.Get("Impact_" + c.Id), Text.Size(c.Bytes), [entry],
                    _session.Chosen.Contains(c.Id), Tick, c.Id.StartsWith("browser.", StringComparison.Ordinal) ? Art.Web : Art.Files,
                    // With several places the count gets its own line, or it reads as the last one's.
                    c.Path.Contains('\n')
                        ? c.Path + Environment.NewLine + Loc.Format("Report_Files", c.Files)
                        : Loc.Format("Report_Location", c.Path, c.Files));
            }),
        ];
        OnPropertyChanged(string.Empty);
        ProcessCommand.NotifyCanExecuteChanged();
    }

    /// <summary>True on the classic "cleanup" tab, which shows only the files the scan found.</summary>
    [ObservableProperty]
    public partial bool CleanupOnly { get; set; }

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    public IReadOnlyList<CheckRow> Rows => CleanupOnly ? _scanned : [.. _cleanup, .. _others];

    public string Heading => CleanupOnly ? Loc.Get("Report_CleanupHeading") : Loc.Format("Report_Heading", Rows.Count);

    public string Subtitle => Loc.Get(
        !CleanupOnly ? "Report_Subtitle"
        : !_overlay.CanExecuteReal ? "Report_CleanupSubtitle"
        : _overlay.IsTestRoot ? "Report_CleanupTestSubtitle"
        : "Report_CleanupAlphaSubtitle");

    public string ProcessText => Loc.Get(!CleanupOnly ? "Report_Process" : _overlay.CanExecutePlan(Plan) ? "Report_Clean" : "Report_Preview");

    public string TotalText => Loc.Format("Report_Total", CleanupOnly ? Text.Size(Plan.ExactBytes ?? 0) : Text.Gb(Plan.TotalGb));

    private OperationPlan Plan => CleanupOnly
        ? _session?.Snapshot is { } snapshot ? ScanPlans.Plan(snapshot, _session.Chosen) : new([])
        : new(Rows.Where(r => r.IsChecked).SelectMany(r => r.Entries).ToList());

    partial void OnCleanupOnlyChanged(bool value)
    {
        OnPropertyChanged(string.Empty);
        ProcessCommand.NotifyCanExecuteChanged();
    }

    private void Tick()
    {
        foreach (var row in _scanned)
        {
            if (row.IsChecked)
            {
                _session!.Chosen.Add(row.Entries[0].Id);
            }
            else
            {
                _session!.Chosen.Remove(row.Entries[0].Id);
            }
        }

        Update();
    }

    private CheckRow Group(string titleKey, string noteKey, object picture, params string[] ids)
    {
        var items = SampleCatalog.Candidates.Where(c => ids.Contains(c.Id)).ToList();
        var entries = Planner.FromSelection(items, items.Select(c => c.Id).ToHashSet()).Entries;
        var details = string.Join(Environment.NewLine, items.Select(c => $"{Loc.Get("Item_" + c.Id)}  {Text.Gb(c.SizeGb)}  {c.Path}"));
        return new CheckRow(Loc.Get(titleKey), Loc.Get(noteKey), Text.Gb(items.Sum(c => c.SizeGb)), entries, true, Update, picture, details);
    }

    private void Update()
    {
        OnPropertyChanged(nameof(TotalText));
        ProcessCommand.NotifyCanExecuteChanged();
    }

    private bool CanProcess() => CleanupOnly
        ? _session?.Snapshot is { } s && s.Candidates.Any(c => c.Rule.Risk != Risk.Protected && _session.Chosen.Contains(c.Rule.Id))
        : Rows.Any(r => r.IsChecked);

    [RelayCommand(CanExecute = nameof(CanProcess))]
    private void Process()
    {
        if (CleanupOnly)
        {
            if (_overlay.CanExecuteReal && _session?.Snapshot is { } snapshot)
            {
                _overlay.RequestReal(Plan, snapshot);
            }
            else
            {
                _overlay.Preview(Plan);
            }
        }
        else
        {
            _overlay.Request(Plan);
        }
    }
}
