using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Core.Data;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// Tags as chips. Type one and press Enter (or a comma) to add it; the tags already used in the profile show under the
/// box (the most used first, those that match as you type), and a click adds one; Tab takes the first that matches.
/// × or Backspace in the empty box takes a tag off. A tag typed in another case than one already used takes that
/// one's spelling, so the same tag isn't made twice.
/// </summary>
public sealed class TagBox : StackPanel
{
    public delegate void TagClickedHandler(object sender, TagClickedEventArgs e);

    public sealed class TagClickedEventArgs(RoutedEvent routed, string tag) : RoutedEventArgs(routed)
    {
        public string Name { get; } = tag;
    }

    /// <summary>The user added or took off a tag (<see cref="Value"/> has the new list).</summary>
    public static readonly RoutedEvent ChangedEvent = EventManager.RegisterRoutedEvent(nameof(Changed), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TagBox));
    /// <summary>A chip's name was clicked (only when <see cref="NamesClickable"/>).</summary>
    public static readonly RoutedEvent TagClickedEvent = EventManager.RegisterRoutedEvent(nameof(TagClicked), RoutingStrategy.Bubble, typeof(TagClickedHandler), typeof(TagBox));

    public event RoutedEventHandler Changed { add => AddHandler(ChangedEvent, value); remove => RemoveHandler(ChangedEvent, value); }
    public event TagClickedHandler TagClicked { add => AddHandler(TagClickedEvent, value); remove => RemoveHandler(TagClickedEvent, value); }

    public static readonly DependencyProperty TagsProperty = DependencyProperty.Register(nameof(Tags), typeof(IEnumerable), typeof(TagBox),
        new PropertyMetadata(null, (d, e) => ((TagBox)d).OnTagsSource(e.OldValue as IEnumerable, e.NewValue as IEnumerable)));
    public static readonly DependencyProperty SuggestionsProperty = DependencyProperty.Register(nameof(Suggestions), typeof(IEnumerable<TagUse>), typeof(TagBox),
        new PropertyMetadata(null, (d, _) => ((TagBox)d).PaintSuggestions()));
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(nameof(Placeholder), typeof(string), typeof(TagBox),
        new PropertyMetadata("Add a tag", (d, e) => ((TagBox)d)._placeholder.Text = e.NewValue as string ?? ""));
    public static readonly DependencyProperty LowercaseProperty = DependencyProperty.Register(nameof(Lowercase), typeof(bool), typeof(TagBox));
    public static readonly DependencyProperty NamesClickableProperty = DependencyProperty.Register(nameof(NamesClickable), typeof(bool), typeof(TagBox),
        new PropertyMetadata(false, (d, _) => ((TagBox)d).PaintChips()));
    public static readonly DependencyProperty ClickTipProperty = DependencyProperty.Register(nameof(ClickTip), typeof(string), typeof(TagBox),
        new PropertyMetadata("Show what's tagged {0}"));
    public static readonly DependencyProperty AlwaysSuggestProperty = DependencyProperty.Register(nameof(AlwaysSuggest), typeof(bool), typeof(TagBox),
        new PropertyMetadata(false, (d, _) => ((TagBox)d).PaintSuggestions()));
    public static readonly DependencyProperty MaxSuggestionsProperty = DependencyProperty.Register(nameof(MaxSuggestions), typeof(int), typeof(TagBox),
        new PropertyMetadata(12, (d, _) => ((TagBox)d).PaintSuggestions()));

    /// <summary>The tags shown: any list of strings (a collection that changes is followed).</summary>
    public IEnumerable? Tags { get => (IEnumerable?)GetValue(TagsProperty); set => SetValue(TagsProperty, value); }
    /// <summary>The tags used in the profile, the most used first (<see cref="CatalogRepo.TagUse"/>).</summary>
    public IEnumerable<TagUse>? Suggestions { get => (IEnumerable<TagUse>?)GetValue(SuggestionsProperty); set => SetValue(SuggestionsProperty, value); }
    public string Placeholder { get => (string)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    /// <summary>Tags kept in lower case (catalog tags are).</summary>
    public bool Lowercase { get => (bool)GetValue(LowercaseProperty); set => SetValue(LowercaseProperty, value); }
    /// <summary>A chip's name is a link (<see cref="TagClicked"/>).</summary>
    public bool NamesClickable { get => (bool)GetValue(NamesClickableProperty); set => SetValue(NamesClickableProperty, value); }
    /// <summary>The tooltip of a clickable name: {0} is the tag.</summary>
    public string ClickTip { get => (string)GetValue(ClickTipProperty); set => SetValue(ClickTipProperty, value); }
    /// <summary>Show the suggestions all the time (in a dialog), not only while typing in the box.</summary>
    public bool AlwaysSuggest { get => (bool)GetValue(AlwaysSuggestProperty); set => SetValue(AlwaysSuggestProperty, value); }
    public int MaxSuggestions { get => (int)GetValue(MaxSuggestionsProperty); set => SetValue(MaxSuggestionsProperty, value); }

    private readonly List<string> _tags = [];
    private readonly Border _box;
    private readonly WrapPanel _wrap = new();
    private readonly Grid _entry = new() { MinWidth = 110, Margin = new Thickness(2, 3, 2, 3), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _input = new() { MinWidth = 110, Padding = new Thickness(2, 1, 2, 1), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _placeholder = new() { Text = "Add a tag", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
    private readonly WrapPanel _sugg = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private INotifyCollectionChanged? _watched;
    private bool _painting;

    public TagBox()
    {
        _input.SetResourceReference(StyleProperty, "SelectableText");
        _input.IsReadOnly = false;
        _input.Cursor = Cursors.IBeam;
        _input.SetResourceReference(TextBox.CaretBrushProperty, "B.Accent");
        _input.PreviewKeyDown += OnKey;
        _input.TextChanged += (_, _) => OnTyped();
        _input.GotKeyboardFocus += (_, _) => { PaintFocus(); PaintSuggestions(); };
        _input.LostKeyboardFocus += (_, _) => { PaintFocus(); PaintSuggestions(); };
        _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        _entry.Children.Add(_placeholder);
        _entry.Children.Add(_input);

        _box = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(5, 3, 5, 3), Cursor = Cursors.IBeam, Child = _wrap };
        _box.SetResourceReference(Border.BackgroundProperty, "B.Surface3");
        _box.SetResourceReference(Border.BorderBrushProperty, "B.Border");
        _box.MouseLeftButtonDown += (_, e) =>
        {
            // a click on the box's free space types in it
            if (e.OriginalSource is DependencyObject d && IsInChip(d)) return;
            _input.Focus();
            e.Handled = true;
        };
        _box.MouseEnter += (_, _) => PaintFocus();
        _box.MouseLeave += (_, _) => PaintFocus();
        Children.Add(_box);
        Children.Add(_sugg);
        PaintChips();
    }

    /// <summary>The tags now, with anything typed in the box and not yet added.</summary>
    public List<string> Value()
    {
        AddTyped(raise: false);
        return [.. _tags];
    }

    /// <summary>Puts the caret in the box.</summary>
    public void FocusInput() => _input.Focus();

    // ---- the tags ----------------------------------------------------------------------------------

    private void OnTagsSource(IEnumerable? old, IEnumerable? now)
    {
        if (_watched is not null) _watched.CollectionChanged -= OnSourceChanged;
        _watched = now as INotifyCollectionChanged;
        if (_watched is not null) _watched.CollectionChanged += OnSourceChanged;
        LoadFromSource();
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e) => LoadFromSource();

    private void LoadFromSource()
    {
        if (_painting) return;
        _tags.Clear();
        if (Tags is { } src)
            foreach (var o in src)
                if (o?.ToString() is { Length: > 0 } t && !_tags.Contains(t, StringComparer.OrdinalIgnoreCase)) _tags.Add(t);
        PaintChips();
        PaintSuggestions();
    }

    /// <summary>The tag as it should be kept: trimmed, spaces folded, the spelling already used when there is one.</summary>
    private string Normalize(string raw)
    {
        var t = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length == 0) return "";
        if (Suggestions?.FirstOrDefault(s => s.Name.Equals(t, StringComparison.OrdinalIgnoreCase)) is { } known) t = known.Name;
        return Lowercase ? t.ToLowerInvariant() : t;
    }

    private bool Add(string raw, bool raise = true)
    {
        var t = Normalize(raw);
        if (t.Length == 0 || _tags.Contains(t, StringComparer.OrdinalIgnoreCase)) return false;
        _tags.Add(t);
        PaintChips();
        PaintSuggestions();
        if (raise) Raise();
        return true;
    }

    private void Remove(string tag)
    {
        if (!_tags.Remove(tag)) return;
        PaintChips();
        PaintSuggestions();
        Raise();
    }

    private void AddTyped(bool raise = true)
    {
        var text = _input.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        _input.Text = "";
        var added = false;
        foreach (var part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)) added |= Add(part, raise: false);
        if (added && raise) Raise();
    }

    private void Raise()
    {
        // the source list follows (when it can), without the box repainting from it
        if (Tags is IList<string> list && !list.IsReadOnly)
        {
            _painting = true;
            try
            {
                list.Clear();
                foreach (var t in _tags) list.Add(t);
            }
            finally { _painting = false; }
        }
        RaiseEvent(new RoutedEventArgs(ChangedEvent, this));
    }

    // ---- typing ------------------------------------------------------------------------------------

    private void OnTyped()
    {
        _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var text = _input.Text;
        var cut = text.LastIndexOfAny([',', ';']);
        if (cut >= 0)
        {
            // "a, b, c": every finished part becomes a tag, the rest stays to type on
            var done = text[..cut];
            var rest = text[(cut + 1)..].TrimStart();
            _input.Text = rest;
            _input.CaretIndex = rest.Length;
            var added = false;
            foreach (var part in done.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)) added |= Add(part, raise: false);
            if (added) Raise();
            return;
        }
        PaintSuggestions();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var text = _input.Text;
        switch (e.Key)
        {
            case Key.Enter when !string.IsNullOrWhiteSpace(text):
                AddTyped();
                e.Handled = true; // the dialog's Enter waits until the box is empty
                break;
            case Key.Tab when !string.IsNullOrWhiteSpace(text) && Keyboard.Modifiers == ModifierKeys.None:
                // the first tag that matches, else what's typed
                if (Matches(text).FirstOrDefault() is { } first) { _input.Text = ""; Add(first.Name); }
                else AddTyped();
                e.Handled = true;
                break;
            case Key.Back when text.Length == 0 && _tags.Count > 0:
                Remove(_tags[^1]);
                e.Handled = true;
                break;
            case Key.Escape when text.Length > 0:
                _input.Text = "";
                e.Handled = true;
                break;
        }
    }

    // ---- painting ------------------------------------------------------------------------------------

    private static bool IsInChip(DependencyObject d)
    {
        for (; d is not null and not TagBox; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { Tag: "chip" }) return true;
        return false;
    }

    private void PaintFocus()
    {
        var key = _input.IsKeyboardFocused ? "B.Accent" : _box.IsMouseOver ? "B.BorderStrong" : "B.Border";
        _box.SetResourceReference(Border.BorderBrushProperty, key);
    }

    private void PaintChips()
    {
        _wrap.Children.Clear();
        foreach (var tag in _tags) _wrap.Children.Add(Chip(tag));
        _wrap.Children.Add(_entry);
        _placeholder.Text = _tags.Count == 0 ? Placeholder : "Add another";
    }

    private FrameworkElement Chip(string tag)
    {
        var name = new TextBlock { Text = tag, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        if (NamesClickable)
        {
            name.Cursor = Cursors.Hand;
            name.ToolTip = string.Format(ClickTip, $"“{tag}”");
            name.MouseEnter += (_, _) => name.TextDecorations = TextDecorations.Underline;
            name.MouseLeave += (_, _) => name.TextDecorations = null;
            name.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                RaiseEvent(new TagClickedEventArgs(TagClickedEvent, tag));
            };
        }
        var x = new Button { MinWidth = 18, MinHeight = 18, Padding = new Thickness(2), Margin = new Thickness(4, 0, 0, 0), Focusable = false, ToolTip = $"Take “{tag}” off" };
        x.SetResourceReference(StyleProperty, "BtnIcon");
        x.Content = new TextBlock { Text = Glyph.Close, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 8.5 };
        x.Click += (_, e) => { e.Handled = true; Remove(tag); };
        var chip = new Border { Padding = new Thickness(9, 2, 3, 2), Margin = new Thickness(0, 2, 5, 2), Tag = "chip", Cursor = Cursors.Arrow };
        chip.SetResourceReference(StyleProperty, "SoftPill");
        chip.SetResourceReference(Border.BackgroundProperty, "B.Surface2");
        chip.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, x } };
        return chip;
    }

    private IEnumerable<TagUse> Matches(string typed)
    {
        var t = typed.Trim();
        var pool = (Suggestions ?? []).Where(s => !_tags.Contains(s.Name, StringComparer.OrdinalIgnoreCase));
        if (t.Length == 0) return pool;
        return pool.Where(s => s.Name.Contains(t, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(s => s.Name.StartsWith(t, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1);
    }

    private void PaintSuggestions()
    {
        var show = (AlwaysSuggest || _input.IsKeyboardFocused) && Suggestions is not null;
        var list = show ? Matches(_input.Text).Take(Math.Max(1, MaxSuggestions)).ToList() : [];
        _sugg.Children.Clear();
        if (list.Count == 0)
        {
            _sugg.Visibility = Visibility.Collapsed;
            return;
        }
        var label = new TextBlock { Text = _input.Text.Trim().Length > 0 ? "Matching:" : "Used before:", FontSize = 11.5, Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        _sugg.Children.Add(label);
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            var b = new Button { Focusable = false, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 5, 4), FontSize = 11.5,
                ToolTip = i == 0 && _input.Text.Trim().Length > 0 ? $"Add “{s.Name}” (Tab) · used {s.Count}×" : $"Add “{s.Name}” · used {s.Count}×" };
            b.SetResourceReference(StyleProperty, "BtnGhost");
            b.Content = new TextBlock { Text = "+ " + s.Name };
            b.Click += (_, e) =>
            {
                e.Handled = true;
                _input.Text = "";
                Add(s.Name);
                _input.Focus();
            };
            _sugg.Children.Add(b);
        }
        _sugg.Visibility = Visibility.Visible;
    }
}
