using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;
using Mahjong.Domain.Rules;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Mahjong.Ai.Tests")]

namespace Mahjong.Ai
{
    // Request-local workspace. Fixed melds and the seat winds never change during
    // the search, and no cache retains a player's private hand across windows.
    internal sealed class ForecastShapes
    {
        private readonly HandAnalyzer.TargetSearch targets;
        private readonly CancellationToken stop;
        private readonly IReadOnlyList<Meld> melds;
        private readonly int seatWind, roundWind;
        private readonly bool closed = true;
        private readonly int[] bonus = new int[34];
        internal int HeldRed { get; private set; }
        internal int UnknownRed { get; private set; } = 7;
        internal bool AssumeRiichi { get; }
        internal bool DoubleRiichiAvailable { get; }
        internal bool LastDrawBonus { get; }
        internal bool MultipleIndicators => AssumeRiichi && indicatorCount > 1;
        internal int ForcedDiscard { get; } = -1;
        private readonly int indicatorCount;
        private readonly Dictionary<(int, int), float> payouts = new Dictionary<(int, int), float>();
        private readonly int fixedBonus;
        private readonly bool[] exposed = new bool[136];
        private readonly Dictionary<(ulong, ulong, int), Candidate?> scores = new Dictionary<(ulong, ulong, int), Candidate?>();

        internal ForecastShapes(SeatFrame frame, CancellationToken token)
            : this(frame, Local1300V4Encoder.CollectOwnMelds(frame), token) { }

        internal ForecastShapes(SeatFrame frame, IReadOnlyList<Meld> groups, CancellationToken token)
        {
            stop = token;
            stop.ThrowIfCancellationRequested();
            var o = frame.Observation;
            seatWind = ModelTileMapping.RelativeSeat(o.DealerSeat, o.Seat) + 1;
            roundWind = o.RoundWind;
            melds = groups;
            if (groups.Count != o.MyMelds.Count) throw new ArgumentException("Incomplete meld history.");
            indicatorCount = o.VisibleDoraIndicators.Count;
            foreach (var tile in o.MyHandTileIds)
                if (tile.IsRedFive) HeldRed |= RedBit(ModelTileMapping.FromTile(tile));
            UnknownRed &= ~HeldRed;
            void Observe(TileId tile)
            {
                if (tile.IsRedFive) UnknownRed &= ~RedBit(ModelTileMapping.FromTile(tile));
            }
            foreach (var tile in o.VisibleDoraIndicators) Observe(tile);
            foreach (var group in o.VisibleMelds) foreach (var tile in group.Tiles) Observe(tile);
            int draws = 0, offset = 0;
            bool first = true;
            foreach (var e in frame.History.Events)
            {
                if (e.Kind is VisibleEventKind.Draw or VisibleEventKind.DealerDraw or VisibleEventKind.RinshanDraw)
                    draws++;
                if (e.Kind is VisibleEventKind.Discard or VisibleEventKind.ChankanWindow)
                {
                    if (e.Seat == o.Seat) first = false;
                    Observe(e.Tiles[0]);
                    offset = ModelTileMapping.RelativeSeat(e.Seat, o.Seat);
                }
                if (e.Kind is VisibleEventKind.Chi or VisibleEventKind.Pon or VisibleEventKind.OpenKan
                    or VisibleEventKind.ClosedKan or VisibleEventKind.AddedKan) first = false;
                if (e.Kind == VisibleEventKind.RiichiAccepted && e.Seat == o.Seat && o.MyDrawnTileId.HasValue)
                    ForcedDiscard = ModelTileMapping.FromTile(o.MyDrawnTileId.Value);
            }
            bool discard = o.MyHandTileIds.Count + groups.Count * 3 == 14;
            LastDrawBonus = (70 - draws - (discard ? 0 : offset)) % 4 == 0;
            foreach (var tile in o.VisibleDoraIndicators)
                bonus[Local1300V4Encoder.NextDora(ModelTileMapping.FromTile(tile))]++;
            foreach (var group in groups)
            {
                if (group.IsOpen) closed = false;
                foreach (var tile in group.Tiles)
                {
                    exposed[tile.Value] = true;
                    fixedBonus += bonus[ModelTileMapping.FromTile(tile)] + (tile.IsRedFive ? 1 : 0);
                }
            }
            AssumeRiichi = closed && o.Scores[o.Seat] >= 1000;
            DoubleRiichiAvailable = AssumeRiichi && discard && first;
            targets = new HandAnalyzer.TargetSearch(new SeatTileCounts(frame).Fixed, groups.Count, token);
        }

