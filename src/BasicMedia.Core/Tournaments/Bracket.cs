namespace BasicMedia.Core.Tournaments;

/// <summary>Where a match's winner or loser goes: a match (by index) and its slot, "a" or "b".</summary>
public readonly record struct BracketLink(int Idx, string? Slot);

/// <summary>One match of the graph. Entrants are tournament entrant ids.</summary>
public sealed class BracketMatch
{
    public int Idx { get; init; }
    /// <summary>"W" (winners), "L" (losers) or "GF" (grand final).</summary>
    public string Bracket { get; init; } = "W";
    public int Round { get; init; }
    /// <summary>The match's position in its round.</summary>
    public int Slot { get; init; }
    /// <summary>1-based seeds, set on the first round only.</summary>
    public int? SeedA { get; set; }
    public int? SeedB { get; set; }
    public long? A { get; set; }
    public long? B { get; set; }
    public long? Winner { get; set; }
    public bool Done { get; set; }
    /// <summary>The grand final reset, when it is not needed.</summary>
    public bool Void { get; set; }
    public BracketLink? WinTo { get; set; }
    public BracketLink? LoseTo { get; set; }
    /// <summary>On the first grand final: the reset match.</summary>
    public int? Reset { get; set; }
    public bool IsReady => !Done && !Void && A is not null && B is not null;
}

/// <summary>What deciding a match changed: matches touched, entrants out, and the champion when it ended the tournament.</summary>
public sealed record BracketResult(IReadOnlyList<int> Changed, IReadOnlyList<long> Eliminated, long? Champion);

/// <summary>
/// The tournament bracket engine (a port of the container's <c>bracket.js</c>): no database, just the match graph.
/// <see cref="Build"/> makes the matches of a single or double elimination bracket wired together by index,
/// <see cref="Seed"/> puts the entrants in the first round, <see cref="Apply"/> decides a match and moves the winner
/// and the loser on, and <see cref="Placements"/> ranks everyone at the end.
/// </summary>
public static class Bracket
{
    public static bool IsPow2(int n) => n >= 2 && (n & (n - 1)) == 0;

    /// <summary>Seeds in bracket order, so #1 and #2 can meet only in the final: 4 → 1,4,2,3; 8 → 1,8,4,5,2,7,3,6.</summary>
    public static int[] SeedOrder(int n)
    {
        var order = new List<int> { 1, 2 };
        while (order.Count < n)
        {
            var sum = order.Count * 2 + 1;
            var next = new List<int>(order.Count * 2);
            foreach (var s in order)
            {
                next.Add(s);
                next.Add(sum - s);
            }
            order = next;
        }
        return [.. order];
    }

    /// <summary>The matches for <paramref name="n"/> entrants (a power of two); <paramref name="mode"/> is "single" or "double".</summary>
    public static List<BracketMatch> Build(int n, string mode)
    {
        if (!IsPow2(n)) throw new ArgumentException("The number of entrants must be a power of two", nameof(n));
        var k = (int)Math.Round(Math.Log2(n)); // winners-bracket rounds
        var matches = new List<BracketMatch>();
        BracketMatch Make(string bracket, int round, int slot)
        {
            var m = new BracketMatch { Idx = matches.Count, Bracket = bracket, Round = round, Slot = slot };
            matches.Add(m);
            return m;
        }

        // ---- winners bracket (the whole bracket for single elimination) ----
        var wb = new List<List<BracketMatch>>();
        for (var r = 0; r < k; r++)
            wb.Add(Enumerable.Range(0, n >> (r + 1)).Select(m => Make("W", r + 1, m)).ToList());
        var order = SeedOrder(n);
        for (var m = 0; m < wb[0].Count; m++)
        {
            wb[0][m].SeedA = order[2 * m];
            wb[0][m].SeedB = order[2 * m + 1];
        }
        for (var r = 0; r < k - 1; r++)
            for (var m = 0; m < wb[r].Count; m++)
                wb[r][m].WinTo = new BracketLink(wb[r + 1][m >> 1].Idx, m % 2 == 0 ? "a" : "b");
        if (mode != "double") return matches; // a loss is the end; the last winners match crowns the champion

        // ---- losers bracket: 2(k-1) rounds, alternating "minor" (survivors meet) and "major" (survivors meet the
        // losers dropping down from a winners round) ----
        var lbRounds = 2 * (k - 1); // none when n = 2
        var lb = new List<List<BracketMatch>>();
        if (lbRounds > 0)
        {
            // matches per round: n/4, n/4, n/8, n/8, ...
            for (var j = 1; j <= lbRounds; j++)
                lb.Add(Enumerable.Range(0, n >> ((j + 1) / 2 + 1)).Select(m => Make("L", j, m)).ToList());
            for (var j = 1; j < lbRounds; j++)
            {
                var cur = lb[j - 1];
                var next = lb[j];
                var minor = j % 2 == 1;
                for (var m = 0; m < cur.Count; m++)
                    cur[m].WinTo = minor
                        ? new BracketLink(next[m].Idx, "a") // minor → major of the same size: the survivor takes slot a
                        : new BracketLink(next[m >> 1].Idx, m % 2 == 0 ? "a" : "b"); // major → the next minor, half the size
            }
            // the first round's losers pair up in losers round 1
            for (var m = 0; m < wb[0].Count; m++)
                wb[0][m].LoseTo = new BracketLink(lb[0][m >> 1].Idx, m % 2 == 0 ? "a" : "b");
            // later winners rounds drop their losers into the major rounds, slot b, in reverse to avoid quick rematches
            for (var r = 1; r < k; r++)
            {
                var target = lb[2 * r - 1];
                var x = wb[r].Count;
                for (var m = 0; m < x; m++) wb[r][m].LoseTo = new BracketLink(target[x - 1 - m].Idx, "b");
            }
        }

        // ---- grand final, and its reset ----
        var wbFinal = wb[k - 1][0];
        var lbFinal = lbRounds > 0 ? lb[lbRounds - 1][0] : null;
        var gf1 = Make("GF", 1, 0);
        var gf2 = Make("GF", 2, 0); // played only when the losers-bracket champion wins the first final
        wbFinal.WinTo = new BracketLink(gf1.Idx, "a");
        if (lbFinal is not null) lbFinal.WinTo = new BracketLink(gf1.Idx, "b");
        else wbFinal.LoseTo = new BracketLink(gf1.Idx, "b"); // two entrants: the final's loser gets the rematch
        gf1.WinTo = new BracketLink(gf2.Idx, null); // resolved in Apply
        gf1.Reset = gf2.Idx;
        return matches;
    }

