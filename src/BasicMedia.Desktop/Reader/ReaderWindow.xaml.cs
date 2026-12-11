using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;
using BasicMedia.Desktop.Views;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Reader;

/// <summary>
/// Reads a comic's chapters: each chapter's pages one under another, with no gap and no seam, in one page
/// (reader.html on https://bm.local). The pictures come straight from the chapter's folder or .cbz, through request
/// interception, and are never cached on disk. The place is saved as you read (page and how far down it), reaching the
/// end marks the chapter read, and the next chapter is a key or a click away.
/// </summary>
public partial class ReaderWindow : Window
{
    private const string Origin = "https://bm.local";
    /// <summary>Page widths the keys step through (CSS pixels); 0 fits the window.</summary>
    private static readonly int[] Widths = [480, 600, 720, 800, 900, 1000, 1100, 1200, 1400, 1600];

    private static ReaderWindow? _instance;
    /// <summary>A chapter's place or read mark changed (the comic's id): pages that show chapters refresh.</summary>
    public static event Action<long>? Saved;

    /// <summary>A comic's chapters changed elsewhere (got from a web page): pages that show them refresh.</summary>
    public static void NotifyChanged(long comicId) => Saved?.Invoke(comicId);

    private CoreWebView2Environment? _env;
    private Task? _init;
    private bool _webReady, _ready;
    private readonly List<string> _outbox = [];

    private Catalog? _comic;
    private List<Chapter> _chapters = [];
    private int _index = -1;
    private ComicBook? _book;
    private string _token = "";
    private int _loadSeq;
    private bool _fullscreen;
    private FullscreenHelper? _fs;
    private int _width, _lastFixed;
    private double _speed;
    private bool _auto;
    /// <summary>How bright the pages are (percent), and whether they're tinted warmer.</summary>
    private int _dim;
    private bool _warm;
    private static readonly int[] DimLevels = [100, 85, 70, 55, 40];
    private Dictionary<string, string> _pageKeys = [];

    // where reading is
    private bool _hasPlace;
    private int _page;
    private double _offset;
    private DateTime _lastSave;
    private readonly DispatcherTimer _saveTimer;
    private bool _quietSaves; // saved while scrolling, not yet told to the pages behind

    /// <summary>A row of the chapters panel.</summary>
    public sealed record ChapterItem(Chapter Chapter, string Label, string Sub, string Mark, FontWeight Weight, double Dim);

    /// <summary>
    /// Opens <paramref name="comicId"/> at <paramref name="chapterId"/> (else the chapter to read next) where it was
    /// left, in the reader (the open one, if there is one).
    /// </summary>
    public static void Open(long comicId, long? chapterId = null, bool fromStart = false)
    {
        var comic = App.Lib.Catalogs.Get(comicId);
        if (comic is null) return;
        var chapters = App.Lib.Chapters.ForCatalog(comicId);
        if (chapters.Count == 0)
        {
            ShellVM.Instance?.Toast("No chapters to read yet", "info");
            return;
        }
        var index = chapterId is { } id ? chapters.FindIndex(c => c.Id == id) : -1;
        if (index < 0 && ChapterRepo.NextToRead(chapters) is { } next) index = chapters.IndexOf(next);
        if (_instance is null)
        {
            _instance = new ReaderWindow();
            _instance.Closed += (_, _) => _instance = null;
            if (App.Args.DevShot is not null)
            {
                // screenshot runs: off screen
                _instance.WindowStartupLocation = WindowStartupLocation.Manual;
                _instance.Left = -32000;
                _instance.Top = 0;
                _instance.Width = 1100;
                _instance.Height = 900;
                _instance.ShowActivated = false;
                _instance.ShowInTaskbar = false;
            }
            _instance.Show();
        }
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        _ = _instance.Start(comic, chapters, Math.Max(0, index), fromStart);
    }

    /// <summary>The open reader (dev screenshots).</summary>
    internal static ReaderWindow? Instance => _instance;

