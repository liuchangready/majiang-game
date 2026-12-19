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

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void MatchesHandDiscardWithDrawMergeOrPostMeldWithoutDraw(bool hasDraw)
        {
            var before = P43TestData.PlayerSnapshot();
            if (!hasDraw)
            {
                before.PrivateView.ClearDrawnTileId();
                while (before.PrivateView.ClosedTiles.Count > 11) before.PrivateView.ClosedTiles.RemoveAt(before.PrivateView.ClosedTiles.Count - 1);
                before.PublicView.Board.Players[0].HandCount = 11;
            }
            var after = before.Clone();
            after.StateVersion = 6;
            after.EventSeq = 106;
            after.Cursor.ProjectionSeq++;
            after.PrivateView.ClosedTiles.Remove(4);
            if (hasDraw)
            {
                after.PrivateView.ClosedTiles.Add(13);
                after.PrivateView.ClearDrawnTileId();
            }
            after.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 4, TurnNumber = 6 });
            var evt = Discard(4);
            Assert.Same(evt, V3ConfirmedDiscard.Find(Project(before), Project(after), new[] { evt }));
            Assert.Null(V3ConfirmedDiscard.Find(Project(before), Project(after), new[] { Discard(4, 107) }));
            after.PrivateView.ClosedTiles.Add(14);
            Assert.Null(V3ConfirmedDiscard.Find(Project(before), Project(after), new[] { evt }));
        }

        [Fact]
        public void OpponentDiscardRequiresPublicEventAndMatchingAppendedRiver()
        {
            var before = P43TestData.PlayerSnapshot();
            var after = before.Clone();
            after.StateVersion = 6;
            after.EventSeq = 106;
            after.Cursor.ProjectionSeq++;
            after.PublicView.Board.Players[1].Discards.Add(new DiscardView { TileId = 72, TurnNumber = 6 });
            var evt = Discard(72, 106, 1);
            Assert.Same(evt, V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { evt }));
            Assert.Null(V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { Discard(73, 106, 1) }));
            Assert.Null(V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { Discard(72, 107, 1) }));
            Assert.Null(V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { evt, evt }));
            var privateEvent = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.TileDiscarded,
                ConfirmedEventVisibility.Private, 1, 1, 72);
            Assert.Null(V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { privateEvent }));
        }

        [Fact]
        public void OwnDrawRequiresPrivateOwnerEventAndUnchangedClosedEntities()
        {
            var before = P43TestData.PlayerSnapshot();
            before.PrivateView.ClearDrawnTileId();
            var after = before.Clone();
            after.StateVersion = 6; after.EventSeq = 106; after.Cursor.ProjectionSeq++;
            after.PrivateView.DrawnTileId = 13;
            var evt = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.TileDrawn,
                ConfirmedEventVisibility.Private, 0, 0, 13);
            Assert.Same(evt, V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { evt }));
            var rinshan = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.RinshanDraw,
                ConfirmedEventVisibility.Private, 0, 0, 13);
            Assert.Same(rinshan, V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { rinshan }));
            Assert.Null(V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { evt, rinshan }));
            var wrongRinshan = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.RinshanDraw,
                ConfirmedEventVisibility.Private, 0, 0, 14);
            Assert.Null(V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { wrongRinshan }));
            Assert.Null(V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { evt, evt }));
            var other = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.TileDrawn,
                ConfirmedEventVisibility.Private, 1, 0, 13);
            Assert.Null(V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { other }));
            after.PrivateView.ClosedTiles.Remove(0);
            Assert.Null(V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { evt }));
        }

        [Fact]
        public void OpponentDrawRequiresAnExplicitPublicEventAndCountChange()
        {
            var before = P43TestData.PlayerSnapshot();
            var after = before.Clone(); after.StateVersion = 6; after.EventSeq = 106; after.Cursor.ProjectionSeq++;
            after.PublicView.Board.Players[1].HandCount = 14;
            var evt = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.TileDrawn,
                ConfirmedEventVisibility.Public, -1, 1, null);
            Assert.Same(evt, V3ConfirmedDiscard.FindPublicDraw(Project(before), Project(after), new[] { evt }));
            Assert.Null(V3ConfirmedDiscard.FindPublicDraw(Project(before), Project(after), Array.Empty<ConfirmedVisibleEvent>()));
            Assert.Null(V3ConfirmedDiscard.FindPublicDraw(Project(before), Project(after), new[] { evt, evt }));
            var privateEvent = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.TileDrawn,
                ConfirmedEventVisibility.Private, 1, 1, null);
            Assert.Null(V3ConfirmedDiscard.FindPublicDraw(Project(before), Project(after), new[] { privateEvent }));
            after.PublicView.Board.Players[1].HandCount = 13;
            Assert.Null(V3ConfirmedDiscard.FindPublicDraw(Project(before), Project(after), new[] { evt }));
        }
    }
}
