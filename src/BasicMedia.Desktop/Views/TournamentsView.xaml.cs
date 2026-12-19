using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>The Tournaments page: setup, the match (two cards sized to fit), the bracket, results, standings and history.</summary>
public partial class TournamentsView : UserControl
{
    public static readonly DependencyProperty ThumbWidthProperty =
        DependencyProperty.Register(nameof(ThumbWidth), typeof(double), typeof(TournamentsView), new PropertyMetadata(320d));

    public static readonly DependencyProperty ThumbHeightProperty =
        DependencyProperty.Register(nameof(ThumbHeight), typeof(double), typeof(TournamentsView), new PropertyMetadata(180d));

    /// <summary>The width of a contender's picture (and card).</summary>
    public double ThumbWidth { get => (double)GetValue(ThumbWidthProperty); set => SetValue(ThumbWidthProperty, value); }

    /// <summary>The height of a contender's picture (16:9 of its width).</summary>
    public double ThumbHeight { get => (double)GetValue(ThumbHeightProperty); set => SetValue(ThumbHeightProperty, value); }

    // A card: its margin (8 each side), padding (6) and border (1) around the picture; the VS between the two.
    private const double CardChrome = 30;
    private const double VersusWidth = 50;
    private const double MaxPicture = 620;
    private TournamentsVM? _vm;

