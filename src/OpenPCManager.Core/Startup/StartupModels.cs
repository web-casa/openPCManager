using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Startup;

public enum StartupSourceKind
{
    RegistryCurrentUserRun,
    RegistryCurrentUserRunOnce,
    StartupFolderCurrentUser,
    ScheduledTaskCurrentUser,
    RegistryMachineRun,
    StartupFolderMachine,
    ScheduledTaskMachine,
}

public enum StartupScope { CurrentUser, Machine }

public enum StartupEntryState { Enabled, Disabled }

public enum StartupChangeStatus
{
    Changed,
    Restored,
    AlreadyInState,
    Protected,
    RequiresElevation,
    NotFound,
    BackupFailed,
    AccessDenied,
    VerifyFailed,
    Failed,
}

public sealed record StartupEntry(
    string Id, string Name, string Command, StartupSourceKind Source, StartupScope Scope,
    StartupEntryState State, bool IsProtected, bool RequiresElevation, string Location,
    string ValueName, string? TaskPath = null);

public sealed record StartupChangeRequest(string EntryId, StartupEntryState TargetState);

public sealed record StartupBackupRecord(
    string EntryId, string Name, StartupSourceKind Source, string Location, string ValueName,
    string? TaskPath, bool HadPriorApprovedValue, string? PriorApprovedBase64,
    bool? PriorTaskEnabled, DateTimeOffset BackedUpAt);

public sealed record StartupChangeItemResult(
    string EntryId, string Name, StartupEntryState TargetState, StartupChangeStatus Status);

public sealed record StartupChangeSummary(
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, int SucceededCount,
    int SkippedCount, int FailedCount, IReadOnlyList<StartupChangeItemResult> Results);

public interface IStartupReader
{
    IReadOnlyList<StartupEntry> ListAll();
}

/// <summary>
/// Modifies only current-user startup state via reversible Windows mechanisms
/// (<c>StartupApproved</c> binary values or Scheduled Task <c>Enabled</c>). Never deletes entries.
/// </summary>
public interface IStartupWriter
{
    bool TryReadApprovedBytes(StartupSourceKind source, string valueName, out byte[]? priorBytes);
    void WriteApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes);
    bool TryReadTaskEnabled(string taskPath, out bool enabled);
    void WriteTaskEnabled(string taskPath, bool enabled);
}

public static class StartupPolicy
{
    private static readonly string[] ProtectedTokens =
    [
        "securityhealth", "windowsdefender", "msmpeng", "ctfmon", "conhost",
        "svchost", "rtkauduservice", "igfx", "nvcontainer", "amdrsserv",
    ];

    public static string MakeId(StartupSourceKind source, string location, string valueName)
    {
        var key = $"{source}\n{location.ToLowerInvariant()}\n{valueName.ToLowerInvariant()}";
        return "st-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    public static bool IsValidEntryId(string? id) =>
        id is { Length: 19 }
        && id.StartsWith("st-", StringComparison.Ordinal)
        && id.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static bool IsProtected(StartupSourceKind source, string name, string command, string? taskPath)
    {
        if (taskPath is not null && taskPath.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var combined = $"{name} {command}".ToLowerInvariant();
        return ProtectedTokens.Any(t => combined.Contains(t, StringComparison.Ordinal));
    }

    /// <summary>Windows StartupApproved rule: absent or even first byte means Enabled; odd means Disabled.</summary>
    public static StartupEntryState ParseApprovedState(byte[]? approvedBytes) =>
        approvedBytes is null || approvedBytes.Length < 1 || (approvedBytes[0] & 1) == 0
            ? StartupEntryState.Enabled
            : StartupEntryState.Disabled;

    public static byte[] BuildDisabledApprovedBytes(DateTimeOffset now)
    {
        var bytes = new byte[12];
        bytes[0] = 0x03;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(4, 8), now.ToFileTime());
        return bytes;
    }

    public static byte[] BuildEnabledApprovedBytes()
    {
        var bytes = new byte[12];
        bytes[0] = 0x02;
        return bytes;
    }

    public static bool IsRegistryOrFolder(StartupSourceKind source) =>
        source is StartupSourceKind.RegistryCurrentUserRun
            or StartupSourceKind.RegistryCurrentUserRunOnce
            or StartupSourceKind.StartupFolderCurrentUser;
}
