using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core.Security;

namespace OpenPCManager.App.ViewModels;

public enum DefenderAdvancedTab
{
    Exclusions,
    AsrRules,
    Cfa,
    EventsAndPersistence,
}

/// <summary>
/// UI-layer command dispatched to the host (Phase 2 maps this to HelperRequest.ApplyDefenderPolicy
/// via OverlayViewModel.RequestHelperAction) so this ViewModel has zero direct dependency on
/// unmerged HelperOperation enum members.
/// </summary>
public sealed record DefenderUiPolicyCommand(
    string Kind,
    string? Target,
    int? ModeValue,
    DefenderExclusionKind? ExclusionKind,
    string? BackupId,
    string Summary,
    string Detail)
{
    public const string KindSetAsrRuleMode = "SetAsrRuleMode";
    public const string KindSetCfaMode = "SetCfaMode";
    public const string KindAddCfaProtectedFolder = "AddCfaProtectedFolder";
    public const string KindRemoveCfaProtectedFolder = "RemoveCfaProtectedFolder";
    public const string KindAddCfaAllowedApp = "AddCfaAllowedApp";
    public const string KindRemoveCfaAllowedApp = "RemoveCfaAllowedApp";
    public const string KindRemoveExclusion = "RemoveExclusion";
    public const string KindRollback = "Rollback";
}

public sealed record DefenderExclusionRow(
    DefenderExclusionEntry Entry,
    string KindLabel,
    string RiskLabel,
    Tone RiskTone,
    string ReasonsText,
    bool CanRemove)
{
    public DefenderExclusionKind Kind => Entry.Kind;
    public string Value => Entry.Value;
    public DefenderExclusionRisk Risk => Entry.Risk;
    public IReadOnlyList<string> ReasonKeys => Entry.ReasonKeys;
    public string AutomationId => $"DefAdv_Excl_{Kind}_{Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(Value))}";

    public override string ToString() => $"{KindLabel}: {Value} ({RiskLabel})";
}

public sealed record AsrModeOption(AsrRuleMode Mode, string Label);

public sealed record CfaModeOption(CfaMode Mode, string Label);

public sealed record DefenderEventFilterOption(DefenderEventKind? Kind, string Label);

public sealed partial class AsrRuleRow : ObservableObject
{
    public AsrRuleRow(
        AsrRuleDefinition rule,
        AsrRuleMode currentMode,
        bool isConfigured,
        string name,
        string description,
        string currentModeLabel,
        Tone currentModeTone,
        string? backupId,
        bool canMutate)
    {
        Rule = rule;
        CurrentMode = currentMode;
        IsConfigured = isConfigured;
        Name = name;
        Description = description;
        CurrentModeLabel = currentModeLabel;
        CurrentModeTone = currentModeTone;
        BackupId = backupId;
        CanApply = canMutate;
        CanRollback = canMutate && !string.IsNullOrWhiteSpace(backupId);
        SelectedMode = AsrCatalog.IsValidActionMode(currentMode) ? currentMode : AsrRuleMode.Audit;
    }

    public AsrRuleDefinition Rule { get; }
    public string Guid => Rule.Guid;
    public string Id => Rule.Id;
    public string Name { get; }
    public string Description { get; }
    public string DocsUrl => Rule.DocsUrl;
    public AsrRuleMode CurrentMode { get; }
    public bool IsConfigured { get; }
    public string CurrentModeLabel { get; }
    public Tone CurrentModeTone { get; }
    public string? BackupId { get; }
    public bool CanApply { get; }
    public bool CanRollback { get; }

    [ObservableProperty]
    public partial AsrRuleMode SelectedMode { get; set; }

    public override string ToString() => $"{Name} ({CurrentModeLabel})";
}

public sealed record CfaFolderRow(
    string Path,
    bool IsDefaultFolder,
    bool IsValid,
    string? ErrorText,
    bool CanRemove)
{
    public bool HasError => !string.IsNullOrEmpty(ErrorText);
    public override string ToString() => Path;
}

public sealed record CfaAppRow(
    string Path,
    bool IsSystemOrBroad,
    bool IsValid,
    string? WarningText,
    bool CanRemove)
{
    public bool HasWarning => !string.IsNullOrEmpty(WarningText);
    public override string ToString() => Path;
}

public sealed record DefenderEventRow(
    long? RecordId,
    int EventId,
    DefenderEventKind Kind,
    string KindLabel,
    Tone KindTone,
    string TimeText,
    string Level,
    string Message,
    string ProcessName,
    string Path,
    string RuleId)
{
    public bool HasDetails => ProcessName.Length > 0 || Path.Length > 0 || RuleId.Length > 0;
    public string DetailsText => string.Join("  ·  ", new[] { ProcessName, Path, RuleId }.Where(s => s.Length > 0));
    public override string ToString() => $"{EventId} {KindLabel} {TimeText}";
}

