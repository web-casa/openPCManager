using CommunityToolkit.Mvvm.ComponentModel;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public static class Text
{
    public static string Gb(double value) => Loc.Format("Unit_Gb", value);

    /// <summary>A real size in the unit that suits it. 1 GB is 1024³ bytes, as Windows counts.</summary>
    public static string Size(long bytes) =>
        bytes >= 1023.5 * (1L << 20) ? Loc.Format("Unit_Gb", bytes / OperationPlan.BytesPerGb)
        : bytes > 1023L << 10 ? Loc.Format("Unit_Mb", bytes / (1024.0 * 1024))
        : Loc.Format("Unit_Kb", Math.Ceiling(bytes / 1024.0));

    public static string App(string id) => Loc.Get("App_" + id);

    public static string NameOf(PlanEntry entry) => entry.Kind switch
    {
        ActionKind.Clean => Loc.Get("Item_" + entry.Id),
        ActionKind.RemoveLeftover => Loc.Get("Leftover_" + entry.Id),
        ActionKind.DisableStartup => Loc.Format("Startup_Off", App(entry.Id)),
        ActionKind.CloseApp or ActionKind.Uninstall => App(entry.Id),
        ActionKind.Restore => Loc.Get("History_" + entry.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(entry)),
    };
}

/// <summary>A tickable line. Every page that selects things uses this.</summary>
public partial class CheckRow : ObservableObject
{
    private readonly Action? _changed;

    public CheckRow(string title, string note, string sizeText, IReadOnlyList<PlanEntry> entries, bool isChecked, Action changed, string picture = "", string details = "")
    {
        Title = title;
        Note = note;
        SizeText = sizeText;
        Entries = entries;
        Details = details;
        Picture = picture;
        // In this order: the callback reports ticks made later, not the state a row starts with.
        IsChecked = isChecked;
        _changed = changed;
    }

    public string Title { get; }
    public string Note { get; }
    public string SizeText { get; }
    public string Details { get; }
    public bool HasDetails => Details.Length > 0;
    public string Picture { get; }
    public IReadOnlyList<PlanEntry> Entries { get; }

    /// <summary>Stable across languages, for automation.</summary>
    public string AutomationId => $"Row_{Entries[0].Id}";

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => _changed?.Invoke();

    public override string ToString() => Title;
}
