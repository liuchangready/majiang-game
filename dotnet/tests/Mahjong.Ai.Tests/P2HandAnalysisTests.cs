using System;
using System.Linq;
using System.Threading;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P2HandAnalysisTests
    {
        private static int[] Counts(params int[] types)
        {
            var counts = new int[34];
            foreach (int type in types) counts[type]++;
            return counts;
        }
        [Fact]
        public void StandardWinningAndReadyHands()
        {
            int[] hand = Counts(0,1,2, 3,4,5, 9,10,11, 18,19,20, 27,27);
            Assert.Equal(-1, HandAnalyzer.CalculateShanten(hand, 0, TestContext.Current.CancellationToken).Standard);
            hand[27]--;
            Assert.Equal(0, HandAnalyzer.CalculateShanten(hand, 0, TestContext.Current.CancellationToken).Standard);
        }
        [Fact]
        public void FourCopiesCannotSupplyFifth()
        {
            int[] hand = Counts(0,0,0,0, 9,10,11, 12,13,14, 18,19,20);
            Assert.Equal(1, HandAnalyzer.CalculateShanten(hand, 0, TestContext.Current.CancellationToken).Standard);
        }
        [Fact]
        public void SevenPairsHonorsProjectRuleAndReportsDistinctVariant()
        {
            int[] hand = Counts(0,0,0,0, 3,3, 9,9, 12,12, 20,20, 30,30);
            ShantenResult result = HandAnalyzer.CalculateShanten(hand, 0, TestContext.Current.CancellationToken);
            Assert.Equal(-1, result.SevenPairs);
            Assert.Equal(1, result.DistinctSevenPairs);
        }
        [Fact]
        public void OrphansAndMeldRestriction()
        {
            int[] hand = Counts(0,8,9,17,18,26,27,28,29,30,31,32,33);
            Assert.Equal(0, HandAnalyzer.CalculateShanten(hand, 0, TestContext.Current.CancellationToken).ThirteenOrphans);
            int[] open = Counts(0,1,2,9,10,11,18,19,20,27);
            ShantenResult result = HandAnalyzer.CalculateShanten(open, 1, TestContext.Current.CancellationToken);
            Assert.Null(result.SevenPairs);
            Assert.Null(result.ThirteenOrphans);
        }
        [Fact]
        public void InvalidAndCancelledInputsFail()
        {
            Assert.Throws<ArgumentException>(() => HandAnalyzer.CalculateShanten(new int[33], 0, TestContext.Current.CancellationToken));
            Assert.Throws<ArgumentException>(() => HandAnalyzer.CalculateShanten(new int[34], 0, TestContext.Current.CancellationToken));
            Assert.Throws<ArgumentOutOfRangeException>(() => HandAnalyzer.CalculateShanten(new int[34], 5, TestContext.Current.CancellationToken));
            using var source = new CancellationTokenSource();
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => HandAnalyzer.CalculateShanten(Counts(0,1,2,3,4,5,6,7,8,9,10,11,12), 0, source.Token));
        }
        [Fact]
        public void DiscardsPreserveCandidateIdentityAndVisibility()
        {
            TileId[] initial = Enumerable.Range(0, 13).Select(i => new TileId(i)).ToArray();
            TileId draw = new TileId(13);
            TileId[] hand = initial.Concat(new[] { draw }).ToArray();
            var key = new DecisionKey("round", 0, "decision");
            var actions = new[] { new LegalActionOption(LegalActionKind.Tsumo, 0),
                new LegalActionOption(LegalActionKind.Discard, 0, draw),
                new LegalActionOption(LegalActionKind.Riichi, 0, initial[0]) };
            var observation = new AiObservation("s", key, 0, 0, 100, RoundPhase.Discard, 0, 1, 0, 0, 0, 60,
                hand, draw, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleDiscard>(),
                Array.Empty<TileId>(), new long[] { 25000,25000,25000,25000 }, actions);
            var history = new VisibleHistory("s", key, 0, 0, 100, RoundPhase.Discard, new long[] { 25000,25000,25000,25000 }, 0,
                new[] { new VisibleEvent(VisibleEventKind.Start, 0, initial), new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] { draw }) });
            var frame = new SeatFrame(observation, history);
            SeatAnalysis result = HandAnalyzer.Analyze(frame, TestContext.Current.CancellationToken);
            Assert.Null(result.Draws);
            Assert.Equal(new[] { 1, 2 }, result.DiscardCandidates.Select(x => x.CandidateIndex));
            Assert.Same(actions[1], result.DiscardCandidates[0].Action);
            Assert.DoesNotContain(result.DiscardCandidates[1].Draws.Tiles, x => x.ModelType == ModelTileMapping.FromTile(initial[0]));
            Assert.NotNull(GoalAnalyzer.AnalyzeDiscard(frame, 1, TestContext.Current.CancellationToken));
            Assert.Throws<ArgumentException>(() => GoalAnalyzer.AnalyzeDiscard(frame, 0, TestContext.Current.CancellationToken));
        }
    }
}
