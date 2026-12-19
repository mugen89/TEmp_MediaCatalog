using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

// ---- rows: pages are one virtualized list of heterogeneous rows (header block, group headers, rows of tiles) ----

/// <summary>A row that can tell whether another row shows the same thing (so unchanged rows keep their containers).</summary>
public interface IRow { bool SameAs(object other); }

/// <summary>A block of the page bound to the page view-model (header, toolbar, footer…).</summary>
public sealed class PageRow(object page, string kind) : IRow
{
    public object Page { get; } = page;
    public string Kind { get; } = kind;
    public bool SameAs(object other) => other is PageRow p && p.Kind == Kind && ReferenceEquals(p.Page, Page);
}

public sealed class GroupRow(string title, string? meta, object? group = null) : IRow
{
    public string Title { get; } = title;
    public string? Meta { get; } = meta;
    public object? Group { get; } = group;
    public bool SameAs(object other) => other is GroupRow g && g.Title == Title && g.Meta == Meta && ReferenceEquals(g.Group, Group);
}

public sealed class EmptyRow(string title, string text) : IRow
{
    public string Title { get; } = title;
    public string Text { get; } = text;
    public bool SameAs(object other) => other is EmptyRow e && e.Title == Title && e.Text == Text;
}

public sealed class TileRow(IReadOnlyList<CatalogTileVM> items, double width, double height, double gap) : IRow
{
    public IReadOnlyList<CatalogTileVM> Items { get; } = items;
    public double TileWidth { get; } = width;
    public double TileHeight { get; } = height;
    public Thickness ItemMargin { get; } = new(0, 0, gap, gap);
    /// <summary>Tiles too narrow for their subtitle, rating, pills and heart: the name and counts only.</summary>
    public bool Small => TileWidth < 140;
    public bool SameAs(object other) => other is TileRow r && r.TileWidth == TileWidth && r.TileHeight == TileHeight && r.Items.SequenceEqual(Items);
}

public sealed class TileListRow(CatalogTileVM tile) : IRow
{
    public CatalogTileVM Tile { get; } = tile;
    public bool SameAs(object other) => other is TileListRow r && ReferenceEquals(r.Tile, Tile);
}

public sealed class ClipRow(IReadOnlyList<ClipVM> items, double width, double thumbHeight, double gap) : IRow
{
    public IReadOnlyList<ClipVM> Items { get; } = items;
    public double ClipWidth { get; } = width;
    public double ThumbHeight { get; } = thumbHeight;
    public Thickness ItemMargin { get; } = new(0, 0, gap, gap + 4);
    public bool SameAs(object other) => other is ClipRow r && r.ClipWidth == ClipWidth && r.Items.SequenceEqual(Items);
}

/// <summary>One clip on its own line: list view, series episode or course lesson (<see cref="Kind"/>).</summary>
public sealed class ClipLineRow(ClipVM clip, string kind) : IRow
{
    public ClipVM Clip { get; } = clip;
    public string Kind { get; } = kind;
    public bool SameAs(object other) => other is ClipLineRow r && ReferenceEquals(r.Clip, Clip) && r.Kind == Kind;
}

/// <summary>One chapter of a comic on its own line.</summary>
public sealed class ChapterRow(ChapterVM chapter) : IRow
{
    public ChapterVM Chapter { get; } = chapter;
    public bool SameAs(object other) => other is ChapterRow r && ReferenceEquals(r.Chapter, Chapter);
}

/// <summary>A row of chapter tiles (each chapter's first page).</summary>
public sealed class ChapterTileRow(IReadOnlyList<ChapterVM> items, double width, double thumbHeight, double gap) : IRow
{
    public IReadOnlyList<ChapterVM> Items { get; } = items;
    public double TileWidth { get; } = width;
    public double ThumbHeight { get; } = thumbHeight;
    public Thickness ItemMargin { get; } = new(0, 0, gap, gap + 2);
    public bool SameAs(object other) => other is ChapterTileRow r && r.TileWidth == TileWidth && r.ThumbHeight == ThumbHeight && r.Items.SequenceEqual(Items);
}

public sealed class SectionRow(SectionGroup group, string kind) : IRow
{
    public SectionGroup Group { get; } = group;
    public string Kind { get; } = kind;
    public bool SameAs(object other) => other is SectionRow r && ReferenceEquals(r.Group, Group) && r.Kind == Kind;
}

/// <summary>
/// Empty space at the end of a page. A bottom Padding on the list would clip the scrolled content
/// (the padding sits outside the scrolling panel), so the space is a row that scrolls with everything else.
/// </summary>
public sealed class SpacerRow(double height) : IRow
{
    public double Height { get; } = height;
    public bool SameAs(object other) => other is SpacerRow s && s.Height == Height;
}

