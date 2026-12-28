using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Security;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public enum CockpitTab { Overview, Scan, Protection, Baseline, Hardening, Policy, Audit }

public sealed record CheckCard(
    SecurityCheck Check, string Name, string State, string Detail, SymbolRegular Icon, string? Settings,
    string? PuaActionLabel = null, string? PuaHint = null)
{
    public string AutomationId => "Cockpit_" + Check.Id;
    public string PuaActionAutomationId => "Cockpit_PuaToggle";
    public bool HasSettings => Settings is not null;
    public bool HasPuaAction => !string.IsNullOrEmpty(PuaActionLabel);
    public bool HasPuaHint => !string.IsNullOrEmpty(PuaHint);
    public bool NeedsAction => Check.State is CheckState.Risk or CheckState.Attention;

    // A list item must only equal itself: WPF reuses automation peers for equal items, which left
    // screen readers with nothing after "Check again".
    public bool Equals(CheckCard? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    // UI Automation and screen readers use this as the list item's name.
    public override string ToString() => $"{Name} · {State}";
}

/// <summary>Updated in place once a second, so the same elements stay on screen.</summary>
public sealed partial class MeterCard(string name, double scale = 100) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    public partial string Value { get; set; } = "";

    [ObservableProperty]
    public partial string Note { get; set; } = "";

    /// <summary>The last minute, for the line under the value.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<double> Recent { get; private set; } = [];

    /// <summary>What the line's top edge stands for; 0 fits the highest reading.</summary>
    public double Scale { get; } = scale;

    public void Add(double reading) => Recent = [.. Recent.TakeLast(Sparkline.Capacity - 1), reading];

    public override string ToString() => Name;
}

public sealed class ThreatRow(string time, string name)
{
    public string Time { get; } = time;
    public string Name { get; } = name;
    public override string ToString() => $"{Time} {Name}";
}

public sealed record HardeningRow(
    HardeningItem Item,
    string Title,
    string Note,
    string StateLabel,
    Tone StateTone,
    string ScopeLabel,
    string ActionLabel,
    bool CanAct,
    bool IsRestoreAction,
    string HintText);

public sealed record MultiEngineCard(
    ScanEngineKind Kind,
    string DisplayName,
    string License,
    string Description,
    bool IsRecommended,
    bool IsAvailable,
    string StatusLabel,
    Tone StatusTone,
    string? ExecutablePath,
    bool HasDownloadUrl,
    bool CanImport,
    bool HasCopyCommand,
    string CopyCommandLabel);

public sealed record MultiEngineFindingRow(
    string EngineName,
    string SeverityLabel,
    Tone SeverityTone,
    string TargetPath,
    string Message);

/// <summary>This PC's protection status and resource use. It reads, and can open Windows settings.</summary>
public sealed partial class CockpitViewModel : ObservableObject
{
    // The only things this page can start. Each is a page of Windows itself.
    private static readonly Dictionary<string, string> SettingsPages = new()
    {
        ["antivirus"] = "windowsdefender://threat",
        ["signatures"] = "windowsdefender://threat",
        ["firewall"] = "windowsdefender://network",
        ["pua"] = "windowsdefender://appbrowser",
        ["smartscreen"] = "windowsdefender://appbrowser",
        ["uac"] = "UserAccountControlSettings.exe",
        ["updates"] = "ms-settings:windowsupdate",
        ["tamper"] = "windowsdefender://threatsettings",
        ["secureboot"] = "windowsdefender://devicesecurity",
        ["remotedesktop"] = "ms-settings:remotedesktop",
        ["folders"] = "windowsdefender://ransomwareprotection",
    };

    private readonly ISecurityReader _reader;
    private readonly ISystemMeter _meter;
    private readonly OverlayViewModel? _overlay;
    private readonly Func<DefenderPuaBackupRecord?>? _readPuaBackup;
    private readonly Func<ApprovedHelperAction, ProtectionMode, CancellationToken, HelperResponse>? _executePua;
    private readonly bool _isInstalledBuild;
    private readonly IDefenderScanner? _defenderScanner;
    private readonly Func<string?>? _pickScanFolder;
    private readonly IHardeningReader? _hardeningReader;
    private readonly Func<ApprovedHardeningChange, HardeningChangeResult>? _executeUserHardening;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineHardening;
    private readonly Func<string, bool>? _hasUserHardeningBackup;
    private readonly Func<string, bool>? _hasMachineHardeningBackup;
    private readonly IDefenderAdvancedReader? _defenderAdvancedReader;
    private readonly IDefenderEventLogReader? _defenderEventLogReader;
    private readonly IPersistenceAuditor? _persistenceAuditor;
    private readonly IEngineSetupManager? _engineSetupManager;
    private readonly IMultiEngineOrchestrator? _multiEngineOrchestrator;
    private readonly Func<string, string?>? _pickFile;
    private readonly AppSettings? _settings;
    private readonly Action? _saveSettingsNow;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeDefenderPolicy;
    private int _advSeq;
    private int _engineSeq;
    private CancellationTokenSource? _defenderScanCts;
    private CancellationTokenSource? _multiEngineScanCts;
    private SecurityFacts? _lastFacts;
    private bool _loaded;
    private bool _multiEngineFallbackEnabled;

    public DefenderAdvancedViewModel DefenderAdvanced { get; }

