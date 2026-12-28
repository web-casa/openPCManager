using System.Text;

namespace OpenPCManager.Core.Repair;

public enum DismHealthState
{
    Unknown,
    Healthy,
    Repairable,
    Repaired,
    Corrupt,
    RebootRequired,
    Failed,
}

public sealed record DismParseResult(DismHealthState State, bool RebootAdvised, string Summary);

public enum SfcHealthState
{
    Unknown,
    NoViolations,
    Repaired,
    PendingReboot,
    Unrepairable,
    Failed,
}

public sealed record SfcParseResult(SfcHealthState State, bool RebootAdvised, string Summary);

/// <summary>
/// Allow-listed catalog and pure output parsers for Windows Repair Box actions.
/// </summary>
public static class RepairBoxCatalog
{
    public const int DefaultMaxOutputTailChars = 4000;

    private static readonly IReadOnlyList<RepairActionDescriptor> Descriptors =
    [
        new(
            RepairActionId.DismCheckHealth,
            "repair.dism_check.title",
            "repair.dism_check.description",
            "repair.dism_check.impact",
            RequiresElevation: true,
            RebootAdvised: false,
            TimeoutSeconds: 180),
        new(
            RepairActionId.DismRestoreHealth,
            "repair.dism_restore.title",
            "repair.dism_restore.description",
            "repair.dism_restore.impact",
            RequiresElevation: true,
            RebootAdvised: false,
            TimeoutSeconds: 1200),
        new(
            RepairActionId.SfcScanNow,
            "repair.sfc_scan.title",
            "repair.sfc_scan.description",
            "repair.sfc_scan.impact",
            RequiresElevation: true,
            RebootAdvised: false,
            TimeoutSeconds: 1200),
        new(
            RepairActionId.RebuildIconCache,
            "repair.icon_cache.title",
            "repair.icon_cache.description",
            "repair.icon_cache.impact",
            RequiresElevation: false,
            RebootAdvised: false,
            TimeoutSeconds: 60),
        new(
            RepairActionId.RebuildFontCache,
            "repair.font_cache.title",
            "repair.font_cache.description",
            "repair.font_cache.impact",
            RequiresElevation: true,
            RebootAdvised: false,
            TimeoutSeconds: 120),
        new(
            RepairActionId.ResetPrintSpooler,
            "repair.print_spooler.title",
            "repair.print_spooler.description",
            "repair.print_spooler.impact",
            RequiresElevation: true,
            RebootAdvised: false,
            TimeoutSeconds: 120),
        new(
            RepairActionId.ResetWinsockIp,
            "repair.winsock_ip.title",
            "repair.winsock_ip.description",
            "repair.winsock_ip.impact",
            RequiresElevation: true,
            RebootAdvised: true,
            TimeoutSeconds: 120),
    ];

    public static IReadOnlyList<RepairActionDescriptor> All => Descriptors;

    public static bool IsValidAction(RepairActionId actionId) => Enum.IsDefined(actionId);

    public static RepairActionDescriptor Get(RepairActionId actionId)
    {
        if (!IsValidAction(actionId))
        {
            throw new ArgumentOutOfRangeException(nameof(actionId), actionId, "Unsupported repair action.");
        }

        for (var i = 0; i < Descriptors.Count; i++)
        {
            if (Descriptors[i].Id == actionId)
            {
                return Descriptors[i];
            }
        }

        throw new ArgumentOutOfRangeException(nameof(actionId), actionId, "Unsupported repair action.");
    }