    public ReaderWindow()
    {
        InitializeComponent();
        _width = int.TryParse(Prefs.Get("reader.width"), out var w) && w >= 0 ? w : 800;
        _lastFixed = int.TryParse(Prefs.Get("reader.lastWidth"), out var lw) && lw > 0 ? lw : 800;
        _speed = double.TryParse(Prefs.Get("reader.speed"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)
            ? Math.Clamp(s, 0.25, 8) : 1;
        _dim = int.TryParse(Prefs.Get("reader.dim"), out var d) ? Math.Clamp(d, 30, 100) : 100;
        _warm = Prefs.Flag("reader.warm", false);
        UpdateWidthButton();
        UpdateTips();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(announce: false); };
        StateChanged += (_, _) =>
        {
            if (_fullscreen) return;
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1) : new Thickness(1);
            MaxBtn.Content = WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize;
        };
        PreviewKeyDown += (_, e) => { if (HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true; };
        Deactivated += (_, _) => SaveNow();
        KeyMap.Changed += OnKeysChanged;
        Closed += (_, _) =>
        {
            SaveNow();
            KeyMap.Changed -= OnKeysChanged;
            _saveTimer.Stop();
            var book = _book;
            _book = null;
            _token = "";
            if (book is not null) _ = Task.Run(book.Dispose);
        };
    }

    private Chapter? Current => _index >= 0 && _index < _chapters.Count ? _chapters[_index] : null;

