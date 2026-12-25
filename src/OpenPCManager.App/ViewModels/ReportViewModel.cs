using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed partial class ReportViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IReadOnlyList<CheckRow> _cleanup;
    private readonly IReadOnlyList<CheckRow> _others;

    public ReportViewModel(OverlayViewModel overlay)
    {
        _overlay = overlay;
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
    }

    /// <summary>True on the classic "cleanup" tab, which shows only the junk files.</summary>
    [ObservableProperty]
    public partial bool CleanupOnly { get; set; }

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    public IReadOnlyList<CheckRow> Rows => CleanupOnly ? _cleanup : [.. _cleanup, .. _others];

    public string Heading => CleanupOnly ? Loc.Get("Report_CleanupHeading") : Loc.Format("Report_Heading", Rows.Count);

    public string TotalText => Loc.Format("Report_Total", Text.Gb(Plan.TotalGb));

    private OperationPlan Plan => new(Rows.Where(r => r.IsChecked).SelectMany(r => r.Entries).ToList());

    partial void OnCleanupOnlyChanged(bool value) => OnPropertyChanged(string.Empty);

    private CheckRow Group(string titleKey, string noteKey, string picture, params string[] ids)
    {
        var items = SampleCatalog.Candidates.Where(c => ids.Contains(c.Id)).ToList();
        var entries = Planner.FromSelection(items, items.Select(c => c.Id).ToHashSet()).Entries;
        var details = string.Join(Environment.NewLine, items.Select(c => $"{Loc.Get("Item_" + c.Id)}  {Text.Gb(c.SizeGb)}  {c.Path}"));
        return new CheckRow(Loc.Get(titleKey), Loc.Get(noteKey), Text.Gb(items.Sum(c => c.SizeGb)), entries, true, Update, picture, details);
    }

    private void Update() => OnPropertyChanged(nameof(TotalText));

    [RelayCommand]
    private void Process() => _overlay.Request(Plan);
}
