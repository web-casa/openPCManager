namespace OpenPCManager.Core.Space;

/// <summary>
/// Holds the active duplicate-file scan session across shell, theme and language rebuilds.
/// Use from one UI thread; scanning runs on a background thread and reports back via throttled Progress.
/// </summary>
public sealed class DuplicateFileSession(
    Func<string, long, IProgress<DuplicateFileScanProgress>, CancellationToken, DuplicateFileSnapshot> run)
{
    public const long DefaultMinBytes = 1L * 1024 * 1024;

    private CancellationTokenSource? _cancel;

    public SpacePhase Phase { get; private set; }

    public DuplicateFileSnapshot? Snapshot { get; private set; }

    public DuplicateFileScanProgress Progress { get; private set; } = new(DuplicateScanStage.Walking, "", 0, 0, 0, 0, 0, 0);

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
        Progress = new(DuplicateScanStage.Walking, rootPath, 0, 0, 0, 0, 0, 0);
        Changed?.Invoke();

        var lastNotifyTick = Environment.TickCount64;
        var progress = new Progress<DuplicateFileScanProgress>(report =>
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

        var updated = new List<DuplicateGroup>(snap.Groups.Count);
        var removedGroups = 0;
        var removedFiles = 0;
        var removedWastedBytes = 0L;
        var anyChanged = false;

        foreach (var group in snap.Groups)
        {
            var remaining = group.Files.Where(f => !recycledPaths.Contains(f.FullPath)).ToList();
            if (remaining.Count == group.Files.Count)
            {
                updated.Add(group);
                continue;
            }

            anyChanged = true;
            if (remaining.Count < 2)
            {
                removedGroups++;
                removedFiles += group.Files.Count;
                removedWastedBytes += group.WastedBytes;
            }
            else
            {
                var updatedGroup = group with { Files = remaining };
                removedFiles += group.Files.Count - remaining.Count;
                removedWastedBytes += group.WastedBytes - updatedGroup.WastedBytes;
                updated.Add(updatedGroup);
            }
        }

        if (!anyChanged)
        {
            return;
        }

        var shownFiles = updated.Sum(g => g.Files.Count);
        var shownWasted = updated.Sum(g => g.WastedBytes);
        Snapshot = snap with
        {
            Groups = updated,
            TotalGroupCount = Math.Max(updated.Count, snap.TotalGroupCount - removedGroups),
            TotalDuplicateFileCount = Math.Max(shownFiles, snap.TotalDuplicateFileCount - removedFiles),
            TotalWastedBytes = Math.Max(shownWasted, snap.TotalWastedBytes - removedWastedBytes),
        };
        Changed?.Invoke();
    }

    public void Cancel() => _cancel?.Cancel();
}
