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
}

public sealed record PeDependencyRow(
    string Name,
    string KindLabel,
    string StatusLabel,
    Tone StatusTone,
    string DetailText,
    string RecommendationText,
    string? WingetPackageId,
    bool HasWingetId)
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

/// <summary>
/// Wave 3 diagnostic &amp; repair toolbox:
/// 1. Read-only DLL &amp; PE dependency + signature + heuristic inspector (no loose DLL downloads).
/// 2. Allow-listed Windows Repair Box (all actions routed strictly through ApprovalGate + Helper op 17).
/// 3. Read-only File Lock Finder (Restart Manager, zero termination).
/// 4. Pure read-only .reg safe preview (zero execution).
/// 5. Streaming File Hash &amp; Signature verifier (+ opt-in SHA-256 hash-only lookup).
/// 6. Read-only Environment PATH diagnostics.
/// </summary>
public sealed partial class ToolboxViewModel : ObservableObject
{
    private readonly OverlayViewModel? _overlay;
    private readonly Func<ApprovedHelperAction, CancellationToken, HelperResponse>? _executeRepairAction;
    private readonly bool _isInstalledBuild;
    private readonly IPeDependencyAnalyzer? _peAnalyzer;
    private readonly IPeSignatureInspector? _peSignatureInspector;
    private readonly IFileLockFinder? _fileLockFinder;
    private readonly IFileHashVerifier? _fileHashVerifier;
    private readonly IHashReputationClient? _hashReputationClient;
    private readonly IEnvPathManager? _envPathManager;
    private readonly Func<string, string?>? _pickFile;
    private readonly Action _backToMore;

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
        Action backToMore)
    {
        _overlay = overlay;
        _executeRepairAction = executeRepairAction;
        _isInstalledBuild = isInstalledBuild;
        _peAnalyzer = peAnalyzer;
        _peSignatureInspector = peSignatureInspector;
        _fileLockFinder = fileLockFinder;
        _fileHashVerifier = fileHashVerifier;
        _hashReputationClient = hashReputationClient;
        _envPathManager = envPathManager;
        _pickFile = pickFile;
        _backToMore = backToMore;

        LoadRepairActions();
    }

    public bool CanExecuteElevated => _isInstalledBuild && _executeRepairAction is not null && _overlay is not null;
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
    public partial ToolboxTab ActiveTab { get; set; } = ToolboxTab.DllPe;

    public bool IsDllPeTab => ActiveTab == ToolboxTab.DllPe;
    public bool IsRepairBoxTab => ActiveTab == ToolboxTab.RepairBox;
    public bool IsFileLockTab => ActiveTab == ToolboxTab.FileLock;
    public bool IsRegPreviewTab => ActiveTab == ToolboxTab.RegPreview;
    public bool IsFileHashTab => ActiveTab == ToolboxTab.FileHash;
    public bool IsEnvPathTab => ActiveTab == ToolboxTab.EnvPath;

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

    // --- Tab 6: Env & PATH ---
    [ObservableProperty]
    public partial bool IsMachineEnvScope { get; set; }

    [ObservableProperty]
    public partial int EnvEntryCount { get; set; }

    [ObservableProperty]
    public partial int EnvIssueCount { get; set; }

    public ObservableCollection<EnvPathRow> EnvPathEntries { get; } = [];

    [RelayCommand]
    private void BackToMore() => _backToMore();

    [RelayCommand]
    private void SelectTab(ToolboxTab tab)
    {
        ActiveTab = tab;
        if (tab == ToolboxTab.EnvPath && EnvPathEntries.Count == 0 && _envPathManager is not null)
        {
            AnalyzeEnvPath();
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
                PeArchText = "Invalid";
                PeSignatureText = "—";
                PeSignatureTone = Tone.Neutral;
                PeMissingText = "—";
                PeRiskScoreText = "—";
                PeRiskTone = Tone.Neutral;
                SetStatus(report.Error ?? Loc.Get("Toolbox_PeInvalid"));
                return;
            }

            PeArchText = report.Architecture.ToString();
            PeSignatureText = sig?.AuthenticodeStatus.ToString() ?? "—";
            PeSignatureTone = sig?.AuthenticodeStatus switch
            {
                Core.Uninstall.AuthenticodeStatus.Valid or Core.Uninstall.AuthenticodeStatus.ValidMicrosoft => Tone.Good,
                Core.Uninstall.AuthenticodeStatus.Untrusted => Tone.Danger,
                Core.Uninstall.AuthenticodeStatus.Unsigned => Tone.Warn,
                _ => Tone.Neutral,
            };
            var missingCount = report.Dependencies.Count(d => d.Status is PeDependencyStatus.Missing or PeDependencyStatus.BitnessMismatch);
            PeMissingText = missingCount.ToString();
            PeRiskScoreText = $"{score.Score}/100 ({score.Level})";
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
                    dep.Kind == PeDependencyKind.DelayLoadImport ? "Delay" : "Import",
                    dep.Status.ToString(),
                    statusTone,
                    detail,
                    dep.Status is PeDependencyStatus.Missing or PeDependencyStatus.BitnessMismatch ? rec.Guidance : rec.DisplayName,
                    rec.WingetPackageId,
                    !string.IsNullOrWhiteSpace(rec.WingetPackageId)));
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
                    SetStatus(response.Detail ?? response.Status.ToString());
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
        RegRiskText = doc.HighestRisk.ToString();
        RegRiskTone = doc.HighestRisk switch
        {
            RegRiskLevel.High => Tone.Danger,
            RegRiskLevel.Medium => Tone.Warn,
            _ => Tone.Good,
        };

        foreach (var k in doc.Keys.Take(200))
        {
            var valSummary = k.IsDelete ? "(Delete Key)" : $"{k.Values.Count} value(s)";
            var reasons = k.RiskReasons.Count > 0 ? string.Join("; ", k.RiskReasons) : "";
            RegRows.Add(new RegPreviewRow(
                k.Path,
                valSummary,
                k.RiskLevel.ToString(),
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
            HashSignatureText = result.SignatureStatus.ToString();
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
                _ => res.Detail ?? res.Status.ToString(),
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectEnvScope(string scope)
    {
        IsMachineEnvScope = string.Equals(scope, "Machine", StringComparison.OrdinalIgnoreCase);
        AnalyzeEnvPath();
    }

    [RelayCommand]
    public void AnalyzeEnvPath()
    {
        if (_envPathManager is null)
        {
            return;
        }

        EnvPathEntries.Clear();
        var diag = _envPathManager.Analyze(IsMachineEnvScope ? EnvPathScope.Machine : EnvPathScope.User);
        EnvEntryCount = diag.Entries.Count;
        EnvIssueCount = diag.IssueCount;
        foreach (var e in diag.Entries)
        {
            var tone = e.HasIssues ? Tone.Warn : Tone.Good;
            var label = e.HasIssues ? e.Issues.ToString() : "OK";
            EnvPathEntries.Add(new EnvPathRow(e.Index, e.RawValue, e.ExpandedValue, label, tone));
        }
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
