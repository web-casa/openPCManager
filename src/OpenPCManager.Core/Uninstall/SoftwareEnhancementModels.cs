namespace OpenPCManager.Core.Uninstall;

/// <summary>
/// Flags explaining why a desktop uninstall registry entry looks orphaned or broken.
/// </summary>
[Flags]
public enum ZombieReason
{
    None = 0,
    MissingUninstaller = 1 << 0,
    MissingInstallLocation = 1 << 1,
    InvalidUninstallCommand = 1 << 2,
    UnsignedOrUntrustedBinary = 1 << 3,
}

/// <summary>
/// Read-only Authenticode verification outcome for an executable binary.
/// </summary>
public enum AuthenticodeStatus
{
    NotChecked,
    Valid,
    ValidMicrosoft,
    Unsigned,
    Untrusted,
    Unavailable,
}

/// <summary>
/// Candidate orphaned or broken desktop uninstall entry reported by <see cref="IZombieUninstallerDetector"/>.
/// Detection is strictly read-only and never removes registry keys or files.
/// </summary>
public sealed record ZombieUninstallEntry(
    string RegistryKeyPath,
    AppRegistryScope Scope,
    string DisplayName,
    string Publisher,
    string Version,
    string? InstallLocation,
    string? UninstallString,
    AuthenticodeStatus SignatureStatus,
    ZombieReason Reason,
    string? Detail = null);

public enum WinGetAvailabilityStatus
{
    Available,
    NotInstalled,
    Unavailable,
}

public sealed record WinGetAvailability(
    WinGetAvailabilityStatus Status,
    string? ExecutablePath = null,
    string? Detail = null);

public sealed record WinGetUpgradeItem(
    string Name,
    string Id,
    string InstalledVersion,
    string AvailableVersion,
    string Source);

public sealed record WinGetCheckResult(
    bool Succeeded,
    IReadOnlyList<WinGetUpgradeItem> Items,
    int ExitCode,
    string Error,
    bool TimedOut = false,
    bool Cancelled = false,
    string? Detail = null);

public sealed record WinGetUpgradeResult(
    bool Succeeded,
    string PackageId,
    int ExitCode,
    string Output,
    string Error,
    bool TimedOut = false,
    bool Cancelled = false,
    string? Detail = null);

public sealed record RestorePointResult(
    bool Succeeded,
    string Description,
    int? SequenceNumber = null,
    string? Detail = null);

/// <summary>
/// Strict validation and argument construction rules for invoking <c>winget.exe</c>.
/// Always produces argument arrays for <c>ProcessStartInfo.ArgumentList</c> and never shell strings.
/// </summary>
public static class WinGetPolicy
{
    public const int MaxPackageIdLength = 128;

    private static readonly char[] ForbiddenChars =
    [
        ';', '|', '&', '<', '>', '^', '%', '$', '!',
        '(', ')', '[', ']', '{', '}', '"', '\'', '`',
        '/', '\\', '*', '?', ':', '=', ',', '@', '#', '~',
    ];

    /// <summary>
    /// Validates a WinGet package identifier (e.g. <c>Microsoft.VisualStudioCode</c>, <c>7zip.7zip</c>, <c>Git.Git</c>).
    /// Rejects null/empty/whitespace, leading <c>-</c> or <c>.</c>, trailing <c>.</c>, <c>..</c>,
    /// quotes, shell metacharacters, path separators, and control characters.
    /// </summary>
    public static bool IsValidPackageId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxPackageIdLength)
        {
            return false;
        }

        if (id[0] is '-' or '.' || id[^1] is '.')
        {
            return false;
        }

        if (id.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in id)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                return false;
            }

            if (Array.IndexOf(ForbiddenChars, ch) >= 0)
            {
                return false;
            }

            var allowed = (ch >= 'A' && ch <= 'Z')
                || (ch >= 'a' && ch <= 'z')
                || (ch >= '0' && ch <= '9')
                || ch is '.' or '_' or '-' or '+';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Builds safe argument array for listing available WinGet upgrades without interactivity.
    /// </summary>
    public static string[] BuildCheckUpgradesArgs() =>
        ["upgrade", "--accept-source-agreements", "--disable-interactivity"];

    /// <summary>
    /// Builds safe argument array for upgrading a single validated WinGet package ID.
    /// </summary>
    public static string[] BuildUpgradeArgs(
        string packageId,
        bool exact = true,
        bool acceptPackageAgreements = false,
        bool acceptSourceAgreements = false)
    {
        if (!IsValidPackageId(packageId))
        {
            throw new ArgumentException("Invalid WinGet package ID.", nameof(packageId));
        }

        var args = new List<string>(7)
        {
            "upgrade",
            "--id",
            packageId,
        };

        if (exact)
        {
            args.Add("--exact");
        }

        args.Add("--disable-interactivity");

        if (acceptSourceAgreements)
        {
            args.Add("--accept-source-agreements");
        }

        if (acceptPackageAgreements)
        {
            args.Add("--accept-package-agreements");
        }

        return [.. args];
    }
}

/// <summary>
/// Offline-by-default WinGet integration. Implementations must not perform network calls
/// unless <see cref="CheckUpgradesAsync"/> or <see cref="UpgradePackageAsync"/> is explicitly called.
/// </summary>
public interface IWinGetService
{
    WinGetAvailability GetAvailability();

    Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default);

    Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default);
}

/// <summary>
/// Read-only detector that flags potentially orphaned or broken desktop uninstall entries.
/// </summary>
public interface IZombieUninstallerDetector
{
    IReadOnlyList<ZombieUninstallEntry> Detect(
        IReadOnlyList<InstalledSoftware> entries,
        bool checkSignatures = false,
        CancellationToken cancel = default);
}

/// <summary>
/// Optional Windows System Restore point creator used before major system changes.
/// </summary>
public interface IRestorePointService
{
    Task<RestorePointResult> CreateRestorePointAsync(string description, CancellationToken cancel = default);
}
