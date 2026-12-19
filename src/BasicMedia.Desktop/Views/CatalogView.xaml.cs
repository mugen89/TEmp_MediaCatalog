using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class CatalogView : UserControl
{
    private const double Gap = 16;
    private readonly System.Collections.ObjectModel.ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private readonly PagePlace _place;
    private readonly HashSet<long> _collapsed = [];
    private CatalogVM? _vm;
    private PageRow? _header, _cards, _gallery, _shots, _toolbar, _seasons, _journal, _comicbar;
    private double _lastWidth;

    public CatalogView()
    {
        InitializeComponent();
        _rebuild = new Debouncer(Rebuild);
        _place = new PagePlace(List);
        List.ItemsSource = _rows;
        DataContextChanged += (_, _) => Attach(DataContext as CatalogVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as CatalogVM); };
        Unloaded += (_, _) => Attach(null);
        List.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        // a frozen top reaches the cover's bottom, but always leaves the clips some room (on a short window it scrolls by itself)
        SizeChanged += (_, _) => FrozenScroll.MaxHeight = Math.Max(200, ActualHeight - 220);
    }

    private void Attach(CatalogVM? vm)
    {
        if (_vm is not null)
        {
            _vm.Groups.CollectionChanged -= OnCollection;
            _vm.Chapters.CollectionChanged -= OnCollection;
            _vm.PropertyChanged -= OnVm;
            _vm.Shots.PropertyChanged -= OnShots;
        }
        _vm = vm;
        _place.Attach(vm);
        if (vm is null) { Frozen.Content = null; return; }
        vm.Groups.CollectionChanged += OnCollection;
        vm.Chapters.CollectionChanged += OnCollection;
        vm.PropertyChanged += OnVm;
        vm.Shots.PropertyChanged += OnShots;
        _header = new PageRow(vm, "header");
        _cards = new PageRow(vm, "cards");
        _gallery = new PageRow(vm, "gallery");
        _shots = new PageRow(vm, "shots");
        _toolbar = new PageRow(vm, "toolbar");
        _seasons = new PageRow(vm, "seasons");
        _journal = new PageRow(vm, "journal");
        _comicbar = new PageRow(vm, "comicbar");
        _collapsed.Clear();
        _rows.Clear();
        _rebuild.Run();
    }

    private void OnCollection(object? sender, NotifyCollectionChangedEventArgs e) => _rebuild.Run();

    /// <summary>The Screenshots strip shows once the catalog has a screenshot (and goes with the last one).</summary>
    private void OnShots(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScreenshotsVM.Count) && _vm is { } vm && (vm.Shots.Count > 0) != _rows.Contains(_shots!)) _rebuild.Run();
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CatalogVM.PageStyle) or nameof(CatalogVM.ClipView) or nameof(CatalogVM.ClipSize)
            or nameof(CatalogVM.Season) or nameof(CatalogVM.Catalog) or nameof(CatalogVM.ChapterView) or nameof(CatalogVM.ChapterSize))
            _rebuild.Run();
        else if (e.PropertyName == nameof(CatalogVM.FreezeTop)) Refreeze();
    }

    /// <summary>
    /// The top goes into (or out of) the frozen box. The list's place is kept: what was at the top of the view stays
    /// there, the header's height taken off (or put back).
    /// </summary>
    private void Refreeze()
    {
        if (_vm is not { } vm) return;
        var sv = Behave.FindScroll(List);
        var offset = sv?.VerticalOffset ?? 0;
        var header = vm.FreezeTop
            ? (List.ItemContainerGenerator.ContainerFromItem(_header!) as FrameworkElement)?.ActualHeight ?? 0
            : FrozenBox.ActualHeight;
        Rebuild();
        if (sv is null || offset <= 0) return;
        var to = vm.FreezeTop ? Math.Max(0, offset - header) : offset + header;
        Dispatcher.BeginInvoke(() => sv.ScrollToVerticalOffset(to), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The wheel over the frozen top scrolls the page, unless the top is taller than its box and has more to show.</summary>
    private void Frozen_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None) return;
        var canOwn = FrozenScroll.ScrollableHeight > 0
            && (e.Delta < 0 ? FrozenScroll.VerticalOffset < FrozenScroll.ScrollableHeight : FrozenScroll.VerticalOffset > 0);
        if (canOwn || IsInsideScroller(e.OriginalSource as DependencyObject)) return;
        if (Behave.FindScroll(List) is not { } sv) return;
        e.Handled = true;
        sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta);
    }

    /// <summary>A box inside the top that scrolls by itself (a long list in the About) keeps its wheel.</summary>
    private bool IsInsideScroller(DependencyObject? d)
    {
        for (; d is not null && !ReferenceEquals(d, FrozenScroll); d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ScrollViewer { ScrollableHeight: > 0 }) return true;
        return false;
    }

    private static long KeyOf(SectionGroup g) => g.Id ?? -1;

    private void Rebuild()
    {
        var vm = _vm;
        if (vm is null || _header is null || vm.Catalog is null) return;
        var width = List.ActualWidth;
        if (width <= 0) return;
        _lastWidth = width;
        var avail = width - List.Padding.Left - List.Padding.Right - 14;
        foreach (var g in vm.Groups) g.Expanded = !_collapsed.Contains(KeyOf(g));

        // General pages show the gallery right under the header; series and course pages get to their episodes first.
        // A frozen header sits above the list instead of in it.
        var rows = new List<object>();
        if (vm.FreezeTop)
        {
            if (!ReferenceEquals(Frozen.Content, _header)) Frozen.Content = _header;
            FrozenBox.Visibility = Visibility.Visible;
        }
        else
        {
            FrozenBox.Visibility = Visibility.Collapsed;
            Frozen.Content = null;
            rows.Add(_header);
        }
        // frozen, the top ends at the cover's bottom: the cards under the About (spotlight, up next…) scroll, first
        if (vm.FreezeTop && !vm.IsPlaylist) rows.Add(_cards!);
        if (vm.IsComic)
        {
            // a comic: its chapters, then its pictures and notes
            rows.Add(_comicbar!);
            if (vm.ChapterTiles)
            {
                // a chapter's tile is the top of its first page: 3 wide by 4 high
                var (cols, w) = Rows.Fit(avail, vm.ChapterTileWidth, Gap);
                var th = Math.Round(w * 4 / 3);
                foreach (var chunk in Rows.Chunk(vm.Chapters, cols)) rows.Add(new ChapterTileRow(chunk, w, th, Gap));
            }
            else foreach (var c in vm.Chapters) rows.Add(new ChapterRow(c));
            if (vm.Chapters.Count == 0)
                rows.Add(vm.ChapterTotal == 0
                    ? new EmptyRow("No chapters yet", "Add a folder of chapters (folders of pictures or .cbz files), drop them here, or get them from a web page with Add.")
                    : new EmptyRow("Nothing to show", "No chapter matches the search, or every chapter is read and hidden."));
            rows.Add(_gallery!);
            rows.Add(_journal!);
            rows.Add(new SpacerRow(96));
            Rows.Sync(_rows, rows);
            _place.RowsReady();
            return;
        }
        var shots = vm.Shots.Count > 0; // the Screenshots strip, apart from the gallery's pictures
        if (vm.IsGeneral && !vm.IsPlaylist) { rows.Add(_gallery!); if (shots) rows.Add(_shots!); }
        rows.Add(_toolbar!);
        if (vm.IsSeries)
        {
            rows.Add(_seasons!);
            if (vm.Season is { } season)
                foreach (var c in season.Clips) rows.Add(new ClipLineRow(c, "episode"));
            if (vm.Season is null || vm.Season.Clips.Count == 0) rows.Add(Empty(vm));
        }
        else if (vm.IsCourse)
        {
            foreach (var g in vm.Groups)
            {
                if (g.ShowHeader) rows.Add(new SectionRow(g, "module"));
                if (g.Expanded) foreach (var c in g.Clips) rows.Add(new ClipLineRow(c, "lesson"));
            }
            if (vm.FlatClips.Count == 0) rows.Add(Empty(vm));
        }
        else
        {
            var (cols, w) = Rows.Fit(avail, vm.ClipWidth, Gap);
            var th = Math.Round(w * 9 / 16);
            foreach (var g in vm.Groups)
            {
                if (g.ShowHeader) rows.Add(new SectionRow(g, "general"));
                if (!g.Expanded) continue;
                if (vm.IsClipGrid) foreach (var chunk in Rows.Chunk(g.Clips, cols)) rows.Add(new ClipRow(chunk, w, th, Gap));
                else foreach (var c in g.Clips) rows.Add(new ClipLineRow(c, "list"));
            }
            if (vm.FlatClips.Count == 0) rows.Add(Empty(vm));
        }
        if (!vm.IsGeneral && !vm.IsPlaylist) { rows.Add(_gallery!); if (shots) rows.Add(_shots!); }
        if (!vm.IsPlaylist) rows.Add(_journal!);
        rows.Add(new SpacerRow(96)); // room for the selection bar
        Rows.Sync(_rows, rows);
        _place.RowsReady();
    }

    private static EmptyRow Empty(CatalogVM vm) => vm.All.Count == 0
        ? new EmptyRow("No clips yet", "Use Add to bring in files or web links, or send files here from Folders and Web links.")
        : new EmptyRow("Nothing to show", "No clip matches the search, or every clip is watched and hidden.");

    // ---- header ------------------------------------------------------------------------------------

    private void Rating_Rated(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm) vm.SetRating(vm.Rating);
    }

    private void CatalogMore_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement fe) return;
        if (vm.IsComic)
        {
            Menus.Drop(fe,
            [
                Menus.Item("Edit details…", Glyph.Edit, () => vm.EditCommand.Execute(null)),
                Menus.Item("Edit the About…", Glyph.List, () => vm.EditFieldsCommand.Execute(null), gesture: KeyText.Of("cat.details")),
                Menus.Item("Backdrop…", Glyph.Palette, () => vm.EditBackdropCommand.Execute(null)),
                Menus.Item("Change cover…", Glyph.Photo, () => _ = PickCover(vm)),
                Menus.Item("Use the first page as the cover", Glyph.Photo, () => vm.CoverFromFirstPageCommand.Execute(null), enabled: vm.ChapterTotal > 0),
                Menus.Item("Add images to the gallery…", Glyph.Photo, () => vm.AddImagesCommand.Execute(null)),
                Menus.Sep(),
                .. ComicAddItems(vm),
                Menus.Sep(),
                Menus.Item("Mark every chapter read", Glyph.Check, () => _ = vm.MarkRead(vm.AllChapters.ToList(), true), enabled: vm.ChapterTotal > 0),
                Menus.Item("Mark every chapter unread", Glyph.Refresh, () => _ = vm.MarkRead(vm.AllChapters.ToList(), false), enabled: vm.ChapterTotal > 0),
                Menus.Item("Export the comic…", Glyph.Save, () => _ = vm.ExportChapters(), enabled: vm.ChapterTotal > 0),
                vm.Catalog?.ComicFolder is null ? null : Menus.Item("Open the comic's folder", Glyph.Folder, vm.OpenComicFolder),
                App.Lib.Store.ComicsInStore ? null : Menus.Item("Where downloaded chapters go…", Glyph.Folder, () => vm.SetComicFolderCommand.Execute(null)),
                Menus.Sep(),
                Menus.Item("Delete comic…", Glyph.Delete, () => vm.DeleteCatalogCommand.Execute(null)),
            ]);
            return;
        }
        Menus.Drop(fe,
        [
            Menus.Item("Edit details…", Glyph.Edit, () => vm.EditCommand.Execute(null)),
            Menus.Item("Edit the About…", Glyph.List, () => vm.EditFieldsCommand.Execute(null), gesture: KeyText.Of("cat.details")),
            Menus.Item("Backdrop…", Glyph.Palette, () => vm.EditBackdropCommand.Execute(null)),
            Menus.Item("Change cover…", Glyph.Photo, () => _ = PickCover(vm)),
            Menus.Item("Add images to the gallery…", Glyph.Photo, () => vm.AddImagesCommand.Execute(null)),
            Menus.Sep(),
            Menus.Item("Add files…", Glyph.Video, () => vm.AddFilesCommand.Execute(null)),
            Menus.Item("Add a link…", Glyph.Link, () => vm.AddLinkCommand.Execute(null)),
            Menus.Item("Paste a list of links…", "\uE77F", () => vm.PasteLinksCommand.Execute(null)),
            Menus.Item(vm.IsSeries ? "Add a season…" : vm.IsCourse ? "Add a module…" : "Add a section…", Glyph.Section, () => vm.AddSectionCommand.Execute(null)),
            Menus.Sep(),
            Menus.Item("Play together", "\uF0E2", () => vm.PlayTogetherCommand.Execute(null)),
            vm.IsPlaylist ? null : Menus.Item("Rank the clips…", Glyph.Trophy, () => ShellVM.Instance.Go(new RankingsVM(vm.Id))),
            vm.IsPlaylist ? null : Menus.Item("Tournament of these clips…", "", () => ShellVM.Instance.Go(new TournamentsVM(vm.Id))),
            Menus.Item(vm.IsPlaylist ? "Delete playlist…" : "Delete catalog…", Glyph.Delete, () => vm.DeleteCatalogCommand.Execute(null)),
        ]);
    }

    // ---- about ---------------------------------------------------------------------------------------

    /// <summary>The About's set button: the profile's sets to choose from, and ways to make one.</summary>
    private void AboutSet_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { Catalog: { } k } vm || sender is not FrameworkElement fe) return;
        var items = new List<object?> { Menus.Check($"Automatic: {vm.AutoSetLabel()}", k.FieldSetId is null, () => vm.UseSet(null)) };
        foreach (var s in App.Lib.FieldSets.ForProfile(k.ProfileId))
            items.Add(Menus.Check(s.IsDefault ? $"{s.Name} (default)" : s.Name, k.FieldSetId == s.Id, () => vm.UseSet(s.Id)));
        items.Add(Menus.Sep());
        items.Add(Menus.Item("New set…", Glyph.Add, () => _ = NewSet(vm)));
        items.Add(Menus.Item("Save these pieces as a set…", Glyph.Save, () => vm.SaveAsSetCommand.Execute(null)));
        items.Add(Menus.Item("About sets…", Glyph.List, () => vm.ManageFieldSetsCommand.Execute(null)));
        Menus.Drop(fe, items);
    }

    private static async Task NewSet(CatalogVM vm)
    {
        if (vm.Catalog is { } k && await FieldSetManager.EditAsync(k.ProfileId, null) is long id) vm.UseSet(id);
    }

    private void AboutMore_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement fe) return;
        Menus.Drop(fe,
        [
            Menus.Item("Edit the About…", Glyph.Edit, () => vm.EditFieldsCommand.Execute(null), gesture: KeyText.Of("cat.details")),
            Menus.Item("Add a piece…", Glyph.Add, () => vm.AddPieceCommand.Execute(null)),
            vm.CanSplit ? Menus.Item("Make pieces of the description…", Glyph.List, () => vm.SplitDescriptionCommand.Execute(null)) : null,
            vm.Catalog?.OwnFieldDefs.Count > 0 ? Menus.Item("Arrange this catalog's own pieces…", Glyph.Sort, () => vm.ArrangePiecesCommand.Execute(null)) : null,
            Menus.Sep(),
            Menus.Item("Save these pieces as a set…", Glyph.Save, () => vm.SaveAsSetCommand.Execute(null)),
            Menus.Item("About sets…", Glyph.List, () => vm.ManageFieldSetsCommand.Execute(null)),
            Menus.Sep(),
            Menus.Sub("View", "", AboutViewItems(vm)),
        ]);
    }

    /// <summary>The About's view button: tiles, list or table, the tiles' size, and whether it stops at the cover.</summary>
    private void AboutView_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm && sender is FrameworkElement fe) Menus.Drop(fe, AboutViewItems(vm));
    }

    /// <summary>How the About looks (one choice for every catalog).</summary>
    private static List<object?> AboutViewItems(CatalogVM vm) =>
    [
        Menus.Check("Tiles: each piece in its own box, side by side", vm.IsAboutTiles, () => vm.AboutLayout = "tiles"),
        Menus.Check("List: one piece under another", vm.IsAboutList, () => vm.AboutLayout = "list"),
        Menus.Check("Table: names on the left, values on the right", vm.IsAboutTable, () => vm.AboutLayout = "table"),
        vm.IsAboutTiles ? Menus.Sub("Tile size", null,
        [
            Menus.Check("Small", vm.AboutTileSize == "s", () => vm.AboutTileSize = "s"),
            Menus.Check("Medium", vm.AboutTileSize == "m", () => vm.AboutTileSize = "m"),
            Menus.Check("Large", vm.AboutTileSize == "l", () => vm.AboutTileSize = "l"),
        ]) : null,
        Menus.Sep(),
        Menus.Check("Stop level with the cover (Show more for the rest)", vm.AboutCut, () => { vm.AboutCut = !vm.AboutCut; vm.AboutExpanded = false; }),
    ];

    /// <summary>A piece's menu (right-click): copy it, open its link, edit, or take it away.</summary>
    private void Piece_Menu(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement { DataContext: FieldRow r } fe) return;
        e.Handled = true;
        var selected = Behave.FindAncestor<TextBox>(e.OriginalSource as DependencyObject)?.SelectedText is { Length: > 0 } t ? t : null;
        Menus.Show(fe,
        [
            selected is null ? null : Menus.Item("Copy the selected text", Glyph.Copy, () => LinkActions.Copy(selected, "Copied")),
            Menus.Item(r.Wide ? "Copy the text" : "Copy the value", Glyph.Copy, () => vm.CopyFieldCommand.Execute(r)),
            r.IsUrl ? Menus.Item("Open the link", Glyph.OpenExternal, () => vm.OpenFieldLinkCommand.Execute(r)) : null,
            Menus.Sep(),
            Menus.Item("Edit the About…", Glyph.Edit, () => vm.EditFieldsCommand.Execute(null)),
            Menus.Item(r.Own || r.Loose ? "Remove this piece" : "Clear its value here", Glyph.Delete, () => _ = vm.RemovePiece(r)),
        ]);
    }

    private void PieceLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FieldRow r } && _vm is { } vm) vm.OpenFieldLinkCommand.Execute(r);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement fe) return;
        Menus.Drop(fe,
        [
            Menus.Item("Files…", Glyph.Video, () => vm.AddFilesCommand.Execute(null)),
            Menus.Item("Web link…", Glyph.Link, () => vm.AddLinkCommand.Execute(null)),
            Menus.Item("Paste a list of links…", "\uE77F", () => vm.PasteLinksCommand.Execute(null)),
            Menus.Item(vm.IsSeries ? "Season…" : vm.IsCourse ? "Module…" : "Section…", Glyph.Section, () => vm.AddSectionCommand.Execute(null)),
            vm.IsPlaylist ? null : Menus.Item("Images…", Glyph.Photo, () => vm.AddImagesCommand.Execute(null)),
        ]);
    }

    private async Task PickCover(CatalogVM vm)
    {
        var rel = await ImagePicker.PickAsync(vm, "Cover image");
        if (rel is not null) vm.SetCover(rel.Length == 0 ? null : rel);
    }

    private void Cover_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm is { } vm) _ = PickCover(vm);
    }

    private void Spotlight_Click(object sender, MouseButtonEventArgs e) => _vm?.PlaySpotlightCommand.Execute(null);

    // ---- comics ----------------------------------------------------------------------------------------

    private static IEnumerable<object?> ComicAddItems(CatalogVM vm) =>
    [
        Menus.Item("Chapters from a folder…", Glyph.Folder, () => vm.AddChapterFoldersCommand.Execute(null), gesture: KeyText.Of("cat.addFiles")),
        Menus.Item(".cbz or .zip files…", "\uE7B8", () => vm.AddChapterFilesCommand.Execute(null)),
        Menus.Item(vm.HasSource ? "From its web page…" : "From a web page…", Glyph.Globe, () => vm.GetChaptersCommand.Execute(null)),
    ];

    /// <summary>The comic's state: ongoing, completed, or not said.</summary>
    private void ComicState_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement fe) return;
        var s = vm.Catalog?.ComicStatus;
        Menus.Drop(fe,
        [
            Menus.Check("Ongoing: new chapters still come out", s == ComicStates.Ongoing, () => vm.SetComicState(ComicStates.Ongoing)),
            Menus.Check("Completed: no new chapters to look for", s == ComicStates.Completed, () => vm.SetComicState(ComicStates.Completed)),
            Menus.Sep(),
            Menus.Check("Not said", s is null, () => vm.SetComicState(null)),
        ]);
    }

    private void ComicAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm && sender is FrameworkElement fe) Menus.Drop(fe, ComicAddItems(vm));
    }

    private void ReadNext_Click(object sender, MouseButtonEventArgs e) => _vm?.Read();

    /// <summary>A chapter's line or tile: opens it in the reader; Ctrl + click (or any click while picking) picks it, Shift + click a run.</summary>
    private void Chapter_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChapterVM c } || _vm is not { } vm) return;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift)) { vm.SelectChapterRange(c); return; }
        if (vm.ChapterSelectMode || mods.HasFlag(ModifierKeys.Control)) { vm.ToggleChapter(c); return; }
        vm.Read(c);
    }

    private void Chapter_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChapterVM c } fe || _vm is not { } vm) return;
        e.Handled = true;
        var picked = vm.SelectedChapters();
        if (c.IsSelected && picked.Count > 1)
        {
            // the picked chapters, together
            var n = picked.Count;
            Menus.Show(fe,
            [
                Menus.Item($"Mark {n} chapters read", Glyph.Check, () => _ = vm.MarkSelected(true)),
                Menus.Item($"Mark {n} chapters unread", Glyph.Remove, () => _ = vm.MarkSelected(false)),
                Menus.Item("Read the first of them", "\uE736", vm.ReadSelected),
                Menus.Item($"Export {n} chapters\u2026", Glyph.Save, () => _ = vm.ExportSelected()),
                Menus.Sep(),
                picked.Any(p => p.IsStored)
                    ? Menus.Item($"Delete {n} chapters\u2026", Glyph.Delete, () => _ = vm.RemoveSelected())
                    : Menus.Item($"Take {n} chapters off the comic (the files stay)", Glyph.Close, () => _ = vm.RemoveSelected()),
                Menus.Sep(),
                Menus.Item("Clear the selection", null, () => vm.ClearChapterSelectionCommand.Execute(null), gesture: "Esc"),
            ]);
            return;
        }
        var last = vm.AllChapters.Count > 0 && vm.AllChapters[^1].Id == c.Id;
        Menus.Show(fe,
        [
            Menus.Item(c.Started ? "Continue reading" : "Read", "\uE736", () => vm.Read(c), enabled: !c.IsMissing),
            c.Started || c.Finished ? Menus.Item("Read from the start", Glyph.Refresh, () => vm.Read(c, fromStart: true), enabled: !c.IsMissing) : null,
            Menus.Sep(),
            c.Finished
                ? Menus.Item("Mark unread", Glyph.Remove, () => _ = vm.MarkRead([c], false))
                : Menus.Item("Mark read", Glyph.Check, () => _ = vm.MarkRead([c], true)),
            Menus.Item("Mark read up to here", Glyph.Check, () => _ = vm.MarkReadUpTo(c)),
            last ? null : Menus.Item("Mark unread from here on", Glyph.Remove, () => _ = vm.MarkUnreadFrom(c)),
            Menus.Item(c.IsSelected ? "Unpick" : "Pick (to mark several at once)", "\uE762", () => vm.ToggleChapter(c), gesture: "Ctrl+Click"),
            Menus.Sep(),
            Menus.Item("Number and title…", Glyph.Edit, () => _ = vm.RenameChapter(c)),
            Menus.Item("Export…", Glyph.Save, () => _ = vm.ExportChapters([c]), enabled: !c.IsMissing),
            c.IsStored ? null : Menus.Item("Show in Explorer", Glyph.Folder, () => vm.ShowChapterInExplorer(c), enabled: !c.IsMissing),
            c.FromWeb ? Menus.Item("Copy the web page's address", Glyph.Link, () => LinkActions.Copy(c.Chapter.Url!, "Address copied")) : null,
            Menus.Sep(),
            c.IsStored
                ? Menus.Item("Delete chapter…", Glyph.Delete, () => _ = vm.RemoveChapters([c]))
                : Menus.Item("Take off the comic (the files stay)", Glyph.Close, () => _ = vm.RemoveChapters([c])),
        ]);
    }

    /// <summary>A drop on a comic: folders and .cbz/.zip files add chapters; pictures go to the gallery (or the cover).</summary>
    private static string? ComicPlan(string[] dropped, string? zone)
    {
        var books = dropped.Where(p => Directory.Exists(p) || Core.Comics.ComicBook.IsArchivePath(p)).ToList();
        var pictures = dropped.Count(f => File.Exists(f) && MediaKinds.KindOf(f) == "image");
        if (zone is "cover" or "backdrop" && books.Count == 0 && pictures > 0) return $"Use the picture as the {zone}";
        if (books.Count > 0) return books.Count == 1 ? $"Add the chapters in “{Path.GetFileName(books[0].TrimEnd('\\', '/'))}”" : $"Add the chapters in these {books.Count}";
        return pictures > 0 ? $"{LinkActions.Count(pictures, "picture", "pictures")} to the gallery" : null;
    }
    private void NextUp_Click(object sender, MouseButtonEventArgs e) => _vm?.PlayNextCommand.Execute(null);
    private void ClearCategory_Click(object sender, RoutedEventArgs e) { if (_vm is { } vm) vm.Category = null; }

    // ---- gallery ------------------------------------------------------------------------------------

    private void Gallery_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GalleryImage g }) ShowGallery(g, slideshow: false);
    }

    private void GallerySlideshow_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Gallery.FirstOrDefault() is { } g) ShowGallery(g, slideshow: true);
    }

    /// <summary>The catalog's pictures in the full-window viewer, from <paramref name="start"/>.</summary>
    private void ShowGallery(GalleryImage start, bool slideshow)
    {
        if (_vm is not { } vm) return;
        var list = vm.Gallery.ToList();
        static GalleryImage Of(ViewerImage i) => (GalleryImage)i.Tag!;
        ImageViewer.Show(list.Select(g => new ViewerImage(g.Path, g.FileName, vm.Catalog?.Name, g)).ToList(), list.IndexOf(start),
        [
            new("Use as cover", Glyph.Photo, i => { vm.SetCover(Of(i).Path); ShellVM.Instance.Toast("Cover set", "ok"); return Task.FromResult(ViewerAfter.Stay); }),
            new("Use as backdrop", Glyph.Palette, i => { vm.SetBackdrop(Of(i).Path); ShellVM.Instance.Toast("Backdrop set", "ok"); return Task.FromResult(ViewerAfter.Stay); }),
            new("Edit…", Glyph.Edit, async i =>
            {
                ImageViewer.CloseCurrent();
                if (await ImageEditor.EditAsync(Of(i).Path) is not null) await vm.ActivateAsync();
                return ViewerAfter.Close;
            }),
            new("Save a copy…", Glyph.Save, async i => { await PictureExport.SaveCopyAsync(Of(i).Path); return ViewerAfter.Stay; }),
            new("Delete", Glyph.Delete, async i =>
            {
                await vm.DeleteImage(Of(i));
                return vm.Gallery.Contains(Of(i)) ? ViewerAfter.Stay : ViewerAfter.Removed;
            }, Danger: true),
        ], slideshow);
    }

    // ---- screenshots strip ---------------------------------------------------------------------------

    private void Shot_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShotVM s } && _vm is { } vm) _ = vm.Shots.Play(s);
    }

    private void Shot_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ShotVM s } fe || _vm is not { } vm) return;
        e.Handled = true;
        Menus.Show(fe, ScreenshotsView.MenuFor(vm.Shots, s));
    }

    private void ShotsSlideshow_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { Shots.View.Count: > 0 } vm) vm.Shots.Open(vm.Shots.View[0], slideshow: true);
    }

    /// <summary>Ctrl + wheel over the Gallery or Screenshots strip: their pictures get bigger or smaller.</summary>
    private void Strip_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (_vm is { } vm && ZoomBar.Wheel(e, vm.StripZoom, vm.StripZoomMax) is { } z) vm.StripZoom = z;
    }

    private void Gallery_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GalleryImage g } fe || _vm is not { } vm) return;
        e.Handled = true;
        Menus.Show(fe,
        [
            Menus.Item("Use as cover", Glyph.Photo, () => vm.SetCover(g.Path)),
            Menus.Item("Use as backdrop", Glyph.Palette, () => vm.SetBackdrop(g.Path)),
            vm.SectionList.Count == 0 ? null : Menus.Sub("Use as section cover", Glyph.Section,
                vm.Groups.Where(x => x.Section is not null).Select(x => (object?)Menus.Item(x.Title, null, () => vm.SetSectionCover(x, g.Path)))),
            Menus.Sep(),
            Menus.Item("Save a copy…", Glyph.Save, () => _ = PictureExport.SaveCopyAsync(g.Path)),
            Menus.Item("Delete image…", Glyph.Delete, () => _ = vm.DeleteImage(g)),
        ]);
    }

    // ---- sections ------------------------------------------------------------------------------------

    private void SectionToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SectionGroup g }) return;
        if (!_collapsed.Remove(KeyOf(g))) _collapsed.Add(KeyOf(g));
        g.Expanded = !_collapsed.Contains(KeyOf(g));
        _rebuild.Run();
    }

    private void PlayGroup(SectionGroup g)
    {
        if (_vm is not { } vm || g.Clips.Count == 0) return;
        var list = g.Clips.ToList();
        var start = list.FindIndex(c => c.HasProgress);
        if (start < 0) start = list.FindIndex(c => !c.Watched);
        PlayerWindow.Play(list, Math.Max(0, start), vm);
    }

    private void SectionPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SectionGroup g }) PlayGroup(g);
    }

    private void SeasonPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Season is { } g) PlayGroup(g);
    }

    private void SectionMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SectionGroup g } fe) ShowSectionMenu(fe, g);
    }

    private void SeasonMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && _vm?.Season is { } g) ShowSectionMenu(fe, g);
    }

    private void ShowSectionMenu(FrameworkElement fe, SectionGroup g)
    {
        if (_vm is not { } vm) return;
        var noun = vm.IsSeries ? "season" : vm.IsCourse ? "module" : "section";
        Menus.Drop(fe,
        [
            Menus.Item($"Play this {noun}", Glyph.Play, () => PlayGroup(g)),
            g.Section is null ? null : Menus.Item("Rename / describe…", Glyph.Edit, () => _ = vm.RenameSection(g)),
            g.Section is null ? null : Menus.Item("Cover image…", Glyph.Photo, async () =>
            {
                var rel = await ImagePicker.PickAsync(vm, $"Cover for “{g.Title}”");
                if (rel is not null) vm.SetSectionCover(g, rel.Length == 0 ? null : rel);
            }),
            g.Section is null ? null : Menus.Item("Move up", Glyph.Up, () => _ = vm.MoveSection(g, -1)),
            g.Section is null ? null : Menus.Item("Move down", Glyph.Down, () => _ = vm.MoveSection(g, 1)),
            Menus.Item("Mark all as watched", Glyph.Check, () => vm.Bulk(g.Clips.ToList(), new ClipPatch { Watched = true, Progress = 0 })),
            Menus.Item("Mark all as not watched", Glyph.Refresh, () => vm.Bulk(g.Clips.ToList(), new ClipPatch { Watched = false })),
            Menus.Sep(),
            g.Section is null ? null : Menus.Item($"Delete {noun}…", Glyph.Delete, () => _ = vm.DeleteSection(g)),
        ]);
    }

    // ---- clips ---------------------------------------------------------------------------------------

    private void Clip_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ClipVM c } || _vm is not { } vm) return;
        // Ctrl+click: into the playing queue while the player plays (picking is Select's then), else it picks as before
        if (!vm.SelectMode && ClipActions.QueueClick(c)) return;
        if (vm.SelectMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            c.IsSelected = !c.IsSelected;
            if (c.IsSelected && !vm.SelectMode) vm.SelectMode = true;
            vm.UpdateSelection();
            return;
        }
        vm.Play(c);
    }

    private void ClipRated(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipVM c }) _vm?.Rate(c, c.Rating);
    }

    private void WatchedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipVM c }) _vm?.ToggleWatched(c);
    }

    private void LessonCheck_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // the view-model owns the state; the box only reflects it
        if (sender is FrameworkElement { DataContext: ClipVM c }) _vm?.ToggleWatched(c);
    }

    private void Clip_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ClipVM c } fe || _vm is not { } vm) return;
        e.Handled = true;
        var selected = vm.SelectedClips();
        IReadOnlyCollection<ClipVM> targets = c.IsSelected && selected.Count > 1 ? selected : [c];
        var many = targets.Count > 1;
        var manual = vm.ClipSort == "position" && !vm.SortReverse;
        var sectionWord = vm.IsSeries ? "season" : vm.IsCourse ? "module" : "section";
        var fileCount = targets.Count(t => !t.IsWeb && !string.IsNullOrEmpty(t.Location));
        Menus.Show(fe,
        [
            Menus.Item("Play", Glyph.Play, () => vm.Play(c)),
            many ? Menus.Item($"Play the {targets.Count} selected", Glyph.Play, vm.PlaySelected) : null,
            .. ClipActions.QueueItems(vm.VisibleOrder().Where(targets.Contains).ToList()),
            Menus.Sep(),
            many
                ? Menus.Item($"Mark {targets.Count} as watched", Glyph.Check, () => vm.Bulk(targets, new ClipPatch { Watched = true, Progress = 0 }))
                : Menus.Item(c.Watched ? "Mark as not watched" : "Mark as watched", Glyph.Check, () => vm.ToggleWatched(c)),
            many ? null : Menus.Item(c.Favorite ? "Remove from favorites" : "Add to favorites", c.Favorite ? Glyph.HeartFill : Glyph.Heart, () => vm.ToggleFavorite(c)),
            many ? null : Menus.Sub("Rating", Glyph.Star, Enumerable.Range(0, 6).Select(i => (object?)Menus.Check(i == 0 ? "No rating" : new string('★', i), c.Rating == i, () => vm.Rate(c, i)))),
            Menus.Sep(),
            many ? null : Menus.Item("Edit…", Glyph.Edit, () => _ = vm.EditClip(c)),
            many ? null : Menus.Item("Rename…", Glyph.Edit, () => _ = ClipActions.RenameAsync(c, vm)),
            Menus.Item(many ? $"Tags of {targets.Count} clips…" : "Add tags…", Glyph.Tag, () => _ = vm.TagClips(targets)),
            many ? null : Menus.Item(c.ShotCount > 0 ? $"Screenshots ({c.ShotCount})…" : "Screenshots…", Glyph.Camera, () => _ = ClipShots.ShowAsync(c, vm)),
            vm.SectionList.Count == 0 ? null : Menus.Sub($"Move to {sectionWord}", Glyph.Section,
            [
                Menus.Check("None", !many && c.SectionId is null, () => vm.MoveToSection(targets, null)),
                .. vm.SectionList.Select(s => (object?)Menus.Check(s.Name, !many && c.SectionId == s.Id, () => vm.MoveToSection(targets, s.Id))),
            ]),
            many || !manual ? null : Menus.Item("Move up", Glyph.Up, () => vm.MoveClip(c, -1)),
            many || !manual ? null : Menus.Item("Move down", Glyph.Down, () => vm.MoveClip(c, 1)),
            many || vm.IsPlaylist ? null : Menus.Item("Use as spotlight", Glyph.Sparkle, () => vm.SetSpotlight(c)),
            Menus.Sep(),
            many ? null : c.IsWeb
                ? Menus.Item("Open in the browser", Glyph.OpenExternal, () => LinkActions.OpenExternal(c.Location ?? ""))
                : Menus.Item("Show in Explorer", Glyph.Folder, () => Reveal(c.Location)),
            many ? null : Menus.Item(c.IsWeb ? "Copy link" : "Copy path", Glyph.Copy, () => CopyText(c.Location)),
            SaveItem(targets),
            Menus.Item(many ? $"Copy {targets.Count} clips to…" : "Copy to another catalog…", Glyph.Copy, () => _ = CopyTo(targets)),
            Menus.Sep(),
            Menus.Item(many ? $"Remove {targets.Count} clips…" : "Remove from this catalog…", Glyph.Delete, () => _ = vm.Remove(targets)),
            fileCount == 0 ? null : Menus.Item(fileCount == 1 ? "Delete the file from disk…" : $"Delete {fileCount} files from disk…", Glyph.Delete,
                () => _ = vm.DeleteFromDisk(targets)),
        ]);
    }

    /// <summary>Web clips' Save the video (then it plays from this PC); one saved already is shown in Explorer instead.</summary>
    private MenuItem? SaveItem(IEnumerable<ClipVM> targets)
    {
        static bool Saved(ClipVM w) => w.Clip.WDownload is { Length: > 0 } s && File.Exists(s);
        var web = targets.Where(t => t.IsWeb).ToList();
        if (web.Count == 1 && Saved(web[0]))
            return Menus.Item("Show the saved video", Glyph.Folder, () => LinkActions.Reveal(web[0].Clip.WDownload));
        var todo = web.Where(w => !Saved(w)).ToList();
        if (todo.Count == 0) return null;
        return Menus.Item(todo.Count == 1 ? "Save the video" : $"Save {todo.Count} videos", Glyph.Save,
            () => DownloadsVM.Instance.SaveClips(todo, Window.GetWindow(this)));
    }

    private async Task CopyTo(IReadOnlyCollection<ClipVM> clips)
    {
        if (_vm?.Catalog is not { } cat) return;
        var target = await CatalogPicker.PickAsync(cat.ProfileId, clips.Count == 1 ? "Copy the clip to…" : $"Copy {clips.Count} clips to…");
        if (target is { } t) _vm.CopyTo(clips, t.Id, t.Name);
    }

    private static void Reveal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    private static void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); ShellVM.Instance.Toast("Copied"); } catch { ShellVM.Instance.Toast("The clipboard is busy, try again.", "error"); }
    }

    // ---- selection bar -------------------------------------------------------------------------------

    private List<ClipVM> Selection() => _vm?.SelectedClips() ?? [];

    private void BulkTogether_Click(object sender, RoutedEventArgs e) => _vm?.PlaySelectedTogether();

    /// <summary>The selection bar's Play: the selected clips as a new run, or into the playing queue.</summary>
    private void BulkPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || _vm is not { } vm) return;
        var sel = vm.VisibleOrder().Where(c => c.IsSelected).ToList();
        if (sel.Count == 0) return;
        if (!PlayerWindow.IsOpen) { vm.PlaySelected(); return; }
        Menus.Drop(fe,
        [
            Menus.Item($"Play {(sel.Count == 1 ? "it" : $"the {sel.Count}")} now", Glyph.Play, vm.PlaySelected),
            .. ClipActions.QueueItems(sel),
        ]);
    }

    /// <summary>The selection bar's Tags: add tags to every selected clip, or take off one they carry.</summary>
    private void BulkTags_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || _vm is not { } vm) return;
        var sel = Selection();
        if (sel.Count == 0) return;
        var carried = sel.SelectMany(c => c.Tags).GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        Menus.Drop(fe,
        [
            Menus.Item("Add tags…", Glyph.Tag, () => _ = vm.TagClips(sel)),
            carried.Count == 0 ? null : Menus.Sub("Take a tag off", Glyph.Remove,
                carried.Select(g => (object?)Menus.Item(g.Count() == sel.Count ? g.Key : $"{g.Key}  ({g.Count()} of {sel.Count})", null, () => vm.UntagClips(sel, g.Key)))),
        ]);
    }

    /// <summary>The catalog's Tags box: a tag added or taken off.</summary>
    private void CatalogTags_Changed(object sender, RoutedEventArgs e) => _vm?.SaveTags();

    /// <summary>A tag's name in the catalog's Tags box: every catalog with that tag.</summary>
    private void CatalogTag_Click(object sender, TagBox.TagClickedEventArgs e)
    {
        e.Handled = true;
        if (_vm is not { } vm) return;
        var home = new HomeVM(vm.IsPlaylist ? "playlist" : vm.IsComic ? CatalogKinds.Comic : "catalog");
        home.ShowTag(e.Name);
        ShellVM.Instance.Go(home);
    }

    /// <summary>A tag on a clip: only the clips with it (again: all), and the toolbar with its tag chips comes into view.</summary>
    private void ClipTag_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: string tag } || _vm is not { } vm) return;
        e.Handled = true;
        var shown = vm.ShowTag(tag);
        ShowToolbar();
        if (shown == 0) ShellVM.Instance.Toast("Every clip again");
        else ShellVM.Instance.Toast($"Only the clips tagged “{tag}” ({shown})", "info", "Show all", () => { vm.ClearTagFilter(); return Task.CompletedTask; });
    }

    /// <summary>Scrolls up to the clips' toolbar when it's above the view (its row may not exist yet: the top first, then the row).</summary>
    private void ShowToolbar()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var i = _toolbar is null ? -1 : _rows.IndexOf(_toolbar);
            if (i < 0 || Behave.FindScroll(List) is not { } sv) return;
            if (List.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row)
            {
                var top = row.TransformToAncestor(sv).Transform(new Point(0, 0)).Y;
                if (top < 0) sv.ScrollToVerticalOffset(sv.VerticalOffset + top);
                return;
            }
            sv.ScrollToTop();
            Dispatcher.BeginInvoke(() => (List.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement)?.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private void BulkWatched_Click(object sender, RoutedEventArgs e) => _vm?.Bulk(Selection(), new ClipPatch { Watched = true, Progress = 0 });
    private void BulkUnwatched_Click(object sender, RoutedEventArgs e) => _vm?.Bulk(Selection(), new ClipPatch { Watched = false });
    private void BulkFavorite_Click(object sender, RoutedEventArgs e) => _vm?.Bulk(Selection(), new ClipPatch { Favorite = true });
    private void BulkCopy_Click(object sender, RoutedEventArgs e) => _ = CopyTo(Selection());
    private void BulkRemove_Click(object sender, RoutedEventArgs e) { if (_vm is { } vm) _ = vm.Remove(Selection()); }
    private void BulkClear_Click(object sender, RoutedEventArgs e) => ClearSelection();

    private void BulkMove_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement fe) return;
        var sel = Selection();
        if (vm.SectionList.Count == 0) { ShellVM.Instance.Toast("This catalog has no sections yet. Add one with Add › Section."); return; }
        Menus.Drop(fe,
        [
            Menus.Item("No section", null, () => vm.MoveToSection(sel, null)),
            .. vm.SectionList.Select(s => (object?)Menus.Item(s.Name, null, () => vm.MoveToSection(sel, s.Id))),
        ]);
    }

    private void ClearSelection()
    {
        if (_vm is not { } vm) return;
        vm.ClearSelectionCommand.Execute(null);
        vm.SelectMode = false;
    }

    // ---- a comic's picked chapters ---------------------------------------------------------------------

    private void ChaptersRead_Click(object sender, RoutedEventArgs e) => _ = _vm?.MarkSelected(true);
    private void ChaptersUnread_Click(object sender, RoutedEventArgs e) => _ = _vm?.MarkSelected(false);
    private void ChaptersOpen_Click(object sender, RoutedEventArgs e) => _vm?.ReadSelected();
    private void ChaptersAll_Click(object sender, RoutedEventArgs e) => _vm?.SelectAllChaptersCommand.Execute(null);
    private void ChaptersRemove_Click(object sender, RoutedEventArgs e) => _ = _vm?.RemoveSelected();
    private void ChaptersExport_Click(object sender, RoutedEventArgs e) => _ = _vm?.ExportSelected();
    private void ChaptersClear_Click(object sender, RoutedEventArgs e) => _vm?.ClearChapterSelectionCommand.Execute(null);

    private void View_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm || Dialogs.OpenCount > 0) return;
        if (vm.IsComic)
        {
            if (e.Key == Key.Escape && (vm.ChapterSelectedCount > 0 || vm.ChapterSelectMode)) { vm.ClearChapterSelectionCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
            {
                vm.SelectAllChaptersCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.Escape && (vm.SelectedCount > 0 || vm.SelectMode)) { ClearSelection(); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
        {
            vm.SelectMode = true;
            vm.SelectAllCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void Name_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (DataContext is CatalogVM vm) await vm.Rename();
    }

    // ---- drag and drop -------------------------------------------------------------------------------
    // From Explorer: media files become clips (in the section or after the clip they're dropped on; onto a file clip,
    // one file relinks it); pictures go to the gallery, or become the cover / backdrop when dropped there.
    // Inside the page: clips onto a clip (before it, Manual order) or a section header; a section onto another.

    private const string ClipsFormat = "bm.catalog.clips", SectionFormat = "bm.catalog.section";
    private Point? _downAt;
    private object? _downItem;

    private static bool IsControl(DependencyObject? d)
    {
        for (; d is not null and not ItemsControl; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase or TextBox or ComboBox or Slider or StarRating or System.Windows.Controls.Primitives.ScrollBar) return true;
        return false;
    }

    /// <summary>The nearest clip, section, or tagged drop zone ("drop:cover" …) under the element.</summary>
    private static (ClipVM? Clip, SectionGroup? Section, string? Zone) TargetOf(DependencyObject? d)
    {
        for (; d is not null and not ItemsControl { Name: "List" }; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { Tag: string t } && t.StartsWith("drop:")) return (null, null, t[5..]);
            if (d is FrameworkElement { DataContext: ClipVM c }) return (c, null, null);
            if (d is FrameworkElement { DataContext: SectionGroup g }) return (null, g, null);
        }
        return (null, null, null);
    }

    private void List_PreviewDown(object sender, MouseButtonEventArgs e)
    {
        _downAt = null;
        _downItem = null;
        if (IsControl(e.OriginalSource as DependencyObject)) return;
        var (clip, section, _) = TargetOf(e.OriginalSource as DependencyObject);
        if (clip is null && section?.Section is null) return;
        _downAt = e.GetPosition(List);
        _downItem = (object?)clip ?? section;
    }

    private void List_PreviewMove(object sender, MouseEventArgs e)
    {
        if (_downAt is not { } at || _downItem is null || e.LeftButton != MouseButtonState.Pressed || _vm is not { } vm) return;
        var p = e.GetPosition(List);
        if (Math.Abs(p.X - at.X) < SystemParameters.MinimumHorizontalDragDistance * 2 && Math.Abs(p.Y - at.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        var item = _downItem;
        _downAt = null;
        _downItem = null;
        DataObject data;
        if (item is ClipVM c)
        {
            var moving = c.IsSelected ? vm.All.Where(x => x.IsSelected).ToList() : [c];
            data = new DataObject(ClipsFormat, moving);
            // Also as files, so clips can be dropped on another app's window or a folder (copies there, never moves).
            var files = moving.Where(x => !x.IsWeb && !string.IsNullOrEmpty(x.Location) && File.Exists(x.Location)).Select(x => x.Location!).ToArray();
            if (files.Length > 0) data.SetFileDropList([.. files]);
        }
        else data = new DataObject(SectionFormat, item);
        try { DragDrop.DoDragDrop(List, data, DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link); }
        catch (Exception ex) { App.Log(ex); }
        finally { HideDropHint(); }
    }

    private static (List<string> Media, List<string> Images) Split(IDataObject data)
    {
        var files = data.GetData(DataFormats.FileDrop) as string[] ?? [];
        var all = files.SelectMany(f => Directory.Exists(f) ? Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories) : [f])
            .Where(File.Exists).OrderBy(f => f, new NaturalComparer()).ToList();
        return (all.Where(f => MediaKinds.KindOf(f) is "video" or "audio").ToList(), all.Where(f => MediaKinds.KindOf(f) == "image").ToList());
    }

    /// <summary>What a drop here would do, as words for the hint (null: nothing).</summary>
    private string? Plan(DragEventArgs e)
    {
        var (clip, section, zone) = TargetOf(e.OriginalSource as DependencyObject);
        if (e.Data.GetDataPresent(ClipsFormat))
        {
            var moving = (List<ClipVM>)e.Data.GetData(ClipsFormat)!;
            if (clip is not null && !moving.Contains(clip)) return _vm?.ClipSort == "position" ? $"Move {Count(moving.Count)} before “{clip.Title}”" : $"Move {Count(moving.Count)} to its section";
            if (section is not null) return $"Move {Count(moving.Count)} to “{section.Title}”";
            return null;
        }
        if (e.Data.GetDataPresent(SectionFormat))
            return section?.Section is not null && e.Data.GetData(SectionFormat) != section ? $"Put the section before “{section.Title}”" : null;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
        if (_vm is { IsComic: true }) return ComicPlan(e.Data.GetData(DataFormats.FileDrop) as string[] ?? [], zone);
        var (media, images) = Split(e.Data);
        if (media.Count == 0 && images.Count == 0) return null;
        if (zone is "cover" or "backdrop" && images.Count > 0) return $"Use the picture as the {zone}";
        if (clip is { IsWeb: false } && media.Count == 1 && images.Count == 0) return $"Relink “{clip.Title}” to {Path.GetFileName(media[0])}";
        var parts = new List<string>();
        var where = section?.Section?.Name ?? (clip?.SectionId is not null ? _vm?.Groups.FirstOrDefault(g => g.Section?.Id == clip.SectionId)?.Title : null);
        if (media.Count > 0) parts.Add($"add {LinkActions.Count(media.Count, "file", "files")}{(where is not null ? $" to “{where}”" : "")}");
        if (images.Count > 0) parts.Add($"{LinkActions.Count(images.Count, "picture", "pictures")} to the gallery");
        var text = string.Join(", ", parts);
        return char.ToUpper(text[0]) + text[1..];

        static string Count(int n) => n == 1 ? "the clip" : $"{n} clips";
    }

    private void List_DragOver(object sender, DragEventArgs e)
    {
        var plan = Plan(e);
        e.Effects = plan is null ? DragDropEffects.None : e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent(ClipsFormat) ? DragDropEffects.Copy : DragDropEffects.Move;
        e.Handled = true;
        if (plan is null) { HideDropHint(); return; }
        DropHintText.Text = plan;
        DropHint.Visibility = Visibility.Visible;
    }

    private void List_DragLeave(object sender, DragEventArgs e) => HideDropHint();

    private void HideDropHint() => DropHint.Visibility = Visibility.Collapsed;

    private async void List_Drop(object sender, DragEventArgs e)
    {
        HideDropHint();
        if (_vm is not { } vm || Plan(e) is null) return;
        e.Handled = true;
        var (clip, section, zone) = TargetOf(e.OriginalSource as DependencyObject);
        try
        {
            if (e.Data.GetDataPresent(ClipsFormat))
            {
                var moving = (List<ClipVM>)e.Data.GetData(ClipsFormat)!;
                vm.DropClips(moving, clip, section);
                return;
            }
            if (e.Data.GetDataPresent(SectionFormat))
            {
                if (e.Data.GetData(SectionFormat) is SectionGroup s && section is not null) await vm.DropSection(s, section);
                return;
            }
            if (vm.IsComic)
            {
                var dropped = e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];
                var books = dropped.Where(p => Directory.Exists(p) || Core.Comics.ComicBook.IsArchivePath(p)).ToList();
                var pictures = dropped.Where(f => File.Exists(f) && MediaKinds.KindOf(f) == "image").ToList();
                if (books.Count > 0) await vm.AddChaptersFromAsync(books);
                else if (zone is "cover" or "backdrop" && pictures.Count > 0) vm.DropImages(pictures.Take(1).ToList(), zone);
                else if (pictures.Count > 0) vm.DropImages(pictures);
                return;
            }
            var (media, images) = Split(e.Data);
            if (zone is "cover" or "backdrop" && images.Count > 0) { vm.DropImages(images.Take(1).ToList(), zone); return; }
            if (clip is { IsWeb: false } && media.Count == 1 && images.Count == 0) { await vm.RelinkAsync(clip, media[0]); return; }
            if (images.Count > 0) vm.DropImages(images);
            if (media.Count > 0)
            {
                var group = section ?? (clip?.SectionId is long sid ? vm.Groups.FirstOrDefault(g => g.Section?.Id == sid) : null);
                await vm.DropMediaAsync(media, group);
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShellVM.Instance.Toast($"That drop did not work: {ex.Message}", "error");
        }
    }
}
