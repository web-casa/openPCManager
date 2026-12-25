using OpenPCManager.App;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class SecurityTests
{
    private static readonly SecurityFacts Healthy = new()
    {
        Antivirus = [new("Microsoft Defender Antivirus", AntivirusState.On, true)],
        AntivirusHealthy = true,
        FirewallHealthy = true,
        Defender = new()
        {
            Active = true,
            RealTime = true,
            SignatureAgeDays = 1,
            TamperProtected = true,
            Pua = ProtectionMode.On,
            NetworkProtection = ProtectionMode.Off,
            FolderAccess = ProtectionMode.Off,
        },
        SmartScreen = true,
        Uac = true,
        DaysSinceUpdate = 3,
        SecureBoot = true,
        RemoteDesktop = false,
        Threats = [],
    };

    private static SecurityCheck Check(SecurityFacts facts, string id) => SecurityEvaluator.Evaluate(facts).Single(c => c.Id == id);

    [Fact]
    public void A_healthy_pc_has_no_problems_and_optional_switches_are_only_noted()
    {
        var checks = SecurityEvaluator.Evaluate(Healthy);

        Assert.Equal(SecurityEvaluator.Ids.Order(), checks.Select(c => c.Id).Order());
        Assert.DoesNotContain(checks, c => c.State is CheckState.Risk or CheckState.Attention or CheckState.Unknown);
        Assert.Equal(CheckState.Info, Check(Healthy, "network").State);
        Assert.Equal(CheckState.Info, Check(Healthy, "folders").State);
    }

    [Fact]
    public void Nothing_readable_is_never_reported_as_fine()
    {
        var checks = SecurityEvaluator.Evaluate(new SecurityFacts());

        Assert.All(checks, c => Assert.Equal(CheckState.Unknown, c.State));
    }

    [Fact]
    public void A_localised_Defender_name_is_not_mixed_into_another_language()
    {
        var facts = Healthy with { Antivirus = [new("Microsoft Defender 防病毒", AntivirusState.On, true)] };

        Assert.Equal("Microsoft Defender", Check(facts, "antivirus").Argument);
    }

    [Fact]
    public async Task Refreshed_cards_are_new_list_items_with_readable_names()
    {
        var vm = new CockpitViewModel(new SameEveryTime(), new SystemMeter());
        await vm.RefreshCommand.ExecuteAsync(null);
        var first = vm.Checks[0];
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.NotEqual(first, vm.Checks[0]);
        Assert.Equal($"{first.Name} · {first.State}", first.ToString());
    }

    private sealed class SameEveryTime : ISecurityReader
    {
        public SecurityFacts Read() => Healthy;
    }

    [Fact]
    public void Audit_mode_blocking_is_flagged()
    {
        var facts = Healthy with { Defender = Healthy.Defender! with { Pua = ProtectionMode.Audit } };

        Assert.Equal(CheckState.Attention, Check(facts, "pua").State);
        Assert.Equal("pua_audit", Check(facts, "pua").Detail);
    }

    [Fact]
    public void Another_antivirus_takes_over_and_Defender_switches_do_not_apply()
    {
        var facts = Healthy with
        {
            Antivirus = [new("Huorong", AntivirusState.On, true), new("Microsoft Defender Antivirus", AntivirusState.Off, true)],
            Defender = new() { Active = false },
        };

        Assert.Equal(("antivirus_on", "Huorong"), (Check(facts, "antivirus").Detail, Check(facts, "antivirus").Argument));
        Assert.Equal(CheckState.NotApplicable, Check(facts, "pua").State);
        Assert.Equal(CheckState.NotApplicable, Check(facts, "tamper").State);
        Assert.Equal(CheckState.Good, Check(facts, "signatures").State);
    }

    [Fact]
    public void Missing_protection_is_a_risk_and_sorts_first()
    {
        var facts = Healthy with
        {
            Antivirus = [new("Microsoft Defender Antivirus", AntivirusState.Off, true)],
            Defender = new() { Active = false },
            FirewallHealthy = false,
        };

        var checks = SecurityEvaluator.Evaluate(facts);

        Assert.Equal(CheckState.Risk, Check(facts, "antivirus").State);
        Assert.Equal(CheckState.Risk, checks[0].State);
        Assert.Equal(CheckState.Risk, checks[1].State);
    }

    [Theory]
    [InlineData(40, CheckState.Good)]
    [InlineData(41, CheckState.Attention)]
    [InlineData(91, CheckState.Risk)]
    public void Old_updates_are_graded_by_age(int days, CheckState expected) =>
        Assert.Equal(expected, Check(Healthy with { DaysSinceUpdate = days }, "updates").State);

    private sealed class Reader(SecurityFacts facts) : ISecurityReader
    {
        public SecurityFacts Read() => facts;
    }

    private sealed class Meter : ISystemMeter
    {
        public ResourceSample Sample() => new(12, 1L << 33, 1L << 34, 1L << 36, 1L << 38, 2048, 5 * 1024 * 1024);
    }

    [Fact]
    public async Task The_cockpit_shows_every_check_and_the_meters()
    {
        var cockpit = new CockpitViewModel(new Reader(Healthy), new Meter());

        await cockpit.LoadAsync();
        cockpit.Tick();

        Assert.Equal(SecurityEvaluator.Ids.Count, cockpit.Checks.Count);
        Assert.Equal(Loc.Get("Cockpit_Fine"), cockpit.Summary);
        Assert.Equal(["12%", "50%", "25%", "↓ 2 KB/s"], cockpit.Meters.Select(m => m.Value));
        Assert.Equal(Loc.Get("Cockpit_NoThreats"), cockpit.ThreatNote);
    }

    [Fact]
    public async Task An_unreadable_pc_is_not_called_fine()
    {
        var cockpit = new CockpitViewModel(new Reader(new SecurityFacts()), new Meter());

        await cockpit.LoadAsync();

        Assert.Equal(Loc.Get("Cockpit_Unreadable"), cockpit.Summary);
        Assert.Equal(Loc.Get("Cockpit_ThreatsUnknown"), cockpit.ThreatNote);
    }

    [Fact]
    public void Every_check_state_and_sentence_has_a_text()
    {
        string[] details =
        [
            "unknown", "other_antivirus", "antivirus_on", "antivirus_healthy", "antivirus_off", "antivirus_realtime_off",
            "signatures_days", "signatures_today", "updates_today", "signatures_current", "signatures_old", "firewall_on", "firewall_off", "pua_on", "pua_audit",
            "pua_off", "smartscreen_on", "smartscreen_off", "uac_on", "uac_off", "updates_days", "tamper_on", "tamper_off",
            "secureboot_on", "secureboot_off", "remotedesktop_on", "remotedesktop_off", "network_on", "network_off",
            "folders_on", "folders_off",
        ];
        var keys = SecurityEvaluator.Ids.Select(id => "Check_" + id)
            .Concat(Enum.GetNames<CheckState>().Select(s => "State_" + s))
            .Concat(details.Select(d => "Detail_" + d));

        Assert.All(keys, key => Assert.NotEqual(key, Loc.Get(key)));
    }

    // Read only: this asks Windows for status and changes nothing.
    [Fact]
    public void Reading_this_pc_never_throws()
    {
        var checks = SecurityEvaluator.Evaluate(new SecurityReader().Read());
        var sample = new SystemMeter().Sample();

        Assert.Equal(SecurityEvaluator.Ids.Count, checks.Count);
        Assert.InRange(sample.MemoryUsed, 1, sample.MemoryTotal);
        Assert.InRange(sample.DiskUsed, 1, sample.DiskTotal);
    }
}
