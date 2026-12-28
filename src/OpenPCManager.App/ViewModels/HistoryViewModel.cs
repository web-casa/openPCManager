using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Recovery;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public sealed record HistoryRow(HistoryRecord Record, string Day, string Time, string Title, string Detail, string Status, SymbolRegular Icon)
{
    public bool CanRestore => Record.RestoreDaysLeft is not null;
    public string AutomationId => $"History_{Record.Id}_{Record.DaysAgo}";
    public string ActionName => $"{Loc.Get("History_Restore")}: {Title}";
    public override string ToString() => $"{Day} {Time} {Title}";
}

public sealed record QuarantineRow(string Id, string Title, string Detail, string Status, string AutomationId, string ActionName, long Bytes = 0)
{
    public override string ToString() => $"{Title} {Detail}";
}

public sealed record RecoveryItemRow(
    RecoveryCenterItem Item,
    string TimeText,
    string CapabilityLabel,
    Tone CapabilityTone,
    string ActionLabel,
    bool CanAct,
    SymbolRegular Icon)
{
    public string Title => Item.Title;
    public string Detail => string.IsNullOrWhiteSpace(Item.ExpiryText)
        ? Item.Detail
        : $"{Item.Detail} · {Item.ExpiryText}";
    public string AutomationId => $"Recovery_{Item.Source}_{Item.Id}";
    public override string ToString() => $"{Title} {Detail}";
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly OperationJournal? _journal;
    private readonly QuarantineStore? _quarantine;
    private readonly Func<IReadOnlyList<RecoveryCenterItem>>? _loadRecoveryItems;
    private readonly Action<RecoveryCenterItem>? _invokeRecoveryAction;
    private readonly List<RecoveryCenterItem> _allRecoveryItems = [];
    private long _quarantineBytes;

    public HistoryViewModel(
        OverlayViewModel overlay,
        OperationJournal? journal = null,
        QuarantineStore? quarantine = null,
        Func<IReadOnlyList<RecoveryCenterItem>>? loadRecoveryItems = null,
        Action<RecoveryCenterItem>? invokeRecoveryAction = null)
    {
        _overlay = overlay;
        _journal = journal;
        _quarantine = quarantine;
        _loadRecoveryItems = loadRecoveryItems;
        _invokeRecoveryAction = invokeRecoveryAction;
        Load();
    }

    public bool IsReal => _journal is not null || _quarantine is not null;

    [ObservableProperty]
    public partial IReadOnlyList<IGrouping<string, HistoryRow>> Days { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<QuarantineRow> QuarantineItems { get; private set; } = [];

    public ObservableCollection<RecoveryItemRow> FilteredRecoveryItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllCategory))]
    [NotifyPropertyChangedFor(nameof(IsQuarantineCategory))]
    [NotifyPropertyChangedFor(nameof(IsSystemCategory))]
    [NotifyPropertyChangedFor(nameof(IsLogsCategory))]
    public partial RecoveryCategory SelectedCategory { get; set; } = RecoveryCategory.All;

    public bool IsAllCategory => SelectedCategory == RecoveryCategory.All;
    public bool IsQuarantineCategory => SelectedCategory == RecoveryCategory.Quarantine;
    public bool IsSystemCategory => SelectedCategory == RecoveryCategory.SystemSettings;
    public bool IsLogsCategory => SelectedCategory == RecoveryCategory.CleanupLog;

    [ObservableProperty]
    public partial string TotalBackupCountText { get; private set; } = "0";

    [ObservableProperty]
    public partial string ReversibleCountText { get; private set; } = "0";

    [ObservableProperty]
    public partial string QuarantineSizeSummaryText { get; private set; } = "0 KB";

    public bool HasRecoveryCenter => _allRecoveryItems.Count > 0 || _loadRecoveryItems is not null;
    public bool HasFilteredRecoveryItems => FilteredRecoveryItems.Count > 0;
    public bool IsRecoveryCategoryEmpty => HasRecoveryCenter && FilteredRecoveryItems.Count == 0;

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

        LoadRecoveryCenterItems();

        OnPropertyChanged(nameof(HasQuarantine));
        OnPropertyChanged(nameof(CanEmptyQuarantine));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasDays));
        OnPropertyChanged(nameof(QuarantineSummary));
        EmptyQuarantineCommand.NotifyCanExecuteChanged();
    }

    private void LoadRecoveryCenterItems()
    {
        _allRecoveryItems.Clear();

        if (_loadRecoveryItems is not null)
        {
            try
            {
                _allRecoveryItems.AddRange(_loadRecoveryItems());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
        }
        else if (IsReal)
        {
            foreach (var q in QuarantineItems)
            {
                _allRecoveryItems.Add(new RecoveryCenterItem(
                    q.Id,
                    RecoverySourceKind.Quarantine,
                    RecoveryCategory.Quarantine,
                    DateTimeOffset.UtcNow,
                    q.Title,
                    q.Detail,
                    RecoveryCapability.DirectRestore,
                    q.Id,
                    q.Status,
                    q.Bytes));
            }

            foreach (var row in Days.SelectMany(g => g))
            {
                var isRecycle = row.Title == Loc.Get("History_RecycledLargeFiles")
                    || row.Title == Loc.Get("History_RecycledDuplicates");
                _allRecoveryItems.Add(new RecoveryCenterItem(
                    row.AutomationId,
                    RecoverySourceKind.OperationLog,
                    RecoveryCategory.CleanupLog,
                    DateTimeOffset.Now.AddDays(-row.Record.DaysAgo),
                    row.Title,
                    row.Detail,
                    isRecycle ? RecoveryCapability.RecycleBinOnly : RecoveryCapability.Irreversible,
                    ExpiryText: row.Status));
            }
        }

        var ordered = _allRecoveryItems.OrderByDescending(i => i.TimestampUtc).ToList();
        _allRecoveryItems.Clear();
        _allRecoveryItems.AddRange(ordered);

        TotalBackupCountText = _allRecoveryItems.Count.ToString();
        ReversibleCountText = _allRecoveryItems.Count(i => i.IsReversible).ToString();
        QuarantineSizeSummaryText = Text.Size(_quarantineBytes);
        OnPropertyChanged(nameof(HasRecoveryCenter));
        ApplyRecoveryFilter();
    }

    [RelayCommand]
    private void SelectCategory(RecoveryCategory category)
    {
        SelectedCategory = category;
        ApplyRecoveryFilter();
    }

    private void ApplyRecoveryFilter()
    {
        FilteredRecoveryItems.Clear();
        var items = SelectedCategory == RecoveryCategory.All
            ? _allRecoveryItems
            : _allRecoveryItems.Where(i => i.Category == SelectedCategory);

        foreach (var item in items.Take(40))
        {
            var (capLabel, capTone, actionLabel, canAct) = item.Capability switch
            {
                RecoveryCapability.DirectRestore => (
                    Loc.Get("Recovery_Cap_DirectRestore"),
                    Tone.Good,
                    Loc.Get("History_Restore"),
                    item.Source == RecoverySourceKind.Quarantine ? _quarantine is not null : _invokeRecoveryAction is not null),
                RecoveryCapability.ManageInPage => (
                    Loc.Get("Recovery_Cap_ManageInPage"),
                    Tone.Brand,
                    Loc.Get("Recovery_ActionOpen"),
                    _invokeRecoveryAction is not null),
                RecoveryCapability.InstalledOnly => (
                    Loc.Get("Recovery_Cap_InstalledOnly"),
                    Tone.Neutral,
                    "",
                    false),
                RecoveryCapability.RecycleBinOnly => (
                    Loc.Get("Recovery_Cap_RecycleBinOnly"),
                    Tone.Warn,
                    "",
                    false),
                _ => (
                    Loc.Get("Recovery_Cap_Irreversible"),
                    Tone.Neutral,
                    "",
                    false),
            };

            var icon = item.Source switch
            {
                RecoverySourceKind.Quarantine => SymbolRegular.Archive24,
                RecoverySourceKind.EnvPathUser or RecoverySourceKind.EnvPathMachine => SymbolRegular.Wrench24,
                RecoverySourceKind.HostsSnapshot => SymbolRegular.Globe24,
                RecoverySourceKind.NetworkProxy => SymbolRegular.Globe24,
                RecoverySourceKind.StartupBackup => SymbolRegular.Power24,
                RecoverySourceKind.ServiceBackup => SymbolRegular.Settings24,
                RecoverySourceKind.HardeningBackup => SymbolRegular.Shield24,
                RecoverySourceKind.ContextMenuBackup => SymbolRegular.PanelRight24,
                RecoverySourceKind.LeftoverBackup => SymbolRegular.Shield24,
                _ => SymbolRegular.Broom24,
            };

            FilteredRecoveryItems.Add(new RecoveryItemRow(
                item,
                item.TimestampUtc.ToLocalTime().ToString("g"),
                capLabel,
                capTone,
                actionLabel,
                canAct,
                icon));
        }

        OnPropertyChanged(nameof(HasFilteredRecoveryItems));
        OnPropertyChanged(nameof(IsRecoveryCategoryEmpty));
    }

    [RelayCommand]
    private void InvokeRecovery(RecoveryItemRow? row)
    {
        if (row is null || !row.CanAct)
        {
            return;
        }

        if (row.Item.Source == RecoverySourceKind.Quarantine && row.Item.Capability == RecoveryCapability.DirectRestore && _invokeRecoveryAction is null)
        {
            var match = QuarantineItems.FirstOrDefault(q => q.Id == row.Item.Id);
            if (match is not null)
            {
                RestoreQuarantine(match);
            }

            return;
        }

        _invokeRecoveryAction?.Invoke(row.Item);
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
        var (titleKey, icon) = op.PlanId switch
        {
            "recycle-largefile" => ("History_RecycledLargeFiles", SymbolRegular.Delete24),
            "recycle-duplicatefile" => ("History_RecycledDuplicates", SymbolRegular.Delete24),
            _ => ("History_RealClean", SymbolRegular.Broom24),
        };
        var record = new HistoryRecord("real_clean", (int)(DateTime.Today - local.Date).TotalDays, TimeOnly.FromDateTime(local.DateTime), doneCount, 0, null);
        return new(record, day, local.ToString("t"), Loc.Get(titleKey), string.Join(" · ", parts), status, icon);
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
            $"{Loc.Get("History_Restore")}: {title}",
            entry.Bytes);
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

        _overlay.RequestRestoreQuarantine(
            row.Id,
            row.Title,
            row.Bytes,
            (approved, cancel) => _quarantine.Restore(approved, cancel),
            message =>
            {
                ActionMessage = message;
                Load();
            });
    }

    [RelayCommand(CanExecute = nameof(CanEmptyQuarantine))]
    private void EmptyQuarantine()
    {
        if (_quarantine is null || QuarantineItems.Count == 0)
        {
            return;
        }

        var ids = QuarantineItems.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _overlay.RequestEmptyQuarantine(ids, _quarantineBytes, (approved, cancel) => _quarantine.Empty(approved, cancel));
    }
}
