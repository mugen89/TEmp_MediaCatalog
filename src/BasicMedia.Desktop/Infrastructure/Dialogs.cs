using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using BasicMedia.Desktop.Controls;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>Modal dialogs drawn inside the shell window (scrim + card), stackable.</summary>
public static class Dialogs
{
    public static Grid? Layer { get; set; }
    public static int OpenCount => Layer?.Children.Count ?? 0;
    private static readonly List<Action<bool>> Closers = [];

    /// <summary>Cancels every open dialog (used by dev screenshots between shots).</summary>
    public static void CloseAll()
    {
        foreach (var close in Closers.ToList()) close(false);
    }

    /// <summary>Confirms the newest open dialog as its OK button would (used by dev screenshots).</summary>
    public static void AcceptTop()
    {
        if (Closers.Count > 0) Closers[^1](true);
    }

    /// <param name="closer">Receives a function that closes the dialog from code (true = OK).</param>
    /// <param name="keys">Esc and Enter answer it (off for a dialog only a click should answer: long work's Stop).</param>
    public static Task<bool> Show(string title, UIElement body, string ok = "OK", string? cancel = "Cancel", bool danger = false,
        double width = 480, Func<bool>? validate = null, string? subtitle = null, Action<Action<bool>>? closer = null, bool keys = true)
    {
        var tcs = new TaskCompletionSource<bool>();
        if (Layer is null) { tcs.SetResult(false); return tcs.Task; }

        var frame = new Grid();
        var scrim = new Border();
        scrim.SetResourceReference(Border.BackgroundProperty, "B.Scrim");
        frame.Children.Add(scrim);

        var card = new Border
        {
            Width = width, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 18),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24),
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.45, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "B.Surface2");
        card.SetResourceReference(Border.BorderBrushProperty, "B.BorderStrong");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        var t = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        head.Children.Add(t);
        if (subtitle is not null)
        {
            var st = new TextBlock { Text = subtitle, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            st.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
            head.Children.Add(st);
        }
        grid.Children.Add(head);

        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 4, 0) };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);
        card.Child = grid;
        frame.Children.Add(card);

        void Close(bool result)
        {
            if (tcs.Task.IsCompleted) return;
            if (result && validate is not null && !validate()) return;
            if (Layer is { } layer)
            {
                layer.Children.Remove(frame);
                if (layer.Children.Count == 0) layer.Visibility = Visibility.Collapsed;
            }
            Closers.Remove(Close);
            tcs.TrySetResult(result);
        }
        closer?.Invoke(Close);
        Closers.Add(Close);

        if (cancel is not null)
        {
            var c = new Button { Content = cancel, Margin = new Thickness(0, 0, 8, 0), MinWidth = 90 };
            c.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
            c.Click += (_, _) => Close(false);
            buttons.Children.Add(c);
        }
        var okBtn = new Button { Content = ok, MinWidth = 90 };
        okBtn.SetResourceReference(FrameworkElement.StyleProperty, danger ? "BtnDanger" : "BtnPrimary");
        okBtn.Click += (_, _) => Close(true);
        buttons.Children.Add(okBtn);

        scrim.MouseLeftButtonDown += (_, _) => { if (cancel is not null) Close(false); };
        frame.PreviewKeyDown += (_, e) =>
        {
            if (!keys) { if (e.Key is Key.Escape or Key.Enter or Key.Space) e.Handled = true; return; }
            if (e.Key == Key.Escape) { Close(false); e.Handled = true; }
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is not TextBox { AcceptsReturn: true } && Keyboard.FocusedElement is not Button)
            { Close(true); e.Handled = true; }
        };
        frame.Loaded += (_, _) =>
        {
            card.MaxHeight = Math.Max(240, Layer.ActualHeight - 60);
            var first = FindFirstInput(body);
            // a one-line box starts selected (typing replaces it); a text area keeps its text and puts the caret first
            if (first is not null) { first.Focus(); if (first is TextBox { AcceptsReturn: false } tb) tb.SelectAll(); }
            else if (keys) okBtn.Focus();
            else
            {
                // keys go to the dialog (and are swallowed), not to whatever opened it
                card.Focusable = true;
                card.FocusVisualStyle = null;
                card.Focus();
            }
        };

        Layer.Children.Add(frame);
        Layer.Visibility = Visibility.Visible;
        return tcs.Task;
    }

    public static Task<bool> Confirm(string title, string message, string ok = "Delete", bool danger = true) =>
        Show(title, Para(message), ok, "Cancel", danger, 440);

    public static Task Info(string title, string message) => Show(title, Para(message), "OK", null, false, 460);

    public static async Task<string?> Prompt(string title, string label, string? initial = null, string ok = "Save", bool multiline = false, string? placeholder = null)
    {
        var f = new Form();
        var v = f.Text(label, initial, placeholder, multiline);
        return await Show(title, f.Panel, ok, width: multiline ? 560 : 440) ? v() : null;
    }

    public static async Task<string?> Pin(string title, string? subtitle = null)
    {
        var f = new Form();
        var v = f.Password("PIN");
        return await Show(title, f.Panel, "Unlock", subtitle: subtitle, width: 360) ? v() : null;
    }

    public static TextBlock Para(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        return t;
    }

    private static Control? FindFirstInput(DependencyObject root)
    {
        if (root is TextBox or PasswordBox or ComboBox) return (Control)root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindFirstInput(VisualTreeHelper.GetChild(root, i)) is { } c) return c;
        if (root is Panel p)
            foreach (var child in p.Children)
                if (child is DependencyObject d && FindFirstInput(d) is { } c2) return c2;
        return null;
    }
}

