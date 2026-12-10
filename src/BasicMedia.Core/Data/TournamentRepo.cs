using System.Text.Json;
using BasicMedia.Core.Models;
using BasicMedia.Core.Tournaments;
using Dapper;

namespace BasicMedia.Core.Data;

public sealed class Tournament
{
    public long Id { get; set; }
    public long? ProfileId { get; set; }
    public string? Name { get; set; }
    public int Size { get; set; }
    /// <summary>"single" or "double".</summary>
    public string Mode { get; set; } = "single";
    /// <summary>"all" or "catalogs".</summary>
    public string Scope { get; set; } = "all";
    public string Filters { get; set; } = "{}";
    /// <summary>"active" or "complete".</summary>
    public string Status { get; set; } = "active";
    public long? ChampionItemId { get; set; }
    public long? RunnerupItemId { get; set; }
    public string? CreatedAt { get; set; }
    public string? CompletedAt { get; set; }
    // history list
    public string? ChampionName { get; set; }
    public string? ChampionCatalog { get; set; }
    public int MatchesDone { get; set; }
    public int MatchesTotal { get; set; }

    public bool IsComplete => Status == "complete";
    public bool IsDouble => Mode == "double";
    public string ModeText => IsDouble ? "double elimination" : "direct elimination";
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"{Size}-clip {(IsDouble ? "double" : "direct")} elimination" : Name!;
}

/// <summary>A clip in a tournament, with a snapshot (name, catalog) that outlives the clip.</summary>
public sealed class TournamentEntrant
{
    public long Id { get; set; }
    public long TournamentId { get; set; }
    public long? ItemId { get; set; }
    public long? CatalogId { get; set; }
    public int Seed { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int? Placement { get; set; }
    public bool Eliminated { get; set; }
    public int? OutOrder { get; set; }
    public string? Name { get; set; }
    public string? Path { get; set; }
    public string? SourceType { get; set; }
    public long? WebItemId { get; set; }
    public string? CatalogName { get; set; }
    /// <summary>The clip as it is now; null when it was removed.</summary>
    public Clip? Clip { get; set; }

    public string DisplayName => Clip?.DisplayTitle ?? Name ?? "removed clip";
    public string DisplayCatalog => Clip?.CatalogName ?? CatalogName ?? "";
}

public sealed class TournamentMatch
{
    public long Id { get; set; }
    public long TournamentId { get; set; }
    public int Idx { get; set; }
    public string Bracket { get; set; } = "W";
    public int Round { get; set; }
    public int Slot { get; set; }
    public int? SeedA { get; set; }
    public int? SeedB { get; set; }
    public long? AEntrantId { get; set; }
    public long? BEntrantId { get; set; }
    public long? WinnerEntrantId { get; set; }
    public int? WinToIdx { get; set; }
    public string? WinToSlot { get; set; }
    public int? LoseToIdx { get; set; }
    public string? LoseToSlot { get; set; }
    public int? ResetIdx { get; set; }
    /// <summary>"pending", "done" or "void" (a grand final reset that was not needed).</summary>
    public string Status { get; set; } = "pending";

    public bool IsReady => Status == "pending" && AEntrantId is not null && BEntrantId is not null;

    public BracketMatch ToBracket() => new()
    {
        Idx = Idx, Bracket = Bracket, Round = Round, Slot = Slot, SeedA = SeedA, SeedB = SeedB,
        A = AEntrantId, B = BEntrantId, Winner = WinnerEntrantId, Done = Status != "pending", Void = Status == "void",
        WinTo = WinToIdx is { } w ? new BracketLink(w, WinToSlot) : null,
        LoseTo = LoseToIdx is { } l ? new BracketLink(l, LoseToSlot) : null,
        Reset = ResetIdx,
    };
}

public sealed record TournamentState(Tournament Tournament, List<TournamentEntrant> Entrants, List<TournamentMatch> Matches)
{
    public TournamentEntrant? Entrant(long? id) => id is null ? null : Entrants.FirstOrDefault(e => e.Id == id);