/// <summary>
/// Picks a row's template from the view's resources: "Row.&lt;kind&gt;" for page blocks, "Line.&lt;kind&gt;" for clip lines,
/// "Section.&lt;kind&gt;" for section headers, else the implicit template of the row's type.
/// </summary>
public sealed class RowTemplateSelector : DataTemplateSelector
{
    private static readonly DataTemplate Spacer = BuildSpacer();

    private static DataTemplate BuildSpacer()
    {
        var f = new FrameworkElementFactory(typeof(Border));
        f.SetBinding(FrameworkElement.HeightProperty, new System.Windows.Data.Binding(nameof(SpacerRow.Height)));
        var t = new DataTemplate(typeof(SpacerRow)) { VisualTree = f };
        t.Seal();
        return t;
    }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
    {
        if (item is SpacerRow) return Spacer;
        if (item is null || container is not FrameworkElement fe) return null;
        var key = item switch
        {
            PageRow p => "Row." + p.Kind,
            ClipLineRow l => "Line." + l.Kind,
            SectionRow s => "Section." + s.Kind,
            _ => null,
        };
        if (key is not null && fe.TryFindResource(key) is DataTemplate t) return t;
        return fe.TryFindResource(new DataTemplateKey(item.GetType())) as DataTemplate;
    }
}

public static class Rows
{
    /// <summary>Make <paramref name="target"/> equal to <paramref name="next"/> with the fewest changes (keeps focus inside unchanged rows).</summary>
    public static void Sync(ObservableCollection<object> target, IReadOnlyList<object> next)
    {
        for (var i = 0; i < next.Count; i++)
        {
            if (i < target.Count)
            {
                var cur = target[i];
                if (!ReferenceEquals(cur, next[i]) && !(cur is IRow r && r.SameAs(next[i]))) target[i] = next[i];
            }
            else target.Add(next[i]);
        }
        while (target.Count > next.Count) target.RemoveAt(target.Count - 1);
    }

    /// <summary>How many items of at least <paramref name="min"/> fit, and the stretched width that fills the row.</summary>
    public static (int Cols, double Width) Fit(double available, double min, double gap)
    {
        if (available < min) return (1, Math.Max(80, available));
        var cols = Math.Max(1, (int)Math.Floor((available + gap) / (min + gap)));
        return (cols, Math.Floor((available - gap * (cols - 1)) / cols));
    }

    public static IEnumerable<IReadOnlyList<T>> Chunk<T>(IEnumerable<T> items, int size)
    {
        var buf = new List<T>(size);
        foreach (var x in items)
        {
            buf.Add(x);
            if (buf.Count == size) { yield return buf; buf = new List<T>(size); }
        }
        if (buf.Count > 0) yield return buf;
    }
}

/// <summary>Coalesces many change notifications into one rebuild on the dispatcher.</summary>
public sealed class Debouncer(Action action, DispatcherPriority priority = DispatcherPriority.Background)
{
    private bool _queued;
    public void Run()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, () => { _queued = false; action(); });
    }
}

// ---- context menus built in code ---------------------------------------------------------------

public static class Menus
{
    /// <summary>The menu opened last (dev screenshots log what it offers).</summary>
    public static ContextMenu? Last { get; private set; }

    public static ContextMenu Build(IEnumerable<object?> items)
    {
        var m = new ContextMenu();
        foreach (var i in items)
            if (i is not null) m.Items.Add(i);
        // drop leading / trailing / doubled separators
        while (m.Items.Count > 0 && m.Items[0] is Separator) m.Items.RemoveAt(0);
        while (m.Items.Count > 0 && m.Items[^1] is Separator) m.Items.RemoveAt(m.Items.Count - 1);
        for (var i = m.Items.Count - 1; i > 0; i--)
            if (m.Items[i] is Separator && m.Items[i - 1] is Separator) m.Items.RemoveAt(i);
        return m;
    }

    public static void Show(FrameworkElement target, IEnumerable<object?> items)
    {
        var m = Build(items);
        if (m.Items.Count == 0) return;
        m.PlacementTarget = target;
        m.Placement = PlacementMode.MousePoint;
        m.IsOpen = true;
        Last = m;
    }

    /// <summary>Open below a button (for "⋯" and "▾" buttons).</summary>
    public static void Drop(FrameworkElement button, IEnumerable<object?> items)
    {
        var m = Build(items);
        if (m.Items.Count == 0) return;
        m.PlacementTarget = button;
        m.Placement = PlacementMode.Bottom;
        m.VerticalOffset = 4;
        m.IsOpen = true;
        Last = m;
    }

    public static MenuItem Item(string header, string? glyph, Action click, bool enabled = true, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
        if (glyph is not null) mi.Icon = new TextBlock { Text = glyph, FontSize = 14 };
        mi.Click += (_, _) => click();
        return mi;
    }

    public static MenuItem Check(string header, bool isChecked, Action click)
    {
        var mi = new MenuItem { Header = header, IsCheckable = false, IsChecked = isChecked };
        mi.Click += (_, _) => click();
        return mi;
    }

