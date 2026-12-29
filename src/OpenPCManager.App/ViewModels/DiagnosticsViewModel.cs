using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Diagnostics;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public sealed record DiagnosticSymptomCard(
    DiagnosticSymptom Symptom,
    SymbolRegular Icon,
    string Title,
    string Subtitle,
    string AutomationId);

public sealed record DiagnosticFindingRow(
    string Title,
    string Detail,
    Tone Tone,
    string SeverityLabel,
    string? ActionLabel,
    Page? ActionPage,
    bool HasAction);

/// <summary>Scenario-based PC problem diagnostic wizard orchestrating existing read-only modules.</summary>
public sealed partial class DiagnosticsViewModel : ObservableObject
{
    private readonly ISystemMeter _meter;
    private readonly Func<HealthSnapshot> _getSnapshot;
    private readonly Action<Page> _navigate;
    private readonly Func<(int Enabled, int HighImpact)>? _getStartupStats;
    private readonly Func<(int GroupCount, long Bytes)>? _getBoostStats;
    private readonly Func<string>? _getSecuritySummary;
    private readonly Func<string>? _getNetworkSummary;
    private readonly Func<string>? _getHardwareSummary;
    private readonly Func<IReadOnlyList<string>>? _getDevToolSummaries;
    private readonly Func<string, string, string?>? _pickExportPath;
    private readonly Func<(string Status, string Detail)>? _getBootSummary;
    private readonly Func<(string Status, int AppCount, long MeasuredBytes, long CacheBytes, bool Partial)>? _getAppStorageSummary;

    public DiagnosticsViewModel(
        ISystemMeter meter,
        Func<HealthSnapshot> getSnapshot,
        Action<Page> navigate,
        Func<(int Enabled, int HighImpact)>? getStartupStats = null,
        Func<(int GroupCount, long Bytes)>? getBoostStats = null,
        Func<string>? getSecuritySummary = null,
        Func<string>? getNetworkSummary = null,
        Func<string>? getHardwareSummary = null,
        Func<IReadOnlyList<string>>? getDevToolSummaries = null,
        Func<string, string, string?>? pickExportPath = null,
        Func<(string Status, string Detail)>? getBootSummary = null,
        Func<(string Status, int AppCount, long MeasuredBytes, long CacheBytes, bool Partial)>? getAppStorageSummary = null)
    {
        _meter = meter;
        _getSnapshot = getSnapshot;
        _navigate = navigate;
        _getStartupStats = getStartupStats;
        _getBoostStats = getBoostStats;
        _getSecuritySummary = getSecuritySummary;
        _getNetworkSummary = getNetworkSummary;
        _getHardwareSummary = getHardwareSummary;
        _getDevToolSummaries = getDevToolSummaries;
        _pickExportPath = pickExportPath;
        _getBootSummary = getBootSummary;
        _getAppStorageSummary = getAppStorageSummary;

        Symptoms =
        [
            new(DiagnosticSymptom.SlowBoot, SymbolRegular.Power24, Loc.Get("Diag_SlowBoot_Title"), Loc.Get("Diag_SlowBoot_Desc"), "Diag_SlowBoot"),
            new(DiagnosticSymptom.DiskFull, SymbolRegular.Storage24, Loc.Get("Diag_DiskFull_Title"), Loc.Get("Diag_DiskFull_Desc"), "Diag_DiskFull"),
            new(DiagnosticSymptom.NoInternet, SymbolRegular.Globe24, Loc.Get("Diag_NoNet_Title"), Loc.Get("Diag_NoNet_Desc"), "Diag_NoInternet"),
            new(DiagnosticSymptom.AppWontOpen, SymbolRegular.Wrench24, Loc.Get("Diag_AppOpen_Title"), Loc.Get("Diag_AppOpen_Desc"), "Diag_AppWontOpen"),
            new(DiagnosticSymptom.FileCantDelete, SymbolRegular.LockClosed24, Loc.Get("Diag_FileLock_Title"), Loc.Get("Diag_FileLock_Desc"), "Diag_FileCantDelete"),
            new(DiagnosticSymptom.SystemLag, SymbolRegular.Gauge24, Loc.Get("Diag_Lag_Title"), Loc.Get("Diag_Lag_Desc"), "Diag_SystemLag"),
            new(DiagnosticSymptom.BatteryDrain, SymbolRegular.BatteryCharge24, Loc.Get("Diag_Battery_Title"), Loc.Get("Diag_Battery_Desc"), "Diag_BatteryDrain"),
        ];
    }

    public IReadOnlyList<DiagnosticSymptomCard> Symptoms { get; }

