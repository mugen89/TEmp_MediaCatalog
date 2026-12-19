using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class HomeView : UserControl
{
    private const double Gap = 16;
    private readonly System.Collections.ObjectModel.ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private readonly PagePlace _place;
    private HomeVM? _vm;
    private PageRow? _filters, _continue, _continueRead;
    private double _lastWidth;

    public HomeView()
    {
        InitializeComponent();
        _rebuild = new Debouncer(Rebuild);
        _place = new PagePlace(List);
        List.ItemsSource = _rows;
        DataContextChanged += (_, _) => Attach(DataContext as HomeVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as HomeVM); };
        Unloaded += (_, _) => Attach(null);
        List.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        SizeChanged += (_, _) => FrozenScroll.MaxHeight = Math.Max(160, ActualHeight * 0.45); // frozen filters never take the page
        // the Read page: Ctrl + wheel zooms the tiles
        PreviewMouseWheel += (_, e) => { if (_vm is { ShowZoom: true } vm && ZoomBar.Wheel(e, vm.Zoom, vm.ZoomMax) is { } z) vm.Zoom = z; };
    }

    private void Attach(HomeVM? vm)
    {
        if (_vm is not null)
        {
            _vm.Tiles.CollectionChanged -= OnCollection;
            _vm.Groups.CollectionChanged -= OnCollection;
            _vm.ContinueClips.CollectionChanged -= OnCollection;
            _vm.ContinueChapters.CollectionChanged -= OnCollection;
            _vm.PropertyChanged -= OnVm;
        }
        _vm = vm;
        _place.Attach(vm);
        if (vm is null) { Frozen.Content = null; return; }
        vm.Tiles.CollectionChanged += OnCollection;
        vm.Groups.CollectionChanged += OnCollection;
        vm.ContinueClips.CollectionChanged += OnCollection;
        vm.ContinueChapters.CollectionChanged += OnCollection;
        vm.PropertyChanged += OnVm;
        _filters = new PageRow(vm, "filters");
        _continue = new PageRow(vm, "continue");
        _continueRead = new PageRow(vm, "continueRead");
        _rows.Clear();
        _rebuild.Run();
    }

    private void OnCollection(object? sender, NotifyCollectionChangedEventArgs e) => _rebuild.Run();

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HomeVM.TileStyle) or nameof(HomeVM.TileSize) or nameof(HomeVM.Zoom) or nameof(HomeVM.Grouped) or nameof(HomeVM.HasFilters)
            or nameof(HomeVM.FreezeFilters))
            _rebuild.Run();
    }

    private void Rebuild()
    {
        var vm = _vm;
        if (vm is null || _filters is null || _continue is null) return;
        var width = List.ActualWidth;
        if (width <= 0) return;
        _lastWidth = width;
        var avail = width - List.Padding.Left - List.Padding.Right - 14;

        // frozen filters sit above the list instead of in it
        var rows = new List<object>();
        if (vm.FreezeFilters)
        {
            if (!ReferenceEquals(Frozen.Content, _filters)) Frozen.Content = _filters;
            FrozenBox.Visibility = Visibility.Visible;
        }
        else
        {
            FrozenBox.Visibility = Visibility.Collapsed;
            Frozen.Content = null;
            rows.Add(_filters);
        }
        if (vm.IsCatalogs && vm.ContinueClips.Count > 0 && !vm.HasFilters) rows.Add(_continue);
        if (vm.IsComics && vm.ContinueChapters.Count > 0 && !vm.HasFilters) rows.Add(_continueRead!);
        if (vm.Tiles.Count == 0)
        {
            rows.Add(vm.HasFilters
                ? new EmptyRow("Nothing matches", "Try another search, or clear the filters.")
                : vm.IsCatalogs
                    ? new EmptyRow("No catalogs yet", "Create one with New catalog, or bring in your BasicMedia export from Import in the sidebar.")
                    : vm.IsComics
                        ? new EmptyRow("No comics yet", "Add comic › From a folder takes a series' folder (its chapters as folders of pictures or .cbz files) or a folder of series; Add comic › From a web page picks chapters from a series' web page.")
                        : new EmptyRow("No playlists yet", "Create one with New playlist."));
        }
        else
        {
            IEnumerable<(string? Title, IReadOnlyList<CatalogTileVM> Tiles)> groups = vm.Grouped
                ? vm.Groups.Select(g => ((string?)g.Name, (IReadOnlyList<CatalogTileVM>)g.Tiles)).ToList()
                : [(null, vm.Tiles.ToList())];
            var (cols, w) = Rows.Fit(avail, vm.TileWidth, Gap);
            var h = vm.TileStyle == "wide" ? Math.Round(w * 9 / 16) : Math.Round(w * 1.5);
            foreach (var (title, tiles) in groups)
            {
                if (title is not null) rows.Add(new GroupRow(title, tiles.Count.ToString()));
                if (vm.TileStyle == "list") foreach (var t in tiles) rows.Add(new TileListRow(t));
                else foreach (var chunk in Rows.Chunk(tiles, cols)) rows.Add(new TileRow(chunk, w, h, Gap));
            }
        }
        rows.Add(new SpacerRow(28));
        Rows.Sync(_rows, rows);
        _place.RowsReady(); // Back: the place is taken once the tiles are in
    }

    // ---- input ------------------------------------------------------------------------------------

    /// <summary>A tile opens its page. On the Read page Ctrl + click picks it, Shift + click a run, and any click while some are picked.</summary>
    private void Tile_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CatalogTileVM t } || _vm is not { } vm) return;
        if (vm.IsComics)
        {
            var mods = Keyboard.Modifiers;
            if (mods.HasFlag(ModifierKeys.Shift)) { vm.SelectRange(t); return; }
            if (mods.HasFlag(ModifierKeys.Control) || vm.SelectedCount > 0) { vm.ToggleTile(t); return; }
        }
        vm.Open(t);
    }

    // ---- the Read page's picked comics ------------------------------------------------------------------

    private void ComicsRead_Click(object sender, RoutedEventArgs e) => _ = _vm?.MarkSelected(true);
    private void ComicsUnread_Click(object sender, RoutedEventArgs e) => _ = _vm?.MarkSelected(false);
    private void ComicsAll_Click(object sender, RoutedEventArgs e) => _vm?.SelectAllCommand.Execute(null);
    private void ComicsClear_Click(object sender, RoutedEventArgs e) => _vm?.ClearSelectionCommand.Execute(null);
    private void ComicsExport_Click(object sender, RoutedEventArgs e) => _ = _vm?.ExportSelected();

    /// <summary>A comic's Read button (on its tile, or its list row): the chapter to read next. While picking, it picks.</summary>
    private void TileRead_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CatalogTileVM t } || _vm is not { } vm) return;
        if (vm.SelectedCount > 0) { vm.ToggleTile(t); return; }
        vm.ReadComic(t);
    }

    private void View_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { IsComics: true } vm || Dialogs.OpenCount > 0) return;
        if (vm.ShowZoom && ZoomBar.KeyStep(e, vm.Zoom, vm.ZoomMax, HomeVM.DefaultZoom) is { } z) { vm.Zoom = z; return; }
        if (e.Key == Key.Escape && vm.SelectedCount > 0) { vm.ClearSelectionCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox && vm.Tiles.Count > 0)
        {
            vm.SelectAllCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void Heart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CatalogTileVM t }) _vm?.ToggleFavorite(t);
    }

    private void Continue_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipVM c } && !ClipActions.QueueClick(c)) _vm?.PlayContinue(c);
    }

    private void Continue_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ClipVM c } fe || _vm is not { } vm) return;
        e.Handled = true;
        Menus.Show(fe,
        [
            Menus.Item("Play", Glyph.Play, () => vm.PlayContinue(c)),
            .. ClipActions.QueueItems([c]),
            Menus.Item("Open the catalog", Glyph.Forward, () => vm.OpenCatalogOf(c)),
            Menus.Sep(),
            .. ClipActions.EditItems(c),
            Menus.Sep(),
            Menus.Item("Remove from Continue watching", Glyph.Close, () => _ = vm.HideContinue([c])),
            Menus.Item("Clear Continue watching", Glyph.Delete, () => _ = vm.HideContinue()),
        ]);
    }

    /// <summary>The Read page's Add comic button: from a folder, from a web page, or an empty comic.</summary>
    private void AddComic_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not HomeVM vm || sender is not FrameworkElement fe) return;
        Views.Menus.Drop(fe,
        [
            Views.Menus.Item("From a folder…", Glyph.Folder, () => vm.AddComicFolderCommand.Execute(null)),
            Views.Menus.Item("From a web page…", Glyph.Globe, () => vm.GetComicFromWebCommand.Execute(null)),
            Views.Menus.Sep(),
            Views.Menus.Item("Empty comic…", Glyph.Add, () => vm.NewCatalogCommand.Execute(null)),
        ]);
    }

    private void ContinueRead_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ContinueChapterVM c }) _vm?.ReadContinue(c);
    }

    private void ContinueRead_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ContinueChapterVM c } fe || _vm is not { } vm) return;
        e.Handled = true;
        Menus.Show(fe,
        [
            Menus.Item(c.Started ? "Continue reading" : "Read", "\uE736", () => vm.ReadContinue(c)),
            Menus.Item("Open the comic", Glyph.Forward, () => vm.OpenComicOf(c)),
        ]);
    }

    private void Tile_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CatalogTileVM t } fe || _vm is not { } vm) return;
        e.Handled = true;
        var picked = vm.IsComics ? vm.SelectedTiles() : [];
        if (t.IsSelected && picked.Count > 1)
        {
            // the picked comics, together
            var n = picked.Count;
            Menus.Show(fe,
            [
                Menus.Item($"Mark every chapter of {n} comics read", Glyph.Check, () => _ = vm.MarkSelected(true)),
                Menus.Item($"Mark every chapter of {n} comics unread", Glyph.Remove, () => _ = vm.MarkSelected(false)),
                Menus.Item($"Export {n} comics…", Glyph.Export, () => _ = vm.ExportSelected()),
                Menus.Sep(),
                Menus.Item("Clear the selection", null, () => vm.ClearSelectionCommand.Execute(null), gesture: "Esc"),
            ]);
            return;
        }
        Menus.Show(fe,
        [
            t.CanRead ? Menus.Item(t.ReadLabel, "\uE736", () => vm.ReadComic(t)) : null,
            Menus.Item("Open", Glyph.Forward, () => vm.Open(t)),
            vm.IsComics && t.HasNew ? Menus.Item(t.NewChapters == 1 ? "Get the new chapter" : $"Get {t.NewChapters} new chapters", Glyph.Download,
                () => Reader.PullWindow.Open(t.Id, getNew: true)) : null,
            vm.IsComics && t.Card.HasSource ? Menus.Item("Look for new chapters now", Glyph.Refresh, () => _ = vm.LookForNew(t)) : null,
            Menus.Item(t.Favorite ? "Remove from favorites" : "Add to favorites", t.Favorite ? Glyph.HeartFill : Glyph.Heart, () => vm.ToggleFavorite(t)),
            Menus.Sub("Rating", Glyph.Star, Enumerable.Range(0, 6).Select(i => (object?)Menus.Check(i == 0 ? "No rating" : new string('★', i), t.Rating == i, () => vm.Rate(t, i)))),
            vm.IsComics ? Menus.Sub("State", Glyph.Check,
            [
                Menus.Check("Ongoing", t.ComicStatus == ComicStates.Ongoing, () => vm.SetComicState(t, ComicStates.Ongoing)),
                Menus.Check("Completed", t.ComicStatus == ComicStates.Completed, () => vm.SetComicState(t, ComicStates.Completed)),
                Menus.Check("Not said", t.ComicStatus is null, () => vm.SetComicState(t, null)),
            ]) : null,
            vm.IsComics && t.ItemCount > 0 ? Menus.Sep() : null,
            vm.IsComics && t.ItemCount > 0 && t.WatchedCount < t.ItemCount ? Menus.Item("Mark every chapter read", Glyph.Check, () => _ = vm.MarkComics([t], true)) : null,
            vm.IsComics && t.ItemCount > 0 ? Menus.Item("Mark every chapter unread", Glyph.Remove, () => _ = vm.MarkComics([t], false)) : null,
            vm.IsComics ? Menus.Item(t.IsSelected ? "Unpick" : "Pick (to mark or export several at once)", "\uE762", () => vm.ToggleTile(t), gesture: "Ctrl+Click") : null,
            t.CanRead ? Menus.Sep() : null,
            t.CanRead ? Menus.Item("Export\u2026", Glyph.Export, () => _ = ComicExport.ExportAsync([t.Id])) : null,
            Menus.Sep(),
            Menus.Item("Edit…", Glyph.Edit, () => _ = vm.Edit(t)),
            Menus.Sep(),
            Menus.Item("Delete…", Glyph.Delete, () => _ = vm.Delete(t)),
        ]);
    }
}
