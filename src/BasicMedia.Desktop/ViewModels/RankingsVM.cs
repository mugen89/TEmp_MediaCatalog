using System.Collections.ObjectModel;
using BasicMedia.Core.Data;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>One clip of a battle.</summary>
public sealed partial class BattleCardVM(ClipVM clip, int number) : ObservableObject
{
    public ClipVM Clip { get; } = clip;
    /// <summary>1-based: the key that picks it.</summary>
    public int Number { get; } = number;
    /// <summary>Playing in its card (In the cards).</summary>
    [ObservableProperty] private bool _isPlaying;
    public string EloText => $"ELO {Math.Round(Clip.Clip.Elo):0}";
    public string MatchesText => Clip.Clip.EloMatches switch { 0 => "No matches yet", 1 => "1 match", var n => $"{n} matches" };
}

/// <summary>One row of the standings.</summary>
public sealed class StandingVM(ClipVM clip, int rank)
{
    public ClipVM Clip { get; } = clip;
    public int Rank { get; } = rank;
    public bool IsTop => Rank <= 3;
    public string EloText => $"{Math.Round(Clip.Clip.Elo):0}";
    public string MatchesText => Clip.Clip.EloMatches == 1 ? "1 match" : $"{Clip.Clip.EloMatches} matches";
}

/// <summary>
/// ELO battles over the profile's catalog clips (the container's rankings): 2, 4, 6 or 8 clips from different
/// catalogs, the least-played first; the picked clip beats every other one shown. Random mode is the same screen
/// with a plain random draw, and its picks change no score: they are kept for this visit, to play afterwards.
/// One catalog can battle on its own (scope). Standings list the ranked clips, best first.
/// </summary>
public sealed partial class RankingsVM : PageVM, IGridBattle
{
    public override string NavKey => "rankings";
    public override string Title => "Rankings";

    public static readonly KeyValuePair<string, string>[] RatingChoices =
        [new("0", "Rating: any"), new("1", "★ 1+"), new("2", "★ 2+"), new("3", "★ 3+"), new("4", "★ 4+"), new("5", "★ 5")];
    public static readonly KeyValuePair<string, string>[] WatchedChoices = [new("any", "Watched: any"), new("un", "Unwatched"), new("yes", "Watched")];
    public static readonly KeyValuePair<string, string>[] ShotChoices =
        [new("any", "Cover: any"), new("has", "Cover is a screenshot"), new("no", "Cover is not a screenshot")];

    private readonly bool _ready;
    private int _drawSeq;

