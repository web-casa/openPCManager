using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using OpenPCManager.Core;

[assembly: SupportedOSPlatform("windows10.0")]

namespace OpenPCManager.Windows;

/// <summary>
/// Reads protection status through documented Windows interfaces, as the current user.
/// Each reading fails on its own and becomes null.
/// </summary>
public sealed class SecurityReader : ISecurityReader
{
    public SecurityFacts Read() => new()
    {
        Antivirus = Try(AntivirusProducts),
        AntivirusHealthy = Health(Provider.Antivirus),
        FirewallHealthy = Health(Provider.Firewall),
        Defender = Try(Defender),
        SmartScreen = TryValue(SmartScreen),
        Uac = TryValue(() => ReadDword(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA") is int v ? v != 0 : (bool?)null),
        DaysSinceUpdate = TryValue(DaysSinceUpdate),
        SecureBoot = TryValue(() => ReadDword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is int v ? v != 0 : (bool?)null),
        RemoteDesktop = TryValue(() => ReadDword(@"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") is int v ? v == 0 : (bool?)null),
        Threats = Try(Threats),
    };

    private static T? Try<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception) { return null; }
    }

    private static T? TryValue<T>(Func<T?> read) where T : struct
    {
        try { return read(); }
        catch (Exception) { return null; }
    }

    private enum Provider : uint { Firewall = 1, Antivirus = 4 }

    [DllImport("wscapi.dll")]
    private static extern int WscGetSecurityProviderHealth(uint providers, out int health);

    // 0 is "good". Anything but S_OK means the Security Center service did not answer.
    private static bool? Health(Provider provider)
    {
        try { return WscGetSecurityProviderHealth((uint)provider, out var health) == 0 ? health == 0 : null; }
        catch (Exception) { return null; }
    }

    [ComImport, Guid("722A338C-6E8E-4E72-AC27-1417FB0C81C2"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IWscProductList
    {
        void Initialize(uint provider);
        int GetCount();
        IWscProduct GetItem(uint index);
    }

    // Only the leading members of the interface are declared; their order is the vtable order.
    [ComImport, Guid("8C38232E-3A45-4A27-92B0-1A16A975F669"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IWscProduct
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetName();
        int GetState();
        int GetSignatureStatus();
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            Marshal.FinalReleaseComObject(obj);
        }
    }

    private static List<AntivirusProduct> AntivirusProducts()
    {
        var type = Type.GetTypeFromCLSID(new Guid("17072F7B-9ABE-4A74-A261-1EB76B55107A"), throwOnError: true)!;
        var list = (IWscProductList)Activator.CreateInstance(type)!;
        try
        {
            list.Initialize((uint)Provider.Antivirus);
            var products = new List<AntivirusProduct>();
            for (uint i = 0; i < list.GetCount(); i++)
            {
                var item = list.GetItem(i);
                try
                {
                    // The state values of WSC_SECURITY_PRODUCT_STATE match AntivirusState.
                    products.Add(new(item.GetName(), (AntivirusState)item.GetState(), item.GetSignatureStatus() == 1));
                }
                finally
                {
                    ReleaseCom(item);
                }
            }

            return products;
        }
        finally
        {
            ReleaseCom(list);
        }
    }

    private static List<T> Query<T>(string wmiClass, Func<ManagementBaseObject, T> read)
    {
        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(15) };
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"\\.\root\Microsoft\Windows\Defender"), new ObjectQuery("SELECT * FROM " + wmiClass), options);
        using var results = searcher.Get();
        var items = new List<T>();
        foreach (var item in results)
        {
            using (item)
            {
                items.Add(read(item));
            }
        }

        return items;
    }

    private static DefenderFacts? Defender()
    {
        var status = Query("MSFT_MpComputerStatus", item => new
        {
            Active = string.Equals(Property(item, "AMRunningMode") as string, "Normal", StringComparison.OrdinalIgnoreCase),
            RealTime = Property(item, "RealTimeProtectionEnabled") as bool?,
            Age = Number(item, "AntivirusSignatureAge"),
            TamperProtected = Property(item, "IsTamperProtected") as bool?,
        }).FirstOrDefault();
        if (status is null)
        {
            return null;
        }

        var preference = Try(() => Query("MSFT_MpPreference", item => new
        {
            Pua = Mode(item, "PUAProtection"),
            NetworkProtection = Mode(item, "EnableNetworkProtection"),
            FolderAccess = Mode(item, "EnableControlledFolderAccess"),
            MapsReporting = Number(item, "MAPSReporting") is long maps ? (int)maps : (int?)null,
        }).FirstOrDefault());
        return new DefenderFacts
        {
            Active = status.Active,
            RealTime = status.RealTime,
            // Defender reports 65535 when it has never had an update.
            SignatureAgeDays = status.Age is >= 0 and < 65535 ? (int)status.Age : null,
            TamperProtected = status.TamperProtected,
            Pua = preference?.Pua,
            NetworkProtection = preference?.NetworkProtection,
            FolderAccess = preference?.FolderAccess,
            MapsReporting = preference?.MapsReporting,
        };
    }

    private static object? Property(ManagementBaseObject? item, string name)
    {
        try { return item?[name]; }
        catch (ManagementException) { return null; }
    }

    private static long? Number(ManagementBaseObject? item, string name) =>
        Property(item, name) is { } value ? Convert.ToInt64(value) : null;

    private static ProtectionMode? Mode(ManagementBaseObject? item, string name) => Number(item, name) switch
    {
        0 => ProtectionMode.Off,
        1 => ProtectionMode.On,
        2 => ProtectionMode.Audit,
        _ => null,
    };

    private static List<ThreatRecord> Threats()
    {
        var names = Query("MSFT_MpThreat", item => (Id: Number(item, "ThreatID") ?? 0, Name: Property(item, "ThreatName") as string ?? ""))
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First().Name);
        var since = DateTimeOffset.Now.AddDays(-30);
        return Query("MSFT_MpThreatDetection", item => (Id: Number(item, "ThreatID") ?? 0, Time: Property(item, "InitialDetectionTime") as string))
            .Where(d => d.Time is not null)
            .Select(d => new ThreatRecord(
                ManagementDateTimeConverter.ToDateTime(d.Time!), names.GetValueOrDefault(d.Id) is { Length: > 0 } name ? name : $"#{d.Id}"))
            .Where(r => r.Time >= since)
            .OrderByDescending(r => r.Time)
            .Take(5)
            .ToList();
    }

    private static int? ReadDword(string key, string name)
    {
        using var opened = Registry.LocalMachine.OpenSubKey(key);
        return opened?.GetValue(name) as int?;
    }

    // Absent values mean the Windows default, which is on.
    private static bool? SmartScreen()
    {
        if (ReadDword(@"SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen") is int policy)
        {
            return policy != 0;
        }

        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer");
        return key is null ? null : !string.Equals(key.GetValue("SmartScreenEnabled") as string, "Off", StringComparison.OrdinalIgnoreCase);
    }

    private static int? DaysSinceUpdate()
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate", throwOnError: true)!;
        dynamic? updates = null;
        dynamic? results = null;
        try
        {
            updates = Activator.CreateInstance(type)!;
            results = updates.Results;
            object? last = results.LastInstallationSuccessDate;
            // Windows reports UTC, and an OLE zero date when nothing was ever installed.
            return last is DateTime date && date.Year > 2000
                ? Math.Max(0, (int)(DateTime.UtcNow - date).TotalDays)
                : null;
        }
        finally
        {
            ReleaseCom(results);
            ReleaseCom(updates);
        }
    }
}
