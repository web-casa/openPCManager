using System.IO;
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

public sealed class BoostRow : CheckRow
{
    public BoostRow(BackgroundApp app, double largest, Action changed)
        : base(Text.App(app.Id), Loc.Format("Boost_Cpu", app.CpuPercent), Text.Gb(app.MemoryGb),
            [new PlanEntry(app.Id, ActionKind.CloseApp)], false, changed)
    {
        Share = app.MemoryGb / largest;
    }

    public BoostRow(BackgroundAppGroup group, double largest, Action changed)
        : base(group.DisplayName, Loc.Format("Boost_Processes", group.ProcessCount), Text.Size(group.TotalWorkingSetBytes),
            [new PlanEntry(group.Id, ActionKind.CloseApp)], false, changed)
    {
        Group = group;
        Share = largest > 0 ? group.TotalWorkingSetBytes / largest : 0;
    }

    public BackgroundAppGroup? Group { get; }
    public double Share { get; }
}

public sealed partial class BoostViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IProcessReader? _reader;
    private readonly Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? _executeClose;
    private readonly int _currentPid;
    private readonly Func<int, IReadOnlySet<int>>? _ancestors;

    public BoostViewModel(
        OverlayViewModel overlay,
        IProcessReader? reader = null,
        Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? executeClose = null,
        int currentPid = 0,
        Func<int, IReadOnlySet<int>>? ancestors = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeClose = executeClose;
        _currentPid = currentPid > 0 ? currentPid : Environment.ProcessId;
        _ancestors = ancestors;
        Load();
    }

    public bool IsReal => _reader is not null && _executeClose is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<BoostRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial string Total { get; private set; } = "";

    [ObservableProperty]
    public partial string TotalNote { get; private set; } = "";

    public bool IsEmpty => IsReal && Rows.Count == 0;
    public bool HasRows => Rows.Count > 0;

    private List<BoostRow> TickedRows => Rows.Where(r => r.IsChecked).ToList();

    public string ActionText => CanApply() ? Loc.Format("Boost_Close", TickedRows.Count) : Loc.Get("Tick_None");

    public void Load()
    {
        if (!IsReal)
        {
            var largest = SampleLists.BackgroundApps.Max(a => a.MemoryGb);
            Rows = SampleLists.BackgroundApps.Select(a => new BoostRow(a, largest, Update)).ToList();
            Total = Text.Gb(HealthSnapshot.Sample.BackgroundMemoryGb);
            TotalNote = Loc.Format("Boost_Total", Rows.Count);
        }
        else
        {
            IReadOnlyList<BackgroundAppGroup> groups = [];
            try
            {
                var protectedPids = _ancestors?.Invoke(_currentPid);
                groups = ProcessPolicy.GroupUserApps(_reader!.ListCurrentUserProcesses(), _currentPid, protectedPids);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            var largest = groups.Select(g => (double)g.TotalWorkingSetBytes).DefaultIfEmpty(0).Max();
            Rows = groups.Select(g => new BoostRow(g, largest, Update)).ToList();
            Total = Text.Size(groups.Sum(g => g.TotalWorkingSetBytes));
            TotalNote = Loc.Format("Boost_Total", Rows.Count);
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

        var groups = TickedRows.Select(r => r.Group!).ToList();
        _overlay.RequestProcessClose(groups, _executeClose!, Load);
    }
}

public sealed class StartupRow : CheckRow
{
    public StartupRow(StartupItem item, Action changed)
        : base(Text.App(item.Id), Loc.Get("StartupSource_" + item.Source), "", [item.Entry], false, changed)
    {
        Impact = Loc.Get("StartupImpact_" + item.Impact);
        Tone = item.Impact switch
        {
            StartupImpact.High => Tone.Warn,
            StartupImpact.Medium => Tone.Brand,
            _ => Tone.Neutral,
        };
    }

    public StartupRow(StartupEntry entry, Action changed, bool machineHelperAvailable = false)
        : base(entry.Name, Loc.Get("StartupSourceKind_" + entry.Source), "", [new PlanEntry(entry.Id, ActionKind.DisableStartup)], false, changed)
    {
        Entry = entry;
        Impact = entry.IsProtected ? Loc.Get("Startup_ProtectedBadge")
            : entry.RequiresElevation && !machineHelperAvailable ? Loc.Get("Startup_AdminBadge")
            : entry.State == StartupEntryState.Disabled ? Loc.Get("Startup_Off")
            : Loc.Get("Startup_On");
        Tone = entry.IsProtected ? Tone.Neutral
            : entry.RequiresElevation ? Tone.Warn
            : entry.State == StartupEntryState.Disabled ? Tone.Neutral
            : Tone.Brand;
        RestoreActionName = $"{Loc.Get("History_Restore")}: {entry.Name}";
        MachineActionLabel = Loc.Get(entry.State == StartupEntryState.Disabled ? "Startup_RestoreAdmin" : "Startup_DisableAdmin");
        MachineActionName = $"{MachineActionLabel}: {entry.Name}";
    }

    public StartupEntry? Entry { get; }
    public string Impact { get; }
    public Tone Tone { get; }
    public string RestoreActionName { get; } = "";
    public string MachineActionLabel { get; } = "";
    public string MachineActionName { get; } = "";
}

public sealed partial class StartupViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IStartupReader? _reader;
    private readonly Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary>? _executeChange;
    private readonly Func<ApprovedHelperAction, StartupEntry, CancellationToken, HelperResponse>? _executeMachineStartup;
    private readonly Func<string, StartupBackupRecord?>? _readStartupBackup;

    public StartupViewModel(
        OverlayViewModel overlay,
        IStartupReader? reader = null,
        Func<ApprovedStartupChange, CancellationToken, StartupChangeSummary>? executeChange = null,
        Func<ApprovedHelperAction, StartupEntry, CancellationToken, HelperResponse>? executeMachineStartup = null,
        Func<string, StartupBackupRecord?>? readStartupBackup = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeChange = executeChange;
        _executeMachineStartup = executeMachineStartup;
        _readStartupBackup = readStartupBackup;
        Load();
    }

    public bool IsReal => _reader is not null && _executeChange is not null;
    public bool CanManageMachineStartup => IsReal && _executeMachineStartup is not null;

    [ObservableProperty]
    public partial IReadOnlyList<StartupRow> Suggested { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<StartupRow> Keep { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisabled))]
    public partial IReadOnlyList<StartupRow> Disabled { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMachineItems))]
    public partial IReadOnlyList<StartupRow> MachineItems { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReadOnly))]
    public partial IReadOnlyList<StartupRow> ReadOnly { get; private set; } = [];

    public bool HasDisabled => IsReal && Disabled.Count > 0;
    public bool HasMachineItems => CanManageMachineStartup && MachineItems.Count > 0;
    public bool HasReadOnly => IsReal && ReadOnly.Count > 0;
    public bool IsUserEmpty => IsReal && Suggested.Count == 0;
    public bool HasSuggested => Suggested.Count > 0;
    public bool ShowSampleSections => !IsReal;
    public string FirstSectionTitle => Loc.Get(IsReal ? "Startup_EnabledUser" : "Startup_Suggested");

    private List<StartupRow> TickedRows =>
        IsReal
            ? Suggested.Where(r => r.IsChecked).ToList()
            : Suggested.Concat(Keep).Where(r => r.IsChecked).ToList();

    public string ActionText => CanApply() ? Loc.Format("Startup_Disable", TickedRows.Count) : Loc.Get("Tick_None");

    public void Load()
    {
        if (!IsReal)
        {
            Suggested = SampleLists.Startup.Where(i => i.Suggested).Select(i => new StartupRow(i, Update)).ToList();
            Keep = SampleLists.Startup.Where(i => !i.Suggested).Select(i => new StartupRow(i, Update)).ToList();
            Disabled = [];
            MachineItems = [];
            ReadOnly = [];
        }
        else
        {
            IReadOnlyList<StartupEntry> entries = [];
            try
            {
                entries = _reader!.ListAll();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            Suggested = entries
                .Where(e => !e.IsProtected && !e.RequiresElevation && e.Scope == StartupScope.CurrentUser && e.State == StartupEntryState.Enabled)
                .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(e => new StartupRow(e, Update))
                .ToList();
            Keep = [];
            Disabled = entries
                .Where(e => !e.IsProtected && !e.RequiresElevation && e.Scope == StartupScope.CurrentUser && e.State == StartupEntryState.Disabled)
                .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(e => new StartupRow(e, Update))
                .ToList();
            if (CanManageMachineStartup)
            {
                MachineItems = entries
                    .Where(e => !e.IsProtected && e.Scope == StartupScope.Machine && StartupPolicy.IsMachineSource(e.Source))
                    .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(e => new StartupRow(e, Update, machineHelperAvailable: true))
                    .ToList();
                ReadOnly = entries
                    .Where(e => e.IsProtected || (e.RequiresElevation && (e.Scope != StartupScope.Machine || !StartupPolicy.IsMachineSource(e.Source))))
                    .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(e => new StartupRow(e, Update))
                    .ToList();
            }
            else
            {
                MachineItems = [];
                ReadOnly = entries
                    .Where(e => e.IsProtected || e.RequiresElevation || e.Scope != StartupScope.CurrentUser)
                    .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(e => new StartupRow(e, Update))
                    .ToList();
            }
        }

        Update();
        OnPropertyChanged(nameof(IsUserEmpty));
        OnPropertyChanged(nameof(HasSuggested));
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

        var entries = TickedRows.Select(r => r.Entry!).ToList();
        _overlay.RequestStartupChange(entries, StartupEntryState.Disabled, _executeChange!, Load);
    }

    [RelayCommand]
    private void Restore(StartupRow row)
    {
        if (!IsReal || row.Entry is not { } entry)
        {
            return;
        }

        _overlay.RequestStartupChange([entry], StartupEntryState.Enabled, _executeChange!, Load);
    }

    [RelayCommand]
    private void ToggleMachine(StartupRow row)
    {
        if (!CanManageMachineStartup || row.Entry is not { } entry || entry.IsProtected || entry.Scope != StartupScope.Machine)
        {
            return;
        }

        HelperRequest request;
        string summary;
        if (entry.State == StartupEntryState.Disabled)
        {
            _ = _readStartupBackup;
            request = HelperRequest.RestoreMachineStartup(entry);
            summary = Loc.Format("Startup_RestoreSummary", 1);
        }
        else
        {
            request = HelperRequest.DisableMachineStartup(entry);
            summary = Loc.Format("Startup_Disable", 1);
        }

        _overlay.RequestHelperAction(
            request,
            entry.Id,
            summary,
            [new ResultLine(entry.Name, "")],
            "Startup_MachineConfirmNote",
            (approved, cancel) => _executeMachineStartup!(approved, entry, cancel),
            Load);
    }
}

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

