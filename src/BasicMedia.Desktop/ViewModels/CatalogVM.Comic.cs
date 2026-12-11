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
    public bool IsArchive => Core.Comics.ComicBook.IsArchivePath(Chapter.Path);

    /// <summary>"24 pages · .cbz · added 3 days ago", or why it can't be read.</summary>
    public string Sub
    {
        get
        {
            if (IsMissing) return "Not found where it was: moved, renamed or deleted?";
            var parts = new List<string>();
            if (Chapter.Pages > 0) parts.Add($"{Chapter.Pages} {(Chapter.Pages == 1 ? "page" : "pages")}");
            parts.Add(IsArchive ? Path.GetExtension(Chapter.Path).ToLowerInvariant() : "folder");
            if (Chapter.AddedAt is { } a) parts.Add($"added {Iso.Ago(a)}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>"Read", "34 %" or nothing.</summary>
    public string StateText => Finished ? "Read" : Started ? $"{Math.Round(Progress * 100)} %" : "";

    /// <summary>The chapter to read next (the page's Continue button opens it).</summary>
    [ObservableProperty] private bool _isNext;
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

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowReadNext), nameof(ReadNextCaption), nameof(PrimaryPlayText))]
    private ChapterVM? _readNext;
    public bool ShowReadNext => IsComic && ReadNext is not null;
    public string ReadNextCaption => ReadNext is null ? "" : ReadNext.Started ? "CONTINUE READING" : _allChapters.Any(c => c.Finished) ? "UP NEXT" : "START READING";
    private string ComicPlayText => ReadNext is null ? "Read" : ReadNext.Started ? "Continue" : _allChapters.Any(c => c.Finished) ? $"Read ch. {ReadNext.NumberText}" : "Start reading";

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
            .Select(c => new ChapterVM(c, !File.Exists(c.Path) && !Directory.Exists(c.Path))).ToList());
        if (Id != id) return;
        _allChapters = list;
        var next = ChapterRepo.NextToRead(list.Select(c => c.Chapter).ToList());
        foreach (var c in list) c.IsNext = next is not null && c.Id == next.Id;
        ReadNext = list.FirstOrDefault(c => c.IsNext);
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
        Chapters.Clear();
        foreach (var c in q) Chapters.Add(c);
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

    public async Task MarkRead(IReadOnlyCollection<ChapterVM> chapters, bool read)
    {
        if (chapters.Count == 0) return;
        var ids = chapters.Select(c => c.Id).ToList();
        await Task.Run(() => Lib.Chapters.SetFinished(ids, read));
        await LoadChaptersAsync();
    }

    /// <summary>Marks every chapter up to <paramref name="chapter"/> (in chapter order) read.</summary>
    public Task MarkReadUpTo(ChapterVM chapter)
    {
        var upTo = _allChapters.TakeWhile(c => c != chapter).Append(chapter).Where(c => !c.Finished).ToList();
        return MarkRead(upTo, true);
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

    /// <summary>Takes chapters off the comic; their folders and files stay. Can be undone.</summary>
    public async Task RemoveChapters(IReadOnlyCollection<ChapterVM> chapters)
    {
        if (chapters.Count == 0) return;
        var gone = Lib.Chapters.Remove(chapters.Select(c => c.Id).ToList());
        await LoadChaptersAsync();
        Shell.Toast(gone.Count == 1 ? "Chapter taken off the comic (its files stay)" : $"{gone.Count} chapters taken off the comic (their files stay)", "ok", "Undo", async () =>
        {
            Lib.Chapters.Restore(gone);
            await LoadChaptersAsync();
        });
    }

    public void ShowChapterInExplorer(ChapterVM c)
    {
        var p = c.Chapter.Path;
        try
        {
            if (File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
            else if (Directory.Exists(p)) Process.Start("explorer.exe", $"\"{p}\"");
            else Shell.Toast("It isn't there any more", "error");
        }
        catch (Exception e) { App.Log(e); }
    }

    public void OpenComicFolder()
    {
        var dir = Catalog?.ComicFolder;
        if (dir is null || !Directory.Exists(dir))
        {
            Shell.Toast("This comic has no folder yet: add a folder of chapters, or get chapters from a web page", "info");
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
