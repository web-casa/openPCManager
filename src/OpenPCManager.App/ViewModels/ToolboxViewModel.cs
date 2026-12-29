using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Diagnostics;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Repair;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Tools;
using OpenPCManager.Windows;

namespace OpenPCManager.App.ViewModels;

public enum ToolboxTab
{
    DllPe,
    RepairBox,
    FileLock,
    RegPreview,
    FileHash,
    EnvPath,
    Hosts,
}

public sealed record PeDependencyRow(
    string Name,
    string KindLabel,
    string StatusLabel,
    Tone StatusTone,
    string DetailText,
    string RecommendationText,
    string? WingetPackageId,
    bool HasWingetId,
    string? RuntimeHintId = null)
{
    public string? WingetInstallCommand => HasWingetId ? $"winget install --id {WingetPackageId} -e" : null;
}

public sealed record RepairActionRow(
    RepairActionId Id,
    string Title,
    string Description,
    string Impact,
    bool RequiresElevation,
    bool RebootAdvised,
    string ElevationLabel,
    Tone ElevationTone);

public sealed record RegPreviewRow(
    string KeyPath,
    string ValueSummary,
    string RiskLabel,
    Tone RiskTone,
    string ReasonText);

public sealed record EnvPathRow(
    int Index,
    string RawValue,
    string ExpandedValue,
    string IssueLabel,
    Tone IssueTone);

public sealed record EnvPathBackupRow(
    string BackupId,
    string Label,
    bool IsMachine);

public sealed record HostsEntryViewRow(
    int LineNumber,
    bool Enabled,
    string IpAddress,
    string HostnamesText,
    string InlineComment,
    bool HasCriticalWarning,
    string WarningsText,
    Tone StatusTone,
    string StatusLabel);

/// <summary>
/// Wave 3 diagnostic &amp; repair toolbox:
/// 1. Read-only DLL &amp; PE dependency + signature + heuristic inspector (no loose DLL downloads).
/// 2. Allow-listed Windows Repair Box (all actions routed strictly through ApprovalGate + Helper op 17).
/// 3. Read-only File Lock Finder (Restart Manager, zero termination).
/// 4. Pure read-only .reg safe preview (zero execution).
/// 5. Streaming File Hash &amp; Signature verifier (+ opt-in DPAPI BYOK SHA-256 hash-only lookup).
/// 6. Environment PATH diagnostics, clean/edit, and backup restore (User via UserEnvPathEngine; Machine via Helper ops 18/19).
/// 7. Structured Hosts Editor with critical-domain warnings &amp; snapshots (Helper ops 20/21).
/// </summary>
public sealed partial class ToolboxViewModel : ObservableObject
{
    private readonly OverlayViewModel? _overlay;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeRepairAction;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeMachineEnvPath;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeHosts;
    private readonly bool _isInstalledBuild;
    private readonly IPeDependencyAnalyzer? _peAnalyzer;
    private readonly IPeSignatureInspector? _peSignatureInspector;
    private readonly IFileLockFinder? _fileLockFinder;
    private readonly IFileHashVerifier? _fileHashVerifier;
    private IHashReputationClient? _hashReputationClient;
    private readonly IHashReputationConfigStore? _hashReputationStore;
    private readonly Func<IHashReputationConfigStore, IHashReputationClient>? _createHashReputationClient;
    private readonly IEnvPathManager? _envPathManager;
    private readonly UserEnvPathEngine? _userEnvPathEngine;
    private readonly Func<IReadOnlyList<EnvPathBackupRecord>>? _loadMachineEnvBackups;
    private readonly IHostsEditorManager? _hostsEditorManager;
    private readonly Action<string?>? _openOfficialRuntimes;
    private readonly Func<string, string?>? _pickFile;
    private readonly Action _backToMore;
    private HostsDocument? _hostsDocument;

    public ToolboxViewModel(
        OverlayViewModel? overlay,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeRepairAction,
        bool isInstalledBuild,
        IPeDependencyAnalyzer? peAnalyzer,
        IPeSignatureInspector? peSignatureInspector,
        IFileLockFinder? fileLockFinder,
        IFileHashVerifier? fileHashVerifier,
        IHashReputationClient? hashReputationClient,
        IEnvPathManager? envPathManager,
        Func<string, string?>? pickFile,
        Action backToMore,
        Action<string?>? openOfficialRuntimes = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeMachineEnvPath = null,
        Func<ApprovedHelperAction, CancellationToken, HelperResponse>? executeHosts = null,
        UserEnvPathEngine? userEnvPathEngine = null,
        IHostsEditorManager? hostsEditorManager = null,
        IHashReputationConfigStore? hashReputationStore = null,
        Func<IHashReputationConfigStore, IHashReputationClient>? createHashReputationClient = null,
        Func<IReadOnlyList<EnvPathBackupRecord>>? loadMachineEnvBackups = null)
    {
        _overlay = overlay;
        _executeRepairAction = executeRepairAction;
        _executeMachineEnvPath = executeMachineEnvPath;
        _executeHosts = executeHosts;
        _isInstalledBuild = isInstalledBuild;
        _peAnalyzer = peAnalyzer;
        _peSignatureInspector = peSignatureInspector;
        _fileLockFinder = fileLockFinder;
        _fileHashVerifier = fileHashVerifier;
        _hashReputationClient = hashReputationClient;
        _hashReputationStore = hashReputationStore;
        _createHashReputationClient = createHashReputationClient;
        _envPathManager = envPathManager;
        _userEnvPathEngine = userEnvPathEngine;
        _loadMachineEnvBackups = loadMachineEnvBackups;
        _hostsEditorManager = hostsEditorManager;
        _openOfficialRuntimes = openOfficialRuntimes;
        _pickFile = pickFile;
        _backToMore = backToMore;

        LoadRepairActions();
        LoadByokConfig();
    }

    private int _envSeq;

