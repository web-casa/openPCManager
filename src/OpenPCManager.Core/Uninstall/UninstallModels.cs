using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenPCManager.Core.Uninstall;

public enum AppInstallKind { Desktop, Store }

public enum AppRegistryScope { CurrentUser, LocalMachine64, LocalMachine32, StoreCurrentUser }

public enum UninstallStatus
{
    Launched,
    Completed,
    BlockedElevated,
    Protected,
    NotFound,
    InvalidCommand,
    Cancelled,
    Failed,
}

public sealed record InstalledSoftware(
    string Id,
    string Name,
    string Publisher,
    string Version,
    AppInstallKind Kind,
    AppRegistryScope Scope,
    long EstimatedBytes,
    DateTimeOffset? InstalledOn,
    string? InstallLocation,
    string? UninstallCommand,
    string? PackageFullName,
    bool IsProtected,
    string? RegistryKeyName = null,
    string? QuietUninstallCommand = null,
    string? HelpLink = null,
    string? IconLocation = null);

public sealed record UninstallCommandSpec(string FilePath, string Arguments, bool IsMsi);

public sealed record UninstallResult(string AppId, string Name, UninstallStatus Status, string? Detail = null);

public interface IInstalledAppReader
{
    IReadOnlyList<InstalledSoftware> ListAll();
}

/// <summary>
/// Launches a software vendor's own uninstaller (or <c>Remove-AppxPackage</c> for Store apps)
/// at the current non-elevated privilege level. Never runs silent batch uninstall or uses Helper.
/// </summary>
public interface IUninstallLauncher
{
    UninstallResult Launch(InstalledSoftware app, UninstallCommandSpec? desktopSpec, CancellationToken cancel = default);
}

public static partial class UninstallPolicy
{
    private static readonly string[] BlockedShellHosts =
    [
        "cmd.exe", "powershell.exe", "pwsh.exe", "mshta.exe", "wscript.exe", "cscript.exe",
        "rundll32.exe", "regsvr32.exe", "reg.exe", "wmic.exe", "msbuild.exe",
        "installutil.exe", "certutil.exe", "bitsadmin.exe",
    ];

    private static readonly string[] ProtectedStorePrefixes =
    [
        "Microsoft.SecHealthUI_",
        "Microsoft.WindowsStore_",
        "Microsoft.StorePurchaseApp_",
        "Microsoft.DesktopAppInstaller_",
        "Microsoft.Winget.Source_",
        "Microsoft.LanguageExperiencePack",
        "Microsoft.VCLibs",
        "Microsoft.UI.Xaml",
        "Microsoft.WindowsAppRuntime",
        "Microsoft.NET.",
        "Microsoft.Services.Store",
        "Microsoft.Windows.",
        "MicrosoftWindows.",
        "Windows.",
    ];

    private static readonly char[] ForbiddenShellChars = ['&', '|', ';', '>', '<', '`'];

    [GeneratedRegex(@"(?:^|\s)/[IXix]\s*\{([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}", RegexOptions.CultureInvariant)]
    private static partial Regex MsiGuidRegex();