public sealed record PersistenceIfeoRow(
    string ExecutableName,
    string DebuggerValue,
    string ScopeLabel,
    string RegistryPath)
{
    public override string ToString() => $"{ExecutableName} -> {DebuggerValue}";
}

public sealed record PersistenceCertRow(
    string StoreLocation,
    string Subject,
    string Issuer,
    string Thumbprint,
    string ExpiryText,
    bool IsSelfSigned,
    bool IsExpired,
    string StatusLabel,
    Tone Tone)
{
    public override string ToString() => $"{StoreLocation}: {Subject}";
}

public sealed record PersistenceExtensionRow(
    string Browser,
    string ProfileName,
    string Name,
    string Version,
    string ExtensionId,
    string PermissionsSummary,
    bool IsManifestV2,
    string ManifestLabel,
    Tone Tone)
{
    public override string ToString() => $"{Browser} {Name} {Version}";
}

/// <summary>
/// Closed-loop ViewModel for Microsoft Defender advanced posture (Exclusions, ASR Rules,
/// Controlled Folder Access, Operational Event Log, and Persistence Audit).
/// Portable builds remain strictly read-only; all mutations dispatch a
/// <see cref="DefenderUiPolicyCommand"/> through the injected callback.
/// </summary>
public sealed partial class DefenderAdvancedViewModel : ObservableObject
{
    private readonly IDefenderAdvancedReader? _reader;
    private readonly IDefenderEventLogReader? _eventLogReader;
    private readonly IPersistenceAuditor? _persistenceAuditor;
    private readonly Action<DefenderUiPolicyCommand, Action>? _dispatchPolicyAction;
    private readonly bool _isInstalledBuild;
    private readonly Func<string?>? _pickFolder;
    private readonly Func<string, string?>? _pickFile;
    private readonly Func<string, string?>? _getBackupId;
    private readonly Dictionary<string, string> _backupIdsByTarget = new(StringComparer.OrdinalIgnoreCase);

    private List<DefenderExclusionRow> _allExclusions = [];
    private List<DefenderEventRow> _allEvents = [];
    private int _refreshSeq;

    public DefenderAdvancedViewModel(
        IDefenderAdvancedReader? reader = null,
        IDefenderEventLogReader? eventLogReader = null,
        IPersistenceAuditor? persistenceAuditor = null,
        Action<DefenderUiPolicyCommand, Action>? dispatchPolicyAction = null,
        bool isInstalledBuild = false,
        Func<string?>? pickFolder = null,
        Func<string, string?>? pickFile = null,
        Func<string, string?>? getBackupId = null)
    {
        _reader = reader;
        _eventLogReader = eventLogReader;
        _persistenceAuditor = persistenceAuditor;
        _dispatchPolicyAction = dispatchPolicyAction;
        _isInstalledBuild = isInstalledBuild;
        _pickFolder = pickFolder;
        _pickFile = pickFile;
        _getBackupId = getBackupId;

        AsrModeOptions =
        [
            new(AsrRuleMode.Disabled, Loc.Get("DefAdv_ModeOff")),
            new(AsrRuleMode.Audit, Loc.Get("DefAdv_ModeAudit")),
            new(AsrRuleMode.Block, Loc.Get("DefAdv_ModeBlock")),
            new(AsrRuleMode.Warn, Loc.Get("DefAdv_ModeWarn")),
        ];

        CfaModeOptions =
        [
            new(CfaMode.Disabled, Loc.Get("DefAdv_ModeOff")),
            new(CfaMode.AuditMode, Loc.Get("DefAdv_ModeAudit")),
            new(CfaMode.Enabled, Loc.Get("DefAdv_ModeBlock")),
        ];

        EventFilterOptions =
        [
            new(null, Loc.Get("DefAdv_FilterAll")),
            new(DefenderEventKind.AsrBlock, Loc.Get("DefAdv_EventAsrBlock")),
            new(DefenderEventKind.AsrAudit, Loc.Get("DefAdv_EventAsrAudit")),
            new(DefenderEventKind.CfaBlock, Loc.Get("DefAdv_EventCfaBlock")),
            new(DefenderEventKind.CfaAudit, Loc.Get("DefAdv_EventCfaAudit")),
            new(DefenderEventKind.ConfigChange, Loc.Get("DefAdv_EventConfigChange")),
        ];

        PopulateDefaultAsrRules();
        PortableBannerText = IsReadOnlyPortable ? Loc.Get("DefAdv_PortableReadOnlyBanner") : string.Empty;
    }

