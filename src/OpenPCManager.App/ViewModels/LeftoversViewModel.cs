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


public sealed class LeftoverRow : CheckRow
{
    public LeftoverRow(PlanEntry entry, LeftoverEvidence evidence, Action changed)
        : base(Text.NameOf(entry), Loc.Get(entry.NeedsElevation ? "Leftovers_Admin" : "Leftovers_Backup"), "",
            [entry], Planner.IsSelectedByDefault(entry), changed)
    {
        Location = evidence.Location;
        MissingTarget = evidence.MissingTarget;
        NeedsElevation = entry.NeedsElevation;
    }

    public LeftoverRow(LeftoverItem item, Action changed, bool machineHelperAvailable = false)
        : base(item.Name, Loc.Get(item.RequiresElevation ? "Startup_AdminBadge" : "Leftovers_Backup"), "",
            [new PlanEntry(item.Id, ActionKind.RemoveLeftover, NeedsElevation: item.RequiresElevation)],
            !machineHelperAvailable && LeftoverPolicy.IsDefaultSelected(item), changed)
    {
        Item = item;
        Location = item.Location;
        MissingTarget = item.MissingTarget;
        NeedsElevation = item.RequiresElevation;
        KindLabel = Loc.Get("LeftoverKind_" + item.Kind);
        IsMachineHelperAvailable = machineHelperAvailable;
        MachineActionLabel = Loc.Get(item.Kind switch
        {
            LeftoverKind.BrokenService => "Leftovers_DisableServiceAdmin",
            LeftoverKind.ScheduledTaskMachine => "Leftovers_DisableTaskAdmin",
            _ => "Leftovers_RemoveAdmin",
        });
        MachineAutomationId = $"Leftover_Admin_{item.Id}";
        MachineActionName = $"{MachineActionLabel}: {item.Name}";
    }

    public LeftoverItem? Item { get; }
    public string Location { get; }
    public string MissingTarget { get; }
    public bool NeedsElevation { get; }
    public string KindLabel { get; } = "";
    public bool IsMachineHelperAvailable { get; }
    public string MachineActionLabel { get; } = "";
    public string MachineAutomationId { get; } = "";
    public string MachineActionName { get; } = "";
}

public sealed record LeftoverBackupRow(
    LeftoverBackupRecord Record,
    string Title,
    string Detail,
    string ActionName,
    string AutomationId,
    bool IsAdminBackup = false,
    string ButtonText = "",
    bool CanRestore = true)
{
    public override string ToString() => $"{Title} {Detail}";
}