    public CockpitViewModel(
        ISecurityReader reader,
        ISystemMeter meter,
        OverlayViewModel? overlay = null,
        Func<DefenderPuaBackupRecord?>? readPuaBackup = null,
        Func<ApprovedHelperAction, ProtectionMode, CancellationToken, HelperResponse>? executePua = null,
        bool isInstalledBuild = false,
        IDefenderScanner? defenderScanner = null,
        Func<string?>? pickScanFolder = null,
        IHardeningReader? hardeningReader = null,
        Func<ApprovedHardeningChange, HardeningChangeResult>? executeUserHardening = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineHardening = null,
        Func<string, bool>? hasUserHardeningBackup = null,
        Func<string, bool>? hasMachineHardeningBackup = null,
        IDefenderAdvancedReader? defenderAdvancedReader = null,
        IDefenderEventLogReader? defenderEventLogReader = null,
        IPersistenceAuditor? persistenceAuditor = null,
        IEngineSetupManager? engineSetupManager = null,
        IMultiEngineOrchestrator? multiEngineOrchestrator = null,
        Func<string, string?>? pickFile = null,
        AppSettings? settings = null,
        Action? saveSettingsNow = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeDefenderPolicy = null)
    {
        _reader = reader;
        _meter = meter;
        _overlay = overlay;
        _readPuaBackup = readPuaBackup;
        _executePua = executePua;
        _isInstalledBuild = isInstalledBuild;
        _defenderScanner = defenderScanner;
        _pickScanFolder = pickScanFolder;
        _hardeningReader = hardeningReader;
        _executeUserHardening = executeUserHardening;
        _executeMachineHardening = executeMachineHardening;
        _hasUserHardeningBackup = hasUserHardeningBackup;
        _hasMachineHardeningBackup = hasMachineHardeningBackup;
        _defenderAdvancedReader = defenderAdvancedReader;
        _defenderEventLogReader = defenderEventLogReader;
        _persistenceAuditor = persistenceAuditor;
        _engineSetupManager = engineSetupManager;
        _multiEngineOrchestrator = multiEngineOrchestrator;
        _pickFile = pickFile;
        _settings = settings;
        _saveSettingsNow = saveSettingsNow;
        _executeDefenderPolicy = executeDefenderPolicy;

        DefenderAdvanced = new DefenderAdvancedViewModel(
            defenderAdvancedReader,
            defenderEventLogReader,
            persistenceAuditor,
            dispatchPolicyAction: _executeDefenderPolicy is not null && _overlay is not null ? DispatchDefenderUiPolicy : null,
            isInstalledBuild: isInstalledBuild,
            pickFolder: pickScanFolder,
            pickFile: pickFile);

        InitializeHubDefaults();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewTab))]
    [NotifyPropertyChangedFor(nameof(IsSubView))]
    [NotifyPropertyChangedFor(nameof(IsScanTab))]
    [NotifyPropertyChangedFor(nameof(IsProtectionTab))]
    [NotifyPropertyChangedFor(nameof(IsBaselineTab))]
    [NotifyPropertyChangedFor(nameof(IsHardeningTab))]
    [NotifyPropertyChangedFor(nameof(IsPolicyTab))]
    [NotifyPropertyChangedFor(nameof(IsAuditTab))]
    [NotifyPropertyChangedFor(nameof(IsDefenderAdvancedTab))]
    [NotifyPropertyChangedFor(nameof(ActiveSubTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveSubSubtitle))]
    public partial CockpitTab ActiveTab { get; set; } = CockpitTab.Overview;

    public bool IsOverviewTab => ActiveTab == CockpitTab.Overview;
    public bool IsSubView => ActiveTab != CockpitTab.Overview;
    public bool IsScanTab => ActiveTab == CockpitTab.Scan;
    public bool IsProtectionTab => ActiveTab == CockpitTab.Protection;
    public bool IsBaselineTab => ActiveTab == CockpitTab.Baseline;
    public bool IsHardeningTab => ActiveTab == CockpitTab.Hardening;
    public bool IsPolicyTab => ActiveTab == CockpitTab.Policy;
    public bool IsAuditTab => ActiveTab == CockpitTab.Audit;
    public bool IsDefenderAdvancedTab => ActiveTab is CockpitTab.Policy or CockpitTab.Audit;

    public string ActiveSubTitle => ActiveTab switch
    {
        CockpitTab.Scan => Loc.Get("Cockpit_HubScanTitle"),
        CockpitTab.Protection => Loc.Get("Cockpit_HubProtectionTitle"),
        CockpitTab.Baseline => Loc.Get("Cockpit_HubBaselineTitle"),
        CockpitTab.Hardening => Loc.Get("Cockpit_HubHardeningTitle"),
        CockpitTab.Policy => Loc.Get("Cockpit_HubPolicyTitle"),
        CockpitTab.Audit => Loc.Get("Cockpit_HubAuditTitle"),
        _ => Loc.Get("Title_Security"),
    };

    public string ActiveSubSubtitle => ActiveTab switch
    {
        CockpitTab.Scan => Loc.Get("Cockpit_HubScanDesc"),
        CockpitTab.Protection => Loc.Get("Cockpit_HubProtectionDesc"),
        CockpitTab.Baseline => Loc.Get("Cockpit_HubBaselineDesc"),
        CockpitTab.Hardening => Loc.Get("Cockpit_HubHardeningDesc"),
        CockpitTab.Policy => Loc.Get("Cockpit_HubPolicyDesc"),
        CockpitTab.Audit => Loc.Get("Cockpit_HubAuditDesc"),
        _ => Loc.Get("Sub_Security_Center"),
    };

    [ObservableProperty]
    public partial string HubScanBadge { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HubScanTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string HubScanSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string HubProtectionBadge { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HubProtectionTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string HubProtectionSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string HubBaselineBadge { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HubBaselineTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string HubBaselineSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string HubHardeningBadge { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HubHardeningTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string HubHardeningSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string HubPolicyBadge { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HubPolicyTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string HubPolicySummary { get; private set; } = "";

    [ObservableProperty]
    public partial string HubAuditBadge { get; private set; } = "";

    [ObservableProperty]
    public partial Tone HubAuditTone { get; private set; } = Tone.Good;

    [ObservableProperty]
    public partial string HubAuditSummary { get; private set; } = "";

    private void InitializeHubDefaults()
    {
        HubScanBadge = Loc.Get("Cockpit_HubStatusChecked");
        HubScanTone = Tone.Neutral;
        HubScanSummary = Loc.Get("Cockpit_HubScanDesc");

        HubProtectionBadge = Loc.Get("Cockpit_HubStatusChecked");
        HubProtectionTone = Tone.Neutral;
        HubProtectionSummary = Loc.Get("Cockpit_HubProtectionDesc");

        HubBaselineBadge = Loc.Get("Cockpit_HubStatusChecked");
        HubBaselineTone = Tone.Neutral;
        HubBaselineSummary = Loc.Get("Cockpit_HubBaselineDesc");

        HubHardeningBadge = Loc.Get("Cockpit_HubStatusChecked");
        HubHardeningTone = Tone.Neutral;
        HubHardeningSummary = Loc.Get("Cockpit_HubHardeningDesc");

        HubPolicyBadge = Loc.Get(_isInstalledBuild ? "Cockpit_HubPolicyRollback" : "Cockpit_HubReadOnly");
        HubPolicyTone = _isInstalledBuild ? Tone.Brand : Tone.Neutral;
        HubPolicySummary = Loc.Get("Cockpit_HubPolicyDesc");

        HubAuditBadge = Loc.Get("Cockpit_HubReadOnlyAudit");
        HubAuditTone = Tone.Good;
        HubAuditSummary = Loc.Get("Cockpit_HubAuditDesc");
    }

    private void UpdateHubCards()
    {
        // 1. Scan card
        if (IsDefenderScanning)
        {
            HubScanBadge = DefenderScanStatusText;
            HubScanTone = Tone.Brand;
            HubScanSummary = DefenderScanStatusText;
        }
        else
        {
            var av = Checks.FirstOrDefault(c => c.Check.Id == "antivirus");
            var sig = Checks.FirstOrDefault(c => c.Check.Id == "signatures");
            if (av is not null)
            {
                HubScanBadge = av.Check.State switch
                {
                    CheckState.Good => Loc.Get("Cockpit_HubStatusGood"),
                    CheckState.Attention => Loc.Get("Cockpit_HubStatusAttention"),
                    CheckState.Risk => av.State,
                    _ => Loc.Get("Cockpit_HubStatusChecked"),
                };
                HubScanTone = av.Check.State switch
                {
                    CheckState.Good => Tone.Good,
                    CheckState.Attention => Tone.Warn,
                    CheckState.Risk => Tone.Danger,
                    _ => Tone.Neutral,
                };
                HubScanSummary = sig is not null && !string.IsNullOrWhiteSpace(sig.Detail)
                    ? $"{av.Detail.TrimEnd('.', '。')} · {sig.Detail}"
                    : av.Detail;
            }
            else
            {
                HubScanBadge = Loc.Get("Cockpit_HubStatusChecked");
                HubScanTone = Tone.Neutral;
                HubScanSummary = Loc.Get("Cockpit_HubScanDesc");
            }
        }

        // 2. Protection card
        if (Problems.Count > 0)
        {
            HubProtectionBadge = Loc.Format("Cockpit_HubProblemsBadge", Problems.Count);
            HubProtectionTone = Problems.Any(p => p.Check.State == CheckState.Risk) ? Tone.Danger : Tone.Warn;
            var names = string.Join(" · ", Problems.Take(2).Select(p => p.Name));
            HubProtectionSummary = Loc.Format("Cockpit_HubProtectionIssuesFmt", names);
        }
        else if (Checks.Count > 0)
        {
            HubProtectionBadge = Loc.Get("Cockpit_HubStatusAllGood");
            HubProtectionTone = Tone.Good;
            HubProtectionSummary = Loc.Get("Cockpit_HubProtectionDesc");
        }
        else
        {
            HubProtectionBadge = Loc.Get("Cockpit_HubStatusChecked");
            HubProtectionTone = Tone.Neutral;
            HubProtectionSummary = Loc.Get("Cockpit_HubProtectionDesc");
        }

        // 3. Baseline card
        if (HasAdvancedSecurity)
        {
            HubBaselineBadge = Loc.Get("Cockpit_HubStatusChecked");
            HubBaselineTone = Tone.Brand;
            HubBaselineSummary = $"VBS: {AdvVbsText} · BitLocker: {AdvBitLockerText} · LSA: {AdvLsaText}";
        }
        else
        {
            HubBaselineBadge = Loc.Get("Cockpit_HubStatusChecked");
            HubBaselineTone = Tone.Neutral;
            HubBaselineSummary = Loc.Get("Cockpit_HubBaselineDesc");
        }

        // 4. Hardening card
        if (HardeningItems.Count > 0)
        {
            var hardened = HardeningItems.Count(i => i.Item.State == HardeningState.Hardened);
            var weak = HardeningItems.Count(i => i.Item.State == HardeningState.Weak);
            HubHardeningBadge = Loc.Format("Cockpit_HubHardeningBadge", hardened, HardeningItems.Count);
            HubHardeningTone = weak > 0 ? Tone.Warn : (hardened == HardeningItems.Count ? Tone.Good : Tone.Neutral);
            HubHardeningSummary = Loc.Get("Cockpit_HubHardeningDesc");
        }
        else
        {
            HubHardeningBadge = Loc.Get("Cockpit_HubStatusChecked");
            HubHardeningTone = Tone.Neutral;
            HubHardeningSummary = Loc.Get("Cockpit_HubHardeningDesc");
        }

        // 5. Policy card
        HubPolicyBadge = Loc.Get(_isInstalledBuild ? "Cockpit_HubPolicyRollback" : "Cockpit_HubReadOnly");
        HubPolicyTone = _isInstalledBuild ? Tone.Brand : Tone.Neutral;
        HubPolicySummary = Loc.Get("Cockpit_HubPolicyDesc");

        // 6. Audit card
        HubAuditBadge = Loc.Get("Cockpit_HubReadOnlyAudit");
        HubAuditTone = Tone.Good;
        HubAuditSummary = HasAdvancedSecurity && AdvEventsText is not "" and not "—"
            ? $"{AdvEventsText} · {Loc.Get("Cockpit_HubAuditDesc")}"
            : Loc.Get("Cockpit_HubAuditDesc");
    }

    partial void OnIsDefenderScanningChanged(bool value) => UpdateHubCards();

    [RelayCommand]
    private void SelectTab(CockpitTab tab)
    {
        ActiveTab = tab;
        if (tab == CockpitTab.Policy)
        {
            if (DefenderAdvanced.SelectedTab == DefenderAdvancedTab.EventsAndPersistence)
            {
                DefenderAdvanced.SelectTabCommand.Execute(DefenderAdvancedTab.AsrRules);
            }

            _ = DefenderAdvanced.RefreshAsync();
        }
        else if (tab == CockpitTab.Audit)
        {
            DefenderAdvanced.SelectTabCommand.Execute(DefenderAdvancedTab.EventsAndPersistence);
            _ = DefenderAdvanced.RefreshAsync();
        }
    }

    [RelayCommand]
    private void BackToHub() => SelectTab(CockpitTab.Overview);

    [RelayCommand]
    private void OpenScanTab() => SelectTab(CockpitTab.Scan);

    [RelayCommand]
    private void OpenProtectionTab() => SelectTab(CockpitTab.Protection);

    [RelayCommand]
    private void OpenBaselineTab() => SelectTab(CockpitTab.Baseline);

    [RelayCommand]
    private void OpenHardeningTab() => SelectTab(CockpitTab.Hardening);

    [RelayCommand]
    private void OpenPolicyTab() => SelectTab(CockpitTab.Policy);

    [RelayCommand]
    private void OpenAuditTab() => SelectTab(CockpitTab.Audit);

    [RelayCommand]
    private void OpenDeviceSecurity() => OpenSettings("windowsdefender://devicesecurity");

    [RelayCommand]
    private void QuickScanFromHero()
    {
        SelectTab(CockpitTab.Scan);
        if (QuickScanCommand.CanExecute(null))
        {
            _ = QuickScanCommand.ExecuteAsync(null);
        }
    }

    public string YaraXRulesPath
    {
        get => _settings?.YaraXRulesPath ?? "";
        set
        {
            if (_settings is null || string.Equals(_settings.YaraXRulesPath, value, StringComparison.Ordinal))
            {
                return;
            }

            _settings.YaraXRulesPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            _saveSettingsNow?.Invoke();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasYaraXRulesPath));
        }
    }

    public bool HasYaraXRulesPath => !string.IsNullOrWhiteSpace(YaraXRulesPath);
    public string PeScorerBadgeText => Loc.Get("MultiAv_PeScorerBadge");

    [RelayCommand]
    private void PickYaraXRulesFile()
    {
        if (_pickFile?.Invoke("YARA rules|*.yar;*.yara|All files|*.*") is { Length: > 0 } path
            && Core.Tools.LocalFilePathGuard.TryValidateLocalRegularFile(path, out var safe, out _))
        {
            YaraXRulesPath = safe;
        }
    }

    [RelayCommand]
    private void ClearYaraXRules() => YaraXRulesPath = "";

    public void CancelPendingOperations()
    {
        try { _defenderScanCts?.Cancel(); } catch { }
        try { _multiEngineScanCts?.Cancel(); } catch { }
    }

    private void DispatchDefenderUiPolicy(DefenderUiPolicyCommand cmd, Action onCompleted)
    {
        if (_executeDefenderPolicy is null || _overlay is null)
        {
            return;
        }

        DefenderPolicyActionKind? kind = cmd.Kind switch
        {
            DefenderUiPolicyCommand.KindSetAsrRuleMode => DefenderPolicyActionKind.SetAsrRule,
            DefenderUiPolicyCommand.KindSetCfaMode => DefenderPolicyActionKind.SetCfaMode,
            DefenderUiPolicyCommand.KindAddCfaProtectedFolder => DefenderPolicyActionKind.AddCfaProtectedFolder,
            DefenderUiPolicyCommand.KindRemoveCfaProtectedFolder => DefenderPolicyActionKind.RemoveCfaProtectedFolder,
            DefenderUiPolicyCommand.KindAddCfaAllowedApp => DefenderPolicyActionKind.AddCfaAllowedApp,
            DefenderUiPolicyCommand.KindRemoveCfaAllowedApp => DefenderPolicyActionKind.RemoveCfaAllowedApp,
            DefenderUiPolicyCommand.KindRemoveExclusion => DefenderPolicyActionKind.RemoveExclusion,
            DefenderUiPolicyCommand.KindRollback => DefenderPolicyActionKind.RollbackBackup,
            _ => null,
        };
        if (kind is not { } actionKind)
        {
            return;
        }

        // HelperRequest.Validate requires DefenderTarget to be null for SetCfaMode and RollbackBackup.
        var requestTarget = actionKind is DefenderPolicyActionKind.SetCfaMode or DefenderPolicyActionKind.RollbackBackup
            ? null
            : cmd.Target;
        var request = HelperRequest.ApplyDefenderPolicy(
            actionKind,
            target: requestTarget,
            modeValue: cmd.ModeValue,
            exclusionKind: cmd.ExclusionKind,
            backupId: cmd.BackupId);
        if (!request.Validate(out var validationError))
        {
            DefenderAdvanced.SetStatus(string.IsNullOrWhiteSpace(validationError)
                ? Loc.Get("DefAdv_ValidationRejected")
                : validationError);
            return;
        }

        var lines = new List<ResultLine> { new(cmd.Summary, cmd.Detail) };
        _overlay.RequestHelperAction(
            request,
            $"defender:{actionKind}",
            cmd.Summary,
            lines,
            "Services_ConfirmNote",
            _executeDefenderPolicy,
            onFinished: onCompleted,
            onResult: response =>
            {
                if (response.BackupId is { Length: > 0 } bid)
                {
                    if (actionKind != DefenderPolicyActionKind.RollbackBackup && !string.IsNullOrWhiteSpace(cmd.Target))
                    {
                        DefenderAdvanced.SetBackupId(cmd.Target!, bid);
                    }

                    DefenderAdvanced.SetLastBackupId(bid);
                }
            });
    }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = Loc.Get("Cockpit_Reading");

    [ObservableProperty]
    public partial string CheckedAt { get; private set; } = "";

    [ObservableProperty]
    public partial string Counts { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<CheckCard> Checks { get; private set; } = [];

    // Problems are listed first with their way out; everything else stays compact.
    [ObservableProperty]
    public partial IReadOnlyList<CheckCard> Problems { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<CheckCard> Others { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<MeterCard> Meters { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ThreatRow> Threats { get; private set; } = [];

    [ObservableProperty]
    public partial string ThreatNote { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunDefenderScan))]
    [NotifyCanExecuteChangedFor(nameof(QuickScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(FullScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(CustomScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelDefenderScanCommand))]
    public partial bool IsDefenderScanning { get; private set; }

    [ObservableProperty]
    public partial string DefenderScanStatusText { get; private set; } = Loc.Get("DefenderScan_Ready");

    [ObservableProperty]
    public partial IReadOnlyList<HardeningRow> HardeningItems { get; private set; } = [];

    public bool HasHardeningItems => HardeningItems.Count > 0;
    public bool ShowDefenderScanCard => _defenderScanner is not null;
    public bool ShowMultiEngineSection => _engineSetupManager is not null || _multiEngineOrchestrator is not null;

    public bool MultiEngineScanEnabled
    {
        get => _settings?.MultiEngineScanEnabled ?? _multiEngineFallbackEnabled;
        set
        {
            var current = MultiEngineScanEnabled;
            if (value == current)
            {
                return;
            }

            if (_settings is not null)
            {
                _settings.MultiEngineScanEnabled = value;
                _saveSettingsNow?.Invoke();
            }
            else
            {
                _multiEngineFallbackEnabled = value;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(MultiEngineModeText));
            OnPropertyChanged(nameof(CanRunMultiEngineScan));
            RunMultiEngineFolderScanCommand.NotifyCanExecuteChanged();
            if (value && _engineSetupManager is not null && EngineCards.Count == 0)
            {
                _ = RefreshEnginesAsync();
            }
        }
    }

    public string MultiEngineModeText => Loc.Get(MultiEngineScanEnabled ? "MultiAv_ModeEnhanced" : "MultiAv_ModeDefenderOnly");

    public ObservableCollection<MultiEngineCard> EngineCards { get; } = [];
    public ObservableCollection<MultiEngineFindingRow> MultiEngineFindings { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultiEngineStatus))]
    public partial string MultiEngineStatusText { get; private set; } = "";

    public bool HasMultiEngineStatus => MultiEngineStatusText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultiEngineFindings))]
    public partial int MultiEngineFindingCount { get; private set; }

    public bool HasMultiEngineFindings => MultiEngineFindingCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunMultiEngineScan))]
    [NotifyCanExecuteChangedFor(nameof(RunMultiEngineFolderScanCommand))]
    public partial bool IsMultiEngineScanning { get; private set; }

    public bool CanRunMultiEngineScan =>
        MultiEngineScanEnabled
        && !IsMultiEngineScanning
        && _multiEngineOrchestrator is not null
        && _pickScanFolder is not null;

    [ObservableProperty]
    public partial bool HasAdvancedSecurity { get; private set; }

    [ObservableProperty]
    public partial string AdvExclusionsText { get; private set; } = "—";

    [ObservableProperty]
    public partial Tone AdvExclusionsTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string AdvAsrText { get; private set; } = "—";

    [ObservableProperty]
    public partial string AdvCfaText { get; private set; } = "—";

    [ObservableProperty]
    public partial string AdvVbsText { get; private set; } = "—";

    [ObservableProperty]
    public partial string AdvBitLockerText { get; private set; } = "—";

    [ObservableProperty]
    public partial string AdvLsaText { get; private set; } = "—";

    [ObservableProperty]
    public partial string AdvEventsText { get; private set; } = "—";

    [ObservableProperty]
    public partial string AdvPersistenceText { get; private set; } = "—";
    public bool CanPickScanFolder => _pickScanFolder is not null;
    public bool CanRunDefenderScan
    {
        get
        {
            if (IsDefenderScanning || _defenderScanner is not { IsAvailable: true })
            {
                return false;
            }

            if (_lastFacts is null)
            {
                return true;
            }

            var thirdParty = _lastFacts.Antivirus?.Any(p => !p.IsDefender && p.State == AntivirusState.On) == true;
            return !thirdParty && _lastFacts.Defender?.Active == true;
        }
    }

    public bool CanCancelDefenderScan => IsDefenderScanning;

    private async Task LoadAdvancedSecurityAsync(IDefenderAdvancedReader advReader)
    {
        var seq = Interlocked.Increment(ref _advSeq);
        try
        {
            var snap = await advReader.ReadAllAsync();
            if (seq != Volatile.Read(ref _advSeq))
            {
                return;
            }

            var exclHigh = snap.Exclusions.CriticalCount + snap.Exclusions.HighCount;
            AdvExclusionsText = snap.Exclusions.IsAvailable
                ? $"{snap.Exclusions.TotalCount} ({exclHigh}↑)"
                : Loc.Get("Cockpit_AdvUnavailable");
            AdvExclusionsTone = !snap.Exclusions.IsAvailable ? Tone.Neutral
                : exclHigh > 0 ? Tone.Warn
                : Tone.Good;
            var asrBlocked = snap.AsrRules.Count(r => r.Mode == AsrRuleMode.Block);
            AdvAsrText = $"{asrBlocked}/{snap.AsrRules.Count}";
            AdvCfaText = snap.Cfa.IsAvailable ? UiLabels.CfaModeLabel(snap.Cfa.Mode) : Loc.Get("Cockpit_AdvUnavailable");
            AdvVbsText = snap.Baseline.DeviceGuard.IsAvailable ? UiLabels.VbsStatusLabel(snap.Baseline.DeviceGuard.VbsStatus) : Loc.Get("Cockpit_AdvUnavailable");
            var protectedVols = snap.Baseline.BitLocker.Volumes.Count(v => v.ProtectionStatus == BitLockerProtectionState.On);
            AdvBitLockerText = snap.Baseline.BitLocker.IsAvailable
                ? $"{protectedVols}/{snap.Baseline.BitLocker.Volumes.Count}"
                : Loc.Get("Cockpit_AdvUnavailable");
            AdvLsaText = snap.Baseline.LsaProtection.IsAvailable && snap.Baseline.LsaProtection.IsEnabled is { } lsaOn
                ? (lsaOn ? Loc.Get("Cockpit_AdvOn") : Loc.Get("Cockpit_AdvOff"))
                : Loc.Get("Cockpit_AdvUnavailable");
            if (_defenderEventLogReader is { } evReader)
            {
                var evSnap = await evReader.ReadRecentAsync(50);
                if (seq == Volatile.Read(ref _advSeq))
                {
                    AdvEventsText = evSnap.IsAvailable
                        ? Loc.Format("Cockpit_AdvEventsCount", evSnap.TotalCount)
                        : Loc.Get("Cockpit_AdvUnavailable");
                }
            }

            if (_persistenceAuditor is { } pAuditor)
            {
                var pSnap = await pAuditor.AuditAsync(200);
                if (seq == Volatile.Read(ref _advSeq))
                {
                    if (!pSnap.IfeoReadable && !pSnap.RootCertificatesReadable && !pSnap.BrowserExtensionsReadable)
                    {
                        AdvPersistenceText = Loc.Get("Cockpit_AdvUnavailable");
                    }
                    else
                    {
                        var ifeoTxt = pSnap.IfeoReadable ? pSnap.IfeoEntries.Count.ToString() : "?";
                        var rootTxt = pSnap.RootCertificatesReadable ? pSnap.RootCertificates.Count(c => !c.IsMicrosoftIssued).ToString() : "?";
                        var extTxt = pSnap.BrowserExtensionsReadable
                            ? pSnap.BrowserExtensions.Count + (pSnap.ExtensionsTruncated ? "+" : "")
                            : "?";
                        AdvPersistenceText = Loc.Format("Cockpit_AdvPersistSummary", ifeoTxt, rootTxt, extTxt);
                    }
                }
            }

            HasAdvancedSecurity = true;
            UpdateHubCards();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Reads once, the first time the page is shown.</summary>
    public Task LoadAsync() => _loaded ? Task.CompletedTask : RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        _loaded = true;
        Summary = Loc.Get("Cockpit_Reading");
        try
        {
            if (_defenderAdvancedReader is { } advReader)
            {
                _ = LoadAdvancedSecurityAsync(advReader);
            }

            if (ActiveTab is CockpitTab.Policy or CockpitTab.Audit)
            {
                _ = DefenderAdvanced.RefreshAsync();
            }

            if (MultiEngineScanEnabled && _engineSetupManager is not null)
            {
                _ = RefreshEnginesAsync();
            }

            var result = await Task.Run(() =>
            {
                SecurityFacts facts;
                try
                {
                    facts = _reader.Read();
                }
                catch (Exception)
                {
                    facts = new SecurityFacts();
                }

                IReadOnlyList<HardeningItem> hardeningRaw = [];
                Dictionary<string, bool> userBackups = new(StringComparer.Ordinal);
                if (_hardeningReader is not null)
                {
                    try
                    {
                        hardeningRaw = _hardeningReader.ReadAll(
                            _isInstalledBuild,
                            _hasMachineHardeningBackup ?? (_ => false),
                            () => _readPuaBackup?.Invoke() is not null,
                            preloadedFacts: facts);
                    }
                    catch (Exception)
                    {
                        hardeningRaw = [];
                    }

                    foreach (var item in hardeningRaw.Where(i => i.Scope == HardeningScope.CurrentUser))
                    {
                        try
                        {
                            userBackups[item.Id] = _hasUserHardeningBackup?.Invoke(item.Id) == true;
                        }
                        catch (Exception)
                        {
                            userBackups[item.Id] = false;
                        }
                    }
                }

                return (facts, hardeningRaw, userBackups);
            });
            Show(result.facts, result.hardeningRaw, result.userBackups);
        }
        catch (Exception)
        {
            Show(new SecurityFacts(), [], new Dictionary<string, bool>());
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Show(SecurityFacts facts, IReadOnlyList<HardeningItem> hardeningRaw, IReadOnlyDictionary<string, bool> userBackups)
    {
        _lastFacts = facts;
        var checks = SecurityEvaluator.Evaluate(facts);
        Checks = checks.Select(c => ToCard(c, facts)).ToList();
        Problems = Checks.Where(c => c.NeedsAction).ToList();
        Others = Checks.Where(c => !c.NeedsAction).ToList();

        var problems = checks.Count(c => c.State is CheckState.Risk or CheckState.Attention);
        var unknown = checks.Count(c => c.State == CheckState.Unknown);
        var good = checks.Count(c => c.State == CheckState.Good);
        // "All fine" is only said when something was actually read.
        var title = problems > 0 ? Loc.Format("Cockpit_Problems", problems)
            : good > 0 ? Loc.Get("Cockpit_Fine")
            : Loc.Get("Cockpit_Unreadable");
        Summary = unknown > 0 && good + problems > 0 ? title + " " + Loc.Format("Cockpit_Unknown", unknown) : title;
        CheckedAt = Loc.Format("Cockpit_CheckedAt", DateTime.Now.ToString("t"));
        Counts = Loc.Format("Cockpit_Counts", good, checks.Count);

        Threats = facts.Threats?.Select(t => new ThreatRow(t.Time.LocalDateTime.ToString("g"), t.Name)).ToList() ?? [];
        ThreatNote = facts.Threats is null ? Loc.Get("Cockpit_ThreatsUnknown")
            : Threats.Count == 0 ? Loc.Get("Cockpit_NoThreats")
            : "";

        OnPropertyChanged(nameof(CanRunDefenderScan));
        QuickScanCommand.NotifyCanExecuteChanged();
        FullScanCommand.NotifyCanExecuteChanged();
        CustomScanCommand.NotifyCanExecuteChanged();

        HardeningItems = _hardeningReader is null
            ? []
            : hardeningRaw.Select(item => ToHardeningRow(item, userBackups)).ToList();
        OnPropertyChanged(nameof(HasHardeningItems));
        UpdateHubCards();
    }

    private HardeningRow ToHardeningRow(HardeningItem item, IReadOnlyDictionary<string, bool> userBackups)
    {
        var idKey = item.Id.Replace('.', '_');
        var title = Loc.Get("Hardening_Title_" + idKey);
        var note = Loc.Get("Hardening_Note_" + idKey);
        var scopeLabel = item.Scope == HardeningScope.CurrentUser
            ? Loc.Get("Hardening_ScopeUser")
            : Loc.Get("Hardening_ScopeMachine");
        var stateLabel = Loc.Get("Hardening_State_" + item.State);
        var stateTone = item.State switch
        {
            HardeningState.Hardened => Tone.Good,
            HardeningState.Weak => Tone.Warn,
            _ => Tone.Neutral,
        };

        var hasBackup = item.Scope == HardeningScope.CurrentUser
            ? userBackups.GetValueOrDefault(item.Id)
            : item.HasBackup;
        var canApply = item.Scope == HardeningScope.CurrentUser
            ? item.State == HardeningState.Weak && _executeUserHardening is not null && _overlay is not null
            : item.Id == HardeningCatalog.DefenderPua
                ? item.CanApply && _isInstalledBuild && _executePua is not null && _overlay is not null
                : item.CanApply && _isInstalledBuild && _executeMachineHardening is not null && _overlay is not null;
        var canRestore = item.Scope == HardeningScope.CurrentUser
            ? hasBackup && _executeUserHardening is not null && _overlay is not null
            : item.Id == HardeningCatalog.DefenderPua
                ? item.CanRestore && _isInstalledBuild && _executePua is not null && _overlay is not null
                : item.CanRestore && _isInstalledBuild && _executeMachineHardening is not null && _overlay is not null;

        var isRestore = !canApply && canRestore;
        var canAct = canApply || canRestore;
        var actionLabel = isRestore ? Loc.Get("History_Restore") : Loc.Get("Hardening_Apply");
        var hint = item.Scope == HardeningScope.Machine && item.RequiresInstalledBuild
            ? Loc.Get("Hardening_InstalledOnly")
            : "";

        return new HardeningRow(item, title, note, stateLabel, stateTone, scopeLabel, actionLabel, canAct, isRestore, hint);
    }

    [RelayCommand(CanExecute = nameof(CanRunDefenderScan))]
    private Task QuickScanAsync() => RunDefenderScanAsync(DefenderScanType.Quick, null);

    [RelayCommand(CanExecute = nameof(CanRunDefenderScan))]
    private Task FullScanAsync() => RunDefenderScanAsync(DefenderScanType.Full, null);

    [RelayCommand(CanExecute = nameof(CanRunDefenderScan))]
    private Task CustomScanAsync()
    {
        var path = _pickScanFolder?.Invoke();
        return string.IsNullOrWhiteSpace(path)
            ? Task.CompletedTask
            : RunDefenderScanAsync(DefenderScanType.CustomPath, path);
    }

    [RelayCommand(CanExecute = nameof(CanCancelDefenderScan))]
    private void CancelDefenderScan() => _defenderScanCts?.Cancel();

    private async Task RunDefenderScanAsync(DefenderScanType scanType, string? targetPath)
    {
        if (IsDefenderScanning || _defenderScanner is null)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _defenderScanCts = cts;
        IsDefenderScanning = true;
        DefenderScanStatusText = Loc.Get("DefenderScan_Running");
        try
        {
            var result = await _defenderScanner.RunAsync(scanType, targetPath, cts.Token);
            DefenderScanStatusText = Loc.Get("DefenderScan_Status_" + result.Status);
            _ = RefreshAsync();
        }
        catch (Exception)
        {
            DefenderScanStatusText = Loc.Get("DefenderScan_Status_Failed");
        }
        finally
        {
            _defenderScanCts = null;
            IsDefenderScanning = false;
        }
    }

    [RelayCommand]
    private void ApplyOrRestoreHardening(HardeningRow? row)
    {
        if (row is null || !row.CanAct || _overlay is null)
        {
            return;
        }

        if (row.Item.Id == HardeningCatalog.DefenderPua)
        {
            if (!_isInstalledBuild || _executePua is null || _overlay is null)
            {
                return;
            }

            if (row.IsRestoreAction)
            {
                if (_readPuaBackup?.Invoke() is { } backup)
                {
                    _overlay.RequestHelperAction(
                        HelperRequest.RestoreDefenderPua(backup.OriginalMode),
                        "defender-pua-restore",
                        Loc.Get("Cockpit_RestorePua"),
                        [new ResultLine(Loc.Get("Check_pua"), Loc.Format("Helper_PuaChange", Loc.Get("PuaMode_On"), Loc.Get("PuaMode_" + backup.OriginalMode)))],
                        "Cockpit_PuaConfirmRestoreNote",
                        (approved, cancel) => _executePua(approved, ProtectionMode.On, cancel),
                        () => _ = RefreshAsync());
                }
            }
            else if (_lastFacts?.Defender is { Active: true, Pua: ProtectionMode.Off or ProtectionMode.Audit } defender)
            {
                var observed = defender.Pua.Value;
                _overlay.RequestHelperAction(
                    HelperRequest.EnableDefenderPua(),
                    "defender-pua-enable",
                    Loc.Get("Cockpit_EnablePua"),
                    [new ResultLine(Loc.Get("Check_pua"), Loc.Format("Helper_PuaChange", Loc.Get("PuaMode_" + observed), Loc.Get("PuaMode_On")))],
                    "Cockpit_PuaConfirmEnableNote",
                    (approved, cancel) => _executePua(approved, observed, cancel),
                    () => _ = RefreshAsync());
            }

            return;
        }

        if (row.Item.Scope == HardeningScope.CurrentUser)
        {
            if (_executeUserHardening is null)
            {
                return;
            }

            var req = new HardeningChangeRequest(row.Item.Id, row.IsRestoreAction);
            _overlay.RequestHardeningChange(req, row.Title, _executeUserHardening, () => _ = RefreshAsync());
        }
        else
        {
            if (!_isInstalledBuild || _executeMachineHardening is null)
            {
                return;
            }

            var req = row.IsRestoreAction
                ? HelperRequest.RestoreHardening(row.Item.Id)
                : HelperRequest.ApplyHardening(row.Item.Id);
            _overlay.RequestHelperAction(
                req,
                row.IsRestoreAction ? "hardening-restore" : "hardening-apply",
                Loc.Format(row.IsRestoreAction ? "Hardening_ConfirmRestoreSummary" : "Hardening_ConfirmApplySummary", row.Title),
                [new ResultLine(row.Title, row.ScopeLabel)],
                row.IsRestoreAction ? "Hardening_ConfirmRestoreNote" : "Hardening_ConfirmApplyNote",
                _executeMachineHardening,
                () => _ = RefreshAsync());
        }
    }

    private CheckCard ToCard(SecurityCheck check, SecurityFacts facts)
    {
        string? puaAction = null;
        string? puaHint = null;
        if (check.Id == "pua" && facts.Defender is { Active: true } defender)
        {
            var thirdParty = facts.Antivirus?.Any(p => !p.IsDefender && p.State == AntivirusState.On) == true;
            if (!thirdParty)
            {
                if (defender.Pua is ProtectionMode.Off or ProtectionMode.Audit)
                {
                    if (_isInstalledBuild && _executePua is not null && _overlay is not null)
                    {
                        puaAction = Loc.Get("Cockpit_EnablePua");
                    }
                    else
                    {
                        puaHint = Loc.Get("Cockpit_PuaInstalledOnly");
                    }
                }
                else if (defender.Pua == ProtectionMode.On
                    && _isInstalledBuild && _executePua is not null && _overlay is not null
                    && _readPuaBackup?.Invoke() is not null)
                {
                    puaAction = Loc.Get("Cockpit_RestorePua");
                }
            }
        }

        return new(
            check,
            Loc.Get("Check_" + check.Id),
            Loc.Get("State_" + check.State),
            Loc.Format("Detail_" + check.Detail, check.Argument),
            check.State switch
            {
                CheckState.Good => SymbolRegular.CheckmarkCircle24,
                CheckState.Attention => SymbolRegular.Warning24,
                CheckState.Risk => SymbolRegular.ErrorCircle24,
                CheckState.Info => SymbolRegular.Info24,
                CheckState.NotApplicable => SymbolRegular.SubtractCircle24,
                _ => SymbolRegular.QuestionCircle24,
            },
            check.State is CheckState.NotApplicable ? null : SettingsPages.GetValueOrDefault(check.Id),
            puaAction,
            puaHint);
    }

    [RelayCommand]
    private void TogglePua()
    {
        if (!_isInstalledBuild || _executePua is null || _overlay is null || _lastFacts?.Defender is not { Active: true } defender)
        {
            return;
        }

        var thirdParty = _lastFacts.Antivirus?.Any(p => !p.IsDefender && p.State == AntivirusState.On) == true;
        if (thirdParty)
        {
            return;
        }

        if (defender.Pua is ProtectionMode.Off or ProtectionMode.Audit)
        {
            var observed = defender.Pua.Value;
            _overlay.RequestHelperAction(
                HelperRequest.EnableDefenderPua(),
                "defender-pua-enable",
                Loc.Get("Cockpit_EnablePua"),
                [new ResultLine(Loc.Get("Check_pua"), Loc.Format("Helper_PuaChange", Loc.Get("PuaMode_" + observed), Loc.Get("PuaMode_On")))],
                "Cockpit_PuaConfirmEnableNote",
                (approved, cancel) => _executePua(approved, observed, cancel),
                () => _ = RefreshAsync());
        }
        else if (defender.Pua == ProtectionMode.On && _readPuaBackup?.Invoke() is { } backup)
        {
            _overlay.RequestHelperAction(
                HelperRequest.RestoreDefenderPua(backup.OriginalMode),
                "defender-pua-restore",
                Loc.Get("Cockpit_RestorePua"),
                [new ResultLine(Loc.Get("Check_pua"), Loc.Format("Helper_PuaChange", Loc.Get("PuaMode_On"), Loc.Get("PuaMode_" + backup.OriginalMode)))],
                "Cockpit_PuaConfirmRestoreNote",
                (approved, cancel) => _executePua(approved, ProtectionMode.On, cancel),
                () => _ = RefreshAsync());
        }
    }

    /// <summary>Takes one resource reading; the view calls this once a second while visible.</summary>
    public void Tick()
    {
        ResourceSample sample;
        try
        {
            sample = _meter.Sample();
        }
        catch (Exception)
        {
            Meters = [];
            return;
        }

        if (Meters.Count == 0)
        {
            Meters = [new(Loc.Get("Meter_Cpu")), new(Loc.Get("Meter_Memory")), new(Loc.Get("Meter_Disk")), new(Loc.Get("Meter_Network"), scale: 0)];
        }

        Set(Meters[0], sample.CpuPercent is double cpu ? $"{cpu:0}%" : "…", "", sample.CpuPercent ?? 0);
        Share(Meters[1], sample.MemoryUsed, sample.MemoryTotal);
        Share(Meters[2], sample.DiskUsed, sample.DiskTotal);
        Set(Meters[3], "↓ " + Rate(sample.DownPerSecond), "↑ " + Rate(sample.UpPerSecond), sample.DownPerSecond / 1024.0);
    }

    private static void Set(MeterCard card, string value, string note, double reading)
    {
        (card.Value, card.Note) = (value, note);
        card.Add(reading);
    }

    private static void Share(MeterCard card, long used, long total)
    {
        var percent = total > 0 ? 100.0 * used / total : 0;
        const double gib = 1024.0 * 1024 * 1024;
        Set(card, $"{percent:0}%", $"{used / gib:0.#} / {total / gib:0.#} GB", percent);
    }

    private static string Rate(long bytesPerSecond) => bytesPerSecond >= 1024 * 1024
        ? $"{bytesPerSecond / (1024.0 * 1024):0.#} MB/s"
        : $"{bytesPerSecond / 1024.0:0} KB/s";

    [RelayCommand]
    private void OpenSettings(string? page)
    {
        if (page is null || !SettingsPages.ContainsValue(page))
        {
            return;
        }

        // A program name is resolved in System32 only, never through the search path.
        var target = page.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Environment.SystemDirectory, page)
            : page;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            CheckedAt = Loc.Get("Cockpit_OpenFailed");
        }
    }

    [RelayCommand]
    public async Task RefreshEnginesAsync()
    {
        if (_engineSetupManager is null)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _engineSeq);
        try
        {
            var detected = await Task.Run(() => _engineSetupManager.DetectAll());
            if (seq != Volatile.Read(ref _engineSeq))
            {
                return;
            }

            var map = detected.ToDictionary(d => d.Kind);
            EngineCards.Clear();
            foreach (var desc in ExternalEngineCatalog.All)
            {
                var avail = map.GetValueOrDefault(desc.Kind);
                var ready = avail?.IsAvailable == true;
                var hasUrl = !string.IsNullOrWhiteSpace(_engineSetupManager.GetOfficialDownloadUrl(desc.Kind));
                var hasScoop = !string.IsNullOrWhiteSpace(_engineSetupManager.GetScoopInstallCommand(desc.Kind));
                var isClamAv = desc.Kind == ScanEngineKind.ClamAv;
                var hasCopy = hasScoop || isClamAv;
                var copyLabel = isClamAv ? Loc.Get("MultiAv_CopyWinget") : Loc.Get("MultiAv_CopyScoop");
                var canImport = desc.Kind != ScanEngineKind.PeHeuristic && _pickFile is not null;
                EngineCards.Add(new MultiEngineCard(
                    desc.Kind,
                    UiLabels.MultiEngineName(desc.Kind),
                    desc.License,
                    UiLabels.MultiEngineDesc(desc.Kind, desc.Description),
                    desc.IsRecommendedSecondary,
                    ready,
                    Loc.Get(ready ? "MultiAv_Ready" : "MultiAv_NotInstalled"),
                    ready ? Tone.Good : Tone.Neutral,
                    avail?.ExecutablePath,
                    hasUrl,
                    canImport,
                    hasCopy,
                    copyLabel));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MultiEngineStatusText = e.Message;
        }
    }

    [RelayCommand]
    private void OpenEngineDownload(ScanEngineKind kind)
    {
        if (_engineSetupManager is null)
        {
            return;
        }

        var url = _engineSetupManager.GetOfficialDownloadUrl(kind);
        var catalogUrl = ExternalEngineCatalog.TryGet(kind, out var desc) ? desc?.OfficialDownloadUrl : null;
        if (string.IsNullOrWhiteSpace(url)
            || !string.Equals(url, catalogUrl, StringComparison.Ordinal)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            MultiEngineStatusText = Loc.Get("Cockpit_OpenFailed");
        }
    }

    [RelayCommand]
    private async Task ImportEngineAsync(ScanEngineKind kind)
    {
        if (_engineSetupManager is null || _pickFile is null || kind == ScanEngineKind.PeHeuristic)
        {
            return;
        }

        var file = _pickFile("Engine archive or binary|*.zip;*.exe|All files|*.*");
        if (string.IsNullOrWhiteSpace(file))
        {
            return;
        }

        if (!Core.Tools.LocalFilePathGuard.TryValidateLocalRegularFile(file, out var validatedFile, out var pathError))
        {
            MultiEngineStatusText = pathError;
            return;
        }

        string sha256;
        try
        {
            await using var fs = new FileStream(validatedFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            var digest = await System.Security.Cryptography.SHA256.HashDataAsync(fs);
            sha256 = Convert.ToHexStringLower(digest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MultiEngineStatusText = e.Message;
            return;
        }

        var confirmMsg = Loc.Format("MultiAv_ImportConfirm", ExternalEngineCatalog.GetRequired(kind).DisplayName, validatedFile, sha256);
        if (System.Windows.MessageBox.Show(confirmMsg, Loc.Get("AppName"), System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            var result = await Task.Run(() => _engineSetupManager.ImportEngineArchiveOrBinary(kind, validatedFile));
            MultiEngineStatusText = result.Succeeded
                ? Loc.Format("MultiAv_ImportOk", ExternalEngineCatalog.GetRequired(kind).DisplayName)
                : (result.Error ?? Loc.Get("MultiAv_ImportFailed"));
            await RefreshEnginesAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MultiEngineStatusText = e.Message;
        }
    }

    [RelayCommand]
    private void CopyEngineInstallCommand(ScanEngineKind kind)
    {
        if (_engineSetupManager is null)
        {
            return;
        }

        string? cmd = kind == ScanEngineKind.ClamAv
            ? "winget " + string.Join(' ', _engineSetupManager.BuildClamAvWinGetInstallArgs(
                acceptPackageAgreements: false, acceptSourceAgreements: false))
            : _engineSetupManager.GetScoopInstallCommand(kind);
        if (string.IsNullOrWhiteSpace(cmd))
        {
            return;
        }

        try
        {
            Clipboard.SetText(cmd);
            MultiEngineStatusText = Loc.Get("Toolbox_Copied");
        }
        catch (Exception)
        {
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunMultiEngineScan))]
    private async Task RunMultiEngineFolderScanAsync()
    {
        if (_multiEngineOrchestrator is null || _pickScanFolder is null || !MultiEngineScanEnabled)
        {
            return;
        }

        var folder = _pickScanFolder();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        _multiEngineScanCts?.Cancel();
        _multiEngineScanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _multiEngineScanCts = cts;
        IsMultiEngineScanning = true;
        MultiEngineFindings.Clear();
        MultiEngineFindingCount = 0;
        MultiEngineStatusText = Loc.Get("MultiAv_Scanning");
        try
        {
            var report = await _multiEngineOrchestrator.ScanAsync(folder, MultiEngineScanMode.MultiEngine, cancel: cts.Token);
            foreach (var f in report.Findings)
            {
                var tone = f.Severity switch
                {
                    EngineFindingSeverity.Critical or EngineFindingSeverity.High => Tone.Danger,
                    EngineFindingSeverity.Medium => Tone.Warn,
                    _ => Tone.Neutral,
                };
                MultiEngineFindings.Add(new MultiEngineFindingRow(
                    UiLabels.MultiEngineName(f.Engine),
                    UiLabels.MultiEngineSeverity(f.Severity),
                    tone,
                    f.TargetPath,
                    f.Message));
            }

            MultiEngineFindingCount = MultiEngineFindings.Count;
            var completed = report.EngineReports.Count(r => r.Status == EngineRunStatus.Completed);
            var failed = report.EngineReports.Count(r => r.Status is EngineRunStatus.Failed or EngineRunStatus.TimedOut);
            var unavailable = report.EngineReports.Count(r => r.Status is EngineRunStatus.Unavailable or EngineRunStatus.Skipped);
            var cancelled = report.EngineReports.Count(r => r.Status == EngineRunStatus.Cancelled);
            var truncated = report.EngineReports.Any(r => r.OutputTruncated);

            if (cancelled > 0)
            {
                MultiEngineStatusText = Loc.Get("DefenderScan_Cancelled");
            }
            else if (MultiEngineFindingCount > 0)
            {
                MultiEngineStatusText = failed > 0 || truncated
                    ? Loc.Format("MultiAv_ScanFindingsIncomplete", MultiEngineFindingCount, completed, unavailable, failed)
                    : Loc.Format("MultiAv_ScanFindings", MultiEngineFindingCount, completed);
            }
            else if (completed > 0 && failed == 0 && !truncated)
            {
                MultiEngineStatusText = unavailable > 0
                    ? Loc.Format("MultiAv_ScanIncomplete", completed, unavailable, failed)
                    : Loc.Format("MultiAv_ScanClean", completed);
            }
            else
            {
                MultiEngineStatusText = Loc.Format("MultiAv_ScanIncomplete", completed, unavailable, failed);
            }
        }
        catch (OperationCanceledException)
        {
            MultiEngineStatusText = Loc.Get("DefenderScan_Cancelled");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MultiEngineStatusText = e.Message;
        }
        finally
        {
            if (ReferenceEquals(_multiEngineScanCts, cts))
            {
                _multiEngineScanCts = null;
            }

            cts.Dispose();
            IsMultiEngineScanning = false;
        }
    }
}
