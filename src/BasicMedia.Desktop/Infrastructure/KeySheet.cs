using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>F1: every keyboard shortcut, grouped, with a way to change them (<see cref="KeyEditor"/>).</summary>
public static class KeySheet
{
    private static bool _open;

    public static async Task ShowAsync()
    {
        if (_open) return;
        _open = true;
        try
        {
            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition());
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            cols.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel();
            var right = new StackPanel();
            Grid.SetColumn(right, 2);
            cols.Children.Add(left);
            cols.Children.Add(right);

            var groups = KeyMap.Actions.Select(a => a.Group).Concat(KeyMap.Fixed.Select(f => f.Group)).Distinct().ToList();
            foreach (var g in groups)
            {
                var rows = KeyMap.Actions.Where(a => a.Group == g).Select(a => (Keys: KeyMap.Display(a), a.Label, Custom: KeyMap.IsCustom(a.Id)))
                    .Concat(KeyMap.Fixed.Where(f => f.Group == g).Select(f => (f.Keys, f.Label, Custom: false))).ToList();
                // The player's long list goes on the right, the rest fills the left first.
                var target = g == KeyMap.PlayerPage || g == KeyMap.PlayerWin || g.StartsWith("Play together") || g.StartsWith("Picture") ? right : left;
                target.Children.Add(Heading(g));
                foreach (var (keys, label, custom) in rows) target.Children.Add(Row(keys, label, custom));
            }

            var panel = new StackPanel();
            panel.Children.Add(cols);
            var customize = new Button { Content = "Change shortcuts…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
            Ui.SetIcon(customize, Glyph.Edit);
            Action<bool>? close = null;
            customize.Click += (_, _) => { close?.Invoke(false); _ = KeyEditor.ShowAsync(); };
            panel.Children.Add(customize);
            await Dialogs.Show("Keyboard shortcuts", panel, "Close", null, width: 900, subtitle: "Highlighted keys are your own. Settings › Keyboard changes them.",
                closer: c => close = c);
        }
        finally { _open = false; }
    }

    private static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        return t;
    }

    internal static Border KeyCap(string keys, bool accent = false)
    {
        var t = new TextBlock { Text = keys, FontSize = 12, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI") };
        t.SetResourceReference(TextBlock.ForegroundProperty, accent ? "B.Accent" : "B.Text");
        var b = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 2), BorderThickness = new Thickness(1), Child = t, HorizontalAlignment = HorizontalAlignment.Left };
        b.SetResourceReference(Border.BackgroundProperty, "B.Surface");
        b.SetResourceReference(Border.BorderBrushProperty, accent ? "B.Accent" : "B.BorderStrong");
        return b;
    }

    private static Grid Row(string keys, string label, bool custom)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var cap = KeyCap(keys, custom);
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        l.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        Grid.SetColumn(l, 1);
        g.Children.Add(cap);
        g.Children.Add(l);
        return g;
    }
}

