using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Scan;

/// <summary>Keeps recent scans in a folder of the app's own, for a week.</summary>
public sealed class SnapshotStore(string folder, TimeProvider clock)
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openPCManager", "scans");

    public void Save(ScanSnapshot snapshot)
    {
        Directory.CreateDirectory(folder);
        Prune();
        var target = PathOf(snapshot.ScanId);
        File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(snapshot, Options));
        File.Move(target + ".tmp", target, overwrite: true);
    }

    /// <summary>Null when there is no such scan, it is too old or the file cannot be understood.</summary>
    public ScanSnapshot? Load(Guid scanId)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<ScanSnapshot>(File.ReadAllText(PathOf(scanId)), Options);
            return snapshot is not null && snapshot.ScanId == scanId && clock.GetUtcNow() - snapshot.StartedAt <= Keep
                ? snapshot
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Only files this class wrote: a scan id as the name.
    private void Prune()
    {
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _)
                && clock.GetUtcNow().UtcDateTime - file.LastWriteTimeUtc > Keep)
            {
                file.Delete();
            }
        }
    }

    private string PathOf(Guid scanId) => Path.Combine(folder, scanId.ToString("N") + ".json");
}
