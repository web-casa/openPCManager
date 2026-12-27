namespace OpenPCManager.Core.Space;

public enum SpacePhase { Idle, Scanning, Done, Failed }

/// <summary>
/// Holds the active space analysis session so theme, language or shell switches keep the result.
/// Use from one UI thread; the walk runs on a background thread and reports back via Progress.
/// </summary>
public sealed class SpaceSession(Func<string, IProgress<SpaceScanProgress>, CancellationToken, SpaceSnapshot> run)
{
    private CancellationTokenSource? _cancel;

    public SpacePhase Phase { get; private set; }

    public SpaceSnapshot? Snapshot { get; private set; }

    public SpaceScanProgress Progress { get; private set; } = new("", 0, 0, 0);

    public string LastRootPath { get; private set; } = "";

    public event Action? Changed;

    public async Task StartAsync(string rootPath)
    {
        if (Phase == SpacePhase.Scanning || string.IsNullOrWhiteSpace(rootPath))
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        LastRootPath = rootPath;
        Phase = SpacePhase.Scanning;
        Progress = new(rootPath, 0, 0, 0);
        Changed?.Invoke();

        var lastNotifyTick = Environment.TickCount64;
        var progress = new Progress<SpaceScanProgress>(report =>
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
            Snapshot = await Task.Run(() => run(rootPath, progress, cancel.Token));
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

    public void Cancel() => _cancel?.Cancel();
}
