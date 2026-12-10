using System.Collections.ObjectModel;
using System.Windows.Media;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>A page whose selection the assign strip files into catalogs (the Dump, Web links, the Gallery).</summary>
public interface IAssignHost
{
    /// <summary>How many selected things can be filed.</summary>
    int AssignCount { get; }
    /// <summary>The selection in words: "3 links", "1 link and 2 files", "4 images".</summary>
    string AssignNoun { get; }
    /// <summary>Images go to catalogs only (playlists have no gallery).</summary>
    bool CatalogsOnly { get; }
    /// <summary>Raised when the selection changes, so the strip can update its checks.</summary>
    event EventHandler? AssignSelectionChanged;
    /// <summary>For the selection: how many of its items each catalog already has.</summary>
    Dictionary<long, int> Membership();
    /// <summary>File the selection into a catalog. Returns what changed and how to undo it.</summary>
    Task<AssignOutcome> AssignAsync(CatalogRef target);
}

/// <param name="Changed">How many were added or moved.</param>
/// <param name="Skipped">How many the catalog already had.</param>
/// <param name="What">The changed ones in words ("3 links").</param>
/// <param name="Verb">"Added", "Moved", "Assigned".</param>
public sealed record AssignOutcome(int Changed, int Skipped, string What, string Verb, Func<Task>? Undo);

public sealed record AssignHeader(string Title);

public sealed record AssignCreateRow(string Text);

/// <summary>A catalog or playlist in the assign strip.</summary>
public sealed partial class AssignTargetVM : ObservableObject
{
    public CatalogCard Card { get; }
    public AssignTargetVM(CatalogCard card) { Card = card; Fallback = ThemeManager.FallbackGradient(card.Id); }

    public long Id => Card.Id;
    public string Name => Card.Name;
    public string Kind => Card.Kind;
    public string? Cover => Card.CoverPath ?? Card.Thumbs.FirstOrDefault();
    public Brush Fallback { get; }
    public string Initials => ShellVM.Initials(Card.Name);
    public string Meta
    {
        get
        {
            var count = LinkActions.Count(Card.ItemCount, "clip", "clips");
            return Card.CategoryName is { Length: > 0 } c ? $"{c} · {count}" : count;
        }
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(HasState))] private int _inCount;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(HasState))] private bool _allIn;
    [ObservableProperty] private bool _isTop;
    [ObservableProperty] private bool _isDropTarget;

    public bool HasState => InCount > 0;
    public string StateText => AllIn ? "In it" : InCount > 0 ? $"{InCount} in it" : "";

    public void SetState(int inCount, int selected)
    {
        InCount = inCount;
        AllIn = selected > 0 && inCount >= selected;
    }

    public void Bump(int clips)
    {
        Card.ItemCount += clips;
        OnPropertyChanged(nameof(Meta));
    }
}

/// <summary>
/// The strip on the right of the Dump, Web links and Gallery pages: the profile's catalogs (and playlists) to file the
/// page's selection into. Search finds or creates; recent targets stay on top; a check shows where the selection already is.
/// </summary>
public sealed partial class AssignPanelVM : ObservableObject
{
    private const int RecentMax = 6;
    private readonly IAssignHost _host;
    private List<AssignTargetVM> _all = [];
    private List<long> _recent = [];
    private bool _loading;

    public AssignPanelVM(IAssignHost host)
    {
        _host = host;
        host.AssignSelectionChanged += (_, _) => OnSelection();
        _loading = true;
        _sort = Prefs.Pick("assign.sort", "recent", "recent", "name", "items", "newest");
        _covers = Prefs.Flag("assign.covers", true);
        _kind = host.CatalogsOnly ? "catalog" : Prefs.Pick("assign.kind", "catalog", "catalog", "playlist");
        _recent = Json.Read<List<long>>(Prefs.Get("assign.recent")) ?? [];
        _loading = false;
    }

    public IAssignHost Host => _host;
    public bool CatalogsOnly => _host.CatalogsOnly;
    public ObservableCollection<object> Rows { get; } = [];
    public ObservableCollection<KeyValuePair<long, string>> CategoryChoices { get; } = [];

