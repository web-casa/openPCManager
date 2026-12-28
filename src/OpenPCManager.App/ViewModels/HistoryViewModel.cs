using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.Uninstall;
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
