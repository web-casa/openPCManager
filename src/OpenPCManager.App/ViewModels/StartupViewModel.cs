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

public enum StartupTab { Items, BootTrend }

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
        Func<string, StartupBackupRecord?>? readStartupBackup = null,
        BootHistorySession? bootHistorySession = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeChange = executeChange;
        _executeMachineStartup = executeMachineStartup;
        _readStartupBackup = readStartupBackup;
        BootTrend = bootHistorySession is null ? null : new BootTrendViewModel(bootHistorySession, () => ActiveTab = StartupTab.Items);
        Load();
    }

    public BootTrendViewModel? BootTrend { get; }

    public bool HasBootTrendTab => BootTrend is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItemsTab))]
    [NotifyPropertyChangedFor(nameof(IsBootTrendTab))]
    public partial StartupTab ActiveTab { get; set; } = StartupTab.Items;

    public bool IsItemsTab => ActiveTab == StartupTab.Items || BootTrend is null;
    public bool IsBootTrendTab => ActiveTab == StartupTab.BootTrend && BootTrend is not null;

    [RelayCommand]
    private void SelectTab(StartupTab tab)
    {
        if (tab == StartupTab.BootTrend && BootTrend is null)
        {
            return;
        }

        ActiveTab = tab;
        if (tab == StartupTab.BootTrend)
        {
            _ = BootTrend?.EnsureLoadedAsync();
        }
    }

    public void OpenBootTrend()
    {
        if (BootTrend is null)
        {
            return;
        }

        ActiveTab = StartupTab.BootTrend;
        _ = BootTrend.EnsureLoadedAsync();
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
