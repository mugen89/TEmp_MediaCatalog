using System.Windows;
using System.Windows.Controls;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// Tiles in rows of equal columns, each column at least <see cref="MinColumnWidth"/> wide. A tile takes
/// <c>TilePanel.Span</c> columns (0: the whole row) and keeps its place in the order; one that doesn't fit starts the
/// next row, and a row's spare columns are shared out among its tiles, so rows are always full. Tiles of a row share its height.
/// </summary>
public sealed class TilePanel : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(nameof(MinColumnWidth), typeof(double), typeof(TilePanel),
        new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(TilePanel),
        new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached("Span", typeof(int), typeof(TilePanel),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetSpan(DependencyObject d) => (int)d.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject d, int value) => d.SetValue(SpanProperty, value);

    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    private readonly List<(UIElement Tile, int Row, int Col, int Span)> _slots = [];
    private readonly List<double> _rowHeights = [];
    private double _colWidth;

    private double WidthOf(int span) => _colWidth * span + Spacing * (span - 1);

    protected override Size MeasureOverride(Size available)
    {
        _slots.Clear();
        _rowHeights.Clear();
        var gap = Spacing;
        var width = double.IsInfinity(available.Width) ? MinColumnWidth * 3 + gap * 2 : available.Width;
        var cols = Math.Max(1, (int)Math.Floor((width + gap) / (Math.Max(40, MinColumnWidth) + gap)));
        _colWidth = Math.Max(0, (width - gap * (cols - 1)) / cols);

        // place: in order, a tile that doesn't fit the row's rest starts the next row; a row's spare columns are shared by its tiles
        var rows = new List<List<(UIElement Tile, int Span)>>();
        var current = new List<(UIElement Tile, int Span)>();
        var used = 0;
        foreach (UIElement tile in InternalChildren)
        {
            if (tile.Visibility == Visibility.Collapsed) continue;
            var span = GetSpan(tile);
            span = span <= 0 ? cols : Math.Min(span, cols);
            if (used > 0 && used + span > cols)
            {
                rows.Add(current);
                current = [];
                used = 0;
            }
            current.Add((tile, span));
            used += span;
        }
        if (current.Count > 0) rows.Add(current);
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var spare = cols - row.Sum(t => t.Span);
            var col = 0;
            for (var i = 0; i < row.Count; i++)
            {
                var span = row[i].Span + spare / row.Count + (i < spare % row.Count ? 1 : 0);
                _slots.Add((row[i].Tile, r, col, span));
                col += span;
            }
        }

        foreach (var (tile, r, _, span) in _slots)
        {
            tile.Measure(new Size(WidthOf(span), double.PositiveInfinity));
            while (_rowHeights.Count <= r) _rowHeights.Add(0);
            _rowHeights[r] = Math.Max(_rowHeights[r], tile.DesiredSize.Height);
        }
        var height = _rowHeights.Sum() + gap * Math.Max(0, _rowHeights.Count - 1);
        return new Size(double.IsInfinity(available.Width) ? width : available.Width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var gap = Spacing;
        var tops = new double[_rowHeights.Count];
        for (var r = 1; r < tops.Length; r++) tops[r] = tops[r - 1] + _rowHeights[r - 1] + gap;
        foreach (var (tile, row, col, span) in _slots)
            tile.Arrange(new Rect(col * (_colWidth + gap), tops[row], WidthOf(span), _rowHeights[row]));
        foreach (UIElement tile in InternalChildren)
            if (tile.Visibility == Visibility.Collapsed) tile.Arrange(new Rect());
        return final;
    }
}
