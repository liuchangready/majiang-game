using System;
using System.Linq;
using System.Threading;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P31MultiStepTests
    {
        private static SeatFrame Frame(int[] types, bool draw)
        {
            var copies = new int[34];
            TileId[] hand = types.Select(t => ModelTileMapping.ToTile(t, copies[t]++)).ToArray();
            var key = new DecisionKey("p31", 0, "decision");
            var actions = draw ? hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray() : new[] { new LegalActionOption(LegalActionKind.Pass, 0) };
            var observation = new AiObservation("s", key, 0, 0, 100, RoundPhase.Discard, 0, 1, 0, 0, 0, 69,
                hand, draw ? hand[hand.Length - 1] : (TileId?)null, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleDiscard>(),
                Array.Empty<TileId>(), new long[] {25000,25000,25000,25000}, actions);
            var events = draw ? new[] {new VisibleEvent(VisibleEventKind.Start, 0, hand.Take(hand.Length - 1).ToArray()), new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] {hand[hand.Length - 1]})}
                : new[] {new VisibleEvent(VisibleEventKind.Start, 0, hand)};
            return new SeatFrame(observation, new VisibleHistory("s", key, 0, 0, 100, RoundPhase.Discard, new long[] {25000,25000,25000,25000}, 0, events));
        }
        private static int[] Counts(int[] types) { var c = new int[34]; foreach (int t in types) c[t]++; return c; }

        [Fact]
        public void ReadyHandUsesDecliningDenominators()
        {
            int[] types = {0,1,2,9,10,11,18,19,20,27,27,27,28};
            int[] hand = Counts(types), pool = hand.Select(x => 4 - x).ToArray();
            var shapes = new ForecastShapes(Frame(types, false), CancellationToken.None);
            var result = MultiStepForecast.Calculate(hand, pool, 0, shapes, 3, CancellationToken.None);
            Assert.True(result.Covered);
            var curve = result.Curves[-1];
            Assert.Equal(1, curve.Ready[0]);
            double miss = (120.0 / 123) * (119.0 / 122) * (118.0 / 121);
            Assert.Equal(1 - miss, curve.Win[0], 10);
            Assert.Equal(3.0 / 121, curve.Win[2], 10);
        }

        [Fact]
        public void FourteenTileOnlyReturnsPermittedPreservingCuts()
        {
            int[] types = {0,1,2,9,10,11,18,19,20,27,27,27,28,8};
            int[] hand = Counts(types), pool = hand.Select(x => 4 - x).ToArray();
            var shapes = new ForecastShapes(Frame(types, true), CancellationToken.None);
            var result = MultiStepForecast.Calculate(hand, pool, 1UL << 8, shapes, 2, CancellationToken.None);
            Assert.True(result.Covered);
            Assert.Equal(new[] {8}, result.Curves.Keys.ToArray());
        }

        [Fact]
        public void LimitAndCancellationNeverProducePartialCurves()
        {
            int[] types = {0,1,2,9,10,11,18,19,20,27,27,27,28};
            int[] hand = Counts(types), pool = hand.Select(x => 4 - x).ToArray();
            var shapes = new ForecastShapes(Frame(types, false), CancellationToken.None);
            var result = MultiStepForecast.Calculate(hand, pool, 0, shapes, 3, CancellationToken.None, 1);
            Assert.False(result.Covered);
            Assert.Empty(result.Curves);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => MultiStepForecast.Calculate(hand, pool, 0, shapes, 3, cts.Token));
        }
    }
}