// A class, not a record: WPF keeps an accessibility node per equal item, and after a search it
// would hand a screen reader the node of the row that was removed.
public sealed class AppRow
{
    public AppRow(InstalledApp app, double share)
    {
        App = app;
        Share = share;
        Name = Text.App(app.Id);
        Initial = Name.TrimStart('[')[..1];
        SizeText = Text.Gb(app.SizeGb);
        Source = Loc.Get(app.FromStore ? "Uninstall_Store" : "Uninstall_Desktop");
        LastUsed = app.DaysUnused >= 30 ? Loc.Format("Uninstall_Unused", app.DaysUnused) : Loc.Get("Uninstall_Recent");
        AutomationId = "Uninstall_" + app.Id;
        ActionName = $"{Loc.Get("Uninstall_Action")} {Name}";
    }

    public AppRow(InstalledSoftware software, double share)
    {
        Software = software;
        Share = share;
        Name = software.Name;
        Initial = string.IsNullOrEmpty(software.Name) ? "?" : software.Name.TrimStart('[')[..1].ToUpperInvariant();
        SizeText = software.EstimatedBytes > 0 ? Text.Size(software.EstimatedBytes) : "—";
        Source = Loc.Get(software.Kind == AppInstallKind.Store ? "Uninstall_Store" : "Uninstall_Desktop");
        LastUsed = software.InstalledOn is { } d ? d.LocalDateTime.ToString("d")
            : !string.IsNullOrWhiteSpace(software.Publisher) ? software.Publisher
            : software.Version;
        IsProtected = software.IsProtected;
        AutomationId = "Uninstall_" + software.Id;
        ActionName = $"{Loc.Get("Uninstall_Action")} {Name}";
    }

