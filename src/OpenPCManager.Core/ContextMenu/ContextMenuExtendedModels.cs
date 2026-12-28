using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.ContextMenu;

public enum Win11ContextMenuStyle
{
    Modern,
    Classic,
    Unknown,
}

public sealed record Win11ContextMenuBackup(
    bool Existed,
    string? PriorDefaultValue,
    bool HadInprocServer32Key,
    DateTimeOffset RecordedAt);

public sealed record Win11ContextMenuResult(
    bool Succeeded,
    Win11ContextMenuStyle Style,
    string? Detail = null);

public sealed record SendToItem(
    string FileName,
    string FullPath,
    long SizeBytes,
    DateTimeOffset ModifiedUtc,
    bool IsProtected);

public sealed record SendToQuarantineEntry(
    string Id,
    string OriginalFileName,
    string OriginalFullPath,
    string QuarantinedPath,
    DateTimeOffset QuarantinedAtUtc);

public sealed record SendToQuarantineManifest(
    IReadOnlyList<SendToQuarantineEntry> Entries);

public sealed record SendToActionResult(
    bool Succeeded,
    string FileName,
    string? EntryId = null,
    string? Detail = null);

public sealed record ShellExHandlerEntry(
    string Id,
    ContextMenuScope Scope,
    ContextMenuLocation Location,
    string HandlerName,
    string Clsid,
    string RegistrySubKey,
    string? InprocServerPath,
    bool IsProtected,
    string? ProtectionReason = null);

public sealed record ShellNewEntry(
    string Extension,
    string HandlerType,
    string ValuePreview,
    ContextMenuScope Scope,
    string RegistrySubKey);

public static class ShellExPolicy
{
    public const string Win11ClassicMenuClsid = "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    public const string Win11ClassicMenuSubKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    public const string Win11ClassicMenuInprocSubKey = Win11ClassicMenuSubKey + @"\InprocServer32";

    public static readonly (ContextMenuLocation Location, string Prefix)[] ShellExLocations =
    [
        (ContextMenuLocation.File, @"Software\Classes\*\shellex\ContextMenuHandlers\"),
        (ContextMenuLocation.Folder, @"Software\Classes\Directory\shellex\ContextMenuHandlers\"),
        (ContextMenuLocation.FolderBackground, @"Software\Classes\Directory\Background\shellex\ContextMenuHandlers\"),
        (ContextMenuLocation.DesktopBackground, @"Software\Classes\DesktopBackground\shellex\ContextMenuHandlers\"),
        (ContextMenuLocation.Drive, @"Software\Classes\Drive\shellex\ContextMenuHandlers\"),
    ];

    /// <summary>
    /// Core Windows shell extension CLSIDs that must never be recommended for disabling or removal.
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedClsids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "{D969A300-E7FF-11d0-A93B-00A0C90F2719}", // New submenu handler
        "{09799AFB-AD67-11d1-ABCD-00C04FC30936}", // Open With context menu handler
        "{F81E9010-6EA4-11CE-A7FF-00AA003CA9F6}", // File Sharing shell extension
        "{596AB062-B4D2-4215-9F74-E9109B0A8153}", // Previous Versions
        "{7AD84985-87B4-4A16-BE58-8B72A5B390F7}", // Play To / Cast to Device
        "{B8CDCB65-B1BF-4B42-9428-1DFDB7EE92AF}", // Compressed (zipped) Folder
        "{E88DCCE0-B7B3-11d1-A9F0-00AA0060FA31}", // Zip folder handler
        "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", // This PC
        "{645FF040-5081-101B-9F08-00AA002F954E}", // Recycle Bin
        "{0875DCB6-C686-4243-9432-ADCCF0B9F2D7}", // Send To / Shell
        "{F37C5810-4D3F-11d0-B4BF-00AA00BBB723}", // Security / Permissions
        "{1F2E5C40-9550-11CE-99D2-00AA006E086C}", // Security tab / shell32
        "{3dad6c5d-2167-4cae-9914-f99e41c12cfa}", // File History / shell
        "{A2A9545D-A0C2-42B4-9708-A0B2BADD77C8}", // Pin to Start
        "{90AA3A4E-1CBA-4233-B8BB-535773D48449}", // Pin to Taskbar
        "{09A47860-11B0-4DA5-AFA5-26D86198A780}", // Microsoft Defender scan
        "{A70C977A-BF00-412C-90B7-034C51DA2439}", // BitLocker drive handler
        "{1D27F844-3A1F-4410-85AC-14651078412D}", // Compatibility troubleshooter
        "{A470F8CF-A1E8-4F65-8335-227475AA5C46}", // Encryption context menu
        "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", // Win11 classic context menu override
    };

    public static string MakeId(ContextMenuScope scope, string subKey)
    {
        var key = $"{scope}|{subKey.Trim().ToLowerInvariant()}";
        return "sx-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    public static string NormalizeClsid(string? clsid)
    {
        if (string.IsNullOrWhiteSpace(clsid))
        {
            return "";
        }

        var trimmed = clsid.Trim().Trim('{', '}').Trim();
        return Guid.TryParse(trimmed, out var guid)
            ? guid.ToString("B").ToUpperInvariant()
            : "";
    }

    public static bool IsProtectedClsid(string? clsid)
    {
        var normalized = NormalizeClsid(clsid);
        return normalized.Length > 0 && ProtectedClsids.Contains(normalized);
    }

    public static (bool IsProtected, string? Reason) EvaluateProtection(
        string? clsid,
        string? handlerName,
        string? inprocServerPath)
    {
        var normalized = NormalizeClsid(clsid);
        if (normalized.Length == 0)
        {
            return (true, "invalid_or_missing_clsid");
        }

        if (ProtectedClsids.Contains(normalized))
        {
            return (true, "protected_clsid");
        }

        if (!string.IsNullOrWhiteSpace(inprocServerPath))
        {
            var path = inprocServerPath.Trim().Trim('"').Replace('/', '\\');
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (!string.IsNullOrWhiteSpace(winDir))
            {
                foreach (var folder in new[] { "System32", "SysWOW64", "WinSxS", "SystemApps" })
                {
                    if (path.StartsWith(winDir + "\\" + folder + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        return (true, "system_binary");
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(handlerName) && handlerName.Trim().StartsWith("EPP", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "security_handler");
        }

        return (false, null);
    }
}

public interface IContextMenuExtendedManager
{
    Win11ContextMenuStyle ReadWin11ContextMenuStyle();
    Win11ContextMenuResult SetWin11ContextMenuStyle(Win11ContextMenuStyle target);
    Win11ContextMenuResult RestoreWin11ContextMenuStyle();

    IReadOnlyList<SendToItem> ListSendToItems();
    IReadOnlyList<SendToQuarantineEntry> ListSendToQuarantine();
    SendToActionResult QuarantineSendToItem(string fileName);
    SendToActionResult RestoreSendToItem(string entryId);

    IReadOnlyList<ShellExHandlerEntry> AuditShellExHandlers();
    IReadOnlyList<ShellNewEntry> AuditShellNewEntries();
}