    public ObservableCollection<KeyValuePair<long, string>> ScopeChoices { get; } = [new(0, "All catalogs")];
    public ObservableCollection<BattleCardVM> Cards { get; } = [];
    public ObservableCollection<StandingVM> Standings { get; } = [];
    /// <summary>Random mode's picks, this visit.</summary>
    public ObservableCollection<ClipVM> Picks { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsBattle), nameof(IsStandings))] private string _tab = "battle";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsRandom), nameof(Prompt), nameof(Counter), nameof(PickLabel), nameof(HasPicks))] private string _mode;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Prompt), nameof(PickLabel))] private string _size;
    [ObservableProperty] private long _scope;
    [ObservableProperty] private string _minRating = "0";
    [ObservableProperty] private string _watched = "any";
    [ObservableProperty] private string _shot = "any";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanPick))] private bool _busy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Counter))] private int _voted;
    [ObservableProperty] private string _stats = "";
    [ObservableProperty] private string _emptyText = "";
    [ObservableProperty] private int _columns = 2;
    [ObservableProperty] private bool _isLoaded;
    /// <summary>A click on a card's picture plays the clip right there, in its card; several can play at once.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ThumbTip), nameof(ShowPlayAll))] private bool _inCard;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowPlayAll))] private bool _anyPlaying;

    public bool IsBattle => Tab == "battle";
    public bool IsStandings => Tab == "standings";
    public bool IsRandom => Mode == "random";
    public bool CanPick => !Busy;
    public bool HasCards => Cards.Count > 0;
    public bool HasStandings => Standings.Count > 0;
    public bool HasPicks => IsRandom && Picks.Count > 0;
    public int BattleSize => int.TryParse(Size, out var n) ? Math.Clamp(n, 2, 8) : 2;
    public string Prompt => IsRandom ? "Random clips: picks don't change the rankings" : BattleSize > 2 ? "Pick the best clip" : "Which is better?";
    public string Counter => IsRandom
        ? Picks.Count == 0 ? "Picks wait below, to play afterwards" : $"{Picks.Count} picked"
        : Voted == 0 ? "The picked clip beats the others shown" : $"{Voted} voted this visit";
    public string PickLabel => IsRandom ? "Pick" : BattleSize > 2 ? "Best" : "Pick";
    public string PicksText => Picks.Count == 1 ? "1 pick" : $"{Picks.Count} picks";
    public string ThumbTip => InCard
        ? "Play it here, in its card (several can play at once) · Ctrl+click: add it to the player's queue"
        : "Watch it in the player · Ctrl+click: add it to the player's queue";
    public bool ShowPlayAll => InCard && HasCards;
    /// <summary>The clips shown, in order: the run "open in the player" queues.</summary>
    public IReadOnlyList<ClipVM> CardClips { get; private set; } = [];

    /// <param name="catalogId">Battle the clips of one catalog.</param>
    public RankingsVM(long? catalogId = null)
    {
        _mode = Prefs.Pick("rank.mode", "ranked", "ranked", "random");
        _size = Prefs.Pick("rank.size", "2", "2", "4", "6", "8");
        _scope = catalogId ?? 0;
        _inCard = Prefs.Flag("rank.incard", false);
        Picks.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasPicks));
            OnPropertyChanged(nameof(PicksText));
            OnPropertyChanged(nameof(Counter));
        };
        _ready = true;
    }

    partial void OnModeChanged(string value)
    {
        if (!_ready) return;
        Prefs.Set("rank.mode", value);
        _ = Draw();
    }

    /// <summary>Leaving the page stops the clips playing in their cards (Back doesn't start them again).</summary>
    public override void Deactivate() => StopAll();

    partial void OnInCardChanged(bool value)
    {
        if (!_ready) return;
        Prefs.Set("rank.incard", value);
        if (!value) StopAll();
    }

    /// <summary>Every card plays in place (the first one heard).</summary>
    [RelayCommand]
    public void PlayAllHere()
    {
        for (var i = Cards.Count - 1; i >= 0; i--) Cards[i].IsPlaying = true; // the last started is heard: start the first one last
    }

    [RelayCommand]
    public void StopAll()
    {
        foreach (var c in Cards) c.IsPlaying = false;
    }

    private void OnCardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BattleCardVM.IsPlaying)) AnyPlaying = Cards.Any(c => c.IsPlaying);
    }

    partial void OnSizeChanged(string value)
    {
        if (!_ready) return;
        Prefs.Set("rank.size", value);
        _ = Draw();
    }

    partial void OnScopeChanged(long value)
    {
        if (!_ready) return;
        _ = Draw();
        _ = LoadStandings();
    }

    partial void OnMinRatingChanged(string value) { if (_ready) _ = Draw(); }
    partial void OnWatchedChanged(string value) { if (_ready) _ = Draw(); }
    partial void OnShotChanged(string value) { if (_ready) _ = Draw(); }

    public override async Task ActivateAsync()
    {
        var pid = ProfileId;
        var cards = await Task.Run(() => Lib.Catalogs.Cards(pid));
        var keep = Scope;
        ScopeChoices.Clear();
        ScopeChoices.Add(new(0, "All catalogs"));
        foreach (var c in cards.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            ScopeChoices.Add(new(c.Id, c.ExcludeFromRankings ? $"{c.Name} (left out of All catalogs)" : c.Name));
        if (ScopeChoices.All(s => s.Key != keep)) Scope = 0;
        OnPropertyChanged(nameof(Scope)); // the list was rebuilt under the ComboBox
        await Task.WhenAll(Draw(), LoadStandings());
        IsLoaded = true;
    }

    private RankFilter Filter => new(int.TryParse(MinRating, out var r) ? r : 0, Watched, Shot);
    private long? ScopeId => Scope > 0 ? Scope : null;

    /// <summary>Draw the next battle.</summary>
    [RelayCommand]
    public async Task Draw()
    {
        var seq = ++_drawSeq;
        var (pid, n, filter, random, scope) = (ProfileId, BattleSize, Filter, IsRandom, ScopeId);
        var clips = await Task.Run(() => Lib.Clips.DrawBattle(pid, n, filter, random, scope));
        if (seq != _drawSeq) return; // a newer draw is on its way
        foreach (var old in Cards) old.PropertyChanged -= OnCardChanged;
        Cards.Clear();
        if (clips.Count >= 2)
            for (var i = 0; i < clips.Count; i++)
            {
                var card = new BattleCardVM(new ClipVM(clips[i]), i + 1);
                card.PropertyChanged += OnCardChanged;
                Cards.Add(card);
            }
        CardClips = Cards.Select(c => c.Clip).ToList();
        OnPropertyChanged(nameof(CardClips));
        AnyPlaying = false;
        OnPropertyChanged(nameof(ShowPlayAll));
        Columns = n switch { <= 4 => 2, 6 => 3, _ => 4 };
        EmptyText = clips.Count >= 2 ? ""
            : !filter.IsAny ? "Fewer than two clips match these filters: loosen them."
            : scope is not null ? "This catalog needs at least two clips to battle."
            : "Battles need at least two clips in your catalogs.";
        OnPropertyChanged(nameof(HasCards));
        BattleChanged?.Invoke(); // Side by side shows these now
    }

    public async Task LoadStandings()
    {
        var (pid, scope) = (ProfileId, ScopeId);
        var (clips, stats) = await Task.Run(() => Lib.Clips.Standings(pid, scope));
        Standings.Clear();
        for (var i = 0; i < clips.Count; i++) Standings.Add(new StandingVM(new ClipVM(clips[i]), i + 1));
        OnPropertyChanged(nameof(HasStandings));
        Stats = stats.Total == 0 ? "ELO battles between your clips"
            : $"{LinkActions.Count(stats.Matches, "match", "matches")} · {stats.Ranked:N0} of {LinkActions.Count(stats.Total, "clip", "clips")} ranked";
    }

    /// <summary>The picked clip wins: it beats every other clip shown (ranked), or goes on the picks list (random).</summary>
    public async Task Pick(BattleCardVM card)
    {
        if (Busy || !Cards.Contains(card)) return;
        Busy = true;
        try
        {
            if (IsRandom)
            {
                if (Picks.All(p => p.Id != card.Clip.Id)) Picks.Add(card.Clip);
            }
            else
            {
                var losers = Cards.Where(c => c != card).Select(c => c.Clip.Id).ToList();
                await Task.Run(() => Lib.Clips.ApplyBattle(card.Clip.Id, losers));
                Voted++;
                _ = LoadStandings();
            }
            await Draw();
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
        if (IsBattle && Cards.FirstOrDefault(c => c.Number == number) is { } card) _ = Pick(card);
    }

    /// <summary>Watch a contender in the player; the others follow in its queue.</summary>
    public void Watch(BattleCardVM card)
    {
        StopAll(); // the player plays it now
        var queue = Cards.Select(c => c.Clip).ToList();
        PlayerWindow.Play(queue, Math.Max(0, queue.IndexOf(card.Clip)), null);
    }

    public void Play(ClipVM clip) => PlayerWindow.Play([clip], 0, null);

    /// <summary>The drawn clips at once, side by side, each with a pick button; the window follows the next battles.</summary>
    public void WatchTogether()
    {
        if (Cards.Count == 0) return;
        StopAll(); // the grid plays them now
        GridWindow.OpenBattle(this);
    }

    // ---- side by side (GridWindow) ----

    public event Action? BattleChanged;
    IReadOnlyList<ClipVM> IGridBattle.BattleClips => CardClips;
    string IGridBattle.BattleTitle => IsRandom ? "Play together · Random clips" : "Play together · Rankings";
    string IGridBattle.BattlePrompt => IsRandom
        ? "Random clips: pick one on its tile (picks don't change the rankings)" + (Picks.Count > 0 ? $" · {Picks.Count} picked" : "")
        : (BattleSize > 2 ? "Which is the best? Pick it on its tile" : "Which is better? Pick it on its tile") + (Voted > 0 ? $" · {Voted} voted this visit" : "");
    string IGridBattle.BattlePickLabel => PickLabel;
    string IGridBattle.BattlePickTip => IsRandom ? "Pick it: it waits on the picks list, to play afterwards"
        : BattleSize > 2 ? "The best: it beats every other clip shown" : "This one is better";
    string? IGridBattle.BattleSkipLabel => "Skip these";
    string IGridBattle.BattleOverText => EmptyText.Length > 0 ? EmptyText : "No clips to battle";

    async Task IGridBattle.BattlePickAsync(ClipVM clip)
    {
        if (Cards.FirstOrDefault(c => ReferenceEquals(c.Clip, clip)) is { } card) await Pick(card);
        else BattleChanged?.Invoke(); // the page drew others meanwhile: the window shows them
    }

    void IGridBattle.BattleSkip() => _ = Draw();

    public void Rate(ClipVM clip, int value) => Views.ClipActions.Rate(clip, value);

    public void OpenCatalog(ClipVM clip) => Shell.Go(new CatalogVM(clip.Clip.CatalogId));

    [RelayCommand]
    private void PlayPicks()
    {
        if (Picks.Count > 0) PlayerWindow.Play(Picks.ToList(), 0, null);
    }

    [RelayCommand]
    private void ClearPicks() => Picks.Clear();

    public void RemovePick(ClipVM clip) => Picks.Remove(clip);
}
