using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;
using BasicMedia.Desktop.Views;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// The screenshots of the clip playing, in a side panel of the player or the grid (beside the video: nothing can be
/// drawn over a web view). A click plays the clip from that moment; right-click makes one the cover, saves a copy or
/// deletes it (asked here, not in the main window). A bigger picture shows on hover.
/// </summary>
public sealed class ShotsPanel : Grid
{
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(16, 0, 14, 8) };
    private readonly Border _confirm = new() { Margin = new Thickness(12, 0, 12, 8), Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Visibility = Visibility.Collapsed };
    private readonly WrapPanel _tiles = new() { Margin = new Thickness(10, 0, 6, 12) };
    private readonly ScrollViewer _scroll;
    private ClipVM? _clip;
    private int _seq;

    /// <summary>Play the clip from this time (seconds).</summary>
    public event Action<double>? Seek;
    /// <summary>The clip's screenshots or cover changed here.</summary>
    public event Action<ClipVM>? Changed;

    public ShotsPanel()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        Children.Add(_summary);
        _confirm.SetResourceReference(Border.BackgroundProperty, "B.Surface2");
        SetRow(_confirm, 1);
        Children.Add(_confirm);
        _scroll = new ScrollViewer { Content = _tiles, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        SetRow(_scroll, 2);
        Children.Add(_scroll);
    }

    /// <summary>The clip whose screenshots show (null: none).</summary>
    public ClipVM? Clip
    {
        get => _clip;
        set
        {
            if (ReferenceEquals(_clip, value)) return;
            _clip = value;
            _ = ReloadAsync();
        }
    }

    public int Count { get; private set; }

    /// <summary>Reads the clip's screenshots again (after one was taken).</summary>
    public async Task ReloadAsync()
    {
        var seq = ++_seq;
        _confirm.Visibility = Visibility.Collapsed;
        var clip = _clip;
        if (clip is not { Id: > 0 })
        {
            Count = 0;
            _tiles.Children.Clear();
            _summary.Text = clip is null ? "" : "Screenshots are kept for catalog clips: add this one to a catalog to keep them.";
            return;
        }
        var shots = await Task.Run(() => App.Lib.Clips.Screenshots(clip.Id));
        if (seq != _seq) return;
        Count = shots.Count;
        _summary.Text = shots.Count == 0
            ? "No screenshots of this clip yet. The camera button (or S) takes one."
            : $"{LinkActions.Count(shots.Count, "screenshot", "screenshots")} · click one to play from there, right-click for more";
        var cover = clip.Clip.CoverIsShot ? clip.Clip.CoverPath : null;
        _tiles.Children.Clear();
        foreach (var s in shots) _tiles.Children.Add(Tile(clip, s, s.Path == cover));
    }

    private FrameworkElement Tile(ClipVM clip, Screenshot s, bool isCover)
    {
        var time = ClipShots.Time(s.T);
        var grid = new Grid { Width = 140, Height = 79, Margin = new Thickness(4), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var img = new CoverView { Source = s.Path, Radius = 6 };
        img.SetResourceReference(CoverView.FallbackProperty, "B.Surface2");
        grid.Children.Add(img);
        var frame = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(isCover ? 2 : 1), IsHitTestVisible = false };
        frame.SetResourceReference(Border.BorderBrushProperty, isCover ? "B.Accent" : "B.Border");
        grid.Children.Add(frame);
        grid.Children.Add(Label(time, HorizontalAlignment.Left, VerticalAlignment.Bottom, accent: false));
        if (isCover) grid.Children.Add(Label("cover", HorizontalAlignment.Right, VerticalAlignment.Top, accent: true));

        // a bigger picture on hover
        var big = new CoverView { Source = s.Path, Radius = 6, Width = 384, Height = 216 };
        big.SetResourceReference(CoverView.FallbackProperty, "B.Surface2");
        var tipText = new TextBlock { Text = $"At {time} · click to play from here", Margin = new Thickness(2, 6, 2, 0), FontSize = 11.5 };
        grid.ToolTip = new ToolTip { Content = new StackPanel { Children = { big, tipText } }, Padding = new Thickness(6) };
        ToolTipService.SetInitialShowDelay(grid, 500);

        grid.MouseLeftButtonUp += (_, _) => Seek?.Invoke(s.T);
        grid.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            Menus.Show(grid,
            [
                Menus.Item($"Play from {time}", Glyph.Play, () => Seek?.Invoke(s.T)),
                isCover
                    ? Menus.Item("Reset the clip's cover", Glyph.Refresh, () => SetCover(clip, null))
                    : Menus.Item("Make it the clip's cover", Glyph.Photo, () => SetCover(clip, s.Path)),
                Menus.Sep(),
                Menus.Item("Save a copy…", Glyph.Save, () => _ = PictureExport.SaveCopyAsync(s.Path)),
                Menus.Item("Delete…", Glyph.Delete, () => AskDelete(clip, s)),
            ]);
        };
        return grid;
    }

    private void SetCover(ClipVM clip, string? path)
    {
        App.Lib.Clips.SetCover(clip.Id, path, isShot: path is not null);
        ClipActions.Refresh(clip);
        Changed?.Invoke(clip);
        _ = ReloadAsync();
    }

    /// <summary>Asks here (the main window's dialogs would open behind the player) and deletes on a second click.</summary>
    private void AskDelete(ClipVM clip, Screenshot s)
    {
        var text = new TextBlock { Text = $"Delete the screenshot at {ClipShots.Time(s.T)}?", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        var del = new Button { Content = "Delete", Margin = new Thickness(0, 0, 6, 0) };
        del.SetResourceReference(StyleProperty, "BtnDanger");
        var keep = new Button { Content = "Keep it" };
        keep.SetResourceReference(StyleProperty, "BtnGhost");
        del.Click += async (_, _) =>
        {
            _confirm.Visibility = Visibility.Collapsed;
            try
            {
                await Task.Run(() => App.Lib.Clips.DeleteScreenshot(s.Id));
                ClipActions.Refresh(clip);
                Changed?.Invoke(clip);
            }
            catch (Exception e) { App.Log(e); }
            await ReloadAsync();
        };
        keep.Click += (_, _) => _confirm.Visibility = Visibility.Collapsed;
        _confirm.Child = new StackPanel { Children = { text, new StackPanel { Orientation = Orientation.Horizontal, Children = { del, keep } } } };
        _confirm.Visibility = Visibility.Visible;
    }

    private static Border Label(string text, HorizontalAlignment h, VerticalAlignment v, bool accent)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(5),
            HorizontalAlignment = h, VerticalAlignment = v, IsHitTestVisible = false,
            Background = accent ? null : new SolidColorBrush(Color.FromArgb(0xB3, 0, 0, 0)),
            Child = new TextBlock { Text = text, FontSize = 10, Foreground = Brushes.White },
        };
        if (accent) b.SetResourceReference(Border.BackgroundProperty, "B.Accent");
        return b;
    }
}
