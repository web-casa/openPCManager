using System.Text.Json;
using OpenPCManager.Cli;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
using OpenPCManager.Windows;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class CliTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("openpcmanager-cli-");
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    private static readonly ScanRule[] Rules =
    [
        new("low", Risk.Low, false, @"%Home%\low"),
        new("review", Risk.Review, true, @"%Home%\review"),
    ];

    public CliTests()
    {
        Write(@"low\Mallory-notes.tmp", 100);
        Write(@"review\big.bin", 500);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Write(string relative, int bytes)
    {
        var path = Path.Combine(_root.FullName, "home", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    private CliRunner Runner(string user = "S-1-test") => new(
        new Scanner(new FileReader(), t => t == "%Home%" ? Path.Combine(_root.FullName, "home") : null, TimeProvider.System),
        new SnapshotStore(Path.Combine(_root.FullName, "scans"), TimeProvider.System),
        Rules, user, "Mallory", _out, _error);

    private (int Code, JsonElement Json, string Text) Run(params string[] args)
    {
        _out.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        var code = Runner().Run(args, TestContext.Current.CancellationToken);
        var text = _out.ToString();
        return (code, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), text + _error);
    }

    private static string IdOf(JsonElement scan, string rule) =>
        scan.GetProperty("candidates").EnumerateArray().Single(c => c.GetProperty("ruleId").GetString() == rule).GetProperty("id").GetString()!;

    [Fact]
    public void Scan_inspect_and_plan_agree_and_show_no_user_or_full_path()
    {
        var scan = Run("scan");
        Assert.Equal(CliRunner.Ok, scan.Code);
        Assert.Equal(1, scan.Json.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(600, scan.Json.GetProperty("bytes").GetInt64());
        var id = scan.Json.GetProperty("scanId").GetString()!;

        var inspect = Run("clean", "inspect", "--scan-id", id, "--candidate-id", IdOf(scan.Json, "low"));
        var withPaths = Run("clean", "inspect", "--scan-id", id, "--candidate-id", IdOf(scan.Json, "low"), "--paths");
        var plan = Run("plan", "--scan-id", id, "--free-gb", "1");

        Assert.Equal(JsonValueKind.Null, inspect.Json.GetProperty("files")[0].GetProperty("path").ValueKind);
        Assert.Equal(@"%Home%\low\<user>-notes.tmp", withPaths.Json.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal(100, plan.Json.GetProperty("expectedBytes").GetInt64());
        Assert.Equal((1L << 30) - 100, plan.Json.GetProperty("shortfallBytes").GetInt64());
        Assert.Equal(IdOf(scan.Json, "low"), Assert.Single(plan.Json.GetProperty("candidateIds").EnumerateArray()).GetString());
        Assert.All(new[] { scan.Text, inspect.Text, withPaths.Text, plan.Text }, text =>
        {
            Assert.DoesNotContain("Mallory", text);
            Assert.DoesNotContain(_root.Name, text);
        });
    }

    // Keeps docs/schema honest: every output has exactly the properties the schema names.
    [Fact]
    public void The_output_matches_the_published_schema()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "pcctl.schema.json")));
        var scan = Run("scan").Json;
        var id = scan.GetProperty("scanId").GetString()!;
        var candidate = Run("clean", "inspect", "--scan-id", id, "--candidate-id", IdOf(scan, "low")).Json;
        var plan = Run("plan", "--scan-id", id).Json;

        void Same(string definition, JsonElement value) => Assert.Equal(
            schema.RootElement.GetProperty("$defs").GetProperty(definition).GetProperty("required")
                .EnumerateArray().Select(p => p.GetString()).Order(),
            value.EnumerateObject().Select(p => p.Name).Order());

        Same("scan", scan);
        Same("summary", scan.GetProperty("candidates")[0]);
        Same("candidate", candidate);
        Same("plan", plan);
    }

    [Fact]
    public void Review_items_join_a_plan_only_by_name_and_never_offline()
    {
        var scan = Run("scan").Json;
        var id = scan.GetProperty("scanId").GetString()!;
        var review = IdOf(scan, "review");

        var named = Run("plan", "--scan-id", id, "--include", review);
        var offline = Run("plan", "--scan-id", id, "--include", review, "--offline");

        Assert.Equal(600, named.Json.GetProperty("expectedBytes").GetInt64());
        Assert.Equal(CliRunner.BadArguments, offline.Code);
    }

    [Theory]
    [InlineData]
    [InlineData("clean", "run")]
    [InlineData("approve")]
    [InlineData("scan", "--force")]
    [InlineData("plan", "--scan-id")]
    [InlineData("plan", "--scan-id", "not-a-scan")]
    [InlineData("plan", "--scan-id", "x", "--free-gb", "-1")]
    public void Unknown_or_broken_arguments_run_nothing(params string[] args)
    {
        var result = Run(args);

        Assert.Equal(CliRunner.BadArguments, result.Code);
        Assert.Equal(default, result.Json);
        Assert.False(Directory.Exists(Path.Combine(_root.FullName, "scans")));
    }

    [Fact]
    public void Another_users_scan_is_not_used()
    {
        var id = Run("scan").Json.GetProperty("scanId").GetString()!;

        Assert.Equal(CliRunner.BadArguments, Runner("S-1-other").Run(["plan", "--scan-id", id], TestContext.Current.CancellationToken));
    }
}
