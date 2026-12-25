using System;
using System.Collections.Generic;
using System.Threading;

namespace Mahjong.Ai
{
    public sealed class ShantenResult
    {
        internal ShantenResult(int standard, int? sevenPairs, int? thirteenOrphans, int? distinctSevenPairs)
        {
            Standard = standard;
            SevenPairs = sevenPairs;
            ThirteenOrphans = thirteenOrphans;
            DistinctSevenPairs = distinctSevenPairs;
            Minimum = Math.Min(standard, Math.Min(sevenPairs ?? int.MaxValue, thirteenOrphans ?? int.MaxValue));
        }
        public int Standard { get; }
        /// <summary>Project rules count four identical tiles as two pairs.</summary>
        public int? SevenPairs { get; }
        public int? ThirteenOrphans { get; }
        /// <summary>Separate model compatibility value. Does not participate in Minimum.</summary>
        public int? DistinctSevenPairs { get; }
        public int Minimum { get; }
    }

    /// <summary>Structural distance from complete hands. Counts use model tile order.</summary>
    public static partial class HandAnalyzer
    {
        // Four nine-bit layers represent the first, second, third and fourth copy
        // of each rank. Honors use the first seven ranks. A missing copy is a set
        // bit in the target which is absent from the concealed hand.
        private const int Width = 9;
        private const int Ranks = (1 << Width) - 1;
        private static readonly byte[] BitCounts = BuildBitCounts();

        private static byte[] BuildBitCounts()
        {
            var counts = new byte[Ranks + 1];
            for (int i = 1; i <= Ranks; i++)
                counts[i] = (byte)(counts[i / 2] + i % 2);
            return counts;
        }

        private static ulong Copies(int rank, int count)
        {
            ulong bits = 0;
            for (int layer = 0; layer < count; layer++)
                bits |= 1UL << (layer * Width + rank);
            return bits;
        }

        private readonly struct Pattern
        {
            internal Pattern(int melds, int pair, ulong tiles)
            {
                Melds = melds;
                Pair = pair;
                Tiles = tiles;
            }

            internal int Melds { get; }
            internal int Pair { get; }
            internal ulong Tiles { get; }
        }

        // A draw reduces the distance by at most one. It improves the hand exactly
        // when some tied minimum-cost completion needs that rank.
        private struct Distance
        {
            internal int Cost;
            internal ulong Missing;

            internal void Consider(int cost, ulong missing)
            {
                if (cost < Cost)
                {
                    Cost = cost;
                    Missing = missing;
                }
                else if (cost == Cost)
                {
                    Missing |= missing;
                }
            }
        }

        // These tables contain only universal legal shapes, never observations or per-round state.
        private static readonly Pattern[] NumberPatterns = MakePatterns(9, true);
        private static readonly Pattern[] HonorPatterns = MakePatterns(7, false);
        private static readonly int[] Orphans = { 0, 8, 9, 17, 18, 26, 27, 28, 29, 30, 31, 32, 33 };
        private const int Infinity = 1000;

        private static Pattern[] MakePatterns(int size, bool number)
        {
            var shapes = new List<int[]>();
            for (int i = 0; i < size; i++) shapes.Add(new[] { i, i, i });
            if (number)
                for (int i = 0; i < 7; i++) shapes.Add(new[] { i, i + 1, i + 2 });
            var output = new List<Pattern>();
            var seen = new HashSet<ulong>();
            var counts = new byte[size];
            void Visit(int start, int melds)
            {
                void Record(int pair)
                {
                    ulong bits = 0;
                    for (int rank = 0; rank < size; rank++)
                        bits |= Copies(rank, counts[rank]);
                    // The number of tiles uniquely fixes the group count and pair flag.
                    if (seen.Add(bits)) output.Add(new Pattern(melds, pair, bits));
                }
                Record(0);
                for (int i = 0; i < size; i++)
                {
                    if (counts[i] > 2) continue;
                    counts[i] += 2;
                    Record(1);
                    counts[i] -= 2;
                }
                if (melds == 4) return;
                for (int i = start; i < shapes.Count; i++)
                {
                    int[] s = shapes[i];
                    counts[s[0]]++;
                    counts[s[1]]++;
                    counts[s[2]]++;
                    if (counts[s[0]] <= 4 && counts[s[1]] <= 4 && counts[s[2]] <= 4) Visit(i, melds + 1);
                    counts[s[0]]--;
                    counts[s[1]]--;
                    counts[s[2]]--;
                }
            }
            Visit(0, 0);
            return output.ToArray();
        }

        /// <summary>Shape-only input. Use Analyze(frame) to account for the exact tiles in fixed groups.</summary>
        public static ShantenResult CalculateShanten(IReadOnlyList<int> counts, int fixedMeldCount, CancellationToken cancellationToken = default)
        {
            var copy = Validate(counts, fixedMeldCount);
            return Calculate(copy, fixedMeldCount, new int[34], cancellationToken).Shanten;
        }

        // The caller supplies a validated 13-tile-equivalent post-call copy.
        internal static ShantenResult AfterCallDiscard(int[] counts, int melds, int[] fixedCounts, CancellationToken token)
            => Calculate(counts, melds, fixedCounts, token).Shanten;