    /// <summary>Put the entrants in their first-round slots; <paramref name="entrantBySeed"/> maps a 1-based seed to an entrant.</summary>
    public static void Seed(IEnumerable<BracketMatch> matches, IReadOnlyDictionary<int, long> entrantBySeed)
    {
        foreach (var m in matches)
        {
            if (m.SeedA is { } a && m.A is null && entrantBySeed.TryGetValue(a, out var ea)) m.A = ea;
            if (m.SeedB is { } b && m.B is null && entrantBySeed.TryGetValue(b, out var eb)) m.B = eb;
        }
    }

    /// <summary>Decide <paramref name="m"/>: record the winner, then move the winner and the loser into their next matches.</summary>
    public static BracketResult Apply(IReadOnlyDictionary<int, BracketMatch> byIdx, BracketMatch m, long winner)
    {
        if (m.Done) throw new InvalidOperationException("The match is decided already");
        if (winner != m.A && winner != m.B) throw new ArgumentException("The winner is not in this match", nameof(winner));
        var loser = winner == m.A ? m.B!.Value : m.A!.Value;
        m.Winner = winner;
        m.Done = true;
        var changed = new List<int> { m.Idx };
        var eliminated = new List<long>();

        void Put(BracketLink? to, long entrant)
        {
            if (to is not { } link) return;
            var target = byIdx[link.Idx];
            if (link.Slot == "a") target.A = entrant;
            else target.B = entrant;
            changed.Add(target.Idx);
        }

        if (m.Bracket == "GF" && m.Round == 1)
        {
            var reset = m.Reset is { } r && byIdx.TryGetValue(r, out var gf2) ? gf2 : null;
            if (winner == m.A || reset is null)
            {
                // the winners-bracket champion (unbeaten) wins: it is over and the reset is not played
                if (reset is not null)
                {
                    reset.Done = true;
                    reset.Winner = null;
                    reset.Void = true;
                    changed.Add(reset.Idx);
                }
                eliminated.Add(loser);
                return new BracketResult(changed, eliminated, winner);
            }
            // the losers-bracket champion wins: both have lost once, so they play again
            reset.A = m.A;
            reset.B = m.B;
            changed.Add(reset.Idx);
            return new BracketResult(changed, eliminated, null);
        }
        if (m.Bracket == "GF")
        {
            eliminated.Add(loser);
            return new BracketResult(changed, eliminated, winner);
        }

        Put(m.WinTo, winner);
        if (m.LoseTo is not null) Put(m.LoseTo, loser);
        else eliminated.Add(loser); // a single-elimination loss, or a second loss
        return new BracketResult(changed, eliminated, m.WinTo is null && m.Bracket == "W" ? winner : null);
    }

    /// <summary>
    /// Final places from the order entrants went out (earliest first): 1 for the champion, 2 for the runner-up, then
    /// later out = better.
    /// </summary>
    public static Dictionary<long, int> Placements(IReadOnlyList<long> eliminationOrder, long champion, long? runnerUp)
    {
        var place = new Dictionary<long, int> { [champion] = 1 };
        var rank = 2;
        if (runnerUp is { } r && r != champion) place[r] = rank++;
        for (var i = eliminationOrder.Count - 1; i >= 0; i--)
        {
            var id = eliminationOrder[i];
            if (!place.ContainsKey(id)) place[id] = rank++;
        }
        return place;
    }

    /// <summary>"Winners", "Losers", "Grand final" or "Grand final (reset)".</summary>
    public static string Name(string bracket, int round) => bracket switch
    {
        "W" => "Winners",
        "L" => "Losers",
        _ => round == 2 ? "Grand final (reset)" : "Grand final",
    };
}
