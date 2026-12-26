using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPCManager.Core.Clean;

namespace OpenPCManager.Core.Helper;

public sealed record DefenderPuaBackupRecord(ProtectionMode OriginalMode, DateTimeOffset RecordedAt);

/// <summary>
/// Persists the exact original Microsoft Defender PUA Protection mode before changing it so
/// restoring returns to the user's real prior setting (<c>Off</c> or <c>Audit</c>).
/// </summary>
public sealed class DefenderPuaBackupStore(
    string folder, IFileRestorer? verifier = null, Action<string>? restrictDirectory = null, CleanScope? scope = null)
{
    private const string MarkerFileName = ".openpcmanager-pua-backup";
    private const string BackupFileName = "pua-original.json";
    private static readonly byte[] MarkerBytes = "openpcmanager-pua-backup-v1"u8.ToArray();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    /// <summary>Saves the original mode if no backup already exists. Returns true when a new file was written.</summary>
    public bool SaveOriginalIfAbsent(DefenderPuaBackupRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!Enum.IsDefined(record.OriginalMode))
        {
            throw new ArgumentException("Invalid Defender PUA mode.", nameof(record));
        }

        if (scope is not null && !scope.Contains(folder))
        {
            throw new IOException("PUA backup directory is outside the allowed scope.");
        }

        using var pin = EnsureOwnedFolder();
        var path = Path.Combine(folder, BackupFileName);
        if (scope is not null && !scope.Contains(path))
        {
            throw new IOException("PUA backup file is outside the allowed scope.");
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

    public DefenderPuaBackupRecord? Load()
    {
        using var pin = PinForRead(out var missing);
        if (missing)
        {
            return null;
        }

        var path = Path.Combine(folder, BackupFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var bytes = verifier is not null
                ? verifier.ReadVerifiedFile(path, scope, 4096)
                : File.ReadAllBytes(path);
            if (bytes is null)
            {
                return null;
            }

            var record = JsonSerializer.Deserialize<DefenderPuaBackupRecord>(bytes, Options);
            return record is not null && Enum.IsDefined(record.OriginalMode) ? record : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Delete()
    {
        using var pin = PinForRead(out var missing);
        if (missing)
        {
            return;
        }

        var path = Path.Combine(folder, BackupFileName);
        if (scope is not null && !scope.Contains(path))
        {
            return;
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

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
                    ?? throw new IOException("PUA backup directory is unsafe or outside the allowed scope.");
            }

            if (Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0 }).Any())
            {
                existingPin.Dispose();
                throw new IOException("PUA backup directory already exists and is not owned by openPCManager.");
            }

            existingPin.Dispose();
        }
        else if (!missing)
        {
            throw new IOException("PUA backup directory is unsafe or outside the allowed scope.");
        }

        restrictDirectory?.Invoke(folder);
        var pin = verifier.PinVerifiedDirectory(folder, scope, out _)
            ?? throw new IOException("PUA backup directory is unsafe or outside the allowed scope.");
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

            throw new IOException("PUA backup directory is unsafe or outside the allowed scope.");
        }

        var marker = verifier.ReadVerifiedFile(Path.Combine(folder, MarkerFileName), scope, 64);
        if (marker is null || !marker.AsSpan().SequenceEqual(MarkerBytes))
        {
            pin.Dispose();
            throw new IOException("PUA backup directory is not owned by openPCManager.");
        }

        return pin;
    }
}