/// <summary>Builds a labelled form in code; each field returns a getter for its current value.</summary>
public sealed class Form
{
    public StackPanel Panel { get; } = new();

    private void Row(string? label, UIElement el, string? hint = null)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (label is not null)
        {
            var l = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
            box.Children.Add(l);
        }
        box.Children.Add(el);
        if (hint is not null)
        {
            var h = new TextBlock { Text = hint, FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            h.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
            box.Children.Add(h);
        }
        Panel.Children.Add(box);
    }

    public void Add(string? label, UIElement el, string? hint = null) => Row(label, el, hint);

    public void Heading(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 10) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        Panel.Children.Add(t);
    }

    public void Note(string text) => Panel.Children.Add(new Border { Margin = new Thickness(0, 0, 0, 12), Child = Dialogs.Para(text) });

    public Func<string> Text(string label, string? value, string? placeholder = null, bool multiline = false, string? hint = null)
    {
        var tb = new TextBox { Text = value ?? "" };
        if (multiline) { tb.SetResourceReference(FrameworkElement.StyleProperty, "TextArea"); tb.MinHeight = 110; tb.MaxHeight = 260; }
        if (placeholder is not null) Ui.SetPlaceholder(tb, placeholder);
        Row(label, tb, hint);
        return () => tb.Text;
    }

    public Func<double> Number(string label, double value, double min = double.MinValue, double max = double.MaxValue, string? hint = null)
    {
        var tb = new TextBox { Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture), Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        Row(label, tb, hint);
        return () => double.TryParse(tb.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            ? Math.Clamp(d, min, max) : value;
    }

    public Func<string?> Combo(string label, IEnumerable<(string Value, string Label)> options, string? selected, string? hint = null)
    {
        var cb = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (v, l) in options)
        {
            var item = new ComboBoxItem { Content = l, Tag = v };
            cb.Items.Add(item);
            if (v == selected) cb.SelectedItem = item;
        }
        if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
        Row(label, cb, hint);
        return () => (cb.SelectedItem as ComboBoxItem)?.Tag as string;
    }

    public Func<bool> Check(string label, bool value, string? hint = null)
    {
        var c = new CheckBox { Content = label, IsChecked = value };
        Row(null, c, hint);
        return () => c.IsChecked == true;
    }

    public Func<double> Slider(string label, double min, double max, double value, string format = "0", double step = 1)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        var s = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 5, IsSnapToTickEnabled = step > 0, TickFrequency = step, VerticalAlignment = VerticalAlignment.Center };
        var v = new TextBlock { Text = value.ToString(format), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        v.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        s.ValueChanged += (_, e) => v.Text = e.NewValue.ToString(format);
        Grid.SetColumn(v, 1);
        grid.Children.Add(s);
        grid.Children.Add(v);
        Row(label, grid);
        return () => s.Value;
    }

    public Func<string> Password(string label)
    {
        var p = new PasswordBox();
        Row(label, p);
        return () => p.Password;
    }

    public static readonly string[] Swatches =
        ["#22C55E", "#10B981", "#84CC16", "#14B8A6", "#06B6D4", "#3B82F6", "#6366F1", "#8B5CF6", "#D946EF", "#EC4899", "#F43F5E", "#EF4444", "#F97316", "#F59E0B", "#EAB308", "#94A3B8"];

    public Func<string> Color(string label, string? value)
    {
        var current = value ?? Swatches[0];
        var wrap = new WrapPanel();
        var buttons = new List<Border>();
        foreach (var hex in Swatches)
        {
            var b = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
                Background = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(hex)), BorderThickness = new Thickness(3), Tag = hex,
            };
            b.MouseLeftButtonUp += (_, _) => { current = hex; Paint(); };
            buttons.Add(b);
            wrap.Children.Add(b);
        }
        void Paint()
        {
            foreach (var b in buttons)
            {
                if (string.Equals((string)b.Tag, current, StringComparison.OrdinalIgnoreCase)) b.SetResourceReference(Border.BorderBrushProperty, "B.Text");
                else b.BorderBrush = Brushes.Transparent;
            }
        }
        Paint();
        Row(label, wrap);
        return () => current;
    }

    /// <summary>A row of mutually exclusive choices (segmented control).</summary>
    public Func<string> Segments(string label, IEnumerable<(string Value, string Label)> options, string selected)
    {
        var host = new Border { HorizontalAlignment = HorizontalAlignment.Left };
        host.SetResourceReference(FrameworkElement.StyleProperty, "SegmentHost");
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var group = Guid.NewGuid().ToString("N");
        var current = selected;
        foreach (var (v, l) in options)
        {
            var rb = new RadioButton { Content = l, GroupName = group, IsChecked = v == selected };
            rb.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
            rb.Checked += (_, _) => current = v;
            sp.Children.Add(rb);
        }
        host.Child = sp;
        Row(label, host);
        return () => current;
    }
}
