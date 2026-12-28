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

public sealed partial class BoostRow : CheckRow
{
    public BoostRow(BackgroundApp app, double largest, Action changed)
        : base(Text.App(app.Id), Loc.Format("Boost_Cpu", app.CpuPercent), Text.Gb(app.MemoryGb),
            [new PlanEntry(app.Id, ActionKind.CloseApp)], false, changed)
    {
        Share = app.MemoryGb / largest;
    }

    public BoostRow(BackgroundAppGroup group, double largest, Action changed, bool hasDetailInspector = false)
        : base(group.DisplayName, Loc.Format("Boost_Processes", group.ProcessCount), Text.Size(group.TotalWorkingSetBytes),
            [new PlanEntry(group.Id, ActionKind.CloseApp)], false, changed)
    {
        Group = group;
        Share = largest > 0 ? group.TotalWorkingSetBytes / largest : 0;
        HasDetailsToggle = hasDetailInspector && group.Instances.Count > 0;
    }

    public BackgroundAppGroup? Group { get; }
    public double Share { get; }
    public bool HasDetailsToggle { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsToggleText))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingDetails { get; set; }

    [ObservableProperty]
    public partial bool HasLoadedDetails { get; set; }

    [ObservableProperty]
    public partial string DetailsSignatureText { get; set; } = "—";

    [ObservableProperty]
    public partial string DetailsPath { get; set; } = "";

    [ObservableProperty]
    public partial string DetailsCommandLine { get; set; } = "";

    [ObservableProperty]
    public partial string DetailsParentText { get; set; } = "";

    public string DetailsToggleText => Loc.Get(IsExpanded ? "Uninstall_HideDetails" : "Uninstall_Details");
    public string DetailsAutomationId => Group is { Instances.Count: > 0 } ? $"Boost_Details_{Group.Instances[0].Pid}" : "Boost_Details";
}

public sealed partial class BoostViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IProcessReader? _reader;
    private readonly Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? _executeClose;
    private readonly int _currentPid;
    private readonly Func<int, IReadOnlySet<int>>? _ancestors;
    private readonly IProcessDetailInspector? _detailInspector;

    public BoostViewModel(
        OverlayViewModel overlay,
        IProcessReader? reader = null,
        Func<ApprovedProcessClose, IReadOnlyList<BackgroundAppGroup>, CancellationToken, IProgress<(int, int, string)>, ProcessCloseSummary>? executeClose = null,
        int currentPid = 0,
        Func<int, IReadOnlySet<int>>? ancestors = null,
        IProcessDetailInspector? detailInspector = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeClose = executeClose;
        _currentPid = currentPid > 0 ? currentPid : Environment.ProcessId;
        _ancestors = ancestors;
        _detailInspector = detailInspector;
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
            Rows = groups.Select(g => new BoostRow(g, largest, Update, _detailInspector is not null)).ToList();
            Total = Text.Size(groups.Sum(g => g.TotalWorkingSetBytes));
            TotalNote = Loc.Format("Boost_Total", Rows.Count);
        }

        Update();
    }

    [RelayCommand]
    private void Refresh() => Load();

    [RelayCommand]
    private async Task ToggleDetailsAsync(BoostRow? row)
    {
        if (row is null || !row.HasDetailsToggle || _detailInspector is null || row.Group is not { Instances.Count: > 0 } group)
        {
            return;
        }

        row.IsExpanded = !row.IsExpanded;
        if (!row.IsExpanded || row.HasLoadedDetails || row.IsLoadingDetails)
        {
            return;
        }

        var pid = group.Instances[0].Pid;
        row.IsLoadingDetails = true;
        try
        {
            var info = await Task.Run(() => _detailInspector.Inspect(pid));
            if (info is null)
            {
                row.DetailsSignatureText = Loc.Get("Boost_DetailsUnavailable");
                row.DetailsPath = "";
                row.DetailsCommandLine = "";
                row.DetailsParentText = "";
            }
            else
            {
                row.DetailsSignatureText = string.IsNullOrWhiteSpace(info.SignatureStatus) ? "—" : info.SignatureStatus;
                row.DetailsPath = info.ExecutablePath ?? "";
                row.DetailsCommandLine = info.CommandLine ?? "";
                row.DetailsParentText = info.ParentPid > 0
                    ? (string.IsNullOrWhiteSpace(info.ParentImageName) ? $"PID {info.ParentPid}" : $"{info.ParentImageName} (PID {info.ParentPid})")
                    : "—";
            }

            row.HasLoadedDetails = true;
        }
        catch (Exception)
        {
            row.DetailsSignatureText = Loc.Get("Boost_DetailsUnavailable");
            row.HasLoadedDetails = true;
        }
        finally
        {
            row.IsLoadingDetails = false;
        }
    }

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

