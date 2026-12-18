using System;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.Table;
using Xunit;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class V3ConfirmedDiscardTests
    {
        [Fact]
        public void DispatchDoesNotFallbackForFilteredTypedBatchesOrRejectedInteraction()
        {
            Assert.Equal(V3VisualSource.None, V3VisualDispatch.Select(false, false, true, true, true));
            Assert.Equal(V3VisualSource.None, V3VisualDispatch.Select(true, true, true, true, true));
            Assert.Equal(V3VisualSource.None, V3VisualDispatch.Select(true, false, true, false, true));
            Assert.Equal(V3VisualSource.TypedEvents, V3VisualDispatch.Select(true, false, true, true, true));
            Assert.Equal(V3VisualSource.Difference, V3VisualDispatch.Select(true, false, false, false, true));
            Assert.Equal(V3VisualSource.None, V3VisualDispatch.Select(true, false, false, false, false));
        }
        private static PlayerTableViewState Project(PlayerSnapshot snapshot) =>
            new PlayerTableProjectionMapper(new ManualTableClock()).Project(P43TestData.View(snapshot));

        private static (PlayerTableViewState before, PlayerTableViewState after) Pair(uint discarded = 13)
        {
            var before = P43TestData.PlayerSnapshot();
            var after = before.Clone();
            after.StateVersion = 6;
            after.EventSeq = 106;
            after.Cursor.ProjectionSeq++;
            after.PrivateView.ClearDrawnTileId();
            after.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = discarded, TurnNumber = 6 });
            return (Project(before), Project(after));
        }

        private static ConfirmedVisibleEvent Discard(uint tile = 13, ulong seq = 106, int seat = 0) =>
            new ConfirmedVisibleEvent(seq, 0, ConfirmedVisibleEventKind.TileDiscarded,
                ConfirmedEventVisibility.Public, -1, seat, tile);

        [Fact]
        public void RequiresMatchingEntityEventAndAppendedRiver()
        {
            var pair = Pair();
            var evt = Discard();
            Assert.Same(evt, V3ConfirmedDiscard.Find(pair.before, pair.after, new[] { evt }));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, pair.after, Array.Empty<ConfirmedVisibleEvent>()));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, pair.after, new[] { Discard(12) }));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, pair.after, new[] { Discard(seq: 105) }));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, pair.after, new[] { Discard(seat: 1) }));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, pair.after, new[] { evt, evt }));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, pair.before, new[] { evt }));
            var wrongRiver = Pair(12);
            Assert.Null(V3ConfirmedDiscard.Find(wrongRiver.before, wrongRiver.after, new[] { evt }));
        }

        [Fact]
        public void BatchMayContainOtherFactsButCannotRevealAnUnauthorizedHand()
        {
            var pair = Pair();
            var other = new ConfirmedVisibleEvent(106, 1, ConfirmedVisibleEventKind.PonDeclared,
                ConfirmedEventVisibility.Public, -1, 2, 24);
            var evt = Discard();
            Assert.Same(evt, V3ConfirmedDiscard.Find(pair.before, pair.after, new[] { other, evt }));
            var noPrivate = Project(P43TestData.PlayerSnapshot(includePrivate: false));
            Assert.Null(V3ConfirmedDiscard.Find(noPrivate, pair.after, new[] { evt }));
            Assert.Null(V3ConfirmedDiscard.Find(pair.before, noPrivate, new[] { evt }));
        }
    }
}
