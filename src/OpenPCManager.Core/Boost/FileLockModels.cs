namespace OpenPCManager.Core.Boost;

/// <summary>Application category reported by Windows Restart Manager (<c>RM_APP_TYPE</c>).</summary>
public enum FileLockAppType
{
    Unknown = 0,
    MainWindow = 1,
    OtherWindow = 2,
    Service = 3,
    Explorer = 4,
    Console = 5,
    Critical = 1000,
}

/// <summary>Read-only description of a process holding a lock on a queried file.</summary>
public sealed record FileLockProcessInfo(
    int Pid,
    string ApplicationName,
    string ServiceShortName,
    FileLockAppType AppType,
    bool Restartable,
    string? ExecutablePath,
    bool IsProtected);

/// <summary>Result of a read-only file lock query.</summary>
public sealed record FileLockQueryResult(
    string TargetPath,
    bool Succeeded,
    IReadOnlyList<FileLockProcessInfo> Lockers,
    string? ErrorMessage = null,
    bool NeedsReboot = false);

/// <summary>Read-only service that identifies processes locking a local file.</summary>
public interface IFileLockFinder
{
    FileLockQueryResult FindLockers(string path, CancellationToken cancel = default);
}
