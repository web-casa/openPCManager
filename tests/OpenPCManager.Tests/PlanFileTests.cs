using System.Text;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

/// <summary>A plan printed by pcctl, as the app opens it. Files are made under the temp directory.</summary>
public sealed class PlanFileTests : IDisposable
{
    private static readonly ScanRule[] Rules =
    [
        new("windows.temp", Risk.Low, false, @"%Home%\temp"),
        new("dev.npm.cache", Risk.Review, true, @"%Home%\npm"),
    ];

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-plan-");
    private readonly SnapshotStore _store;
    private readonly ScanSnapshot _snapshot;
    private readonly string _printed;

    public PlanFileTests()
    {
        Write(@"temp\a.tmp", 3 << 20);
        Write(@"npm\b.tgz", 5 << 20);
        _store = new(Path.Combine(_root.FullName, "scans"), TimeProvider.System, t => t == "%Home%" ? _root.FullName : null);
        var scanner = new Scanner(new FileReader(), t => t == "%Home%" ? _root.FullName : null, TimeProvider.System);
        _snapshot = scanner.Scan(Rules, "tester", ScanRules.Version, TestContext.Current.CancellationToken);
        _store.Save(_snapshot);

        var output = new StringWriter();
        var runner = new CliRunner(scanner, _store, Rules, "tester", "tester", output, TextWriter.Null);
        runner.Run(["plan", "--scan-id", _snapshot.ScanId.ToString(), "--include", Id("dev.npm.cache")], TestContext.Current.CancellationToken);
        _printed = output.ToString();
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Write(string relative, int bytes)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    private string Id(string rule) => ScanCandidate.PublicId(_snapshot.ScanId, rule);

    private string Saved(string content, Encoding? encoding = null)
    {
        var path = Path.Combine(_root.FullName, "plan.json");
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private PlanFileResult Open(string path, string user = "tester") => PlanFile.Open(path, _store, Rules, user);

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")] // What Windows PowerShell writes for "pcctl plan ... > plan.json".
    public void What_pcctl_printed_opens_with_the_same_contents(string encoding)
    {
        var result = Open(Saved(_printed, Encoding.GetEncoding(encoding)));

        Assert.Equal(PlanFileProblem.None, result.Problem);
        Assert.Equal(_snapshot.ScanId, result.Plan!.ScanId);
        Assert.Equal(8 << 20, result.Plan.ExactBytes);
        Assert.Equal(["dev.npm.cache", "windows.temp"], result.Plan.Entries.Select(e => e.Id).Order());
    }

    [Fact]
    public void Sizes_written_in_the_file_are_not_believed()
    {
        var edited = _printed.Replace($"\"expectedBytes\": {8 << 20}", "\"expectedBytes\": 999999999999");
        Assert.NotEqual(_printed, edited);

        Assert.Equal(8 << 20, Open(Saved(edited)).Plan!.ExactBytes);
    }

    [Fact]
    public void An_id_that_is_not_in_the_scan_opens_nothing()
    {
        var result = Open(Saved(_printed.Replace(Id("dev.npm.cache"), "c-0000000000")));

        Assert.Equal(PlanFileProblem.Mismatch, result.Problem);
        Assert.Null(result.Plan);
    }

    [Fact]
    public void Another_rules_version_or_an_unknown_scan_opens_nothing()
    {
        var version = $"\"rulesVersion\": \"{ScanRules.Version}\"";
        Assert.Equal(PlanFileProblem.Mismatch, Open(Saved(_printed.Replace(version, "\"rulesVersion\": \"0\""))).Problem);
        Assert.Equal(PlanFileProblem.ScanGone,
            Open(Saved(_printed.Replace(_snapshot.ScanId.ToString(), Guid.NewGuid().ToString()))).Problem);
        Assert.Equal(PlanFileProblem.ScanGone, Open(Saved(_printed), user: "someone else").Problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"schemaVersion":"1","kind":"plan"}""")]
    [InlineData("""{"schemaVersion":1,"kind":"scan","scanId":"00000000-0000-0000-0000-000000000000","rulesVersion":"1","candidateIds":[]}""")]
    [InlineData("""{"schemaVersion":1,"kind":"plan","scanId":"00000000-0000-0000-0000-000000000000","rulesVersion":"1","candidateIds":[1]}""")]
    public void Anything_else_is_not_a_plan(string content)
    {
        Assert.Equal(PlanFileProblem.NotAPlan, Open(Saved(content)).Problem);
    }

    [Fact]
    public void A_missing_oversized_or_odd_path_is_not_a_plan()
    {
        Assert.Equal(PlanFileProblem.NotAPlan, Open(Path.Combine(_root.FullName, "nothing.json")).Problem);
        Assert.Equal(PlanFileProblem.NotAPlan, Open(_root.FullName).Problem);
        Assert.Equal(PlanFileProblem.NotAPlan, Open("").Problem);
        Assert.Equal(PlanFileProblem.NotAPlan, Open(Saved(_printed + new string(' ', PlanFile.MaxBytes))).Problem);
    }

    // Both files can be edited by anyone. Whatever is in them, opening must not throw, and a plan
    // that does come out may only contain what the scan really found.
    [Fact]
    public void Randomly_damaged_files_never_throw_or_add_anything()
    {
        var scanFile = Directory.GetFiles(Path.Combine(_root.FullName, "scans"), "*.json").Single();
        var scan = File.ReadAllText(scanFile);
        var plan = Saved(_printed);
        var found = _snapshot.Candidates.Select(c => c.Rule.Id).ToHashSet();
        string[] bits = ["null", "0", "-1", "\"\"", "{}", "[]", "true", "9999999999999999999", "\"a\\u0000b\"", "{", "}", "]", ",", ":", "\""];

        // A fixed seed: a failure can be run again.
        var random = new Random(20261226);
        string Damage(string text)
        {
            for (var change = random.Next(1, 4); change > 0; change--)
            {
                var values = System.Text.RegularExpressions.Regex.Matches(text, "\"[^\"\\\\]*\"|-?\\d+|true|false|null");
                if (random.Next(2) == 0 && values.Count > 0)
                {
                    var value = values[random.Next(values.Count)];
                    text = text[..value.Index] + bits[random.Next(bits.Length)] + text[(value.Index + value.Length)..];
                }
                else if (text.Length > 1)
                {
                    var at = random.Next(text.Length - 1);
                    text = text[..at] + bits[random.Next(bits.Length)] + text[(at + random.Next(1, Math.Min(40, text.Length - at)))..];
                }
            }

            return text;
        }

        var outcomes = new HashSet<PlanFileProblem>();
        for (var round = 0; round < 1500; round++)
        {
            // First the scan is damaged and the plan is whole, then the other way round.
            var damageScan = round < 750;
            if (round == 750)
            {
                File.WriteAllText(scanFile, scan);
            }

            File.WriteAllText(damageScan ? scanFile : plan, Damage(damageScan ? scan : _printed));

            var result = Open(plan);
            outcomes.Add(result.Problem);

            Assert.Equal(result.Problem == PlanFileProblem.None, result.Plan is not null);
            Assert.All(result.Plan?.Entries ?? [], e => Assert.Contains(e.Id, found));
        }

        // The damage has to reach every way out, or this is testing only the parser.
        Assert.Superset(
            new HashSet<PlanFileProblem> { PlanFileProblem.None, PlanFileProblem.NotAPlan, PlanFileProblem.ScanGone, PlanFileProblem.Mismatch },
            outcomes);
    }

    [Fact]
    public void Old_scans_go_without_another_scan_being_made()
    {
        var scanFile = Directory.GetFiles(Path.Combine(_root.FullName, "scans"), "*.json").Single();
        File.SetLastWriteTimeUtc(scanFile, DateTime.UtcNow - SnapshotStore.Keep - TimeSpan.FromHours(1));

        _store.Prune();
        new SnapshotStore(Path.Combine(_root.FullName, "never made"), TimeProvider.System, _ => null).Prune();

        Assert.False(File.Exists(scanFile));
    }

    [Fact]
    public async Task Opening_a_plan_only_previews_it()
    {
        var overlay = new OverlayViewModel();
        var plans = new PlansViewModel(overlay, path => Open(path));

        await plans.OpenFileAsync(Saved("not json"));
        Assert.False(overlay.IsOpen);
        Assert.NotEqual("", plans.FileMessage);

        await plans.OpenFileAsync(Saved(_printed));
        Assert.True(overlay.IsPreview);
        Assert.False(overlay.HasWarning);
        Assert.False(overlay.IsConfirm);
        Assert.Equal("", plans.FileMessage);
        Assert.Equal(2, overlay.Lines.Count);
    }

    [Theory]
    [InlineData(ScanStatus.Partial)]
    [InlineData(ScanStatus.Cancelled)]
    public async Task A_plan_from_an_incomplete_scan_says_so(ScanStatus status)
    {
        _store.Save(_snapshot with { Status = status });
        var overlay = new OverlayViewModel();

        await new PlansViewModel(overlay, path => Open(path)).OpenFileAsync(Saved(_printed));

        Assert.True(overlay.IsPreview);
        Assert.True(overlay.HasWarning);
    }

    [Fact]
    public async Task A_dialog_opened_while_the_file_was_read_is_not_replaced()
    {
        var overlay = new OverlayViewModel();
        var waiting = Planner.Build(SampleCatalog.Candidates);
        var plans = new PlansViewModel(overlay, path =>
        {
            overlay.Request(waiting);
            return Open(path);
        });

        await plans.OpenFileAsync(Saved(_printed));

        Assert.True(overlay.IsConfirm);
        Assert.False(overlay.IsPreview);
        Assert.NotEqual("", plans.FileMessage);
        Assert.False(plans.IsReading);
    }
}
