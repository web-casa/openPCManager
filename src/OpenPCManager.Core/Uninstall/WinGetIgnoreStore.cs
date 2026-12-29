using System.Text;
using System.Text.Json;

namespace OpenPCManager.Core.Uninstall;

public sealed record IgnoredWinGetUpdate(
    string PackageId,
    string IgnoredVersion,
    DateTimeOffset IgnoredAtUtc);

/// <summary>
/// Persists user-ignored (PackageId, AvailableVersion) pairs with reparse-point guards,
/// bounded count, and atomic read-back verification before replacing the store file.
/// </summary>
public sealed class WinGetIgnoreStore(string filePath)
{
    public const int MaxEntries = 500;
    public const long MaxFileBytes = 512 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string FilePath { get; } = filePath;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "ignored-winget-updates.json");

    public IReadOnlyList<IgnoredWinGetUpdate> Load()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrEmpty(dir) || IsReparsePoint(dir) || IsReparsePoint(FilePath) || !File.Exists(FilePath))
            {
                return [];
            }

            var info = new FileInfo(FilePath);
            if (info.Length <= 0 || info.Length > MaxFileBytes)
            {
                return [];
            }

            var parsed = JsonSerializer.Deserialize<List<IgnoredWinGetUpdate>>(File.ReadAllText(FilePath, Encoding.UTF8), JsonOptions);
            return parsed?
                .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.PackageId) && !string.IsNullOrWhiteSpace(e.IgnoredVersion))
                .Take(MaxEntries)
                .ToList() ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public bool IsIgnored(string packageId, string version) =>
        Load().Any(e =>
            string.Equals(e.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.IgnoredVersion, version, StringComparison.OrdinalIgnoreCase));

    public bool Add(string packageId, string version)
    {
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var id = packageId.Trim();
        var ver = version.Trim();
        return WithStoreLock(() =>
        {
            var list = Load()
                .Where(e => !(string.Equals(e.PackageId, id, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.IgnoredVersion, ver, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            list.Insert(0, new IgnoredWinGetUpdate(id, ver, DateTimeOffset.UtcNow));
            return Save(list.Take(MaxEntries).ToList());
        });
    }

    public bool Clear() => WithStoreLock(() => Save([]));

    private readonly Lock _gate = new();
    private const string MutexName = @"Local\OpenPCManager.WinGetIgnoreStore";

    private bool WithStoreLock(Func<bool> action)
    {
        lock (_gate)
        {
            Mutex? mutex = null;
            var acquired = false;
            try
            {
                mutex = new Mutex(false, MutexName);
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(2));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                return acquired && action();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                return false;
            }
            finally
            {
                if (acquired && mutex is not null)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }

                mutex?.Dispose();
            }
        }
    }

    private bool Save(List<IgnoredWinGetUpdate> items)
    {
        string? tmp = null;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrEmpty(dir) || (Directory.Exists(dir) && IsReparsePoint(dir)) || (File.Exists(FilePath) && IsReparsePoint(FilePath)))
            {
                return false;
            }

            Directory.CreateDirectory(dir);
            if (IsReparsePoint(dir))
            {
                return false;
            }

            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(items, JsonOptions));
            if (bytes.Length > MaxFileBytes)
            {
                return false;
            }

            tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);

            var check = JsonSerializer.Deserialize<List<IgnoredWinGetUpdate>>(File.ReadAllText(tmp, Encoding.UTF8), JsonOptions);
            if (check is null || check.Count != items.Count)
            {
                return false;
            }

            File.Move(tmp, FilePath, overwrite: true);
            tmp = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
        finally
        {
            if (tmp is not null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}
