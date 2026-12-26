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
        _store = new(Path.Combine(_root.FullName, "scans"), TimeProvider.System);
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

    [Fact]
    public void Opening_a_plan_only_previews_it()
    {
        var overlay = new OverlayViewModel();
        var plans = new PlansViewModel(overlay, path => Open(path));

        plans.OpenFile(Saved("not json"));
        Assert.False(overlay.IsOpen);
        Assert.NotEqual("", plans.FileMessage);

        plans.OpenFile(Saved(_printed));
        Assert.True(overlay.IsPreview);
        Assert.False(overlay.IsConfirm);
        Assert.Equal("", plans.FileMessage);
        Assert.Equal(2, overlay.Lines.Count);
    }
}