        // When no table is possible the model uses the current win, without
        // hidden indicators, honba or deposits. Even a ron uses the tsumo total.
        internal double MinimumWin(SeatFrame frame, bool? nativeWin = null)
        {
            var o = frame.Observation;
            bool ron = false, tsumo = false;
            foreach (var action in o.LegalActions)
            {
                ron |= action.Kind == LegalActionKind.Ron;
                tsumo |= action.Kind == LegalActionKind.Tsumo;
            }
            if (nativeWin.HasValue)
            {
                tsumo = nativeWin.Value && o.MyDrawnTileId.HasValue;
                ron = nativeWin.Value && !tsumo;
            }
            if (!ron && !tsumo) return 0;
            TileId? win = o.MyDrawnTileId;
            bool first = true, riichi = false, twice = false, ippatsu = false;
            bool rinshan = false, chankan = false;
            int draws = 0;
            foreach (var e in frame.History.Events)
            {
                if (e.Kind is VisibleEventKind.Draw or VisibleEventKind.DealerDraw or VisibleEventKind.RinshanDraw)
                {
                    draws++;
                    rinshan = e.Kind == VisibleEventKind.RinshanDraw;
                }
                if (e.Kind is VisibleEventKind.Discard or VisibleEventKind.ChankanWindow)
                {
                    if (ron) win = e.Tiles[0];
                    chankan = e.Kind == VisibleEventKind.ChankanWindow;
                    if (e.Seat == o.Seat) first = ippatsu = false;
                }
                if (e.Kind is VisibleEventKind.Chi or VisibleEventKind.Pon or VisibleEventKind.OpenKan
                    or VisibleEventKind.ClosedKan or VisibleEventKind.AddedKan) first = ippatsu = false;
                if (e.Kind == VisibleEventKind.RiichiDeclared && e.Seat == o.Seat) twice = first;
                if (e.Kind == VisibleEventKind.RiichiAccepted && e.Seat == o.Seat) riichi = ippatsu = true;
            }
            if (!win.HasValue) throw new InvalidOperationException("Winning tile missing from history.");
            if (tsumo && first) return seatWind == 1 ? 48000 : 32000;
            var hand = new List<TileId>(o.MyHandTileIds);
            if (tsumo) hand.Remove(win.Value);
            int Bonus(TileId tile) => bonus[ModelTileMapping.FromTile(tile)] + (tile.IsRedFive ? 1 : 0);
            int extra = fixedBonus + Bonus(win.Value);
            foreach (var tile in hand) extra += Bonus(tile);
            var context = new WinContext(win.Value, tsumo, closed, seatWind, roundWind,
                isRiichi: riichi, isDoubleRiichi: riichi && twice, isIppatsu: ippatsu,
                isRinshan: tsumo && rinshan, isHaitei: tsumo && !rinshan && draws == 70,
                isHoutei: ron && draws == 70, isChankan: ron && chankan);
            var result = WinningScoreEvaluator.Evaluate(new PlayerHand(hand, melds, win), context, extraHan: extra);
            return result?.ScoreResult.TotalPoints(seatWind == 1, true) ?? 0;
        }

        internal static int RedBit(int t) => t == 4 ? 1 : t == 13 ? 2 : t == 22 ? 4 : 0;

        internal int Distance(int[] counts) => targets.Analyze(counts).Cost - 1;
        internal ulong Improving(int[] counts) => targets.Analyze(counts).Draws;
        internal ulong PreservingCuts(int[] counts) => targets.Analyze(counts).Cuts;

        // Called only for a structural completion. A closed self-draw always
        // has menzen tsumo. An open hand can need a specific winning tile.
        private Candidate? Score(int[] thirteenCounts, int winningType)
        {
            stop.ThrowIfCancellationRequested();
            var (low, high) = Key(thirteenCounts);
            var key = (low, high, winningType);
            if (scores.TryGetValue(key, out Candidate? known)) return known;
            var hand = new List<TileId>(13);
            TileId? win = null;
            int extra = fixedBonus + bonus[winningType];
            for (int t = 0; t < 34; t++)
            {
                int needed = thirteenCounts[t];
                if (needed == 0 && t != winningType) continue;
                extra += needed * bonus[t];
                for (int copy = 0; copy < 4; copy++)
                {
                    var tile = ModelTileMapping.ToTile(t, copy);
                    if (exposed[tile.Value]) continue;
                    if (needed > 0) { hand.Add(tile); needed--; }
                    else if (t == winningType) { win = tile; break; }
                }
                if (needed != 0) throw new ArgumentException("Impossible hypothetical hand.");
            }
            if (!win.HasValue) throw new ArgumentException("Impossible hypothetical draw.");
            // Base hand for comparing continuations. Hidden bonuses are handled
            // as a distribution over unseen tiles, never by reading the wall.
            var result = WinningScoreEvaluator.Evaluate(new PlayerHand(hand, melds, win),
                new WinContext(win.Value, true, closed, seatWind, roundWind, isRiichi: AssumeRiichi),
                extraHan: extra);
            scores.Add(key, result);
            return result;
        }