/// <summary>Change the keyboard shortcuts: click a key, press the new one (Esc cancels). Saved at once.</summary>
public static class KeyEditor
{
    public static async Task ShowAsync()
    {
        var list = new StackPanel();
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), MinHeight = 18 };
        note.SetResourceReference(TextBlock.ForegroundProperty, "B.Warn");
        KeyEventHandler? capture = null;

        void StopCapture()
        {
            if (capture is not null && Dialogs.Layer is { } layer) layer.PreviewKeyDown -= capture;
            capture = null;
        }

        void Build()
        {
            list.Children.Clear();
            foreach (var group in KeyMap.Actions.Select(a => a.Group).Distinct())
            {
                var h = new TextBlock { Text = group.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 6) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
                list.Children.Add(h);
                foreach (var a in KeyMap.Actions.Where(x => x.Group == group)) list.Children.Add(Row(a));
            }
        }

        Grid Row(KeyAction a)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var l = new TextBlock { Text = a.Label, VerticalAlignment = VerticalAlignment.Center };
            l.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
            var key = new Button { Content = KeyMap.Display(a), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = a.Kind == KeyKind.Player ? "Click, then press one key (no Ctrl/Alt)" : "Click, then press the new shortcut" };
            if (KeyMap.IsCustom(a.Id)) key.SetResourceReference(Control.ForegroundProperty, "B.Accent");
            key.Click += (_, _) =>
            {
                StopCapture();
                key.Content = "Press a key…  (Esc cancels)";
                capture = (_, e) =>
                {
                    e.Handled = true;
                    var k = e.Key == Key.System ? e.SystemKey : e.Key;
                    if (k == Key.Escape) { StopCapture(); Build(); return; }
                    string? val;
                    if (a.Kind == KeyKind.Player)
                    {
                        if (Keyboard.Modifiers != ModifierKeys.None) { note.Text = "Player keys are single keys without Ctrl, Alt or Shift."; return; }
                        val = KeyMap.PageKey(k);
                        if (val is null) { note.Text = "The player can't use that key; try a letter, an arrow, Space or punctuation."; return; }
                    }
                    else
                    {
                        val = KeyMap.Gesture(k, Keyboard.Modifiers);
                        if (val is null) return; // a lone modifier: wait for the key
                        if (Keyboard.Modifiers == ModifierKeys.None && k is not (>= Key.F1 and <= Key.F24) && k is not (Key.Insert or Key.Pause))
                        {
                            note.Text = "App shortcuts need Ctrl or Alt (F-keys work alone), so they don't get in the way of typing.";
                            return;
                        }
                    }
                    StopCapture();
                    if (KeyMap.Conflict(a, val) is { } other)
                    {
                        KeyMap.Set(other.Id, "");
                        note.Text = $"{KeyMap.Display(val, a.Kind)} was used by “{other.Label}” ({other.Group}); that one is now off.";
                    }
                    else note.Text = "";
                    KeyMap.Set(a.Id, val);
                    Build();
                };
                if (Dialogs.Layer is { } layer) layer.PreviewKeyDown += capture;
                key.Focus();
            };
            var off = new Button { ToolTip = "Turn this shortcut off", Margin = new Thickness(4, 0, 0, 0) };
            off.SetResourceReference(FrameworkElement.StyleProperty, "BtnIcon");
            Ui.SetIcon(off, Glyph.Close);
            off.Click += (_, _) => { StopCapture(); KeyMap.Set(a.Id, ""); note.Text = ""; Build(); };
            var reset = new Button { ToolTip = $"Back to {KeyMap.Display(a.Default, a.Kind)}", Visibility = KeyMap.IsCustom(a.Id) ? Visibility.Visible : Visibility.Hidden };
            reset.SetResourceReference(FrameworkElement.StyleProperty, "BtnIcon");
            Ui.SetIcon(reset, Glyph.Refresh);
            reset.Click += (_, _) =>
            {
                StopCapture();
                if (KeyMap.Conflict(a, a.Default) is { } other) KeyMap.Set(other.Id, "");
                KeyMap.Set(a.Id, null);
                note.Text = "";
                Build();
            };
            Grid.SetColumn(key, 1);
            Grid.SetColumn(off, 2);
            Grid.SetColumn(reset, 3);
            g.Children.Add(l);
            g.Children.Add(key);
            g.Children.Add(off);
            g.Children.Add(reset);
            return g;
        }

        Build();
        var panel = new StackPanel();
        panel.Children.Add(note);
        panel.Children.Add(list);
        var all = new Button { Content = "Reset all to the defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        all.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
        all.Click += async (_, _) =>
        {
            StopCapture();
            if (!await Dialogs.Confirm("Reset all shortcuts?", "Every shortcut goes back to its default key.", "Reset", danger: false)) return;
            KeyMap.ResetAll();
            note.Text = "";
            Build();
        };
        panel.Children.Add(all);
        try
        {
            await Dialogs.Show("Change shortcuts", panel, "Done", null, width: 640, subtitle: "Changes are saved at once. F1 shows them all.");
        }
        finally { StopCapture(); }
        ShellVM.Instance.Toast("Shortcuts saved", "ok");
    }
}
