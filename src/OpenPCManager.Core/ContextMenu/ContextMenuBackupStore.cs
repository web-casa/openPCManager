using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Clean;

namespace OpenPCManager.Core.ContextMenu;

/// <summary>
/// Persists prior <c>LegacyDisable</c> state before disabling a context-menu verb so re-enabling
/// restores the exact prior Windows registry state.
/// </summary>
public sealed class ContextMenuBackupStore(
    string folder, IFileRestorer? verifier = null, Action<string>? restrictDirectory = null, CleanScope? scope = null)
{
    private const string MarkerFileName = ".openpcmanager-contextmenu-backups";
    private static readonly byte[] MarkerBytes = "openpcmanager-contextmenu-backups-v1"u8.ToArray();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public bool SaveOriginalIfAbsent(ContextMenuBackupRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!ContextMenuPolicy.IsValidId(record.Id))
        {
            throw new ArgumentException("Invalid context-menu ID.", nameof(record));
        }

        if (scope is not null && !scope.Contains(folder))
        {
            throw new IOException("Context-menu backup directory is outside the allowed scope.");
        }

        using var pin = EnsureOwnedFolder();
        var path = PathOf(record.Id);
        if (scope is not null && !scope.Contains(path))
        {
            throw new IOException("Context-menu backup file is outside the allowed scope.");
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

    public ContextMenuBackupRecord? Load(string id)
    {
        if (!ContextMenuPolicy.IsValidId(id))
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

            var record = JsonSerializer.Deserialize<ContextMenuBackupRecord>(bytes, Options);
            return record is not null && string.Equals(record.Id, id, StringComparison.Ordinal)
                ? record
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public bool HasBackup(string id) => Load(id) is not null;

    public HashSet<string> ListBackupIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var pin = PinForRead(out var missing);
            if (missing || !Directory.Exists(folder))
            {
                return ids;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (ContextMenuPolicy.IsValidId(id))
                {
                    ids.Add(id);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return ids;
    }

    public void Delete(string id)
    {
        if (!ContextMenuPolicy.IsValidId(id))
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
                    ?? throw new IOException("Context-menu backup directory is unsafe or outside the allowed scope.");
            }

            if (Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0 }).Any())
            {
                existingPin.Dispose();
                throw new IOException("Context-menu backup directory already exists and is not owned by openPCManager.");
            }

            existingPin.Dispose();
        }
        else if (!missing)
        {
            throw new IOException("Context-menu backup directory is unsafe or outside the allowed scope.");
        }

        restrictDirectory?.Invoke(folder);
        var pin = verifier.PinVerifiedDirectory(folder, scope, out _)
            ?? throw new IOException("Context-menu backup directory is unsafe or outside the allowed scope.");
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

            throw new IOException("Context-menu backup directory is unsafe or outside the allowed scope.");
        }

        var marker = verifier.ReadVerifiedFile(Path.Combine(folder, MarkerFileName), scope, 64);
        if (marker is null || !marker.AsSpan().SequenceEqual(MarkerBytes))
        {
            pin.Dispose();
            throw new IOException("Context-menu backup directory is not owned by openPCManager.");
        }

        return pin;
    }
}
