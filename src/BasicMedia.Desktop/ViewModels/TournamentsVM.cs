using System.Collections.ObjectModel;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>A tournament's clip: the clip as it is now, or the name saved at the start when it was removed since.</summary>
public sealed class EntrantVM(TournamentEntrant entrant)
{
    public TournamentEntrant Entrant { get; } = entrant;
    public ClipVM? Clip { get; } = entrant.Clip is { } c ? new ClipVM(c) : null;
    public long Id => Entrant.Id;
    public string Title => Clip?.Title ?? Entrant.Name ?? "Removed clip";
    public string CatalogName => Clip?.CatalogName ?? Entrant.CatalogName ?? "";
    public long? CatalogId => Clip?.Clip.CatalogId ?? Entrant.CatalogId;
    public string SeedText => $"#{Entrant.Seed}";
    public string RecordText => $"{Entrant.Wins}–{Entrant.Losses}";
    public string RecordTip => $"{LinkActions.Count(Entrant.Wins, "win", "wins")} and {LinkActions.Count(Entrant.Losses, "loss", "losses")} in this tournament";
    public int Placement => Entrant.Placement ?? 0;
    public bool IsChampion => Placement == 1;
    public bool IsPodium => Placement is >= 1 and <= 3;
    public bool IsRemoved => Clip is null;
}

/// <summary>One side of the match being played: 1 on the left (keys 1 and ←), 2 on the right (2 and →).</summary>
public sealed partial class ContenderVM(EntrantVM entrant, int number) : ObservableObject
{
    public EntrantVM Entrant { get; } = entrant;
    public ClipVM? Clip => Entrant.Clip;
    public int Number { get; } = number;
    /// <summary>Playing in its card (In the cards).</summary>
    [ObservableProperty] private bool _isPlaying;
}

/// <summary>A match in the bracket picture.</summary>
public sealed class BracketBoxVM
{
    public required TournamentMatch Match { get; init; }
    public EntrantVM? A { get; init; }
    public EntrantVM? B { get; init; }
    public bool IsCurrent { get; init; }
    public bool IsReady => Match.IsReady;
    public bool IsDone => Match.Status == "done";
    public bool IsWaiting => !IsReady && !IsDone;
    public string AName => A?.Title ?? "To be decided";
    public string BName => B?.Title ?? "To be decided";
    public string ASeed => A is null ? "" : A.Entrant.Seed.ToString();
    public string BSeed => B is null ? "" : B.Entrant.Seed.ToString();
    public bool AWon => IsDone && A is not null && Match.WinnerEntrantId == A.Id;
    public bool BWon => IsDone && B is not null && Match.WinnerEntrantId == B.Id;
    public bool ALost => IsDone && !AWon;
    public bool BLost => IsDone && !BWon;
    public bool AUnknown => A is null;
    public bool BUnknown => B is null;
    public string Tip => IsReady ? "Play this match"
        : IsDone ? $"{(AWon ? A?.Title : B?.Title)} won"
        : "Waits for an earlier result";
}

/// <summary>A column of the bracket: its matches spread over the section's height, so each sits beside the two that feed it.</summary>
public sealed class BracketRoundVM(string title, IReadOnlyList<BracketBoxVM> boxes, double height)
{
    public string Title { get; } = title;
    public IReadOnlyList<BracketBoxVM> Boxes { get; } = boxes;
    public int Rows => Boxes.Count;
    public double Height { get; } = height;
}

/// <summary>The winners bracket, the losers bracket or the grand final.</summary>
public sealed class BracketSectionVM(string title, string kind, IReadOnlyList<BracketRoundVM> rounds)
{
    public string Title { get; } = title;
    /// <summary>"W", "L" or "GF" (picks the accent colour).</summary>
    public string Kind { get; } = kind;
    public IReadOnlyList<BracketRoundVM> Rounds { get; } = rounds;
}