        // Average over the unseen indicator, never looking up an actual hidden tile.
        // Cache the ordinary hand decomposition independently of the red inventory.
        internal bool AddPayout(int[] hand, int win, int red, int[] pool, Span<float> totals)
        {
            var candidate = Score(hand, win);
            if (candidate == null) return false;
            if (candidate.YakuResult.IsYakuman)
            {
                for (int i = 0; i < totals.Length; i++) totals[i] = candidate.TotalPoints;
                return true;
            }
            int redCount = (red & 1) + ((red >> 1) & 1) + ((red >> 2) & 1);
            int han = candidate.ScoreResult.Han + redCount;
            int fu = candidate.Fu;
            if (!AssumeRiichi || indicatorCount == 0)
            {
                for (int i = 0; i < totals.Length; i++) totals[i] = Payment(fu, han + i);
                return true;
            }
            Span<int> frequencies = stackalloc int[5];
            frequencies.Clear();
            int count = 0;
            for (int indicator = 0; indicator < 34; indicator++)
            {
                int available = pool[indicator] - (indicator == win ? 1 : 0);
                int target = Local1300V4Encoder.NextDora(indicator);
                int hits = hand[target] + (target == win ? 1 : 0);
                frequencies[hits] += available;
                count += available;
            }
            if (count == 0) return false;
            if (indicatorCount > 1)
            {
                // No imported statistics: sample unordered indicator sets analytically.
                // This differs from the reference's empirical multi-indicator prior.
                var weights = new double[indicatorCount + 1, indicatorCount * 4 + 1];
                weights[0, 0] = 1;
                for (int hits = 0; hits <= 4; hits++)
                {
                    for (int used = indicatorCount; used > 0; used--)
                    {
                        double ways = 1;
                        for (int take = 1; take <= Math.Min(frequencies[hits], used); take++)
                        {
                            ways *= (double)(frequencies[hits] - take + 1) / take;
                            for (int value = 0; value <= 4 * (used - take); value++)
                                weights[used, value + take * hits] += weights[used - take, value] * ways;
                        }
                    }
                }
                double sum = 0;
                for (int j = 0; j <= indicatorCount * 4; j++) sum += weights[indicatorCount, j];
                if (sum <= 0) return false;
                for (int i = 0; i < totals.Length; i++)
                    for (int j = 0; j <= indicatorCount * 4; j++)
                        if (weights[indicatorCount, j] > 0)
                            totals[i] += (float)(weights[indicatorCount, j] / sum) * Payment(fu, han + i + j);
                return true;
            }
            for (int i = 0; i < totals.Length; i++)
            {
                for (int hits = 0; hits <= 4; hits++)
                    if (frequencies[hits] > 0)
                        totals[i] += ((float)frequencies[hits] / count) * Payment(fu, han + i + hits);
            }
            return true;
        }

        private float Payment(int fu, int han)
        {
            var key = (fu, Math.Min(han, 13));
            if (payouts.TryGetValue(key, out var value)) return value;
            value = ScoreCalculator.Calculate(fu, key.Item2).TotalPoints(seatWind == 1, true);
            payouts.Add(key, value);
            return value;
        }

        internal static (ulong, ulong) Key(int[] counts)
        {
            ulong low = 0, high = 0;
            for (int i = 0; i < 17; i++)
            {
                low = (low << 3) | (uint)counts[i];
                high = (high << 3) | (uint)counts[i + 17];
            }
            return (low, high);
        }
    }

    public static partial class Local1300V4Encoder
    {
        internal static List<Meld> CollectOwnMelds(SeatFrame frame)
        {
            var mine = new List<Meld>();
            var river = new SeatRiver();
            foreach (var e in frame.History.Events)
            {
                if (e.Seat != frame.Observation.Seat) continue;
                if (e.Kind is VisibleEventKind.Chi or VisibleEventKind.Pon or VisibleEventKind.OpenKan
                    or VisibleEventKind.ClosedKan or VisibleEventKind.AddedKan)
                    RecordMeld(river, e, mine);
            }
            return mine;
        }
    }

    public static partial class HandAnalyzer
    {
        // Minimum additions to a complete target. The union across tied targets
        // identifies all progress draws and all discards preserving this distance.
        internal struct Target
        {
            internal int Cost;
            internal ulong Draws, Cuts;
            internal void Include(int cost, ulong draws, ulong cuts)
            {
                if (cost > Cost) return;
                if (cost < Cost) { Cost = cost; Draws = draws; Cuts = cuts; }
                else { Draws |= draws; Cuts |= cuts; }
            }
        }

