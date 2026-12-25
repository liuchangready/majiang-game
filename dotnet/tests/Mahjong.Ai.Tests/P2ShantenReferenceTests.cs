using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;
using Mahjong.Domain.Rules;
using Xunit;

namespace Mahjong.Ai.Tests
{
    /// <summary>
    /// An independent small search space: enumerate complete hands, then count the
    /// minimum number of missing tiles. No production shanten recurrence is used.
    /// </summary>
    public sealed class P2ShantenReferenceTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void StandardDistanceMatchesCompleteHandEnumeration(int fixedGroups)
        {
            var random = new Random(2718 + fixedGroups);
            // Entirely one suit, or entirely honors. A group outside that family
            // has zero overlap and can be replaced with an unused in-family type.
            foreach (int start in new[] { 0, 9, 18, 27 })
            {
                int width = start == 27 ? 7 : 9;
                var targets = Targets(width, 4 - fixedGroups);
                Assert.NotEmpty(targets);
                for (int sample = 0; sample < 24; ++sample)
                {
                    var input = new int[34];
                    int size = 13 - 3 * fixedGroups + sample % 2;
                    for (int n = 0; n < size;)
                    {
                        int tile = random.Next(start, start + width);
                        if (input[tile] == 4) continue;
                        input[tile]++;
                        n++;
                    }
                    int expected = int.MaxValue;
                    foreach (int[] full in targets)
                    {
                        int need = 0;
                        for (int i = 0; i < width; ++i)
                            need += Math.Max(0, full[i] - input[i + start]);
                        expected = Math.Min(expected, need - 1);
                    }
                    var actual = HandAnalyzer.CalculateShanten(input, fixedGroups, TestContext.Current.CancellationToken);
                    Assert.True(expected == actual.Standard,
                        $"fixed={fixedGroups}, hand={string.Join(",", input)}, expected={expected}, actual={actual.Standard}");
                }
            }
        }

        private static List<int[]> Targets(int width, int groups)
        {
            var targets = new List<int[]>();
            var counts = new int[width];
            var sets = new List<int[]>();
            for (int i = 0; i < width; ++i)
            {
                sets.Add(new[] { i, i, i });
                if (width == 9 && i < 7) sets.Add(new[] { i, i + 1, i + 2 });
            }

            void AddSets(int from, int left)
            {
                if (left == 0)
                {
                    targets.Add((int[])counts.Clone());
                    return;
                }
                for (int k = from; k < sets.Count; ++k)
                {
                    var group = sets[k];
                    foreach (int tile in group) counts[tile]++;
                    if (counts[group[0]] <= 4 && counts[group[1]] <= 4 && counts[group[2]] <= 4)
                        AddSets(k, left - 1);
                    foreach (int tile in group) counts[tile]--;
                }
            }

            for (int pair = 0; pair < width; ++pair)
            {
                counts[pair] = 2;
                AddSets(0, groups);
                counts[pair] = 0;
            }
            return targets;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void MixedHandsAgreeWithDomainWaitsAndAnyLegalWinningDraw(int fixedGroups)
        {
            // Closed subhands of a legal regular shape, plus single mutations.
            // Use domain order here and map explicitly for the encoder.
            var winning = new[] { 0, 1, 2, 13, 14, 15, 24, 25, 26, 31, 31, 31, 29, 29 };
            var full = winning.Skip(fixedGroups * 3).ToArray();
            foreach (int removed in full.Distinct())
            {
                var partial = full.ToList();
                partial.Remove(removed);
                for (int step = -1; step < 5; ++step)
                {
                    var hand = partial.ToArray();
                    if (step >= 0) hand[step % hand.Length] = 4 + step * 5;
                    var counts = new int[34];
                    var closed = hand.Select(t => TileId.FromTypeIndex(t, counts[t]++)).ToArray();
                    var input = new int[34];
                    for (int i = 0; i < 34; ++i) input[ModelTileMapping.FromDomainType(i)] = counts[i];
                    var waits = HandDecomposer.CalculateWaits(closed);
                    var result = HandAnalyzer.CalculateShanten(input, fixedGroups, TestContext.Current.CancellationToken);
                    Assert.Equal(waits.Count != 0, result.Minimum == 0);
                    if (step == -1) Assert.Contains(removed, waits);
                    foreach (int wait in waits)
                    {
                        int index = ModelTileMapping.FromDomainType(wait);
                        input[index]++;
                        Assert.Equal(-1, HandAnalyzer.CalculateShanten(input, fixedGroups, TestContext.Current.CancellationToken).Minimum);
                        input[index]--;
                    }
                }
            }
        }

        [Theory]
        [InlineData(0, 0, 0, 0, 8, 8, 9, 9, 17, 17, 18, 18, 26)]
        [InlineData(0, 8, 9, 17, 18, 26, 27, 28, 29, 30, 31, 32, 33)]
        [InlineData(0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 8, 8)]
        [InlineData(27, 27, 27, 27, 28, 28, 28, 29, 29, 29, 30, 30, 30)]
        public void EveryAvailableDrawMatchesTheRuleEngine(params int[] domainTypes)
        {
            var counts = new int[34];
            var closed = domainTypes.Select(t => TileId.FromTypeIndex(t, counts[t]++)).ToArray();
            var expected = HandDecomposer.CalculateWaits(closed);
            var input = new int[34];
            for (int i = 0; i < 34; ++i) input[ModelTileMapping.FromDomainType(i)] = counts[i];
            Assert.Equal(expected.Count != 0, HandAnalyzer.CalculateShanten(input, 0, TestContext.Current.CancellationToken).Minimum == 0);
            for (int i = 0; i < 34; ++i)
            {
                if (counts[i] == 4) continue;
                int index = ModelTileMapping.FromDomainType(i);
                input[index]++;
                Assert.Equal(expected.Contains(i), HandAnalyzer.CalculateShanten(input, 0, TestContext.Current.CancellationToken).Minimum == -1);
                input[index]--;
            }
        }
    }
}
