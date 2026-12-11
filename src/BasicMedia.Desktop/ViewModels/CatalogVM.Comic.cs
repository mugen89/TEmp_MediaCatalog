using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Reader;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>A chapter on a comic's page.</summary>
public sealed partial class ChapterVM : ObservableObject
{
    public ChapterVM(Chapter chapter, bool missing)
    {
        Chapter = chapter;
        IsMissing = missing;
    }

    public Chapter Chapter { get; }
    public long Id => Chapter.Id;
    public string Label => Chapter.Label;
    public string NumberText => Chapter.Number is null ? "·" : Chapter.NumberText;
    /// <summary>The title, else "Chapter 12".</summary>
    public string DisplayTitle => Chapter.Title is { Length: > 0 } t ? t : Chapter.Label;
    public bool HasTitle => Chapter.Title.Length > 0 && Chapter.Number is not null;
    public bool Finished => Chapter.Finished;
    public bool Started => Chapter.Started;
    public double Progress => Chapter.Progress;
    public bool IsMissing { get; }
    public bool FromWeb => Chapter.Url is not null;
    /// <summary>Kept in the library (encrypted, in the data folder), not in the user's folders.</summary>
    public bool IsStored => ChapterFiles.IsStored(Chapter.Path);
    public bool IsArchive => IsStored || Core.Comics.ComicBook.IsArchivePath(Chapter.Path);