public sealed partial class LeftoversViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly ILeftoverReader? _reader;
    private readonly Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? _executeRemove;
    private readonly Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? _executeRestore;
    private readonly Func<IReadOnlyList<LeftoverBackupRecord>>? _loadBackups;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineLeftover;
    private readonly Func<IReadOnlyList<LeftoverBackupRecord>>? _loadAdminBackups;

    public LeftoversViewModel(
        OverlayViewModel overlay,
        ILeftoverReader? reader = null,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? executeRemove = null,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? executeRestore = null,
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadBackups = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineLeftover = null,
        Func<IReadOnlyList<LeftoverBackupRecord>>? loadAdminBackups = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeRemove = executeRemove;
        _executeRestore = executeRestore;
        _loadBackups = loadBackups;
        _executeMachineLeftover = executeMachineLeftover;
        _loadAdminBackups = loadAdminBackups;
        Load();
    }

    public bool IsReal => _reader is not null && _executeRemove is not null;
    public bool CanManageMachineLeftovers => IsReal && _executeMachineLeftover is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<LeftoverRow> Rows { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasMachineRows))]
    public partial IReadOnlyList<LeftoverRow> MachineRows { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackups))]
    public partial IReadOnlyList<LeftoverBackupRow> Backups { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasReadOnly))]
    public partial IReadOnlyList<LeftoverRow> ReadOnlyRows { get; private set; } = [];

    public bool IsEmpty => IsReal && Rows.Count == 0 && MachineRows.Count == 0 && ReadOnlyRows.Count == 0;
    public bool HasRows => Rows.Count > 0;
    public bool HasMachineRows => CanManageMachineLeftovers && MachineRows.Count > 0;
    public bool HasReadOnly => IsReal && ReadOnlyRows.Count > 0;
    public bool HasBackups => IsReal && Backups.Count > 0;

    private List<LeftoverRow> TickedRows => Rows.Where(r => r.IsChecked).ToList();

    public string ActionText => CanApply() ? Loc.Format("Leftovers_Remove", TickedRows.Count) : Loc.Get("Tick_None");

    public void Load()
    {
        if (!IsReal)
        {
            Rows = SampleCatalog.Leftovers
                .Select(e => new LeftoverRow(e, SampleLists.Evidence.Single(x => x.Id == e.Id), Update))
                .ToList();
            MachineRows = [];
            ReadOnlyRows = [];
            Backups = [];
        }
        else
        {
            IReadOnlyList<LeftoverItem> all = [];
            try
            {
                all = _reader!.ListAll();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            Rows = all
                .Where(i => i.Scope == LeftoverScope.CurrentUser && !i.RequiresElevation)
                .Select(i => new LeftoverRow(i, Update))
                .ToList();

            var elevatedItems = all
                .Where(i => i.Scope != LeftoverScope.CurrentUser || i.RequiresElevation)
                .ToList();

            if (CanManageMachineLeftovers)
            {
                MachineRows = elevatedItems
                    .Where(i => i.Scope == LeftoverScope.Machine && !LeftoverPolicy.IsProtectedTargetOrName(i.Name, i.MissingTarget, i.ServiceName ?? i.TaskPath))
                    .Select(i => new LeftoverRow(i, Update, machineHelperAvailable: true))
                    .ToList();
                var machineIds = MachineRows.Select(r => r.Item!.Id).ToHashSet(StringComparer.Ordinal);
                ReadOnlyRows = elevatedItems
                    .Where(i => !machineIds.Contains(i.Id))
                    .Select(i => new LeftoverRow(i, Update))
                    .ToList();
            }
            else
            {
                MachineRows = [];
                ReadOnlyRows = elevatedItems
                    .Select(i => new LeftoverRow(i, Update))
                    .ToList();
            }

            IReadOnlyList<LeftoverBackupRecord> userRaw = [];
            try
            {
                userRaw = _loadBackups?.Invoke() ?? [];
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            IReadOnlyList<LeftoverBackupRecord> adminRaw = [];
            try
            {
                adminRaw = _loadAdminBackups?.Invoke() ?? [];
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            var userRecords = userRaw.Select(r => (Record: r, IsAdmin: false));
            var adminRecords = adminRaw.Select(r => (Record: r, IsAdmin: true));
            Backups = userRecords
                .Concat(adminRecords)
                .OrderByDescending(x => x.Record.BackedUpAt)
                .Select(x =>
                {
                    var r = x.Record;
                    var daysLeft = Math.Max(0, (int)Math.Ceiling((r.ExpiresAt - DateTimeOffset.UtcNow).TotalDays));
                    var btnText = Loc.Get(x.IsAdmin ? "Leftovers_RestoreAdmin" : "History_Restore");
                    return new LeftoverBackupRow(
                        r,
                        r.Name,
                        $"{r.Location} · {Loc.Format("History_Left", daysLeft)}",
                        $"{btnText}: {r.Name}",
                        $"Leftover_Restore_{r.Id}",
                        IsAdminBackup: x.IsAdmin,
                        ButtonText: btnText,
                        CanRestore: !x.IsAdmin || CanManageMachineLeftovers);
                })
                .ToList();
        }

        Update();
    }

    [RelayCommand]
    private void Refresh() => Load();

    private void Update()
    {
        OnPropertyChanged(nameof(ActionText));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private bool CanApply() => TickedRows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        if (!IsReal)
        {
            _overlay.Request(new OperationPlan(TickedRows.SelectMany(r => r.Entries).ToList()));
            return;
        }

        var items = TickedRows.Select(r => r.Item!).ToList();
        _overlay.RequestLeftoverChange(items, _executeRemove!, Load);
    }

    [RelayCommand]
    private void HandleMachine(LeftoverRow row)
    {
        if (!CanManageMachineLeftovers || row.Item is not { Scope: LeftoverScope.Machine } item)
        {
            return;
        }

        var isService = item.Kind == LeftoverKind.BrokenService;
        var request = isService
            ? HelperRequest.DisableBrokenService(item)
            : HelperRequest.RemoveMachineLeftover(item);
        var noteKey = isService ? "Leftovers_ServiceConfirmNote" : "Leftovers_MachineConfirmNote";
        _overlay.RequestHelperAction(
            request,
            item.Id,
            $"{row.MachineActionLabel}: {item.Name}",
            [new ResultLine(item.Name, "")],
            noteKey,
            (approved, cancel) => _executeMachineLeftover!(approved, cancel),
            Load);
    }

    [RelayCommand]
    private void RestoreBackup(LeftoverBackupRow row)
    {
        if (!IsReal)
        {
            return;
        }

        if (row.IsAdminBackup)
        {
            if (!CanManageMachineLeftovers)
            {
                return;
            }

            var request = row.Record.Kind == LeftoverKind.BrokenService
                ? HelperRequest.RestoreServiceStart(row.Record.Id)
                : HelperRequest.RestoreMachineLeftover(row.Record.Id);
            _overlay.RequestHelperAction(
                request,
                row.Record.Id,
                Loc.Format("Leftovers_RestoreSummary", row.Record.Name),
                [new ResultLine(row.Record.Name, "")],
                "Leftovers_RestoreAdminNote",
                (approved, cancel) => _executeMachineLeftover!(approved, cancel),
                Load);
            return;
        }

        if (_executeRestore is null)
        {
            return;
        }

        _overlay.RequestLeftoverRestore(row.Record, _executeRestore, Load);
    }
}
