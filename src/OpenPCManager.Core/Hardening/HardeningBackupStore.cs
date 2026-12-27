using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Clean;

namespace OpenPCManager.Core.Hardening;

/// <summary>
/// Persists exact original values for home-PC hardening items before applying changes so each
/// toggle can be restored cleanly (including removing values that did not exist before).
/// </summary>
public sealed class HardeningBackupStore(
    string folder, IFileRestorer? verifier = null, Action<string>? restrictDirectory = null, CleanScope? scope = null)
{
    private const string MarkerFileName = ".openpcmanager-hardening-backups";
    private static readonly byte[] MarkerBytes = "openpcmanager-hardening-backups-v1"u8.ToArray();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public bool SaveOriginalIfAbsent(HardeningBackupRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!HardeningCatalog.IsValidId(record.Id))
        {
            throw new ArgumentException("Invalid hardening item ID.", nameof(record));
        }

        if (scope is not null && !scope.Contains(folder))
        {
            throw new IOException("Hardening backup directory is outside the allowed scope.");
        }

        using var pin = EnsureOwnedFolder();
        var path = PathOf(record.Id);
        if (scope is not null && !scope.Contains(path))
        {
            throw new IOException("Hardening backup file is outside the allowed scope.");
        }

        if (File.Exists(path))
        {
            return false;
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(record, Options);
        if (verifier is not null)
        {
            verifier.WriteVerifiedNewFile(path, json, scope);
        }
        else
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            stream.Write(json);
            stream.Flush(flushToDisk: true);
        }

        return true;
    }

    public HardeningBackupRecord? Load(string id)
    {
        if (!HardeningCatalog.IsValidId(id))
        {
            return null;
        }

        try
        {
            using var pin = PinForRead(out var missing);
            if (missing)
            {
                return null;
            }

            var path = PathOf(id);
            if (!File.Exists(path))
            {
                return null;
            }

            var bytes = verifier is not null
                ? verifier.ReadVerifiedFile(path, scope, 64 * 1024)
                : File.ReadAllBytes(path);
            if (bytes is null)
            {
                return null;
            }

            var record = JsonSerializer.Deserialize<HardeningBackupRecord>(bytes, Options);
            return record is not null && string.Equals(record.Id, id, StringComparison.Ordinal)
                ? record
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public IReadOnlyList<HardeningBackupRecord> LoadAll()
    {
        try
        {
            using var pin = PinForRead(out var missing);
            if (missing || !Directory.Exists(folder))
            {
                return [];
            }

            var list = new List<HardeningBackupRecord>();
            foreach (var def in HardeningCatalog.All)
            {
                if (Load(def.Id) is { } record)
                {
                    list.Add(record);
                }
            }

            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void Delete(string id)
    {
        if (!HardeningCatalog.IsValidId(id))
        {
            return;
        }

        try
        {
            using var pin = PinForRead(out var missing);
            if (missing)
            {
                return;
            }

            var path = PathOf(id);
            if (scope is not null && !scope.Contains(path))
            {
                return;
            }

            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string PathOf(string id) => Path.Combine(folder, id + ".json");

    private IDisposable? EnsureOwnedFolder()
    {
        if (verifier is null)
        {
            Directory.CreateDirectory(folder);
            return null;
        }

        var existingPin = verifier.PinVerifiedDirectory(folder, scope, out var missing);
        var markerPath = Path.Combine(folder, MarkerFileName);
        if (existingPin is not null)
        {
            var marker = verifier.ReadVerifiedFile(markerPath, scope, 64);
            if (marker is not null && marker.AsSpan().SequenceEqual(MarkerBytes))
            {
                existingPin.Dispose();
                restrictDirectory?.Invoke(folder);
                return verifier.PinVerifiedDirectory(folder, scope, out _)
                    ?? throw new IOException("Hardening backup directory is unsafe or outside the allowed scope.");
            }

            if (Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0 }).Any())
            {
                existingPin.Dispose();
                throw new IOException("Hardening backup directory already exists and is not owned by openPCManager.");
            }

            existingPin.Dispose();
        }
        else if (!missing)
        {
            throw new IOException("Hardening backup directory is unsafe or outside the allowed scope.");
        }

        restrictDirectory?.Invoke(folder);
        var pin = verifier.PinVerifiedDirectory(folder, scope, out _)
            ?? throw new IOException("Hardening backup directory is unsafe or outside the allowed scope.");
        try
        {
            if (!File.Exists(markerPath))
            {
                verifier.WriteVerifiedNewFile(markerPath, MarkerBytes, scope);
            }

            return pin;
        }
        catch
        {
            pin.Dispose();
            throw;
        }
    }

    private IDisposable? PinForRead(out bool missing)
    {
        missing = false;
        if (verifier is null)
        {
            missing = !Directory.Exists(folder);
            return null;
        }

        var pin = verifier.PinVerifiedDirectory(folder, scope, out missing);
        if (pin is null)
        {
            if (missing)
            {
                return null;
            }

            throw new IOException("Hardening backup directory is unsafe or outside the allowed scope.");
        }

        var marker = verifier.ReadVerifiedFile(Path.Combine(folder, MarkerFileName), scope, 64);
        if (marker is null || !marker.AsSpan().SequenceEqual(MarkerBytes))
        {
            pin.Dispose();
            throw new IOException("Hardening backup directory is not owned by openPCManager.");
        }

        return pin;
    }
}