    public ObservableCollection<DiagnosticFindingRow> Findings { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial bool HasCompletedRun { get; private set; }

    public bool HasResult => HasCompletedRun && Findings.Count > 0;

    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial string CurrentSymptomTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string ResultSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string RanAtText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportStatus))]
    public partial string ExportStatusMessage { get; private set; } = "";

    public bool HasExportStatus => ExportStatusMessage.Length > 0;

    public bool CanExport => _pickExportPath is not null;

    [RelayCommand]
    public async Task RunSymptomAsync(DiagnosticSymptom symptom)
    {
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;
        ExportStatusMessage = "";
        try
        {
            var card = Symptoms.FirstOrDefault(s => s.Symptom == symptom);
            CurrentSymptomTitle = card?.Title ?? symptom.ToString();

            var built = await Task.Run(() => EvaluateSymptom(symptom));
            Findings.Clear();
            foreach (var f in built)
            {
                var (tone, label) = f.Severity switch
                {
                    DiagnosticSeverity.ActionNeeded => (Tone.Danger, Loc.Get("Diag_Sev_Action")),
                    DiagnosticSeverity.Attention => (Tone.Warn, Loc.Get("Diag_Sev_Warn")),
                    DiagnosticSeverity.Ok => (Tone.Good, Loc.Get("Diag_Sev_Ok")),
                    _ => (Tone.Neutral, Loc.Get("Diag_Sev_Info")),
                };
                Page? target = Enum.TryParse<Page>(f.ActionPageKey, out var p) ? p : null;
                Findings.Add(new DiagnosticFindingRow(f.Title, f.Detail, tone, label, f.ActionLabel, target, target is not null && !string.IsNullOrEmpty(f.ActionLabel)));
            }

            var issueCount = built.Count(f => f.Severity is DiagnosticSeverity.ActionNeeded or DiagnosticSeverity.Attention);
            var incompleteCount = built.Count(f => f.Severity == DiagnosticSeverity.Info && f.Detail.Contains(Loc.Get("Diag_NotCheckedTag"), StringComparison.Ordinal));
            ResultSummary = issueCount > 0
                ? Loc.Format("Diag_Summary_Issues", issueCount)
                : incompleteCount > 0
                    ? Loc.Get("Diag_Summary_Partial")
                    : Loc.Get("Diag_Summary_Clean");
            RanAtText = DateTimeOffset.Now.ToString("HH:mm:ss");
            HasCompletedRun = true;
            OnPropertyChanged(nameof(HasResult));
        }
        finally
        {
            IsRunning = false;
        }
    }

    private List<DiagnosticFinding> EvaluateSymptom(DiagnosticSymptom symptom)
    {
        var sample = SafeSample();
        var (startupEnabled, startupHigh) = _getStartupStats?.Invoke() ?? (0, 0);
        var (bgCount, bgBytes) = _getBoostStats?.Invoke() ?? (0, 0);
        var list = new List<DiagnosticFinding>();

        switch (symptom)
        {
            case DiagnosticSymptom.SlowBoot:
                if (_getBootSummary is not null)
                {
                    var (bootStatus, bootDetail) = _getBootSummary();
                    var (sev, text) = bootStatus switch
                    {
                        "Available" => (DiagnosticSeverity.Ok, bootDetail),
                        "Partial" => (DiagnosticSeverity.Info, bootDetail),
                        "AccessDenied" => (DiagnosticSeverity.Info, $"{Loc.Get("Diag_NotCheckedTag")} · {Loc.Get("Boot_AccessDeniedDesc")}"),
                        "NotScanned" => (DiagnosticSeverity.Info, $"{Loc.Get("Diag_NotCheckedTag")} · {Loc.Get("Diag_BootNotScanned")}"),
                        _ => (DiagnosticSeverity.Info, $"{Loc.Get("Diag_NotCheckedTag")} · {Loc.Get("Boot_EmptyDesc")}"),
                    };
                    list.Add(new(
                        Loc.Get("Boot_TabTitle"),
                        text,
                        sev,
                        Loc.Get("Diag_Action_Startup"),
                        nameof(Page.Startup)));
                }

                list.Add(new(
                    Loc.Get("Diag_Finding_Startup"),
                    Loc.Format("Diag_Finding_StartupDetail", startupEnabled, startupHigh),
                    startupHigh > 2 ? DiagnosticSeverity.ActionNeeded : startupEnabled > 6 ? DiagnosticSeverity.Attention : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Startup"),
                    nameof(Page.Startup)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Services"),
                    Loc.Get("Diag_Finding_ServicesDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Services"),
                    nameof(Page.Services)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Memory"),
                    FormatMemoryDetail(sample),
                    MemoryRatio(sample) >= 0.85 ? DiagnosticSeverity.Attention : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Boost"),
                    nameof(Page.Boost)));
                break;

            case DiagnosticSymptom.DiskFull:
                var freeBytes = Math.Max(0, sample.DiskTotal - sample.DiskUsed);
                var lowDisk = sample.DiskTotal > 0 && freeBytes < 20L * 1024 * 1024 * 1024;
                list.Add(new(
                    Loc.Get("Diag_Finding_DiskSpace"),
                    sample.DiskTotal > 0
                        ? Loc.Format("Diag_Finding_DiskDetail", Text.Size(freeBytes), Text.Size(sample.DiskTotal))
                        : $"{Loc.Get("Diag_NotCheckedTag")} · {Loc.Get("Diag_Finding_DiskUnknown")}",
                    sample.DiskTotal <= 0 ? DiagnosticSeverity.Info : lowDisk ? DiagnosticSeverity.ActionNeeded : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Cleanup"),
                    nameof(Page.Cleanup)));
                if (_getAppStorageSummary is not null)
                {
                    var (stStatus, appCount, measuredBytes, cacheBytes, partial) = _getAppStorageSummary();
                    var (stSev, stDetail) = stStatus switch
                    {
                        "Available" or "Partial" => (
                            partial ? DiagnosticSeverity.Info : DiagnosticSeverity.Ok,
                            Loc.Format("Diag_AppStorageDetail", appCount, Text.Size(measuredBytes), Text.Size(cacheBytes))),
                        _ => (DiagnosticSeverity.Info, $"{Loc.Get("Diag_NotCheckedTag")} · {Loc.Get("Diag_AppStorageNotScanned")}"),
                    };
                    list.Add(new(
                        Loc.Get("AppStorage_TabTitle"),
                        stDetail,
                        stSev,
                        Loc.Get("Diag_Action_Space"),
                        nameof(Page.Space)));
                }

                list.Add(new(
                    Loc.Get("Diag_Finding_SpaceTrend"),
                    Loc.Get("Diag_Finding_SpaceTrendDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Space"),
                    nameof(Page.Space)));
                list.Add(new(
                    Loc.Get("Diag_Finding_DevCache"),
                    Loc.Get("Diag_Finding_DevCacheDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_DevEnv"),
                    nameof(Page.DevEnv)));
                break;

            case DiagnosticSymptom.NoInternet:
                list.Add(new(
                    Loc.Get("Diag_Finding_Network"),
                    _getNetworkSummary?.Invoke() ?? Loc.Get("Diag_Finding_NetworkDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Network"),
                    nameof(Page.Network)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Hosts"),
                    Loc.Get("Diag_Finding_HostsDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Toolbox"),
                    nameof(Page.Toolbox)));
                break;

            case DiagnosticSymptom.AppWontOpen:
                list.Add(new(
                    Loc.Get("Diag_Finding_PeDeps"),
                    Loc.Get("Diag_Finding_PeDepsDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Toolbox"),
                    nameof(Page.Toolbox)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Runtimes"),
                    Loc.Get("Diag_Finding_RuntimesDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Uninstall"),
                    nameof(Page.Uninstall)));
                break;

            case DiagnosticSymptom.FileCantDelete:
                list.Add(new(
                    Loc.Get("Diag_Finding_FileLock"),
                    Loc.Get("Diag_Finding_FileLockDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Toolbox"),
                    nameof(Page.Toolbox)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Tidy"),
                    Loc.Get("Diag_Finding_TidyDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Tidy"),
                    nameof(Page.TidyTools)));
                break;

            case DiagnosticSymptom.SystemLag:
                var cpu = sample.CpuPercent ?? 0;
                list.Add(new(
                    Loc.Get("Diag_Finding_Cpu"),
                    sample.CpuPercent is double c ? $"{c:0.#}%" : "—",
                    cpu >= 85 ? DiagnosticSeverity.ActionNeeded : cpu >= 65 ? DiagnosticSeverity.Attention : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Boost"),
                    nameof(Page.Boost)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Memory"),
                    FormatMemoryDetail(sample),
                    MemoryRatio(sample) >= 0.85 ? DiagnosticSeverity.ActionNeeded : MemoryRatio(sample) >= 0.72 ? DiagnosticSeverity.Attention : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Boost"),
                    nameof(Page.Boost)));
                list.Add(new(
                    Loc.Get("Diag_Finding_BgApps"),
                    Loc.Format("Diag_Finding_BgAppsDetail", bgCount, Text.Size(bgBytes)),
                    bgBytes >= 2L * 1024 * 1024 * 1024 ? DiagnosticSeverity.Attention : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Boost"),
                    nameof(Page.Boost)));
                break;

            case DiagnosticSymptom.BatteryDrain:
                list.Add(new(
                    Loc.Get("Diag_Finding_Power"),
                    _getHardwareSummary?.Invoke() ?? Loc.Get("Diag_Finding_PowerDetail"),
                    DiagnosticSeverity.Info,
                    Loc.Get("Diag_Action_Hardware"),
                    nameof(Page.Hardware)));
                list.Add(new(
                    Loc.Get("Diag_Finding_Startup"),
                    Loc.Format("Diag_Finding_StartupDetail", startupEnabled, startupHigh),
                    startupHigh > 2 ? DiagnosticSeverity.Attention : DiagnosticSeverity.Ok,
                    Loc.Get("Diag_Action_Startup"),
                    nameof(Page.Startup)));
                break;
        }

        return list;
    }

    [RelayCommand]
    private void NavigateFinding(DiagnosticFindingRow? row)
    {
        if (row?.ActionPage is { } page)
        {
            _navigate(page);
        }
    }

    [RelayCommand]
    private void ExportReport(string? format)
    {
        if (_pickExportPath is null)
        {
            return;
        }

        var fmt = (format ?? "md").Trim().ToLowerInvariant();
        var (ext, filter) = fmt switch
        {
            "html" => ("html", "HTML (*.html)|*.html"),
            "json" => ("json", "JSON (*.json)|*.json"),
            _ => ("md", "Markdown (*.md)|*.md"),
        };

        var defaultName = $"openpcmanager-diagnostics-{DateTimeOffset.Now:yyyyMMdd-HHmm}.{ext}";
        var target = _pickExportPath(filter, defaultName);
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        try
        {
            var snap = BuildSnapshot();
            var content = ext switch
            {
                "html" => DiagnosticReportExporter.ToHtml(snap),
                "json" => DiagnosticReportExporter.ToJson(snap),
                _ => DiagnosticReportExporter.ToMarkdown(snap),
            };

            var tmp = target + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp, target, overwrite: true);
            ExportStatusMessage = Loc.Format("Diag_ExportOk", Path.GetFileName(target));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ExportStatusMessage = Loc.Get("Diag_ExportFailed");
        }
    }

    public RedactedDiagnosticSnapshot BuildSnapshot()
    {
        var sample = SafeSample();
        var health = _getSnapshot();
        var (startupEnabled, startupHigh) = _getStartupStats?.Invoke() ?? (0, 0);
        var (bgCount, bgBytes) = _getBoostStats?.Invoke() ?? (0, 0);
        var version = typeof(DiagnosticsViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.6.0";
        return new RedactedDiagnosticSnapshot(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            AppVersion: version,
            OsDescription: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
            HealthScore: health.Score,
            SystemDriveFreeBytes: Math.Max(0, sample.DiskTotal - sample.DiskUsed),
            SystemDriveTotalBytes: sample.DiskTotal,
            CpuPercent: sample.CpuPercent,
            MemoryUsedBytes: sample.MemoryUsed,
            MemoryTotalBytes: sample.MemoryTotal,
            StartupEnabledCount: startupEnabled,
            HighImpactStartupCount: startupHigh,
            BackgroundAppCount: bgCount,
            BackgroundMemoryBytes: bgBytes,
            SecuritySummary: _getSecuritySummary?.Invoke() ?? Loc.Get("Title_Security"),
            NetworkSummary: _getNetworkSummary?.Invoke() ?? Loc.Get("Diag_Finding_NetworkDetail"),
            HardwareSummary: _getHardwareSummary?.Invoke() ?? Loc.Get("Diag_Finding_PowerDetail"),
            DevToolSummaries: _getDevToolSummaries?.Invoke() ?? []);
    }

    private ResourceSample SafeSample()
    {
        try
        {
            return _meter.Sample();
        }
        catch (Exception)
        {
            return new ResourceSample(null, 0, 0, 0, 0, 0, 0);
        }
    }

    private static double MemoryRatio(ResourceSample s) =>
        s.MemoryTotal > 0 ? Math.Clamp((double)s.MemoryUsed / s.MemoryTotal, 0, 1) : 0;

    private static string FormatMemoryDetail(ResourceSample s) =>
        s.MemoryTotal > 0
            ? $"{Text.Size(s.MemoryUsed)} / {Text.Size(s.MemoryTotal)} ({MemoryRatio(s) * 100:0}%)"
            : "—";
}