        private static int[] Validate(IReadOnlyList<int> counts, int melds)
        {
            if (counts == null) throw new ArgumentNullException(nameof(counts));
            if (counts.Count != 34) throw new ArgumentException("Expected 34 model tile counts.", nameof(counts));
            if (melds < 0 || melds > 4) throw new ArgumentOutOfRangeException(nameof(melds));
            int total = 0;
            var result = new int[34];
            for (int i = 0; i < 34; i++)
            {
                if (counts[i] < 0 || counts[i] > 4) throw new ArgumentOutOfRangeException(nameof(counts));
                result[i] = counts[i];
                total += counts[i];
            }
            int thirteen = 13 - melds * 3;
            if (total != thirteen && total != thirteen + 1) throw new ArgumentException("Expected an equivalent 13- or 14-tile hand.", nameof(counts));
            return result;
        }

        private static Distance[,] NewDistances()
        {
            var result = new Distance[5, 2];
            for (int m = 0; m <= 4; m++)
                for (int pair = 0; pair <= 1; pair++)
                    result[m, pair].Cost = Infinity;
            return result;
        }

        private static Distance[,] SuitDistances(int group, int[] hand, int[] fixedCounts, int needed,
            Dictionary<ulong, Distance[,]>? cache)
        {
            int start = group * Width;
            int size = group == 3 ? 7 : Width;
            ulong held = 0;
            ulong capacity = 0;
            for (int i = 0; i < size; i++)
            {
                held |= Copies(i, hand[start + i]);
                capacity |= Copies(i, 4 - fixedCounts[start + i]);
            }

            // Cache lives for ONE call to Analyze. Fixed groups never change in
            // hypothetical discards. Keep suits distinct because Missing is global.
            ulong key = held | ((ulong)group << (4 * Width));
            if (cache != null && cache.TryGetValue(key, out var hit)) return hit;

            var best = NewDistances();
            foreach (Pattern pattern in group == 3 ? HonorPatterns : NumberPatterns)
            {
                if (pattern.Melds > needed || (pattern.Tiles & ~capacity) != 0) continue;
                ulong missing = pattern.Tiles & ~held;
                int cost = BitCounts[missing & Ranks] + BitCounts[(missing >> Width) & Ranks] +
                    BitCounts[(missing >> (2 * Width)) & Ranks] + BitCounts[missing >> (3 * Width)];
                best[pattern.Melds, pattern.Pair].Consider(cost, missing);
            }

            for (int m = 0; m <= needed; m++)
            {
                for (int pair = 0; pair <= 1; pair++)
                {
                    // Fold the four copy layers into a global 34-type mask.
                    ulong bits = best[m, pair].Missing;
                    bits |= bits >> (2 * Width);
                    bits |= bits >> Width;
                    best[m, pair].Missing = (bits & Ranks) << start;
                }
            }
            cache?.Add(key, best);
            return best;
        }

        private static (ShantenResult Shanten, ulong Improving) Calculate(int[] counts, int fixedMelds,
            int[] fixedCounts, CancellationToken stop, Dictionary<ulong, Distance[,]>? cache = null)
        {
            stop.ThrowIfCancellationRequested();
            int needed = 4 - fixedMelds;
            var dp = NewDistances();
            dp[0, 0].Cost = 0;
            for (int group = 0; group < 4; group++)
            {
                stop.ThrowIfCancellationRequested();
                var best = SuitDistances(group, counts, fixedCounts, needed, cache);
                var next = NewDistances();
                for (int m = 0; m <= needed; m++)
                for (int p = 0; p <= 1; p++)
                {
                    var prior = dp[m, p];
                    if (prior.Cost == Infinity) continue;
                    for (int n = 0; n + m <= needed; n++)
                    for (int q = 0; q + p <= 1; q++)
                    {
                        var suit = best[n, q];
                        if (suit.Cost == Infinity) continue;
                        next[m + n, p + q].Consider(prior.Cost + suit.Cost, prior.Missing | suit.Missing);
                    }
                }
                dp = next;
            }

            int standard = dp[needed, 1].Cost - 1;
            int? seven = null, orphans = null, distinctSeven = null;
            ulong pairDraws = 0;
            ulong orphanDraws = 0;
            if (fixedMelds == 0)
            {
                int pairs = 0, distinct = 0, pairUnits = 0, uniqueOrphans = 0;
                bool orphanPair = false;
                for (int i = 0; i < 34; i++)
                {
                    if (counts[i] > 0) distinct++;
                    if (counts[i] >= 2) pairs++;
                    pairUnits += counts[i] / 2;
                    if (counts[i] % 2 == 1) pairDraws |= 1UL << i;
                }
                foreach (int i in Orphans)
                {
                    if (counts[i] > 0) uniqueOrphans++;
                    if (counts[i] >= 2) orphanPair = true;
                }
                foreach (int i in Orphans)
                    if (counts[i] == 0 || !orphanPair) orphanDraws |= 1UL << i;
                seven = 6 - pairUnits;
                distinctSeven = 6 - pairs + Math.Max(0, 7 - distinct);
                orphans = 13 - uniqueOrphans - (orphanPair ? 1 : 0);
            }

            var result = new ShantenResult(standard, seven, orphans, distinctSeven);
            ulong improving = standard == result.Minimum ? dp[needed, 1].Missing : 0;
            if (seven == result.Minimum) improving |= pairDraws;
            if (orphans == result.Minimum) improving |= orphanDraws;
            return (result, improving);
        }
    }
}
