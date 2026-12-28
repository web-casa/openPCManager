using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using OpenPCManager.Core.Network;

namespace OpenPCManager.Windows;

/// <summary>
/// Windows Firewall auditor and reversible rule toggle backed by <c>HNetCfg.FwPolicy2</c> COM
/// late-binding via reflection. Requires no extra COM references in the project file.
/// </summary>
public sealed class FirewallAuditor(FirewallBackupStore? backupStore = null) : IFirewallAuditor
{
    private const string PolicyProgId = "HNetCfg.FwPolicy2";
    private const int HResultAccessDenied = unchecked((int)0x80070005);

    private const int NetFwRuleDirIn = 1;
    private const int NetFwRuleDirOut = 2;
    private const int NetFwActionBlock = 0;
    private const int NetFwActionAllow = 1;

    private readonly FirewallBackupStore _backupStore = backupStore ?? new FirewallBackupStore(FirewallBackupStore.DefaultPath);

    public Task<FirewallAuditSnapshot> AuditAsync(
        int maxRules = FirewallPolicy.DefaultMaxRules,
        CancellationToken cancellationToken = default)
    {
        var cap = Math.Clamp(maxRules, 0, 10_000);
        return Task.Run(() => AuditCore(cap, cancellationToken), cancellationToken);
    }