    public TournamentsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as TournamentsVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as TournamentsVM); Focus(); Relayout(); };
        Unloaded += (_, _) => Attach(null);
        MatchScroll.SizeChanged += (_, _) => Relayout();
        PreviewKeyDown += OnKey;
    }

    private void Attach(TournamentsVM? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVm;
        _vm = vm;
        if (vm is null) return;
        vm.PropertyChanged += OnVm;
        Relayout();
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TournamentsVM.ShowMatch) or nameof(TournamentsVM.IsPlay)) Relayout();
    }

    /// <summary>The two cards as large as fit: side by side across the width (up to a cap), and within the height.</summary>
    private void Relayout()
    {
        if (MatchScroll.ActualWidth <= 0) return;
        var width = MatchScroll.ActualWidth - 20; // room for a scroll bar
        var byWidth = Math.Min(MaxPicture, (width - VersusWidth) / 2 - CardChrome);
        // the match label and the row below the cards take about 110; a card's text about 100
        var byHeight = MatchScroll.ActualHeight - 110 - 100 - CardChrome / 2;
        var picture = Math.Floor(Math.Max(160, Math.Min(byWidth, byHeight * 16 / 9)));
        ThumbWidth = picture;
        ThumbHeight = Math.Floor(picture * 9 / 16);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_vm is not { IsPlay: true, ShowMatch: true } vm || Keyboard.Modifiers != ModifierKeys.None
            || Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem) return;
        // a clip playing in its card keeps its own keys (arrows seek, Space pauses): only the digits it hands on pick
        if (e.Key is Key.Left or Key.Right or Key.Space && InPlayer(e.OriginalSource)) return;
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1 or Key.Left:
                vm.PickNumber(1);
                e.Handled = true;
                break;
            case Key.D2 or Key.NumPad2 or Key.Right:
                vm.PickNumber(2);
                e.Handled = true;
                break;
            case Key.Space:
                vm.NextMatchCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private static bool InPlayer(object source) =>
        source is DependencyObject d && (d is Player.InlinePlayer || Behave.FindAncestor<Player.InlinePlayer>(d) is not null);

    // ---- the match ----

    private void SideBySide_Click(object sender, RoutedEventArgs e) => _vm?.WatchTogether();

    private void Watch_Click(object sender, MouseButtonEventArgs e)
    {
        if (Item<ContenderVM>(sender) is not { } side || _vm is not { } vm || side.IsPlaying) return; // a playing card's clicks are the video's
        if (side.Clip is { } c && ClipActions.QueueClick(c)) return; // Ctrl+click while the player plays: into its queue
        if (vm.InCard && side.Clip is not null) side.IsPlaying = true;
        else vm.Watch(side);
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (Item<ContenderVM>(sender) is not { } side || _vm is not { } vm) return;
        await vm.Pick(side); // reports its own errors
        Focus(); // the clicked button went with the old cards: keep the keys working
    }

    private void Side_Rated(object sender, RoutedEventArgs e)
    {
        if (Item<ContenderVM>(sender) is { Clip: { } clip }) _vm?.Rate(clip, clip.Rating);
    }

    private void Shots_Click(object sender, RoutedEventArgs e)
    {
        if (Item<ContenderVM>(sender) is { Clip: { } clip }) _ = ClipShots.ShowAsync(clip, null);
    }

    private void Side_Menu(object sender, MouseButtonEventArgs e)
    {
        if (Item<ContenderVM>(sender) is not { } side || _vm is not { } vm || sender is not FrameworkElement fe) return;
        e.Handled = true;
        var clip = side.Clip;
        Menus.Show(fe,
        [
            clip is null ? null : side.IsPlaying
                ? Menus.Item("Stop it here", Glyph.Close, () => side.IsPlaying = false)
                : Menus.Item("Play it here, in its card", Glyph.Video, () => side.IsPlaying = true),
            clip is null ? null : Menus.Item("Watch in the player", Glyph.Play, () => vm.Watch(side)),
            .. (clip is null ? [] : ClipActions.QueueItems([clip])),
            Menus.Item("Wins this match", Glyph.Trophy, () => _ = vm.Pick(side), vm.CanPick),
            Menus.Sep(),
            clip is null ? null : Menus.Check("Favorite", clip.Favorite, () => vm.SetFavorite(clip, !clip.Favorite)),
            clip is null ? null : Menus.Check("Watched", clip.Watched, () => vm.SetWatched(clip, !clip.Watched)),
            .. (clip is null ? [] : ClipActions.EditItems(clip)),
            Menus.Item("Open the catalog", Glyph.Library, () => vm.OpenCatalog(side.Entrant.CatalogId)),
            Menus.Sep(),
            Menus.Item("Another match", Glyph.Next, () => vm.NextMatchCommand.Execute(null), vm.CanNextMatch),
        ]);
    }

    private void Box_Click(object sender, MouseButtonEventArgs e)
    {
        if (Item<BracketBoxVM>(sender) is { IsReady: true } box) _vm?.FocusMatch(box);
    }

    // ---- results ----

    private void Placing_Click(object sender, MouseButtonEventArgs e)
    {
        if (Item<EntrantVM>(sender) is { } entrant && !(entrant.Clip is { } c && ClipActions.QueueClick(c))) _vm?.Play(entrant.Clip);
    }

    private void Placing_Menu(object sender, MouseButtonEventArgs e)
    {
        if (Item<EntrantVM>(sender) is { } entrant && sender is FrameworkElement fe)
        {
            e.Handled = true;
            ClipMenu(fe, entrant.Clip, entrant.CatalogId);
        }
    }

    private void ChampionPicture_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm?.Champion is { } champion && !(champion.Clip is { } c && ClipActions.QueueClick(c))) _vm.Play(champion.Clip);
    }

    private void ChampionCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Champion is { } champion) _vm.OpenCatalog(champion.CatalogId);
    }

    // ---- standings and history ----

    private void ClipStanding_Click(object sender, MouseButtonEventArgs e)
    {
        if (Item<ClipStandingVM>(sender) is { } s && !(s.Clip is { } c && ClipActions.QueueClick(c))) _vm?.Play(s.Clip);
    }

    private void ClipStanding_Menu(object sender, MouseButtonEventArgs e)
    {
        if (Item<ClipStandingVM>(sender) is { } s && sender is FrameworkElement fe)
        {
            e.Handled = true;
            ClipMenu(fe, s.Clip, s.CatalogId);
        }
    }

    private void CatalogStanding_Click(object sender, MouseButtonEventArgs e)
    {
        if (Item<CatalogStandingVM>(sender) is { } s) _vm?.OpenCatalog(s.CatalogId);
    }

    private void ClipMenu(FrameworkElement fe, ClipVM? clip, long? catalogId)
    {
        if (_vm is not { } vm) return;
        Menus.Show(fe,
        [
            clip is null ? null : Menus.Item("Play", Glyph.Play, () => vm.Play(clip)),
            .. (clip is null ? [] : ClipActions.QueueItems([clip])),
            Menus.Item("Open the catalog", Glyph.Library, () => vm.OpenCatalog(catalogId)),
            Menus.Sep(),
            .. (clip is null ? [] : ClipActions.EditItems(clip)),
        ]);
    }

    private void History_Click(object sender, MouseButtonEventArgs e)
    {
        if (Item<TournamentRowVM>(sender) is { } row) _ = _vm?.OpenAsync(row.Id);
    }

    private void History_Menu(object sender, MouseButtonEventArgs e)
    {
        if (Item<TournamentRowVM>(sender) is not { } row || _vm is not { } vm || sender is not FrameworkElement fe) return;
        e.Handled = true;
        Menus.Show(fe,
        [
            Menus.Item(row.IsComplete ? "Open the results" : "Carry on", row.IsComplete ? Glyph.Trophy : Glyph.Play, () => _ = vm.OpenAsync(row.Id)),
            Menus.Sep(),
            Menus.Item("Delete…", Glyph.Delete, () => _ = vm.Delete(row)),
        ]);
    }

    private void HistoryDelete_Click(object sender, RoutedEventArgs e)
    {
        if (Item<TournamentRowVM>(sender) is { } row) _ = _vm?.Delete(row);
    }

    private void GoNew_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm) vm.Tab = "new";
    }

    private void GoHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm) vm.Tab = "history";
    }
}
