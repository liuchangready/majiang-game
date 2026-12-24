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

        [Fact]
        public void SettlementExpiryRequiresCurrentRoundOrdinalAndContinuousOwnerAuthority()
        {
            var before = P43TestData.PlayerSnapshot();
            var groups = before.PrivateView.Cheat.TileMark.Groups;
            groups.Clear();
            TileMarkGroupView Group(string id, string round, int created, int expires, params uint[] tiles)
            {
                var g = new TileMarkGroupView { GroupId = id, CreatedRoundId = round, CreatedRoundOrdinal = created, ExpiresAfterRoundOrdinal = expires };
                foreach (uint tile in tiles) g.Tiles.Add(new MarkedTileView { TileId = tile, Area = "OWN_HAND", Seat = 0 });
                return g;
            }
            groups.Add(Group("due", "old-round", 1, 4, 0, 1, 2, 3));
            groups.Add(Group("later", "other-round", 2, 5, 4, 5, 6, 7));
            groups.Add(Group("anchor", before.RoundId, 4, 7, 8, 9, 10, 11));
            var after = before.Clone(); after.StateVersion++; after.EventSeq++;
            after.PublicView.Board.Phase = GamePhase.RoundEnd; after.PublicView.SettlementRoundId = after.RoundId;
            Assert.Equal(new uint[] { 0, 1, 2, 3 }, V3ConfirmedMarkExpiry.Find(Project(before), Project(after), false));
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), Project(after), true));
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(after), Project(after), false));
            var noAnchor = after.Clone(); noAnchor.PrivateView.Cheat.TileMark.Groups.RemoveAt(2);
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), Project(noAnchor), false));
            var authority = new Mahjong.Contracts.LocalWallPositionView(0, 1, new uint[] { 0 }, 0, 0, 4);
            var authorizedNoAnchor = new PlayerTableProjectionMapper(new ManualTableClock()).Project(P43TestData.View(noAnchor, localWallPositions: authority));
            Assert.Equal(new uint[] { 0, 1, 2, 3 }, V3ConfirmedMarkExpiry.Find(Project(before), authorizedNoAnchor, false));
            var conflicting = new Mahjong.Contracts.LocalWallPositionView(0, 1, new uint[] { 0 }, 0, 0, 5);
            var conflictingView = new PlayerTableProjectionMapper(new ManualTableClock()).Project(P43TestData.View(after, localWallPositions: conflicting));
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), conflictingView, false));
            var cleared = after.Clone(); cleared.PrivateView.Cheat.TileMark.Groups.RemoveAt(0);
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), Project(cleared), false));
            var wrongSettlement = after.Clone(); wrongSettlement.PublicView.SettlementRoundId = "other";
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), Project(wrongSettlement), false));
            var switched = after.Clone(); switched.PrivateView.Control.ControlEpoch++;
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), Project(switched), false));
            var nextRound = after.Clone(); nextRound.RoundId = "another-round";
            Assert.Empty(V3ConfirmedMarkExpiry.Find(Project(before), Project(nextRound), false));
        }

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
        public void OpponentDiscardCanFollowPublicMeldAtAnotherOrdinal()
        {
            var before = P43TestData.PlayerSnapshot();
            var after = before.Clone();
            after.StateVersion = 6; after.EventSeq = 106; after.Cursor.ProjectionSeq++;
            after.PublicView.Board.Players[1].Melds.Add(new MeldView {
                Type = MeldType.Chi, FromSeat = 0, CalledTileId = 4, TileIds = { 0, 4, 8 } });
            after.PublicView.Board.Players[1].Discards.Add(new DiscardView { TileId = 72, TurnNumber = 6 });
            var call = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.ChiDeclared,
                ConfirmedEventVisibility.Public, -1, 1, 4);
            var discard = new ConfirmedVisibleEvent(106, 1, ConfirmedVisibleEventKind.TileDiscarded,
                ConfirmedEventVisibility.Public, -1, 1, 72);
            Assert.Same(discard, V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { call, discard }));
            Assert.Null(V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), new[] { call }));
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
        public void BatchCanIndependentlyConfirmOpponentDiscardAndLaterPrivateDraw()
        {
            var before = P43TestData.PlayerSnapshot();
            before.PrivateView.ClearDrawnTileId();
            var after = before.Clone();
            after.StateVersion = 6; after.EventSeq = 106; after.Cursor.ProjectionSeq++;
            after.PrivateView.DrawnTileId = 13;
            after.PublicView.Board.Players[3].Discards.Add(new DiscardView { TileId = 72, TurnNumber = 6 });
            var call = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.ChiDeclared, ConfirmedEventVisibility.Public, -1, 3, 4);
            var discard = new ConfirmedVisibleEvent(106, 1, ConfirmedVisibleEventKind.TileDiscarded, ConfirmedEventVisibility.Public, -1, 3, 72);
            var draw = new ConfirmedVisibleEvent(106, 2, ConfirmedVisibleEventKind.TileDrawn, ConfirmedEventVisibility.Private, 0, 0, 13);
            var facts = new[] { call, discard, draw };
            Assert.Same(discard, V3ConfirmedDiscard.FindOpponent(Project(before), Project(after), facts));
            Assert.Same(draw, V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), facts));
            var otherSeatDraw = new ConfirmedVisibleEvent(106, 2, ConfirmedVisibleEventKind.TileDrawn, ConfirmedEventVisibility.Private, 1, 1, 13);
            Assert.Null(V3ConfirmedDiscard.FindOwnDraw(Project(before), Project(after), new[] { call, discard, otherSeatDraw }));
        }

        [Fact]
        public void ReservationDeliveryRequiresNormalPrivateDrawAndConsumedReservation()
        {
            var before = P43TestData.PlayerSnapshot();
            before.PrivateView.ClearDrawnTileId();
            before.PrivateView.Cheat.SleeveBloomReservation = new SleeveBloomReservationView { OfferId = "reserve", TileId = 13, WindowId = "window" };
            var after = before.Clone();
            after.StateVersion = 6; after.EventSeq = 106; after.Cursor.ProjectionSeq++;
            after.PrivateView.DrawnTileId = 13;
            after.PrivateView.Cheat.SleeveBloomReservation = null;
            var draw = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.TileDrawn, ConfirmedEventVisibility.Private, 0, 0, 13);
            var rinshan = new ConfirmedVisibleEvent(106, 0, ConfirmedVisibleEventKind.RinshanDraw, ConfirmedEventVisibility.Private, 0, 0, 13);
            Assert.True(V3ConfirmedDiscard.IsReservedNormalDraw(Project(before), Project(after), draw));
            Assert.False(V3ConfirmedDiscard.IsReservedNormalDraw(Project(before), Project(after), rinshan));
            after.PrivateView.Cheat.SleeveBloomReservation = before.PrivateView.Cheat.SleeveBloomReservation.Clone();
            Assert.False(V3ConfirmedDiscard.IsReservedNormalDraw(Project(before), Project(after), draw));
            after.PrivateView.Cheat.SleeveBloomReservation = null;
            after.PrivateView.Control.ControlEpoch++;
            Assert.False(V3ConfirmedDiscard.IsReservedNormalDraw(Project(before), Project(after), draw));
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

        [Fact]
        public void SameFaceRedFiveAndOrdinaryFivePreserveEntityAndRejectUnauthorizedOrDuplicateBatch()
        {
            var before = P43TestData.PlayerSnapshot();
            before.PrivateView.ClosedTiles.Clear();
            // 5m ordinary (16, 17, 18) and red-5m (19) plus filler (avoiding P43 melds 30..32 & discard 40)
            before.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 1, 2, 3, 4, 5, 16, 17, 19, 24, 25, 26, 27 });
            before.PrivateView.DrawnTileId = 18;
            var after = before.Clone();
            after.StateVersion = 6; after.EventSeq = 106; after.Cursor.ProjectionSeq++;
            after.PrivateView.ClosedTiles.Remove(19);
            after.PrivateView.ClosedTiles.Add(18);
            after.PrivateView.ClearDrawnTileId();
            after.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 19, TurnNumber = 6 });

            var evt = Discard(19, 106, 0);
            Assert.Same(evt, V3ConfirmedDiscard.Find(Project(before), Project(after), new[] { evt }));
            // Discarding ordinary 5m (16) does not match red-5m (19) river append
            Assert.Null(V3ConfirmedDiscard.Find(Project(before), Project(after), new[] { Discard(16, 106, 0) }));
            // Duplicate event in same batch is rejected
            Assert.Null(V3ConfirmedDiscard.Find(Project(before), Project(after), new[] { evt, evt }));
            // Spectator/unauthorized projection rejects own private discard pairing
            var spectatorAfter = after.Clone();
            spectatorAfter.PrivateView = null;
            Assert.Null(V3ConfirmedDiscard.Find(Project(before), Project(spectatorAfter), new[] { evt }));
        }
    }
}