    public static MenuItem Sub(string header, string? glyph, IEnumerable<object?> items)
    {
        var mi = new MenuItem { Header = header };
        if (glyph is not null) mi.Icon = new TextBlock { Text = glyph, FontSize = 14 };
        foreach (var i in items) if (i is not null) mi.Items.Add(i);
        if (mi.Items.Count == 0) mi.IsEnabled = false;
        return mi;
    }

    public static Separator Sep() => new();
}

// ---- small behaviors ---------------------------------------------------------------------------

public static class Behave
{
    /// <summary>
    /// For horizontal strips inside a vertically scrolling page: the wheel scrolls the page; Shift+wheel scrolls the strip.
    /// </summary>
    public static readonly DependencyProperty WheelToParentProperty = DependencyProperty.RegisterAttached(
        "WheelToParent", typeof(bool), typeof(Behave), new PropertyMetadata(false, (d, e) =>
        {
            if (d is not UIElement el) return;
            if ((bool)e.NewValue) el.PreviewMouseWheel += OnWheel; else el.PreviewMouseWheel -= OnWheel;
        }));
    public static bool GetWheelToParent(DependencyObject o) => (bool)o.GetValue(WheelToParentProperty);
    public static void SetWheelToParent(DependencyObject o, bool v) => o.SetValue(WheelToParentProperty, v);

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
            return;
        }
        if (sender is not DependencyObject d) return;
        var parent = VisualTreeHelper.GetParent(d) as UIElement;
        if (parent is null) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
    }

    /// <summary>Commit a TextBox on Enter by executing the given command.</summary>
    public static readonly DependencyProperty EnterCommandProperty = DependencyProperty.RegisterAttached(
        "EnterCommand", typeof(ICommand), typeof(Behave), new PropertyMetadata(null, (d, e) =>
        {
            if (d is not TextBox tb) return;
            tb.KeyDown -= OnEnter;
            if (e.NewValue is not null) tb.KeyDown += OnEnter;
        }));
    public static ICommand? GetEnterCommand(DependencyObject o) => (ICommand?)o.GetValue(EnterCommandProperty);
    public static void SetEnterCommand(DependencyObject o, ICommand? v) => o.SetValue(EnterCommandProperty, v);

    private static void OnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox tb) return;
        tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        var cmd = GetEnterCommand(tb);
        if (cmd?.CanExecute(null) == true) cmd.Execute(null);
        e.Handled = true;
    }

    public static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    public static ScrollViewer? FindScroll(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroll(VisualTreeHelper.GetChild(root, i)) is { } s) return s;
        return null;
    }
}

/// <summary>
/// A page's place in its list. The offset is kept on the page while it scrolls (<see cref="PageVM.ScrollOffset"/>), so
/// a page shown again with Back goes back there once its rows are in. Until then (or until the user scrolls, clicks or
/// types) nothing is recorded, as rows come and go while the page loads.
/// </summary>
public sealed class PagePlace
{
    private readonly ItemsControl _list;
    private ScrollViewer? _sv;
    private PageVM? _page;
    private double? _goTo;
    private long _since;

    public PagePlace(ItemsControl list)
    {
        _list = list;
        // the user moves the list: their place wins over one still to be restored
        list.PreviewMouseWheel += (_, _) => _goTo = null;
        list.PreviewMouseLeftButtonDown += (_, _) => _goTo = null;
        list.PreviewKeyDown += (_, _) => _goTo = null;
        list.Loaded += (_, _) => Hook();
    }

    /// <summary>The view shows <paramref name="page"/> now (null: none).</summary>
    public void Attach(PageVM? page)
    {
        _page = page;
        _goTo = page?.ScrollOffset is > 0 and var y ? y : null;
        _since = Environment.TickCount64;
        Hook();
    }

    /// <summary>The view's rows changed: a place still to be restored is taken once they are laid out.</summary>
    public void RowsReady()
    {
        Hook(); // the list's scroll viewer exists once its template is in: from then on the place is recorded
        if (_goTo is null || _page is null) return;
        var page = _page;
        _list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!ReferenceEquals(page, _page) || _goTo is not { } y || _sv is null) return;
            _sv.ScrollToVerticalOffset(y);
            // rows are measured as they come into view, so the list may not reach that far yet: try again with the
            // next rows, for a moment (a page reloading on Back rebuilds its rows once or twice)
            if (_sv.ScrollableHeight + 1 >= y && Environment.TickCount64 - _since > 1500 || Environment.TickCount64 - _since > 4000)
                _goTo = null;
        });
    }

    private void Hook()
    {
        if (_sv is not null) return;
        _sv = Behave.FindScroll(_list);
        if (_sv is not null) _sv.ScrollChanged += (_, _) => { if (_goTo is null && _page is { } p) p.ScrollOffset = _sv.VerticalOffset; };
    }
}
