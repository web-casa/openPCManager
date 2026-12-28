using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPCManager.Core;
using OpenPCManager.Core.Scan;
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
        (Page.Home, SymbolRegular.Home24),
        (Page.Security, SymbolRegular.ShieldCheckmark24),
        (Page.CleanupHub, SymbolRegular.Broom24),
        (Page.Cleanup, SymbolRegular.Broom24),
        (Page.Space, SymbolRegular.DataPie24),
        (Page.SystemClean, SymbolRegular.Storage24),
        (Page.TidyTools, SymbolRegular.Folder24),
        (Page.Plans, SymbolRegular.TargetArrow24),
        (Page.Boost, SymbolRegular.Rocket24),
        (Page.Startup, SymbolRegular.Power24),
        (Page.Uninstall, SymbolRegular.AppsList24),
        (Page.Network, SymbolRegular.Globe24),
        (Page.Hardware, SymbolRegular.DeveloperBoard24),
        (Page.More, SymbolRegular.Apps24),
        (Page.Leftovers, SymbolRegular.Shield24),
        (Page.History, SymbolRegular.History24),
        (Page.Popups, SymbolRegular.Window24),
        (Page.ContextMenu, SymbolRegular.PanelRight24),
        (Page.Settings, SymbolRegular.Settings24),
    ];

    private readonly Action<Page> _navigate;
    private readonly Action<double> _plan;

    private readonly Func<ScanSnapshot?> _snapshot;

    /// <param name="snapshot">The last scan snapshot; null before the first one.</param>
    public PaletteViewModel(Action<Page> navigate, Action<double> plan, Func<ScanSnapshot?>? snapshot = null)
    {
        _navigate = navigate;
        _plan = plan;
        _snapshot = snapshot ?? (() => null);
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
    public bool IsBlank => Query.Length == 0;

    partial void OnQueryChanged(string value) => Refresh();

    private void Refresh()
    {
        Items = Matches();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsBlank));
        // The list drops its selection when it receives new items, so select only afterwards.
        SelectedIndex = -1;
        SelectedIndex = Items.Count > 0 ? 0 : -1;
    }

    private IReadOnlyList<PaletteItem> Matches()
    {
        if (CommandParser.TryParseSpaceTarget(Query, out var target))
        {
            var found = _snapshot();
            var note = Loc.Get("Palette_PlansNeedScan");
            if (found is { Candidates.Count: > 0 })
            {
                var low = ScanCandidate.Reclaimable(found.Candidates.Where(c => c.Rule.Risk == Risk.Low));
                var upTo = ScanCandidate.Reclaimable(found.Candidates.Where(c => c.Rule.Risk != Risk.Protected));
                note = Loc.Format("Palette_PlansNote", Text.Size(low), Text.Size(upTo));
            }

            return
            [
                new(Loc.Format("Palette_Plans", Text.Gb(target)),
                    note,
                    SymbolRegular.TargetArrow24, () => _plan(target)),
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
