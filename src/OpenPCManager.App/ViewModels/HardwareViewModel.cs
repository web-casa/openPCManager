using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum HardwareTab
{
    Overview,
    Storage,
    Battery,
}

public sealed record MemoryModuleRow(
    string Label,
    string CapacityText,
    string SpeedText,
    string FormFactor);

public sealed record GpuDisplayCard(
    string Name,
    string Manufacturer,
    string VramText,
    string DriverVersion,
    string Status);

public sealed record DiskDisplayCard(
    string DeviceId,
    string FriendlyName,
    string MediaType,
    string BusType,
    string SizeText,
    string HealthText,
    Tone HealthTone,
    string OperationalStatus,
    string TemperatureText,
    string RemainingLifeText,
    double RemainingLifeShare,
    bool HasRemainingLife,
    Tone LifeTone,
    string PowerOnHoursText,
    string ErrorsText,
    Tone ErrorsTone,
    string SourceText)
{
    public bool HasSource => SourceText.Length > 0;
}

/// <summary>
/// ViewModel for Driverless Hardware Health &amp; Monitoring.
/// Standard-user snapshot runs with zero UAC and zero third-party kernel drivers.
/// Optional deep disk reliability (S.M.A.R.T. / NVMe log) routes through the installed-edition
/// <see cref="OverlayViewModel"/> approval gate to <c>OpenPCManager.Helper</c>.
/// </summary>
public sealed partial class HardwareViewModel : ObservableObject
{
    private readonly OverlayViewModel _overlay;
    private readonly IHardwareReader? _reader;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeStorageReliability;
    private readonly bool _isInstalledBuild;
    private readonly ISystemMeter? _meter;
    private readonly HardwareHistoryStore? _historyStore;
    private readonly IPowerDiagReader? _powerDiagReader;
    private readonly List<double> _cpuHistory = [];
    private HardwareSnapshot? _baseSnapshot;
    private HardwareSnapshot? _snapshot;
    private IReadOnlyList<DiskReliabilityInfo>? _cachedReliability;
    private bool _deepProbeAttempted;
    private int _loadSeq;

    public HardwareViewModel(
        OverlayViewModel overlay,
        IHardwareReader? reader = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeStorageReliability = null,
        bool isInstalledBuild = false,
        ISystemMeter? meter = null,
        HardwareHistoryStore? historyStore = null,
        IPowerDiagReader? powerDiagReader = null)
    {
        _overlay = overlay;
        _reader = reader;
        _executeStorageReliability = executeStorageReliability;
        _isInstalledBuild = isInstalledBuild;
        _meter = meter;
        _historyStore = historyStore;
        _powerDiagReader = powerDiagReader;
    }

    [ObservableProperty]
    public partial string PowerSchemeChipText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasPowerSchemeChip { get; private set; }

    public bool CanExportReport => _snapshot is not null;

    [ObservableProperty]
    public partial string HistoryBadgeText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasHistoryBadge { get; private set; }

    [ObservableProperty]
    public partial string ExportStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasExportStatus { get; private set; }