    /// <summary>
    /// Decodes command output bytes from UTF-16LE/BE (with or without BOM — e.g. <c>sfc.exe</c>)
    /// or UTF-8, stripping any embedded NUL characters.
    /// </summary>
    public static string DecodeCommandOutput(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        string text;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            var payload = bytes[2..];
            if ((payload.Length & 1) != 0)
            {
                payload = payload[..^1];
            }

            text = Encoding.Unicode.GetString(payload);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            var payload = bytes[2..];
            if ((payload.Length & 1) != 0)
            {
                payload = payload[..^1];
            }

            text = Encoding.BigEndianUnicode.GetString(payload);
        }
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            text = Encoding.UTF8.GetString(bytes[3..]);
        }
        else if (LooksLikeUtf16Le(bytes))
        {
            var payload = (bytes.Length & 1) != 0 ? bytes[..^1] : bytes;
            text = Encoding.Unicode.GetString(payload);
        }
        else
        {
            text = Encoding.UTF8.GetString(bytes);
        }

        return NormalizeOutput(text);
    }

    /// <summary>
    /// Normalizes command output by stripping embedded NUL characters (from UTF-16LE artifacts).
    /// </summary>
    public static string NormalizeOutput(string? output)
    {
        if (string.IsNullOrEmpty(output))
        {
            return string.Empty;
        }

        if (output.IndexOf('\0') < 0)
        {
            return output;
        }

        var sb = new StringBuilder(output.Length);
        foreach (var ch in output)
        {
            if (ch != '\0')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    public static string BuildOutputTail(string? output, int maxChars = DefaultMaxOutputTailChars)
    {
        if (maxChars <= 0)
        {
            return string.Empty;
        }

        var normalized = NormalizeOutput(output).Trim();
        if (normalized.Length <= maxChars)
        {
            return normalized;
        }

        return normalized[^maxChars..];
    }

    /// <summary>
    /// Parses <c>dism.exe /Online /Cleanup-Image /CheckHealth</c> or <c>/RestoreHealth</c> output
    /// in English or Simplified Chinese.
    /// </summary>
    public static DismParseResult ParseDismOutput(int exitCode, string? output, bool isRestore = false)
    {
        var text = NormalizeOutput(output);
        var hasRebootKeyword = ContainsAny(
            text,
            "restart the computer",
            "restart is required",
            "reboot is required",
            "needs to be restarted",
            "system restart",
            "pending reboot",
            "to complete the operation",
            "需要重新启动",
            "重启计算机",
            "重新启动后",
            "重启后生效");
        var rebootAdvised = exitCode == 3010 || hasRebootKeyword;

        if (ContainsAny(text, "No component store corruption detected", "no corruption detected", "未检测到组件存储损坏", "未检测到损坏"))
        {
            return new DismParseResult(
                rebootAdvised ? DismHealthState.RebootRequired : DismHealthState.Healthy,
                rebootAdvised,
                rebootAdvised
                    ? "Component store is healthy; a reboot is pending."
                    : "No component store corruption detected.");
        }

        if (ContainsAny(text, "component store is not repairable", "not repairable", "组件存储不可修复", "不可修复"))
        {
            return new DismParseResult(
                DismHealthState.Corrupt,
                rebootAdvised,
                "Component store corruption detected and is not repairable.");
        }

        if (ContainsAny(
                text,
                "The restore operation completed successfully",
                "component store corruption was repaired",
                "还原操作已成功完成",
                "组件存储损坏已修复"))
        {
            return new DismParseResult(
                rebootAdvised ? DismHealthState.RebootRequired : DismHealthState.Repaired,
                rebootAdvised,
                rebootAdvised
                    ? "DISM restore completed; restart is advised."
                    : "DISM restore operation completed successfully.");
        }

        if (ContainsAny(text, "component store is repairable", "can be repaired", "组件存储可以修复", "可以修复"))
        {
            return new DismParseResult(
                DismHealthState.Repairable,
                rebootAdvised,
                "Component store corruption detected and is repairable.");
        }

        if (exitCode != 0 && exitCode != 3010)
        {
            var summary = ContainsAny(text, "0x800f081f", "source files could not be found", "找不到源文件")
                ? $"DISM failed (exit code {exitCode}): source files could not be found."
                : $"DISM failed (exit code {exitCode}).";
            return new DismParseResult(DismHealthState.Failed, rebootAdvised, summary);
        }

        if (rebootAdvised)
        {
            return new DismParseResult(
                DismHealthState.RebootRequired,
                true,
                "DISM reported that a restart is required.");
        }

        if (ContainsAny(text, "corruption detected", "corrupted", "检测到组件存储损坏", "已损坏"))
        {
            return new DismParseResult(
                DismHealthState.Corrupt,
                false,
                "Component store corruption detected.");
        }

        return new DismParseResult(
            DismHealthState.Unknown,
            false,
            isRestore
                ? $"DISM restore completed (exit code {exitCode})."
                : $"DISM check completed (exit code {exitCode}).");
    }

    /// <summary>
    /// Parses <c>sfc.exe /scannow</c> output in English or Simplified Chinese.
    /// </summary>
    public static SfcParseResult ParseSfcOutput(int exitCode, string? output)
    {
        var text = NormalizeOutput(output);
        var hasPendingRebootPhrase = ContainsAny(
            text,
            "there is a system repair pending",
            "requires reboot to complete",
            "requires a reboot to complete",
            "pending reboot",
            "restart the computer",
            "restart is required",
            "有等待进行的系统修复",
            "需要重新启动才能完成",
            "需要重启",
            "重新启动后");
        var rebootAdvised = exitCode == 3010 || hasPendingRebootPhrase;

        if (ContainsAny(
                text,
                "could not perform the requested operation",
                "unable to perform the requested operation",
                "无法执行请求的操作",
                "必须以管理员身份"))
        {
            return new SfcParseResult(
                SfcHealthState.Failed,
                rebootAdvised,
                "Windows Resource Protection could not perform the requested operation.");
        }

        if (ContainsAny(
                text,
                "was unable to fix some of them",
                "unable to fix some",
                "无法修复其中的某些文件",
                "无法修复某些文件",
                "无法修复"))
        {
            return new SfcParseResult(
                SfcHealthState.Unrepairable,
                rebootAdvised,
                "Windows Resource Protection found corrupt files but was unable to fix some of them.");
        }

        if (ContainsAny(
                text,
                "there is a system repair pending",
                "requires reboot to complete",
                "requires a reboot to complete",
                "有等待进行的系统修复",
                "需要重新启动才能完成"))
        {
            return new SfcParseResult(
                SfcHealthState.PendingReboot,
                true,
                "A system repair is pending and requires a reboot to complete.");
        }

        if (ContainsAny(
                text,
                "found corrupt files and successfully repaired them",
                "successfully repaired",
                "找到了损坏文件并成功修复",
                "成功修复了它们",
                "成功修复"))
        {
            return new SfcParseResult(
                rebootAdvised ? SfcHealthState.PendingReboot : SfcHealthState.Repaired,
                rebootAdvised,
                rebootAdvised
                    ? "Corrupt system files were repaired; a restart is advised."
                    : "Corrupt system files were found and successfully repaired.");
        }

        if (ContainsAny(
                text,
                "did not find any integrity violations",
                "未找到任何完整性冲突"))
        {
            return new SfcParseResult(
                SfcHealthState.NoViolations,
                exitCode == 3010,
                "Windows Resource Protection did not find any integrity violations.");
        }

        if (exitCode == 3010)
        {
            return new SfcParseResult(
                SfcHealthState.PendingReboot,
                true,
                "System File Checker completed; a restart is required.");
        }

        if (exitCode != 0)
        {
            return new SfcParseResult(
                SfcHealthState.Failed,
                rebootAdvised,
                $"System File Checker failed (exit code {exitCode}).");
        }

        return new SfcParseResult(
            SfcHealthState.Unknown,
            rebootAdvised,
            $"System File Checker completed (exit code {exitCode}).");
    }

    private static bool LooksLikeUtf16Le(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4)
        {
            return false;
        }

        var sampleLength = Math.Min(bytes.Length, 512);
        var oddZeros = 0;
        var evenZeros = 0;
        var oddCount = 0;
        for (var i = 0; i < sampleLength; i++)
        {
            if ((i & 1) == 1)
            {
                oddCount++;
                if (bytes[i] == 0)
                {
                    oddZeros++;
                }
            }
            else if (bytes[i] == 0)
            {
                evenZeros++;
            }
        }

        return oddCount > 0 && oddZeros >= Math.Max(2, oddCount / 4) && oddZeros > evenZeros * 2;
    }

    private static bool ContainsAny(string text, params ReadOnlySpan<string> keywords)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
