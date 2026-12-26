namespace OpenPCManager.Core.Scan;

public enum ScanPhase { Idle, Scanning, Done, Failed }

/// <summary>Which rule is being looked at and how many files have been seen so far.</summary>
public sealed record ScanProgress(string RuleId, int Files);

/// <summary>
/// The scan the windows show. It lives as long as the app, so changing the language or the
/// interface neither loses a result nor scans again. Use it from one thread; the scan itself runs
/// elsewhere and reports back to that thread.
/// </summary>
/// <param name="run">Does the scan. Called away from the calling thread.</param>
public sealed class ScanSession(Func<IProgress<ScanProgress>, CancellationToken, ScanSnapshot> run)
{
    private CancellationTokenSource? _cancel;

    public ScanPhase Phase { get; private set; }

    /// <summary>The last finished scan. It stays while a new one is running.</summary>
    public ScanSnapshot? Snapshot { get; private set; }

    public ScanProgress Progress { get; private set; } = new("", 0);

    /// <summary>Rule ids ticked for cleaning. A new scan starts again from the low-risk ones.</summary>
    public HashSet<string> Chosen { get; } = [];

    public event Action? Changed;

    public async Task StartAsync()
    {
        if (Phase == ScanPhase.Scanning)
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        Phase = ScanPhase.Scanning;
        Progress = new("", 0);
        Changed?.Invoke();

        // Created here, so reports arrive on the thread that started the scan.
        var progress = new Progress<ScanProgress>(report =>
        {
            if (Phase == ScanPhase.Scanning)
            {
                Progress = report;
                Changed?.Invoke();
            }
        });
        try
        {
            var snapshot = await Task.Run(() => run(progress, cancel.Token));
            Snapshot = snapshot;
            Chosen.Clear();
            Chosen.UnionWith(snapshot.Candidates.Where(c => c.Rule.Risk == Risk.Low).Select(c => c.Rule.Id));
            Phase = ScanPhase.Done;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Reading failed in a way the scanner does not account for: say so instead of crashing.
            Phase = ScanPhase.Failed;
        }
        finally
        {
            _cancel = null;
        }

        Changed?.Invoke();
    }

    public void Cancel() => _cancel?.Cancel();
}
