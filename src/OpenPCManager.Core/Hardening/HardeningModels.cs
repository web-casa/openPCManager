namespace OpenPCManager.Core.Hardening;

public enum HardeningScope { CurrentUser, Machine }

public enum HardeningState { Hardened, Weak, NotApplicable, Unknown }

public enum HardeningActionStatus
{
    Applied,
    Restored,
    AlreadyInState,
    NotApplicable,
    TamperProtected,
    RequiresInstalledBuild,
    BackupFailed,
    VerifyFailed,
    AccessDenied,
    Failed,
}

public sealed record HardeningDefinition(string Id, HardeningScope Scope, bool UsesDefender);

public sealed record HardeningItem(
    string Id,
    HardeningScope Scope,
    HardeningState State,
    bool CanApply,
    bool CanRestore,
    bool RequiresInstalledBuild,
    bool HasBackup,
    int? ObservedRawValue = null);

public sealed record HardeningBackupRecord(
    string Id,
    HardeningScope Scope,
    bool HadPriorValue,
    int? PriorDwordValue,
    DateTimeOffset RecordedAt);

public sealed record HardeningChangeRequest(string Id, bool Restore);

public sealed record HardeningChangeResult(string Id, HardeningActionStatus Status, string? Detail = null);

/// <summary>Curated home-PC hardening allow-list. Only these fixed IDs are accepted anywhere.</summary>
public static class HardeningCatalog
{
    public const string ExplorerExtensions = "explorer.extensions";
    public const string ExplorerAutoRun = "explorer.autorun";
    public const string DefenderPua = "defender.pua";
    public const string DefenderMaps = "defender.maps";
    public const string DefenderNetwork = "defender.network";
    public const string RdpDisable = "rdp.disable";

    public static IReadOnlyList<HardeningDefinition> All { get; } =
    [
        new(ExplorerExtensions, HardeningScope.CurrentUser, UsesDefender: false),
        new(ExplorerAutoRun, HardeningScope.CurrentUser, UsesDefender: false),
        new(DefenderPua, HardeningScope.Machine, UsesDefender: true),
        new(DefenderMaps, HardeningScope.Machine, UsesDefender: true),
        new(DefenderNetwork, HardeningScope.Machine, UsesDefender: true),
        new(RdpDisable, HardeningScope.Machine, UsesDefender: false),
    ];

    private static readonly Dictionary<string, HardeningDefinition> ById =
        All.ToDictionary(d => d.Id, StringComparer.Ordinal);

    public static bool IsValidId(string? id) => id is not null && ById.ContainsKey(id);

    public static bool IsUserItem(string? id) =>
        id is not null && ById.TryGetValue(id, out var def) && def.Scope == HardeningScope.CurrentUser;

    public static bool IsMachineHelperItem(string? id) =>
        id is DefenderMaps or DefenderNetwork or RdpDisable;

    public static HardeningDefinition? Find(string? id) =>
        id is not null && ById.TryGetValue(id, out var def) ? def : null;

    public static int TargetDwordFor(string id) => id switch
    {
        ExplorerExtensions => 0,
        ExplorerAutoRun => 255,
        DefenderMaps => 2,
        DefenderNetwork => 1,
        RdpDisable => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    public static bool IsHardenedRawValue(string id, bool hadValue, int? rawValue) => id switch
    {
        ExplorerExtensions => hadValue && rawValue == 0,
        ExplorerAutoRun => hadValue && rawValue == 255,
        DefenderPua => hadValue && rawValue == 1,
        DefenderMaps => hadValue && rawValue is 1 or 2,
        DefenderNetwork => hadValue && rawValue == 1,
        RdpDisable => hadValue && rawValue == 1,
        _ => false,
    };
}

public interface IHardeningReader
{
    IReadOnlyList<HardeningItem> ReadAll(
        bool isInstalledBuild,
        Func<string, bool> hasMachineBackup,
        Func<bool> hasPuaBackup,
        SecurityFacts? preloadedFacts = null);
}

public interface IUserHardeningWriter
{
    bool TryReadUserDword(string id, out bool hadValue, out int? value);
    void WriteUserDword(string id, int? value);
}
