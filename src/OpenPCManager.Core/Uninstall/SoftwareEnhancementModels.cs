using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Clean;
using OpenPCManager.Core.Scan;

namespace OpenPCManager.Core.Uninstall;

public enum WinGetActionKind
{
    Install,
    Upgrade,
}

public sealed record WinGetActionRequest(
    WinGetActionKind Kind,
    string PackageId,
    string DisplayName,
    bool AcceptPackageAgreements = false,
    bool AcceptSourceAgreements = false);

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

    /// <summary>
    /// Builds safe argument array for installing a single validated WinGet package ID.
    /// Never passes silent agreement flags unless explicitly requested by the caller.
    /// </summary>
    public static string[] BuildInstallArgs(
        string packageId,
        bool acceptPackageAgreements = false,
        bool acceptSourceAgreements = false)
    {
        if (!IsValidPackageId(packageId))
        {
            throw new ArgumentException("Invalid WinGet package ID.", nameof(packageId));
        }

        var args = new List<string>(7)
        {
            "install",
            "--id",
            packageId,
            "--exact",
            "--disable-interactivity",
        };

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
/// unless <see cref="CheckUpgradesAsync"/>, <see cref="UpgradePackageAsync(string, CancellationToken)"/>,
/// or <see cref="InstallPackageAsync"/> is explicitly called.
/// </summary>
public interface IWinGetService
{
    WinGetAvailability GetAvailability();

    Task<WinGetCheckResult> CheckUpgradesAsync(CancellationToken cancel = default);

    Task<WinGetUpgradeResult> UpgradePackageAsync(string packageId, CancellationToken cancel = default);

    Task<WinGetUpgradeResult> UpgradePackageAsync(
        string packageId,
        bool acceptPackageAgreements,
        bool acceptSourceAgreements,
        CancellationToken cancel = default) =>
        UpgradePackageAsync(packageId, cancel);

    Task<WinGetUpgradeResult> InstallPackageAsync(
        string packageId,
        bool acceptPackageAgreements = false,
        bool acceptSourceAgreements = false,
        CancellationToken cancel = default) =>
        Task.FromResult(new WinGetUpgradeResult(
            Succeeded: false,
            PackageId: packageId ?? "",
            ExitCode: -1,
            Output: "",
            Error: "WinGet install is not supported by this service implementation.",
            Detail: "Not supported."));
}

/// <summary>
/// Executes approved one-time WinGet install or upgrade actions with optional <see cref="OperationJournal"/> logging.
/// </summary>
public sealed class WinGetActionEngine
{
    private readonly IWinGetService _service;
    private readonly TimeProvider _clock;
    private readonly OperationJournal? _journal;

    public WinGetActionEngine(IWinGetService service, TimeProvider? clock = null, OperationJournal? journal = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _clock = clock ?? TimeProvider.System;
        _journal = journal;
    }

    public async Task<WinGetUpgradeResult> ExecuteAsync(ApprovedWinGetAction approval, CancellationToken cancel = default)
    {
        var startedAt = ValidateAndConsume(approval);
        var request = approval.Request;
        var ruleId = request.Kind == WinGetActionKind.Install ? "winget.install" : "winget.upgrade";

        using var writer = TryBeginJournal(startedAt, ruleId);
        writer?.RecordIntent(1, ruleId, request.PackageId, CleanAction.Delete, 0);

        WinGetUpgradeResult result;
        try
        {
            result = request.Kind switch
            {
                WinGetActionKind.Install => await _service.InstallPackageAsync(
                    request.PackageId,
                    request.AcceptPackageAgreements,
                    request.AcceptSourceAgreements,
                    cancel).ConfigureAwait(false),
                WinGetActionKind.Upgrade => await _service.UpgradePackageAsync(
                    request.PackageId,
                    request.AcceptPackageAgreements,
                    request.AcceptSourceAgreements,
                    cancel).ConfigureAwait(false),
                _ => new WinGetUpgradeResult(false, request.PackageId, -1, "", "Unsupported WinGet action."),
            };
        }
        catch (OperationCanceledException)
        {
            writer?.RecordResult(1, new FileCleanResult(ruleId, request.PackageId, CleanAction.Delete, CleanOutcome.Cancelled, CleanReason.Cancelled, 0, 0));
            writer?.RecordFinish(_clock.GetUtcNow(), cancelled: true, 0, 0, null);
            throw;
        }
        catch (Exception ex)
        {
            writer?.RecordResult(1, new FileCleanResult(ruleId, request.PackageId, CleanAction.Delete, CleanOutcome.Failed, CleanReason.Unreadable, 0, 0));
            writer?.RecordFinish(_clock.GetUtcNow(), cancelled: false, 0, 0, null);
            return new WinGetUpgradeResult(false, request.PackageId, -1, "", ex.Message, Detail: ex.Message);
        }

        var outcome = result.Cancelled
            ? CleanOutcome.Cancelled
            : result.Succeeded
                ? CleanOutcome.Deleted
                : CleanOutcome.Failed;
        var reason = result.Cancelled
            ? CleanReason.Cancelled
            : result.Succeeded
                ? CleanReason.None
                : CleanReason.Unreadable;

        writer?.RecordResult(1, new FileCleanResult(ruleId, request.PackageId, CleanAction.Delete, outcome, reason, 0, 0));
        writer?.RecordFinish(_clock.GetUtcNow(), result.Cancelled, 0, 0, null);
        return result;
    }

    private OperationJournalWriter? TryBeginJournal(DateTimeOffset startedAt, string ruleId)
    {
        if (_journal is null)
        {
            return null;
        }

        try
        {
            return _journal.Begin(Guid.NewGuid(), Guid.NewGuid(), ruleId, startedAt, 1, [ruleId], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private DateTimeOffset ValidateAndConsume(ApprovedWinGetAction approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = _clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt || !ApprovalGate.IsValidWinGetActionRequest(approval.Request))
        {
            throw new InvalidOperationException("The WinGet action approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashWinGetAction(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The WinGet action approval is no longer valid.");
        }

        return now;
    }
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