    public bool CanExecuteElevated => _isInstalledBuild && _executeRepairAction is not null && _overlay is not null;
    public bool CanExecuteMachineEnvPath => _isInstalledBuild && _executeMachineEnvPath is not null && _overlay is not null;
    public bool CanExecuteUserEnvPath => _userEnvPathEngine is not null && _overlay is not null;
    public bool CanEditActiveEnvScope => IsMachineEnvScope ? CanExecuteMachineEnvPath : CanExecuteUserEnvPath;
    public bool ShowEnvPortableHint => IsMachineEnvScope && !CanExecuteMachineEnvPath;
    public bool CanExecuteHosts => _isInstalledBuild && _executeHosts is not null && _overlay is not null;
    public bool ShowHostsPortableHint => !CanExecuteHosts;
    public bool CanOpenOfficialRuntimes => _openOfficialRuntimes is not null;
    public bool CanConfigureByok => _hashReputationStore is not null;
    public bool ShowPortableHint => !CanExecuteElevated;
    public bool CanPickFile => _pickFile is not null;
    public bool IsHashReputationConfigured => _hashReputationClient?.IsConfigured == true;
    public bool IsHashReputationUnconfigured => !IsHashReputationConfigured;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDllPeTab))]
    [NotifyPropertyChangedFor(nameof(IsRepairBoxTab))]
    [NotifyPropertyChangedFor(nameof(IsFileLockTab))]
    [NotifyPropertyChangedFor(nameof(IsRegPreviewTab))]
    [NotifyPropertyChangedFor(nameof(IsFileHashTab))]
    [NotifyPropertyChangedFor(nameof(IsEnvPathTab))]
    [NotifyPropertyChangedFor(nameof(IsHostsTab))]
    public partial ToolboxTab ActiveTab { get; set; } = ToolboxTab.DllPe;

    public bool IsDllPeTab => ActiveTab == ToolboxTab.DllPe;
    public bool IsRepairBoxTab => ActiveTab == ToolboxTab.RepairBox;
    public bool IsFileLockTab => ActiveTab == ToolboxTab.FileLock;
    public bool IsRegPreviewTab => ActiveTab == ToolboxTab.RegPreview;
    public bool IsFileHashTab => ActiveTab == ToolboxTab.FileHash;
    public bool IsEnvPathTab => ActiveTab == ToolboxTab.EnvPath;
    public bool IsHostsTab => ActiveTab == ToolboxTab.Hosts;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasStatus { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    // --- Tab 1: DLL & PE ---
    [ObservableProperty]
    public partial string PeFilePath { get; set; } = "";

    [ObservableProperty]
    public partial bool HasPeReport { get; set; }

    [ObservableProperty]
    public partial string PeArchText { get; set; } = "—";

    [ObservableProperty]
    public partial string PeSignatureText { get; set; } = "—";

    [ObservableProperty]
    public partial Tone PeSignatureTone { get; set; } = Tone.Neutral;

    [ObservableProperty]
    public partial string PeMissingText { get; set; } = "0";

    [ObservableProperty]
    public partial string PeRiskScoreText { get; set; } = "—";

    [ObservableProperty]
    public partial Tone PeRiskTone { get; set; } = Tone.Neutral;

    public ObservableCollection<PeDependencyRow> PeDependencies { get; } = [];

    // --- Tab 2: Repair Box ---
    public ObservableCollection<RepairActionRow> RepairActions { get; } = [];

    [ObservableProperty]
    public partial string LastRepairOutput { get; set; } = "";

    [ObservableProperty]
    public partial bool HasRepairOutput { get; set; }

    // --- Tab 3: File Lock Finder ---
    [ObservableProperty]
    public partial string LockFilePath { get; set; } = "";

    [ObservableProperty]
    public partial bool HasLockResult { get; set; }

    [ObservableProperty]
    public partial string LockSummaryText { get; set; } = "";

    public ObservableCollection<FileLockProcessInfo> LockProcesses { get; } = [];

    // --- Tab 4: .reg Safe Preview ---
    [ObservableProperty]
    public partial string RegFilePath { get; set; } = "";

    [ObservableProperty]
    public partial bool HasRegReport { get; set; }

    [ObservableProperty]
    public partial string RegSummaryText { get; set; } = "";

    [ObservableProperty]
    public partial string RegRiskText { get; set; } = "—";

    [ObservableProperty]
    public partial Tone RegRiskTone { get; set; } = Tone.Neutral;

    public ObservableCollection<RegPreviewRow> RegRows { get; } = [];

    // --- Tab 5: File Hash & Signature ---
    [ObservableProperty]
    public partial string HashFilePath { get; set; } = "";

    [ObservableProperty]
    public partial string ExpectedHash { get; set; } = "";

    [ObservableProperty]
    public partial bool HasHashResult { get; set; }

    [ObservableProperty]
    public partial string Sha256Text { get; set; } = "";

    [ObservableProperty]
    public partial string Sha512Text { get; set; } = "";

    [ObservableProperty]
    public partial string Md5Text { get; set; } = "";

    [ObservableProperty]
    public partial string HashSignatureText { get; set; } = "—";

    [ObservableProperty]
    public partial string HashVerifyText { get; set; } = "";

    [ObservableProperty]
    public partial Tone HashVerifyTone { get; set; } = Tone.Neutral;

    [ObservableProperty]
    public partial bool HasHashVerify { get; set; }

    [ObservableProperty]
    public partial bool AllowHashLookupOnline { get; set; } = false;

    [ObservableProperty]
    public partial string ReputationText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasReputationText { get; set; }

    // --- Tab 5 BYOK DPAPI config ---
    [ObservableProperty]
    public partial bool ByokEnabled { get; set; }

    [ObservableProperty]
    public partial string ByokEndpointUrl { get; set; } = "";

    [ObservableProperty]
    public partial string ByokProviderName { get; set; } = "";

    [ObservableProperty]
    public partial bool ByokHasSavedKey { get; set; }

    // --- Tab 6: Env & PATH ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditActiveEnvScope))]
    [NotifyPropertyChangedFor(nameof(ShowEnvPortableHint))]
    public partial bool IsMachineEnvScope { get; set; }

    [ObservableProperty]
    public partial int EnvEntryCount { get; set; }

    [ObservableProperty]
    public partial int EnvIssueCount { get; set; }

    [ObservableProperty]
    public partial string EnvPathEditText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasEnvBackups { get; set; }

    public ObservableCollection<EnvPathRow> EnvPathEntries { get; } = [];
    public ObservableCollection<EnvPathBackupRow> EnvBackups { get; } = [];

    // --- Tab 7: Hosts Editor ---
    [ObservableProperty]
    public partial string NewHostsIp { get; set; } = "127.0.0.1";

    [ObservableProperty]
    public partial string NewHostsDomains { get; set; } = "";

    [ObservableProperty]
    public partial string NewHostsComment { get; set; } = "";

    [ObservableProperty]
    public partial bool HostsHasUnsavedChanges { get; set; }

    [ObservableProperty]
    public partial bool HostsHasCriticalWarnings { get; set; }

    [ObservableProperty]
    public partial bool HostsAllowCriticalOverride { get; set; }

    [ObservableProperty]
    public partial bool HasHostsSnapshots { get; set; }

    public ObservableCollection<HostsEntryViewRow> HostsEntries { get; } = [];
    public ObservableCollection<HostsSnapshotInfo> HostsSnapshots { get; } = [];

    [RelayCommand]
    private void BackToMore() => _backToMore();

    [RelayCommand]
    private void SelectTab(ToolboxTab tab)
    {
        ActiveTab = tab;
        if (tab == ToolboxTab.EnvPath && EnvPathEntries.Count == 0 && _envPathManager is not null)
        {
            _ = AnalyzeEnvPathAsync();
        }
        else if (tab == ToolboxTab.Hosts && HostsEntries.Count == 0 && _hostsEditorManager is not null)
        {
            LoadHosts();
        }
    }

    [RelayCommand]
    private void OpenOfficialRuntime(PeDependencyRow? row)
    {
        if (_openOfficialRuntimes is not null)
        {
            _openOfficialRuntimes(row?.RuntimeHintId);
        }
    }

    [RelayCommand]
    private void BrowsePeFile()
    {
        if (_pickFile?.Invoke("Executable / DLL|*.exe;*.dll;*.sys|All files|*.*") is { Length: > 0 } path)
        {
            PeFilePath = path;
            _ = AnalyzePeAsync();
        }
    }

    [RelayCommand]
    public async Task AnalyzePeAsync()
    {
        var path = (PeFilePath ?? "").Trim();
        if (path.Length == 0 || _peAnalyzer is null)
        {
            return;
        }

        IsBusy = true;
        SetStatus("");
        try
        {
            if (!LocalFilePathGuard.TryValidateLocalRegularFile(path, out var validatedPePath, out var pePathError))
            {
                PeDependencies.Clear();
                HasPeReport = false;
                SetStatus(Loc.Get("Toolbox_PeInvalid") + " " + pePathError);
                return;
            }

            path = validatedPePath;

            var (report, sig, score) = await Task.Run(() =>
            {
                var rep = _peAnalyzer.Analyze(path);
                var s = _peSignatureInspector?.Inspect(path);
                var importedNames = rep.Dependencies
                    .SelectMany(d => d.ImportedFunctions)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                bool? isSigned = s is null ? null
                    : s.AuthenticodeStatus == Core.Uninstall.AuthenticodeStatus.Unsigned ? false
                    : s.AuthenticodeStatus is Core.Uninstall.AuthenticodeStatus.Valid or Core.Uninstall.AuthenticodeStatus.ValidMicrosoft or Core.Uninstall.AuthenticodeStatus.Untrusted ? true
                    : null;
                var trusted = s?.AuthenticodeStatus is Core.Uninstall.AuthenticodeStatus.Valid or Core.Uninstall.AuthenticodeStatus.ValidMicrosoft;
                double entropy = 0;
                const int MaxEntropySampleBytes = 4 * 1024 * 1024;
                try
                {
                    if (LocalFilePathGuard.TryValidateLocalRegularFile(path, out var samplePath, out _))
                    {
                        using var fs = new FileStream(samplePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            var toRead = (int)Math.Min(fs.Length, MaxEntropySampleBytes);
                            if (toRead > 0)
                            {
                                var buf = new byte[toRead];
                                var readTotal = 0;
                                while (readTotal < toRead)
                                {
                                    var n = fs.Read(buf, readTotal, toRead - readTotal);
                                    if (n <= 0) break;
                                    readTotal += n;
                                }

                                if (readTotal > 0)
                                {
                                    entropy = PeHeuristicScorer.CalculateShannonEntropy(buf.AsSpan(0, readTotal));
                                }
                            }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                var scorer = new PeHeuristicScorer();
                var risk = scorer.Score(new PeFeatureInput(
                    MaxSectionEntropy: entropy,
                    OverallEntropy: entropy,
                    SectionNames: [],
                    ImportedApis: importedNames,
                    IsSigned: isSigned,
                    IsSignatureTrusted: trusted,
                    Is64Bit: rep.IsPe64));
                return (rep, s, risk);
            });

            PeDependencies.Clear();
            HasPeReport = true;
            if (!report.IsValidPe)
            {
                PeArchText = Loc.Get("Toolbox_PeArchInvalid");
                PeSignatureText = "—";
                PeSignatureTone = Tone.Neutral;
                PeMissingText = "—";
                PeRiskScoreText = "—";
                PeRiskTone = Tone.Neutral;
                SetStatus(report.Error ?? Loc.Get("Toolbox_PeInvalid"));
                return;
            }

            PeArchText = report.Architecture.ToString();
            PeSignatureText = sig is null ? "—" : UiLabels.AuthenticodeLabel(sig.AuthenticodeStatus);
            PeSignatureTone = sig?.AuthenticodeStatus switch
            {
                Core.Uninstall.AuthenticodeStatus.Valid or Core.Uninstall.AuthenticodeStatus.ValidMicrosoft => Tone.Good,
                Core.Uninstall.AuthenticodeStatus.Untrusted => Tone.Danger,
                Core.Uninstall.AuthenticodeStatus.Unsigned => Tone.Warn,
                _ => Tone.Neutral,
            };
            var missingCount = report.Dependencies.Count(d => d.Status is PeDependencyStatus.Missing or PeDependencyStatus.BitnessMismatch);
            PeMissingText = missingCount.ToString();
            PeRiskScoreText = $"{score.Score}/100 ({Loc.Get("Toolbox_PeRisk_" + score.Level)})";
            PeRiskTone = score.Score >= 50 ? Tone.Danger : score.Score >= 25 ? Tone.Warn : Tone.Good;

            foreach (var dep in report.Dependencies)
            {
                var rec = RuntimeDependencyCatalog.Resolve(dep.Name, report.Architecture);
                var statusTone = dep.Status switch
                {
                    PeDependencyStatus.Missing or PeDependencyStatus.BitnessMismatch => Tone.Danger,
                    PeDependencyStatus.Resolved or PeDependencyStatus.KnownDll or PeDependencyStatus.VirtualApiSet => Tone.Good,
                    _ => Tone.Neutral,
                };
                var detail = dep.ResolvedPath ?? (dep.ImportedFunctions.Count > 0
                    ? string.Join(", ", dep.ImportedFunctions.Take(5))
                    : "");
                PeDependencies.Add(new PeDependencyRow(
                    dep.Name,
                    Loc.Get(dep.Kind == PeDependencyKind.DelayLoadImport ? "Toolbox_PeKindDelay" : "Toolbox_PeKindImport"),
                    Loc.Get("Toolbox_PeDepStatus_" + dep.Status),
                    statusTone,
                    detail,
                    dep.Status is PeDependencyStatus.Missing or PeDependencyStatus.BitnessMismatch
                        ? UiLabels.RuntimeGuidance(rec, dep.Name)
                        : UiLabels.RuntimeDisplayName(rec),
                    rec.WingetPackageId,
                    !string.IsNullOrWhiteSpace(rec.WingetPackageId),
                    rec.Id));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RunRepairAction(RepairActionRow? row)
    {
        if (row is null || !CanExecuteElevated)
        {
            return;
        }

        var request = HelperRequest.RunRepairAction(row.Id);
        var summary = Loc.Format("Toolbox_RepairConfirm", row.Title);
        var lines = new List<ResultLine> { new(row.Title, row.Impact) };

        _overlay!.RequestHelperAction(
            request,
            $"repair:{row.Id}",
            summary,
            lines,
            "Toolbox_RepairConfirmNote",
            _executeRepairAction!,
            onFinished: () => { },
            onResult: response =>
            {
                if (response.RepairResult is { } r)
                {
                    LastRepairOutput = string.IsNullOrWhiteSpace(r.OutputTail) ? r.Summary : $"{r.Summary}\n\n{r.OutputTail}";
                    HasRepairOutput = true;
                    SetStatus(r.Summary);
                }
                else
                {
                    SetStatus(response.Detail ?? Loc.Get("HelperStatus_" + response.Status));
                }
            });
    }

    [RelayCommand]
    private void BrowseLockFile()
    {
        if (_pickFile?.Invoke("All files|*.*") is { Length: > 0 } path)
        {
            LockFilePath = path;
            _ = FindLocksAsync();
        }
    }

    [RelayCommand]
    public async Task FindLocksAsync()
    {
        var path = (LockFilePath ?? "").Trim();
        if (path.Length == 0 || _fileLockFinder is null)
        {
            return;
        }

        IsBusy = true;
        SetStatus("");
        try
        {
            if (!LocalFilePathGuard.TryValidateLocalRegularFile(path, out var validatedLockPath, out var lockError))
            {
                LockProcesses.Clear();
                HasLockResult = false;
                SetStatus(Loc.Get("Toolbox_PeInvalid") + " " + lockError);
                return;
            }

            var result = await Task.Run(() => _fileLockFinder.FindLockers(validatedLockPath));
            LockProcesses.Clear();
            HasLockResult = true;
            if (!result.Succeeded)
            {
                LockSummaryText = result.ErrorMessage ?? Loc.Get("Toolbox_LockFailed");
                return;
            }

            foreach (var p in result.Lockers)
            {
                LockProcesses.Add(p);
            }

            LockSummaryText = result.Lockers.Count == 0
                ? Loc.Get("Toolbox_LockNone")
                : Loc.Format("Toolbox_LockCount", result.Lockers.Count);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void BrowseRegFile()
    {
        if (_pickFile?.Invoke("Registry files|*.reg|All files|*.*") is { Length: > 0 } path)
        {
            RegFilePath = path;
            PreviewRegFile();
        }
    }

    [RelayCommand]
    public void PreviewRegFile()
    {
        var path = (RegFilePath ?? "").Trim();
        if (path.Length == 0)
        {
            return;
        }

        RegRows.Clear();
        SetStatus("");
        if (!LocalFilePathGuard.TryValidateLocalRegularFile(path, out var validatedRegPath, out var regError))
        {
            HasRegReport = false;
            SetStatus(Loc.Get("Toolbox_PeInvalid") + " " + regError);
            return;
        }

        var parsed = RegFileParser.ParseFile(validatedRegPath);
        if (!parsed.Succeeded || parsed.Document is null)
        {
            HasRegReport = false;
            SetStatus(parsed.Error ?? Loc.Get("Toolbox_RegInvalid"));
            return;
        }

        var doc = parsed.Document;
        HasRegReport = true;
        RegSummaryText = Loc.Format("Toolbox_RegSummary", doc.Format.ToString(), doc.KeyCount, doc.ValueCount);
        RegRiskText = Loc.Get("Toolbox_RegRisk_" + doc.HighestRisk);
        RegRiskTone = doc.HighestRisk switch
        {
            RegRiskLevel.High => Tone.Danger,
            RegRiskLevel.Medium => Tone.Warn,
            _ => Tone.Good,
        };

        foreach (var k in doc.Keys.Take(200))
        {
            var valSummary = k.IsDelete ? Loc.Get("Toolbox_RegDeleteKey") : Loc.Format("Toolbox_RegValueCount", k.Values.Count);
            var reasons = k.RiskReasons.Count > 0 ? string.Join("; ", k.RiskReasons) : "";
            RegRows.Add(new RegPreviewRow(
                k.Path,
                valSummary,
                Loc.Get("Toolbox_RegRisk_" + k.RiskLevel),
                k.RiskLevel switch
                {
                    RegRiskLevel.High => Tone.Danger,
                    RegRiskLevel.Medium => Tone.Warn,
                    _ => Tone.Good,
                },
                reasons));
        }
    }

    [RelayCommand]
    private void BrowseHashFile()
    {
        if (_pickFile?.Invoke("All files|*.*") is { Length: > 0 } path)
        {
            HashFilePath = path;
            _ = ComputeHashAsync();
        }
    }

    [RelayCommand]
    public async Task ComputeHashAsync()
    {
        var path = (HashFilePath ?? "").Trim();
        if (path.Length == 0 || _fileHashVerifier is null)
        {
            return;
        }

        IsBusy = true;
        SetStatus("");
        HasReputationText = false;
        try
        {
            if (!LocalFilePathGuard.TryValidateLocalRegularFile(path, out var validatedHashPath, out var hashError))
            {
                HasHashResult = false;
                SetStatus(Loc.Get("Toolbox_PeInvalid") + " " + hashError);
                return;
            }

            var result = await _fileHashVerifier.ComputeAllAsync(validatedHashPath, includeAuthenticode: true);
            Sha256Text = result.Sha256;
            Sha512Text = result.Sha512;
            Md5Text = result.Md5;
            HashSignatureText = UiLabels.AuthenticodeLabel(result.SignatureStatus);
            HasHashResult = true;
            VerifyExpectedHash();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void VerifyExpectedHash()
    {
        var expected = (ExpectedHash ?? "").Trim();
        if (expected.Length == 0 || Sha256Text.Length == 0)
        {
            HasHashVerify = false;
            return;
        }

        var norm = FileHashPolicy.NormalizeHex(expected);
        if (norm is null || !FileHashPolicy.TryInferAlgorithm(norm, out var alg))
        {
            HasHashVerify = true;
            HashVerifyText = Loc.Get("Toolbox_HashInvalid");
            HashVerifyTone = Tone.Warn;
            return;
        }

        var actual = alg switch
        {
            FileHashAlgorithm.Sha256 => Sha256Text,
            FileHashAlgorithm.Sha512 => Sha512Text,
            FileHashAlgorithm.Md5 => Md5Text,
            _ => Sha256Text,
        };
        var ok = FileHashPolicy.FixedTimeEqualsHex(actual, norm);
        HasHashVerify = true;
        HashVerifyText = ok
            ? Loc.Format("Toolbox_HashMatch", alg.ToString().ToUpperInvariant())
            : Loc.Format("Toolbox_HashMismatch", alg.ToString().ToUpperInvariant());
        HashVerifyTone = ok ? Tone.Good : Tone.Danger;
    }

    [RelayCommand]
    public async Task LookupHashReputationAsync()
    {
        if (_hashReputationClient is null || string.IsNullOrWhiteSpace(Sha256Text))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var res = await _hashReputationClient.LookupSha256Async(Sha256Text, AllowHashLookupOnline);
            HasReputationText = true;
            ReputationText = res.Status switch
            {
                HashReputationStatus.OfflineRefused => Loc.Get("Toolbox_HashLookupOffline"),
                HashReputationStatus.Found => $"{res.Provider}: {res.Positives}/{res.TotalEngines}",
                HashReputationStatus.NotFound => Loc.Get("Toolbox_HashLookupNotFound"),
                _ => res.Detail ?? Loc.Get("Toolbox_HashRepStatus_" + res.Status),
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void SaveByokConfig(string? apiKey)
    {
        if (_hashReputationStore is null)
        {
            return;
        }

        try
        {
            var normalizedUrl = string.IsNullOrWhiteSpace(ByokEndpointUrl) ? null : ByokEndpointUrl.Trim();
            Uri? validatedUri = null;
            if (ByokEnabled || normalizedUrl is not null)
            {
                if (!HashReputationConfigPolicy.TryValidateEndpointBaseUrl(normalizedUrl, out validatedUri, out var urlError))
                {
                    SetStatus(urlError ?? Loc.Get("Toolbox_ByokSaveFailed"));
                    return;
                }
            }

            var effectiveKey = apiKey;
            if (effectiveKey is null && validatedUri is not null)
            {
                var existing = _hashReputationStore.LoadCredentials();
                if (existing.EndpointBaseUri is { } prevUri
                    && string.Equals(prevUri.Scheme, validatedUri.Scheme, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(prevUri.Host, validatedUri.Host, StringComparison.OrdinalIgnoreCase)
                    && prevUri.Port == validatedUri.Port)
                {
                    effectiveKey = existing.ApiKey;
                }
            }

            _hashReputationStore.Save(ByokEnabled, normalizedUrl, ByokProviderName, effectiveKey);
            RebuildHashReputationClient();
            LoadByokConfig();
            SetStatus(Loc.Get("Toolbox_ByokSaved"));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(ex.Message);
        }
    }

    [RelayCommand]
    private void ClearByokConfig()
    {
        if (_hashReputationStore is null)
        {
            return;
        }

        try
        {
            _hashReputationStore.Clear();
            ByokEnabled = false;
            ByokEndpointUrl = "";
            ByokProviderName = "";
            ByokHasSavedKey = false;
            AllowHashLookupOnline = false;
            HasReputationText = false;
            RebuildHashReputationClient();
            SetStatus(Loc.Get("Toolbox_ByokCleared"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(ex.Message);
        }
    }

    private void LoadByokConfig()
    {
        if (_hashReputationStore is null)
        {
            return;
        }

        try
        {
            var cfg = _hashReputationStore.Load();
            ByokEnabled = cfg.Enabled;
            ByokEndpointUrl = cfg.EndpointBaseUrl ?? "";
            ByokProviderName = cfg.ProviderName ?? "";
            ByokHasSavedKey = cfg.HasApiKey;
        }
        catch (Exception)
        {
        }
    }

    private void RebuildHashReputationClient()
    {
        if (_hashReputationStore is null)
        {
            return;
        }

        // The factory/owner is responsible for disposing any prior App-level singleton instance.
        if (_createHashReputationClient is not null)
        {
            _hashReputationClient = _createHashReputationClient(_hashReputationStore);
        }

        OnPropertyChanged(nameof(IsHashReputationConfigured));
        OnPropertyChanged(nameof(IsHashReputationUnconfigured));
    }

    [RelayCommand]
    private void SelectEnvScope(string scope)
    {
        IsMachineEnvScope = string.Equals(scope, "Machine", StringComparison.OrdinalIgnoreCase);
        _ = AnalyzeEnvPathAsync();
    }

    [RelayCommand]
    public async Task AnalyzeEnvPathAsync()
    {
        if (_envPathManager is null)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _envSeq);
        var scope = IsMachineEnvScope ? EnvPathScope.Machine : EnvPathScope.User;
        IsBusy = true;
        try
        {
            var diag = await Task.Run(() => _envPathManager.Analyze(scope));
            if (seq != Volatile.Read(ref _envSeq))
            {
                return;
            }

            EnvPathEntries.Clear();
            EnvEntryCount = diag.Entries.Count;
            EnvIssueCount = diag.IssueCount;
            EnvPathEditText = diag.RawPath;
            foreach (var e in diag.Entries)
            {
                var tone = e.IsSafeAutoCleanCandidate
                    ? Tone.Warn
                    : e.HasIssues ? Tone.Neutral : Tone.Good;
                var label = UiLabels.EnvPathIssuesLabel(e.Issues);
                EnvPathEntries.Add(new EnvPathRow(e.Index, e.RawValue, e.ExpandedValue, label, tone));
            }

            LoadEnvBackups();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (seq == Volatile.Read(ref _envSeq))
            {
                SetStatus(ex.Message);
            }
        }
        finally
        {
            if (seq == Volatile.Read(ref _envSeq))
            {
                IsBusy = false;
            }
        }
    }

    [RelayCommand]
    private async Task CleanEnvPathAsync()
    {
        if (_envPathManager is null || !CanEditActiveEnvScope)
        {
            return;
        }

        var seq = Volatile.Read(ref _envSeq);
        var scope = IsMachineEnvScope ? EnvPathScope.Machine : EnvPathScope.User;
        IsBusy = true;
        EnvPathDiagnostics diag;
        try
        {
            diag = await Task.Run(() => _envPathManager.Analyze(scope));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        var currentScope = IsMachineEnvScope ? EnvPathScope.Machine : EnvPathScope.User;
        if (seq != Volatile.Read(ref _envSeq) || currentScope != scope)
        {
            return;
        }

        var cleaned = diag.Entries
            .Where(e => !e.IsSafeAutoCleanCandidate)
            .Select(e => e.RawValue)
            .ToList();
        var newRaw = string.Join(';', cleaned);
        if (cleaned.Count == diag.Entries.Count || string.Equals(newRaw, diag.RawPath, StringComparison.Ordinal))
        {
            SetStatus(Loc.Get("Toolbox_EnvNoIssues"));
            return;
        }

        ProposeEnvPathApply(scope, diag.RawPath, newRaw, Loc.Format("Toolbox_EnvCleanSummary", diag.Entries.Count - cleaned.Count));
    }

    [RelayCommand]
    private void ApplyEditedEnvPath()
    {
        if (!CanEditActiveEnvScope)
        {
            return;
        }

        var scope = IsMachineEnvScope ? EnvPathScope.Machine : EnvPathScope.User;
        var candidate = EnvPathEditText ?? "";
        if (!HelperRequest.IsValidEnvPathValue(candidate))
        {
            SetStatus(Loc.Get("Toolbox_EnvSaveFailed"));
            return;
        }

        var oldRaw = string.Join(';', EnvPathEntries.Select(e => e.RawValue));
        ProposeEnvPathApply(scope, oldRaw, candidate, Loc.Get("Toolbox_EnvApplySummary"));
    }

    [RelayCommand]
    private void RestoreEnvBackup(EnvPathBackupRow? row)
    {
        if (row is null || _overlay is null)
        {
            return;
        }

        if (row.IsMachine)
        {
            if (!CanExecuteMachineEnvPath)
            {
                return;
            }

            var req = HelperRequest.RestoreMachineEnvPath(row.BackupId);
            _overlay.RequestHelperAction(
                req,
                $"envpath-restore:{row.BackupId}",
                Loc.Format("Toolbox_EnvRestoreSummary", row.BackupId),
                [new ResultLine(row.Label, row.BackupId)],
                "Toolbox_EnvConfirmNote",
                _executeMachineEnvPath!,
                onFinished: () => _ = AnalyzeEnvPathAsync());
        }
        else if (CanExecuteUserEnvPath)
        {
            var req = new UserEnvPathChangeRequest(NewRawPath: null, RestoreBackupId: row.BackupId);
            _overlay.RequestUserEnvPathChange(
                req,
                Loc.Format("Toolbox_EnvRestoreSummary", row.BackupId),
                [new ResultLine(row.Label, row.BackupId)],
                _userEnvPathEngine!.Execute,
                onFinished: () => _ = AnalyzeEnvPathAsync());
        }
    }

    public static IReadOnlyList<ResultLine> BuildEnvPathDiffLines(string scopeLabel, string oldRaw, string newRaw, int maxDiffLines = 25)
    {
        var lines = new List<ResultLine>
        {
            new(scopeLabel, Loc.Format("Toolbox_EnvChars", newRaw.Length)),
        };

        var oldList = SplitPathEntries(oldRaw);
        var newList = SplitPathEntries(newRaw);
        var newRemaining = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in newList)
        {
            newRemaining[item] = newRemaining.GetValueOrDefault(item) + 1;
        }

        var oldRemaining = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in oldList)
        {
            oldRemaining[item] = oldRemaining.GetValueOrDefault(item) + 1;
        }

        var diffs = new List<ResultLine>();
        var removedLabel = Loc.Get("Toolbox_EnvDiffRemoved");
        var addedLabel = Loc.Get("Toolbox_EnvDiffAdded");

        foreach (var item in oldList)
        {
            if (newRemaining.TryGetValue(item, out var left) && left > 0)
            {
                newRemaining[item] = left - 1;
            }
            else
            {
                diffs.Add(new ResultLine($"- {item}", removedLabel));
            }
        }

        foreach (var item in newList)
        {
            if (oldRemaining.TryGetValue(item, out var left) && left > 0)
            {
                oldRemaining[item] = left - 1;
            }
            else
            {
                diffs.Add(new ResultLine($"+ {item}", addedLabel));
            }
        }

        // When entry counts match but order changed (e.g. A;B -> B;A), show explicit positional moves!
        if (diffs.Count == 0 && !oldList.SequenceEqual(newList, StringComparer.Ordinal))
        {
            var maxLen = Math.Max(oldList.Count, newList.Count);
            for (var i = 0; i < maxLen; i++)
            {
                var o = i < oldList.Count ? oldList[i] : "";
                var n = i < newList.Count ? newList[i] : "";
                if (!string.Equals(o, n, StringComparison.Ordinal))
                {
                    if (o.Length > 0) diffs.Add(new ResultLine($"- [{i + 1}] {o}", removedLabel));
                    if (n.Length > 0) diffs.Add(new ResultLine($"+ [{i + 1}] {n}", addedLabel));
                }
            }
        }

        var take = Math.Max(0, maxDiffLines);
        lines.AddRange(diffs.Take(take));
        if (diffs.Count > take)
        {
            lines.Add(new ResultLine(Loc.Format("Toolbox_EnvDiffMore", diffs.Count - take), ""));
        }

        return lines;
    }

    private static List<string> SplitPathEntries(string raw) =>
        (raw ?? string.Empty)
            .Split(';', StringSplitOptions.None)
            .Select(p => p.Trim())
            .Select(p => p.Length >= 2 && p[0] == '"' && p[^1] == '"' ? p[1..^1].Trim() : p)
            .Where(p => p.Length > 0)
            .ToList();

    private void ProposeEnvPathApply(EnvPathScope scope, string oldRaw, string newRaw, string summary)
    {
        if (_overlay is null || !HelperRequest.IsValidEnvPathValue(newRaw))
        {
            return;
        }

        var expectedHash = UserEnvPathEngine.ComputeRawHash(oldRaw);
        if (scope == EnvPathScope.Machine)
        {
            if (!CanExecuteMachineEnvPath)
            {
                return;
            }

            var req = HelperRequest.ApplyMachineEnvPath(newRaw, expectedHash);
            _overlay.RequestHelperAction(
                req,
                "envpath-machine",
                summary,
                BuildEnvPathDiffLines("HKLM\\...\\Environment\\Path", oldRaw, newRaw),
                "Toolbox_EnvConfirmNote",
                _executeMachineEnvPath!,
                onFinished: () => _ = AnalyzeEnvPathAsync());
        }
        else if (CanExecuteUserEnvPath)
        {
            var req = new UserEnvPathChangeRequest(NewRawPath: newRaw, RestoreBackupId: null, Note: summary, ExpectedOriginalRawHash: expectedHash);
            _overlay.RequestUserEnvPathChange(
                req,
                summary,
                BuildEnvPathDiffLines("HKCU\\Environment\\Path", oldRaw, newRaw),
                _userEnvPathEngine!.Execute,
                onFinished: () => _ = AnalyzeEnvPathAsync());
        }
    }

    private void LoadEnvBackups()
    {
        EnvBackups.Clear();
        if (IsMachineEnvScope)
        {
            if (_loadMachineEnvBackups is not null)
            {
                try
                {
                    foreach (var r in _loadMachineEnvBackups().Where(x => x.Scope == EnvPathScope.Machine).OrderByDescending(x => x.CreatedAtUtc).Take(10))
                    {
                        EnvBackups.Add(new EnvPathBackupRow(r.BackupId, $"{r.CreatedAtUtc.ToLocalTime():g} · {r.Note ?? Loc.Get("Toolbox_EnvMachinePath")}", IsMachine: true));
                    }
                }
                catch (Exception)
                {
                }
            }
        }
        else if (_envPathManager is not null && _userEnvPathEngine is not null)
        {
            if (_envPathManager.TryLoadBackups(_userEnvPathEngine.BackupPath, out var records, out _))
            {
                foreach (var r in records.Where(x => x.Scope == EnvPathScope.User).OrderByDescending(x => x.CreatedAtUtc).Take(10))
                {
                    EnvBackups.Add(new EnvPathBackupRow(r.BackupId, $"{r.CreatedAtUtc.ToLocalTime():g} · {r.Note ?? Loc.Get("Toolbox_EnvUserPath")}", IsMachine: false));
                }
            }
        }

        HasEnvBackups = EnvBackups.Count > 0;
    }

    [RelayCommand]
    public void LoadHosts()
    {
        if (_hostsEditorManager is null)
        {
            return;
        }

        try
        {
            _hostsDocument = _hostsEditorManager.Load();
            HostsHasUnsavedChanges = false;
            HostsAllowCriticalOverride = false;
            RefreshHostsView();

            HostsSnapshots.Clear();
            foreach (var snap in _hostsEditorManager.ListSnapshots().Take(15))
            {
                HostsSnapshots.Add(snap);
            }

            HasHostsSnapshots = HostsSnapshots.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(ex.Message);
        }
    }

    [RelayCommand]
    private void AddHostsEntry()
    {
        if (_hostsDocument is null)
        {
            return;
        }

        try
        {
            var domains = (NewHostsDomains ?? "")
                .Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var comment = string.IsNullOrWhiteSpace(NewHostsComment) ? null : NewHostsComment.Trim();
            _hostsDocument = HostsEditorManager.AddEntry(_hostsDocument, (NewHostsIp ?? "").Trim(), domains, comment, enabled: true);
            HostsHasUnsavedChanges = true;
            NewHostsDomains = "";
            NewHostsComment = "";
            SetStatus("");
            RefreshHostsView();
        }
        catch (ArgumentException ex)
        {
            SetStatus(ex.Message);
        }
    }

    [RelayCommand]
    private void ToggleHostsEntry(HostsEntryViewRow? row)
    {
        if (row is null || _hostsDocument is null)
        {
            return;
        }

        _hostsDocument = HostsEditorManager.SetEntryEnabled(_hostsDocument, row.LineNumber, !row.Enabled);
        HostsHasUnsavedChanges = true;
        RefreshHostsView();
    }

    [RelayCommand]
    private void RemoveHostsEntry(HostsEntryViewRow? row)
    {
        if (row is null || _hostsDocument is null)
        {
            return;
        }

        _hostsDocument = HostsEditorManager.RemoveEntryAt(_hostsDocument, row.LineNumber);
        HostsHasUnsavedChanges = true;
        RefreshHostsView();
    }

    [RelayCommand]
    private void SaveHosts()
    {
        if (!CanExecuteHosts || _hostsDocument is null)
        {
            return;
        }

        var content = HostsEditorManager.Serialize(_hostsDocument);
        var reparsed = HostsEditorManager.Parse(content);
        if (reparsed.HasCriticalWarnings && !HostsAllowCriticalOverride)
        {
            SetStatus(Loc.Get("Toolbox_HostsCriticalBlocked"));
            return;
        }

        var req = HelperRequest.SaveHostsFile(content, HostsAllowCriticalOverride);
        if (!req.Validate(out var err))
        {
            SetStatus(err ?? Loc.Get("Toolbox_HostsSaveFailed"));
            return;
        }

        _overlay!.RequestHelperAction(
            req,
            "hosts-save",
            Loc.Get("Toolbox_HostsSaveSummary"),
            [new ResultLine("hosts", Loc.Format("Toolbox_HostsActiveCount", reparsed.EnabledEntryCount))],
            "Toolbox_HostsConfirmNote",
            _executeHosts!,
            onFinished: LoadHosts);
    }

    [RelayCommand]
    private void RestoreHostsSnapshot(HostsSnapshotInfo? snap)
    {
        if (!CanExecuteHosts || snap is null)
        {
            return;
        }

        var req = HelperRequest.RestoreHostsSnapshot(snap.SnapshotId, HostsAllowCriticalOverride);
        if (!req.Validate(out var err))
        {
            SetStatus(err ?? Loc.Get("Toolbox_HostsSaveFailed"));
            return;
        }

        _overlay!.RequestHelperAction(
            req,
            $"hosts-restore:{snap.SnapshotId}",
            Loc.Format("Toolbox_HostsRestoreSummary", snap.SnapshotId),
            [new ResultLine(snap.SnapshotId, $"{snap.SizeBytes} bytes")],
            "Toolbox_HostsConfirmNote",
            _executeHosts!,
            onFinished: LoadHosts);
    }

    private void RefreshHostsView()
    {
        HostsEntries.Clear();
        if (_hostsDocument is null)
        {
            HostsHasCriticalWarnings = false;
            return;
        }

        var hasCritical = false;
        foreach (var line in _hostsDocument.Lines.Where(l => l.Kind == HostsLineKind.Entry))
        {
            var hostsText = line.Hostnames is { Count: > 0 } ? string.Join(" ", line.Hostnames) : "";
            var warningsText = line.Warnings is { Count: > 0 } ? string.Join("; ", line.Warnings) : "";
            if (line.Enabled && line.HasCriticalDomainWarning)
            {
                hasCritical = true;
            }

            var tone = line.HasCriticalDomainWarning && line.Enabled ? Tone.Danger : line.Enabled ? Tone.Good : Tone.Neutral;
            var label = line.HasCriticalDomainWarning && line.Enabled
                ? Loc.Get("Toolbox_HostsWarningChip")
                : line.Enabled ? Loc.Get("Toolbox_HostsActive") : Loc.Get("Toolbox_HostsDisabled");
            HostsEntries.Add(new HostsEntryViewRow(
                line.LineNumber,
                line.Enabled,
                line.IpAddress ?? "",
                hostsText,
                line.InlineComment ?? "",
                line.HasCriticalDomainWarning && line.Enabled,
                warningsText,
                tone,
                label));
        }

        HostsHasCriticalWarnings = hasCritical;
    }

    [RelayCommand]
    private void CopyText(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                Clipboard.SetText(text);
                SetStatus(Loc.Get("Toolbox_Copied"));
            }
            catch (Exception) { }
        }
    }

    private void LoadRepairActions()
    {
        RepairActions.Clear();
        foreach (var d in RepairBoxCatalog.All)
        {
            RepairActions.Add(new RepairActionRow(
                d.Id,
                Loc.Get("RepairTitle_" + d.Id),
                Loc.Get("RepairDesc_" + d.Id),
                Loc.Get("RepairImpact_" + d.Id),
                d.RequiresElevation,
                d.RebootAdvised,
                d.RequiresElevation ? Loc.Get("Toolbox_RepairAdmin") : Loc.Get("Toolbox_RepairUser"),
                d.RequiresElevation ? Tone.Warn : Tone.Good));
        }
    }

    private void SetStatus(string text)
    {
        StatusText = text ?? "";
        HasStatus = StatusText.Length > 0;
    }
}
