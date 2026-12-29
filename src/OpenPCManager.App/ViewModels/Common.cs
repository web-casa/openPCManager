using CommunityToolkit.Mvvm.ComponentModel;
using OpenPCManager.Core;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Tools;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.App.ViewModels;

public static class UiLabels
{
    public static string RuntimeDisplayName(RuntimeRecommendation rec) =>
        rec.IsPrivateAppDll ? Loc.Get("Runtime_PrivateAppDllTitle") : rec.DisplayName;

    public static string RuntimeGuidance(RuntimeRecommendation rec, string? dllName = null) => rec.Id switch
    {
        RuntimeDependencyCatalog.DirectXJune2010Id => Loc.Get("Runtime_Guidance_DirectX"),
        RuntimeDependencyCatalog.EdgeWebView2Id => Loc.Get("Runtime_Guidance_WebView2"),
        RuntimeDependencyCatalog.DotNetDesktopRuntimeX64Id
            or RuntimeDependencyCatalog.DotNetDesktopRuntimeX86Id
            or RuntimeDependencyCatalog.DotNetDesktopRuntimeArm64Id => Loc.Format("Runtime_Guidance_DotNet", rec.DisplayName),
        RuntimeDependencyCatalog.PrivateAppDllId => Loc.Format("Runtime_Guidance_PrivateDll", string.IsNullOrWhiteSpace(dllName) ? "DLL" : dllName.Trim()),
        _ => Loc.Format("Runtime_Guidance_VcRedist", rec.DisplayName),
    };

    public static string AuthenticodeLabel(AuthenticodeStatus status) => Loc.Get("Authenticode_" + status);

    public static string VbsStatusLabel(VbsStatus status) => Loc.Get("Cockpit_Vbs_" + status);

    public static string CfaModeLabel(CfaMode mode) => mode switch
    {
        CfaMode.Disabled => Loc.Get("DefAdv_ModeOff"),
        CfaMode.AuditMode => Loc.Get("DefAdv_ModeAudit"),
        CfaMode.Enabled => Loc.Get("DefAdv_ModeBlock"),
        _ => Loc.Get("Cockpit_AdvUnavailable"),
    };

    public static string MultiEngineName(ScanEngineKind kind) => kind switch
    {
        ScanEngineKind.PeHeuristic => Loc.Get("MultiAv_Name_PeHeuristic"),
        ScanEngineKind.Defender => "Microsoft Defender",
        ScanEngineKind.LokiRs => "Loki-RS",
        ScanEngineKind.SylvodeSd => "Sylvode SD",
        ScanEngineKind.ClamAv => "ClamAV",
        ScanEngineKind.YaraX => "YARA-X",
        _ => kind.ToString(),
    };

    public static string MultiEngineDesc(ScanEngineKind kind, string fallback) => kind switch
    {
        ScanEngineKind.LokiRs => Loc.Get("MultiAv_Desc_LokiRs"),
        ScanEngineKind.SylvodeSd => Loc.Get("MultiAv_Desc_SylvodeSd"),
        ScanEngineKind.ClamAv => Loc.Get("MultiAv_Desc_ClamAv"),
        ScanEngineKind.YaraX => Loc.Get("MultiAv_Desc_YaraX"),
        ScanEngineKind.PeHeuristic => Loc.Get("MultiAv_Desc_PeHeuristic"),
        _ => fallback,
    };

    public static string MultiEngineSeverity(EngineFindingSeverity sev) => Loc.Get("MultiAv_Sev_" + sev);

    public static string EnvPathIssuesLabel(EnvPathEntryIssue issues)
    {
        if (issues == EnvPathEntryIssue.None)
        {
            return Loc.Get("Toolbox_EnvOk");
        }

        var parts = new List<string>(7);
        if (issues.HasFlag(EnvPathEntryIssue.UnexpandedVariable))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_UnexpandedVariable"));
        }

        if (issues.HasFlag(EnvPathEntryIssue.NetworkPath))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_NetworkPath"));
        }

        if (issues.HasFlag(EnvPathEntryIssue.UnmountedDrive))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_UnmountedDrive"));
        }

        if (issues.HasFlag(EnvPathEntryIssue.AccessDenied))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_AccessDenied"));
        }

        if (issues.HasFlag(EnvPathEntryIssue.MissingDirectory))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_MissingDirectory"));
        }

        if (issues.HasFlag(EnvPathEntryIssue.Duplicate))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_Duplicate"));
        }

        if (issues.HasFlag(EnvPathEntryIssue.RelativePath))
        {
            parts.Add(Loc.Get("Toolbox_EnvIssue_RelativePath"));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : Loc.Get("Toolbox_EnvOk");
    }
}

public static class Text
{
    public static string Gb(double value) => Loc.Format("Unit_Gb", value);

    /// <summary>A real size in the unit that suits it. 1 GB is 1024³ bytes, as Windows counts.</summary>
    public static string Size(long bytes) =>
        bytes >= 1023.5 * (1L << 20) ? Loc.Format("Unit_Gb", bytes / OperationPlan.BytesPerGb)
        : bytes > 1023L << 10 ? Loc.Format("Unit_Mb", bytes / (1024.0 * 1024))
        : Loc.Format("Unit_Kb", Math.Ceiling(bytes / 1024.0));

    public static string App(string id) => Loc.Get("App_" + id);

    public static string NameOf(PlanEntry entry) => entry.Kind switch
    {
        ActionKind.Clean => Loc.Get("Item_" + entry.Id),
        ActionKind.RemoveLeftover => Loc.Get("Leftover_" + entry.Id),
        ActionKind.DisableStartup => Loc.Format("Startup_Off", App(entry.Id)),
        ActionKind.CloseApp or ActionKind.Uninstall => App(entry.Id),
        ActionKind.Restore => Loc.Get("History_" + entry.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(entry)),
    };
}

/// <summary>A tickable line. Every page that selects things uses this.</summary>
public partial class CheckRow : ObservableObject
{
    private readonly Action? _changed;

    public CheckRow(string title, string note, string sizeText, IReadOnlyList<PlanEntry> entries, bool isChecked, Action changed, object? picture = null, string details = "")
    {
        Title = title;
        Note = note;
        SizeText = sizeText;
        Entries = entries;
        Details = details;
        Picture = picture ?? "";
        // In this order: the callback reports ticks made later, not the state a row starts with.
        IsChecked = isChecked;
        _changed = changed;
    }

    public string Title { get; }
    public string Note { get; }
    public string SizeText { get; }
    public string Details { get; }
    public bool HasDetails => Details.Length > 0;
    public object Picture { get; }
    public IReadOnlyList<PlanEntry> Entries { get; }

    /// <summary>Stable across languages, for automation.</summary>
    public string AutomationId => $"Row_{Entries[0].Id}";

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => _changed?.Invoke();

    public override string ToString() => Title;
}