    /// <summary>"24 pages · .cbz · added 3 days ago", or why it can't be read.</summary>
    public string Sub
    {
        get
        {
            if (IsMissing) return IsStored ? "Its file is missing from the library's folder" : "Not found where it was: moved, renamed or deleted?";
            var parts = new List<string>();
            if (Chapter.Pages > 0) parts.Add($"{Chapter.Pages} {(Chapter.Pages == 1 ? "page" : "pages")}");
            parts.Add(IsStored ? "in the library" : IsArchive ? Path.GetExtension(Chapter.Path).ToLowerInvariant() : "folder");
            if (Chapter.AddedAt is { } a) parts.Add($"added {Iso.Ago(a)}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>"Read", "34 %" or nothing.</summary>
    public string StateText => Finished ? "Read" : Started ? $"{Math.Round(Progress * 100)} %" : "";

    /// <summary>The chapter to read next (the page's Continue button opens it).</summary>
    [ObservableProperty] private bool _isNext;

    /// <summary>Picked, for something done to several chapters at once.</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>The chapter read last: the bookmark, where reading stopped.</summary>
    [ObservableProperty] private bool _isLastRead;

    /// <summary>The first page, for the chapter's tile (read and shrunk in memory, never saved).</summary>
    public string Thumb => Controls.ImageLoader.FirstPage(Chapter.Path);

    /// <summary>Where reading stopped in it: "page 8 of 40 · 2 h ago", "read yesterday", "opened 3 days ago", or "".</summary>
    public string PlaceText
    {
        get
        {
            var when = Chapter.ReadAt is { } at ? Iso.Ago(at) : null;
            if (Finished) return when is null ? "read" : $"read {when}";
            if (!Started) return when is null ? "" : $"opened {when}";
            var where = Chapter.Pages > 0 ? $"page {Math.Min(Chapter.Pages, Chapter.ReadPage + 1)} of {Chapter.Pages}" : $"{Math.Round(Progress * 100)} % read";
            return when is null ? where : $"{where} · {when}";
        }
    }

    /// <summary>The bookmark's tooltip.</summary>
    public string BookmarkTip => $"Your bookmark: you last read {DisplayTitle} ({PlaceText})";

    /// <summary>The line under a tile's title: "24 pages", "24 pages · 38 %", or why it can't be read.</summary>
    public string TileSub
    {
        get
        {
            if (IsMissing) return IsStored ? "Its file is missing" : "Not found where it was";
            var parts = new List<string>();
            if (Chapter.Pages > 0) parts.Add($"{Chapter.Pages} {(Chapter.Pages == 1 ? "page" : "pages")}");
            if (Started) parts.Add($"{Math.Round(Progress * 100)} %");
            else if (Finished) parts.Add("read");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>A comic's page: its chapters instead of clips, read in the reader.</summary>
public sealed partial class CatalogVM
{
    public bool IsComic => Catalog?.Kind == CatalogKinds.Comic;
    public bool IsNotComic => !IsComic;

    /// <summary>The chapters shown (search, hide read and order applied).</summary>
    public ObservableCollection<ChapterVM> Chapters { get; } = [];
    private List<ChapterVM> _allChapters = [];
    public int ChapterTotal => _allChapters.Count;
    public IReadOnlyList<ChapterVM> AllChapters => _allChapters;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowReadNext), nameof(ReadNextCaption), nameof(PrimaryPlayText), nameof(ReadNextSub))]
    private ChapterVM? _readNext;

    /// <summary>The chapter read last (the bookmark): where reading stopped.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ReadNextSub))] private ChapterVM? _lastRead;

    /// <summary>
    /// The Continue card's line: where reading stopped in the chapter to read next, else which chapter was read last
    /// ("Last read: Chapter 4, read yesterday"), else the chapter's own details.
    /// </summary>
    public string ReadNextSub => ReadNext is not { } next ? ""
        : next.Started ? $"Your bookmark: {next.PlaceText}"
        : AllRead ? LastRead is { } l ? $"Every chapter is read · the last: {l.DisplayTitle}, {l.PlaceText}" : "Every chapter is read"
        : LastRead is { } last && !ReferenceEquals(last, next) ? $"Last read: {last.DisplayTitle}, {last.PlaceText}"
        : next.Sub;

    /// <summary>Every chapter here is read: the card offers the first again.</summary>
    private bool AllRead => _allChapters.Count > 0 && _allChapters.All(c => c.Finished);

    // ---- how the chapters show: a line each, or tiles of their first pages (for every comic) ----------------

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ChapterTiles), nameof(ChapterList))]
    private string _chapterView = Prefs.Get("comic.view") == "tiles" ? "tiles" : "list";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ChapterTileWidth))]
    private string _chapterSize = Prefs.Get("comic.tileSize") is "sm" or "lg" ? Prefs.Get("comic.tileSize")! : "md";
    partial void OnChapterViewChanged(string value) => Prefs.Set("comic.view", value);
    partial void OnChapterSizeChanged(string value) => Prefs.Set("comic.tileSize", value);
    public bool ChapterTiles => ChapterView == "tiles";
    public bool ChapterList => !ChapterTiles;
    /// <summary>The smallest a chapter tile gets (the row's tiles share what's left over).</summary>
    public double ChapterTileWidth => ChapterSize switch { "sm" => 124, "lg" => 206, _ => 160 };
    public static readonly (string Value, string Label)[] ChapterSizeOptions = [("sm", "Small"), ("md", "Medium"), ("lg", "Large")];
    public IEnumerable<KeyValuePair<string, string>> ChapterSizeChoices => ChapterSizeOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));

    // ---- picking several chapters ----------------------------------------------------------------------

    /// <summary>Clicks pick chapters instead of opening them.</summary>
    [ObservableProperty] private bool _chapterSelectMode;
    [ObservableProperty] private int _chapterSelectedCount;
    private long? _anchorId; // the chapter a Shift + click picks from

    partial void OnChapterSelectModeChanged(bool value)
    {
        if (value) return;
        foreach (var c in _allChapters) c.IsSelected = false;
        _anchorId = null;
        UpdateChapterSelection();
    }

    public void UpdateChapterSelection() => ChapterSelectedCount = _allChapters.Count(c => c.IsSelected);

    /// <summary>The picked chapters, in chapter order.</summary>
    public List<ChapterVM> SelectedChapters() => _allChapters.Where(c => c.IsSelected).ToList();

    /// <summary>Ctrl + click (or a click while picking): picks or drops one chapter.</summary>
    public void ToggleChapter(ChapterVM c)
    {
        c.IsSelected = !c.IsSelected;
        _anchorId = c.Id;
        if (c.IsSelected) ChapterSelectMode = true;
        UpdateChapterSelection();
    }

    /// <summary>Shift + click: picks every chapter shown from the last one clicked to this one.</summary>
    public void SelectChapterRange(ChapterVM c)
    {
        var shown = Chapters.ToList();
        var to = shown.IndexOf(c);
        if (to < 0) return;
        var from = _anchorId is { } a ? shown.FindIndex(x => x.Id == a) : -1;
        if (from < 0) from = to;
        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) shown[i].IsSelected = true;
        _anchorId ??= c.Id;
        ChapterSelectMode = true;
        UpdateChapterSelection();
    }

    [RelayCommand]
    private void SelectAllChapters()
    {
        foreach (var c in Chapters) c.IsSelected = true;
        ChapterSelectMode = true;
        UpdateChapterSelection();
    }

    [RelayCommand]
    private void ClearChapterSelection()
    {
        foreach (var c in _allChapters) c.IsSelected = false;
        ChapterSelectMode = false;
        UpdateChapterSelection();
    }

    /// <summary>The selection bar's Mark read / Mark unread.</summary>
    public async Task MarkSelected(bool read)
    {
        var picked = SelectedChapters();
        if (picked.Count == 0) return;
        ClearChapterSelection();
        await MarkRead(picked, read);
    }

    /// <summary>The selection bar's Take off the comic.</summary>
    public async Task RemoveSelected()
    {
        var picked = SelectedChapters();
        if (picked.Count == 0) return;
        ClearChapterSelection();
        await RemoveChapters(picked);
    }

    /// <summary>The selection bar's Read: the first picked chapter, where it was left.</summary>
    public void ReadSelected()
    {
        if (SelectedChapters().FirstOrDefault(c => !c.IsMissing) is not { } first) return;
        ClearChapterSelection();
        Read(first);
    }

    public bool ShowReadNext => IsComic && ReadNext is not null;
    public string ReadNextCaption => ReadNext is null ? "" : ReadNext.Started ? "CONTINUE READING" : AllRead ? "ALL READ · FROM THE START"
        : _allChapters.Any(c => c.Finished) ? "UP NEXT" : "START READING";
    private string ComicPlayText => ReadNext is null ? "Read" : ReadNext.Started ? "Continue" : AllRead ? "Read again"
        : _allChapters.Any(c => c.Finished) ? $"Read ch. {ReadNext.NumberText}" : "Start reading";

    [ObservableProperty] private string _chapterSearch = "";
    [ObservableProperty] private bool _hideRead = Prefs.Flag("comic.hideRead", false);
    [ObservableProperty] private bool _newestFirst = Prefs.Flag("comic.newestFirst", false);
    partial void OnChapterSearchChanged(string value) => FilterChapters();
    partial void OnHideReadChanged(bool value) { Prefs.Set("comic.hideRead", value); FilterChapters(); }
    partial void OnNewestFirstChanged(bool value) { Prefs.Set("comic.newestFirst", value); FilterChapters(); }

    /// <summary>Where the comic's new chapters come from (a series page), for Check for new chapters.</summary>
    public string? SourceUrl => Catalog?.SourceUrl;
    public bool HasSource => !string.IsNullOrWhiteSpace(Catalog?.SourceUrl);

    private async Task LoadChaptersAsync()
    {
        var id = Id;
        var list = await Task.Run(() => Lib.Chapters.ForCatalog(id)
            .Select(c => new ChapterVM(c, !Lib.ChapterFiles.Exists(c.Path))).ToList());
        if (Id != id) return;
        // what was picked stays picked (the reader saving its place reloads the list behind it)
        var picked = _allChapters.Where(c => c.IsSelected).Select(c => c.Id).ToHashSet();
        foreach (var c in list) c.IsSelected = picked.Contains(c.Id);
        _allChapters = list;
        var next = ChapterRepo.NextToRead(list.Select(c => c.Chapter).ToList());
        foreach (var c in list) c.IsNext = next is not null && c.Id == next.Id;
        // the bookmark: the chapter whose place was saved last (a tie goes to the later chapter; marking read or unread moves nothing)
        var last = list.Where(c => c.Chapter.ReadAt is not null).OrderBy(c => c.Chapter.ReadAt, StringComparer.Ordinal).LastOrDefault();
        foreach (var c in list) c.IsLastRead = ReferenceEquals(c, last);
        LastRead = last;
        ReadNext = list.FirstOrDefault(c => c.IsNext);
        OnPropertyChanged(nameof(ReadNextSub));
        UpdateChapterSelection();
        RecountChapters();
        FilterChapters();
        OnPropertyChanged(nameof(ChapterTotal));
        OnPropertyChanged(nameof(PrimaryPlayText));
        OnPropertyChanged(nameof(ReadNextCaption));
        OnPropertyChanged(nameof(HasSource));
        ChapterChecker.Checked -= OnChecked;
        ChapterChecker.Checked += OnChecked;
        NotifyComicState();
    }

    private void RecountChapters()
    {
        var total = _allChapters.Count;
        var read = _allChapters.Count(c => c.Finished);
        WatchedCount = read;
        Progress = total == 0 ? 0 : (double)read / total;
        ProgressText = total == 0 ? "nothing to read yet" : $"{read} of {total} read · {Progress:P0}";
        CountText = $"{total} {(total == 1 ? "chapter" : "chapters")}";
    }

    private void FilterChapters()
    {
        var s = ChapterSearch.Trim();
        IEnumerable<ChapterVM> q = _allChapters;
        if (HideRead) q = q.Where(c => !c.Finished || c.IsNext);
        if (s.Length > 0) q = q.Where(c => c.Label.Contains(s, StringComparison.CurrentCultureIgnoreCase) || c.NumberText == s);
        if (NewestFirst) q = q.Reverse();
        var shown = q.ToList();
        Chapters.Clear();
        foreach (var c in shown) Chapters.Add(c);
        // a picked chapter the filter hides is dropped: the bar's count is what can be seen
        if (_allChapters.Any(c => c.IsSelected))
        {
            var seen = shown.ToHashSet();
            foreach (var c in _allChapters) if (c.IsSelected && !seen.Contains(c)) c.IsSelected = false;
            UpdateChapterSelection();
        }
    }

    private void OnReaderSaved(long comicId)
    {
        if (comicId == Id && IsComic) _ = LoadChaptersAsync();
    }

    public override void Deactivate()
    {
        ReaderWindow.Saved -= OnReaderSaved;
        ChapterChecker.Checked -= OnChecked;
    }

    // ---- its state, and its new chapters --------------------------------------------------------------

    /// <summary>"Ongoing", "Completed", or "" when not said.</summary>
    public string ComicStateLabel => ComicStates.Label(Catalog?.ComicStatus);

    /// <summary>The state button's text.</summary>
    public string ComicStatePill => (ComicStateLabel.Length > 0 ? ComicStateLabel : "Ongoing or completed?") + "  ▾";

    public int NewChapterCount => Catalog?.NewChapters ?? 0;
    public bool HasNewChapters => IsComic && HasSource && NewChapterCount > 0;
    public string GetNewText => NewChapterCount == 1 ? "Get the new chapter" : $"Get {NewChapterCount} new chapters";
    public bool HasCheckNote => IsComic && HasSource && Catalog?.CheckNote is not null;
    public bool ShowCheckLine => IsComic && HasSource;

    /// <summary>What the last look at the series' page found, and how often it's looked at.</summary>
    public string CheckLine
    {
        get
        {
            if (Catalog is not { } c || !HasSource) return "";
            var when = c.CheckedAt is { } at ? Core.Data.Iso.Ago(at) : null;
            var every = ChapterChecker.Every switch { "off" => "", "day" => " · its site is looked at once a day", _ => " · its site is looked at once a week" };
            static string Found(int n) => n == 0 ? "nothing new" : n == 1 ? "1 new chapter" : $"{n} new chapters";
            if (c.ComicStatus == ComicStates.Completed)
                return when is null || c.CheckNote is not null
                    ? "Completed: its site isn't looked at for new chapters on its own"
                    : $"Completed: its site isn't looked at on its own · last look {when}: {Found(c.NewChapters)}";
            if (c.CheckNote is { } note) return $"The last look ({when}) couldn't see its chapters: {note}. Open its page to see why.";
            if (when is null) return $"Its site hasn't been looked at for new chapters yet{every}";
            return $"Last look {when}: {Found(c.NewChapters)} on its site{every}";
        }
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CheckButtonText))] private bool _checking;
    public string CheckButtonText => Checking ? "Looking…" : "Check for new";

    public void SetComicState(string? state)
    {
        Lib.Catalogs.SetComicStatus(Id, state);
        if (Catalog is { } c) c.ComicStatus = ComicStates.Normalize(state);
        NotifyComicState();
        ChapterChecker.Notify(Id);
    }

    /// <summary>Opens the series' page in the Get chapters window, which gets the new chapters as soon as it lists them.</summary>
    [RelayCommand]
    private void GetNew() => PullWindow.Open(Id, getNew: true);

    /// <summary>Looks at the series' page for new chapters now (only its list is read).</summary>
    [RelayCommand]
    private async Task CheckNow()
    {
        if (Checking || !HasSource) return;
        Checking = true;
        try
        {
            if ((await ChapterChecker.CheckNowAsync([Id])).Looked < 0) Shell.Toast("Other comics are being looked at right now: try again in a minute", "info");
        }
        finally { Checking = false; }
    }

    private void OnChecked(long id)
    {
        if (id != Id || !IsComic) return;
        if (Lib.Catalogs.Get(Id) is { } fresh && Catalog is { } c)
        {
            c.ComicStatus = fresh.ComicStatus;
            c.NewChapters = fresh.NewChapters;
            c.CheckedAt = fresh.CheckedAt;
            c.CheckNote = fresh.CheckNote;
            c.SiteStatus = fresh.SiteStatus;
            c.SourceUrl = fresh.SourceUrl;
        }
        OnPropertyChanged(nameof(HasSource));
        NotifyComicState();
    }

    private void NotifyComicState()
    {
        OnPropertyChanged(nameof(ComicStateLabel));
        OnPropertyChanged(nameof(ComicStatePill));
        OnPropertyChanged(nameof(NewChapterCount));
        OnPropertyChanged(nameof(HasNewChapters));
        OnPropertyChanged(nameof(GetNewText));
        OnPropertyChanged(nameof(HasCheckNote));
        OnPropertyChanged(nameof(ShowCheckLine));
        OnPropertyChanged(nameof(CheckLine));
    }

    // ---- reading -----------------------------------------------------------------------------------

    /// <summary>Opens the reader at <paramref name="chapter"/> (else the chapter to read next), where it was left.</summary>
    public void Read(ChapterVM? chapter = null, bool fromStart = false)
    {
        var c = chapter ?? ReadNext ?? _allChapters.FirstOrDefault();
        if (c is null)
        {
            Shell.Toast("No chapters yet: add a folder of chapters or .cbz files with Add", "info");
            return;
        }
        if (c.IsMissing)
        {
            Shell.Toast("That chapter isn't where it was: it may have been moved or deleted", "error");
            return;
        }
        ReaderWindow.Open(Id, c.Id, fromStart);
    }

    /// <summary>
    /// Marks chapters read (or unread: they start over). Several at once can be undone: their marks and places come back.
    /// </summary>
    public async Task MarkRead(IReadOnlyCollection<ChapterVM> chapters, bool read)
    {
        var change = chapters.Where(c => c.Finished != read || (!read && c.Started)).ToList();
        if (change.Count == 0)
        {
            if (chapters.Count > 1) Shell.Toast(read ? "Those chapters are read already" : "None of those chapters is read or started", "info");
            return;
        }
        var ids = change.Select(c => c.Id).ToList();
        var before = change.Select(c => new Chapter { Id = c.Id, Finished = c.Finished, ReadPage = c.Chapter.ReadPage, ReadOffset = c.Chapter.ReadOffset }).ToList();
        await Task.Run(() => Lib.Chapters.SetFinished(ids, read));
        await LoadChaptersAsync();
        if (change.Count < 2) return;
        Shell.Toast($"{change.Count} chapters marked {(read ? "read" : "unread")}", "ok", "Undo", async () =>
        {
            await Task.Run(() => Lib.Chapters.RestoreReading(before));
            await LoadChaptersAsync();
        });
    }

    /// <summary>Marks every chapter up to <paramref name="chapter"/> (in chapter order) read.</summary>
    public Task MarkReadUpTo(ChapterVM chapter)
    {
        // by id: the list may have been loaded again since the menu opened (the reader saving its place)
        var i = _allChapters.FindIndex(c => c.Id == chapter.Id);
        return i < 0 ? Task.CompletedTask : MarkRead(_allChapters.Take(i + 1).Where(c => !c.Finished).ToList(), true);
    }

    /// <summary>Marks <paramref name="chapter"/> and every chapter after it unread (to read them again).</summary>
    public Task MarkUnreadFrom(ChapterVM chapter)
    {
        var i = _allChapters.FindIndex(c => c.Id == chapter.Id);
        return i < 0 ? Task.CompletedTask : MarkRead(_allChapters.Skip(i).ToList(), false);
    }

    public async Task RenameChapter(ChapterVM c)
    {
        var f = new Form();
        var number = f.Text("Number", c.Chapter.Number is null ? "" : c.NumberText, "12, or 12.5; empty for none");
        var title = f.Text("Title", c.Chapter.Title, "Optional");
        if (!await Dialogs.Show("Chapter", f.Panel, "Save")) return;
        double? n = double.TryParse(number().Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
        Lib.Chapters.Rename(c.Id, n, title());
        await LoadChaptersAsync();
    }

    /// <summary>
    /// Takes chapters off the comic. Chapters in the user's folders keep their files; the files of chapters kept in the
    /// library are deleted (after asking, and once Undo has passed). Can be undone.
    /// </summary>
    public async Task RemoveChapters(IReadOnlyCollection<ChapterVM> chapters)
    {
        if (chapters.Count == 0) return;
        var stored = chapters.Count(c => c.IsStored && !c.IsMissing);
        if (stored > 0)
        {
            var all = stored == chapters.Count;
            var text = (chapters.Count == 1
                    ? "This chapter is kept in the library only, so taking it off the comic deletes its file."
                    : all ? "These chapters are kept in the library only, so taking them off the comic deletes their files."
                    : $"{stored:N0} of them are kept in the library only, so taking them off the comic deletes their files; the others' files stay where they are.")
                + " Export them first (right-click › Export…) to keep copies. Undo puts them back for a few seconds.";
            if (!await Dialogs.Confirm(chapters.Count == 1 ? "Delete the chapter?" : $"Delete {chapters.Count:N0} chapters?", text,
                    chapters.Count == 1 ? "Delete chapter" : "Delete chapters")) return;
        }
        var gone = Lib.Chapters.Remove(chapters.Select(c => c.Id).ToList());
        await LoadChaptersAsync();
        var head = gone.Count == 1 ? "Chapter taken off the comic" : $"{gone.Count} chapters taken off the comic";
        var tail = stored == 0 ? (gone.Count == 1 ? " (its files stay)" : " (their files stay)")
            : stored == gone.Count ? "" : $" ({stored:N0} deleted from the library)";
        Shell.Toast(head + tail, "ok", "Undo", async () =>
        {
            Lib.Chapters.Restore(gone);
            await LoadChaptersAsync();
        });
        if (stored > 0) ComicTools.PurgeLater();
    }

    public void ShowChapterInExplorer(ChapterVM c)
    {
        var p = c.Chapter.Path;
        if (c.IsStored)
        {
            _ = ExportChapters([c]);
            return;
        }
        try
        {
            if (File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
            else if (Directory.Exists(p)) Process.Start("explorer.exe", $"\"{p}\"");
            else Shell.Toast("It isn't there any more", "error");
        }
        catch (Exception e) { App.Log(e); }
    }

    /// <summary>Plain, properly named copies of chapters (all of the comic's when none are given), where the user picks.</summary>
    public Task ExportChapters(IReadOnlyCollection<ChapterVM>? chapters = null) =>
        ComicExport.ExportAsync([Id], chapters?.Select(c => c.Id).ToList());

    /// <summary>The selection bar's Export.</summary>
    public async Task ExportSelected()
    {
        var picked = SelectedChapters();
        if (picked.Count == 0) return;
        ClearChapterSelection();
        await ExportChapters(picked);
    }

    /// <summary>Every chapter is kept in the library (none in the user's folders).</summary>
    public bool AllChaptersStored => _allChapters.Count > 0 && _allChapters.All(c => c.IsStored);

    public void OpenComicFolder()
    {
        var dir = Catalog?.ComicFolder;
        if (dir is null || !Directory.Exists(dir))
        {
            Shell.Toast(AllChaptersStored
                ? "This comic's chapters are kept in the library, encrypted: Export makes copies you can open anywhere"
                : "This comic has no folder yet: add a folder of chapters, or get chapters from a web page", "info");
            return;
        }
        try { Process.Start("explorer.exe", $"\"{dir}\""); }
        catch (Exception e) { App.Log(e); }
    }

    // ---- adding chapters ---------------------------------------------------------------------------

    [RelayCommand]
    private async Task AddChapterFolders()
    {
        if (ComicTools.PickFolders("Add chapters: a folder of chapters, or a chapter's folder") is not { Length: > 0 } dirs) return;
        await AddChaptersFromAsync(dirs);
    }

    [RelayCommand]
    private async Task AddChapterFiles()
    {
        if (ComicTools.PickArchives() is not { Length: > 0 } files) return;
        await AddChaptersFromAsync(files);
    }

    /// <summary>Adds the chapters in these folders and .cbz/.zip files (a drop, or a pick).</summary>
    public async Task AddChaptersFromAsync(IReadOnlyCollection<string> paths)
    {
        ComicTools.Tell(await ComicTools.AddAsync(Id, paths));
        Catalog = Lib.Catalogs.Get(Id) ?? Catalog;
        NotifyHero();
        await LoadChaptersAsync();
    }

    [RelayCommand]
    private void GetChapters() => PullWindow.Open(Id);

    [RelayCommand]
    private async Task CoverFromFirstPage()
    {
        if (await ComicTools.CoverFromFirstPageAsync(Id))
        {
            Catalog = Lib.Catalogs.Get(Id) ?? Catalog;
            Gallery.Clear();
            foreach (var g in Lib.Catalogs.Gallery(Id)) Gallery.Add(g);
            NotifyHero();
            Shell.Toast("The first page is the cover now", "ok");
        }
        else Shell.Toast("No page here could be made into a cover", "error");
    }

    /// <summary>Sets where the comic's downloaded chapters are saved.</summary>
    [RelayCommand]
    private void SetComicFolder()
    {
        if (ComicTools.PickFolders("Where this comic's downloaded chapters go", multi: false) is not [var dir]) return;
        Lib.Catalogs.Set(Id, "comic_folder", dir);
        if (Catalog is { } c) c.ComicFolder = dir;
        Shell.Toast("Folder set", "ok");
    }
}