    public bool IsSupported => _reader is not null;
    public bool CanDeepDiskProbe => _isInstalledBuild && _executeStorageReliability is not null;
    public bool ShowPortableHint => !CanDeepDiskProbe;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewTab))]
    [NotifyPropertyChangedFor(nameof(IsStorageTab))]
    [NotifyPropertyChangedFor(nameof(IsBatteryTab))]
    public partial HardwareTab SelectedTab { get; set; } = HardwareTab.Overview;

    public bool IsOverviewTab => SelectedTab == HardwareTab.Overview;
    public bool IsStorageTab => SelectedTab == HardwareTab.Storage;
    public bool IsBatteryTab => SelectedTab == HardwareTab.Battery;

    [RelayCommand]
    private void SelectTab(HardwareTab tab) => SelectedTab = tab;

    // Hero
    [ObservableProperty]
    public partial string HeroTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string HeroSubtitle { get; private set; } = "";

    [ObservableProperty]
    public partial string HeroStatusText { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HeroTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string DataModeText { get; private set; } = "";

    [ObservableProperty]
    public partial Tone DataModeTone { get; private set; } = Tone.Neutral;

    // KPI 1: CPU live load
    [ObservableProperty]
    public partial string CpuPercentText { get; private set; } = "—";

    [ObservableProperty]
    public partial string CpuKpiSubtitle { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<double> CpuHistory { get; private set; } = [];

    // KPI 2: Memory live usage
    [ObservableProperty]
    public partial string MemoryKpiValue { get; private set; } = "—";

    [ObservableProperty]
    public partial string MemoryKpiSubtitle { get; private set; } = "";

    [ObservableProperty]
    public partial double MemoryShare { get; private set; }

    [ObservableProperty]
    public partial Tone MemoryTone { get; private set; } = Tone.Good;

    // KPI 3: Disk health summary
    [ObservableProperty]
    public partial string DiskKpiValue { get; private set; } = "—";

    [ObservableProperty]
    public partial string DiskKpiSubtitle { get; private set; } = "";

    // KPI 4: Battery health summary
    [ObservableProperty]
    public partial string BatteryKpiValue { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryKpiSubtitle { get; private set; } = "";

    // Overview Tab: CPU
    [ObservableProperty]
    public partial string CpuName { get; private set; } = "—";

    [ObservableProperty]
    public partial string CpuManufacturer { get; private set; } = "—";

    [ObservableProperty]
    public partial string CpuCoresText { get; private set; } = "—";

    [ObservableProperty]
    public partial string CpuClockText { get; private set; } = "—";

    [ObservableProperty]
    public partial string CpuArchText { get; private set; } = "—";

    // Overview Tab: Memory
    [ObservableProperty]
    public partial string MemorySummaryText { get; private set; } = "—";

    [ObservableProperty]
    public partial string MemoryUsedDetail { get; private set; } = "—";

    [ObservableProperty]
    public partial string MemoryAvailableDetail { get; private set; } = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMemoryModules))]
    public partial IReadOnlyList<MemoryModuleRow> MemoryModules { get; private set; } = [];

    public bool HasMemoryModules => MemoryModules.Count > 0;

    // Overview Tab: GPU
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGpus))]
    public partial IReadOnlyList<GpuDisplayCard> Gpus { get; private set; } = [];

    public bool HasGpus => Gpus.Count > 0;

    // Overview Tab: Motherboard & BIOS
    [ObservableProperty]
    public partial string MotherboardTitle { get; private set; } = "—";

    [ObservableProperty]
    public partial string MotherboardManufacturer { get; private set; } = "—";

    [ObservableProperty]
    public partial string BiosVersionText { get; private set; } = "—";

    [ObservableProperty]
    public partial string BiosReleaseDateText { get; private set; } = "—";

    // Storage Tab
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisks))]
    public partial IReadOnlyList<DiskDisplayCard> Disks { get; private set; } = [];

    public bool HasDisks => Disks.Count > 0;

    [ObservableProperty]
    public partial bool HasDeepStorageData { get; private set; }

    // Battery Tab
    [ObservableProperty]
    public partial bool HasBattery { get; private set; }

    [ObservableProperty]
    public partial string BatteryName { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryHealthText { get; private set; } = "—";

    [ObservableProperty]
    public partial double BatteryHealthShare { get; private set; }

    [ObservableProperty]
    public partial Tone BatteryHealthTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string BatteryHealthLabel { get; private set; } = "";

    [ObservableProperty]
    public partial SymbolRegular BatteryIcon { get; private set; } = SymbolRegular.BatteryCharge24;

    [ObservableProperty]
    public partial string BatteryCapacityText { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryChargeText { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryCycleText { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryVoltageText { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryChemistryText { get; private set; } = "—";

    [ObservableProperty]
    public partial string BatteryPowerStatusText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBatteryNote))]
    public partial string BatteryNote { get; private set; } = "";

    public bool HasBatteryNote => BatteryNote.Length > 0;

    public void EnsureLoaded()
    {
        if (_baseSnapshot is null)
        {
            Refresh();
        }
    }

    public Task EnsureLoadedAsync() =>
        IsLoading || _baseSnapshot is not null ? Task.CompletedTask : RefreshAsync();

    public void SampleMetrics()
    {
        if (_meter is null)
        {
            return;
        }

        try
        {
            var sample = _meter.Sample();
            if (sample.CpuPercent is { } cpu && double.IsFinite(cpu))
            {
                var clamped = Math.Clamp(cpu, 0, 100);
                CpuPercentText = $"{Math.Round(clamped):0}%";
                _cpuHistory.Add(clamped);
                if (_cpuHistory.Count > Sparkline.Capacity)
                {
                    _cpuHistory.RemoveAt(0);
                }

                CpuHistory = [.. _cpuHistory];
            }

            if (sample.MemoryTotal > 0)
            {
                ApplyMemoryUsage(sample.MemoryUsed, sample.MemoryTotal);
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }
    }

    public void Refresh()
    {
        if (_reader is null)
        {
            return;
        }

        _ = Interlocked.Increment(ref _loadSeq);
        var snap = _reader.ReadBasicSnapshot();
        ApplyBasicSnapshot(snap);
        SampleMetrics();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_reader is null)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _loadSeq);
        IsLoading = true;
        try
        {
            var reader = _reader;
            var snap = await Task.Run(reader.ReadBasicSnapshot);
            if (seq == Volatile.Read(ref _loadSeq))
            {
                ApplyBasicSnapshot(snap);
                SampleMetrics();
            }

            if (_powerDiagReader is { } pdr)
            {
                var pSnap = await pdr.ReadAsync();
                if (seq == Volatile.Read(ref _loadSeq) && pSnap.ActiveScheme is { } scheme)
                {
                    PowerSchemeChipText = scheme.FriendlyName;
                    HasPowerSchemeChip = !string.IsNullOrWhiteSpace(scheme.FriendlyName);
                }
            }
        }
        catch (Exception e) when (e is System.IO.IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException
            or InvalidOperationException
            or NotSupportedException)
        {
        }
        finally
        {
            if (seq == Volatile.Read(ref _loadSeq))
            {
                IsLoading = false;
            }
        }
    }

    private void ApplyBasicSnapshot(HardwareSnapshot rawSnapshot)
    {
        _baseSnapshot = rawSnapshot;
        var merged = _cachedReliability is { Count: > 0 }
            ? HardwarePolicy.MergeReliability(rawSnapshot, _cachedReliability)
            : rawSnapshot;
        _snapshot = merged;
        ApplySnapshot(merged);
        OnPropertyChanged(nameof(CanExportReport));
        if (_historyStore is not null)
        {
            try
            {
                var sample = HardwareHistorySample.FromSnapshot(merged);
                var recorded = _historyStore.Record(sample);
                HistoryBadgeText = Loc.Format("Hardware_HistoryCount", recorded.Count);
                HasHistoryBadge = recorded.Count > 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [RelayCommand]
    private void ExportReport()
    {
        if (_snapshot is not { } snap)
        {
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md|JSON (*.json)|*.json",
            FileName = $"openpcmanager-hardware-{DateTimeOffset.Now:yyyyMMdd-HHmm}.md",
        };
        if (dlg.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var history = _historyStore?.Load();
            var content = dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? HardwareReportExporter.ExportJson(snap, history)
                : HardwareReportExporter.ExportMarkdown(snap, history);
            File.WriteAllText(dlg.FileName, content, System.Text.Encoding.UTF8);
            ExportStatusText = Loc.Format("Hardware_ExportDone", Path.GetFileName(dlg.FileName));
            HasExportStatus = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ExportStatusText = e.Message;
            HasExportStatus = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeepDiskProbe))]
    private void RunDeepDiskProbe()
    {
        if (_executeStorageReliability is null)
        {
            return;
        }

        _overlay.RequestHelperAction(
            HelperRequest.ReadStorageReliability(),
            "hardware-smart",
            Loc.Get("Hardware_DeepDiskSummary"),
            [new ResultLine(Loc.Get("Hardware_DeepDiskLine"), "")],
            "Hardware_ConfirmDeepDiskNote",
            _executeStorageReliability,
            onResult: OnDeepDiskResult);
    }

    private void OnDeepDiskResult(HelperResponse response)
    {
        if (response.Status != HelperStatus.Succeeded || response.StorageReliability is null)
        {
            return;
        }

        _deepProbeAttempted = true;
        _cachedReliability = response.StorageReliability;
        if (_baseSnapshot is not null)
        {
            _snapshot = HardwarePolicy.MergeReliability(_baseSnapshot, _cachedReliability);
            ApplySnapshot(_snapshot);
        }
    }

    private void ApplySnapshot(HardwareSnapshot snap)
    {
        HasDeepStorageData = snap.HasDeepStorageData;
        var (overall, warnings, criticals) = HardwarePolicy.ComputeOverallHealth(snap);

        HeroTone = ToTone(overall);
        HeroStatusText = Loc.Get("HardwareHealth_" + overall);
        HeroTitle = overall switch
        {
            HardwareHealthLevel.Critical => Loc.Format("Hardware_HeroCritical", criticals),
            HardwareHealthLevel.Warning => Loc.Format("Hardware_HeroWarning", warnings),
            HardwareHealthLevel.Healthy => Loc.Get("Hardware_HeroHealthy"),
            _ => Loc.Get("Hardware_HeroUnknown"),
        };

        var subParts = new List<string>();
        if (snap.Motherboard.Product != "—")
        {
            subParts.Add(snap.Motherboard.Product);
        }
        else if (snap.Motherboard.Manufacturer != "—")
        {
            subParts.Add(snap.Motherboard.Manufacturer);
        }

        subParts.Add(snap.Cpu.Architecture);
        if (snap.Motherboard.BiosVersion != "—")
        {
            subParts.Add($"BIOS {snap.Motherboard.BiosVersion}");
        }

        HeroSubtitle = string.Join("  ·  ", subParts);

        DataModeText = Loc.Get(snap.HasDeepStorageData ? "Hardware_DataDeep" : "Hardware_DataBasic");
        DataModeTone = snap.HasDeepStorageData ? Tone.Good : Tone.Brand;

        // CPU
        CpuName = snap.Cpu.Name;
        CpuManufacturer = snap.Cpu.Manufacturer;
        CpuCoresText = snap.Cpu.PhysicalCores > 0
            ? Loc.Format("Hardware_CoresFormat", snap.Cpu.PhysicalCores, snap.Cpu.LogicalProcessors)
            : Loc.Format("Hardware_ThreadsOnly", snap.Cpu.LogicalProcessors);
        CpuKpiSubtitle = CpuCoresText;
        CpuClockText = snap.Cpu.MaxClockMHz > 0
            ? $"{snap.Cpu.MaxClockMHz / 1000.0:0.##} GHz"
            : snap.Cpu.CurrentClockMHz > 0
                ? $"{snap.Cpu.CurrentClockMHz / 1000.0:0.##} GHz"
                : Loc.Get("Hardware_NotRead");
        CpuArchText = snap.Cpu.Architecture;

        // Memory
        if (snap.Memory.TotalBytes > 0)
        {
            ApplyMemoryUsage(snap.Memory.UsedBytes, snap.Memory.TotalBytes);
        }
        else
        {
            MemoryKpiValue = "—";
            MemoryKpiSubtitle = Loc.Get("Hardware_NotRead");
            MemorySummaryText = Loc.Get("Hardware_NotRead");
            MemoryUsedDetail = "—";
            MemoryAvailableDetail = "—";
            MemoryShare = 0;
            MemoryTone = Tone.Neutral;
        }

        MemoryModules = snap.Memory.Modules
            .Select(m =>
            {
                var label = string.IsNullOrWhiteSpace(m.Manufacturer) || m.Manufacturer == "—"
                    ? m.Slot
                    : $"{m.Slot} · {m.Manufacturer}";
                return new MemoryModuleRow(
                    label,
                    FormatBytes(m.CapacityBytes),
                    m.SpeedMHz > 0 ? $"{m.SpeedMHz} MT/s" : "",
                    m.FormFactor);
            })
            .ToList();

        // GPUs
        Gpus = snap.Gpus
            .Select(g => new GpuDisplayCard(
                g.Name,
                g.Manufacturer,
                g.DedicatedVideoMemoryBytes > 0 ? FormatBytes(g.DedicatedVideoMemoryBytes) : Loc.Get("Hardware_SharedVram"),
                g.DriverVersion,
                g.Status))
            .ToList();

        // Motherboard & BIOS
        MotherboardTitle = snap.Motherboard.Product != "—" ? snap.Motherboard.Product : snap.Motherboard.Manufacturer;
        MotherboardManufacturer = snap.Motherboard.Manufacturer;
        BiosVersionText = snap.Motherboard.BiosVersion != "—"
            ? $"{snap.Motherboard.BiosVendor} · {snap.Motherboard.BiosVersion}"
            : snap.Motherboard.BiosVendor;
        BiosReleaseDateText = snap.Motherboard.BiosReleaseDate;

        // Disks
        var healthyDisks = snap.Disks.Count(d => d.Health == HardwareHealthLevel.Healthy);
        DiskKpiValue = snap.Disks.Count > 0 ? $"{healthyDisks} / {snap.Disks.Count}" : "—";
        if (snap.Disks.Count > 0)
        {
            var first = snap.Disks[0];
            var maxTemp = snap.Disks.Select(d => d.Reliability?.TemperatureCelsius).Where(t => t.HasValue).Select(t => t!.Value).DefaultIfEmpty(-1).Max();
            DiskKpiSubtitle = maxTemp >= 0
                ? $"{first.BusType} · {maxTemp} °C"
                : $"{first.BusType} · {first.MediaType}";
        }
        else
        {
            DiskKpiSubtitle = Loc.Get("Hardware_NotRead");
        }

        Disks = snap.Disks.Select(d => MapDiskCard(d, snap.HasDeepStorageData || _deepProbeAttempted)).ToList();

        // Battery
        ApplyBattery(snap.Battery);
    }

    private DiskDisplayCard MapDiskCard(DiskHealthInfo disk, bool deepAttempted)
    {
        var rel = disk.Reliability;
        var missingLabel = Loc.Get(deepAttempted ? "Hardware_Unsupported" : CanDeepDiskProbe ? "Hardware_NeedsDeepProbe" : "Hardware_PortableBasicOnly");

        var tempText = rel?.TemperatureCelsius is { } temp ? $"{temp} °C" : missingLabel;
        var hasLife = rel?.WearPercent is >= 0 and <= 255;
        var remaining = hasLife ? Math.Clamp(100 - rel!.WearPercent!.Value, 0, 100) : 0;
        var lifeText = hasLife ? $"{remaining}%" : missingLabel;
        var lifeTone = !hasLife ? Tone.Neutral
            : rel!.WearPercent >= HardwarePolicy.CriticalWearPercent ? Tone.Danger
            : rel.WearPercent >= HardwarePolicy.WarningWearPercent ? Tone.Warn
            : Tone.Good;

        var pohText = rel?.PowerOnHours is { } poh
            ? Loc.Format("Hardware_HoursFormat", poh.ToString("N0", CultureInfo.InvariantCulture))
            : missingLabel;

        string errorsText;
        Tone errorsTone;
        if (rel is null || (rel.ReadErrorsTotal is null && rel.WriteErrorsTotal is null && rel.MediaErrors is null))
        {
            errorsText = missingLabel;
            errorsTone = Tone.Neutral;
        }
        else
        {
            var r = rel.ReadErrorsTotal ?? 0;
            var w = rel.WriteErrorsTotal ?? 0;
            var m = rel.MediaErrors ?? 0;
            var total = r + w + m;
            errorsText = total == 0
                ? Loc.Get("Hardware_ErrorsZero")
                : Loc.Format("Hardware_ErrorsCount", total);
            errorsTone = m > 0 ? Tone.Danger : total > 0 ? Tone.Warn : Tone.Good;
        }

        return new DiskDisplayCard(
            string.IsNullOrWhiteSpace(disk.DeviceId) ? "" : $"#{disk.DeviceId}",
            disk.FriendlyName,
            disk.MediaType,
            disk.BusType,
            disk.SizeBytes > 0 ? FormatBytes(disk.SizeBytes) : "—",
            Loc.Get("HardwareHealth_" + disk.Health),
            ToTone(disk.Health),
            disk.OperationalStatus,
            tempText,
            lifeText,
            hasLife ? remaining / 100.0 : 0,
            hasLife,
            lifeTone,
            pohText,
            errorsText,
            errorsTone,
            rel?.Source ?? "");
    }

    private void ApplyMemoryUsage(long usedBytes, long totalBytes)
    {
        var clampedUsed = Math.Clamp(usedBytes, 0, totalBytes);
        var avail = Math.Max(0, totalBytes - clampedUsed);
        var share = totalBytes > 0 ? (double)clampedUsed / totalBytes : 0;
        var pct = (int)Math.Round(share * 100);

        MemoryShare = share;
        MemoryTone = pct >= 90 ? Tone.Danger : pct >= 75 ? Tone.Warn : Tone.Good;
        MemoryKpiValue = $"{pct}%";
        MemoryKpiSubtitle = $"{FormatBytes(clampedUsed)} / {FormatBytes(totalBytes)}";
        MemorySummaryText = Loc.Format("Hardware_MemorySummary", FormatBytes(clampedUsed), FormatBytes(totalBytes), pct);
        MemoryUsedDetail = FormatBytes(clampedUsed);
        MemoryAvailableDetail = FormatBytes(avail);
    }

    private void ApplyBattery(BatteryHealthInfo battery)
    {
        HasBattery = battery.Present;
        BatteryPowerStatusText = Loc.Get("HardwarePower_" + battery.PowerStatus);

        if (!battery.Present)
        {
            BatteryKpiValue = Loc.Get("Hardware_NoBatteryShort");
            BatteryKpiSubtitle = BatteryPowerStatusText;
            BatteryName = "—";
            BatteryHealthText = "—";
            BatteryHealthShare = 0;
            BatteryHealthTone = Tone.Neutral;
            BatteryHealthLabel = "";
            BatteryIcon = SymbolRegular.PlugConnected24;
            BatteryCapacityText = "—";
            BatteryChargeText = "—";
            BatteryCycleText = "—";
            BatteryVoltageText = "—";
            BatteryChemistryText = "—";
            BatteryNote = "";
            return;
        }

        var level = HardwarePolicy.ClassifyBatteryHealth(battery);
        BatteryHealthTone = ToTone(level);
        BatteryHealthLabel = Loc.Get("HardwareHealth_" + level);
        BatteryIcon = level == HardwareHealthLevel.Healthy
            ? SymbolRegular.BatteryCheckmark24
            : level is HardwareHealthLevel.Warning or HardwareHealthLevel.Critical
                ? SymbolRegular.BatteryWarning24
                : SymbolRegular.BatteryCharge24;

        BatteryName = battery.Name;
        if (battery.HealthPercent is { } hp)
        {
            BatteryHealthText = $"{hp:0.#}%";
            BatteryHealthShare = Math.Clamp(hp / 100.0, 0, 1);
            BatteryKpiValue = $"{hp:0.#}%";
        }
        else
        {
            BatteryHealthText = Loc.Get("Hardware_NotRead");
            BatteryHealthShare = 0;
            BatteryKpiValue = battery.ChargePercent is { } cp ? $"{cp}%" : "—";
        }

        BatteryChargeText = battery.ChargePercent is { } charge ? $"{charge}%" : Loc.Get("Hardware_NotRead");
        BatteryKpiSubtitle = battery.ChargePercent is { } c
            ? Loc.Format("Hardware_BatteryChargeSub", c, BatteryPowerStatusText)
            : BatteryPowerStatusText;

        var unit = battery.IsRelativeCapacity ? "" : " mWh";
        BatteryCapacityText = battery.FullChargedCapacityMWh is { } full && battery.DesignedCapacityMWh is { } des
            ? $"{full:N0}{unit} / {des:N0}{unit}"
            : Loc.Get("Hardware_NotRead");

        BatteryCycleText = battery.CycleCount is { } cycles
            ? cycles.ToString("N0", CultureInfo.InvariantCulture)
            : Loc.Get("Hardware_NotRead");

        BatteryVoltageText = battery.VoltageMv is { } mv
            ? $"{mv / 1000.0:0.00} V"
            : Loc.Get("Hardware_NotRead");

        BatteryChemistryText = battery.Chemistry;
        BatteryNote = battery.IsRelativeCapacity
            ? Loc.Get("Hardware_BatteryRelativeNote")
            : battery.Note ?? "";
    }

    private static Tone ToTone(HardwareHealthLevel level) => level switch
    {
        HardwareHealthLevel.Healthy => Tone.Good,
        HardwareHealthLevel.Warning => Tone.Warn,
        HardwareHealthLevel.Critical => Tone.Danger,
        _ => Tone.Neutral,
    };

    private static string FormatBytes(long bytes)
    {
        const double gib = 1024d * 1024 * 1024;
        const double mib = 1024d * 1024;
        if (bytes >= gib * 1024)
        {
            return $"{bytes / (gib * 1024):0.##} TB";
        }

        if (bytes >= gib)
        {
            return $"{bytes / gib:0.#} GB";
        }

        return $"{bytes / mib:0} MB";
    }
}
