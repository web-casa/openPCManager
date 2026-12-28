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
