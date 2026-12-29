using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OpenPCManager.App.ViewModels;

public sealed record BackgroundTaskItem(
    string Id,
    string Title,
    string Detail,
    bool IsRunning,
    DateTimeOffset StartedAtUtc,
    bool CanCancel,
    Action? CancelAction = null);

/// <summary>Global lightweight status pill &amp; popup aggregating active and recent background scans.</summary>
public sealed partial class TaskCenterViewModel : ObservableObject
{
    private readonly Dictionary<string, BackgroundTaskItem> _running = new(StringComparer.Ordinal);
    private readonly List<BackgroundTaskItem> _recent = [];

    public ObservableCollection<BackgroundTaskItem> ActiveTasks { get; } = [];
    public ObservableCollection<BackgroundTaskItem> RecentTasks { get; } = [];

    [ObservableProperty]
    public partial bool IsPopupOpen { get; set; }

    public int ActiveCount => ActiveTasks.Count;
    public bool HasActiveTasks => ActiveTasks.Count > 0;
    public bool HasRecentTasks => RecentTasks.Count > 0;
    public bool HasAnyTasks => ActiveTasks.Count > 0 || RecentTasks.Count > 0;

    public string StatusPillText => HasActiveTasks
        ? Loc.Format("TaskCenter_RunningPill", ActiveTasks.Count)
        : Loc.Format("TaskCenter_IdlePill", RecentTasks.Count);

    public void ReportRunning(string id, string title, string detail, Action? cancelAction = null)
    {
        var existingStart = _running.TryGetValue(id, out var prev) ? prev.StartedAtUtc : DateTimeOffset.UtcNow;
        _running[id] = new BackgroundTaskItem(id, title, detail, true, existingStart, cancelAction is not null, cancelAction);
        SyncCollections();
    }

    public void ReportCompleted(string id, string title, string detail)
    {
        var started = _running.TryGetValue(id, out var prev) ? prev.StartedAtUtc : DateTimeOffset.UtcNow;
        _running.Remove(id);
        _recent.Insert(0, new BackgroundTaskItem(id, title, detail, false, started, CanCancel: false));
        if (_recent.Count > 8)
        {
            _recent.RemoveRange(8, _recent.Count - 8);
        }

        SyncCollections();
    }

    [RelayCommand]
    private void TogglePopup() => IsPopupOpen = !IsPopupOpen;

    [RelayCommand]
    private void CancelTask(BackgroundTaskItem? item)
    {
        item?.CancelAction?.Invoke();
    }

    [RelayCommand]
    private void ClearRecent()
    {
        _recent.Clear();
        SyncCollections();
    }

    private void SyncCollections()
    {
        ActiveTasks.Clear();
        foreach (var item in _running.Values.OrderBy(t => t.StartedAtUtc))
        {
            ActiveTasks.Add(item);
        }

        RecentTasks.Clear();
        foreach (var item in _recent)
        {
            RecentTasks.Add(item);
        }

        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(HasActiveTasks));
        OnPropertyChanged(nameof(HasRecentTasks));
        OnPropertyChanged(nameof(HasAnyTasks));
        OnPropertyChanged(nameof(StatusPillText));
    }
}