    private async Task Start(Catalog comic, List<Chapter> chapters, int index, bool fromStart)
    {
        SaveNow(); // the chapter being left, if another comic was open
        _comic = comic;
        _chapters = chapters;
        TitleText.Text = comic.Name;
        // each comic keeps the width it was last read at (one never read here: the width last picked)
        if (int.TryParse(Prefs.Get(WidthKey(comic.Id)), out var w) && w >= 0) _width = w;
        else if (int.TryParse(Prefs.Get("reader.width"), out var g) && g >= 0) _width = g;
        UpdateWidthButton();
        try { await EnsureWebAsync(); }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The WebView2 runtime is missing", "Install Microsoft Edge WebView2 Runtime to read comics.");
            return;
        }
        catch (Exception e)
        {
            App.Log(e);
            ShowMessage("The reader could not start", e.Message);
            return;
        }
        await ShowChapter(index, fromStart ? (0, 0) : null);
        Web.Focus();
    }

    /// <summary>Shows chapter <paramref name="index"/> at <paramref name="at"/>, else where it was left (the top when read or new).</summary>
    private async Task ShowChapter(int index, (int Page, double Offset)? at = null)
    {
        if (index < 0 || index >= _chapters.Count) return;
        SaveNow();
        var seq = ++_loadSeq;
        _index = index;
        _hasPlace = false;
        var ch = _chapters[index];
        UpdateBar();
        if (Panel.Visibility == Visibility.Visible) FillPanel();
        ComicBook book;
        List<(int W, int H)> sizes;
        try
        {
            (book, sizes) = await Task.Run(() =>
            {
                var b = App.Lib.ChapterFiles.Open(ch.Path);
                var known = ch.SizeList();
                return (b, known.Count == b.Count && known.All(k => k.W > 0 && k.H > 0) ? known : b.Sizes());
            });
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            if (seq != _loadSeq) return;
            ShowMessage($"{ch.Label} can't be opened",
                App.Lib.ChapterFiles.Exists(ch.Path) ? $"The file could not be read: {e.Message}"
                : Core.Data.ChapterFiles.IsStored(ch.Path) ? "Its file is missing from the library's folder."
                : "Its folder or file is not where it was. It may have been moved, renamed or deleted.");
            return;
        }
        if (seq != _loadSeq)
        {
            _ = Task.Run(book.Dispose);
            return;
        }
        var old = _book;
        _book = book;
        _token = Guid.NewGuid().ToString("N");
        if (old is not null) _ = Task.Run(old.Dispose);
        var sizeText = Chapter.SizeText(sizes);
        if (ch.Pages != book.Count || ch.Sizes != sizeText)
        {
            App.Lib.Chapters.SetPages(ch.Id, book.Count, sizeText);
            ch.Pages = book.Count;
            ch.Sizes = sizeText;
        }
        var start = at ?? (ch.Started ? (ch.ReadPage, ch.ReadOffset) : (0, 0.0));
        _page = start.Item1;
        _offset = start.Item2;
        // back in a chapter left half-read: say so, and where
        var note = at is null && ch.Started && (start.Item1 > 0 || start.Item2 > 0.02) && book.Count > 0
            ? $"Back where you left off · page {Math.Min(book.Count, start.Item1 + 1)} of {book.Count}"
            : null;
        Message.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;
        var prev = index > 0 ? _chapters[index - 1] : null;
        var next = index + 1 < _chapters.Count ? _chapters[index + 1] : null;
        Post(new
        {
            type = "load",
            chapter = new
            {
                id = ch.Id,
                title = ch.Label,
                pages = sizes.Select((s, i) => new { src = $"{Origin}/pg/{_token}/{i}", w = s.W, h = s.H }).ToList(),
                hasPrev = prev is not null,
                hasNext = next is not null,
                prevTitle = prev?.Label,
                nextTitle = next?.Label,
            },
            start = new { page = start.Item1, offset = start.Item2 },
            width = _width,
            dim = _dim / 100.0,
            warm = _warm,
            note,
            accent = AccentColor(),
            keys = PageKeys(),
        });
        if (_auto) Post(new { type = "auto", on = true, speed = _speed });
        UpdateBar();
        if (Panel.Visibility == Visibility.Visible) FillPanel();
    }

    private void Next()
    {
        if (_index + 1 < _chapters.Count) _ = ShowChapter(_index + 1);
        else Hint("That was the last chapter");
    }

    private void Prev()
    {
        if (_index > 0) _ = ShowChapter(_index - 1);
        else Hint("This is the first chapter");
    }

    // ---- where reading is ------------------------------------------------------------------------

    private void OnPlace(long id, int page, double offset)
    {
        if (Current is not { } ch || ch.Id != id) return; // a message about the chapter before
        _hasPlace = true;
        _page = page;
        _offset = offset;
        UpdateSub();
        if ((DateTime.UtcNow - _lastSave).TotalSeconds >= 2) SaveNow(announce: false);
        else if (!_saveTimer.IsEnabled) _saveTimer.Start();
    }

    private void OnEnd(long id)
    {
        if (Current is not { } ch || ch.Id != id || ch.Finished) return;
        ch.Finished = true;
        App.Lib.Chapters.SaveProgress(ch.Id, _page, _offset, finished: true);
        _lastSave = DateTime.UtcNow;
        UpdateSub();
        if (Panel.Visibility == Visibility.Visible) FillPanel();
        _quietSaves = false;
        Saved?.Invoke(ch.CatalogId);
    }

    /// <summary>
    /// Saves where reading is now (once something was scrolled or shown). The pages behind are told (they reload what
    /// they show) only when <paramref name="announce"/>: on leaving a chapter, the window or the reader, not while scrolling.
    /// </summary>
    private void SaveNow(bool announce = true)
    {
        _saveTimer.Stop();
        if (Current is not { } ch) return;
        var saved = false;
        if (_hasPlace && !(ch.ReadPage == _page && Math.Abs(ch.ReadOffset - _offset) < 0.001 && ch.ReadAt is not null))
        {
            try
            {
                App.Lib.Chapters.SaveProgress(ch.Id, _page, _offset, finished: false);
                ch.ReadPage = _page;
                ch.ReadOffset = _offset;
                ch.ReadAt = Core.Data.Db.Now();
                _lastSave = DateTime.UtcNow;
                saved = true;
            }
            catch (Exception e) { App.Log(e); }
        }
        if (!announce) { _quietSaves |= saved; return; }
        if (!saved && !_quietSaves) return;
        _quietSaves = false;
        Saved?.Invoke(ch.CatalogId);
    }

    // ---- the bar --------------------------------------------------------------------------------

    private void UpdateBar()
    {
        if (Current is not { } ch) return;
        Title = $"{_comic?.Name} · {ch.Label} — BasicMedia";
        PrevBtn.IsEnabled = _index > 0;
        NextBtn.IsEnabled = _index + 1 < _chapters.Count;
        PrevBtn.ToolTip = _index > 0 ? $"Previous: {_chapters[_index - 1].Label}{Keys("rd.prev")}" : "This is the first chapter";
        NextBtn.ToolTip = _index + 1 < _chapters.Count ? $"Next: {_chapters[_index + 1].Label}{Keys("rd.next")}" : "That is the last chapter";
        UpdateSub();
    }

    private void UpdateSub()
    {
        if (Current is not { } ch) return;
        var parts = new List<string> { ch.Label, $"{_index + 1} of {_chapters.Count}" };
        if (ch.Pages > 0) parts.Add($"page {Math.Min(ch.Pages, _page + 1)} of {ch.Pages}");
        if (ch.Finished) parts.Add("read");
        SubText.Text = string.Join(" · ", parts);
        ReadBar.Value = ch.Pages > 0 ? Math.Clamp((_page + _offset) / ch.Pages, 0, 1) : 0;
    }

    private static string Keys(string id) => KeyText.Of(id) is { } k ? $" ({k})" : "";

    private void UpdateTips()
    {
        AutoBtn.ToolTip = $"Scroll by itself{Keys("rd.auto")}. While it scrolls, ↑ and ↓ change the speed";
        ListBtn.ToolTip = $"The chapters{Keys("rd.chapters")}";
        FullBtn.ToolTip = $"Fullscreen{Keys("rd.fullscreen")}, or double-click the pages";
        WidthBtn.ToolTip = $"How wide the pages are, kept for each comic. Ctrl + wheel or {KeyText.Of("rd.wider") ?? "Ctrl + +"} / {KeyText.Of("rd.narrower") ?? "Ctrl + −"} fine-tune it";
        DimBtn.ToolTip = $"Brightness: {(_dim >= 100 ? "full" : $"{_dim} %")}{(_warm ? ", warmer" : "")}{Keys("rd.dim")}";
    }

    // ---- brightness -----------------------------------------------------------------------------

    private void SetDim(int level, bool warm, bool say = true)
    {
        _dim = Math.Clamp(level, 30, 100);
        _warm = warm;
        Prefs.Set("reader.dim", _dim.ToString());
        Prefs.Set("reader.warm", _warm);
        UpdateTips();
        Post(new
        {
            type = "dim",
            level = _dim / 100.0,
            warm = _warm,
            say = say ? (_dim >= 100 ? "Full brightness" : $"Brightness {_dim} %") + (_warm ? " · warmer" : "") : null,
        });
    }

    /// <summary>The brightness key: a step dimmer each press, then back to full.</summary>
    private void StepDim()
    {
        var i = Array.IndexOf(DimLevels, _dim);
        var next = i < 0 ? DimLevels.FirstOrDefault(l => l < _dim, 100) : i + 1 < DimLevels.Length ? DimLevels[i + 1] : 100;
        SetDim(next, _warm);
    }

    private void Dim_Click(object sender, RoutedEventArgs e)
    {
        var items = new List<object>
        {
            Menus.Check("Full brightness", _dim >= 100, () => SetDim(100, _warm)),
            Menus.Check("A little dimmer · 85 %", _dim == 85, () => SetDim(85, _warm)),
            Menus.Check("Dimmer · 70 %", _dim == 70, () => SetDim(70, _warm)),
            Menus.Check("Dim · 55 %", _dim == 55, () => SetDim(55, _warm)),
            Menus.Check("Darkest · 40 %", _dim == 40, () => SetDim(40, _warm)),
        };
        if (!DimLevels.Contains(_dim)) items.Add(Menus.Check($"Yours · {_dim} %", true, () => { }));
        items.Add(Menus.Sep());
        items.Add(Menus.Check("Warmer (less blue, for the night)", _warm, () => SetDim(_dim, !_warm)));
        items.Add(Menus.Sep());
        items.Add(Menus.Item(KeyText.Of("rd.dim") is { } k ? $"{k} steps it down, then back to full" : "Set a key for it in Settings › Keys", null, () => { }, enabled: false));
        Menus.Drop((FrameworkElement)sender, items);
    }

    private void UpdateWidthButton() => WidthBtn.Content = _width == 0 ? "Fit" : $"{_width} px";

    private void SetWidth(int width, bool tell = true)
    {
        _width = Math.Max(0, width);
        if (_width > 0)
        {
            _lastFixed = _width;
            Prefs.Set("reader.lastWidth", _width.ToString());
        }
        Prefs.Set("reader.width", _width.ToString());
        if (_comic is { } c) Prefs.Set(WidthKey(c.Id), _width.ToString());
        UpdateWidthButton();
        if (tell) Post(new { type = "width", value = _width });
    }

    private static string WidthKey(long comicId) => $"reader.width.{comicId}";

    /// <summary>The page area's width in CSS pixels (the same as WPF's).</summary>
    private double ViewWidth => Math.Max(200, Web.ActualWidth - 16);

    private void Wider()
    {
        if (_width == 0) return;
        var next = Widths.FirstOrDefault(x => x > _width);
        SetWidth(next == 0 || next >= ViewWidth ? 0 : next);
    }

    private void Narrower()
    {
        var cur = _width == 0 ? ViewWidth : _width;
        var next = Widths.LastOrDefault(x => x < cur);
        SetWidth(next == 0 ? Widths[0] : next);
    }

    private void Width_Click(object sender, RoutedEventArgs e)
    {
        var items = new List<object>
        {
            Menus.Check("Fit to the window", _width == 0, () => SetWidth(0)),
            Menus.Sep(),
        };
        foreach (var (w, name) in new[] { (600, "Narrow"), (800, "Medium"), (1000, "Wide"), (1200, "Wider") })
            items.Add(Menus.Check($"{name} · {w} px", _width == w, () => SetWidth(w)));
        if (_width > 0 && !new[] { 600, 800, 1000, 1200 }.Contains(_width))
            items.Add(Menus.Check($"Your width · {_width} px", true, () => { }));
        items.Add(Menus.Sep());
        items.Add(Menus.Item("Ctrl + wheel over the pages fine-tunes it", null, () => { }, enabled: false));
        Menus.Drop((FrameworkElement)sender, items);
    }

    private void SetAuto(bool on)
    {
        _auto = on;
        AutoBtn.IsChecked = on;
        Post(new { type = "auto", on, speed = _speed });
        if (on) Web.Focus();
    }

    private void Auto_Click(object sender, RoutedEventArgs e) => SetAuto(AutoBtn.IsChecked == true);
    private void Prev_Click(object sender, RoutedEventArgs e) => Prev();
    private void Next_Click(object sender, RoutedEventArgs e) => Next();
    private void List_Click(object sender, RoutedEventArgs e) { if (ListBtn.IsChecked == true) OpenPanel(); else ClosePanel(); }
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowMessage(string title, string text)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        Web.Visibility = Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    private void Hint(string text) => Post(new { type = "hint", text });

    // ---- the chapters panel -------------------------------------------------------------------------

    private void OpenPanel()
    {
        if (_fullscreen) SetFullscreen(false);
        Panel.Visibility = Visibility.Visible;
        ListBtn.IsChecked = true;
        FillPanel();
        PanelList.Focus();
    }

    private void ClosePanel()
    {
        Panel.Visibility = Visibility.Collapsed;
        ListBtn.IsChecked = false;
        if (_webReady) Web.Focus();
    }

    private void FillPanel()
    {
        var read = _chapters.Count(c => c.Finished);
        PanelHint.Text = $"{_chapters.Count} {(_chapters.Count == 1 ? "chapter" : "chapters")} · {read} read";
        var items = _chapters.Select((c, i) =>
        {
            var current = i == _index;
            var sub = new List<string>();
            if (c.Pages > 0) sub.Add($"{c.Pages} {(c.Pages == 1 ? "page" : "pages")}");
            if (c.Finished) sub.Add("read");
            else if (c.Started) sub.Add($"{Math.Round(c.Progress * 100)} % read");
            var mark = current ? Glyph.Play : c.Finished ? Glyph.Check : "";
            return new ChapterItem(c, c.Label, string.Join(" · ", sub), mark, current ? FontWeights.SemiBold : FontWeights.Normal, c.Finished && !current ? 0.62 : 1);
        }).ToList();
        PanelList.ItemsSource = items;
        if (_index >= 0 && _index < items.Count)
        {
            PanelList.SelectedIndex = _index;
            PanelList.ScrollIntoView(items[_index]);
        }
    }

    private void PanelClose_Click(object sender, RoutedEventArgs e) => ClosePanel();

    private void PanelList_Click(object sender, MouseButtonEventArgs e)
    {
        if (Behave.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: ChapterItem item }) return;
        var i = _chapters.IndexOf(item.Chapter);
        if (i >= 0 && i != _index) _ = ShowChapter(i);
    }

    private void PanelList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && PanelList.SelectedItem is ChapterItem item)
        {
            var i = _chapters.IndexOf(item.Chapter);
            if (i >= 0 && i != _index) _ = ShowChapter(i);
            e.Handled = true;
        }
    }

    // ---- keys ---------------------------------------------------------------------------------------

    /// <summary>
    /// The reader's keys as the page sees them ("c|s|a|code" → action), so it can hand them over. Down / up a screen
    /// the page does itself (no round trip through here).
    /// </summary>
    private object PageKeys()
    {
        _pageKeys = [];
        var list = new List<object>();
        foreach (var a in KeyMap.Actions.Where(a => a.Group == KeyMap.Reader))
        {
            if (KeyMap.PageCode(KeyMap.Get(a.Id)) is not { } k) continue;
            _pageKeys[$"{(k.Ctrl ? "c" : "")}|{(k.Shift ? "s" : "")}|{(k.Alt ? "a" : "")}|{k.Code}"] = a.Id;
            list.Add(new { id = a.Id, ctrl = k.Ctrl, shift = k.Shift, alt = k.Alt, code = k.Code });
        }
        return list;
    }

    /// <summary>A screen down (or up), as a browser pages: for those keys pressed while the window itself (its bar, the chapters) has the focus.</summary>
    private void Page(int dir)
    {
        Post(new { type = "page", dir });
        if (_webReady && Message.Visibility != Visibility.Visible) Web.Focus();
    }

    private void OnKeysChanged(object? sender, EventArgs e)
    {
        UpdateTips();
        UpdateBar();
        Post(new { type = "keys", keys = PageKeys() });
    }

    private bool HandleKey(Key key, ModifierKeys mods)
    {
        if (KeyMap.Gesture(key, mods) is { } g && KeyMap.Actions.FirstOrDefault(a => a.Group == KeyMap.Reader && KeyMap.Get(a.Id) == g) is { } action)
        {
            // the list's own keys win while it has the focus
            if (PanelList.IsKeyboardFocusWithin && key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter) return false;
            Run(action.Id);
            return true;
        }
        if (key == Key.Escape)
        {
            Escape();
            return true;
        }
        return false;
    }

    private void Escape()
    {
        if (_fullscreen) SetFullscreen(false);
        else if (Panel.Visibility == Visibility.Visible) ClosePanel();
        else Close();
    }

    private void Run(string id)
    {
        switch (id)
        {
            case "rd.next": Next(); break;
            case "rd.prev": Prev(); break;
            case "rd.fullscreen": SetFullscreen(!_fullscreen); break;
            case "rd.wider": Wider(); break;
            case "rd.narrower": Narrower(); break;
            case "rd.fit": SetWidth(_width == 0 ? _lastFixed : 0); break;
            case "rd.chapters": if (Panel.Visibility == Visibility.Visible) ClosePanel(); else OpenPanel(); break;
            case "rd.auto": SetAuto(!_auto); break;
            case "rd.dim": StepDim(); break;
            case "rd.down": Page(1); break;
            case "rd.up": Page(-1); break;
        }
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            Panel.Visibility = Visibility.Collapsed;
            ListBtn.IsChecked = false;
            BarRow.Height = new GridLength(0);
            Bar.Visibility = Visibility.Collapsed;
            Root.BorderThickness = new Thickness(0);
            (_fs ??= new FullscreenHelper(this)).Enter();
        }
        else
        {
            BarRow.Height = new GridLength(46);
            Bar.Visibility = Visibility.Visible;
            _fs?.Exit();
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1) : new Thickness(1);
        }
        Post(new { type = "fs", on }); // the bar is gone: the page shows which page in a corner
        if (_webReady) Web.Focus();
    }

    // ---- the page -----------------------------------------------------------------------------------

    private Task EnsureWebAsync() => _init ??= InitWebAsync();

    private async Task InitWebAsync()
    {
        var env = await Player.WebEnv.GetAsync();
        _env = env;
        await Web.EnsureCoreWebView2Async(env);
        var core = Web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsZoomControlEnabled = false; // Ctrl + wheel and Ctrl + +/− set the page width instead
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.IsMuted = true;
        core.AddWebResourceRequestedFilter($"{Origin}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            // the page never leaves
            if (!e.Uri.StartsWith(Origin + "/reader.html", StringComparison.Ordinal)) e.Cancel = true;
        };
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += OnMessage;
        Web.PreviewKeyDown += (_, e) => { if (HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true; };
        _webReady = true;
        core.Navigate($"{Origin}/reader.html");
    }

    /// <summary>Sends a message to the page (kept until the page is ready).</summary>
    private void Post(object message)
    {
        var json = JsonSerializer.Serialize(message);
        if (_webReady && _ready) Web.CoreWebView2.PostWebMessageAsJson(json);
        else _outbox.Add(json);
    }

    private string AccentColor() =>
        TryFindResource("B.Accent") is SolidColorBrush { Color: var c } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#3B82F6";

    private static double Num(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static bool Flag(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch { return; }
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("type", out var type)) return;
        switch (type.GetString())
        {
            case "ready":
                _ready = true;
                foreach (var json in _outbox) Web.CoreWebView2.PostWebMessageAsJson(json);
                _outbox.Clear();
                break;
            case "pos": OnPlace((long)Num(m, "id"), (int)Num(m, "page"), Num(m, "offset")); break;
            case "end": OnEnd((long)Num(m, "id")); break;
            case "next": Next(); break;
            case "prev": Prev(); break;
            case "close": Close(); break;
            case "escape": Escape(); break;
            case "fullscreen": SetFullscreen(!_fullscreen); break;
            case "width": SetWidth((int)Num(m, "value"), tell: false); break;
            case "auto":
                _auto = Flag(m, "on");
                AutoBtn.IsChecked = _auto;
                break;
            case "speed":
                _speed = Math.Clamp(Num(m, "value"), 0.25, 8);
                Prefs.Set("reader.speed", _speed.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "key":
                var id = $"{(Flag(m, "ctrl") ? "c" : "")}|{(Flag(m, "shift") ? "s" : "")}|{(Flag(m, "alt") ? "a" : "")}|{(m.TryGetProperty("code", out var code) ? code.GetString() : "")}";
                if (_pageKeys.TryGetValue(id, out var action)) Run(action);
                break;
        }
    }

    /// <summary>Answers https://bm.local: the reader page, and the open chapter's pictures (read off the UI thread, never cached).</summary>
    private async void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = _env!;
        var path = new Uri(e.Request.Uri).AbsolutePath;
        if (path == "/reader.html" && Assembly.GetExecutingAssembly().GetManifestResourceStream("BasicMedia.Desktop.Reader.reader.html") is { } page)
        {
            e.Response = env.CreateWebResourceResponse(page, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            return;
        }
        var parts = path.Trim('/').Split('/');
        if (parts.Length == 3 && parts[0] == "pg" && parts[1] == _token && _book is { } book && int.TryParse(parts[2], out var i) && i >= 0 && i < book.Count)
        {
            var deferral = e.GetDeferral();
            try
            {
                byte[]? data = null;
                try { data = await Task.Run(() => book.Read(i)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or UnauthorizedAccessException) { }
                e.Response = data is null
                    ? env.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store")
                    : env.CreateWebResourceResponse(new MemoryStream(data, writable: false), 200, "OK",
                        $"Content-Type: {MimeOf(data)}\r\nCache-Control: no-store");
            }
            catch (Exception ex) { App.Log(ex); }
            finally { deferral.Complete(); }
            return;
        }
        e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
    }

    private static string MimeOf(byte[] data) => ImageSize.Extension(data) switch
    {
        ".jpg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".avif" => "image/avif",
        _ => "application/octet-stream",
    };

    // ---- dev screenshots ------------------------------------------------------------------------------

    /// <summary>For dev checks: page zoom (a stand-in for display scaling).</summary>
    internal void DevZoom(double factor) => Web.ZoomFactor = factor;

    internal void DevScroll(double y) => _ = Web.CoreWebView2.ExecuteScriptAsync($"window.scrollTo(0, {y.ToString(System.Globalization.CultureInfo.InvariantCulture)})");

    internal void DevRun(string action) => Run(action);

    /// <summary>For dev checks: brightness as the menu sets it.</summary>
    internal void DevDim(int level, bool warm) => SetDim(level, warm);

    /// <summary>For dev checks: the page as in fullscreen (the corner counter), without the window leaving its place off screen.</summary>
    internal void DevPageFullscreen(bool on) => Post(new { type = "fs", on });

    /// <summary>For dev checks: the open chapter, and whether it scrolls by itself.</summary>
    internal string? DevChapter => Current?.Label;
    internal bool DevAuto => _auto;
    internal int DevWidth => _width;

    /// <summary>For dev checks: a key pressed in the page as the browser gets it (DevTools input: the page's own handling runs).</summary>
    internal async Task DevKeyAsync(string code, string key, int vk, bool shift)
    {
        if (!_webReady) return;
        var mods = shift ? 8 : 0;
        await Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
            JsonSerializer.Serialize(new { type = "keyDown", modifiers = mods, code, key, windowsVirtualKeyCode = vk, text = key }));
        await Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
            JsonSerializer.Serialize(new { type = "keyUp", modifiers = mods, code, key, windowsVirtualKeyCode = vk }));
    }

    /// <summary>For dev checks: where each page starts, in CSS pixels from the strip's top.</summary>
    internal async Task<string> DevTopsAsync() =>
        _webReady ? await Web.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__bmTops ? window.__bmTops() : [])") : "\"[]\"";

    /// <summary>For dev checks: how the pages sit (gaps between them, edges off whole device pixels, where reading is).</summary>
    internal async Task<string> DevProbeAsync() =>
        _webReady ? await Web.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__bmProbe ? window.__bmProbe() : null)") : "null";

    /// <summary>For dev checks: the page area as the screen shows it, in device pixels.</summary>
    internal async Task<BitmapSource?> DevPageAsync()
    {
        if (!_webReady || Web.Visibility != Visibility.Visible) return null;
        using var ms = new MemoryStream();
        await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        ms.Position = 0;
        return BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    internal async Task<string> DevCaptureAsync(string file)
    {
        if (!_webReady) return "fail reader: the web view did not start";
        var page = await DevPageAsync();
        var root = (FrameworkElement)Content;
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        var chrome = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        chrome.Render(root);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            dc.DrawImage(chrome, new Rect(0, 0, w, h));
            if (page is not null)
            {
                var at = Web.TranslatePoint(new Point(0, 0), root);
                dc.DrawImage(page, new Rect(at.X, at.Y, Web.ActualWidth, Web.ActualHeight));
            }
        }
        var final = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        final.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(final));
        await using (var fs = File.Create(file)) enc.Save(fs);
        return $"{TitleText.Text} | {SubText.Text}";
    }
}
