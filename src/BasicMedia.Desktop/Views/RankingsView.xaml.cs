using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>The Rankings page: battle cards sized to fit the window, and the standings.</summary>
public partial class RankingsView : UserControl
{
    public static readonly DependencyProperty ThumbHeightProperty =
        DependencyProperty.Register(nameof(ThumbHeight), typeof(double), typeof(RankingsView), new PropertyMetadata(180d));

    /// <summary>The height of a card's picture (16:9 of the card's width).</summary>
    public double ThumbHeight { get => (double)GetValue(ThumbHeightProperty); set => SetValue(ThumbHeightProperty, value); }

    // A card: its margin (8 each side), padding (6) and border (1) around the picture.
    private const double CardChrome = 30;
    private const double MaxPicture = 500;
    private RankingsVM? _vm;

    public RankingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as RankingsVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as RankingsVM); Focus(); Relayout(); };
        Unloaded += (_, _) => Attach(null);
        Scroll.SizeChanged += (_, _) => Relayout();
        PreviewKeyDown += OnKey;
    }

    private void Attach(RankingsVM? vm)
    {
        if (_vm is not null)
        {
            _vm.Cards.CollectionChanged -= OnCards;
            _vm.PropertyChanged -= OnVm;
        }
        _vm = vm;
        if (vm is null) return;
        vm.Cards.CollectionChanged += OnCards;
        vm.PropertyChanged += OnVm;
        Relayout();
    }

    private void OnCards(object? sender, NotifyCollectionChangedEventArgs e) => Relayout();

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RankingsVM.Columns) or nameof(RankingsVM.IsBattle)) Relayout();
    }

    /// <summary>Cards as large as fit: the row fills the width (up to a cap) and every row fits the height.</summary>
    private void Relayout()
    {
        if (_vm is not { } vm || Scroll.ActualWidth <= 0) return;
        var cols = Math.Max(1, vm.Columns);
        var rows = Math.Max(1, (int)Math.Ceiling(Math.Max(1, vm.Cards.Count) / (double)cols));
        var width = Scroll.ActualWidth - 20; // room for a scroll bar
        var byWidth = Math.Min(MaxPicture, width / cols - CardChrome);
        // the prompt and the Skip row take about 120; a card's text about 100
        var byHeight = (Scroll.ActualHeight - 120) / rows - 100 - CardChrome / 2;
        var picture = Math.Floor(Math.Max(120, Math.Min(byWidth, byHeight * 16 / 9)));
        ThumbHeight = Math.Floor(picture * 9 / 16);
        CardList.Width = (picture + CardChrome) * cols;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_vm is not { IsBattle: true } vm || Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem) return;
        var n = e.Key switch
        {
            >= Key.D1 and <= Key.D8 => e.Key - Key.D0,
            >= Key.NumPad1 and <= Key.NumPad8 => e.Key - Key.NumPad0,
            _ => 0,
        };
        if (n > 0 && Keyboard.Modifiers == ModifierKeys.None)
        {
            vm.PickNumber(n);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            vm.DrawCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static BattleCardVM? Card(object sender) => (sender as FrameworkElement)?.DataContext as BattleCardVM;

    private void SideBySide_Click(object sender, RoutedEventArgs e) => _vm?.WatchTogether();

    private void Watch_Click(object sender, MouseButtonEventArgs e)
    {
        if (Card(sender) is { } card) _vm?.Watch(card);
    }

    private async void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (Card(sender) is not { } card || _vm is not { } vm) return;
        await vm.Pick(card); // reports its own errors
        Focus(); // the clicked button went with the old cards: keep the keys working
    }

    private void Card_Rated(object sender, RoutedEventArgs e)
    {
        if (Card(sender) is { } card) _vm?.Rate(card.Clip, card.Clip.Rating);
    }

    private void Card_Menu(object sender, MouseButtonEventArgs e)
    {
        if (Card(sender) is not { } card || _vm is not { } vm || sender is not FrameworkElement fe) return;
        e.Handled = true;
        Menus.Show(fe,
        [
            Menus.Item("Watch", Glyph.Play, () => vm.Watch(card)),
            Menus.Item(vm.IsRandom ? "Pick it" : vm.BattleSize > 2 ? "Pick it as the best" : "Pick it", Glyph.Trophy, () => _ = vm.Pick(card)),
            Menus.Sep(),
            Menus.Item("Open the catalog", Glyph.Library, () => vm.OpenCatalog(card.Clip)),
            Menus.Item(card.Clip.ShotCount > 0 ? $"Screenshots ({card.Clip.ShotCount})…" : "Screenshots…", Glyph.Camera, () => _ = ClipShots.ShowAsync(card.Clip, null)),
            Menus.Sep(),
            Menus.Item("Skip these", Glyph.Next, () => vm.DrawCommand.Execute(null)),
        ]);
    }

    private void Standing_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is StandingVM s) _vm?.Play(s.Clip);
    }

    private void Standing_Menu(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not StandingVM s || _vm is not { } vm || sender is not FrameworkElement fe) return;
        e.Handled = true;
        Menus.Show(fe,
        [
            Menus.Item("Play", Glyph.Play, () => vm.Play(s.Clip)),
            Menus.Item("Open the catalog", Glyph.Library, () => vm.OpenCatalog(s.Clip)),
            Menus.Item(s.Clip.ShotCount > 0 ? $"Screenshots ({s.Clip.ShotCount})…" : "Screenshots…", Glyph.Camera, () => _ = ClipShots.ShowAsync(s.Clip, null)),
        ]);
    }

    private void PickChip_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipVM clip) _vm?.Play(clip);
    }

    private void PickRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipVM clip) _vm?.RemovePick(clip);
    }
}
