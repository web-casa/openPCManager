namespace OpenPCManager.Core.Space;

public enum AppStorageSessionPhase
{
    Idle,
    Scanning,
    Complete,
    Cancelled,
    Failed,
}

/// <summary>
/// Owns the single active app-storage analysis run with monotonic <c>RunId</c> staleness guard.
/// Preserves the previous complete snapshot if a newer scan is cancelled or fails.
/// </summary>
public sealed class AppStorageSession
{
    private readonly IAppStorageAnalyzer _analyzer;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _cts;
    private long _runId;

    public AppStorageSession(IAppStorageAnalyzer analyzer)
    {
        _analyzer = analyzer;
    }

    public event Action? Changed;

    public AppStorageSessionPhase Phase { get; private set; } = AppStorageSessionPhase.Idle;

    public AppStorageSnapshot? Snapshot { get; private set; }

    public int DoneCount { get; private set; }

    public int TotalCount { get; private set; }

    public string CurrentAppName { get; private set; } = "";

    public string? ErrorMessage { get; private set; }

    public async Task StartAsync()
    {
        CancellationTokenSource cts;
        long myRunId;
        lock (_gate)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            cts = new CancellationTokenSource();
            _cts = cts;
            myRunId = ++_runId;
            Phase = AppStorageSessionPhase.Scanning;
            DoneCount = 0;
            TotalCount = 0;
            CurrentAppName = "";
            ErrorMessage = null;
        }

        Changed?.Invoke();

        var progress = new Progress<(int Done, int Total, string CurrentApp)>(p =>
        {
            lock (_gate)
            {
                if (myRunId != _runId || Phase != AppStorageSessionPhase.Scanning)
                {
                    return;
                }

                DoneCount = p.Done;
                TotalCount = p.Total;
                CurrentAppName = p.CurrentApp;
            }

            Changed?.Invoke();
        });

        try
        {
            var snapshot = await _analyzer.AnalyzeAsync(progress, cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (myRunId != _runId)
                {
                    return;
                }

                Snapshot = snapshot;
                Phase = AppStorageSessionPhase.Complete;
                DoneCount = TotalCount;
                CurrentAppName = "";
                ErrorMessage = null;
            }

            Changed?.Invoke();
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (myRunId != _runId)
                {
                    return;
                }

                Phase = AppStorageSessionPhase.Cancelled;
                CurrentAppName = "";
            }

            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            lock (_gate)
            {
                if (myRunId != _runId)
                {
                    return;
                }

                ErrorMessage = ex.Message;
                Phase = AppStorageSessionPhase.Failed;
                CurrentAppName = "";
            }

            Changed?.Invoke();
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _runId++;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            if (Phase == AppStorageSessionPhase.Scanning)
            {
                Phase = AppStorageSessionPhase.Cancelled;
                CurrentAppName = "";
            }
        }

        Changed?.Invoke();
    }
}