public enum UninstallTab { Installed, Updates, Runtimes }

public enum UninstallKindFilter { All, Desktop, Store }

public enum UninstallSortOrder { SizeDesc, NameAsc, InstallDateDesc }

public sealed record OrphanFolderRow(
    string Path,
    string DetailText,
    string ReasonText,
    string AutomationId,
    string ActionName)
{
    public override string ToString() => $"{Path} {DetailText}";
}

public sealed record RelatedEntryRow(
    RelatedEntryKind Kind,
    string Name,
    string Location,
    string TargetPath,
    string KindLabel,
    string ActionLabel,
    string AutomationId)
{
    public override string ToString() => $"{Name} {Location}";
}

public sealed record DiffLeftoverRow(
    string Id,
    string Name,
    string Location,
    string MissingTarget,
    string KindLabel)
{
    public override string ToString() => $"{Name} {Location}";
}

// A class, not a record: WPF keeps an accessibility node per equal item, and after a search it
// would hand a screen reader the node of the row that was removed.
public sealed partial class AppRow : ObservableObject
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
        SubtitleText = $"{Source} · {LastUsed}";
        IsStore = app.FromStore;
        ScopeText = Source;
        AutomationId = "Uninstall_" + app.Id;
        DetailsAutomationId = "Uninstall_Details_" + app.Id;
        OpenFolderAutomationId = "Uninstall_Open_" + app.Id;
        ActionName = $"{Loc.Get("Uninstall_Action")} {Name}";
    }

    public AppRow(InstalledSoftware software, double share, ImageSource? iconImage = null)
    {
        Software = software;
        Share = share;
        IconImage = iconImage;
        Name = software.Name;
        Initial = string.IsNullOrEmpty(software.Name) ? "?" : software.Name.TrimStart('[')[..1].ToUpperInvariant();
        SizeText = software.EstimatedBytes > 0 ? Text.Size(software.EstimatedBytes) : "—";
        IsStore = software.Kind == AppInstallKind.Store;
        Source = Loc.Get(IsStore ? "Uninstall_Store" : "Uninstall_Desktop");
        Publisher = software.Publisher;
        Version = software.Version;
        HasVersion = !string.IsNullOrWhiteSpace(software.Version);
        InstallDateText = software.InstalledOn is { } d ? d.LocalDateTime.ToString("d") : "";
        LastUsed = InstallDateText.Length > 0 ? InstallDateText
            : !string.IsNullOrWhiteSpace(software.Publisher) ? software.Publisher
            : software.Version;
        var parts = new List<string> { Source };
        if (!string.IsNullOrWhiteSpace(Publisher))
        {
            parts.Add(Publisher);
        }

        if (HasVersion)
        {
            parts.Add($"v{Version}");
        }

        if (InstallDateText.Length > 0)
        {
            parts.Add(InstallDateText);
        }

        SubtitleText = string.Join(" · ", parts);
        ScopeText = Loc.Get("UninstallScope_" + software.Scope);
        InstallLocation = software.InstallLocation ?? "";
        HasInstallLocation = !string.IsNullOrWhiteSpace(InstallLocation)
            && !IsStore
            && UninstallDiffPolicy.TryNormalizeLocalDirectory(InstallLocation, out _);
        CommandPreview = IsStore ? (software.PackageFullName ?? "") : (software.UninstallCommand ?? "");
        HasCommandPreview = CommandPreview.Length > 0;
        DetailCommandLabel = Loc.Get(IsStore ? "Uninstall_DetailPackage" : "Uninstall_DetailCommand");
        IsProtected = software.IsProtected;
        AutomationId = "Uninstall_" + software.Id;
        DetailsAutomationId = "Uninstall_Details_" + software.Id;
        OpenFolderAutomationId = "Uninstall_Open_" + software.Id;
        ActionName = $"{Loc.Get("Uninstall_Action")} {Name}";
    }

    public InstalledApp? App { get; }
    public InstalledSoftware? Software { get; }
    public double Share { get; }
    public ImageSource? IconImage { get; }
    public bool HasIconImage => IconImage is not null;
    public bool ShowInitialFallback => IconImage is null;
    public string Name { get; }
    public string Initial { get; }
    public string SizeText { get; }
    public string Source { get; }
    public string LastUsed { get; }
    public string SubtitleText { get; }
    public string Publisher { get; } = "";
    public string Version { get; } = "";
    public bool HasVersion { get; }
    public bool HasPublisher => Publisher.Length > 0;
    public string InstallDateText { get; } = "";
    public bool HasInstallDate => InstallDateText.Length > 0;
    public string ScopeText { get; } = "";
    public string InstallLocation { get; } = "";
    public bool HasInstallLocation { get; }
    public string CommandPreview { get; } = "";
    public bool HasCommandPreview { get; }
    public bool IsStore { get; }
    public string DetailCommandLabel { get; } = "";
    public bool IsProtected { get; }
    public bool CanUninstallRow => !IsProtected;
    public bool HasDetails => Software is not null;
    public string AutomationId { get; }
    public string DetailsAutomationId { get; }
    public string OpenFolderAutomationId { get; }
    public string ActionName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsToggleText))]
    public partial bool IsExpanded { get; set; }

    public string DetailsToggleText => Loc.Get(IsExpanded ? "Uninstall_HideDetails" : "Uninstall_Details");
    public override string ToString() => Name;
}

