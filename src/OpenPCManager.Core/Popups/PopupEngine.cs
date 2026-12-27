using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Popups;

/// <summary>
/// Records suspected popups and executes user-approved process/window-class blocking rules.
/// Closing runs strictly outside the lock and never touches protected or large main windows.
/// </summary>
public sealed class PopupEngine
{
    public const int MaxEvents = 200;
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private readonly Lock _saveLock = new();
    private Task? _lastSaveTask;
    private readonly PopupRuleStore _store;
    private readonly IPopupWindowCloser _closer;
    private readonly int _currentPid;
    private readonly IReadOnlySet<int>? _protectedPids;
    private readonly TimeProvider _clock;
    private readonly List<PopupBlockRule> _rules;
    private readonly List<PopupEvent> _events = [];
    private readonly Dictionary<(nint Handle, int Pid, string Exe, string Class), DateTimeOffset> _recentKeys = [];
    private int _totalRecorded;
    private int _totalBlocked;

    public PopupEngine(
        PopupRuleStore store,
        IPopupWindowCloser closer,
        int currentPid,
        IReadOnlySet<int>? protectedPids,
        TimeProvider clock)
    {
        _store = store;
        _closer = closer;
        _currentPid = currentPid;
        _protectedPids = protectedPids;
        _clock = clock;
        _rules = [.. _store.Load()];
    }

    public bool BlockingEnabled { get; set; } = true;

    public event Action? Changed;

    public IReadOnlyList<PopupBlockRule> Rules
    {
        get { lock (_lock) { return _rules.ToList(); } }
    }

    public IReadOnlyList<PopupEvent> Events
    {
        get { lock (_lock) { return _events.ToList(); } }
    }

    public int TotalRecordedCount
    {
        get { lock (_lock) { return _totalRecorded; } }
    }

    public int TotalBlockedCount
    {
        get { lock (_lock) { return _totalBlocked; } }
    }

    public PopupEvent? HandleObserved(ObservedWindow window, bool allowBlock = true, bool deduplicate = true)
    {
        if (PopupPolicy.IsProtected(window.ImageName, window.ExecutablePath, window.Pid, _currentPid, _protectedPids, window.WindowClass))
        {
            return null;
        }

        var classification = PopupPolicy.Classify(window, _currentPid, _protectedPids);
        var now = _clock.GetUtcNow();
        PopupBlockRule? matchedRule;
        var shouldClose = false;
        var key = (window.Handle, window.Pid, window.ExecutablePath.ToLowerInvariant(), (window.WindowClass ?? "").ToLowerInvariant());

        lock (_lock)
        {
            matchedRule = FindMatchingRuleLocked(window);
            if (!classification.IsPopup && matchedRule is null)
            {
                return null;
            }

            shouldClose = allowBlock
                && BlockingEnabled
                && matchedRule is not null
                && !PopupPolicy.IsLargeMainWindow(window);

            if (!shouldClose && deduplicate && _recentKeys.TryGetValue(key, out var lastSeen) && now - lastSeen < DedupeWindow)
            {
                return null;
            }

            _recentKeys[key] = now;
            PruneRecentLocked(now);
        }

        var action = PopupAction.Recorded;
        var schedulePersist = false;
        if (shouldClose && matchedRule is not null)
        {
            var closed = _closer.TryCloseWindow(window.Handle, window.Pid, window.ExecutablePath);
            action = closed ? PopupAction.Blocked : PopupAction.CloseFailed;
        }

        var ev = new PopupEvent(
            Id: "ev-" + Guid.NewGuid().ToString("N")[..12],
            ObservedAt: window.ObservedAt == default ? now : window.ObservedAt,
            Pid: window.Pid,
            ImageName: window.ImageName,
            ExecutablePath: window.ExecutablePath,
            Publisher: window.Publisher,
            WindowTitle: window.WindowTitle,
            WindowClass: window.WindowClass ?? "",
            Width: window.Bounds.Width,
            Height: window.Bounds.Height,
            Confidence: classification.IsPopup ? classification.Confidence : PopupConfidence.High,
            Signals: classification.IsPopup ? classification.Signals : ["matched_rule"],
            Action: action,
            MatchedRuleId: matchedRule?.Id);

        lock (_lock)
        {
            if (action == PopupAction.Blocked && matchedRule is not null)
            {
                var idx = _rules.FindIndex(r => r.Id == matchedRule.Id);
                if (idx >= 0)
                {
                    var current = _rules[idx];
                    _rules[idx] = current with { BlockedCount = current.BlockedCount + 1, LastBlockedAt = now };
                    schedulePersist = true;
                }

                _totalBlocked++;
            }

            _totalRecorded++;
            _events.Insert(0, ev);
            if (_events.Count > MaxEvents)
            {
                _events.RemoveRange(MaxEvents, _events.Count - MaxEvents);
            }
        }

        if (schedulePersist)
        {
            lock (_saveLock)
            {
                _lastSaveTask = Task.Run(PersistLatestRules);
            }
        }

        Changed?.Invoke();
        return ev;
    }

