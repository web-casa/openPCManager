using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Helper;

namespace OpenPCManager.App.ViewModels;

public sealed record ContextMenuLocationOption(ContextMenuLocation? Location, string Label)
{
    public override string ToString() => Label;
}

public sealed record ContextMenuRow(
    ContextMenuEntry Entry,
    string Name,
    string LocationLabel,
    string ScopeLabel,
    string Command,
    string StateLabel,
    Tone StateTone,
    string ActionLabel,
    bool CanAct,
    bool IsProtected,
    string HintText);

/// <summary>ViewModel for the deep shell context-menu manager (5 locations, HKCU + HKLM).</summary>
public sealed partial class ContextMenuViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IContextMenuReader? _reader;
    private readonly Func<ApprovedContextMenuChange, ContextMenuChangeResult>? _executeUser;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachine;
    private readonly Func<string, bool>? _hasUserBackup;
    private readonly Func<string, bool>? _hasMachineBackup;
    private readonly Func<HashSet<string>>? _listUserBackups;
    private readonly Func<HashSet<string>>? _listMachineBackups;
    private readonly bool _isInstalledBuild;
    private readonly IContextMenuExtendedManager? _extendedManager;
    private List<ContextMenuEntry> _all = [];

    public ContextMenuViewModel(
        OverlayViewModel overlay,
        IContextMenuReader? reader = null,
        Func<ApprovedContextMenuChange, ContextMenuChangeResult>? executeUser = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachine = null,
        Func<string, bool>? hasUserBackup = null,
        Func<string, bool>? hasMachineBackup = null,
        bool isInstalledBuild = false,
        Func<HashSet<string>>? listUserBackups = null,
        Func<HashSet<string>>? listMachineBackups = null,
        IContextMenuExtendedManager? extendedManager = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeUser = executeUser;
        _executeMachine = executeMachine;
        _hasUserBackup = hasUserBackup;
        _hasMachineBackup = hasMachineBackup;
        _isInstalledBuild = isInstalledBuild;
        _listUserBackups = listUserBackups;
        _listMachineBackups = listMachineBackups;
        _extendedManager = extendedManager;

        Locations =
        [
            new(null, Loc.Get("ContextMenu_LocAll")),
            new(ContextMenuLocation.File, Loc.Get("ContextMenu_LocFile")),
            new(ContextMenuLocation.Folder, Loc.Get("ContextMenu_LocFolder")),
            new(ContextMenuLocation.FolderBackground, Loc.Get("ContextMenu_LocFolderBg")),
            new(ContextMenuLocation.DesktopBackground, Loc.Get("ContextMenu_LocDesktopBg")),
            new(ContextMenuLocation.Drive, Loc.Get("ContextMenu_LocDrive")),
        ];
        SelectedLocation = Locations[0];
        Load();
    }

    public bool IsReal => _reader is not null;

    public IReadOnlyList<ContextMenuLocationOption> Locations { get; }

    [ObservableProperty]
    public partial ContextMenuLocationOption SelectedLocation { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<ContextMenuRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial string CountText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasExtendedAudit { get; private set; }

    [ObservableProperty]
    public partial string Win11StyleText { get; private set; } = "";

    [ObservableProperty]
    public partial string ShellExCountText { get; private set; } = "";

    [ObservableProperty]
    public partial string ShellNewCountText { get; private set; } = "";

    [ObservableProperty]
    public partial string SendToCountText { get; private set; } = "";

    public bool HasRows => Rows.Count > 0;
    public bool IsEmpty => Rows.Count == 0;

    partial void OnSelectedLocationChanged(ContextMenuLocationOption value) => ApplyFilter();

    partial void OnSearchChanged(string value) => ApplyFilter();

    public void Load()
    {
        if (_reader is null)
        {
            _all = [];
            ApplyFilter();
            return;
        }

        try
        {
            var userSet = _listUserBackups?.Invoke();
            var machineSet = _listMachineBackups?.Invoke();
            Func<string, bool> checkUser = userSet is not null ? userSet.Contains : (_hasUserBackup ?? (_ => false));
            Func<string, bool> checkMachine = machineSet is not null ? machineSet.Contains : (_hasMachineBackup ?? (_ => false));
            _all = _reader.ListAll(checkUser, checkMachine).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _all = [];
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = Search.Trim();
        var locFilter = SelectedLocation?.Location;
        var filtered = _all
            .Where(e => locFilter is null || e.Location == locFilter)
            .Where(e => query.Length == 0
                || e.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || e.VerbName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || e.Command.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(ToRow)
            .ToList();

        Rows = filtered;
        CountText = Loc.Format("ContextMenu_Count", filtered.Count, _all.Count);
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private ContextMenuRow ToRow(ContextMenuEntry entry)
    {
        var locLabel = entry.Location switch
        {
            ContextMenuLocation.File => Loc.Get("ContextMenu_LocFile"),
            ContextMenuLocation.Folder => Loc.Get("ContextMenu_LocFolder"),
            ContextMenuLocation.FolderBackground => Loc.Get("ContextMenu_LocFolderBg"),
            ContextMenuLocation.DesktopBackground => Loc.Get("ContextMenu_LocDesktopBg"),
            ContextMenuLocation.Drive => Loc.Get("ContextMenu_LocDrive"),
            _ => entry.Location.ToString(),
        };
        var scopeLabel = entry.Scope == ContextMenuScope.CurrentUser
            ? Loc.Get("ContextMenu_ScopeUser")
            : Loc.Get("ContextMenu_ScopeMachine");
        var stateLabel = entry.IsDisabled
            ? Loc.Get("ContextMenu_StateDisabled")
            : Loc.Get("ContextMenu_StateEnabled");
        var stateTone = entry.IsDisabled ? Tone.Neutral : Tone.Good;
        var actionLabel = entry.IsDisabled
            ? Loc.Get("ContextMenu_Enable")
            : Loc.Get("ContextMenu_Disable");

        var canAct = false;
        var hint = "";
        if (entry.IsProtected)
        {
            canAct = false;
        }
        else if (entry.Scope == ContextMenuScope.CurrentUser)
        {
            canAct = _executeUser is not null;
        }
        else
        {
            canAct = _isInstalledBuild && _executeMachine is not null;
            if (!canAct)
            {
                hint = Loc.Get("ContextMenu_MachineInstalledOnly");
            }
        }

        return new ContextMenuRow(
            entry, entry.Name, locLabel, scopeLabel, entry.Command, stateLabel, stateTone, actionLabel, canAct, entry.IsProtected, hint);
    }

    [RelayCommand]
    private void Refresh()
    {
        Load();
        LoadExtendedAudit();
    }

    public void LoadExtendedAudit()
    {
        if (_extendedManager is null)
        {
            return;
        }

        try
        {
            var style = _extendedManager.ReadWin11ContextMenuStyle();
            Win11StyleText = style switch
            {
                Win11ContextMenuStyle.Classic => Loc.Get("ContextMenu_StyleClassic"),
                Win11ContextMenuStyle.Modern => Loc.Get("ContextMenu_StyleModern"),
                _ => Loc.Get("SystemClean_SizeUnknown"),
            };
            ShellExCountText = _extendedManager.AuditShellExHandlers().Count.ToString();
            ShellNewCountText = _extendedManager.AuditShellNewEntries().Count.ToString();
            SendToCountText = _extendedManager.ListSendToItems().Count.ToString();
            HasExtendedAudit = true;
        }
        catch (Exception)
        {
        }
    }

    [RelayCommand]
    private void ToggleEntry(ContextMenuRow? row)
    {
        if (row is null || !row.CanAct || row.IsProtected)
        {
            return;
        }

        var entry = row.Entry;
        var disable = !entry.IsDisabled;

        if (entry.Scope == ContextMenuScope.CurrentUser)
        {
            if (_executeUser is null)
            {
                return;
            }

            var req = new ContextMenuChangeRequest(entry.Id, ContextMenuScope.CurrentUser, entry.RegistrySubKey, disable);
            _overlay.RequestContextMenuChange(req, entry.Name, _executeUser, Load);
        }
        else
        {
            if (!_isInstalledBuild || _executeMachine is null)
            {
                return;
            }

            var req = disable
                ? HelperRequest.DisableMachineContextMenu(entry)
                : HelperRequest.EnableMachineContextMenu(entry);
            _overlay.RequestHelperAction(
                req,
                disable ? "contextmenu-disable" : "contextmenu-enable",
                Loc.Format(disable ? "ContextMenu_ConfirmDisableSummary" : "ContextMenu_ConfirmEnableSummary", entry.Name),
                [new ResultLine(entry.Name, row.LocationLabel)],
                disable ? "ContextMenu_ConfirmDisableNote" : "ContextMenu_ConfirmEnableNote",
                _executeMachine,
                Load);
        }
    }
}