public sealed partial class UninstallViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IInstalledAppReader? _reader;
    private readonly Func<ApprovedUninstall, CancellationToken, UninstallResult>? _executeUninstall;
    private readonly Action? _onOpenLeftovers;
    private readonly UninstallDiffEngine? _diffEngine;
    private readonly Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? _executeLeftoverRemove;
    private readonly Action<string>? _revealFolder;
    private readonly Action? _onOpenContextMenu;
    private readonly Action? _onOpenStartup;
    private readonly Action? _onLeftoversChanged;
    private readonly Func<string?, ImageSource?> _loadIcon;
    private readonly IZombieUninstallerDetector? _zombieDetector;
    private readonly IWinGetService? _winGetService;
    private int _winGetSeq;
    private UninstallPreSnapshot? _activePreSnapshot;

    public RuntimeCatalogViewModel Runtimes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalledTab))]
    [NotifyPropertyChangedFor(nameof(IsUpdatesTab))]
    [NotifyPropertyChangedFor(nameof(IsRuntimesTab))]
    public partial UninstallTab ActiveTab { get; set; } = UninstallTab.Installed;

    public bool IsInstalledTab => ActiveTab == UninstallTab.Installed;
    public bool IsUpdatesTab => ActiveTab == UninstallTab.Updates;
    public bool IsRuntimesTab => ActiveTab == UninstallTab.Runtimes;

    [RelayCommand]
    private void SelectTab(UninstallTab tab) => ActiveTab = tab;

    public void OpenOfficialRuntimes(string? runtimeId = null)
    {
        ActiveTab = UninstallTab.Runtimes;
        Runtimes.HighlightRuntimeId(runtimeId);
    }

    public UninstallViewModel(
        OverlayViewModel overlay,
        bool isElevated = false,
        IInstalledAppReader? reader = null,
        Func<ApprovedUninstall, CancellationToken, UninstallResult>? executeUninstall = null,
        Action? onOpenLeftovers = null,
        UninstallDiffEngine? diffEngine = null,
        Func<ApprovedLeftoverChange, CancellationToken, LeftoverChangeSummary>? executeLeftoverRemove = null,
        Action<string>? revealFolder = null,
        Action? onOpenContextMenu = null,
        Action? onOpenStartup = null,
        Action? onLeftoversChanged = null,
        Func<string?, ImageSource?>? loadIcon = null,
        IZombieUninstallerDetector? zombieDetector = null,
        IWinGetService? winGetService = null,
        Action<RuntimeWinGetCommand, Action>? requestWinGetAction = null,
        Action<string>? copyText = null,
        Action<string>? openOfficialUrl = null)
    {
        _overlay = overlay;
        IsElevated = isElevated;
        _reader = reader;
        _executeUninstall = executeUninstall;
        _onOpenLeftovers = onOpenLeftovers;
        _diffEngine = diffEngine;
        _executeLeftoverRemove = executeLeftoverRemove;
        _revealFolder = revealFolder;
        _onOpenContextMenu = onOpenContextMenu;
        _onOpenStartup = onOpenStartup;
        _onLeftoversChanged = onLeftoversChanged;
        _loadIcon = loadIcon ?? AppIconLoader.Load;
        _zombieDetector = zombieDetector;
        _winGetService = winGetService;
        Runtimes = new RuntimeCatalogViewModel(requestWinGetAction, winGetService, copyText, openOfficialUrl);
        KindFilters =
        [
            new(UninstallKindFilter.All, Loc.Get("Uninstall_FilterAll")),
            new(UninstallKindFilter.Desktop, Loc.Get("Uninstall_Desktop")),
            new(UninstallKindFilter.Store, Loc.Get("Uninstall_Store")),
        ];
        SortOrders =
        [
            new(UninstallSortOrder.SizeDesc, Loc.Get("Uninstall_SortSize")),
            new(UninstallSortOrder.NameAsc, Loc.Get("Uninstall_SortName")),
            new(UninstallSortOrder.InstallDateDesc, Loc.Get("Uninstall_SortDate")),
        ];
        Rows = [];
        Shown = [];
        Load();
    }

    public bool IsReal => _reader is not null && _executeUninstall is not null;
    public bool CanCheckWinGet => _winGetService is not null && !IsCheckingWinGet;
    public bool HasWinGetService => _winGetService is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasZombieEntries))]
    public partial int ZombieCount { get; private set; }

    public bool HasZombieEntries => ZombieCount > 0;
    public string ZombieBadgeText => Loc.Format("Uninstall_ZombieCount", ZombieCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckWinGet))]
    public partial bool IsCheckingWinGet { get; private set; }

    [ObservableProperty]
    public partial string WinGetStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasWinGetStatus { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWinGetUpdates))]
    public partial IReadOnlyList<WinGetUpgradeItem> WinGetUpdates { get; private set; } = [];

    public bool HasWinGetUpdates => WinGetUpdates.Count > 0;

    [RelayCommand]
    private async Task CheckWinGetUpdatesAsync(CancellationToken cancel = default)
    {
        if (_winGetService is null || IsCheckingWinGet)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _winGetSeq);
        IsCheckingWinGet = true;
        WinGetStatusText = Loc.Get("Uninstall_WinGetChecking");
        HasWinGetStatus = true;
        try
        {
            var res = await _winGetService.CheckUpgradesAsync(cancel);
            if (seq != Volatile.Read(ref _winGetSeq))
            {
                return;
            }

            if (!res.Succeeded)
            {
                WinGetUpdates = [];
                WinGetStatusText = Loc.Format("Uninstall_WinGetError", res.Detail ?? res.Error);
                return;
            }

            WinGetUpdates = res.Items;
            WinGetStatusText = res.Items.Count == 0
                ? Loc.Get("Uninstall_WinGetEmpty")
                : Loc.Format("Uninstall_WinGetCount", res.Items.Count);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (seq == Volatile.Read(ref _winGetSeq))
            {
                IsCheckingWinGet = false;
            }
        }
    }
    public bool HasLeftoverShortcut => _onOpenLeftovers is not null;
    public bool CanRevealFolder => _revealFolder is not null;
    public bool IsElevated { get; }
    public IReadOnlyList<Choice<UninstallKindFilter>> KindFilters { get; }
    public IReadOnlyList<Choice<UninstallSortOrder>> SortOrders { get; }
    public IReadOnlyList<AppRow> Rows { get; private set; }
    public string CountText => string.IsNullOrWhiteSpace(Search) && SelectedKindFilter == UninstallKindFilter.All
        ? (IsReal ? Loc.Format("Uninstall_RealCount", Rows.Count) : Loc.Format("Uninstall_Count", Rows.Count, HealthSnapshot.Sample.InstalledApps))
        : Loc.Format("Uninstall_Matches", Shown.Count, Rows.Count);
    public bool IsEmpty => Shown.Count == 0;
    public bool HasMatches => !IsEmpty;

    /// <summary>The rows matching the search and filter, as new objects each time.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AppRow> Shown { get; private set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial UninstallKindFilter SelectedKindFilter { get; set; } = UninstallKindFilter.All;

    [ObservableProperty]
    public partial UninstallSortOrder SelectedSortOrder { get; set; } = UninstallSortOrder.SizeDesc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiffWaiting))]
    [NotifyPropertyChangedFor(nameof(IsDiffStillInstalled))]
    [NotifyPropertyChangedFor(nameof(IsDiffClean))]
    [NotifyPropertyChangedFor(nameof(HasDiffFindings))]
    [NotifyPropertyChangedFor(nameof(DiffStatusText))]
    [NotifyPropertyChangedFor(nameof(DiffStatusTone))]
    [NotifyPropertyChangedFor(nameof(DiffSummaryNote))]
    [NotifyPropertyChangedFor(nameof(ScanDiffButtonText))]
    [NotifyCanExecuteChangedFor(nameof(ScanDiffCommand))]
    public partial bool HasDiffSession { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffTitleText))]
    public partial string DiffAppName { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffStatusText))]
    [NotifyPropertyChangedFor(nameof(DiffSummaryNote))]
    [NotifyCanExecuteChangedFor(nameof(ScanDiffCommand))]
    [NotifyCanExecuteChangedFor(nameof(CleanDiffUserLeftoversCommand))]
    public partial bool IsDiffScanning { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UninstallCommand))]
    public partial bool IsPreparingUninstall { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiffReport))]
    [NotifyPropertyChangedFor(nameof(IsDiffWaiting))]
    [NotifyPropertyChangedFor(nameof(IsDiffStillInstalled))]
    [NotifyPropertyChangedFor(nameof(IsDiffClean))]
    [NotifyPropertyChangedFor(nameof(HasDiffFindings))]
    [NotifyPropertyChangedFor(nameof(DiffStatusText))]
    [NotifyPropertyChangedFor(nameof(DiffStatusTone))]
    [NotifyPropertyChangedFor(nameof(DiffSummaryNote))]
    [NotifyPropertyChangedFor(nameof(DiffUserLeftovers))]
    [NotifyPropertyChangedFor(nameof(HasDiffUserLeftovers))]
    [NotifyPropertyChangedFor(nameof(DiffUserCleanButtonText))]
    [NotifyPropertyChangedFor(nameof(DiffMachineLeftovers))]
    [NotifyPropertyChangedFor(nameof(HasDiffMachineLeftovers))]
    [NotifyPropertyChangedFor(nameof(DiffOrphanFolders))]
    [NotifyPropertyChangedFor(nameof(HasDiffOrphanFolders))]
    [NotifyPropertyChangedFor(nameof(DiffRelatedEntries))]
    [NotifyPropertyChangedFor(nameof(HasDiffRelatedEntries))]
    [NotifyPropertyChangedFor(nameof(ScanDiffButtonText))]
    [NotifyCanExecuteChangedFor(nameof(CleanDiffUserLeftoversCommand))]
    public partial UninstallDiffReport? DiffReport { get; private set; }

    public string DiffTitleText => Loc.Format("Uninstall_DiffTitle", DiffAppName);
    public bool HasDiffReport => DiffReport is not null;
    public bool IsDiffWaiting => HasDiffSession && !IsDiffScanning && DiffReport is null;
    public bool IsDiffStillInstalled => DiffReport is { AppRemovedFromInventory: false };
    public bool IsDiffClean => DiffReport is { AppRemovedFromInventory: true, HasAnyFindings: false };
    public bool HasDiffFindings => DiffReport is { HasAnyFindings: true };
    public string ScanDiffButtonText => Loc.Get(DiffReport is null ? "Uninstall_DiffScan" : "Uninstall_DiffRescan");

    public string DiffStatusText =>
        IsDiffScanning ? Loc.Get("Uninstall_DiffScanning")
        : DiffReport is null ? Loc.Get("Uninstall_DiffStatusWaiting")
        : !DiffReport.AppRemovedFromInventory ? Loc.Get("Uninstall_DiffStatusStillInstalled")
        : !DiffReport.HasAnyFindings ? Loc.Get("Uninstall_DiffStatusClean")
        : Loc.Format("Uninstall_DiffStatusFound", DiffReport.TotalFindingCount);

    public Tone DiffStatusTone =>
        IsDiffScanning || DiffReport is null ? Tone.Brand
        : !DiffReport.AppRemovedFromInventory ? Tone.Warn
        : !DiffReport.HasAnyFindings ? Tone.Good
        : Tone.Warn;

    public string DiffSummaryNote =>
        IsDiffScanning ? Loc.Get("Uninstall_DiffScanningNote")
        : DiffReport is null ? Loc.Get("Uninstall_DiffWaitingNote")
        : !DiffReport.AppRemovedFromInventory ? Loc.Get("Uninstall_DiffStillInstalledNote")
        : !DiffReport.HasAnyFindings ? Loc.Get("Uninstall_DiffCleanNote")
        : Loc.Get("Uninstall_DiffFindingsNote");

    public IReadOnlyList<DiffLeftoverRow> DiffUserLeftovers =>
        DiffReport?.RemovableUserLeftovers
            .Select(i => new DiffLeftoverRow(i.Id, i.Name, i.Location, i.MissingTarget, Loc.Get("LeftoverKind_" + i.Kind)))
            .ToList() ?? [];

    public bool HasDiffUserLeftovers => DiffUserLeftovers.Count > 0;
    public bool CanCleanDiffUserLeftoversNow => !IsDiffScanning && _executeLeftoverRemove is not null && (DiffReport?.RemovableUserLeftovers.Count ?? 0) > 0;
    public string DiffUserCleanButtonText => Loc.Format("Uninstall_DiffCleanUser", DiffReport?.RemovableUserLeftovers.Count ?? 0);

    public IReadOnlyList<DiffLeftoverRow> DiffMachineLeftovers =>
        DiffReport?.ElevatedOrReadOnlyLeftovers
            .Select(i => new DiffLeftoverRow(i.Id, i.Name, i.Location, i.MissingTarget, Loc.Get("LeftoverKind_" + i.Kind)))
            .ToList() ?? [];

    public bool HasDiffMachineLeftovers => DiffMachineLeftovers.Count > 0;

    public IReadOnlyList<OrphanFolderRow> DiffOrphanFolders =>
        DiffReport?.OrphanFolders
            .Select(f =>
            {
                var detail = f.Truncated
                    ? Loc.Format("Uninstall_DiffFolderDetailTruncated", Text.Size(f.Bytes), f.FileCount)
                    : Loc.Format("Uninstall_DiffFolderDetail", Text.Size(f.Bytes), f.FileCount);
                var reason = Loc.Get(f.Reason == OrphanFolderReason.InstallLocationStillPresent
                    ? "Uninstall_DiffFolderInstalled"
                    : "Uninstall_DiffFolderInferred");
                return new OrphanFolderRow(
                    f.Path,
                    detail,
                    reason,
                    "Uninstall_OrphanOpen_" + unchecked((uint)f.Path.GetHashCode(StringComparison.OrdinalIgnoreCase)),
                    Loc.Get("Space_OpenFolder"));
            })
            .ToList() ?? [];

    public bool HasDiffOrphanFolders => DiffOrphanFolders.Count > 0;

    public IReadOnlyList<RelatedEntryRow> DiffRelatedEntries =>
        DiffReport?.RelatedEntries
            .Select(r => new RelatedEntryRow(
                r.Kind,
                r.Name,
                r.Location,
                r.TargetPath,
                Loc.Get(r.Kind == RelatedEntryKind.ContextMenu ? "Nav_ContextMenu" : "Nav_Startup"),
                Loc.Get(r.Kind == RelatedEntryKind.ContextMenu ? "Uninstall_DiffOpenContextMenu" : "Uninstall_DiffOpenStartup"),
                "Uninstall_Related_" + r.Id))
            .ToList() ?? [];

    public bool HasDiffRelatedEntries => DiffRelatedEntries.Count > 0;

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
            Rows = apps.Select(a => new AppRow(a, largest > 0 ? a.EstimatedBytes / largest : 0, _loadIcon(a.IconLocation))).ToList();
            if (_zombieDetector is { } zd)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        var found = zd.Detect(apps, checkSignatures: false);
                        ZombieCount = found.Count;
                        OnPropertyChanged(nameof(ZombieBadgeText));
                    }
                    catch (Exception)
                    {
                    }
                });
            }
        }

        ApplyFilter();
    }

    [RelayCommand]
    private void Refresh() => Load();

    [RelayCommand]
    private void OpenLeftovers() => _onOpenLeftovers?.Invoke();

    [RelayCommand]
    private void ToggleDetails(AppRow? row)
    {
        if (row is not null)
        {
            row.IsExpanded = !row.IsExpanded;
        }
    }

    [RelayCommand]
    private void OpenInstallFolder(AppRow? row)
    {
        if (row is { HasInstallLocation: true })
        {
            _revealFolder?.Invoke(row.InstallLocation);
        }
    }

    [RelayCommand]
    private void OpenOrphanFolder(OrphanFolderRow? row)
    {
        if (row is not null && !string.IsNullOrWhiteSpace(row.Path))
        {
            _revealFolder?.Invoke(row.Path);
        }
    }

    [RelayCommand]
    private void OpenRelatedPage(RelatedEntryRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.Kind == RelatedEntryKind.ContextMenu)
        {
            _onOpenContextMenu?.Invoke();
        }
        else
        {
            _onOpenStartup?.Invoke();
        }
    }

    [RelayCommand]
    private void DismissDiff()
    {
        _activePreSnapshot = null;
        DiffReport = null;
        DiffAppName = "";
        HasDiffSession = false;
    }

    partial void OnSearchChanged(string value) => ApplyFilter();

    partial void OnSelectedKindFilterChanged(UninstallKindFilter value) => ApplyFilter();

    partial void OnSelectedSortOrderChanged(UninstallSortOrder value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = Search.Trim();
        var filtered = Rows.Where(r =>
        {
            if (SelectedKindFilter == UninstallKindFilter.Desktop && r.IsStore)
            {
                return false;
            }

            if (SelectedKindFilter == UninstallKindFilter.Store && !r.IsStore)
            {
                return false;
            }

            if (query.Length == 0)
            {
                return true;
            }

            return r.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || r.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || r.Version.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        });

        IEnumerable<AppRow> sorted = SelectedSortOrder switch
        {
            UninstallSortOrder.NameAsc => filtered
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            UninstallSortOrder.InstallDateDesc => filtered
                .OrderByDescending(r => r.Software?.InstalledOn ?? DateTimeOffset.MinValue)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered
                .OrderByDescending(r => r.Software?.EstimatedBytes ?? (long)(r.App?.SizeGb * 1024 * 1024 * 1024 ?? 0))
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
        };

        Shown = [.. sorted.Select(r => r.Software is { } s ? new AppRow(s, r.Share, r.IconImage) : new AppRow(r.App!, r.Share))];
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(CountText));
    }

    private bool CanUninstall(AppRow? row) => !IsElevated && !IsPreparingUninstall && row is not null && !row.IsProtected;

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private async Task UninstallAsync(AppRow row)
    {
        if (IsElevated || IsPreparingUninstall || row.IsProtected)
        {
            return;
        }

        if (!IsReal)
        {
            _overlay.Request(new OperationPlan([new PlanEntry(row.App!.Id, ActionKind.Uninstall)]));
            return;
        }

        UninstallPreSnapshot? pre = null;
        if (_diffEngine is not null)
        {
            IsPreparingUninstall = true;
            try
            {
                var target = row.Software!;
                pre = await Task.Run(() => _diffEngine.CapturePreSnapshot(target));
            }
            catch (Exception)
            {
                pre = null;
            }
            finally
            {
                IsPreparingUninstall = false;
            }
        }

        _overlay.RequestUninstall(row.Software!, _executeUninstall!, Load, result => OnUninstallResult(pre, result));
    }

    private void OnUninstallResult(UninstallPreSnapshot? pre, UninstallResult result)
    {
        if (pre is null || result.Status is not UninstallStatus.Launched and not UninstallStatus.Completed)
        {
            return;
        }

        _activePreSnapshot = pre;
        DiffReport = null;
        DiffAppName = pre.TargetApp.Name;
        HasDiffSession = true;

        if (result.Status == UninstallStatus.Completed)
        {
            _ = ScanDiffAsync();
        }
    }

    private bool CanScanDiff() => HasDiffSession && _activePreSnapshot is not null && _diffEngine is not null && !IsDiffScanning;

    [RelayCommand(CanExecute = nameof(CanScanDiff))]
    private async Task ScanDiffAsync()
    {
        if (_activePreSnapshot is not { } snapshot || _diffEngine is null || IsDiffScanning)
        {
            return;
        }

        IsDiffScanning = true;
        try
        {
            var report = await Task.Run(() => _diffEngine.Compare(snapshot));
            if (ReferenceEquals(_activePreSnapshot, snapshot))
            {
                Load();
                DiffReport = report;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            IsDiffScanning = false;
        }
    }

    private bool CanCleanDiffUserLeftovers() => CanCleanDiffUserLeftoversNow;

    [RelayCommand(CanExecute = nameof(CanCleanDiffUserLeftovers))]
    private void CleanDiffUserLeftovers()
    {
        if (_executeLeftoverRemove is null || DiffReport is not { RemovableUserLeftovers.Count: > 0 } report)
        {
            return;
        }

        _overlay.RequestLeftoverChange(
            report.RemovableUserLeftovers,
            _executeLeftoverRemove,
            () =>
            {
                _onLeftoversChanged?.Invoke();
                _ = ScanDiffAsync();
            });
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