    public InstalledApp? App { get; }
    public InstalledSoftware? Software { get; }
    public double Share { get; }
    public string Name { get; }
    public string Initial { get; }
    public string SizeText { get; }
    public string Source { get; }
    public string LastUsed { get; }
    public bool IsProtected { get; }
    public bool CanUninstallRow => !IsProtected;
    public string AutomationId { get; }
    public string ActionName { get; }
    public override string ToString() => Name;
}

public sealed partial class UninstallViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IInstalledAppReader? _reader;
    private readonly Func<ApprovedUninstall, CancellationToken, UninstallResult>? _executeUninstall;
    private readonly Action? _onOpenLeftovers;

    public UninstallViewModel(
        OverlayViewModel overlay,
        bool isElevated = false,
        IInstalledAppReader? reader = null,
        Func<ApprovedUninstall, CancellationToken, UninstallResult>? executeUninstall = null,
        Action? onOpenLeftovers = null)
    {
        _overlay = overlay;
        IsElevated = isElevated;
        _reader = reader;
        _executeUninstall = executeUninstall;
        _onOpenLeftovers = onOpenLeftovers;
        Rows = [];
        Shown = [];
        Load();
    }

    public bool IsReal => _reader is not null && _executeUninstall is not null;
    public bool HasLeftoverShortcut => _onOpenLeftovers is not null;
    public bool IsElevated { get; }
    public IReadOnlyList<AppRow> Rows { get; private set; }
    public string CountText => string.IsNullOrWhiteSpace(Search)
        ? (IsReal ? Loc.Format("Uninstall_RealCount", Rows.Count) : Loc.Format("Uninstall_Count", Rows.Count, HealthSnapshot.Sample.InstalledApps))
        : Loc.Format("Uninstall_Matches", Shown.Count, Rows.Count);
    public bool IsEmpty => Shown.Count == 0;
    public bool HasMatches => !IsEmpty;

    /// <summary>The rows matching the search, as new objects each time.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AppRow> Shown { get; private set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    public void Load()
    {
        if (!IsReal)
        {
            var largest = SampleLists.Apps.Max(a => a.SizeGb);
            Rows = SampleLists.Apps.Select(a => new AppRow(a, a.SizeGb / largest)).ToList();
        }
        else
        {
            IReadOnlyList<InstalledSoftware> apps = [];
            try
            {
                apps = _reader!.ListAll();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
            }

            var largest = apps.Select(a => (double)a.EstimatedBytes).DefaultIfEmpty(0).Max();
            Rows = apps.Select(a => new AppRow(a, largest > 0 ? a.EstimatedBytes / largest : 0)).ToList();
        }

        ApplyFilter();
    }

    [RelayCommand]
    private void Refresh() => Load();

    [RelayCommand]
    private void OpenLeftovers() => _onOpenLeftovers?.Invoke();

    partial void OnSearchChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = Search.Trim();
        Shown = [.. Rows
            .Where(r => query.Length == 0 || r.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(r => r.Software is { } s ? new AppRow(s, r.Share) : new AppRow(r.App!, r.Share))];
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(CountText));
    }

    private bool CanUninstall(AppRow? row) => !IsElevated && row is not null && !row.IsProtected;

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private void Uninstall(AppRow row)
    {
        if (IsElevated || row.IsProtected)
        {
            return;
        }

        if (!IsReal)
        {
            _overlay.Request(new OperationPlan([new PlanEntry(row.App!.Id, ActionKind.Uninstall)]));
            return;
        }

        _overlay.RequestUninstall(row.Software!, _executeUninstall!, Load);
    }
}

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
