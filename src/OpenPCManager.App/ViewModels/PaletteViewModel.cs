using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using Wpf.Ui.Controls;

namespace OpenPCManager.App.ViewModels;

public sealed record PaletteItem(string Title, string Note, SymbolRegular Icon, Action Run)
{
    public override string ToString() => Title;
}

/// <summary>Ctrl+K. It can open pages and prepare plans, never delete.</summary>
public sealed partial class PaletteViewModel : ObservableObject
{
    private static readonly (Page Page, SymbolRegular Icon)[] Pages =
    [
        (Page.Home, SymbolRegular.Home24), (Page.Cleanup, SymbolRegular.Broom24), (Page.Plans, SymbolRegular.TargetArrow24), (Page.Boost, SymbolRegular.Rocket24),
        (Page.Startup, SymbolRegular.Power24), (Page.Uninstall, SymbolRegular.AppsList24), (Page.Leftovers, SymbolRegular.Shield24),
        (Page.History, SymbolRegular.History24), (Page.Settings, SymbolRegular.Settings24),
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

    private void Refresh()
    {
        Items = Matches();
        OnPropertyChanged(nameof(IsEmpty));
        // The list drops its selection when it receives new items, so select only afterwards.
        SelectedIndex = -1;
        SelectedIndex = Items.Count > 0 ? 0 : -1;
    }

    private IReadOnlyList<PaletteItem> Matches()
    {
        if (CommandParser.TryParseSpaceTarget(Query, out var target))
        {
            var conservative = Planner.Build(SampleCatalog.Candidates);
            var upTo = SampleCatalog.TotalOf(Risk.Low) + SampleCatalog.TotalOf(Risk.Review);
            return
            [
                new(Loc.Format("Palette_Conservative", Text.Gb(conservative.TotalGb)),
                    conservative.ShortfallGb(target) is var gap && gap > 0 ? Loc.Format("Plans_Shortfall", Text.Gb(gap)) : Loc.Get("Plans_Reached"),
                    SymbolRegular.Broom24, () => _plan(target)),
                new(Loc.Format("Palette_Balanced", Text.Gb(upTo)), Loc.Get("Plans_OfflineNo"), SymbolRegular.TargetArrow24, () => _plan(target)),
            ];
        }

        var text = Query.Trim();
        return Pages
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
