using System.Globalization;
using System.Text;

namespace OpenPCManager.Core.Tools;

/// <summary>
/// Strictly pure, read-only parser for Windows <c>.reg</c> v4 (<c>REGEDIT4</c>) and v5
/// (<c>Windows Registry Editor Version 5.00</c>) files. Supports UTF-16LE, UTF-8, and backslash
/// line continuations. Enforces a strict 5 MB input size cap and never executes <c>regedit</c>
/// or mutates the Windows registry.
/// </summary>
public static class RegFileParser
{
    public const long MaxFileSizeBytes = 5 * 1024 * 1024;
    public const string HeaderV5 = "Windows Registry Editor Version 5.00";
    public const string HeaderV4 = "REGEDIT4";

    private static readonly UTF8Encoding Utf8Lenient = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly UnicodeEncoding Utf16LeLenient = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: false);
    private static readonly UnicodeEncoding Utf16BeLenient = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: false);

    private static readonly (string Token, RegRiskLevel Level, string Reason)[] KeyRiskRules =
    [
        (@"\Image File Execution Options", RegRiskLevel.High, "Image File Execution Options (hijack/debugger target)"),
        (@"\Windows Defender", RegRiskLevel.High, "Windows Defender configuration"),
        (@"\Winlogon", RegRiskLevel.High, "Winlogon persistence/shell configuration"),
        (@"\CurrentVersion\RunOnce", RegRiskLevel.High, "Autostart RunOnce key"),
        (@"\CurrentVersion\RunServicesOnce", RegRiskLevel.High, "Autostart RunServicesOnce key"),
        (@"\CurrentVersion\RunServices", RegRiskLevel.High, "Autostart RunServices key"),
        (@"\CurrentVersion\Run", RegRiskLevel.High, "Autostart Run key"),
        (@"\ControlSet001\Services", RegRiskLevel.Medium, "System Services configuration"),
        (@"\ControlSet002\Services", RegRiskLevel.Medium, "System Services configuration"),
        (@"\CurrentControlSet\Services", RegRiskLevel.Medium, "System Services configuration"),
        (@"\Services", RegRiskLevel.Medium, "Services configuration"),
        (@"\Policies", RegRiskLevel.Medium, "System or user Policies key"),
        (@"\Shell", RegRiskLevel.Medium, "Shell integration or command key"),
    ];

    private static readonly HashSet<string> HighRiskValueNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppInit_DLLs",
        "Debugger",
        "GlobalFlag",
        "ImagePath",
        "ServiceDll",
        "Authentication Packages",
        "Notification Packages",
        "Security Packages",
        "Userinit",
        "Shell",
        "Load",
        "Run",
    };

    private static readonly string[] SuspiciousCommandTokens =
    [
        "powershell",
        "cmd /c",
        "cmd.exe /c",
        "rundll32",
        "mshta",
        "wscript",
        "cscript",
        "-encodedcommand",
        "-enc ",
    ];

    public static RegParseResult ParseFile(string filePath)
    {
        if (!LocalFilePathGuard.TryValidateLocalRegularFile(filePath, out var validatedPath, out var validationError))
        {
            return new RegParseResult(false, null, validationError);
        }

        try
        {
            var info = new FileInfo(validatedPath);
            if (!info.Exists)
            {
                return new RegParseResult(false, null, $"File not found: {validatedPath}");
            }

            if (info.Length > MaxFileSizeBytes)
            {
                return new RegParseResult(
                    false,
                    null,
                    $"File exceeds maximum allowed size of {MaxFileSizeBytes} bytes ({info.Length} bytes).");
            }

            using var stream = new FileStream(validatedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var ms = new MemoryStream((int)Math.Min(info.Length, MaxFileSizeBytes));
            var buffer = new byte[16 * 1024];
            long totalRead = 0;
            while (true)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > MaxFileSizeBytes)
                {
                    return new RegParseResult(
                        false,
                        null,
                        $"File exceeds maximum allowed size of {MaxFileSizeBytes} bytes.");
                }

                ms.Write(buffer, 0, read);
            }

            return ParseBytes(ms.ToArray(), filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new RegParseResult(false, null, ex.Message);
        }
    }

    public static RegParseResult ParseBytes(ReadOnlySpan<byte> bytes, string? sourcePath = null)
    {
        if (bytes.Length > MaxFileSizeBytes)
        {
            return new RegParseResult(
                false,
                null,
                $"Input exceeds maximum allowed size of {MaxFileSizeBytes} bytes ({bytes.Length} bytes).");
        }

        if (bytes.IsEmpty)
        {
            return new RegParseResult(false, null, "Input is empty.");
        }

        var text = DecodeBytes(bytes);
        return ParseDecodedText(text, bytes.Length, sourcePath);
    }

    public static RegParseResult ParseText(string text, string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var byteCount = Utf8Lenient.GetByteCount(text);
        if (byteCount > MaxFileSizeBytes)
        {
            return new RegParseResult(
                false,
                null,
                $"Input exceeds maximum allowed size of {MaxFileSizeBytes} bytes ({byteCount} bytes).");
        }

        return ParseDecodedText(text, byteCount, sourcePath);
    }

    private static string DecodeBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Utf16LeLenient.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Utf16BeLenient.GetString(bytes[2..]);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Utf8Lenient.GetString(bytes[3..]);
        }

        // Heuristic for BOM-less UTF-16LE registry files: sample the first 64 bytes.
        var sampleLen = Math.Min(bytes.Length, 64);
        if (sampleLen >= 4)
        {
            var oddZeros = 0;
            var evenZeros = 0;
            var pairs = sampleLen / 2;
            for (var i = 0; i < pairs; i++)
            {
                if (bytes[i * 2] == 0)
                {
                    evenZeros++;
                }

                if (bytes[(i * 2) + 1] == 0)
                {
                    oddZeros++;
                }
            }

            if (oddZeros >= pairs / 2 && evenZeros == 0)
            {
                return Utf16LeLenient.GetString(bytes);
            }
        }

        return Utf8Lenient.GetString(bytes);
    }

    private static RegParseResult ParseDecodedText(string rawText, long sourceByteLength, string? sourcePath)
    {
        if (rawText.Length > 0 && rawText[0] == '\uFEFF')
        {
            rawText = rawText[1..];
        }

        var physicalLines = rawText.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        var index = 0;
        while (index < physicalLines.Length && string.IsNullOrWhiteSpace(physicalLines[index]))
        {
            index++;
        }

        if (index >= physicalLines.Length)
        {
            return new RegParseResult(false, null, "Input contains no registry header.");
        }

        var header = physicalLines[index].Trim();
        var format = header switch
        {
            var h when h.Equals(HeaderV5, StringComparison.OrdinalIgnoreCase) => RegFileFormat.Version500,
            var h when h.Equals(HeaderV4, StringComparison.OrdinalIgnoreCase) => RegFileFormat.RegEdit4,
            _ => RegFileFormat.Unknown,
        };

        if (format == RegFileFormat.Unknown)
        {
            return new RegParseResult(
                false,
                null,
                $"Unsupported or missing .reg header: '{header}'. Expected '{HeaderV5}' or '{HeaderV4}'.");
        }

        index++;

        var keys = new List<RegPreviewKey>();
        var warnings = new List<string>();

        string? currentKeyPath = null;
        var currentKeyIsDelete = false;
        var currentKeyRisk = RegRiskLevel.Low;
        List<string>? currentKeyReasons = null;
        List<RegPreviewValue>? currentValues = null;

        void FlushCurrentKey()
        {
            if (currentKeyPath is null || currentKeyReasons is null || currentValues is null)
            {
                return;
            }

            var effectiveRisk = currentKeyRisk;
            foreach (var val in currentValues)
            {
                if (val.RiskLevel > effectiveRisk)
                {
                    effectiveRisk = val.RiskLevel;
                }
            }

            keys.Add(new RegPreviewKey(
                Path: currentKeyPath,
                IsDelete: currentKeyIsDelete,
                RiskLevel: effectiveRisk,
                RiskReasons: currentKeyReasons.AsReadOnly(),
                Values: currentValues.AsReadOnly()));
        }

        while (index < physicalLines.Length)
        {
            var trimmed = physicalLines[index].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';'))
            {
                index++;
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                FlushCurrentKey();

                var inner = trimmed[1..^1].Trim();
                var isDelete = false;
                if (inner.StartsWith('-'))
                {
                    isDelete = true;
                    inner = inner[1..].Trim();
                }

                if (inner.Length == 0)
                {
                    warnings.Add($"Line {index + 1}: Empty registry key header ignored.");
                    currentKeyPath = null;
                    currentKeyReasons = null;
                    currentValues = null;
                }
                else
                {
                    currentKeyPath = inner;
                    currentKeyIsDelete = isDelete;
                    (currentKeyRisk, currentKeyReasons) = EvaluateKeyRisk(inner, isDelete);
                    currentValues = [];
                }

                index++;
                continue;
            }

            if (currentKeyPath is null || currentValues is null)
            {
                warnings.Add($"Line {index + 1}: Value line appeared before any key header.");
                index++;
                continue;
            }

            // Join backslash line continuations for value definitions.
            var startLine = index + 1;
            var logicalLine = physicalLines[index];
            while (EndsWithLineContinuation(logicalLine) && index + 1 < physicalLines.Length)
            {
                logicalLine = logicalLine.TrimEnd();
                logicalLine = logicalLine[..^1];
                index++;
                logicalLine += physicalLines[index].TrimStart(' ', '\t');
            }

            if (TryParseValueLine(logicalLine.Trim(), format, currentKeyRisk, out var parsedValue, out var warning))
            {
                currentValues.Add(parsedValue!);
            }
            else if (warning is not null)
            {
                warnings.Add($"Line {startLine}: {warning}");
            }

            index++;
        }

        FlushCurrentKey();

        var highestRisk = RegRiskLevel.Low;
        foreach (var key in keys)
        {
            if (key.RiskLevel > highestRisk)
            {
                highestRisk = key.RiskLevel;
            }
        }

        var doc = new RegPreviewDocument(
            Format: format,
            Header: header,
            Keys: keys.AsReadOnly(),
            Warnings: warnings.AsReadOnly(),
            HighestRisk: highestRisk,
            SourceByteLength: sourceByteLength,
            SourcePath: sourcePath);

        return new RegParseResult(true, doc);
    }

    private static bool EndsWithLineContinuation(string line)
    {
        var trimmedEnd = line.TrimEnd();
        return trimmedEnd.Length > 0 && trimmedEnd[^1] == '\\';
    }

    private static (RegRiskLevel Level, List<string> Reasons) EvaluateKeyRisk(string keyPath, bool isDelete)
    {
        var reasons = new List<string>();
        var level = RegRiskLevel.Low;

        if (isDelete)
        {
            level = RegRiskLevel.High;
            reasons.Add("Deletes entire registry key");
        }

        var normalized = "\\" + keyPath.Replace('/', '\\').TrimStart('\\');
        foreach (var rule in KeyRiskRules)
        {
            if (ContainsPathSegment(normalized, rule.Token))
            {
                if (rule.Level > level)
                {
                    level = rule.Level;
                }

                if (!reasons.Contains(rule.Reason, StringComparer.Ordinal))
                {
                    reasons.Add(rule.Reason);
                }
            }
        }

        return (level, reasons);
    }

    private static bool ContainsPathSegment(string normalizedKeyPath, string token)
    {
        var searchStart = 0;
        while (searchStart < normalizedKeyPath.Length)
        {
            var idx = normalizedKeyPath.IndexOf(token, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            var endIdx = idx + token.Length;
            if (endIdx == normalizedKeyPath.Length || normalizedKeyPath[endIdx] == '\\')
            {
                return true;
            }

            searchStart = idx + 1;
        }

        return false;
    }

    private static bool TryParseValueLine(
        string line,
        RegFileFormat format,
        RegRiskLevel keyRisk,
        out RegPreviewValue? value,
        out string? warning)
    {
        value = null;
        warning = null;

        string name;
        bool isDefault;
        int equalsIndex;

        if (line.StartsWith("@=", StringComparison.Ordinal))
        {
            name = "(Default)";
            isDefault = true;
            equalsIndex = 1;
        }
        else if (line.StartsWith('"'))
        {
            if (!TryReadQuotedString(line, 0, out name, out var afterQuote))
            {
                warning = "Unterminated quoted value name.";
                return false;
            }

            isDefault = false;
            var pos = afterQuote;
            while (pos < line.Length && (line[pos] == ' ' || line[pos] == '\t'))
            {
                pos++;
            }

            if (pos >= line.Length || line[pos] != '=')
            {
                warning = $"Missing '=' after value name '{name}'.";
                return false;
            }

            equalsIndex = pos;
        }
        else
        {
            warning = $"Unrecognized value syntax: '{Truncate(line, 80)}'.";
            return false;
        }

        var rawData = line[(equalsIndex + 1)..].Trim();
        var (kind, displayData, isDelete) = ParseValueData(rawData, format);

        var reasons = new List<string>();
        var risk = keyRisk;
        if (isDelete)
        {
            if (risk < RegRiskLevel.Medium)
            {
                risk = RegRiskLevel.Medium;
            }

            reasons.Add("Deletes registry value");
        }

        if (!isDefault && HighRiskValueNames.Contains(name.Trim()))
        {
            risk = RegRiskLevel.High;
            reasons.Add($"High-risk persistence/hijack value '{name}'");
        }

        if (!isDelete && ContainsSuspiciousCommand(displayData))
        {
            if (risk < RegRiskLevel.Medium)
            {
                risk = RegRiskLevel.Medium;
            }

            reasons.Add("Value data invokes a scripting/execution host");
        }

        value = new RegPreviewValue(
            Name: name,
            IsDefault: isDefault,
            Kind: kind,
            RawData: rawData,
            DisplayData: displayData,
            IsDelete: isDelete,
            RiskLevel: risk,
            RiskReasons: reasons.AsReadOnly());

        return true;
    }

    private static bool ContainsSuspiciousCommand(string data)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            return false;
        }

        foreach (var token in SuspiciousCommandTokens)
        {
            if (data.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static (RegValueKind Kind, string DisplayData, bool IsDelete) ParseValueData(
        string rawData,
        RegFileFormat format)
    {
        if (rawData == "-")
        {
            return (RegValueKind.Delete, "(delete value)", true);
        }

        if (rawData.StartsWith('"'))
        {
            if (TryReadQuotedString(rawData, 0, out var unescaped, out _))
            {
                return (RegValueKind.String, unescaped, false);
            }

            return (RegValueKind.String, rawData, false);
        }

        if (rawData.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
        {
            var hex = rawData["dword:".Length..].Trim();
            if (uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var dword))
            {
                return (RegValueKind.DWord, $"0x{dword:x8} ({dword})", false);
            }

            return (RegValueKind.DWord, rawData, false);
        }

        if (rawData.StartsWith("hex:", StringComparison.OrdinalIgnoreCase))
        {
            var hexPayload = rawData["hex:".Length..];
            return (RegValueKind.Binary, FormatHexSummary(hexPayload), false);
        }

        if (rawData.StartsWith("hex(", StringComparison.OrdinalIgnoreCase))
        {
            var closeIdx = rawData.IndexOf("):", StringComparison.Ordinal);
            if (closeIdx > 4)
            {
                var typeCodeStr = rawData[4..closeIdx].Trim();
                var hexPayload = rawData[(closeIdx + 2)..];
                if (int.TryParse(typeCodeStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var typeCode))
                {
                    return typeCode switch
                    {
                        0 => (RegValueKind.None, FormatHexSummary(hexPayload), false),
                        1 => (RegValueKind.String, DecodeRegStringHex(hexPayload, format, multi: false), false),
                        2 => (RegValueKind.ExpandString, DecodeRegStringHex(hexPayload, format, multi: false), false),
                        3 => (RegValueKind.Binary, FormatHexSummary(hexPayload), false),
                        4 => (RegValueKind.DWord, DecodeDWordHex(hexPayload), false),
                        7 => (RegValueKind.MultiString, DecodeRegStringHex(hexPayload, format, multi: true), false),
                        0xB => (RegValueKind.QWord, DecodeQWordHex(hexPayload), false),
                        _ => (RegValueKind.OtherHex, $"hex({typeCode:x}): {FormatHexSummary(hexPayload)}", false),
                    };
                }
            }
        }

        return (RegValueKind.Unknown, rawData, false);
    }

    private static bool TryReadQuotedString(string text, int startIndex, out string result, out int nextIndex)
    {
        result = string.Empty;
        nextIndex = startIndex;

        if (startIndex >= text.Length || text[startIndex] != '"')
        {
            return false;
        }

        var sb = new StringBuilder();
        var i = startIndex + 1;
        while (i < text.Length)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                if (next is '"' or '\\')
                {
                    sb.Append(next);
                    i += 2;
                    continue;
                }
            }

            if (ch == '"')
            {
                result = sb.ToString();
                nextIndex = i + 1;
                return true;
            }

            sb.Append(ch);
            i++;
        }

        return false;
    }

    private static byte[] ParseHexBytes(string hexPayload)
    {
        var bytes = new List<byte>();
        var span = hexPayload.AsSpan();
        var start = 0;
        while (start < span.Length)
        {
            while (start < span.Length && (span[start] == ',' || char.IsWhiteSpace(span[start])))
            {
                start++;
            }

            var end = start;
            while (end < span.Length && span[end] != ',' && !char.IsWhiteSpace(span[end]))
            {
                end++;
            }

            if (end > start && byte.TryParse(span[start..end], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
            }

            start = end;
        }

        return [.. bytes];
    }

    private static string FormatHexSummary(string hexPayload)
    {
        var bytes = ParseHexBytes(hexPayload);
        if (bytes.Length == 0)
        {
            return "(empty)";
        }

        const int previewLimit = 16;
        var preview = string.Join(" ", bytes.Take(previewLimit).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return bytes.Length > previewLimit
            ? $"{preview} ... ({bytes.Length} bytes)"
            : preview;
    }

    private static string DecodeRegStringHex(string hexPayload, RegFileFormat format, bool multi)
    {
        var bytes = ParseHexBytes(hexPayload);
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        var decoded = format == RegFileFormat.RegEdit4
            ? Utf8Lenient.GetString(bytes)
            : Utf16LeLenient.GetString(bytes);

        if (multi)
        {
            var parts = decoded.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" | ", parts);
        }

        return decoded.TrimEnd('\0');
    }

    private static string DecodeDWordHex(string hexPayload)
    {
        var bytes = ParseHexBytes(hexPayload);
        if (bytes.Length == 4)
        {
            var val = BitConverter.ToUInt32(bytes, 0);
            return $"0x{val:x8} ({val})";
        }

        return FormatHexSummary(hexPayload);
    }

    private static string DecodeQWordHex(string hexPayload)
    {
        var bytes = ParseHexBytes(hexPayload);
        if (bytes.Length == 8)
        {
            var val = BitConverter.ToUInt64(bytes, 0);
            return $"0x{val:x16} ({val})";
        }

        return FormatHexSummary(hexPayload);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";
}