public sealed class ClipStandingVM(TournamentClipStanding standing, int rank)
{
    public TournamentClipStanding Standing { get; } = standing;
    public ClipVM? Clip { get; } = standing.Clip is { } c ? new ClipVM(c) : null;
    public int Rank { get; } = rank;
    public bool IsTop => Rank <= 3;
    public string Title => Clip?.Title ?? Standing.Name ?? "Removed clip";
    public string CatalogName => Clip?.CatalogName ?? Standing.CatalogName ?? "";
    public long? CatalogId => Clip?.Clip.CatalogId ?? Standing.CatalogId;
    public bool HasTitles => Standing.Titles > 0;
    public string TitlesText => Standing.Titles.ToString();
    public string WinRateText => $"{Standing.WinRate}%";
    public string RecordText => $"{Standing.Wins}–{Standing.Losses}" + (Standing.BestPlacement is { } b ? $" · best #{b}" : "");
    public string Tip => $"{LinkActions.Count(Standing.Entered, "tournament", "tournaments")}, {LinkActions.Count(Standing.Titles, "title", "titles")} · click to play";
}

public sealed class CatalogStandingVM(TournamentCatalogStanding standing, int rank)
{
    public TournamentCatalogStanding Standing { get; } = standing;
    public int Rank { get; } = rank;
    public bool IsTop => Rank <= 3;
    public string Name => Standing.Name ?? "Removed catalog";
    public long CatalogId => Standing.CatalogId;
    public bool HasTitles => Standing.Titles > 0;
    public string TitlesText => Standing.Titles.ToString();
    public string WinRateText => $"{Standing.WinRate}%";
    public string RecordText => $"{Standing.Wins}–{Standing.Losses}";
    public string SubText => $"{LinkActions.Count(Standing.Entrants, "clip", "clips")} entered · {LinkActions.Count(Standing.Entered, "tournament", "tournaments")}";
}

public sealed class TournamentRowVM(Tournament t)
{
    public Tournament Tournament { get; } = t;
    public long Id => Tournament.Id;
    public string Name => Tournament.DisplayName;
    public bool IsComplete => Tournament.IsComplete;
    public string Meta => $"{Tournament.Size} clips · {Tournament.ModeText} · {Iso.Ago(Tournament.CreatedAt)}";
    public string StatusText => IsComplete ? Tournament.ChampionName ?? "Finished" : $"{Tournament.MatchesDone} of {Tournament.MatchesTotal} matches";
    public double Progress => Tournament.MatchesTotal == 0 ? 0 : (double)Tournament.MatchesDone / Tournament.MatchesTotal;
}

/// <summary>A catalog to choose for a tournament's pool.</summary>
public sealed partial class CatalogChoiceVM(CatalogCard card, Action changed) : ObservableObject
{
    public long Id => card.Id;
    public string Name => card.Name;
    public string CountText => card.ItemCount.ToString("N0");
    public string? Tip => card.ExcludeFromRankings ? "Left out of All catalogs, but you can choose it here" : null;
    [ObservableProperty] private bool _isChecked;
    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>A bracket size; sizes larger than the pool are off.</summary>
public sealed partial class SizeChoiceVM(int size, TournamentsVM owner) : ObservableObject
{
    public int Size { get; } = size;
    public string Text => Size.ToString();
    [ObservableProperty] private bool _isEnabled = true;

    public bool IsChecked
    {
        get => owner.SizeN == Size;
        set { if (value) owner.Size = Size.ToString(); }
    }

    public void Refresh() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>
/// Bracket tournaments between catalog clips (the container's tournaments): a random draw of 8 to 128 clips from the
/// filtered pool, seeded best-first (rating, then ELO), played one match at a time in direct (single) or double
/// elimination. New sets one up; Play shows the current match, the bracket and, at the end, the results; Standings add
/// up every tournament by clip and by catalog; History resumes or deletes them. Tournament results don't change ELO.
/// </summary>
public sealed partial class TournamentsVM : PageVM, IGridBattle
{
    public override string NavKey => "tournaments";
    public override string Title => "Tournaments";

    public static readonly KeyValuePair<string, string>[] ShotChoices =
        [new("any", "Screenshots: any"), new("has", "Has screenshots"), new("no", "No screenshots")];

    /// <summary>The height a bracket match takes, gap included.</summary>
    public const double BracketSlot = 66;

    private readonly bool _ready;
    private readonly long? _startCatalog;
    private bool _fitting;
    private int _poolSeq;
    private int _openSeq;
    private int? _focusIdx;

