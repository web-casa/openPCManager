using OpenPCManager.Core.Scan;
using OpenPCManager.Core.Space;

namespace OpenPCManager.Core.Tidy;

public enum TidyItemKind
{
    EmptyDirectory = 1,
    BrokenShortcut = 2,
}

public sealed record TidyCandidate(
    string Id,
    TidyItemKind Kind,
    string Name,
    string FullPath,
    string ParentDirectory,
    string? BrokenTargetHint,
    DateTimeOffset ModifiedUtc);

public sealed record TidyScanSnapshot(
    DateTimeOffset CapturedAt,
    string RootPath,
    TidyItemKind ScopeKind,
    IReadOnlyList<TidyCandidate> Items,
    int SkippedProtected,
    int SkippedLinks,
    int SkippedInaccessible,
    bool Truncated);

public sealed record TidyRecycleTarget(
    string FullPath,
    TidyItemKind Kind,
    FileIdentity? ExpectedIdentity = null,
    long ExpectedBytes = 0,
    DateTimeOffset ExpectedModifiedUtc = default);

public sealed record TidyRecycleResult(
    string FullPath,
    TidyItemKind Kind,
    RecycleFileOutcome Outcome,
    RecycleFileReason Reason);

public sealed record TidyRecycleSummary(
    Guid OperationId,
    TidyItemKind Kind,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Cancelled,
    IReadOnlyList<TidyRecycleResult> Items);

public sealed record ShortcutTargetInfo(
    bool IsLocalPath,
    string? TargetPath,
    bool IsUnsupportedOrSpecial);

public interface IShortcutTargetResolver
{
    ShortcutTargetInfo Resolve(string lnkPath);
}
