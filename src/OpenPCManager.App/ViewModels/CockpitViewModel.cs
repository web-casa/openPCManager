using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.App.Controls;
using OpenPCManager.Core;
using OpenPCManager.Core.Helper;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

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
    private SecurityFacts? _lastFacts;
    private bool _loaded;

    public CockpitViewModel(
        ISecurityReader reader,
        ISystemMeter meter,
        OverlayViewModel? overlay = null,
        Func<DefenderPuaBackupRecord?>? readPuaBackup = null,
        Func<ApprovedHelperAction, ProtectionMode, CancellationToken, HelperResponse>? executePua = null,
        bool isInstalledBuild = false)
    {
        _reader = reader;
        _meter = meter;
        _overlay = overlay;
        _readPuaBackup = readPuaBackup;
        _executePua = executePua;
        _isInstalledBuild = isInstalledBuild;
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
            Show(await Task.Run(_reader.Read));
        }
        catch (Exception)
        {
            // The reader reports failures as nulls; this only covers a failure of the reader itself.
            Show(new SecurityFacts());
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Show(SecurityFacts facts)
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
}
