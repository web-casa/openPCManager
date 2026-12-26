using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

// Speed up, startup apps, uninstall, leftovers and history. Sample data; every change goes
// through the shared confirmation like the other pages.

/// <summary>Rows to tick and one button that says how many are ticked, or that some have to be.</summary>
public abstract partial class TickPage(OverlayViewModel overlay, string actionKey) : ObservableObject
{
    protected abstract IEnumerable<CheckRow> AllRows { get; }

    private List<PlanEntry> Ticked => [.. AllRows.Where(r => r.IsChecked).SelectMany(r => r.Entries)];

    public string ActionText => CanApply() ? Loc.Format(actionKey, Ticked.Count) : Loc.Get("Tick_None");

    protected void Update()
    {
        // Rows report their first tick while the page is still being built.
        if (AllRows is not null)
        {
            OnPropertyChanged(nameof(ActionText));
            ApplyCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanApply() => Ticked.Count > 0;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply() => overlay.Request(new OperationPlan(Ticked));
}

public sealed class BoostRow(BackgroundApp app, double largest, Action changed) : CheckRow(
    Text.App(app.Id), Loc.Format("Boost_Cpu", app.CpuPercent), Text.Gb(app.MemoryGb),
    [new PlanEntry(app.Id, ActionKind.CloseApp)], false, changed)
{
    public double Share { get; } = app.MemoryGb / largest;
}

public sealed class BoostViewModel : TickPage
{
    public BoostViewModel(OverlayViewModel overlay) : base(overlay, "Boost_Close")
    {
        var largest = SampleLists.BackgroundApps.Max(a => a.MemoryGb);
        Rows = SampleLists.BackgroundApps.Select(a => new BoostRow(a, largest, Update)).ToList();
        Total = Text.Gb(HealthSnapshot.Sample.BackgroundMemoryGb);
        TotalNote = Loc.Format("Boost_Total", Rows.Count);
    }

    public IReadOnlyList<BoostRow> Rows { get; }
    public string Total { get; }
    public string TotalNote { get; }

    protected override IEnumerable<CheckRow> AllRows => Rows;
}

public sealed class StartupRow(StartupItem item, Action changed) : CheckRow(
    Text.App(item.Id), Loc.Get("StartupSource_" + item.Source), "", [item.Entry], false, changed)
{
    public string Impact { get; } = Loc.Get("StartupImpact_" + item.Impact);
    public Tone Tone { get; } = item.Impact switch
    {
        StartupImpact.High => Tone.Warn,
        StartupImpact.Medium => Tone.Brand,
        _ => Tone.Neutral,
    };
}

public sealed class StartupViewModel : TickPage
{
    public StartupViewModel(OverlayViewModel overlay) : base(overlay, "Startup_Disable")
    {
        Suggested = SampleLists.Startup.Where(i => i.Suggested).Select(i => new StartupRow(i, Update)).ToList();
        Keep = SampleLists.Startup.Where(i => !i.Suggested).Select(i => new StartupRow(i, Update)).ToList();
    }

    public IReadOnlyList<StartupRow> Suggested { get; }
    public IReadOnlyList<StartupRow> Keep { get; }

    protected override IEnumerable<CheckRow> AllRows => Suggested is null || Keep is null ? null! : Suggested.Concat(Keep);
}

public sealed class LeftoverRow(PlanEntry entry, LeftoverEvidence evidence, Action changed) : CheckRow(
    Text.NameOf(entry), Loc.Get(entry.NeedsElevation ? "Leftovers_Admin" : "Leftovers_Backup"), "",
    [entry], Planner.IsSelectedByDefault(entry), changed)
{
    public string Location { get; } = evidence.Location;
    public string MissingTarget { get; } = evidence.MissingTarget;
    public bool NeedsElevation { get; } = entry.NeedsElevation;
}

public sealed class LeftoversViewModel : TickPage
{
    public LeftoversViewModel(OverlayViewModel overlay) : base(overlay, "Leftovers_Remove") =>
        Rows = SampleCatalog.Leftovers
            .Select(e => new LeftoverRow(e, SampleLists.Evidence.Single(x => x.Id == e.Id), Update)).ToList();

    public IReadOnlyList<LeftoverRow> Rows { get; }

    protected override IEnumerable<CheckRow> AllRows => Rows;
}

// A class, not a record: WPF keeps an accessibility node per equal item, and after a search it
// would hand a screen reader the node of the row that was removed.
public sealed class AppRow(InstalledApp app, double share)
{
    public InstalledApp App { get; } = app;
    public double Share { get; } = share;
    public string Name { get; } = Text.App(app.Id);
    public string Initial => Name.TrimStart('[')[..1];
    public string SizeText { get; } = Text.Gb(app.SizeGb);
    public string Source { get; } = Loc.Get(app.FromStore ? "Uninstall_Store" : "Uninstall_Desktop");
    public string LastUsed { get; } = app.DaysUnused >= 30 ? Loc.Format("Uninstall_Unused", app.DaysUnused) : Loc.Get("Uninstall_Recent");
    public string AutomationId => "Uninstall_" + App.Id;
    public string ActionName => $"{Loc.Get("Uninstall_Action")} {Name}";
    public override string ToString() => Name;
}

public sealed partial class UninstallViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;

    public UninstallViewModel(OverlayViewModel overlay)
    {
        _overlay = overlay;
        var largest = SampleLists.Apps.Max(a => a.SizeGb);
        Rows = SampleLists.Apps.Select(a => new AppRow(a, a.SizeGb / largest)).ToList();
        Shown = Rows;
    }

    public IReadOnlyList<AppRow> Rows { get; }
    public string CountText => string.IsNullOrWhiteSpace(Search)
        ? Loc.Format("Uninstall_Count", Rows.Count, HealthSnapshot.Sample.InstalledApps)
        : Loc.Format("Uninstall_Matches", Shown.Count, Rows.Count);
    public bool IsEmpty => Shown.Count == 0;
    public bool HasMatches => !IsEmpty;

    /// <summary>The rows matching the search, as new objects each time.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AppRow> Shown { get; private set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    partial void OnSearchChanged(string value)
    {
        Shown = [.. Rows.Where(r => r.Name.Contains(value.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .Select(r => new AppRow(r.App, r.Share))];
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(CountText));
    }

    [RelayCommand]
    private void Uninstall(AppRow row) => _overlay.Request(new OperationPlan([new PlanEntry(row.App.Id, ActionKind.Uninstall)]));
}

public sealed record HistoryRow(HistoryRecord Record, string Day, string Time, string Title, string Detail, string Status, SymbolRegular Icon)
{
    public bool CanRestore => Record.RestoreDaysLeft is not null;
    public string AutomationId => $"History_{Record.Id}_{Record.DaysAgo}";
    public string ActionName => $"{Loc.Get("History_Restore")}: {Title}";
    public override string ToString() => $"{Day} {Time} {Title}";
}

public sealed record QuarantineRow(string Id, string Title, string Detail, string Status, string AutomationId, string ActionName)
{
    public override string ToString() => $"{Title} {Detail}";
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly OperationJournal? _journal;
    private readonly QuarantineStore? _quarantine;
    private long _quarantineBytes;

    public HistoryViewModel(OverlayViewModel overlay, OperationJournal? journal = null, QuarantineStore? quarantine = null)
    {
        _overlay = overlay;
        _journal = journal;
        _quarantine = quarantine;
        Load();
    }

    public bool IsReal => _journal is not null || _quarantine is not null;

    [ObservableProperty]
    public partial IReadOnlyList<IGrouping<string, HistoryRow>> Days { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<QuarantineRow> QuarantineItems { get; private set; } = [];

    [ObservableProperty]
    public partial string ActionMessage { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HistoryLoadFailed { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(QuarantineSummary))]
    public partial bool QuarantineLoadFailed { get; private set; }

    public bool HasActionMessage => ActionMessage.Length > 0;
    public bool HasQuarantine => IsReal && QuarantineItems.Count > 0;
    public bool CanEmptyQuarantine => IsReal && _quarantine is not null && QuarantineItems.Count > 0;
    public bool IsEmpty => IsReal && !HistoryLoadFailed && !QuarantineLoadFailed && Days.Count == 0 && QuarantineItems.Count == 0;
    public bool HasDays => Days.Count > 0;
    public string QuarantineSummary => QuarantineLoadFailed && QuarantineItems.Count == 0
        ? Loc.Get("History_QuarantineLoadFailed")
        : QuarantineLoadFailed
            ? $"{Loc.Format("History_QuarantineSize", QuarantineItems.Count, Text.Size(_quarantineBytes))} · {Loc.Get("History_QuarantineLoadFailed")}"
            : QuarantineItems.Count == 0
                ? Loc.Get("History_QuarantineEmpty")
                : Loc.Format("History_QuarantineSize", QuarantineItems.Count, Text.Size(_quarantineBytes));
    public string QuarantineNote => Loc.Get("History_QuarantineNote");

    public void Load()
    {
        if (!IsReal)
        {
            HistoryLoadFailed = false;
            QuarantineLoadFailed = false;
            Days = SampleLists.History.Select(ToRow).GroupBy(r => r.Day).ToList();
            QuarantineItems = [];
            _quarantineBytes = 0;
        }
        else
        {
            try
            {
                var hasUnreadable = false;
                var operations = _journal is not null ? _journal.LoadAll(out hasUnreadable) : [];
                Days = operations.Select(ToRealRow).GroupBy(r => r.Day).ToList();
                HistoryLoadFailed = hasUnreadable;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Days = [];
                HistoryLoadFailed = true;
            }

            try
            {
                var hasUnreadableQuarantine = false;
                var entries = _quarantine is not null ? _quarantine.List(out hasUnreadableQuarantine) : [];
                _quarantineBytes = _quarantine?.TotalBytes() ?? 0;
                QuarantineItems = entries.Select(ToQuarantineRow).ToList();
                QuarantineLoadFailed = hasUnreadableQuarantine;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _quarantineBytes = 0;
                QuarantineItems = [];
                QuarantineLoadFailed = true;
            }
        }

        OnPropertyChanged(nameof(HasQuarantine));
        OnPropertyChanged(nameof(CanEmptyQuarantine));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasDays));
        OnPropertyChanged(nameof(QuarantineSummary));
        EmptyQuarantineCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Reload() => Load();

    partial void OnActionMessageChanged(string value) => OnPropertyChanged(nameof(HasActionMessage));

    private static HistoryRow ToRealRow(JournalOperation op)
    {
        var local = op.StartedAt.ToLocalTime();
        var day = local.Date == DateTime.Today ? Loc.Get("History_Today") : local.ToString("M");
        var doneCount = op.Items.Count(i => i.State is JournalItemState.Deleted or JournalItemState.Quarantined);
        var parts = new List<string> { Loc.Format("History_Items", doneCount) };
        if (op.ProcessedBytes > 0)
        {
            parts.Add(Text.Size(op.ProcessedBytes));
        }

        if (op.NotStartedFiles > 0)
        {
            parts.Add(Loc.Format("History_NotStarted", op.NotStartedFiles));
        }

        var status = Loc.Get("History_Status" + op.Status);
        var record = new HistoryRecord("real_clean", (int)(DateTime.Today - local.Date).TotalDays, TimeOnly.FromDateTime(local.DateTime), doneCount, 0, null);
        return new(record, day, local.ToString("t"), Loc.Get("History_RealClean"), string.Join(" · ", parts), status, SymbolRegular.Broom24);
    }

    private static QuarantineRow ToQuarantineRow(QuarantineEntry entry)
    {
        var title = Loc.Format("History_QuarantineItem", Loc.Get("Item_" + entry.RuleId));
        var daysLeft = Math.Max(0, (int)Math.Ceiling((entry.ExpiresAt - DateTimeOffset.UtcNow).TotalDays));
        return new(
            entry.Id,
            title,
            Text.Size(entry.Bytes),
            Loc.Format("History_Left", daysLeft),
            $"Quarantine_Restore_{entry.Id}",
            $"{Loc.Get("History_Restore")}: {title}");
    }

    private static HistoryRow ToRow(HistoryRecord record)
    {
        var items = Loc.Format("History_Items", record.Items);
        return new(
            record,
            record.DaysAgo == 0 ? Loc.Get("History_Today") : DateTime.Today.AddDays(-record.DaysAgo).ToString("M"),
            record.At.ToString("t"),
            Loc.Get("History_" + record.Id),
            record.SizeGb > 0 ? $"{items} · {Text.Gb(record.SizeGb)}" : items,
            record.RestoreDaysLeft is int days ? Loc.Format("History_Left", days) : Loc.Get("History_Final"),
            record.Id switch
            {
                "startup" => SymbolRegular.Power24,
                "leftover" => SymbolRegular.Shield24,
                "dumps" => SymbolRegular.Archive24,
                "uninstall" => SymbolRegular.AppsList24,
                _ => SymbolRegular.Broom24,
            });
    }

    [RelayCommand]
    private void Restore(HistoryRow row) =>
        _overlay.Request(new OperationPlan([new PlanEntry(row.Record.Id, ActionKind.Restore)]));

    [RelayCommand]
    private void RestoreQuarantine(QuarantineRow row)
    {
        if (_quarantine is null)
        {
            return;
        }

        try
        {
            var result = _quarantine.Restore(row.Id);
            ActionMessage = result.Status switch
            {
                RestoreStatus.Restored => Loc.Get("History_RestoreOk"),
                RestoreStatus.TargetExists => Loc.Get("History_RestoreExists"),
                _ => Loc.Get("History_RestoreFailed"),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ActionMessage = Loc.Get("History_RestoreFailed");
        }

        Load();
    }

    [RelayCommand(CanExecute = nameof(CanEmptyQuarantine))]
    private void EmptyQuarantine()
    {
        if (_quarantine is null || QuarantineItems.Count == 0)
        {
            return;
        }

        var ids = QuarantineItems.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _overlay.RequestEmptyQuarantine(ids, _quarantineBytes, (frozenIds, cancel) => _quarantine.Empty(frozenIds, cancel));
    }
}
