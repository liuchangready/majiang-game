using System;
using System.Collections.Generic;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class VisibleHistoryTests
    {
        private static readonly DecisionKey Key = new DecisionKey("round", 0, "decision");
        private static TileId[] Tiles(int start, int count)
        {
            var tiles = new TileId[count];
            for (int i = 0; i < count; i++) tiles[i] = new TileId(start + i);
            return tiles;
        }
        private static AiObservation Observation(IReadOnlyList<TileId> hand, int drawn = 13) => new AiObservation(
            "session", Key, 2, 3, 1000, RoundPhase.Discard, 0, 1, 0, 0, 0, 69,
            hand, new TileId(drawn), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(),
            Array.Empty<AiVisibleDiscard>(), new[] { new TileId(100) },
            new long[] { 25000, 25000, 25000, 25000 },
            new[] { new LegalActionOption(LegalActionKind.Discard, 0, new TileId(13), "discard") });
        private static VisibleHistory History(IReadOnlyList<VisibleEvent> events, long epoch = 2) =>
            new VisibleHistory("session", Key, epoch, 3, 1000, RoundPhase.Discard,
                new long[] { 25000, 25000, 25000, 25000 }, 0, events);

        [Fact]
        public void FrameReconstructsOwnInitialHandAndDealerDraw()
        {
            var initial = Tiles(0, 13);
            var events = new List<VisibleEvent> {
                new VisibleEvent(VisibleEventKind.Start, 0, initial),
                new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] { new TileId(13) }) };
            var history = History(events);
            var frame = new SeatFrame(Observation(Tiles(0, 14)), history);
            initial[0] = new TileId(120);
            events.Clear();
            Assert.Equal(2, frame.History.Events.Count);
            Assert.Equal(new TileId(0), frame.History.Events[0].Tiles[0]);
            Assert.Equal(4, frame.VisibleCounts[0]);
            Assert.Equal(1, frame.VisibleCounts[ModelTileMapping.FromTile(new TileId(100))]);
        }

        [Fact]
        public void WrongWindowOrUnexplainedHandIsRejected()
        {
            var events = new[] { new VisibleEvent(VisibleEventKind.Start, 0, Tiles(0, 13)),
                new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] { new TileId(13) }) };
            Assert.Throws<ArgumentException>(() => new SeatFrame(Observation(Tiles(0, 14)), History(events, 1)));
            Assert.Throws<ArgumentException>(() => new SeatFrame(Observation(Tiles(1, 14)), History(events)));
            Assert.Throws<ArgumentException>(() => new SeatFrame(Observation(Tiles(0, 14), 12), History(events)));
        }

        [Fact]
        public void PrivateNonDrawSwapPreservesDrawEvidence()
        {
            var events = new[] { new VisibleEvent(VisibleEventKind.Start, 0, Tiles(0, 13)),
                new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] { new TileId(13) }),
                new VisibleEvent(VisibleEventKind.PrivateHandDelta, 0, new[] { new TileId(0), new TileId(14) }) };
            var frame = new SeatFrame(Observation(Tiles(1, 14)), History(events));
            Assert.Equal(new TileId(13), frame.Observation.MyDrawnTileId);
            Assert.Throws<ArgumentException>(() => new SeatFrame(Observation(Tiles(1, 14), 14), History(events)));
        }

        [Fact]
        public void RejectsHiddenDrawAndMalformedEvent()
        {
            Assert.Throws<ArgumentException>(() => History(new[] {
                new VisibleEvent(VisibleEventKind.Start, 0, Tiles(0, 13)),
                new VisibleEvent(VisibleEventKind.Draw, 1, new[] { new TileId(60) }) }));
            Assert.Throws<ArgumentException>(() => new VisibleEvent(VisibleEventKind.Discard, 0, Array.Empty<TileId>()));
            Assert.Throws<ArgumentException>(() => new VisibleEvent(VisibleEventKind.Pon, 0, Tiles(0, 3)));
        }
    }
}
