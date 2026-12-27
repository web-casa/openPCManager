using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenPCManager.App.ViewModels;
using OpenPCManager.Core.Space;

namespace OpenPCManager.App.Controls;

/// <summary>
/// Lightweight squarified treemap renderer. Read-only visualization: clicking a directory drills in,
/// right-clicking steps up one level, and hovering reports exact size, share and file count.
/// </summary>
public sealed class TreemapControl : FrameworkElement
{
    private static readonly (string Fill, string Border)[] LightTiles =
    [
        ("#CFE3FA", "#8DB9EB"),
        ("#CDECE2", "#82C9B5"),
        ("#DFDCFA", "#ABA4E8"),
        ("#FAE7C7", "#DFB671"),
        ("#D5ECF6", "#8EC2DA"),
        ("#DCEFD6", "#9AC68E"),
        ("#F7DCE4", "#DC9EB1"),
        ("#DFE7F1", "#A4B5C9"),
    ];

    private static readonly (string Fill, string Border)[] DarkTiles =
    [
        ("#1D3B61", "#3D6CA6"),
        ("#18423B", "#357B6F"),
        ("#2D2B59", "#58559C"),
        ("#4A371A", "#8C6A35"),
        ("#1A3E52", "#387494"),
        ("#1F4228", "#417A50"),
        ("#4B2535", "#8E4A65"),
        ("#26374D", "#4D6687"),
    ];

