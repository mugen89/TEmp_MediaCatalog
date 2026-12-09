using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Core;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>
/// A clip's screenshots (the container's ClipScreenshots): view them full-window, make one the clip's cover, play the
/// clip from that moment, save a copy, or delete one.
/// </summary>
public static class ClipShots
{
    private static Library Lib => App.Lib;
    private static ShellVM Shell => ShellVM.Instance;

    /// <summary>Open the panel for <paramref name="clip"/>; <paramref name="owner"/> (its catalog page) is told about changes and plays it in context.</summary>
    public static async Task ShowAsync(ClipVM clip, CatalogVM? owner)
    {
        Action<bool>? close = null;
        var body = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        var summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        summary.SetResourceReference(FrameworkElement.StyleProperty, "Dim");
        top.Children.Add(buttons);
        top.Children.Add(summary);
        body.Children.Add(top);
        var tiles = new WrapPanel { Margin = new Thickness(-4) };
        var scroll = new ScrollViewer { Content = tiles, MaxHeight = 540, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        body.Children.Add(scroll);

        void Changed()
        {
            if (Lib.Clips.Get(clip.Id) is { } fresh) clip.Reload(fresh);
            owner?.ClipChanged(clip.Id);
        }

        void Play(double? at)
        {
            close?.Invoke(true);
            if (owner is not null) owner.Play(clip, at);
            else PlayerWindow.Play([clip], 0, null, at);
        }

        void Rebuild()
        {
            var shots = Lib.Clips.Screenshots(clip.Id);
            var cover = clip.Clip.CoverIsShot ? clip.Clip.CoverPath : null;
            summary.Text = shots.Count == 0
                ? "No screenshots yet. Play the clip and press the camera button (or S) to capture the current frame."
                : $"{LinkActions.Count(shots.Count, "screenshot", "screenshots")} · click one to view it, right-click for more";
            buttons.Children.Clear();
            buttons.Children.Add(Btn("Play clip", Glyph.Play, "Btn", () => Play(null)));
            if (cover is not null)
                buttons.Children.Add(Btn("Reset cover", Glyph.Refresh, "BtnGhost", () =>
                {
                    Lib.Clips.SetCover(clip.Id, null, false);
                    Changed();
                    Rebuild();
                    Shell.Toast("The clip's cover is back to its default", "ok");
                }));
            tiles.Children.Clear();
            for (var i = 0; i < shots.Count; i++)
                tiles.Children.Add(Tile(shots, i, cover));
        }

        FrameworkElement Tile(List<Screenshot> shots, int index, string? cover)
        {
            var s = shots[index];
            var isCover = s.Path == cover;
            var grid = new Grid { Width = 196, Height = 110, Margin = new Thickness(4), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = $"At {Time(s.T)}" };
            var img = new CoverView { Source = s.Path, Radius = 8 };
            img.SetResourceReference(CoverView.FallbackProperty, "B.Surface2");
            grid.Children.Add(img);
            var frame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(isCover ? 2 : 1), IsHitTestVisible = false };
            frame.SetResourceReference(Border.BorderBrushProperty, isCover ? "B.Accent" : "B.Border");
            grid.Children.Add(frame);
            grid.Children.Add(Label(Time(s.T), HorizontalAlignment.Left, accent: false));
            if (isCover) grid.Children.Add(Label("cover", HorizontalAlignment.Right, accent: true));

            // Quick actions on hover.
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
            bar.Children.Add(Mini(Glyph.Photo, "Make it the clip's cover", () => SetCover(s)));
            bar.Children.Add(Mini(Glyph.Play, $"Play the clip from {Time(s.T)}", () => Play(s.T)));
            bar.Children.Add(Mini(Glyph.Save, "Save a copy…", () => _ = PictureExport.SaveCopyAsync(s.Path)));
            bar.Children.Add(Mini(Glyph.Delete, "Delete…", () => _ = Delete(s)));
            grid.Children.Add(bar);
            grid.MouseEnter += (_, _) => bar.Visibility = Visibility.Visible;
            grid.MouseLeave += (_, _) => bar.Visibility = Visibility.Collapsed;
            grid.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && FindButton(d)) return;
                View(shots, index);
            };
            grid.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                Menus.Show(grid,
                [
                    Menus.Item("View", Glyph.View, () => View(shots, index)),
                    Menus.Item($"Play from {Time(s.T)}", Glyph.Play, () => Play(s.T)),
                    isCover ? null : Menus.Item("Make it the clip's cover", Glyph.Photo, () => SetCover(s)),
                    Menus.Sep(),
                    Menus.Item("Save a copy…", Glyph.Save, () => _ = PictureExport.SaveCopyAsync(s.Path)),
                    Menus.Item("Delete…", Glyph.Delete, () => _ = Delete(s)),
                ]);
            };
            return grid;
        }

        void SetCover(Screenshot s)
        {
            Lib.Clips.SetCover(clip.Id, s.Path, isShot: true);
            Changed();
            Rebuild();
            Shell.Toast("Cover set", "ok");
        }

        async Task<bool> Delete(Screenshot s)
        {
            if (!await Dialogs.Confirm("Delete this screenshot?", $"The screenshot at {Time(s.T)} is deleted from the clip.")) return false;
            Lib.Clips.DeleteScreenshot(s.Id);
            Changed();
            Rebuild();
            return true;
        }

        void View(List<Screenshot> shots, int index)
        {
            static Screenshot Of(ViewerImage i) => (Screenshot)i.Tag!;
            ImageViewer.Show(shots.Select(x => new ViewerImage(x.Path, $"{clip.Title} · {Time(x.T)}", null, x)).ToList(), index,
            [
                new("Play from here", Glyph.Play, i => { Play(Of(i).T); return Task.FromResult(ViewerAfter.Close); }),
                new("Make it the cover", Glyph.Photo, i => { SetCover(Of(i)); return Task.FromResult(ViewerAfter.Stay); }),
                new("Save a copy…", Glyph.Save, async i => { await PictureExport.SaveCopyAsync(Of(i).Path); return ViewerAfter.Stay; }),
                new("Delete", Glyph.Delete, async i => await Delete(Of(i)) ? ViewerAfter.Removed : ViewerAfter.Stay, Danger: true),
            ]);
        }

        Rebuild();
        await Dialogs.Show($"Screenshots · {clip.Title}", body, "Close", null, width: 860, closer: c => close = c);
    }

    public static string Time(double t)
    {
        var s = (int)Math.Max(0, Math.Floor(t));
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    private static Button Btn(string label, string icon, string style, Action click)
    {
        var b = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        Ui.SetIcon(b, icon);
        b.Click += (_, _) => click();
        return b;
    }

    private static Button Mini(string icon, string tip, Action click)
    {
        var b = new Button { ToolTip = tip, Margin = new Thickness(2, 0, 2, 0), Background = new SolidColorBrush(Color.FromArgb(0xB3, 0, 0, 0)), Foreground = Brushes.White };
        b.SetResourceReference(FrameworkElement.StyleProperty, "BtnIcon");
        Ui.SetIcon(b, icon);
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private static Border Label(string text, HorizontalAlignment side, bool accent)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(6),
            HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
            Background = accent ? null : new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
            Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = Brushes.White },
        };
        if (accent) b.SetResourceReference(Border.BackgroundProperty, "B.Accent");
        return b;
    }

    private static bool FindButton(DependencyObject d)
    {
        for (var x = d; x is not null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is ButtonBase) return true;
        return false;
    }
}
