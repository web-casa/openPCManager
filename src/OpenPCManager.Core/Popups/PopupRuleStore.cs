using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Popups;

/// <summary>Persists user-approved popup blocking rules, dropping invalid or protected entries on load.</summary>
public sealed class PopupRuleStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "popup-rules.json");

    public IReadOnlyList<PopupBlockRule> Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            var raw = JsonSerializer.Deserialize<List<PopupBlockRule>>(File.ReadAllText(path), Options);
            if (raw is null)
            {
                return [];
            }

            return raw
                .Where(IsSafeRule)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public bool Save(IReadOnlyList<PopupBlockRule> rules)
    {
        string? temp = null;
        var moved = false;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(dir);
            var safe = rules.Where(IsSafeRule).ToList();
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            temp = tempPath;
            File.WriteAllText(tempPath, JsonSerializer.Serialize(safe, Options));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    moved = true;
                    return true;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (!moved && temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static bool IsSafeRule(PopupBlockRule? rule) =>
        rule is not null
        && PopupPolicy.IsValidRuleId(rule.Id)
        && !string.IsNullOrWhiteSpace(rule.ImageName)
        && !string.IsNullOrWhiteSpace(rule.ExecutablePath)
        && Path.IsPathFullyQualified(rule.ExecutablePath)
        && !PopupPolicy.IsProtectedRuleTarget(rule.ImageName, rule.ExecutablePath, rule.WindowClass);
}