    public Task<FirewallToggleResult> SetRuleEnabledAsync(
        string ruleName,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ruleName))
        {
            return Task.FromResult(new FirewallToggleResult(
                Succeeded: false,
                RuleName: ruleName ?? string.Empty,
                AppliedEnabled: null,
                Error: "Rule name cannot be empty."));
        }

        return Task.Run(() => SetRuleEnabledCore(ruleName.Trim(), enabled, cancellationToken), cancellationToken);
    }

    public Task<FirewallToggleResult> RestoreRuleAsync(
        string ruleName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ruleName))
        {
            return Task.FromResult(new FirewallToggleResult(
                Succeeded: false,
                RuleName: ruleName ?? string.Empty,
                AppliedEnabled: null,
                Error: "Rule name cannot be empty."));
        }

        return Task.Run(() => RestoreRuleCore(ruleName.Trim(), cancellationToken), cancellationToken);
    }

    private static FirewallAuditSnapshot AuditCore(int maxRules, CancellationToken cancellationToken)
    {
        var capturedAt = DateTimeOffset.UtcNow;
        var elevated = IsProcessElevated();
        object? policy = null;
        object? rulesCollection = null;
        IEnumerator? enumerator = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            policy = CreateFwPolicy2();
            if (policy is null)
            {
                return new FirewallAuditSnapshot(
                    capturedAt,
                    Readable: false,
                    HasElevatedAccess: elevated,
                    Profiles: [],
                    Rules: [],
                    TotalRuleCount: 0,
                    Truncated: false,
                    Error: "Windows Firewall COM interface (HNetCfg.FwPolicy2) is unavailable.");
            }

            var profiles = ReadProfiles(policy);
            rulesCollection = GetProperty(policy, "Rules");
            if (rulesCollection is null)
            {
                return new FirewallAuditSnapshot(
                    capturedAt,
                    Readable: false,
                    HasElevatedAccess: elevated,
                    Profiles: profiles,
                    Rules: [],
                    TotalRuleCount: 0,
                    Truncated: false,
                    Error: "Unable to access Windows Firewall rules collection.");
            }

            var totalCount = GetInt32(rulesCollection, "Count", 0);
            const int hardScanLimit = 10_000;
            var allScanned = new List<FirewallRuleEntry>(Math.Min(Math.Max(totalCount, 0), hardScanLimit));
            var totalHigh = 0;
            var totalMedium = 0;
            var truncated = false;

            if (rulesCollection is IEnumerable enumerable)
            {
                enumerator = enumerable.GetEnumerator();
                while (enumerator.MoveNext())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var ruleObj = enumerator.Current;
                    if (ruleObj is null)
                    {
                        continue;
                    }

                    try
                    {
                        if (allScanned.Count >= hardScanLimit)
                        {
                            truncated = true;
                            break;
                        }

                        var entry = FirewallPolicy.Annotate(ReadRule(ruleObj));
                        if (entry.RiskLevel == FirewallRiskLevel.High)
                        {
                            totalHigh++;
                        }
                        else if (entry.RiskLevel == FirewallRiskLevel.Medium)
                        {
                            totalMedium++;
                        }

                        allScanned.Add(entry);
                    }
                    finally
                    {
                        ReleaseComObject(ruleObj);
                    }
                }
            }

            var shown = maxRules <= 0
                ? []
                : allScanned
                    .OrderByDescending(r => r.RiskLevel)
                    .ThenByDescending(r => r.Enabled)
                    .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(maxRules)
                    .ToList();

            return new FirewallAuditSnapshot(
                capturedAt,
                Readable: true,
                HasElevatedAccess: elevated,
                Profiles: profiles,
                Rules: shown,
                TotalRuleCount: Math.Max(totalCount, allScanned.Count),
                Truncated: truncated || allScanned.Count > shown.Count,
                TotalHighRiskCount: truncated ? -1 : totalHigh,
                TotalMediumRiskCount: truncated ? -1 : totalMedium);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsFirewallReadError(ex))
        {
            return new FirewallAuditSnapshot(
                capturedAt,
                Readable: false,
                HasElevatedAccess: elevated,
                Profiles: [],
                Rules: [],
                TotalRuleCount: 0,
                Truncated: false,
                Error: FormatError(ex));
        }
        finally
        {
            ReleaseEnumerator(enumerator);
            ReleaseComObject(rulesCollection);
            ReleaseComObject(policy);
        }
    }

    private FirewallToggleResult SetRuleEnabledCore(string ruleName, bool enabled, CancellationToken cancellationToken)
    {
        object? policy = null;
        object? rulesCollection = null;
        object? ruleObj = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            policy = CreateFwPolicy2();
            if (policy is null)
            {
                return new FirewallToggleResult(false, ruleName, null, Error: "HNetCfg.FwPolicy2 COM object unavailable.");
            }

            rulesCollection = GetProperty(policy, "Rules");
            if (rulesCollection is null)
            {
                return new FirewallToggleResult(false, ruleName, null, Error: "Unable to access firewall rules collection.");
            }

            ruleObj = TryFindRule(rulesCollection, ruleName);
            if (ruleObj is null)
            {
                return new FirewallToggleResult(false, ruleName, null, Error: $"Firewall rule '{ruleName}' was not found.");
            }

            var currentEntry = ReadRule(ruleObj);
            if (!enabled && FirewallPolicy.IsProtectedRule(currentEntry))
            {
                return new FirewallToggleResult(
                    Succeeded: false,
                    RuleName: currentEntry.Name,
                    AppliedEnabled: currentEntry.Enabled,
                    RefusedProtected: true,
                    Verified: false,
                    Error: "Refused to disable protected core Windows firewall rule.");
            }

            // Save original state before mutating the rule.
            if (_backupStore.Get(currentEntry.Name) is null)
            {
                var backup = new FirewallRuleBackupEntry(
                    RuleName: currentEntry.Name,
                    ApplicationName: currentEntry.ApplicationName,
                    Group: currentEntry.Group,
                    Direction: currentEntry.Direction,
                    OriginalEnabled: currentEntry.Enabled,
                    BackedUpAtUtc: DateTimeOffset.UtcNow);
                if (!_backupStore.SaveOriginalIfAbsent(backup) && _backupStore.Get(currentEntry.Name) is null)
                {
                    return new FirewallToggleResult(
                        Succeeded: false,
                        RuleName: currentEntry.Name,
                        AppliedEnabled: currentEntry.Enabled,
                        Error: "Failed to save firewall backup before toggling rule.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            SetProperty(ruleObj, "Enabled", enabled);

            // Re-read the Enabled state to verify the change took effect.
            var verifiedEnabled = ReadBackEnabled(rulesCollection, currentEntry.Name, ruleObj);
            var verified = verifiedEnabled == enabled;

            return new FirewallToggleResult(
                Succeeded: verified,
                RuleName: currentEntry.Name,
                AppliedEnabled: verifiedEnabled,
                RefusedProtected: false,
                Verified: verified,
                Error: verified ? null : $"Read-back mismatch: expected Enabled={enabled}, got Enabled={verifiedEnabled}.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsFirewallReadError(ex))
        {
            return new FirewallToggleResult(
                Succeeded: false,
                RuleName: ruleName,
                AppliedEnabled: null,
                Error: FormatError(ex));
        }
        finally
        {
            ReleaseComObject(ruleObj);
            ReleaseComObject(rulesCollection);
            ReleaseComObject(policy);
        }
    }

    private FirewallToggleResult RestoreRuleCore(string ruleName, CancellationToken cancellationToken)
    {
        var backup = _backupStore.Get(ruleName);
        if (backup is null)
        {
            return new FirewallToggleResult(
                Succeeded: false,
                RuleName: ruleName,
                AppliedEnabled: null,
                Error: $"No backup found for firewall rule '{ruleName}'.");
        }

        object? policy = null;
        object? rulesCollection = null;
        object? ruleObj = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            policy = CreateFwPolicy2();
            if (policy is null)
            {
                return new FirewallToggleResult(false, backup.RuleName, null, Error: "HNetCfg.FwPolicy2 COM object unavailable.");
            }

            rulesCollection = GetProperty(policy, "Rules");
            if (rulesCollection is null)
            {
                return new FirewallToggleResult(false, backup.RuleName, null, Error: "Unable to access firewall rules collection.");
            }

            ruleObj = TryFindRule(rulesCollection, backup.RuleName);
            if (ruleObj is null)
            {
                return new FirewallToggleResult(false, backup.RuleName, null, Error: $"Firewall rule '{backup.RuleName}' was not found.");
            }

            SetProperty(ruleObj, "Enabled", backup.OriginalEnabled);
            var verifiedEnabled = ReadBackEnabled(rulesCollection, backup.RuleName, ruleObj);
            var verified = verifiedEnabled == backup.OriginalEnabled;
            if (verified)
            {
                _backupStore.Remove(backup.RuleName);
            }

            return new FirewallToggleResult(
                Succeeded: verified,
                RuleName: backup.RuleName,
                AppliedEnabled: verifiedEnabled,
                RefusedProtected: false,
                Verified: verified,
                Error: verified ? null : $"Restore read-back mismatch: expected Enabled={backup.OriginalEnabled}, got Enabled={verifiedEnabled}.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsFirewallReadError(ex))
        {
            return new FirewallToggleResult(
                Succeeded: false,
                RuleName: backup.RuleName,
                AppliedEnabled: null,
                Error: FormatError(ex));
        }
        finally
        {
            ReleaseComObject(ruleObj);
            ReleaseComObject(rulesCollection);
            ReleaseComObject(policy);
        }
    }

    private static IReadOnlyList<FirewallProfileStatus> ReadProfiles(object policy)
    {
        var list = new List<FirewallProfileStatus>(3)
        {
            ReadSingleProfile(policy, FirewallProfileKind.Domain, FirewallPolicy.ProfileBitDomain),
            ReadSingleProfile(policy, FirewallProfileKind.Private, FirewallPolicy.ProfileBitPrivate),
            ReadSingleProfile(policy, FirewallProfileKind.Public, FirewallPolicy.ProfileBitPublic),
        };
        return list;
    }

    private static FirewallProfileStatus ReadSingleProfile(object policy, FirewallProfileKind kind, int bitmask)
    {
        var enabled = GetIndexedBool(policy, "FirewallEnabled", bitmask, false);
        var defaultIn = GetIndexedInt32(policy, "DefaultInboundAction", bitmask, NetFwActionBlock) == NetFwActionAllow
            ? FirewallAction.Allow
            : FirewallAction.Block;
        var defaultOut = GetIndexedInt32(policy, "DefaultOutboundAction", bitmask, NetFwActionAllow) == NetFwActionAllow
            ? FirewallAction.Allow
            : FirewallAction.Block;
        var notificationsDisabled = GetIndexedBool(policy, "NotificationsDisabled", bitmask, false);
        var blockAllInbound = GetIndexedBool(policy, "BlockAllInboundTraffic", bitmask, false);
        return new FirewallProfileStatus(kind, enabled, defaultIn, defaultOut, notificationsDisabled, blockAllInbound);
    }

    private static FirewallRuleEntry ReadRule(object ruleObj)
    {
        var name = GetString(ruleObj, "Name");
        var description = GetString(ruleObj, "Description");
        var group = GetString(ruleObj, "Grouping");
        var appName = NullIfEmpty(GetString(ruleObj, "ApplicationName"));
        var svcName = NullIfEmpty(GetString(ruleObj, "ServiceName"));
        var protocol = FormatProtocol(GetInt32(ruleObj, "Protocol", 256));
        var localPorts = GetString(ruleObj, "LocalPorts");
        var remotePorts = GetString(ruleObj, "RemotePorts");
        var localAddresses = GetString(ruleObj, "LocalAddresses");
        var remoteAddresses = GetString(ruleObj, "RemoteAddresses");
        var direction = GetInt32(ruleObj, "Direction", NetFwRuleDirIn) == NetFwRuleDirOut
            ? FirewallDirection.Outbound
            : FirewallDirection.Inbound;
        var action = GetInt32(ruleObj, "Action", NetFwActionBlock) == NetFwActionAllow
            ? FirewallAction.Allow
            : FirewallAction.Block;
        var enabled = GetBool(ruleObj, "Enabled", false);
        var profileMask = GetInt32(ruleObj, "Profiles", 0);
        var profiles = FirewallPolicy.ParseProfileBitmask(profileMask);

        return new FirewallRuleEntry(
            Name: name,
            Description: description,
            Group: group,
            ApplicationName: appName,
            ServiceName: svcName,
            Protocol: protocol,
            LocalPorts: string.IsNullOrWhiteSpace(localPorts) ? "*" : localPorts,
            RemotePorts: string.IsNullOrWhiteSpace(remotePorts) ? "*" : remotePorts,
            LocalAddresses: string.IsNullOrWhiteSpace(localAddresses) ? "*" : localAddresses,
            RemoteAddresses: string.IsNullOrWhiteSpace(remoteAddresses) ? "*" : remoteAddresses,
            Direction: direction,
            Action: action,
            Enabled: enabled,
            Profiles: profiles);
    }

    private static object? TryFindRule(object rulesCollection, string ruleName)
    {
        try
        {
            return InvokeMethod(rulesCollection, "Item", [ruleName]);
        }
        catch (Exception ex) when (ex is FileNotFoundException || (ex is TargetInvocationException { InnerException: FileNotFoundException }))
        {
            return null;
        }
        catch (Exception ex) when (IsFirewallReadError(ex))
        {
            // Fall through: Item throws HRESULT 0x80070002 when absent.
            var inner = UnwrapException(ex);
            if (inner is COMException comEx && comEx.HResult == HResultAccessDenied)
            {
                throw;
            }

            if (inner is UnauthorizedAccessException)
            {
                throw;
            }

            return null;
        }
    }

    private static bool ReadBackEnabled(object rulesCollection, string ruleName, object fallbackRule)
    {
        object? refreshed = null;
        try
        {
            refreshed = TryFindRule(rulesCollection, ruleName);
            return refreshed is not null
                ? GetBool(refreshed, "Enabled", false)
                : GetBool(fallbackRule, "Enabled", false);
        }
        finally
        {
            ReleaseComObject(refreshed);
        }
    }

    private static object? CreateFwPolicy2()
    {
        var type = Type.GetTypeFromProgID(PolicyProgId, throwOnError: false);
        return type is null ? null : Activator.CreateInstance(type);
    }

    private static object? GetProperty(object target, string name, object?[]? args = null) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args, CultureInfo.InvariantCulture);

    private static void SetProperty(object target, string name, object? value) =>
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, [value], CultureInfo.InvariantCulture);

    private static object? InvokeMethod(object target, string name, object?[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);

    private static string GetString(object target, string name)
    {
        var value = GetProperty(target, name);
        return value switch
        {
            string s => s,
            null => string.Empty,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    private static int GetInt32(object target, string name, int fallback)
    {
        var value = GetProperty(target, name);
        return value is null ? fallback : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static bool GetBool(object target, string name, bool fallback)
    {
        var value = GetProperty(target, name);
        return value is null ? fallback : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    private static int GetIndexedInt32(object target, string name, int index, int fallback)
    {
        var value = GetProperty(target, name, [index]);
        return value is null ? fallback : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static bool GetIndexedBool(object target, string name, int index, bool fallback)
    {
        var value = GetProperty(target, name, [index]);
        return value is null ? fallback : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    private static string FormatProtocol(int protocol) => protocol switch
    {
        1 => "ICMPv4",
        6 => "TCP",
        17 => "UDP",
        58 => "ICMPv6",
        256 => "Any",
        _ => protocol.ToString(CultureInfo.InvariantCulture),
    };

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static bool IsFirewallReadError(Exception ex)
    {
        var inner = UnwrapException(ex);
        return inner is COMException or UnauthorizedAccessException or InvalidCastException or MissingMethodException or PlatformNotSupportedException;
    }

    private static Exception UnwrapException(Exception ex) =>
        ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;

    private static string FormatError(Exception ex)
    {
        var inner = UnwrapException(ex);
        if (inner is UnauthorizedAccessException || (inner is COMException com && com.HResult == HResultAccessDenied))
        {
            return "Access denied. Administrator elevation is required to modify Windows Firewall rules.";
        }

        return inner.Message;
    }

    private static void ReleaseEnumerator(IEnumerator? enumerator)
    {
        if (enumerator is null)
        {
            return;
        }

        if (enumerator is IDisposable disposable)
        {
            disposable.Dispose();
        }

        ReleaseComObject(enumerator);
    }

    private static void ReleaseComObject(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            Marshal.FinalReleaseComObject(obj);
        }
    }
}