    public static (Color Fill, Color Border) TileColor(int index, bool dark)
    {
        var palette = dark ? DarkTiles : LightTiles;
        var entry = palette[((index % palette.Length) + palette.Length) % palette.Length];
        return (
            (Color)ColorConverter.ConvertFromString(entry.Fill),
            (Color)ColorConverter.ConvertFromString(entry.Border));
    }

    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(IReadOnlyList<SpaceNode>), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsChanged));

    public static readonly DependencyProperty DrillDownCommandProperty = DependencyProperty.Register(
        nameof(DrillDownCommand), typeof(ICommand), typeof(TreemapControl), new PropertyMetadata(null));

    public static readonly DependencyProperty GoUpCommandProperty = DependencyProperty.Register(
        nameof(GoUpCommand), typeof(ICommand), typeof(TreemapControl), new PropertyMetadata(null));

    public static readonly DependencyProperty HoverChangedCommandProperty = DependencyProperty.Register(
        nameof(HoverChangedCommand), typeof(ICommand), typeof(TreemapControl), new PropertyMetadata(null));

    private IReadOnlyList<TreemapRect> _rects = [];
    private TreemapRect? _hovered;

    public TreemapControl()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => Recompute();
    }

    public IReadOnlyList<SpaceNode>? Items
    {
        get => (IReadOnlyList<SpaceNode>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public ICommand? DrillDownCommand
    {
        get => (ICommand?)GetValue(DrillDownCommandProperty);
        set => SetValue(DrillDownCommandProperty, value);
    }

    public ICommand? GoUpCommand
    {
        get => (ICommand?)GetValue(GoUpCommandProperty);
        set => SetValue(GoUpCommandProperty, value);
    }

    public ICommand? HoverChangedCommand
    {
        get => (ICommand?)GetValue(HoverChangedCommandProperty);
        set => SetValue(HoverChangedCommandProperty, value);
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (TreemapControl)d;
        control._hovered = null;
        control.ToolTip = null;
        control.Recompute();
        control.NotifyHover(null);
    }

    private void Recompute()
    {
        var items = Items;
        if (items is null || items.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            _rects = [];
            InvalidateVisual();
            return;
        }

        var inputs = items
            .Where(n => n.Bytes > 0)
            .Select(n => new TreemapInput(
                n.IsAggregateFiles ? Loc.Format("Space_OtherFiles", n.FileCount) : n.Name,
                n.FullPath,
                n.Bytes,
                n.IsDirectory,
                n.IsAggregateFiles,
                n))
            .ToList();

        _rects = TreemapLayout.Compute(inputs, ActualWidth, ActualHeight);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var highContrast = SystemParameters.HighContrast;
        var dark = Palette.IsDark;
        var groundBrush = TryFindResource("RaisedBrush") as Brush ?? Brushes.Transparent;
        dc.DrawRectangle(groundBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));

        if (_rects.Count == 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(
            new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            FontStyles.Normal,
            FontWeights.SemiBold,
            FontStretches.Normal);
        var subTypeface = new Typeface(
            new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);

        var textColor = highContrast ? SystemColors.WindowTextColor : Palette.Get("Ink", dark);
        var textBrush = new SolidColorBrush(textColor);
        textBrush.Freeze();

        var hoverBorderBrush = highContrast
            ? SystemColors.HighlightBrush
            : TryFindResource("BrandBrush") as Brush ?? new SolidColorBrush(Palette.Brand(dark));

        foreach (var tile in _rects)
        {
            const double pad = 1.5;
            var w = Math.Max(0, tile.Width - pad * 2);
            var h = Math.Max(0, tile.Height - pad * 2);
            if (w <= 0 || h <= 0)
            {
                continue;
            }

            var bounds = new Rect(tile.X + pad, tile.Y + pad, w, h);
            var isHovered = ReferenceEquals(tile, _hovered);

            Brush fillBrush;
            Brush borderBrush;
            if (highContrast)
            {
                fillBrush = SystemColors.WindowBrush;
                borderBrush = isHovered ? hoverBorderBrush : SystemColors.WindowTextBrush;
            }
            else
            {
                var (fill, border) = TileColor(tile.ColorIndex, dark);
                fillBrush = new SolidColorBrush(fill);
                fillBrush.Freeze();
                borderBrush = isHovered ? hoverBorderBrush : new SolidColorBrush(border);
                if (!isHovered)
                {
                    borderBrush.Freeze();
                }
            }

            var pen = new Pen(borderBrush, isHovered ? 2.0 : 1.0);
            pen.Freeze();
            dc.DrawRoundedRectangle(fillBrush, pen, bounds, 4, 4);

            if (tile.Width >= 68 && tile.Height >= 28)
            {
                var maxTextWidth = Math.Max(0, w - 12);
                var label = LabelOf(tile);
                var clip = new RectangleGeometry(new Rect(bounds.X + 2, bounds.Y + 2, Math.Max(0, bounds.Width - 4), Math.Max(0, bounds.Height - 4)));
                dc.PushClip(clip);

                var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 12, textBrush, dpi)
                {
                    MaxTextWidth = maxTextWidth,
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                dc.DrawText(ft, new Point(bounds.X + 6, bounds.Y + 5));

                if (tile.Height >= 46)
                {
                    var sizeText = Text.Size(tile.Bytes);
                    var sub = new FormattedText(sizeText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, subTypeface, 11, textBrush, dpi)
                    {
                        MaxTextWidth = maxTextWidth,
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    dc.DrawText(sub, new Point(bounds.X + 6, bounds.Y + 22));
                }

                dc.Pop();
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        var hit = HitTestTile(point);
        if (!ReferenceEquals(hit, _hovered))
        {
            _hovered = hit;
            Cursor = hit is { IsDirectory: true } ? Cursors.Hand : Cursors.Arrow;
            ToolTip = hit is null ? null : FormatTooltip(hit);
            NotifyHover(hit);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered is not null)
        {
            _hovered = null;
            Cursor = Cursors.Arrow;
            ToolTip = null;
            NotifyHover(null);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var hit = HitTestTile(e.GetPosition(this));
        if (hit is { IsDirectory: true, Node: not null }
            && DrillDownCommand is { } command
            && command.CanExecute(hit.Node))
        {
            command.Execute(hit.Node);
            e.Handled = true;
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (GoUpCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    private TreemapRect? HitTestTile(Point point)
    {
        for (var i = 0; i < _rects.Count; i++)
        {
            var r = _rects[i];
            if (point.X >= r.X && point.X <= r.X + r.Width && point.Y >= r.Y && point.Y <= r.Y + r.Height)
            {
                return r;
            }
        }

        return null;
    }

    private void NotifyHover(TreemapRect? tile)
    {
        if (HoverChangedCommand is { } command && command.CanExecute(tile))
        {
            command.Execute(tile);
        }
    }

    private static string LabelOf(TreemapRect tile)
    {
        if (tile.Node is { IsAggregateFiles: true } agg)
        {
            return Loc.Format("Space_OtherFiles", agg.FileCount);
        }

        if (tile.IsAggregate)
        {
            return Loc.Get("Space_OtherShort");
        }

        return tile.Label;
    }

    private static string FormatTooltip(TreemapRect tile)
    {
        var label = LabelOf(tile);
        var share = $"{tile.Share * 100:0.#}%";
        var count = tile.Node?.FileCount ?? 0;
        var summary = Loc.Format("Space_HoverItem", label, Text.Size(tile.Bytes), share, count);
        return tile.IsDirectory ? summary + "\n" + Loc.Get("Space_HoverDirHint") : summary;
    }
}
