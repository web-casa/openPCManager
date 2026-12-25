using CommunityToolkit.Mvvm.ComponentModel;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public static class Text
{
    public static string Gb(double value) => Loc.Format("Unit_Gb", value);

    public static string NameOf(PlanEntry entry) => entry.Kind switch
    {
        ActionKind.Clean => Loc.Get("Item_" + entry.Id),
        ActionKind.RemoveLeftover => Loc.Get("Leftover_" + entry.Id),
        ActionKind.DisableStartup => Loc.Get("Startup_" + entry.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(entry)),
    };
}

/// <summary>A tickable line. Every page that selects things uses this.</summary>
public sealed partial class CheckRow : ObservableObject
{
    private readonly Action _changed;

    public CheckRow(string title, string note, string sizeText, IReadOnlyList<PlanEntry> entries, bool isChecked, Action changed, string emoji = "", string details = "")
    {
        Title = title;
        Note = note;
        SizeText = sizeText;
        Entries = entries;
        Details = details;
        Emoji = emoji;
        _changed = changed;
        IsChecked = isChecked;
    }

    public string Title { get; }
    public string Note { get; }
    public string SizeText { get; }
    public string Details { get; }
    public string Emoji { get; }
    public IReadOnlyList<PlanEntry> Entries { get; }

    /// <summary>Stable across languages, for automation.</summary>
    public string AutomationId => $"Row_{Entries[0].Id}";

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => _changed();

    public override string ToString() => Title;
}