    public bool CanMutate => _isInstalledBuild && _dispatchPolicyAction is not null;
    public bool IsReadOnlyPortable => !CanMutate;
    public bool CanPickFolder => _pickFolder is not null;
    public bool CanPickFile => _pickFile is not null;
    public string PortableBannerText { get; }

    public IReadOnlyList<AsrModeOption> AsrModeOptions { get; }
    public IReadOnlyList<CfaModeOption> CfaModeOptions { get; }
    public IReadOnlyList<DefenderEventFilterOption> EventFilterOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExclusionsTab))]
    [NotifyPropertyChangedFor(nameof(IsAsrTab))]
    [NotifyPropertyChangedFor(nameof(IsCfaTab))]
    [NotifyPropertyChangedFor(nameof(IsEventsTab))]
    public partial DefenderAdvancedTab SelectedTab { get; set; } = DefenderAdvancedTab.Exclusions;

    public bool IsExclusionsTab => SelectedTab == DefenderAdvancedTab.Exclusions;
    public bool IsAsrTab => SelectedTab == DefenderAdvancedTab.AsrRules;
    public bool IsCfaTab => SelectedTab == DefenderAdvancedTab.Cfa;
    public bool IsEventsTab => SelectedTab == DefenderAdvancedTab.EventsAndPersistence;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public bool HasStatus => StatusText.Length > 0;

    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRollbackLast))]
    [NotifyCanExecuteChangedFor(nameof(RollbackCommand))]
    public partial string? LastBackupId { get; private set; }

    public bool CanRollbackLast => CanMutate && !string.IsNullOrWhiteSpace(LastBackupId);

    // --- Exclusions ---
    [ObservableProperty]
    public partial string ExclusionSearchText { get; set; } = string.Empty;

    partial void OnExclusionSearchTextChanged(string value) => ApplyExclusionFilter();

    [ObservableProperty]
    public partial bool ExclusionsAvailable { get; private set; }

    [ObservableProperty]
    public partial string ExclusionsCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial string ExclusionsUnavailableText { get; private set; } = string.Empty;

    public bool HasExclusionsUnavailable => ExclusionsUnavailableText.Length > 0;

    partial void OnExclusionsUnavailableTextChanged(string value) => OnPropertyChanged(nameof(HasExclusionsUnavailable));

    public ObservableCollection<DefenderExclusionRow> Exclusions { get; } = [];
    public bool HasExclusions => Exclusions.Count > 0;

    // --- ASR ---
    [ObservableProperty]
    public partial bool AsrAvailable { get; private set; }

    [ObservableProperty]
    public partial string AsrEnabledCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial string AsrUnavailableText { get; private set; } = string.Empty;

    public bool HasAsrUnavailable => AsrUnavailableText.Length > 0;

    partial void OnAsrUnavailableTextChanged(string value) => OnPropertyChanged(nameof(HasAsrUnavailable));

    public ObservableCollection<AsrRuleRow> AsrRules { get; } = [];

    // --- CFA ---
    [ObservableProperty]
    public partial bool CfaAvailable { get; private set; }

    [ObservableProperty]
    public partial CfaMode CurrentCfaMode { get; private set; } = CfaMode.Unknown;

    [ObservableProperty]
    public partial string CurrentCfaModeText { get; private set; } = "?";

    [ObservableProperty]
    public partial Tone CurrentCfaModeTone { get; private set; } = Tone.Neutral;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCfaModeCommand))]
    public partial CfaMode SelectedCfaMode { get; set; } = CfaMode.AuditMode;

    [ObservableProperty]
    public partial string CfaFoldersCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial string CfaAppsCountText { get; private set; } = "?";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRollbackCfa))]
    [NotifyCanExecuteChangedFor(nameof(RollbackCfaCommand))]
    public partial string? CfaBackupId { get; private set; }

    public bool CanRollbackCfa => CanMutate && !string.IsNullOrWhiteSpace(CfaBackupId);

    [ObservableProperty]
    public partial string NewCfaFolderPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewCfaAppPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CfaValidationMessage { get; private set; } = string.Empty;

    public bool HasCfaValidationMessage => CfaValidationMessage.Length > 0;

    partial void OnCfaValidationMessageChanged(string value) => OnPropertyChanged(nameof(HasCfaValidationMessage));

    [ObservableProperty]
    public partial string CfaUnavailableText { get; private set; } = string.Empty;

    public bool HasCfaUnavailable => CfaUnavailableText.Length > 0;

    partial void OnCfaUnavailableTextChanged(string value) => OnPropertyChanged(nameof(HasCfaUnavailable));

    public ObservableCollection<CfaFolderRow> CfaProtectedFolders { get; } = [];
    public ObservableCollection<CfaAppRow> CfaAllowedApps { get; } = [];

    // --- Events ---
    [ObservableProperty]
    public partial DefenderEventKind? SelectedEventFilter { get; set; }

    partial void OnSelectedEventFilterChanged(DefenderEventKind? value) => ApplyEventFilter();

    [ObservableProperty]
    public partial string EventSearchText { get; set; } = string.Empty;

    partial void OnEventSearchTextChanged(string value) => ApplyEventFilter();

    [ObservableProperty]
    public partial bool EventsAvailable { get; private set; }

    [ObservableProperty]
    public partial string EventsCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial string EventsUnavailableText { get; private set; } = string.Empty;

    public bool HasEventsUnavailable => EventsUnavailableText.Length > 0;

    partial void OnEventsUnavailableTextChanged(string value) => OnPropertyChanged(nameof(HasEventsUnavailable));

    public ObservableCollection<DefenderEventRow> Events { get; } = [];
    public bool HasEvents => Events.Count > 0;

    // --- Persistence ---
    [ObservableProperty]
    public partial bool IfeoReadable { get; private set; }

    [ObservableProperty]
    public partial string IfeoCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial bool RootCertificatesReadable { get; private set; }

    [ObservableProperty]
    public partial string RootCertsCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial bool BrowserExtensionsReadable { get; private set; }

    [ObservableProperty]
    public partial string BrowserExtensionsCountText { get; private set; } = "?";

    [ObservableProperty]
    public partial string PersistenceNoteText { get; private set; } = string.Empty;

    public ObservableCollection<PersistenceIfeoRow> IfeoEntries { get; } = [];
    public ObservableCollection<PersistenceCertRow> RootCertificates { get; } = [];
    public ObservableCollection<PersistenceExtensionRow> BrowserExtensions { get; } = [];

    public void SetBackupId(string targetId, string? backupId)
    {
        if (string.IsNullOrWhiteSpace(targetId))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(backupId))
        {
            _backupIdsByTarget.Remove(targetId);
        }
        else
        {
            _backupIdsByTarget[targetId] = backupId;
            LastBackupId = backupId;
        }

        if (string.Equals(targetId, "defender.cfa", StringComparison.OrdinalIgnoreCase))
        {
            CfaBackupId = backupId;
        }
    }

    public void SetLastBackupId(string? backupId) => LastBackupId = backupId;

    public void SetStatus(string? message) => StatusText = message ?? string.Empty;

    [RelayCommand]
    private void SelectTab(DefenderAdvancedTab tab) => SelectedTab = tab;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken cancel = default)
    {
        var seq = Interlocked.Increment(ref _refreshSeq);
        IsBusy = true;
        try
        {
            if (_reader is not null)
            {
                var snapshot = await _reader.ReadAllAsync(cancel).ConfigureAwait(true);
                if (seq != Volatile.Read(ref _refreshSeq))
                {
                    return;
                }

                ApplyAdvancedSnapshot(snapshot);
            }

            if (_eventLogReader is not null)
            {
                var events = await _eventLogReader.ReadRecentAsync(DefenderEventClassifier.DefaultMaxEvents, cancel).ConfigureAwait(true);
                if (seq != Volatile.Read(ref _refreshSeq))
                {
                    return;
                }

                ApplyEventsSnapshot(events);
            }

            if (_persistenceAuditor is not null)
            {
                var audit = await _persistenceAuditor.AuditAsync(cancel: cancel).ConfigureAwait(true);
                if (seq != Volatile.Read(ref _refreshSeq))
                {
                    return;
                }

                ApplyPersistenceSnapshot(audit);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = ex.Message;
        }
        finally
        {
            if (seq == Volatile.Read(ref _refreshSeq))
            {
                IsBusy = false;
            }
        }
    }

    public void ApplyAdvancedSnapshot(DefenderAdvancedSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Exclusions
        ExclusionsAvailable = snapshot.Exclusions.IsAvailable;
        if (!snapshot.Exclusions.IsAvailable)
        {
            _allExclusions = [];
            ExclusionsCountText = "?";
            ExclusionsUnavailableText = snapshot.Exclusions.AccessDenied
                ? Loc.Get("DefAdv_AccessDenied")
                : (snapshot.Exclusions.UnavailableReason ?? Loc.Get("DefAdv_Unavailable"));
        }
        else
        {
            _allExclusions = snapshot.Exclusions.Entries
                .Select(e => new DefenderExclusionRow(
                    e,
                    FormatExclusionKind(e.Kind),
                    FormatExclusionRisk(e.Risk),
                    RiskToTone(e.Risk),
                    string.Join(" · ", e.ReasonKeys.Select(Loc.Get)),
                    CanMutate))
                .ToList();
            ExclusionsCountText = snapshot.Exclusions.TotalCount.ToString(CultureInfo.InvariantCulture);
            ExclusionsUnavailableText = string.Empty;
        }

        ApplyExclusionFilter();

        // ASR
        AsrAvailable = snapshot.AsrAvailable;
        AsrUnavailableText = snapshot.AsrAvailable
            ? string.Empty
            : (snapshot.AsrAccessDenied
                ? Loc.Get("DefAdv_AccessDenied")
                : (snapshot.AsrUnavailableReason ?? Loc.Get("DefAdv_Unavailable")));

        AsrRules.Clear();
        var activeCount = 0;
        var statusMap = snapshot.AsrRules
            .Where(s => s?.Rule is not null)
            .GroupBy(s => s.Rule.Guid, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var def in AsrCatalog.All)
        {
            var observed = statusMap.GetValueOrDefault(def.Guid);
            var mode = snapshot.AsrAvailable ? (observed?.Mode ?? AsrRuleMode.Disabled) : AsrRuleMode.Unknown;
            var configured = snapshot.AsrAvailable && (observed?.IsConfigured ?? false);
            if (mode is AsrRuleMode.Block or AsrRuleMode.Audit or AsrRuleMode.Warn)
            {
                activeCount++;
            }

            AsrRules.Add(new AsrRuleRow(
                def,
                mode,
                configured,
                Loc.Get(def.NameKey),
                Loc.Get(def.DescriptionKey),
                FormatAsrMode(mode),
                AsrModeToTone(mode),
                ResolveBackupId(def.Guid),
                CanMutate));
        }

        AsrEnabledCountText = snapshot.AsrAvailable
            ? activeCount.ToString(CultureInfo.InvariantCulture)
            : "?";

        // CFA
        var cfa = snapshot.Cfa;
        CfaAvailable = cfa.IsAvailable;
        CurrentCfaMode = cfa.IsAvailable ? cfa.Mode : CfaMode.Unknown;
        CurrentCfaModeText = FormatCfaMode(CurrentCfaMode);
        CurrentCfaModeTone = CfaModeToTone(CurrentCfaMode);
        CfaBackupId = ResolveBackupId("defender.cfa");
        if (CfaPolicy.IsValidMode(CurrentCfaMode))
        {
            SelectedCfaMode = CurrentCfaMode;
        }

        CfaUnavailableText = cfa.IsAvailable
            ? string.Empty
            : (cfa.AccessDenied
                ? Loc.Get("DefAdv_AccessDenied")
                : (cfa.UnavailableReason ?? Loc.Get("DefAdv_Unavailable")));

        CfaProtectedFolders.Clear();
        CfaAllowedApps.Clear();
        if (!cfa.IsAvailable)
        {
            CfaFoldersCountText = "?";
            CfaAppsCountText = "?";
        }
        else
        {
            foreach (var f in cfa.ProtectedFolders)
            {
                CfaProtectedFolders.Add(new CfaFolderRow(
                    f.Path,
                    f.IsDefaultFolder,
                    f.IsValid,
                    f.ErrorKey,
                    CanMutate));
            }

            foreach (var a in cfa.AllowedApplications)
            {
                CfaAllowedApps.Add(new CfaAppRow(
                    a.Path,
                    a.IsSystemOrBroad,
                    a.IsValid,
                    a.WarningKey,
                    CanMutate));
            }

            CfaFoldersCountText = cfa.ProtectedFolders.Count.ToString(CultureInfo.InvariantCulture);
            CfaAppsCountText = cfa.AllowedApplications.Count.ToString(CultureInfo.InvariantCulture);
        }
    }

    public void ApplyEventsSnapshot(DefenderEventLogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EventsAvailable = snapshot.IsAvailable;
        if (!snapshot.IsAvailable)
        {
            _allEvents = [];
            EventsCountText = "?";
            EventsUnavailableText = snapshot.AccessDenied
                ? Loc.Get("DefAdv_AccessDenied")
                : (snapshot.UnavailableReason ?? Loc.Get("DefAdv_Unavailable"));
        }
        else
        {
            _allEvents = snapshot.Events
                .Select(e => new DefenderEventRow(
                    e.RecordId,
                    e.EventId,
                    e.Kind,
                    FormatEventKind(e.Kind, e.EventId),
                    EventKindToTone(e.Kind),
                    e.TimeCreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    e.Level,
                    e.Message,
                    e.ProcessName ?? string.Empty,
                    e.Path ?? string.Empty,
                    e.RuleId ?? string.Empty))
                .ToList();
            EventsCountText = snapshot.Truncated
                ? $"{snapshot.TotalCount}+"
                : snapshot.TotalCount.ToString(CultureInfo.InvariantCulture);
            EventsUnavailableText = string.Empty;
        }

        ApplyEventFilter();
    }

    public void ApplyPersistenceSnapshot(PersistenceAuditSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        IfeoReadable = snapshot.IfeoReadable;
        RootCertificatesReadable = snapshot.RootCertificatesReadable;
        BrowserExtensionsReadable = snapshot.BrowserExtensionsReadable;

        IfeoEntries.Clear();
        if (snapshot.IfeoReadable)
        {
            foreach (var e in snapshot.IfeoEntries)
            {
                IfeoEntries.Add(new PersistenceIfeoRow(
                    e.ExecutableName,
                    e.DebuggerValue,
                    e.IsWow6432 ? "WOW6432" : Loc.Get("DefAdv_Arch64Bit"),
                    e.RegistryPath));
            }

            IfeoCountText = snapshot.IfeoEntries.Count.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            IfeoCountText = "?";
        }

        RootCertificates.Clear();
        if (snapshot.RootCertificatesReadable)
        {
            foreach (var c in snapshot.RootCertificates)
            {
                var tone = c.IsExpired ? Tone.Danger : (c.IsSelfSigned ? Tone.Warn : Tone.Neutral);
                var status = c.IsExpired
                    ? Loc.Get("DefAdv_CertExpired")
                    : (c.IsSelfSigned ? Loc.Get("DefAdv_CertSelfSigned") : Loc.Get("DefAdv_CertThirdParty"));
                RootCertificates.Add(new PersistenceCertRow(
                    c.StoreLocation,
                    c.Subject,
                    c.Issuer,
                    c.Thumbprint,
                    c.NotAfterUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    c.IsSelfSigned,
                    c.IsExpired,
                    status,
                    tone));
            }

            RootCertsCountText = snapshot.RootCertificates.Count.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            RootCertsCountText = "?";
        }

        BrowserExtensions.Clear();
        if (snapshot.BrowserExtensionsReadable)
        {
            foreach (var ext in snapshot.BrowserExtensions)
            {
                BrowserExtensions.Add(new PersistenceExtensionRow(
                    ext.Browser,
                    ext.ProfileName,
                    ext.Name,
                    ext.Version,
                    ext.ExtensionId,
                    string.Join(", ", ext.Permissions),
                    ext.IsManifestV2,
                    ext.IsManifestV2 ? "MV2" : "MV3",
                    ext.IsManifestV2 ? Tone.Warn : Tone.Neutral));
            }

            BrowserExtensionsCountText = snapshot.ExtensionsTruncated
                ? $"{snapshot.BrowserExtensions.Count}+"
                : snapshot.BrowserExtensions.Count.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            BrowserExtensionsCountText = "?";
        }

        PersistenceNoteText = snapshot.Note ?? string.Empty;
    }

    // --- Mutation Commands (strictly guarded by CanMutate & delegated callback) ---

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void RemoveExclusion(DefenderExclusionRow? row)
    {
        if (!CanMutate || row is null || string.IsNullOrWhiteSpace(row.Value))
        {
            return;
        }

        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRemoveExclusion,
            row.Value,
            ModeValue: null,
            ExclusionKind: row.Kind,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmRemoveExclusion", row.Value),
            Detail: $"{row.KindLabel} · {row.RiskLabel}");

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void ApplyAsrRule(AsrRuleRow? row)
    {
        if (!CanMutate || row is null || !AsrCatalog.IsKnownGuid(row.Guid) || !AsrCatalog.IsValidActionMode(row.SelectedMode))
        {
            return;
        }

        var rawMode = AsrCatalog.ToRawAction(row.SelectedMode);
        var modeLabel = FormatAsrMode(row.SelectedMode);
        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindSetAsrRuleMode,
            row.Guid,
            rawMode,
            ExclusionKind: null,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmSetAsr", row.Name, modeLabel),
            Detail: $"{row.Guid} ({row.CurrentModeLabel} -> {modeLabel})");

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void RollbackAsrRule(AsrRuleRow? row)
    {
        if (!CanMutate || row is null)
        {
            return;
        }

        var backupId = !string.IsNullOrWhiteSpace(row.BackupId) ? row.BackupId : ResolveBackupId(row.Guid);
        if (string.IsNullOrWhiteSpace(backupId))
        {
            return;
        }

        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRollback,
            row.Guid,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: backupId,
            Summary: Loc.Format("DefAdv_ConfirmRollback", row.Name),
            Detail: backupId);

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void ApplyCfaMode()
    {
        if (!CanMutate || !CfaPolicy.IsValidMode(SelectedCfaMode))
        {
            return;
        }

        var rawMode = CfaPolicy.ToRawMode(SelectedCfaMode);
        var modeLabel = FormatCfaMode(SelectedCfaMode);
        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindSetCfaMode,
            "defender.cfa",
            rawMode,
            ExclusionKind: null,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmSetCfa", modeLabel),
            Detail: $"{CurrentCfaModeText} -> {modeLabel}");

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanRollbackCfa))]
    private void RollbackCfa()
    {
        if (!CanMutate || string.IsNullOrWhiteSpace(CfaBackupId))
        {
            return;
        }

        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRollback,
            "defender.cfa",
            ModeValue: null,
            ExclusionKind: null,
            BackupId: CfaBackupId,
            Summary: Loc.Format("DefAdv_ConfirmRollback", "CFA"),
            Detail: CfaBackupId);

        Dispatch(cmd);
    }

    [RelayCommand]
    private void PickCfaFolder()
    {
        var picked = _pickFolder?.Invoke();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            NewCfaFolderPath = picked;
            CfaValidationMessage = string.Empty;
        }
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void AddCfaFolder()
    {
        if (!CanMutate)
        {
            return;
        }

        var (isValid, normalized, errorKey) = CfaPolicy.ValidateProtectedFolder(NewCfaFolderPath);
        if (!isValid)
        {
            CfaValidationMessage = errorKey is not null ? Loc.Get(errorKey) : Loc.Get(CfaPolicy.ErrorInvalidPath);
            return;
        }

        CfaValidationMessage = string.Empty;
        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindAddCfaProtectedFolder,
            normalized,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmAddCfaFolder", normalized),
            Detail: normalized);

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void RemoveCfaFolder(CfaFolderRow? row)
    {
        if (!CanMutate || row is null || string.IsNullOrWhiteSpace(row.Path))
        {
            return;
        }

        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRemoveCfaProtectedFolder,
            row.Path,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmRemoveCfaFolder", row.Path),
            Detail: row.Path);

        Dispatch(cmd);
    }

    [RelayCommand]
    private void PickCfaApp()
    {
        var picked = _pickFile?.Invoke("Executable|*.exe");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            NewCfaAppPath = picked;
            CfaValidationMessage = string.Empty;
        }
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void AddCfaApp()
    {
        if (!CanMutate)
        {
            return;
        }

        var (isValid, normalized, isBroad, warningKey) = CfaPolicy.ValidateAllowedApp(NewCfaAppPath);
        if (!isValid)
        {
            CfaValidationMessage = warningKey is not null ? Loc.Get(warningKey) : Loc.Get(CfaPolicy.ErrorInvalidPath);
            return;
        }

        CfaValidationMessage = isBroad && warningKey is not null ? Loc.Get(warningKey) : string.Empty;
        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindAddCfaAllowedApp,
            normalized,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmAddCfaApp", normalized),
            Detail: isBroad && warningKey is not null ? $"{normalized} ({warningKey})" : normalized);

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void RemoveCfaApp(CfaAppRow? row)
    {
        if (!CanMutate || row is null || string.IsNullOrWhiteSpace(row.Path))
        {
            return;
        }

        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRemoveCfaAllowedApp,
            row.Path,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: null,
            Summary: Loc.Format("DefAdv_ConfirmRemoveCfaApp", row.Path),
            Detail: row.Path);

        Dispatch(cmd);
    }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private void Rollback(string? backupId)
    {
        if (!CanMutate)
        {
            return;
        }

        var effectiveId = !string.IsNullOrWhiteSpace(backupId) ? backupId : LastBackupId;
        if (string.IsNullOrWhiteSpace(effectiveId))
        {
            return;
        }

        var cmd = new DefenderUiPolicyCommand(
            DefenderUiPolicyCommand.KindRollback,
            Target: null,
            ModeValue: null,
            ExclusionKind: null,
            BackupId: effectiveId,
            Summary: Loc.Format("DefAdv_ConfirmRollback", effectiveId),
            Detail: effectiveId);

        Dispatch(cmd);
    }

    private void Dispatch(DefenderUiPolicyCommand command)
    {
        if (!CanMutate)
        {
            return;
        }

        _dispatchPolicyAction!(command, () => _ = RefreshAsync());
    }

    private void PopulateDefaultAsrRules()
    {
        AsrRules.Clear();
        foreach (var def in AsrCatalog.All)
        {
            AsrRules.Add(new AsrRuleRow(
                def,
                AsrRuleMode.Unknown,
                isConfigured: false,
                Loc.Get(def.NameKey),
                Loc.Get(def.DescriptionKey),
                FormatAsrMode(AsrRuleMode.Unknown),
                Tone.Neutral,
                ResolveBackupId(def.Guid),
                CanMutate));
        }
    }

    private void ApplyExclusionFilter()
    {
        var query = (ExclusionSearchText ?? string.Empty).Trim();
        Exclusions.Clear();
        foreach (var row in _allExclusions)
        {
            if (query.Length == 0
                || row.Value.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.KindLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.RiskLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.ReasonsText.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                Exclusions.Add(row with { });
            }
        }

        OnPropertyChanged(nameof(HasExclusions));
    }

    private void ApplyEventFilter()
    {
        var query = (EventSearchText ?? string.Empty).Trim();
        var kindFilter = SelectedEventFilter;
        Events.Clear();
        foreach (var row in _allEvents)
        {
            if (kindFilter is not null && row.Kind != kindFilter.Value)
            {
                continue;
            }

            if (query.Length > 0
                && !row.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.RuleId.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.EventId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))
            {
                continue;
            }

            Events.Add(row with { });
        }

        OnPropertyChanged(nameof(HasEvents));
    }

    private string? ResolveBackupId(string targetId)
    {
        if (_backupIdsByTarget.TryGetValue(targetId, out var id) && !string.IsNullOrWhiteSpace(id))
        {
            return id;
        }

        return _getBackupId?.Invoke(targetId);
    }

    private static string FormatExclusionKind(DefenderExclusionKind kind) => kind switch
    {
        DefenderExclusionKind.Path => Loc.Get("DefAdv_KindPath"),
        DefenderExclusionKind.Extension => Loc.Get("DefAdv_KindExtension"),
        DefenderExclusionKind.Process => Loc.Get("DefAdv_KindProcess"),
        DefenderExclusionKind.IpAddress => Loc.Get("DefAdv_KindIp"),
        _ => kind.ToString(),
    };

    private static string FormatExclusionRisk(DefenderExclusionRisk risk) => risk switch
    {
        DefenderExclusionRisk.Critical => Loc.Get("DefAdv_RiskCritical"),
        DefenderExclusionRisk.High => Loc.Get("DefAdv_RiskHigh"),
        DefenderExclusionRisk.Medium => Loc.Get("DefAdv_RiskMedium"),
        DefenderExclusionRisk.Low => Loc.Get("DefAdv_RiskLow"),
        _ => risk.ToString(),
    };

    private static Tone RiskToTone(DefenderExclusionRisk risk) => risk switch
    {
        DefenderExclusionRisk.Critical => Tone.Danger,
        DefenderExclusionRisk.High => Tone.Warn,
        DefenderExclusionRisk.Medium => Tone.Brand,
        DefenderExclusionRisk.Low => Tone.Good,
        _ => Tone.Neutral,
    };

    private static string FormatAsrMode(AsrRuleMode mode) => mode switch
    {
        AsrRuleMode.Disabled => Loc.Get("DefAdv_ModeOff"),
        AsrRuleMode.Audit => Loc.Get("DefAdv_ModeAudit"),
        AsrRuleMode.Block => Loc.Get("DefAdv_ModeBlock"),
        AsrRuleMode.Warn => Loc.Get("DefAdv_ModeWarn"),
        _ => "?",
    };

    private static Tone AsrModeToTone(AsrRuleMode mode) => mode switch
    {
        AsrRuleMode.Block => Tone.Good,
        AsrRuleMode.Audit => Tone.Brand,
        AsrRuleMode.Warn => Tone.Warn,
        AsrRuleMode.Disabled => Tone.Neutral,
        _ => Tone.Neutral,
    };

    private static string FormatCfaMode(CfaMode mode) => mode switch
    {
        CfaMode.Disabled => Loc.Get("DefAdv_ModeOff"),
        CfaMode.AuditMode => Loc.Get("DefAdv_ModeAudit"),
        CfaMode.Enabled => Loc.Get("DefAdv_ModeBlock"),
        _ => "?",
    };

    private static Tone CfaModeToTone(CfaMode mode) => mode switch
    {
        CfaMode.Enabled => Tone.Good,
        CfaMode.AuditMode => Tone.Brand,
        CfaMode.Disabled => Tone.Neutral,
        _ => Tone.Neutral,
    };

    private static string FormatEventKind(DefenderEventKind kind, int eventId) => kind switch
    {
        DefenderEventKind.AsrBlock => Loc.Get("DefAdv_EventAsrBlock"),
        DefenderEventKind.AsrAudit => Loc.Get("DefAdv_EventAsrAudit"),
        DefenderEventKind.CfaBlock => Loc.Get("DefAdv_EventCfaBlock"),
        DefenderEventKind.CfaAudit => Loc.Get("DefAdv_EventCfaAudit"),
        DefenderEventKind.ConfigChange => Loc.Get("DefAdv_EventConfigChange"),
        _ => $"#{eventId}",
    };

    private static Tone EventKindToTone(DefenderEventKind kind) => kind switch
    {
        DefenderEventKind.AsrBlock or DefenderEventKind.CfaBlock => Tone.Danger,
        DefenderEventKind.AsrAudit or DefenderEventKind.CfaAudit => Tone.Warn,
        DefenderEventKind.ConfigChange => Tone.Brand,
        _ => Tone.Neutral,
    };
}
