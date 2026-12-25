using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;

namespace OpenPCManager.App.ViewModels;

public sealed record PaletteItem(string Title, string Note, string Icon, Action Run)
{
    public override string ToString() => Title;
}

/// <summary>Ctrl+K. It can open pages and prepare plans, never delete.</summary>
public sealed partial class PaletteViewModel : ObservableObject
{
    private static readonly (Page Page, string Icon)[] Pages =
    [
        (Page.Home, "\uE80F"), (Page.Cleanup, "\uEA99"), (Page.Plans, "\uE9D9"), (Page.Boost, "\uEC4A"),
        (Page.Startup, "\uE7E8"), (Page.Uninstall, "\uE71D"), (Page.Leftovers, "\uEA18"),
        (Page.History, "\uE81C"), (Page.Settings, "\uE713"),
    ];

    private readonly Action<Page> _navigate;
    private readonly Action<double> _plan;

    public PaletteViewModel(Action<Page> navigate, Action<double> plan)
    {
        _navigate = navigate;
        _plan = plan;
        Refresh();
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<PaletteItem> Items { get; private set; } = [];

    [ObservableProperty]
    public partial int SelectedIndex { get; set; }

    public bool IsEmpty => Items.Count == 0;

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnItemsChanged(IReadOnlyList<PaletteItem> value)
    {
        OnPropertyChanged(nameof(IsEmpty));
        SelectedIndex = value.Count > 0 ? 0 : -1;
    }

    private void Refresh()
    {
        if (CommandParser.TryParseSpaceTarget(Query, out var target))
        {
            var conservative = Planner.Build(SampleCatalog.Candidates);
            var upTo = SampleCatalog.TotalOf(Risk.Low) + SampleCatalog.TotalOf(Risk.Review);
            Items =
            [
                new(Loc.Format("Palette_Conservative", Text.Gb(conservative.TotalGb)),
                    conservative.ShortfallGb(target) is var gap && gap > 0 ? Loc.Format("Plans_Shortfall", Text.Gb(gap)) : Loc.Get("Plans_Reached"),
                    "\uEA99", () => _plan(target)),
                new(Loc.Format("Palette_Balanced", Text.Gb(upTo)), Loc.Get("Plans_OfflineNo"), "\uE9D9", () => _plan(target)),
            ];
            return;
        }

        var text = Query.Trim();
        Items = Pages
            .Select(p => (p.Page, p.Icon, Title: Loc.Get("Title_" + p.Page)))
            .Where(p => p.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .Select(p => new PaletteItem(p.Title, Loc.Get("Palette_Page"), p.Icon, () => _navigate(p.Page)))
            .ToList();
    }

    [RelayCommand]
    private void Open()
    {
        Query = "";
        Refresh();
        IsOpen = true;
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void Run(PaletteItem? item)
    {
        item ??= SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex] : null;
        if (item is null)
        {
            return;
        }

        IsOpen = false;
        item.Run();
    }

    public void Move(int delta)
    {
        if (Items.Count > 0)
        {
            SelectedIndex = (SelectedIndex + delta + Items.Count) % Items.Count;
        }
    }
}
