namespace OpenPCManager.Core.Startup;

public enum BootSessionPhase
{
    Idle,
    Loading,
    Ready,
    Cancelled,
    Failed,
}

/// <summary>
/// Owns the single active boot-history load with monotonic <c>RunId</c> staleness protection
/// so overlapping refreshes or cancellations never overwrite newer snapshots.
/// </summary>
public sealed class BootHistorySession
{
    private readonly IBootTimeReader _reader;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _cts;
    private long _runId;

    public BootHistorySession(IBootTimeReader reader)
    {
        _reader = reader;
    }

    public event Action? Changed;

    public BootSessionPhase Phase { get; private set; } = BootSessionPhase.Idle;

    public BootTimeSnapshot? Snapshot { get; private set; }

    public string? ErrorMessage { get; private set; }

    public async Task RefreshAsync(int maxBoots = 30)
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
            Phase = BootSessionPhase.Loading;
            ErrorMessage = null;
        }

        Changed?.Invoke();

        try
        {
            var snapshot = await _reader.ReadAsync(maxBoots, cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (myRunId != _runId)
                {
                    return;
                }

                Snapshot = snapshot;
                Phase = BootSessionPhase.Ready;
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

                Phase = BootSessionPhase.Cancelled;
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
                Phase = BootSessionPhase.Failed;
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
            if (Phase == BootSessionPhase.Loading)
            {
                Phase = BootSessionPhase.Cancelled;
            }
        }

        Changed?.Invoke();
    }
}