    public ObservableCollection<SizeChoiceVM> Sizes { get; } = [];
    public ObservableCollection<CatalogChoiceVM> Catalogs { get; } = [];
    public ObservableCollection<CatalogChoiceVM> VisibleCatalogs { get; } = [];
    public ObservableCollection<KeyValuePair<long, string>> CategoryChoices { get; } = [new(0, "Category: any")];
    public ObservableCollection<KeyValuePair<string, string>> TagChoices { get; } = [new("", "Tag: any")];
    public ObservableCollection<BracketSectionVM> Sections { get; } = [];
    public ObservableCollection<EntrantVM> Placings { get; } = [];
    public ObservableCollection<ClipStandingVM> ClipStandings { get; } = [];
    public ObservableCollection<CatalogStandingVM> CatalogStandings { get; } = [];
    public ObservableCollection<TournamentRowVM> History { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsNew), nameof(IsPlay), nameof(IsStandings), nameof(IsHistory))] private string _tab = "new";

    // ---- New ----
    [ObservableProperty] private string _name = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsChosenScope))] private string _scope = "all";
    [ObservableProperty] private string _catalogSearch = "";
    [ObservableProperty] private long _category;
    [ObservableProperty] private string _minRating = "0";
    [ObservableProperty] private string _watched = "any";
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private string _shots = "any";
    [ObservableProperty] private string _tag = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SizeN))] private string _size;
    [ObservableProperty] private string _mode;
    /// <summary>Clips the filters leave; null while counting.</summary>
    [ObservableProperty] private int? _pool;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanPick))] private bool _busy;

    // ---- Play ----
    /// <summary>The tournament on the Play tab.</summary>
    [ObservableProperty] private TournamentState? _current;
    [ObservableProperty] private TournamentMatch? _currentMatch;
    [ObservableProperty] private ContenderVM? _sideA;
    [ObservableProperty] private ContenderVM? _sideB;
    /// <summary>A click on a card's picture plays the clip right there, in its card; both can play at once.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ThumbTip), nameof(ShowPlayBoth))] private bool _inCard;
    [ObservableProperty] private bool _anyPlaying;
    [ObservableProperty] private EntrantVM? _champion;
    /// <summary>"match" (the match, or the results at the end) or "bracket".</summary>
    [ObservableProperty] private string _sub = "match";

    // ---- Standings ----
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsByClip), nameof(IsByCatalog), nameof(HasStandingsRows))] private string _standingsBy = "clips";
    [ObservableProperty] private string _standingsText = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isLoaded;

    public bool IsNew => Tab == "new";
    public bool IsPlay => Tab == "play";
    public bool IsStandings => Tab == "standings";
    public bool IsHistory => Tab == "history";

    public bool IsChosenScope => Scope == "catalogs";
    public int ChosenCount => Catalogs.Count(c => c.IsChecked);
    public string ChosenText => ChosenCount == 0 ? "Choose one or more catalogs" : $"{LinkActions.Count(ChosenCount, "catalog", "catalogs")} chosen";
    public bool HasCategories => CategoryChoices.Count > 1;
    public bool HasTags => TagChoices.Count > 1;
    public int SizeN => int.TryParse(Size, out var n) ? n : 16;
    public int MaxSize => TournamentRepo.Sizes.Where(s => s <= (Pool ?? 0)).DefaultIfEmpty(0).Max();
    public string PoolText => Pool is not { } p ? "Counting…"
        : p == 0 ? "No clips match"
        : $"{LinkActions.Count(p, "clip", "clips")} match" + (MaxSize > 0 ? $" · up to {MaxSize} can enter" : "");
    public string SizeWarning => Pool is not { } n || n >= SizeN ? ""
        : MaxSize > 0 ? $"Not enough clips for {SizeN}: the largest bracket is {MaxSize}."
        : $"A tournament needs at least {TournamentRepo.Sizes[0]} clips: loosen the filters.";
    public bool CanStart => !Busy && Pool is { } p && p >= SizeN;

    public bool HasTournament => Current is not null;
    public bool IsComplete => Current?.Tournament.IsComplete == true;
    public bool IsMatchSub => Sub == "match";
    public bool IsBracketSub => Sub == "bracket";
    public bool ShowMatch => HasTournament && !IsComplete && IsMatchSub && SideA is not null;
    public string ThumbTip => InCard
        ? "Play it here, in its card (both can play at once) · Ctrl+click: add it to the player's queue"
        : "Watch it in the player · Ctrl+click: add it to the player's queue";
    public bool ShowPlayBoth => InCard && SideA is not null;
    /// <summary>The match's clips, in order: the run "open in the player" queues from a card.</summary>
    public IReadOnlyList<ClipVM> MatchClips => new[] { SideA?.Clip, SideB?.Clip }.OfType<ClipVM>().ToList();
    public bool ShowResults => HasTournament && IsComplete && IsMatchSub;
    public bool ShowBracket => HasTournament && IsBracketSub;
    public string MatchSubLabel => IsComplete ? "Results" : "Match";
    public bool CanPick => !Busy;
    public string PlayTitle => Current?.Tournament.DisplayName ?? "";
    public string PlayMeta => Current is not { } st ? ""
        : $"{st.Tournament.Size} clips · {st.Tournament.ModeText} · started {Iso.Ago(st.Tournament.CreatedAt)}";
    public int Done => Current?.Done ?? 0;
    public int Total => Current?.Total ?? 0;
    public string ProgressText => $"{Done} of {LinkActions.Count(Total, "match", "matches")} played";
    public int ReadyCount => Current?.Ready().Count ?? 0;
    public bool CanNextMatch => ReadyCount > 1;
    public string ReadyText => ReadyCount switch
    {
        <= 1 => "The next match is ready after this one",
        2 => "1 more match is ready",
        var n => $"{n - 1} more matches are ready",
    };
    public string MatchLabel => CurrentMatch is not { } m || Current is not { } st ? ""
        : m.Bracket switch
        {
            "GF" => m.Round == 1 ? "Grand final" : "Grand final reset: both have lost once",
            "L" => m.Round == LastRound(st, "L") ? "Losers final" : $"Losers bracket · round {m.Round}",
            _ when st.Tournament.IsDouble => m.Round == LastRound(st, "W") ? "Winners final" : $"Winners bracket · {RoundName(st, "W", m.Round)}",
            _ => RoundName(st, "W", m.Round),
        };
    public bool HasPlacings => Placings.Count > 0;

    public bool IsByClip => StandingsBy == "clips";
    public bool IsByCatalog => StandingsBy == "catalogs";
    public bool HasStandingsRows => IsByClip ? ClipStandings.Count > 0 : CatalogStandings.Count > 0;
    public bool HasHistory => History.Count > 0;

    /// <param name="catalogId">Set up a tournament of this catalog's clips.</param>
    public TournamentsVM(long? catalogId = null)
    {
        _startCatalog = catalogId;
        _size = Prefs.Pick("tourn.size", "16", "8", "16", "32", "64", "128");
        _mode = Prefs.Pick("tourn.mode", "single", "single", "double");
        _inCard = Prefs.Flag("tourn.incard", false);
        foreach (var s in TournamentRepo.Sizes) Sizes.Add(new SizeChoiceVM(s, this));
        _ready = true;
    }

    /// <summary>Leaving the page stops the clips playing in their cards (Back doesn't start them again).</summary>
    public override void Deactivate() => StopAll();

    partial void OnInCardChanged(bool value)
    {
        if (!_ready) return;
        Prefs.Set("tourn.incard", value);
        if (!value) StopAll();
    }

    /// <summary>Both clips play in their cards; side 1 is heard (the last one started is).</summary>
    [RelayCommand]
    public void PlayBothHere()
    {
        if (SideB is { Clip: not null } b) b.IsPlaying = true;
        if (SideA is { Clip: not null } a) a.IsPlaying = true;
    }

    [RelayCommand]
    public void StopAll()
    {
        if (SideA is { } a) a.IsPlaying = false;
        if (SideB is { } b) b.IsPlaying = false;
    }

    // a side that goes (a pick, another match) stops playing before its card shows the next clip
    partial void OnSideAChanged(ContenderVM? oldValue, ContenderVM? newValue) => SideChanged(oldValue, newValue);
    partial void OnSideBChanged(ContenderVM? oldValue, ContenderVM? newValue) => SideChanged(oldValue, newValue);

    private void SideChanged(ContenderVM? oldValue, ContenderVM? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnSidePlaying;
            oldValue.IsPlaying = false;
        }
        if (newValue is not null) newValue.PropertyChanged += OnSidePlaying;
        AnyPlaying = SideA?.IsPlaying == true || SideB?.IsPlaying == true;
        OnPropertyChanged(nameof(MatchClips));
        OnPropertyChanged(nameof(ShowPlayBoth));
    }

    private void OnSidePlaying(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContenderVM.IsPlaying)) AnyPlaying = SideA?.IsPlaying == true || SideB?.IsPlaying == true;
    }

    public override async Task ActivateAsync()
    {
        var pid = ProfileId;
        var (cards, categories, tags, history) = await Task.Run(() =>
            (Lib.Catalogs.Cards(pid), Lib.Categories.ForProfile(pid), Lib.Tournaments.ClipTags(pid), Lib.Tournaments.History(pid)));
        Catalogs.Clear();
        foreach (var c in cards.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            Catalogs.Add(new CatalogChoiceVM(c, OnChosen) { IsChecked = c.Id == _startCatalog });
        FilterCatalogs();
        CategoryChoices.Clear();
        CategoryChoices.Add(new(0, "Category: any"));
        foreach (var c in categories.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)) CategoryChoices.Add(new(c.Id, c.Name));
        TagChoices.Clear();
        TagChoices.Add(new("", "Tag: any"));
        foreach (var t in tags) TagChoices.Add(new(t, t));
        OnPropertyChanged(nameof(Category)); // the lists were rebuilt under the ComboBoxes
        OnPropertyChanged(nameof(Tag));
        OnPropertyChanged(nameof(HasCategories));
        OnPropertyChanged(nameof(HasTags));
        FillHistory(history);

        if (_startCatalog is not null)
        {
            Scope = "catalogs";
            Tab = "new";
        }
        else if (history.FirstOrDefault(t => !t.IsComplete) is { } active) await OpenAsync(active.Id);
        else Tab = "new";
        IsLoaded = true;
        NotifySetup();
        await CountPool();
        if (Pool is { } p && p < SizeN && MaxSize > 0)
        {
            // e.g. opened from a small catalog: start at the largest bracket it fills, without changing the saved size
            _fitting = true;
            Size = MaxSize.ToString();
            _fitting = false;
        }
    }

    partial void OnTabChanged(string value)
    {
        if (!_ready || !IsLoaded) return;
        if (value == "standings") _ = LoadStandings();
        if (value == "history") _ = LoadHistory();
    }

    partial void OnSizeChanged(string value)
    {
        if (!_ready) return;
        if (!_fitting) Prefs.Set("tourn.size", value);
        foreach (var s in Sizes) s.Refresh();
        NotifySetup();
    }

    partial void OnModeChanged(string value)
    {
        if (_ready) Prefs.Set("tourn.mode", value);
    }

    partial void OnScopeChanged(string value) => Recount();
    partial void OnCategoryChanged(long value) => Recount();
    partial void OnMinRatingChanged(string value) => Recount();
    partial void OnWatchedChanged(string value) => Recount();
    partial void OnFavoritesOnlyChanged(bool value) => Recount();
    partial void OnShotsChanged(string value) => Recount();
    partial void OnTagChanged(string value) => Recount();
    partial void OnCatalogSearchChanged(string value) => FilterCatalogs();
    partial void OnSubChanged(string value) => NotifyPlay();
    partial void OnPoolChanged(int? value) => NotifySetup();

    // ---- New --------------------------------------------------------------------------------------------------

    private void OnChosen()
    {
        NotifySetup();
        Recount();
    }

    private void FilterCatalogs()
    {
        var q = CatalogSearch.Trim();
        VisibleCatalogs.Clear();
        foreach (var c in Catalogs)
            if (q.Length == 0 || c.IsChecked || c.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)) VisibleCatalogs.Add(c);
    }

    [RelayCommand]
    private void ClearChosen()
    {
        foreach (var c in Catalogs.Where(c => c.IsChecked).ToList()) c.IsChecked = false;
        FilterCatalogs();
    }

    private TournamentFilter Filter() => new(
        Scope, Catalogs.Where(c => c.IsChecked).Select(c => c.Id).ToArray(), Category > 0 ? Category : null,
        int.TryParse(MinRating, out var r) ? r : 0, Watched, FavoritesOnly, Shots, Tag is { Length: > 0 } t ? t : null);

    private void Recount()
    {
        if (_ready && IsLoaded) _ = CountPool();
    }

    /// <summary>Count the pool (after a short pause, so a burst of changes counts once).</summary>
    private async Task CountPool()
    {
        var seq = ++_poolSeq;
        Pool = null;
        await Task.Delay(150);
        if (seq != _poolSeq) return;
        var (pid, f) = (ProfileId, Filter());
        var n = await Task.Run(() => Lib.Tournaments.PoolCount(pid, f));
        if (seq != _poolSeq) return;
        foreach (var s in Sizes) s.IsEnabled = s.Size <= n;
        Pool = n;
    }

    private void NotifySetup()
    {
        foreach (var p in new[] { nameof(ChosenCount), nameof(ChosenText), nameof(MaxSize), nameof(PoolText), nameof(SizeWarning), nameof(CanStart) })
            OnPropertyChanged(p);
    }

    [RelayCommand]
    private async Task Start()
    {
        if (!CanStart) return;
        Busy = true;
        try
        {
            var (pid, name, size, mode, f) = (ProfileId, Name, SizeN, Mode, Filter());
            var id = await Task.Run(() => Lib.Tournaments.Create(pid, name, size, mode, f));
            Name = "";
            await OpenAsync(id);
            _ = LoadHistory();
            Shell.Toast($"The tournament is on: {size} clips, {(mode == "double" ? "double" : "direct")} elimination", "ok");
        }
        catch (TournamentException e)
        {
            Shell.Toast(e.Message, "error");
            await CountPool();
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not start the tournament: {e.Message}", "error");
        }
        finally { Busy = false; }
    }

    // ---- Play -------------------------------------------------------------------------------------------------

    /// <summary>Show a tournament on the Play tab.</summary>
    public async Task OpenAsync(long id)
    {
        var seq = ++_openSeq;
        var state = await Task.Run(() => Lib.Tournaments.Load(id));
        if (seq != _openSeq) return;
        _focusIdx = null;
        Current = state;
        Sub = "match";
        Rebuild();
        Tab = state is null ? "history" : "play";
    }

    /// <summary>The current match (the chosen one while it is ready, else the first ready), the bracket and the results.</summary>
    private void Rebuild()
    {
        Sections.Clear();
        Placings.Clear();
        SideA = SideB = null;
        CurrentMatch = null;
        Champion = null;
        if (Current is not { } st)
        {
            NotifyPlay();
            BattleChanged?.Invoke(); // no match: Side by side stops picking
            return;
        }
        var entrants = st.Entrants.ToDictionary(e => e.Id, e => new EntrantVM(e));
        EntrantVM? E(long? id) => id is { } x && entrants.TryGetValue(x, out var e) ? e : null;

        var ready = st.Ready();
        var match = ready.FirstOrDefault(m => m.Idx == _focusIdx) ?? ready.FirstOrDefault();
        _focusIdx = match?.Idx;
        CurrentMatch = match;
        if (match is not null && E(match.AEntrantId) is { } a && E(match.BEntrantId) is { } b)
        {
            SideA = new ContenderVM(a, 1);
            SideB = new ContenderVM(b, 2);
        }

        foreach (var (kind, title) in new[] { ("W", st.Tournament.IsDouble ? "Winners bracket" : "Bracket"), ("L", "Losers bracket"), ("GF", "Grand final") })
        {
            var rounds = st.Matches.Where(m => m.Bracket == kind && m.Status != "void").GroupBy(m => m.Round).OrderBy(g => g.Key).ToList();
            if (rounds.Count == 0) continue;
            var tallest = rounds.Max(g => g.Count());
            Sections.Add(new BracketSectionVM(title, kind, rounds.Select(g => new BracketRoundVM(
                kind == "GF" ? g.Key == 1 ? "Grand final" : "Reset" : RoundName(st, kind, g.Key),
                g.OrderBy(m => m.Slot).ThenBy(m => m.Idx)
                    .Select(m => new BracketBoxVM { Match = m, A = E(m.AEntrantId), B = E(m.BEntrantId), IsCurrent = m.Idx == match?.Idx }).ToList(),
                tallest * BracketSlot)).ToList()));
        }

        if (st.Tournament.IsComplete)
        {
            foreach (var e in entrants.Values.OrderBy(e => e.Placement == 0 ? int.MaxValue : e.Placement).ThenBy(e => e.Entrant.Seed)) Placings.Add(e);
            Champion = Placings.FirstOrDefault(e => e.IsChampion);
        }
        NotifyPlay();
        BattleChanged?.Invoke(); // Side by side shows this match now
    }

    private static int LastRound(TournamentState st, string bracket) =>
        st.Matches.Where(m => m.Bracket == bracket).Select(m => m.Round).DefaultIfEmpty(0).Max();

    private static string RoundName(TournamentState st, string bracket, int round)
    {
        var last = LastRound(st, bracket);
        if (bracket == "L") return round == last ? "Losers final" : $"Round {round}";
        return (last - round) switch
        {
            0 => st.Tournament.IsDouble ? "Winners final" : "Final",
            1 => "Semi-finals",
            2 => "Quarter-finals",
            _ => $"Round {round}",
        };
    }

    private void NotifyPlay()
    {
        foreach (var p in new[]
                 {
                     nameof(HasTournament), nameof(IsComplete), nameof(IsMatchSub), nameof(IsBracketSub), nameof(ShowMatch), nameof(ShowResults),
                     nameof(ShowBracket), nameof(MatchSubLabel), nameof(PlayTitle), nameof(PlayMeta), nameof(Done), nameof(Total), nameof(ProgressText),
                     nameof(ReadyCount), nameof(CanNextMatch), nameof(ReadyText), nameof(MatchLabel), nameof(HasPlacings),
                 })
            OnPropertyChanged(p);
    }

    /// <summary><paramref name="side"/> wins the current match.</summary>
    public async Task Pick(ContenderVM side)
    {
        if (Busy || Current is not { } st || CurrentMatch is not { } m || (side != SideA && side != SideB)) return;
        Busy = true;
        try
        {
            var (tid, idx, winner) = (st.Tournament.Id, m.Idx, side.Entrant.Id);
            var state = await Task.Run(() =>
            {
                Lib.Tournaments.Report(tid, idx, winner);
                return Lib.Tournaments.Load(tid);
            });
            _focusIdx = null;
            Current = state;
            Rebuild();
            if (state?.Tournament.IsComplete == true)
            {
                Sub = "match";
                Shell.Toast($"{Champion?.Title ?? "The champion"} wins the tournament", "ok");
                _ = LoadHistory();
            }
        }
        catch (TournamentException e)
        {
            Shell.Toast(e.Message, "error");
            await OpenAsync(st.Tournament.Id);
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not save the result: {e.Message}", "error");
        }
        finally { Busy = false; }
    }

    public void PickNumber(int number)
    {
        if (IsPlay && ShowMatch && (number == 1 ? SideA : number == 2 ? SideB : null) is { } side) _ = Pick(side);
    }

    /// <summary>Play another ready match first.</summary>
    [RelayCommand]
    private void NextMatch()
    {
        if (Current is not { } st || st.Ready() is not { Count: > 1 } ready) return;
        var i = ready.FindIndex(m => m.Idx == _focusIdx);
        _focusIdx = ready[(i + 1) % ready.Count].Idx;
        Rebuild();
    }

    /// <summary>A ready match was clicked in the bracket: play it.</summary>
    public void FocusMatch(BracketBoxVM box)
    {
        if (!box.IsReady) return;
        _focusIdx = box.Match.Idx;
        Sub = "match";
        Rebuild();
    }

    /// <summary>Watch a contender in the player, with the other one next in its queue.</summary>
    /// <summary>Both clips of the match at once, side by side.</summary>
    public void WatchTogether()
    {
        if (MatchClips.Count == 0) return;
        StopAll(); // the grid plays them now
        GridWindow.OpenBattle(this); // each tile with a Wins button; the window follows the next matches
    }

    // ---- side by side (GridWindow) ----

    public event Action? BattleChanged;
    IReadOnlyList<ClipVM> IGridBattle.BattleClips => MatchClips;
    string IGridBattle.BattleTitle => MatchLabel.Length > 0 ? $"Play together · {MatchLabel}" : "Play together";
    string IGridBattle.BattlePrompt => $"Pick the winner on its tile · {ProgressText}";
    string IGridBattle.BattlePickLabel => "Wins";
    string IGridBattle.BattlePickTip => "This clip wins the match";
    string? IGridBattle.BattleSkipLabel => CanNextMatch ? "Another match" : null;
    string IGridBattle.BattleOverText => IsComplete ? $"{Champion?.Title ?? "The champion"} wins the tournament" : "No match is ready";

    async Task IGridBattle.BattlePickAsync(ClipVM clip)
    {
        var side = ReferenceEquals(SideA?.Clip, clip) ? SideA : ReferenceEquals(SideB?.Clip, clip) ? SideB : null;
        if (side is not null) await Pick(side);
        else BattleChanged?.Invoke(); // another match is on the page now: the window shows it
    }

    void IGridBattle.BattleSkip() => NextMatchCommand.Execute(null);

    public void Watch(ContenderVM side)
    {
        if (side.Clip is not { } clip)
        {
            Shell.Toast("This clip was removed from its catalog", "info");
            return;
        }
        var queue = new[] { SideA?.Clip, SideB?.Clip }.OfType<ClipVM>().ToList();
        StopAll(); // the player plays it now
        PlayerWindow.Play(queue, Math.Max(0, queue.IndexOf(clip)), null);
    }

    public void Play(ClipVM? clip)
    {
        if (clip is null) Shell.Toast("This clip was removed from its catalog", "info");
        else PlayerWindow.Play([clip], 0, null);
    }

    /// <summary>The results in order: the champion first.</summary>
    [RelayCommand]
    private void PlayResults()
    {
        var queue = Placings.Select(e => e.Clip).OfType<ClipVM>().ToList();
        if (queue.Count > 0) PlayerWindow.Play(queue, 0, null);
    }

    public void Rate(ClipVM clip, int value)
    {
        clip.Rating = value;
        Lib.Clips.Patch(clip.Id, new ClipPatch { Rating = value });
    }

    public void SetFavorite(ClipVM clip, bool value)
    {
        clip.Favorite = value;
        Lib.Clips.Patch(clip.Id, new ClipPatch { Favorite = value });
    }

    public void SetWatched(ClipVM clip, bool value)
    {
        clip.Watched = value;
        Lib.Clips.Patch(clip.Id, new ClipPatch { Watched = value });
    }

    public void OpenCatalog(long? catalogId)
    {
        if (catalogId is { } id && Catalogs.Any(c => c.Id == id)) Shell.Go(new CatalogVM(id));
        else Shell.Toast("That catalog is gone", "info");
    }

    // ---- Standings and History --------------------------------------------------------------------------------

    public async Task LoadStandings()
    {
        var pid = ProfileId;
        var s = await Task.Run(() => Lib.Tournaments.Standings(pid));
        ClipStandings.Clear();
        CatalogStandings.Clear();
        for (var i = 0; i < s.Clips.Count; i++) ClipStandings.Add(new ClipStandingVM(s.Clips[i], i + 1));
        for (var i = 0; i < s.Catalogs.Count; i++) CatalogStandings.Add(new CatalogStandingVM(s.Catalogs[i], i + 1));
        StandingsText = s.Total == 0 ? "No tournaments yet" : $"{s.Complete} of {LinkActions.Count(s.Total, "tournament", "tournaments")} finished";
        OnPropertyChanged(nameof(HasStandingsRows));
    }

    public async Task LoadHistory()
    {
        var pid = ProfileId;
        FillHistory(await Task.Run(() => Lib.Tournaments.History(pid)));
    }

    private void FillHistory(List<Tournament> list)
    {
        History.Clear();
        foreach (var t in list) History.Add(new TournamentRowVM(t));
        var open = list.Count(t => !t.IsComplete);
        Summary = list.Count == 0 ? "Bracket tournaments between your clips: a ranking of their own, apart from ELO"
            : $"{LinkActions.Count(list.Count, "tournament", "tournaments")}" + (open > 0 ? $" · {open} in progress" : "");
        OnPropertyChanged(nameof(HasHistory));
    }

    public async Task Delete(TournamentRowVM row)
    {
        if (!await Dialogs.Confirm("Delete this tournament?",
                $"“{row.Name}”: its bracket and results go, and its matches leave the standings. The clips stay.")) return;
        var id = row.Id;
        try
        {
            await Task.Run(() => Lib.Tournaments.Delete(id));
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not delete it: {e.Message}", "error");
            return;
        }
        if (Current?.Tournament.Id == id)
        {
            Current = null;
            Rebuild();
        }
        await LoadHistory();
        Shell.Toast("Tournament deleted", "info");
    }
}
