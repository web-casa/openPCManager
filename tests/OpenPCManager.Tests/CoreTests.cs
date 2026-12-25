using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenPCManager.Core;
using Xunit;

namespace OpenPCManager.Tests;

public sealed class CoreTests
{
    // Something else reading the file for a moment must not lose the user's choice.
    [Fact]
    public void Saving_waits_for_a_reader_to_let_go_of_the_file()
    {
        var folder = Directory.CreateTempSubdirectory("openpcmanager-test-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var store = new SettingsStore(path);
            Assert.True(store.Save(new AppSettings { Shell = ShellMode.Classic }));

            var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = new Thread(() =>
            {
                Thread.Sleep(150);
                reader.Dispose();
            });
            release.Start();
            var saved = store.Save(new AppSettings { Shell = ShellMode.Simple });
            release.Join();

            Assert.True(saved);
            Assert.Equal(ShellMode.Simple, store.Load().Shell);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Saving_reports_failure_when_the_file_stays_locked()
    {
        var folder = Directory.CreateTempSubdirectory("openpcmanager-test-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var store = new SettingsStore(path);
            Assert.True(store.Save(new AppSettings()));
            using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            Assert.False(store.Save(new AppSettings { Shell = ShellMode.Simple }));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Score_is_100_minus_the_visible_deductions()
    {
        var sample = HealthSnapshot.Sample;

        Assert.Equal(82, sample.Score);
        Assert.Equal(100 - sample.Issues.Sum(i => i.Deduction), sample.Score);
    }

    [Fact]
    public void Disk_segments_add_up_to_the_total()
    {
        var s = HealthSnapshot.Sample;

        Assert.Equal(s.DiskTotalGb, s.OtherUsedGb + s.NeedsReviewGb + s.CleanableGb + s.DiskFreeGb, 6);
    }

    [Fact]
    public void Settings_round_trip()
    {
        var folder = Directory.CreateTempSubdirectory("openpcmanager-test-");
        try
        {
            var store = new SettingsStore(Path.Combine(folder.FullName, "sub", "settings.json"));
            Assert.Null(store.Load().Shell);

            Assert.True(store.Save(new AppSettings { Shell = ShellMode.Classic, Theme = AppTheme.Dark, Language = "en", Effects = false }));
            var loaded = store.Load();
            Assert.False(loaded.Effects);
            Assert.True(new AppSettings().Effects);

            Assert.Equal(ShellMode.Classic, loaded.Shell);
            Assert.Equal(AppTheme.Dark, loaded.Theme);
            Assert.Equal("en", loaded.Language);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Corrupt_settings_fall_back_to_defaults()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "{ not json");

            Assert.Null(new SettingsStore(file).Load().Shell);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Pseudo_text_is_at_least_40_percent_longer()
    {
        const string text = "Show cleanable items";

        Assert.True(PseudoText.Expand(text).Length >= text.Length * 1.4);
    }

    [Fact]
    public void Values_this_version_does_not_know_are_dropped_and_the_rest_kept()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{ "Shell": 99, "Theme": "Dark", "Language": "!!!", "LargeText": true }""");

            var loaded = new SettingsStore(file).Load();

            Assert.Null(loaded.Shell);
            Assert.Null(loaded.Language);
            Assert.Equal(AppTheme.Dark, loaded.Theme);
            Assert.True(loaded.LargeText);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Every_language_has_the_same_keys_and_placeholders()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "resx");
        var english = Read(Path.Combine(folder, "Strings.resx"));
        var translations = Directory.GetFiles(folder, "Strings.*.resx");

        Assert.NotEmpty(translations);
        foreach (var file in translations)
        {
            var translated = Read(file);
            Assert.Equal(english.Keys.Order(), translated.Keys.Order());
            foreach (var (key, value) in english)
            {
                Assert.False(string.IsNullOrWhiteSpace(translated[key]), key);
                Assert.Equal(Placeholders(value), Placeholders(translated[key]));
            }
        }
    }

    private static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);

    private static string[] Placeholders(string text) =>
        Regex.Matches(text, @"\{\d[^}]*\}").Select(m => m.Value).Order().ToArray();
}
