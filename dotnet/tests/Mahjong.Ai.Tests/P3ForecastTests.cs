using System;
using System.Linq;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P3ForecastTests
    {
        private static SeatFrame Frame(int[] types, bool draw)
        {
            var copies = new int[34];
            TileId[] hand = types.Select(t => ModelTileMapping.ToTile(t, copies[t]++)).ToArray();
            int startCount = draw ? hand.Length - 1 : hand.Length;
            var key = new DecisionKey("forecast", 0, "decision");
            var actions = draw ? hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray() : new[] { new LegalActionOption(LegalActionKind.Pass, 0) };
            var observation = new AiObservation("s", key, 0, 0, 100, RoundPhase.Discard, 0, 1, 0, 0, 0, 69,
                hand, draw ? hand[hand.Length - 1] : (TileId?)null, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleDiscard>(),
                Array.Empty<TileId>(), new long[] {25000,25000,25000,25000}, actions);
            var events = draw ? new[] {new VisibleEvent(VisibleEventKind.Start, 0, hand.Take(startCount).ToArray()), new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] {hand[hand.Length - 1]})}
                : new[] {new VisibleEvent(VisibleEventKind.Start, 0, hand)};
            return new SeatFrame(observation, new VisibleHistory("s", key, 0, 0, 100, RoundPhase.Discard, new long[] {25000,25000,25000,25000}, 0, events));
        }

        [Fact]
        public void ThirteenTileReadyHandShowsObservedWait()
        {
            var frame = Frame(new[] {0,1,2,9,10,11,18,19,20,27,27,27,28}, false);
            var result = Local1300V4Encoder.Diagnose(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.Equal(new[] {28}, Enumerable.Range(0,34).Where(i => result.ReadRow(960)[i] == 1).ToArray());
            Assert.Equal(LayoutStatus.LayoutUnverified, result.Status);
            Assert.False(result.WasWritten(961));
        }

        [Fact]
        public void FourShantenSeparatesDiscardsThatRaiseShanten()
        {
            var frame = Frame(new[] {0,2,4,6,8,9,11,13,15,17,27,28,29,30}, true);
            var result = Local1300V4Encoder.Diagnose(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.Equal(new[] {3,7,9,10,12,13,14,16,17,27,28,29,30}, Enumerable.Range(0,34).Where(i => result.ReadRow(891)[i] == 1).ToArray());
            Assert.Equal(new[] {0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,26,27,28,29,30,31,32,33}, Enumerable.Range(0,34).Where(i => result.ReadRow(927)[i] == 1).ToArray());
        }
        [Fact]
        public void ReadyDiscardMatrixUsesDiscardAndDrawTileAxes()
        {
            var frame = Frame(new[] {0,1,2,9,10,11,18,19,20,27,27,27,28,8}, true);
            var result = Local1300V4Encoder.Diagnose(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.Equal(new[] {28}, Enumerable.Range(0,34).Where(i => result.ReadRow(899)[i] == 1).ToArray());
            Assert.Equal(new[] {8}, Enumerable.Range(0,34).Where(i => result.ReadRow(919)[i] == 1).ToArray());
            Assert.All(Enumerable.Range(925,34), row => Assert.All(result.ReadRow(row), value => Assert.Equal(0f, value)));
        }
    }
}