    public static readonly (string Value, string Label)[] SortOptions =
        [("recent", "Recently updated"), ("name", "Name A–Z"), ("items", "Most clips"), ("newest", "Newest")];
    public IEnumerable<KeyValuePair<string, string>> SortChoices => SortOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));

    [ObservableProperty] private string _search = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsCatalogs), nameof(ShowCategory))] private string _kind;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SortLabel))] private string _sort;
    [ObservableProperty] private long _categoryId;
    [ObservableProperty] private bool _covers;
    [ObservableProperty] private int _selectionCount;
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private int _catalogCount;
    [ObservableProperty] private int _playlistCount;

    public bool IsCatalogs => Kind == "catalog";
    public string SortLabel => "Sorted: " + SortOptions.FirstOrDefault(o => o.Value == Sort).Label?.ToLowerInvariant();
    public bool ShowCategory => IsCatalogs && CategoryChoices.Count > 2;
    public AssignTargetVM? Top { get; private set; }

    /// <summary>Asks the view to put the cursor in the search box.</summary>
    public event EventHandler? FocusSearchRequested;
    public void FocusSearch() => FocusSearchRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The strip's close button: the page hides it.</summary>
    public event EventHandler? HideRequested;
    public void Hide() => HideRequested?.Invoke(this, EventArgs.Empty);

    private static Library Lib => App.Lib;
    private static ShellVM Shell => ShellVM.Instance;
    private static long ProfileId => Shell.Profile?.Id ?? 0;

    public async Task LoadAsync()
    {
        var pid = ProfileId;
        var (cats, pls, categories) = await Task.Run(() =>
            (Lib.Catalogs.Cards(pid), _host.CatalogsOnly ? [] : Lib.Catalogs.Cards(pid, "playlist"), Lib.Categories.ForProfile(pid)));
        _all = cats.Concat(pls).Select(c => new AssignTargetVM(c)).ToList();
        CatalogCount = cats.Count;
        PlaylistCount = pls.Count;
        _loading = true;
        CategoryChoices.Clear();
        CategoryChoices.Add(new(0, "All categories"));
        foreach (var g in categories) CategoryChoices.Add(new(g.Id, g.Name));
        if (cats.Any(c => c.CategoryId is null) && categories.Count > 0) CategoryChoices.Add(new(-1, "No category"));
        if (CategoryChoices.All(c => c.Key != CategoryId)) CategoryId = 0;
        _loading = false;
        OnPropertyChanged(nameof(CategoryId)); // the box lost its pick while its list was refilled
        OnPropertyChanged(nameof(ShowCategory));
        _recent.RemoveAll(id => _all.All(t => t.Id != id));
        OnSelection();
    }

    partial void OnSearchChanged(string value) => Apply();
    partial void OnKindChanged(string value) { if (!_loading) { Prefs.Set("assign.kind", value); Apply(); } }
    partial void OnSortChanged(string value) { if (!_loading) { Prefs.Set("assign.sort", value); Apply(); } }
    partial void OnCategoryIdChanged(long value) { if (!_loading) Apply(); }
    partial void OnCoversChanged(bool value) { if (!_loading) Prefs.Set("assign.covers", value); }

    /// <summary>The page's selection changed: update the hint and every target's check.</summary>
    public void OnSelection()
    {
        var n = _host.AssignCount;
        SelectionCount = n;
        var m = n > 0 ? _host.Membership() : [];
        foreach (var t in _all) t.SetState(m.GetValueOrDefault(t.Id), n);
        Hint = n == 0
            ? _host.CatalogsOnly ? "Select images, then pick their catalog." : "Select links or files, then pick where they go."
            : $"Add {_host.AssignNoun} to…";
        if (n > 0 && _host.CatalogsOnly) Hint = $"Put {_host.AssignNoun} in…";
        Apply();
    }

    private void Apply()
    {
        if (_loading) return;
        var s = Search.Trim();
        IEnumerable<AssignTargetVM> q = _all.Where(t => t.Kind == (_host.CatalogsOnly ? "catalog" : Kind));
        if (IsCatalogs && CategoryId != 0) q = CategoryId == -1 ? q.Where(t => t.Card.CategoryId is null) : q.Where(t => t.Card.CategoryId == CategoryId);
        List<AssignTargetVM> list;
        if (s.Length > 0)
        {
            // Names that start with the text first, then names that contain it.
            list = q.Where(t => t.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(t => t.Name.StartsWith(s, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
                .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        else
        {
            list = (Sort switch
            {
                "name" => q.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
                "items" => q.OrderByDescending(t => t.Card.ItemCount).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
                "newest" => q.OrderByDescending(t => t.Id),
                _ => q.OrderByDescending(t => t.Card.UpdatedAt ?? ""),
            }).ToList();
        }

        var rows = new List<object>();
        var noun = IsCatalogs ? "catalogs" : "playlists";
        if (s.Length == 0)
        {
            var recent = _recent.Select(id => list.FirstOrDefault(t => t.Id == id)).OfType<AssignTargetVM>().Take(RecentMax).ToList();
            if (recent.Count > 0)
            {
                rows.Add(new AssignHeader("Recent"));
                rows.AddRange(recent);
                rows.Add(new AssignHeader($"All {noun}"));
            }
        }
        rows.AddRange(list);
        if (s.Length > 0 && !list.Any(t => t.Name.Equals(s, StringComparison.CurrentCultureIgnoreCase)))
        {
            var what = _host.CatalogsOnly || IsCatalogs ? "catalog" : "playlist";
            rows.Add(new AssignCreateRow(SelectionCount > 0 ? $"Create {what} “{s}” and add {_host.AssignNoun}" : $"Create {what} “{s}”"));
        }
        if (list.Count == 0 && s.Length == 0) rows.Add(new AssignHeader(IsCatalogs ? "No catalogs here yet" : "No playlists yet"));

        foreach (var t in _all) t.IsTop = false;
        Top = s.Length > 0 ? list.FirstOrDefault() : null;
        if (Top is not null) Top.IsTop = true;
        Sync(rows);
    }

    private void Sync(List<object> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (i < Rows.Count)
            {
                if (!Equals(Rows[i], rows[i])) Rows[i] = rows[i];
            }
            else Rows.Add(rows[i]);
        }
        while (Rows.Count > rows.Count) Rows.RemoveAt(Rows.Count - 1);
    }

    /// <summary>Up/Down in the search box: move the Enter target through the matches.</summary>
    public void MoveTop(int delta)
    {
        var targets = Rows.OfType<AssignTargetVM>().Distinct().ToList();
        if (targets.Count == 0) return;
        var i = Top is null ? -1 : targets.IndexOf(Top);
        var next = targets[Math.Clamp(i + delta, 0, targets.Count - 1)];
        if (Top is not null) Top.IsTop = false;
        Top = next;
        next.IsTop = true;
    }

    /// <summary>Enter in the search box: file into the highlighted match, or create the typed name.</summary>
    [RelayCommand]
    private async Task Enter()
    {
        if (Top is { } t) await Assign(t);
        else if (Search.Trim().Length > 0) await Create();
    }

    public async Task Assign(AssignTargetVM t)
    {
        if (Busy) return;
        if (_host.AssignCount == 0) { Shell.Toast(Hint); return; }
        if (t.AllIn) { Shell.Toast($"Already in “{t.Name}”"); return; }
        Busy = true;
        try
        {
            var r = await _host.AssignAsync(new CatalogRef(t.Id, t.Name));
            Remember(t.Id);
            if (!_host.CatalogsOnly) t.Bump(r.Changed);
            if (r.Changed == 0) Shell.Toast($"Already in “{t.Name}”");
            else
            {
                var skipped = r.Skipped > 0 ? $" ({r.Skipped:N0} already there)" : "";
                Shell.Toast($"{r.Verb} {r.What} to “{t.Name}”{skipped}", "ok", r.Undo is null ? null : "Undo", r.Undo is null ? null : async () =>
                {
                    await r.Undo();
                    if (!_host.CatalogsOnly) t.Bump(-r.Changed);
                    OnSelection();
                });
            }
            if (Search.Length > 0) Search = "";
            OnSelection();
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not add: {e.Message}", "error");
        }
        finally { Busy = false; }
    }

    /// <summary>Create a catalog (or playlist) named like the search text, then file the selection into it.</summary>
    [RelayCommand]
    private async Task Create()
    {
        var name = Search.Trim();
        if (name.Length == 0) { FocusSearch(); return; }
        var kind = _host.CatalogsOnly ? "catalog" : Kind;
        long id;
        try { id = Lib.Catalogs.Create(ProfileId, name, kind, kind == "catalog" && CategoryId > 0 ? CategoryId : null); }
        catch (DuplicateNameException e) { Shell.Toast(e.Message, "error"); return; }
        Search = "";
        await LoadAsync();
        var created = _all.FirstOrDefault(x => x.Id == id);
        if (created is null) return;
        if (_host.AssignCount > 0) await Assign(created);
        else
        {
            Remember(id);
            Apply();
            Shell.Toast($"Created “{name}”", "ok");
        }
    }

    private void Remember(long id)
    {
        _recent.Remove(id);
        _recent.Insert(0, id);
        if (_recent.Count > RecentMax) _recent.RemoveRange(RecentMax, _recent.Count - RecentMax);
        Prefs.Set("assign.recent", Json.Write(_recent));
    }

    public void Open(AssignTargetVM t) => Shell.Go(new CatalogVM(t.Id));
}