    public static string MakeId(AppRegistryScope scope, string keyOrPackage)
    {
        var key = $"{scope}\n{keyOrPackage.ToLowerInvariant()}";
        return "app-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    public static bool IsValidAppId(string? id) =>
        id is { Length: 20 }
        && id.StartsWith("app-", StringComparison.Ordinal)
        && id.AsSpan(4).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static bool IsValidStorePackageFullName(string? name)
    {
        if (name is null || name.Length is < 5 or > 180)
        {
            return false;
        }

        if (!name.Contains('_') || name.Contains("..") || name[0] is '.' or '-' || name[^1] is '.' or '-')
        {
            return false;
        }

        foreach (var ch in name)
        {
            var ok = (ch >= 'A' && ch <= 'Z')
                || (ch >= 'a' && ch <= 'z')
                || (ch >= '0' && ch <= '9')
                || ch is '.' or '_' or '+' or '-';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsProtectedStorePackage(string? packageFullName)
    {
        if (string.IsNullOrWhiteSpace(packageFullName))
        {
            return true;
        }

        if (packageFullName.EndsWith("_cw5n1h2txyewy", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ProtectedStorePrefixes.Any(prefix =>
            packageFullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryParseDesktopUninstallCommand(
        string? rawCommand,
        Func<string, bool> fileExists,
        Func<string, string?> expandEnv,
        string systemDirectory,
        out UninstallCommandSpec? spec)
    {
        ArgumentNullException.ThrowIfNull(fileExists);
        ArgumentNullException.ThrowIfNull(expandEnv);
        spec = null;

        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            return false;
        }

        var trimmed = rawCommand.Trim();
        if (trimmed.Any(char.IsControl) || trimmed.IndexOfAny(ForbiddenShellChars) >= 0)
        {
            return false;
        }

        // Reject obvious MSI commands first and rebuild strictly as System32\msiexec.exe /X{GUID}.
        var firstToken = ExtractFirstToken(trimmed, out _);
        if (firstToken is not null
            && (firstToken.Equals("msiexec", StringComparison.OrdinalIgnoreCase)
                || firstToken.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(firstToken).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)))
        {
            var match = MsiGuidRegex().Match(trimmed);
            if (!match.Success || string.IsNullOrWhiteSpace(systemDirectory))
            {
                return false;
            }

            var guid = "{" + match.Groups[1].Value.ToUpperInvariant() + "}";
            var msiExe = Path.Combine(systemDirectory, "msiexec.exe");
            spec = new UninstallCommandSpec(msiExe, $"/X{guid}", IsMsi: true);
            return true;
        }

        string exePath;
        string args;
        if (trimmed.StartsWith('"'))
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote <= 1)
            {
                return false;
            }

            exePath = trimmed[1..closeQuote].Trim();
            args = trimmed[(closeQuote + 1)..].Trim();
        }
        else
        {
            // Support unquoted paths with spaces by finding the first .exe boundary.
            var exeIdx = FindUnquotedExeBoundary(trimmed);
            if (exeIdx < 0)
            {
                return false;
            }

            exePath = trimmed[..(exeIdx + 4)].Trim();
            args = trimmed[(exeIdx + 4)..].Trim();
        }

        var expanded = expandEnv(exePath);
        if (string.IsNullOrWhiteSpace(expanded) || expanded.Contains('%') || !Path.IsPathFullyQualified(expanded))
        {
            return false;
        }

        if (!expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = Path.GetFileName(expanded);
        if (BlockedShellHosts.Any(h => fileName.Equals(h, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!fileExists(expanded))
        {
            return false;
        }

        spec = new UninstallCommandSpec(expanded, args, IsMsi: false);
        return true;
    }

    public static bool TryParseIconLocation(
        string? raw,
        Func<string, string?> expandEnv,
        out string filePath,
        out int iconIndex)
    {
        ArgumentNullException.ThrowIfNull(expandEnv);
        filePath = "";
        iconIndex = 0;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Any(char.IsControl))
        {
            return false;
        }

        string pathPart;
        if (trimmed.StartsWith('"'))
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote <= 1)
            {
                return false;
            }

            pathPart = trimmed[1..closeQuote].Trim();
            var remainder = trimmed[(closeQuote + 1)..].Trim();
            if (remainder.Length > 0)
            {
                if (!remainder.StartsWith(',')
                    || !int.TryParse(remainder[1..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out iconIndex))
                {
                    return false;
                }
            }
            else
            {
                // Handle quoted "C:\path\app.exe,0" where the index is inside the quotes.
                var innerComma = pathPart.LastIndexOf(',');
                if (innerComma > 0
                    && int.TryParse(pathPart[(innerComma + 1)..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var innerIdx))
                {
                    iconIndex = innerIdx;
                    pathPart = pathPart[..innerComma].Trim();
                }
            }
        }
        else
        {
            var lastComma = trimmed.LastIndexOf(',');
            if (lastComma > 0
                && int.TryParse(trimmed[(lastComma + 1)..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedIdx))
            {
                iconIndex = parsedIdx;
                pathPart = trimmed[..lastComma].Trim();
            }
            else
            {
                pathPart = trimmed;
            }
        }

        if (string.IsNullOrWhiteSpace(pathPart))
        {
            return false;
        }

        var expanded = expandEnv(pathPart);
        if (string.IsNullOrWhiteSpace(expanded)
            || expanded.Contains('%')
            || expanded.StartsWith(@"\\", StringComparison.Ordinal)
            || expanded.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(expanded)
            || (Uri.TryCreate(expanded, UriKind.Absolute, out var uri) && uri.IsUnc))
        {
            return false;
        }

        filePath = expanded;
        return true;
    }

    public static bool TryCompressMsiProductCode(string? productGuid, out string compressed)
    {
        compressed = "";
        if (string.IsNullOrWhiteSpace(productGuid) || !Guid.TryParse(productGuid.Trim(), out var guid))
        {
            return false;
        }

        var hex = guid.ToString("N").ToUpperInvariant();
        Span<char> buf = stackalloc char[32];
        for (var i = 0; i < 8; i++)
        {
            buf[i] = hex[7 - i];
        }

        for (var i = 0; i < 4; i++)
        {
            buf[8 + i] = hex[11 - i];
        }

        for (var i = 0; i < 4; i++)
        {
            buf[12 + i] = hex[15 - i];
        }

        for (var i = 16; i < 32; i += 2)
        {
            buf[i] = hex[i + 1];
            buf[i + 1] = hex[i];
        }

        compressed = new string(buf);
        return true;
    }

    private static string? ExtractFirstToken(string input, out string rest)
    {
        if (input.StartsWith('"'))
        {
            var close = input.IndexOf('"', 1);
            if (close <= 1)
            {
                rest = "";
                return null;
            }

            rest = input[(close + 1)..].Trim();
            return input[1..close].Trim();
        }

        var space = input.IndexOfAny([' ', '\t']);
        if (space < 0)
        {
            rest = "";
            return input;
        }

        rest = input[(space + 1)..].Trim();
        return input[..space];
    }

    private static int FindUnquotedExeBoundary(string input)
    {
        var idx = 0;
        while (idx < input.Length)
        {
            var found = input.IndexOf(".exe", idx, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return -1;
            }

            var end = found + 4;
            if (end == input.Length || char.IsWhiteSpace(input[end]))
            {
                return found;
            }

            idx = end;
        }

        return -1;
    }
}

/// <summary>
/// Validates one-time uninstall approvals, blocks elevated launches, re-checks installed software
/// identity against live inventory, and delegates to the vendor uninstaller or Store removal API.
/// </summary>
public sealed class UninstallEngine(
    IInstalledAppReader reader,
    IUninstallLauncher launcher,
    Func<bool> isElevated,
    Func<string, bool> fileExists,
    Func<string, string?> expandEnv,
    string systemDirectory,
    TimeProvider clock)
{
    public UninstallResult Execute(ApprovedUninstall approval, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || !UninstallPolicy.IsValidAppId(approval.AppId))
        {
            throw new InvalidOperationException("The uninstall approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashUninstallTarget(approval.AppId, approval.ExpectedCommandOrPackage);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The uninstall approval is no longer valid.");
        }

        if (isElevated())
        {
            return new(approval.AppId, approval.AppName, UninstallStatus.BlockedElevated, "Cannot launch uninstallers while elevated.");
        }

        var live = reader.ListAll().FirstOrDefault(a => string.Equals(a.Id, approval.AppId, StringComparison.Ordinal));
        if (live is null)
        {
            return new(approval.AppId, approval.AppName, UninstallStatus.NotFound, "Application is no longer installed.");
        }

        var liveToken = live.Kind == AppInstallKind.Store ? (live.PackageFullName ?? "") : (live.UninstallCommand ?? "");
        if (!string.Equals(liveToken, approval.ExpectedCommandOrPackage, StringComparison.Ordinal))
        {
            return new(live.Id, live.Name, UninstallStatus.NotFound, "Application uninstall entry changed since confirmation.");
        }

        if (live.IsProtected)
        {
            return new(live.Id, live.Name, UninstallStatus.Protected, "Protected system component cannot be uninstalled.");
        }

        if (live.Kind == AppInstallKind.Store)
        {
            if (!UninstallPolicy.IsValidStorePackageFullName(live.PackageFullName)
                || UninstallPolicy.IsProtectedStorePackage(live.PackageFullName))
            {
                return new(live.Id, live.Name, UninstallStatus.InvalidCommand, "Store package identifier is invalid or protected.");
            }

            return launcher.Launch(live, desktopSpec: null, cancel);
        }

        if (!UninstallPolicy.TryParseDesktopUninstallCommand(live.UninstallCommand, fileExists, expandEnv, systemDirectory, out var spec)
            || spec is null)
        {
            return new(live.Id, live.Name, UninstallStatus.InvalidCommand, "Uninstall command could not be validated safely.");
        }

        return launcher.Launch(live, spec, cancel);
    }
}