    /// <summary>Matches with both entrants known and no result: winners first, then losers, then the final; by round.</summary>
    public List<TournamentMatch> Ready() => Matches.Where(m => m.IsReady)
        .OrderBy(m => m.Bracket switch { "W" => 0, "L" => 1, _ => 2 }).ThenBy(m => m.Round).ThenBy(m => m.Idx).ToList();

    public int Done => Matches.Count(m => m.Status == "done");
    public int Total => Matches.Count(m => m.Status != "void");
}

/// <summary>
/// Which clips a tournament draws from. <see cref="Scope"/> "catalogs" limits it to <see cref="CatalogIds"/>; "all"
/// takes every catalog not excluded from rankings. <see cref="Shots"/> is "has" or "no" (any screenshots).
/// </summary>
public sealed record TournamentFilter(string Scope = "all", long[]? CatalogIds = null, long? CategoryId = null, int MinRating = 0,
    string Watched = "any", bool FavoritesOnly = false, string Shots = "any", string? Tag = null);

public sealed class TournamentClipStanding
{
    public long ItemId { get; set; }
    public string? Name { get; set; }
    public string? CatalogName { get; set; }
    public long? CatalogId { get; set; }
    public int Entered { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Titles { get; set; }
    public int? BestPlacement { get; set; }
    public Clip? Clip { get; set; }
    public int WinRate => Wins + Losses == 0 ? 0 : (int)Math.Round(100.0 * Wins / (Wins + Losses));
}

public sealed class TournamentCatalogStanding
{
    public long CatalogId { get; set; }
    public string? Name { get; set; }
    public int Entered { get; set; }
    public int Entrants { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Titles { get; set; }
    public int WinRate => Wins + Losses == 0 ? 0 : (int)Math.Round(100.0 * Wins / (Wins + Losses));
}

public sealed record TournamentStandings(List<TournamentClipStanding> Clips, List<TournamentCatalogStanding> Catalogs, int Total, int Complete);

/// <summary>A tournament can't start or a result can't be recorded; the message is for the user.</summary>
public sealed class TournamentException(string message) : Exception(message);

/// <summary>
/// Bracket tournaments over catalog clips (the container's tournaments): a ranking of their own, separate from ELO.
/// The entrants are a random draw from the filtered pool, seeded best-first (rating, then ELO).
/// </summary>
public sealed class TournamentRepo(Db db, ClipRepo clips)
{
    /// <summary>How many clips have an ELO score (at least one battle) and how many tournaments exist, in all profiles.</summary>
    public (int RankedClips, int Tournaments) CountRankings()
    {
        using var c = db.Open();
        return (c.ExecuteScalar<int>("SELECT COUNT(*) FROM items WHERE elo_matches > 0 OR elo <> 1000"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM tournaments"));
    }

    /// <summary>
    /// Wipes every ranking in all profiles: ELO scores go back to 1000 with no matches, and (with
    /// <paramref name="tournaments"/>) every tournament goes with its entrants and matches. Ratings are not touched.
    /// </summary>
    public (int RankedClips, int Tournaments) ResetRankings(bool elo, bool tournaments) => db.Tx((c, t) =>
    {
        var e = elo ? c.Execute("UPDATE items SET elo = 1000, elo_matches = 0 WHERE elo_matches > 0 OR elo <> 1000", transaction: t) : 0;
        var n = 0;
        if (tournaments)
        {
            c.Execute("DELETE FROM tournament_matches", transaction: t);
            c.Execute("DELETE FROM tournament_entrants", transaction: t);
            n = c.Execute("DELETE FROM tournaments", transaction: t);
        }
        return (e, n);
    });

    public static readonly int[] Sizes = [8, 16, 32, 64, 128];

    /// <summary>How many clips the filters leave.</summary>
    public int PoolCount(long profileId, TournamentFilter f)
    {
        var (where, p) = PoolWhere(profileId, f);
        using var c = db.Open();
        return c.ExecuteScalar<int>($"SELECT COUNT(*) FROM items i JOIN catalogs k ON k.id = i.catalog_id WHERE {where}", p);
    }

    /// <summary>The clip tags used in the profile's catalogs (for the tag filter).</summary>
    public List<string> ClipTags(long profileId)
    {
        using var c = db.Open();
        return c.Query<string>("""
            SELECT DISTINCT j.value FROM items i JOIN catalogs k ON k.id = i.catalog_id, json_each(CASE WHEN json_valid(i.tags) THEN i.tags ELSE '[]' END) j
            WHERE k.profile_id = @profileId AND k.kind = 'catalog' AND j.type = 'text' ORDER BY j.value COLLATE NOCASE
            """, new { profileId }).ToList();
    }

    private static (string Where, DynamicParameters P) PoolWhere(long profileId, TournamentFilter f)
    {
        var p = new DynamicParameters();
        p.Add("profileId", profileId);
        var w = new List<string> { "k.profile_id = @profileId", "k.kind = 'catalog'", "(i.path IS NOT NULL OR i.url IS NOT NULL OR i.web_item_id IS NOT NULL)" };
        if (f.Scope == "catalogs")
        {
            w.Add("i.catalog_id IN @catalogIds");
            p.Add("catalogIds", f.CatalogIds ?? []);
        }
        else w.Add("k.exclude_from_rankings = 0");
        if (f.CategoryId is { } cat)
        {
            w.Add("k.category_id = @categoryId");
            p.Add("categoryId", cat);
        }
        if (f.MinRating is >= 1 and <= 5)
        {
            w.Add("i.rating >= @minRating");
            p.Add("minRating", f.MinRating);
        }
        if (f.Watched == "yes") w.Add("i.watched = 1");
        else if (f.Watched == "un") w.Add("i.watched = 0");
        if (f.FavoritesOnly) w.Add("i.favorite = 1");
        if (f.Shots == "has") w.Add("EXISTS (SELECT 1 FROM screenshots s WHERE s.item_id = i.id)");
        else if (f.Shots == "no") w.Add("NOT EXISTS (SELECT 1 FROM screenshots s WHERE s.item_id = i.id)");
        if (!string.IsNullOrWhiteSpace(f.Tag))
        {
            w.Add("EXISTS (SELECT 1 FROM json_each(CASE WHEN json_valid(i.tags) THEN i.tags ELSE '[]' END) j WHERE j.value = @tag)");
            p.Add("tag", f.Tag);
        }
        return (string.Join(" AND ", w), p);
    }

    private sealed class PoolClip
    {
        public long Id { get; set; }
        public long CatalogId { get; set; }
        public string? SourceType { get; set; }
        public string? Path { get; set; }
        public string? Url { get; set; }
        public string? Title { get; set; }
        public long? WebItemId { get; set; }
        public int Rating { get; set; }
        public double Elo { get; set; }
        public string? CatalogName { get; set; }
        public string? WTitle { get; set; }
        public string? WUrl { get; set; }

        public string SnapshotName =>
            !string.IsNullOrWhiteSpace(Title) ? Title!
            : WebItemId is not null || SourceType == "url" ? WTitle ?? WUrl ?? Url ?? "link"
            : System.IO.Path.GetFileName(Path ?? "") is { Length: > 0 } f ? f : "clip";
    }

    /// <summary>Draw <paramref name="size"/> clips at random, seed them best-first and build the bracket. Returns the new tournament's id.</summary>
    public long Create(long profileId, string? name, int size, string mode, TournamentFilter f)
    {
        if (!Bracket.IsPow2(size) || size > 256) throw new TournamentException("The size must be a power of two, such as 16, 32 or 64.");
        mode = mode == "double" ? "double" : "single";
        return db.Tx((c, t) =>
        {
            var (where, p) = PoolWhere(profileId, f);
            p.Add("take", size);
            var pool = c.Query<PoolClip>($"""
                SELECT i.id, i.catalog_id, i.source_type, i.path, i.url, i.title, i.web_item_id, i.rating, i.elo,
                       k.name AS catalog_name, w.title AS w_title, w.url AS w_url
                FROM items i JOIN catalogs k ON k.id = i.catalog_id LEFT JOIN web_items w ON w.id = i.web_item_id
                WHERE {where} ORDER BY random() LIMIT @take
                """, p, t).ToList();
            if (pool.Count < size)
                throw new TournamentException($"Only {pool.Count} clips match, and {size} are needed. Loosen the filters or pick a smaller size.");
            // the draw is random (representative); the seeding is best-first, so #1 meets #2 at the earliest in the final
            pool = pool.OrderByDescending(x => x.Rating).ThenByDescending(x => x.Elo).ToList();

            var filters = JsonSerializer.Serialize(new
            {
                scope = f.Scope, catalogIds = f.CatalogIds ?? [], category = f.CategoryId, rating = f.MinRating > 0 ? f.MinRating.ToString() : "",
                watched = f.Watched == "any" ? "" : f.Watched, favorite = f.FavoritesOnly ? "yes" : "", shot = f.Shots == "any" ? "" : f.Shots, tag = f.Tag ?? "",
            });
            var tid = c.ExecuteScalar<long>("""
                INSERT INTO tournaments(profile_id, name, size, mode, scope, filters, status, created_at)
                VALUES(@profileId, @name, @size, @mode, @scope, @filters, 'active', @now) RETURNING id
                """, new { profileId, name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(), size, mode, scope = f.Scope, filters, now = Db.Now() }, t);
            var bySeed = new Dictionary<int, long>();
            for (var s = 1; s <= size; s++)
            {
                var x = pool[s - 1];
                bySeed[s] = c.ExecuteScalar<long>("""
                    INSERT INTO tournament_entrants(tournament_id, item_id, catalog_id, seed, name, path, source_type, web_item_id, catalog_name)
                    VALUES(@tid, @Id, @CatalogId, @s, @name, @Path, @type, @WebItemId, @CatalogName) RETURNING id
                    """, new { tid, x.Id, x.CatalogId, s, name = x.SnapshotName, x.Path, type = x.SourceType ?? "file", x.WebItemId, x.CatalogName }, t);
            }
            var matches = Bracket.Build(size, mode);
            Bracket.Seed(matches, bySeed);
            foreach (var m in matches)
                c.Execute("""
                    INSERT INTO tournament_matches(tournament_id, idx, bracket, round, slot, seed_a, seed_b, a_entrant_id, b_entrant_id,
                                                   win_to_idx, win_to_slot, lose_to_idx, lose_to_slot, reset_idx, status, created_at)
                    VALUES(@tid, @Idx, @Bracket, @Round, @Slot, @SeedA, @SeedB, @A, @B, @winTo, @winSlot, @loseTo, @loseSlot, @Reset, 'pending', @now)
                    """, new
                {
                    tid, m.Idx, m.Bracket, m.Round, m.Slot, m.SeedA, m.SeedB, m.A, m.B,
                    winTo = m.WinTo?.Idx, winSlot = m.WinTo?.Slot, loseTo = m.LoseTo?.Idx, loseSlot = m.LoseTo?.Slot, m.Reset, now = Db.Now(),
                }, t);
            return tid;
        });
    }

    /// <summary>The tournament with its entrants (and their clips as they are now) and matches.</summary>
    public TournamentState? Load(long id)
    {
        using var c = db.Open();
        if (c.QuerySingleOrDefault<Tournament>("SELECT * FROM tournaments WHERE id=@id", new { id }) is not { } t) return null;
        var entrants = c.Query<TournamentEntrant>("SELECT * FROM tournament_entrants WHERE tournament_id=@id ORDER BY seed, id", new { id }).ToList();
        var matches = c.Query<TournamentMatch>("SELECT * FROM tournament_matches WHERE tournament_id=@id ORDER BY idx", new { id }).ToList();
        var live = clips.ByIds(entrants.Where(e => e.ItemId is not null).Select(e => e.ItemId!.Value).Distinct().ToList()).ToDictionary(x => x.Id);
        foreach (var e in entrants) e.Clip = e.ItemId is { } iid && live.TryGetValue(iid, out var clip) ? clip : null;
        return new TournamentState(t, entrants, matches);
    }

    /// <summary>Record that <paramref name="winnerEntrantId"/> won match <paramref name="matchIdx"/>, and move the bracket on.</summary>
    public void Report(long tournamentId, int matchIdx, long winnerEntrantId)
    {
        db.Tx((c, t) =>
        {
            var status = c.ExecuteScalar<string?>("SELECT status FROM tournaments WHERE id=@tournamentId", new { tournamentId }, t)
                         ?? throw new TournamentException("The tournament is gone.");
            if (status == "complete") throw new TournamentException("The tournament is over already.");
            var rows = c.Query<TournamentMatch>("SELECT * FROM tournament_matches WHERE tournament_id=@tournamentId", new { tournamentId }, t).ToList();
            var byIdx = rows.Select(r => r.ToBracket()).ToDictionary(m => m.Idx);
            if (!byIdx.TryGetValue(matchIdx, out var m)) throw new TournamentException("That match is not in the tournament.");
            if (!m.IsReady) throw new TournamentException("That match is decided already, or waits for an earlier result.");
            if (winnerEntrantId != m.A && winnerEntrantId != m.B) throw new TournamentException("That clip is not in this match.");
            var loser = winnerEntrantId == m.A ? m.B!.Value : m.A!.Value;
            var before = byIdx.Values.ToDictionary(x => x.Idx, x => (x.A, x.B, x.Winner, x.Done, x.Void));

            var result = Bracket.Apply(byIdx, m, winnerEntrantId);
            foreach (var idx in result.Changed.Distinct())
            {
                var x = byIdx[idx];
                if (before[idx] == (x.A, x.B, x.Winner, x.Done, x.Void)) continue;
                c.Execute("""
                    UPDATE tournament_matches SET a_entrant_id=@A, b_entrant_id=@B, winner_entrant_id=@Winner, status=@status
                    WHERE tournament_id=@tournamentId AND idx=@idx
                    """, new { x.A, x.B, x.Winner, status = x.Void ? "void" : x.Done ? "done" : "pending", tournamentId, idx }, t);
            }
            c.Execute("UPDATE tournament_entrants SET wins = wins + 1 WHERE id=@winnerEntrantId", new { winnerEntrantId }, t);
            c.Execute("UPDATE tournament_entrants SET losses = losses + 1 WHERE id=@loser", new { loser }, t);
            foreach (var out_ in result.Eliminated)
                c.Execute("""
                    UPDATE tournament_entrants SET eliminated = 1,
                           out_order = (SELECT COALESCE(MAX(out_order), 0) + 1 FROM tournament_entrants WHERE tournament_id=@tournamentId)
                    WHERE id=@out_
                    """, new { tournamentId, out_ }, t);

            if (result.Champion is { } champion)
            {
                var entrants = c.Query<(long Id, long? ItemId, int? OutOrder)>(
                    "SELECT id, item_id, out_order FROM tournament_entrants WHERE tournament_id=@tournamentId", new { tournamentId }, t).ToList();
                var order = entrants.Where(e => e.OutOrder is not null && e.Id != champion).OrderBy(e => e.OutOrder).Select(e => e.Id).ToList();
                long? runnerUp = order.Count > 0 ? order[^1] : null; // the last one out
                foreach (var (eid, place) in Bracket.Placements(order, champion, runnerUp))
                    c.Execute("UPDATE tournament_entrants SET placement=@place WHERE id=@eid", new { place, eid }, t);
                c.Execute("""
                    UPDATE tournaments SET status='complete', champion_item_id=@champ, runnerup_item_id=@runner, completed_at=@now WHERE id=@tournamentId
                    """, new
                {
                    champ = entrants.First(e => e.Id == champion).ItemId,
                    runner = runnerUp is { } r ? entrants.First(e => e.Id == r).ItemId : null,
                    now = Db.Now(), tournamentId,
                }, t);
            }
            return 0;
        });
    }

    /// <summary>The profile's tournaments, newest first, with their champion or progress.</summary>
    public List<Tournament> History(long profileId)
    {
        using var c = db.Open();
        return c.Query<Tournament>("""
            SELECT t.*,
                   (SELECT e.name FROM tournament_entrants e WHERE e.tournament_id = t.id AND e.placement = 1 LIMIT 1) AS champion_name,
                   (SELECT e.catalog_name FROM tournament_entrants e WHERE e.tournament_id = t.id AND e.placement = 1 LIMIT 1) AS champion_catalog,
                   (SELECT COUNT(*) FROM tournament_matches m WHERE m.tournament_id = t.id AND m.status = 'done') AS matches_done,
                   (SELECT COUNT(*) FROM tournament_matches m WHERE m.tournament_id = t.id AND m.status != 'void') AS matches_total
            FROM tournaments t WHERE t.profile_id = @profileId ORDER BY t.created_at DESC, t.id DESC LIMIT 200
            """, new { profileId }).ToList();
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM tournaments WHERE id=@id", new { id });
    }

    /// <summary>Results over all of the profile's tournaments: by clip (titles, then wins) and by catalog.</summary>
    public TournamentStandings Standings(long profileId)
    {
        using var c = db.Open();
        var byClip = c.Query<TournamentClipStanding>("""
            SELECT e.item_id, MAX(e.name) AS name, MAX(e.catalog_name) AS catalog_name, MAX(e.catalog_id) AS catalog_id,
                   COUNT(DISTINCT e.tournament_id) AS entered, SUM(e.wins) AS wins, SUM(e.losses) AS losses,
                   SUM(e.placement = 1) AS titles, MIN(e.placement) AS best_placement
            FROM tournament_entrants e JOIN tournaments t ON t.id = e.tournament_id
            WHERE t.profile_id = @profileId AND e.item_id IS NOT NULL
            GROUP BY e.item_id HAVING SUM(e.wins) + SUM(e.losses) > 0
            ORDER BY titles DESC, wins DESC, CAST(SUM(e.wins) AS REAL) / (SUM(e.wins) + SUM(e.losses)) DESC
            LIMIT 300
            """, new { profileId }).ToList();
        var live = clips.ByIds(byClip.Select(x => x.ItemId).ToList()).ToDictionary(x => x.Id);
        foreach (var x in byClip) x.Clip = live.GetValueOrDefault(x.ItemId);
        var byCatalog = c.Query<TournamentCatalogStanding>("""
            SELECT e.catalog_id, COALESCE(MAX(k.name), MAX(e.catalog_name)) AS name, COUNT(DISTINCT e.tournament_id) AS entered,
                   COUNT(DISTINCT e.id) AS entrants, SUM(e.wins) AS wins, SUM(e.losses) AS losses, SUM(e.placement = 1) AS titles
            FROM tournament_entrants e JOIN tournaments t ON t.id = e.tournament_id LEFT JOIN catalogs k ON k.id = e.catalog_id
            WHERE t.profile_id = @profileId AND e.catalog_id IS NOT NULL
            GROUP BY e.catalog_id HAVING SUM(e.wins) + SUM(e.losses) > 0
            ORDER BY titles DESC, wins DESC
            LIMIT 200
            """, new { profileId }).ToList();
        var totals = c.QuerySingle<(long Total, long Complete)>(
            "SELECT COUNT(*), COALESCE(SUM(status = 'complete'), 0) FROM tournaments WHERE profile_id = @profileId", new { profileId });
        return new TournamentStandings(byClip, byCatalog, (int)totals.Total, (int)totals.Complete);
    }
}
