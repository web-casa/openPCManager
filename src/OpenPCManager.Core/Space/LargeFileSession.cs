namespace OpenPCManager.Core.Space;

/// <summary>
/// Holds the active large-file scan session across shell, theme and language rebuilds.
/// Use from one UI thread; scanning runs on a background thread and reports back via throttled Progress.
/// </summary>
public sealed class LargeFileSession(Func<string, long, IProgress<LargeFileScanProgress>, CancellationToken, LargeFileSnapshot> run)
{
    public const long DefaultMinBytes = 100L * 1024 * 1024;

    private CancellationTokenSource? _cancel;

    public SpacePhase Phase { get; private set; }

    public LargeFileSnapshot? Snapshot { get; private set; }

    public LargeFileScanProgress Progress { get; private set; } = new("", 0, 0, 0, 0);

    public string LastRootPath { get; private set; } = "";

    public long LastMinBytes { get; private set; } = DefaultMinBytes;

    public event Action? Changed;

    public async Task StartAsync(string rootPath, long minBytes = DefaultMinBytes)
    {
        if (Phase == SpacePhase.Scanning || string.IsNullOrWhiteSpace(rootPath))
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        LastRootPath = rootPath;
        LastMinBytes = Math.Max(1L, minBytes);
        Phase = SpacePhase.Scanning;
        Progress = new(rootPath, 0, 0, 0, 0);
        Changed?.Invoke();

        var lastNotifyTick = Environment.TickCount64;
        var progress = new Progress<LargeFileScanProgress>(report =>
        {
            if (Phase == SpacePhase.Scanning)
            {
                Progress = report;
                var now = Environment.TickCount64;
                if (now - lastNotifyTick >= 200)
                {
                    lastNotifyTick = now;
                    Changed?.Invoke();
                }
            }
        });

        try
        {
            Snapshot = await Task.Run(() => run(rootPath, LastMinBytes, progress, cancel.Token));
            Phase = Snapshot.Status == SpaceScanStatus.Failed ? SpacePhase.Failed : SpacePhase.Done;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Phase = SpacePhase.Failed;
        }
        finally
        {
            _cancel = null;
        }

        Changed?.Invoke();
    }

    public void RemoveRecycled(IReadOnlySet<string> recycledPaths)
    {
        if (Snapshot is not { } snap || recycledPaths.Count == 0)
        {
            return;
        }

        var removed = snap.Items.Where(i => recycledPaths.Contains(i.FullPath)).ToList();
        if (removed.Count == 0)
        {
            return;
        }

        var remaining = snap.Items.Where(i => !recycledPaths.Contains(i.FullPath)).ToList();
        var removedBytes = removed.Sum(i => i.Bytes);
        Snapshot = snap with
        {
            Items = remaining,
            TotalMatchedCount = Math.Max(remaining.Count, snap.TotalMatchedCount - removed.Count),
            TotalMatchedBytes = Math.Max(0, snap.TotalMatchedBytes - removedBytes),
        };
        Changed?.Invoke();
    }

    public void Cancel() => _cancel?.Cancel();
}
