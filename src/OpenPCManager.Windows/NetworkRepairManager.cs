using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using OpenPCManager.Core.Network;

namespace OpenPCManager.Windows;

/// <summary>
/// Executes reversible current-user network repairs: flushing the DNS resolver cache and disabling
/// or restoring the HKCU WinINET proxy with mandatory backup-before-write and read-back verification.
/// </summary>
public sealed class NetworkRepairManager(string? backupFilePath = null, string? registrySubKey = null) : INetworkRepairService
{
    private const string DefaultRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;

    private readonly string _backupFilePath = backupFilePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager",
        "network-backups",
        "proxy-backup.json");

    private readonly string _registrySubKey = registrySubKey ?? DefaultRegistrySubKey;

    public bool HasUserProxyBackup() => File.Exists(_backupFilePath);

    public NetworkFixResult FlushDnsCache()
    {
        try
        {
            var ok = DnsFlushResolverCache();
            return ok
                ? new NetworkFixResult(NetworkFixKind.FlushDnsCache, NetworkFixStatus.Succeeded)
                : new NetworkFixResult(NetworkFixKind.FlushDnsCache, NetworkFixStatus.Failed, "DnsFlushResolverCache returned false.");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return new NetworkFixResult(NetworkFixKind.FlushDnsCache, NetworkFixStatus.Failed, e.Message);
        }
    }

    public NetworkFixResult DisableUserProxy(string? expectedProxyServer, string? expectedAutoConfigUrl)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_registrySubKey, writable: true);
            if (key is null)
            {
                return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.NoChangeNeeded);
            }

            var current = ReadBackupRecord(key);
            var enabled = current.HadProxyEnable && (current.ProxyEnable ?? 0) != 0;
            var pac = current.AutoConfigUrl;

            if (!enabled && string.IsNullOrWhiteSpace(pac))
            {
                return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.NoChangeNeeded);
            }

            if (expectedProxyServer is not null
                && !string.Equals((current.ProxyServer ?? "").Trim(), expectedProxyServer.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.VerifyFailed, "ProxyServer changed since confirmation.");
            }

            if (expectedAutoConfigUrl is not null
                && !string.Equals((current.AutoConfigUrl ?? "").Trim(), expectedAutoConfigUrl.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.VerifyFailed, "AutoConfigURL changed since confirmation.");
            }

            // Always persist the current active proxy state before modifying HKCU so a later restore
            // reflects what was actually disabled (avoiding stale backups if the user enabled a new proxy).
            if (!SaveBackup(current))
            {
                return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.BackupFailed, "Could not save proxy backup.");
            }

            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            if (current.HadAutoConfigUrl)
            {
                key.DeleteValue("AutoConfigURL", throwOnMissingValue: false);
            }

            NotifyWinInet();

            var verifyEnabled = key.GetValue("ProxyEnable") is int v && v != 0;
            var verifyPac = key.GetValue("AutoConfigURL") as string;
            if (verifyEnabled || !string.IsNullOrWhiteSpace(verifyPac))
            {
                return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.VerifyFailed, "Registry read-back mismatch.");
            }

            return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.Succeeded);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return new NetworkFixResult(NetworkFixKind.DisableUserProxy, NetworkFixStatus.Failed, e.Message);
        }
    }

    /// <summary>
    /// Compares the saved backup snapshot with the live HKCU proxy values to detect any external
    /// modification across all proxy fields (including server, bypass list, and auto-detect) made
    /// after <see cref="DisableUserProxy"/> ran.
    /// </summary>
    public static bool HasExternalProxyConflict(NetworkProxyBackupRecord backup, NetworkProxyBackupRecord current)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentNullException.ThrowIfNull(current);

        if ((current.ProxyEnable ?? 0) != 0)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(current.AutoConfigUrl))
        {
            return true;
        }

        if (current.HadProxyServer != backup.HadProxyServer
            || !string.Equals(current.ProxyServer, backup.ProxyServer, StringComparison.Ordinal))
        {
            return true;
        }

        if (current.HadProxyOverride != backup.HadProxyOverride
            || !string.Equals(current.ProxyOverride, backup.ProxyOverride, StringComparison.Ordinal))
        {
            return true;
        }

        if (current.HadAutoDetect != backup.HadAutoDetect || current.AutoDetect != backup.AutoDetect)
        {
            return true;
        }

        return false;
    }

    public NetworkFixResult RestoreUserProxy()
    {
        NetworkProxyBackupRecord? backup;
        try
        {
            if (!File.Exists(_backupFilePath))
            {
                return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.BackupNotFound);
            }

            backup = JsonSerializer.Deserialize<NetworkProxyBackupRecord>(File.ReadAllText(_backupFilePath));
            if (backup is null)
            {
                return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.BackupNotFound);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.BackupNotFound, e.Message);
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_registrySubKey, writable: true);
            var current = ReadBackupRecord(key);
            if (HasExternalProxyConflict(backup, current))
            {
                return new NetworkFixResult(
                    NetworkFixKind.RestoreUserProxy,
                    NetworkFixStatus.VerifyFailed,
                    "Current proxy settings were modified after disable; refusing to overwrite.");
            }

            // Only restore the two values DisableUserProxy actually modifies.
            RestoreDword(key, "ProxyEnable", backup.HadProxyEnable, backup.ProxyEnable);
            RestoreString(key, "AutoConfigURL", backup.HadAutoConfigUrl, backup.AutoConfigUrl);
            NotifyWinInet();

            var actualEnable = key.GetValue("ProxyEnable") as int?;
            var actualPac = key.GetValue("AutoConfigURL") as string;
            if (backup.HadProxyEnable && actualEnable != backup.ProxyEnable)
            {
                return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.VerifyFailed, "ProxyEnable mismatch after restore.");
            }

            if (backup.HadAutoConfigUrl && !string.Equals(actualPac, backup.AutoConfigUrl, StringComparison.Ordinal))
            {
                return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.VerifyFailed, "AutoConfigURL mismatch after restore.");
            }

            try
            {
                File.Delete(_backupFilePath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.Succeeded);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return new NetworkFixResult(NetworkFixKind.RestoreUserProxy, NetworkFixStatus.Failed, e.Message);
        }
    }

    private static NetworkProxyBackupRecord ReadBackupRecord(RegistryKey key)
    {
        var enableObj = key.GetValue("ProxyEnable");
        var serverObj = key.GetValue("ProxyServer");
        var overrideObj = key.GetValue("ProxyOverride");
        var pacObj = key.GetValue("AutoConfigURL");
        var autoDetectObj = key.GetValue("AutoDetect");

        return new NetworkProxyBackupRecord(
            DateTimeOffset.UtcNow,
            HadProxyEnable: enableObj is not null,
            ProxyEnable: enableObj is int ei ? ei : null,
            HadProxyServer: serverObj is not null,
            ProxyServer: serverObj as string,
            HadProxyOverride: overrideObj is not null,
            ProxyOverride: overrideObj as string,
            HadAutoConfigUrl: pacObj is not null,
            AutoConfigUrl: pacObj as string,
            HadAutoDetect: autoDetectObj is not null,
            AutoDetect: autoDetectObj is int ai ? ai : null);
    }

    private bool SaveBackup(NetworkProxyBackupRecord record)
    {
        string? tmpPath = null;
        try
        {
            var dir = Path.GetDirectoryName(_backupFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            tmpPath = $"{_backupFilePath}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.SerializeToUtf8Bytes(record);
            using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(json);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tmpPath, _backupFilePath, overwrite: true);
            tmpPath = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            if (tmpPath is not null)
            {
                try { File.Delete(tmpPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            return false;
        }
    }

    private static void RestoreDword(RegistryKey key, string name, bool existed, int? value)
    {
        if (existed && value is { } v)
        {
            key.SetValue(name, v, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    private static void RestoreString(RegistryKey key, string name, bool existed, string? value)
    {
        if (existed && value is not null)
        {
            key.SetValue(name, value, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    private static void NotifyWinInet()
    {
        try
        {
            _ = InternetSetOptionW(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
            _ = InternetSetOptionW(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [DllImport("dnsapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DnsFlushResolverCache();

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
}