        internal sealed class TargetSearch
        {
            private readonly Dictionary<ulong, Target[]> suits = new Dictionary<ulong, Target[]>();
            private readonly Dictionary<(ulong, ulong), Target> hands = new Dictionary<(ulong, ulong), Target>();
            private readonly ulong[] capacity = new ulong[4];
            private readonly int needed;
            private readonly CancellationToken stop;

            internal TargetSearch(int[] fixedCounts, int meldCount, CancellationToken token)
            {
                needed = 4 - meldCount;
                stop = token;
                for (int t = 0; t < 34; t++) capacity[t / 9] |= Copies(t % 9, 4 - fixedCounts[t]);
            }

            private static ulong Flatten(ulong bits)
            {
                bits |= bits >> 18;
                return (bits | (bits >> 9)) & Ranks;
            }

            private Target[] Suit(int group, int[] counts)
            {
                int shift = group * 9;
                ulong held = 0;
                for (int r = 0; r < (group == 3 ? 7 : 9); r++) held |= Copies(r, counts[shift + r]);
                ulong key = held | ((ulong)group << 36);
                if (suits.TryGetValue(key, out var hit)) return hit;
                var best = new Target[10];
                for (int i = 0; i < 10; i++) best[i].Cost = Infinity;
                foreach (var p in group == 3 ? HonorPatterns : NumberPatterns)
                {
                    if (p.Melds > needed || (p.Tiles & ~capacity[group]) != 0) continue;
                    ulong missing = p.Tiles & ~held;
                    int cost = BitCounts[missing & Ranks] + BitCounts[(missing >> 9) & Ranks]
                        + BitCounts[(missing >> 18) & Ranks] + BitCounts[missing >> 27];
                    best[p.Melds * 2 + p.Pair].Include(cost, missing, held & ~p.Tiles);
                }
                for (int i = 0; i < 10; i++)
                {
                    best[i].Draws = Flatten(best[i].Draws) << shift;
                    best[i].Cuts = Flatten(best[i].Cuts) << shift;
                }
                suits.Add(key, best);
                return best;
            }

            internal Target Analyze(int[] counts)
            {
                stop.ThrowIfCancellationRequested();
                var key = ForecastShapes.Key(counts);
                if (hands.TryGetValue(key, out var hit)) return hit;
                int last = 2 * needed + 1;
                Span<Target> work = stackalloc Target[20];
                var left = work.Slice(0, 10);
                var right = work.Slice(10, 10);
                Suit(0, counts).AsSpan().CopyTo(left);
                for (int g = 1; g <= 3; g++)
                {
                    var suit = Suit(g, counts);
                    for (int i = g == 3 ? last : 0; i <= last; i++)
                    {
                        right[i].Cost = Infinity;
                        // Odd index denotes that the pair has been supplied.
                        for (int j = 0; j <= i; j += (i & 1) == 0 ? 2 : 1)
                        {
                            ref var a = ref left[j];
                            ref var b = ref suit[i - j];
                            right[i].Include(a.Cost + b.Cost, a.Draws | b.Draws, a.Cuts | b.Cuts);
                        }
                    }
                    var tmp = left; left = right; right = tmp;
                }
                Target best = left[last];
                if (needed == 4) AddSpecials(counts, ref best);
                hands.Add(key, best);
                return best;
            }

            private static void AddSpecials(int[] counts, ref Target best)
            {
                int pairs = 0, distinct = 0, terminals = 0, terminalPairs = 0;
                ulong singles = 0, missing = 0, surplus = 0, presentOrphans = 0;
                ulong missingOrphans = 0, spareOrphans = 0, pairedOrphans = 0, other = 0;
                for (int i = 0; i < 34; i++)
                {
                    int n = counts[i];
                    ulong bit = 1UL << i;
                    if (n == 0) missing |= bit;
                    else distinct++;
                    if (n == 1) singles |= bit;
                    if (n >= 2) pairs++;
                    if (n > 2) surplus |= bit;
                    if (i < 27 && i % 9 != 0 && i % 9 != 8)
                    {
                        if (n > 0) other |= bit;
                        continue;
                    }
                    if (n == 0) missingOrphans |= bit;
                    else { terminals++; presentOrphans |= bit; }
                    if (n >= 2) { terminalPairs++; pairedOrphans |= bit; }
                    if (n > 2) spareOrphans |= bit;
                }
                best.Include(7 - pairs + Math.Max(0, 7 - distinct),
                    singles | (distinct < 7 ? missing : 0), surplus | (distinct > 7 ? singles : 0));
                best.Include(14 - terminals - Math.Min(1, terminalPairs),
                    missingOrphans | (terminalPairs == 0 ? presentOrphans : 0),
                    other | spareOrphans | (terminalPairs > 1 ? pairedOrphans : 0));
            }
        }
    }
}
