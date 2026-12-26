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
        new SnapshotStore(Path.Combine(_root.FullName, "scans"), TimeProvider.System, t => t == "%Home%" ? Path.Combine(_root.FullName, "home") : null),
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
    public void Inspecting_an_incomplete_scan_says_so_too()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(CliRunner.Ok, Run("scan").Code);
        _out.GetStringBuilder().Clear();
        Assert.Equal(CliRunner.Partial, Runner().Run(["scan"], cancelled.Token));
        var scan = JsonDocument.Parse(_out.ToString()).RootElement;
        Assert.Equal("cancelled", scan.GetProperty("status").GetString());

        // A cancelled scan has no candidates, so mark a complete one as partial instead.
        var complete = Run("scan").Json;
        var id = complete.GetProperty("scanId").GetString()!;
        Edit(id, text => text.Replace("\"Status\":\"Complete\"", "\"Status\":\"Partial\""));
        var inspect = Run("clean", "inspect", "--scan-id", id, "--candidate-id", IdOf(complete, "low"));

        Assert.Equal(CliRunner.Partial, inspect.Code);
        Assert.Equal("partial", inspect.Json.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("\"Risk\":\"Review\"", "\"Risk\":\"Low\"")]
    [InlineData("\"Candidates\":[", "\"Candidates\":null,\"Ignored\":[")]
    [InlineData("\"Files\":[", "\"Files\":null,\"Ignored\":[")]
    [InlineData("\"Id\":\"review\"", "\"Id\":\"low\"")]
    public void An_edited_scan_file_is_not_used(string from, string to)
    {
        var id = Run("scan").Json.GetProperty("scanId").GetString()!;
        Edit(id, text =>
        {
            Assert.Contains(from, text);
            return text.Replace(from, to);
        });

        var plan = Run("plan", "--scan-id", id);

        Assert.Equal(CliRunner.BadArguments, plan.Code);
        Assert.Equal(default, plan.Json);
    }

    // A user called "App" or "Home" must not eat into the folder token.
    [Fact]
    public void The_user_name_is_blanked_below_the_token_only()
    {
        var runner = new CliRunner(
            new Scanner(new FileReader(), t => t == "%Home%" ? Path.Combine(_root.FullName, "home") : null, TimeProvider.System),
            new SnapshotStore(Path.Combine(_root.FullName, "scans"), TimeProvider.System, t => t == "%Home%" ? Path.Combine(_root.FullName, "home") : null),
            Rules, "S-1-test", "o", _out, _error);
        var scan = Run("scan").Json;
        _out.GetStringBuilder().Clear();

        runner.Run(["clean", "inspect", "--scan-id", scan.GetProperty("scanId").GetString()!, "--candidate-id", IdOf(scan, "low"), "--paths"],
            TestContext.Current.CancellationToken);

        var path = JsonDocument.Parse(_out.ToString()).RootElement.GetProperty("files")[0].GetProperty("path").GetString();
        Assert.Equal(@"%Home%\low\Mall<user>ry-n<user>tes.tmp", path);
    }

    [Fact]
    public void Old_scans_and_half_written_ones_are_removed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root.FullName, "scans")).FullName;
        var old = new[] { $"{Guid.NewGuid():N}.json", $"{Guid.NewGuid():N}.json.tmp", "notes.json" }
            .Select(n => Path.Combine(folder, n)).ToArray();
        foreach (var file in old)
        {
            File.WriteAllText(file, "{}");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - SnapshotStore.Keep - TimeSpan.FromHours(1));
        }

        Run("scan");

        Assert.Equal([false, false, true], old.Select(File.Exists));
    }

    private void Edit(string scanId, Func<string, string> change)
    {
        var file = Path.Combine(_root.FullName, "scans", Guid.Parse(scanId).ToString("N") + ".json");
        File.WriteAllText(file, change(File.ReadAllText(file)));
    }

    [Fact]
    public void Another_users_scan_is_not_used()
    {
        var id = Run("scan").Json.GetProperty("scanId").GetString()!;

        Assert.Equal(CliRunner.BadArguments, Runner("S-1-other").Run(["plan", "--scan-id", id], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Error_messages_never_contain_the_user_name_or_full_path()
    {
        var home = Path.Combine(_root.FullName, "Mallory-home");
        var scans = Path.Combine(_root.FullName, "Mallory-scans");
        Write(@"..\Mallory-home\low\file.tmp", 12);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        CliRunner Make(string storePath) => new(
            new Scanner(new FileReader(), t => t == "%Home%" ? home : null, TimeProvider.System),
            new SnapshotStore(storePath, TimeProvider.System, t => t == "%Home%" ? home : null),
            Rules, "S-1-test", "Mallory", stdout, stderr);

        var runner = Make(scans);
        Assert.Equal(CliRunner.Ok, runner.Run(["scan"], TestContext.Current.CancellationToken));
        var scanId = JsonDocument.Parse(stdout.ToString()).RootElement.GetProperty("scanId").GetString()!;

        void AssertCleanError(CliRunner target, int expectedCode, params string[] args)
        {
            stdout.GetStringBuilder().Clear();
            stderr.GetStringBuilder().Clear();
            var code = target.Run(args, TestContext.Current.CancellationToken);
            Assert.Equal(expectedCode, code);
            Assert.Equal("", stdout.ToString());
            var message = stderr.ToString();
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.DoesNotContain("Mallory", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(_root.Name, message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(_root.FullName, message, StringComparison.OrdinalIgnoreCase);
        }

        AssertCleanError(runner, CliRunner.BadArguments);
        AssertCleanError(runner, CliRunner.BadArguments, "scan", "--bad");
        AssertCleanError(runner, CliRunner.BadArguments, "plan", "--scan-id", Guid.NewGuid().ToString());
        AssertCleanError(runner, CliRunner.BadArguments, "clean", "inspect", "--scan-id", scanId, "--candidate-id", "c-0000000000");

        var blocked = Path.Combine(_root.FullName, "Mallory-blocked");
        File.WriteAllText(blocked, "x");
        AssertCleanError(Make(blocked), CliRunner.Failed, "scan");
    }
}