    public void FlushSaves()
    {
        Task? pending;
        lock (_saveLock)
        {
            pending = _lastSaveTask;
        }

        try { pending?.GetAwaiter().GetResult(); }
        catch (Exception) { }
    }

    private void PersistLatestRules()
    {
        lock (_saveLock)
        {
            List<PopupBlockRule> latest;
            lock (_lock)
            {
                latest = _rules.ToList();
            }

            _store.Save(latest);
        }
    }

    public PopupRuleChangeResult ApplyRuleChange(ApprovedPopupRuleChange approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var now = _clock.GetUtcNow();
        if (approval.IsConsumed || now > approval.ExpiresAt)
        {
            throw new InvalidOperationException("The popup rule approval is no longer valid.");
        }

        var expectedHash = ApprovalGate.HashPopupRuleChange(approval.Request);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(approval.RequestHash))
            || !approval.TryConsume())
        {
            throw new InvalidOperationException("The popup rule approval is no longer valid.");
        }

        var req = approval.Request;
        var displayName = string.IsNullOrWhiteSpace(req.ImageName) ? req.RuleId : req.ImageName;
        PopupRuleChangeResult result;
        lock (_saveLock)
        {
            List<PopupBlockRule> prior;
            List<PopupBlockRule> snapshot;
            lock (_lock)
            {
                prior = _rules.ToList();
                if (req.Kind == PopupRuleChangeKind.Add)
                {
                    if (string.IsNullOrWhiteSpace(req.ExecutablePath)
                        || !Path.IsPathFullyQualified(req.ExecutablePath)
                        || PopupPolicy.IsProtectedRuleTarget(req.ImageName, req.ExecutablePath, req.WindowClass))
                    {
                        return new(false, req.Kind, req.RuleId, displayName, "protected_or_invalid");
                    }

                    var ruleId = PopupPolicy.MakeRuleId(req.ExecutablePath, req.WindowClass);
                    var existingIdx = _rules.FindIndex(r => r.Id == ruleId);
                    if (existingIdx >= 0)
                    {
                        _rules[existingIdx] = _rules[existingIdx] with { Enabled = true };
                    }
                    else
                    {
                        _rules.Insert(0, new PopupBlockRule(
                            ruleId,
                            req.ImageName.Trim(),
                            req.ExecutablePath.Trim(),
                            string.IsNullOrWhiteSpace(req.WindowClass) ? null : req.WindowClass.Trim(),
                            Enabled: true,
                            CreatedAt: now));
                    }

                    snapshot = _rules.ToList();
                    result = new(true, req.Kind, ruleId, displayName);
                }
                else if (req.Kind == PopupRuleChangeKind.Remove)
                {
                    var removed = _rules.RemoveAll(r => r.Id == req.RuleId);
                    snapshot = _rules.ToList();
                    result = new(removed > 0, req.Kind, req.RuleId, displayName, removed > 0 ? "" : "not_found");
                }
                else
                {
                    return new(false, req.Kind, req.RuleId, displayName, "invalid_kind");
                }
            }

            if (result.Succeeded && !_store.Save(snapshot))
            {
                lock (_lock)
                {
                    _rules.Clear();
                    _rules.AddRange(prior);
                }

                return new(false, req.Kind, result.RuleId, displayName, "save_failed");
            }
        }

        if (result.Succeeded)
        {
            Changed?.Invoke();
        }

        return result;
    }

    public void ClearEvents()
    {
        lock (_lock)
        {
            _events.Clear();
            _recentKeys.Clear();
        }

        Changed?.Invoke();
    }

    private PopupBlockRule? FindMatchingRuleLocked(ObservedWindow window)
    {
        PopupBlockRule? processWide = null;
        foreach (var rule in _rules)
        {
            if (!rule.Enabled || !string.Equals(rule.ExecutablePath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(rule.WindowClass))
            {
                if (string.Equals(rule.WindowClass, window.WindowClass, StringComparison.OrdinalIgnoreCase))
                {
                    return rule; // Prefer class-specific match.
                }
            }
            else
            {
                processWide = rule;
            }
        }

        return processWide;
    }

    private void PruneRecentLocked(DateTimeOffset now)
    {
        if (_recentKeys.Count < 128)
        {
            return;
        }

        var stale = _recentKeys.Where(kv => now - kv.Value >= DedupeWindow).Select(kv => kv.Key).ToList();
        foreach (var k in stale)
        {
            _recentKeys.Remove(k);
        }
    }
}
