using System.Collections.Generic;
using System.Linq;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class TileMarkLocationProjectionTests
    {
        [Fact]
        public void opt_in_mapper_projects_exact_authorized_zones_and_default_preserves_redaction()
        {
            RoundStateMachine baseRound = P31Fixtures.Dealt("round-loc-1");
            IReadOnlyList<TileId> seat0Hand = baseRound.Tiles.TilesInZone(TileZone.Hand, 0);
            IReadOnlyList<TileId> seat1Hand = baseRound.Tiles.TilesInZone(TileZone.Hand, 1);
            IReadOnlyList<TileId> seat2Hand = baseRound.Tiles.TilesInZone(TileZone.Hand, 2);
            IReadOnlyList<TileId> dora = baseRound.Tiles.DoraIndicators;
            IReadOnlyList<TileId> wall = baseRound.Tiles.TilesInZone(TileZone.Wall);
            IReadOnlyList<TileId> deadWall = baseRound.Tiles.TilesInZone(TileZone.DeadWall);

            TileId s0Own = seat0Hand[0];
            TileId s1Opp = seat1Hand[0];
            TileId s2Opp = seat2Hand[0];
            TileId exposedDora = dora[0];
            TileId hiddenWall = wall[0];
            TileId hiddenDeadWall = deadWall.First(t => !dora.Contains(t));

            CheatState cheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat().WithTileMarks(new TileMarkState(snailSeatMask: 15)), baseRound.RoundId);
            TileMarkTransition mark = cheat.TileMarks.AddGroup(new TileMarkGroup(
                "g-loc-1",
                0,
                new[] { s0Own, s1Opp, s2Opp, exposedDora },
                baseRound.RoundId,
                1));
            Assert.True(mark.Success);
            TileMarkTransition mark2 = mark.State!.AddGroup(new TileMarkGroup(
                "g-loc-2",
                0,
                new[] { hiddenWall, hiddenDeadWall, baseRound.Tiles.TilesInZone(TileZone.Hand, 3)[0], seat0Hand[1] },
                baseRound.RoundId,
                1));
            Assert.True(mark2.Success);
            cheat = cheat.WithTileMarks(mark2.State!);

            TableProjectionContext redactedCtx = V32Fixtures.Context(baseRound);
            TableOwnerPrivateView redactedOwner0 = TableVisibilityProjection.ProjectOwnerPrivate(baseRound, cheat, 0, redactedCtx);
            Assert.All(redactedOwner0.Cheat.MarkGroups, g => Assert.Empty(g.Locations));

            TableProjectionContext context = V32Fixtures.Context(baseRound);
            context.RevealMarkedTileLocations = true;
            PlayerSnapshotView seat0Base = TableVisibilityProjection.ProjectPlayerSnapshot(baseRound, cheat, 0, context);
            TableOwnerPrivateView owner0 = TableVisibilityProjection.ProjectOwnerPrivate(baseRound, cheat, 0, context);
            TableOwnerPrivateView owner1 = TableVisibilityProjection.ProjectOwnerPrivate(baseRound, cheat, 1, context);
            PublicSnapshotView pub = TableVisibilityProjection.ProjectPublicSnapshot(baseRound, context);
            var time = new TableProjectionTimeContext(1000L);

            // Default projection keeps P3.2a redaction unchanged.
            PlayerSnapshotView redacted = TableProjectionContractMapper.MapPlayerSnapshot(
                seat0Base, owner0, time, revealMarkedTileLocations: false);
            MarkedTileView[] redactedTiles = redacted.Private.Cheat!.OwnerTileMark!.Groups.SelectMany(g => g.Tiles).ToArray();
            Assert.All(redactedTiles, t =>
            {
                Assert.Equal(string.Empty, t.Area);
                Assert.Equal(ProtocolConstants.NoSeat, t.Seat);
                Assert.Equal(0u, t.RiverPosition);
            });

            // Opt-in Local Lite projection reveals exact authorized zones/seats.
            PlayerSnapshotView revealed = TableProjectionContractMapper.MapPlayerSnapshot(
                seat0Base, owner0, time, revealMarkedTileLocations: true);
            Dictionary<uint, MarkedTileView> byId = revealed.Private.Cheat!.OwnerTileMark!.Groups
                .SelectMany(g => g.Tiles)
                .ToDictionary(t => t.TileId);

            Assert.Equal("OWN_HAND", byId[(uint)s0Own.Value].Area);
            Assert.Equal(0, byId[(uint)s0Own.Value].Seat);
            Assert.Equal("OPPONENT_HAND", byId[(uint)s1Opp.Value].Area);
            Assert.Equal(1, byId[(uint)s1Opp.Value].Seat);
            Assert.Equal(0u, byId[(uint)s1Opp.Value].RiverPosition);
            Assert.Equal("OPPONENT_HAND", byId[(uint)s2Opp.Value].Area);
            Assert.Equal(2, byId[(uint)s2Opp.Value].Seat);
            Assert.Equal("OPPONENT_HAND", byId[(uint)baseRound.Tiles.TilesInZone(TileZone.Hand, 3)[0].Value].Area);
            Assert.Equal(3, byId[(uint)baseRound.Tiles.TilesInZone(TileZone.Hand, 3)[0].Value].Seat);
            Assert.Equal("EXPOSED_INDICATOR", byId[(uint)exposedDora.Value].Area);
            Assert.Equal(ProtocolConstants.NoSeat, byId[(uint)exposedDora.Value].Seat);
            Assert.Equal("NOT_VISIBLE", byId[(uint)hiddenWall.Value].Area);
            Assert.Equal(ProtocolConstants.NoSeat, byId[(uint)hiddenWall.Value].Seat);
            Assert.Equal("NOT_VISIBLE", byId[(uint)hiddenDeadWall.Value].Area);
            Assert.Equal(ProtocolConstants.NoSeat, byId[(uint)hiddenDeadWall.Value].Seat);

            // Non-owner and spectator receive zero marks from seat 0.
            Assert.Empty(owner1.Cheat.MarkGroups);
            PlayerSnapshotView seat1Base = TableVisibilityProjection.ProjectPlayerSnapshot(baseRound, cheat, 1, context);
            PlayerSnapshotView seat1Revealed = TableProjectionContractMapper.MapPlayerSnapshot(
                seat1Base, owner1, time, revealMarkedTileLocations: true);
            Assert.Empty(seat1Revealed.Private.Cheat!.OwnerTileMark?.Groups ?? System.Array.Empty<TileMarkGroupView>());
            Assert.NotNull(pub.View.Board);
        }

        [Fact]
        public void discard_exposed_meld_and_closed_kan_positions_follow_visibility_contract()
        {
            RoundStateMachine dealt = P31Fixtures.Dealt("round-loc-kan");
            TileId[] deck = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
            TilePositionMap dealtMap = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("loc-kan", deck), 0);
            RoundStateMachine round = RoundStateMachine.CreateDealt(dealt.Spec, dealtMap);

            // Discard drawn tile from seat 0 -> lands in seat 0 discard at index 0
            TileId discarded = round.Tiles.DrawnTile!.Value.Tile;
            RoundPreparation prepDiscard = round.Prepare(RoundCommand.Discard(round.RoundId, 0, discarded));
            Assert.True(prepDiscard.IsReady);
            round = prepDiscard.Change!.NextState;

            // Verify ClosedKan on seat 0 (tiles 0..3): inner 1,2 are EXPOSED_MELD for owner, outer 0,3 are NOT_VISIBLE
            RoundPreparation kanPrep = RoundStateMachine.CreateDealt(dealt.Spec, dealtMap)
                .Prepare(RoundCommand.ClosedKan(dealt.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            Assert.True(kanPrep.IsReady);
            RoundStateMachine kanRound = kanPrep.Change!.NextState;

            CheatState cheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat().WithTileMarks(new TileMarkState(snailSeatMask: 15)), kanRound.RoundId);
            TileMarkTransition mark = cheat.TileMarks.AddGroup(new TileMarkGroup(
                "g-kan",
                0,
                new[] { new TileId(0), new TileId(1), new TileId(2), new TileId(3) },
                kanRound.RoundId,
                1));
            Assert.True(mark.Success);
            cheat = cheat.WithTileMarks(mark.State!);

            var kanMelds = new Dictionary<int, IReadOnlyList<TableMeldFact>>
            {
                [0] = new[] { new TableMeldFact(ProtocolMeldType.ClosedKan, new uint[] { 0, 1, 2, 3 }, 0u, ProtocolConstants.NoSeat) }
            };
            TableProjectionContext ctx = V32Fixtures.Context(kanRound, melds: kanMelds);
            ctx.RevealMarkedTileLocations = true;
            TableOwnerPrivateView owner0 = TableVisibilityProjection.ProjectOwnerPrivate(kanRound, cheat, 0, ctx);
            PlayerSnapshotView seat0Snap = TableVisibilityProjection.ProjectPlayerSnapshot(kanRound, cheat, 0, ctx);
            PlayerSnapshotView revealed0 = TableProjectionContractMapper.MapPlayerSnapshot(
                seat0Snap, owner0, new TableProjectionTimeContext(2000L), revealMarkedTileLocations: true);
            Dictionary<uint, MarkedTileView> kanLocs = revealed0.Private.Cheat!.OwnerTileMark!.Groups[0].Tiles.ToDictionary(t => t.TileId);

            Assert.Equal("NOT_VISIBLE", kanLocs[0].Area);
            Assert.Equal("EXPOSED_MELD", kanLocs[1].Area);
            Assert.Equal(0, kanLocs[1].Seat);
            Assert.Equal("EXPOSED_MELD", kanLocs[2].Area);
            Assert.Equal(0, kanLocs[2].Seat);
            Assert.Equal("NOT_VISIBLE", kanLocs[3].Area);

            // Opponent closed kan must stay completely NOT_VISIBLE to seat 1!
            CheatState cheatSeat1 = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat().WithTileMarks(new TileMarkState(snailSeatMask: 15)), kanRound.RoundId);
            TileMarkTransition m1 = cheatSeat1.TileMarks.AddGroup(new TileMarkGroup(
                "g-kan-s1",
                1,
                new[] { new TileId(0), new TileId(1), new TileId(2), new TileId(3) },
                kanRound.RoundId,
                1));
            Assert.True(m1.Success);
            cheatSeat1 = cheatSeat1.WithTileMarks(m1.State!);
            TableOwnerPrivateView owner1 = TableVisibilityProjection.ProjectOwnerPrivate(kanRound, cheatSeat1, 1, ctx);
            PlayerSnapshotView seat1Snap = TableVisibilityProjection.ProjectPlayerSnapshot(kanRound, cheatSeat1, 1, ctx);
            PlayerSnapshotView revealed1 = TableProjectionContractMapper.MapPlayerSnapshot(
                seat1Snap, owner1, new TableProjectionTimeContext(2000L), revealMarkedTileLocations: true);
            Assert.All(revealed1.Private.Cheat!.OwnerTileMark!.Groups[0].Tiles, t => Assert.Equal("NOT_VISIBLE", t.Area));

            // Discard position tracking on `round` (where `discarded` is at seat 0 river index 0)
            CheatState dCheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat().WithTileMarks(new TileMarkState(snailSeatMask: 15)), round.RoundId);
            TileMarkTransition dMark = dCheat.TileMarks.AddGroup(new TileMarkGroup(
                "g-disc",
                0,
                new[] { discarded, round.Tiles.TilesInZone(TileZone.Hand, 1)[0], round.Tiles.TilesInZone(TileZone.Wall)[0], round.Tiles.DoraIndicators[0] },
                round.RoundId,
                1));
            Assert.True(dMark.Success);
            dCheat = dCheat.WithTileMarks(dMark.State!);

            TableProjectionContext dCtx = V32Fixtures.Context(round);
            dCtx.RevealMarkedTileLocations = true;
            PlayerSnapshotView dSnap = TableVisibilityProjection.ProjectPlayerSnapshot(round, dCheat, 0, dCtx);
            TableOwnerPrivateView dOwner = TableVisibilityProjection.ProjectOwnerPrivate(round, dCheat, 0, dCtx);
            PlayerSnapshotView dRevealed = TableProjectionContractMapper.MapPlayerSnapshot(
                dSnap, dOwner, new TableProjectionTimeContext(2000L), revealMarkedTileLocations: true);
            Dictionary<uint, MarkedTileView> discLocs = dRevealed.Private.Cheat!.OwnerTileMark!.Groups[0].Tiles.ToDictionary(t => t.TileId);
            MarkedTileView discTile = discLocs[(uint)discarded.Value];
            Assert.Equal("DISCARD", discTile.Area);
            Assert.Equal(0, discTile.Seat);
            Assert.Equal(0u, discTile.RiverPosition);
            Assert.Equal("OPPONENT_HAND", discLocs[(uint)round.Tiles.TilesInZone(TileZone.Hand, 1)[0].Value].Area);
            Assert.Equal("NOT_VISIBLE", discLocs[(uint)round.Tiles.TilesInZone(TileZone.Wall)[0].Value].Area);
            Assert.Equal("EXPOSED_INDICATOR", discLocs[(uint)round.Tiles.DoraIndicators[0].Value].Area);
        }

        [Fact]
        public void pon_moves_marked_discard_into_exposed_meld_with_calling_seat()
        {
            RoundStateMachine dealt = P31Fixtures.Dealt("round-loc-pon");
            int[] order = Enumerable.Range(0, TileId.Count).ToArray();
            void SwapSlots(int i, int j) => (order[i], order[j]) = (order[j], order[i]);
            SwapSlots(1, 5);
            SwapSlots(2, 6);
            TilePositionMap dealtMap = TilePositionMap.CreateDealt(
                RecordedRandomDraw.Create("loc-pon", order.Select(i => new TileId(i)).ToArray()), 0);
            RoundStateMachine round = RoundStateMachine.CreateDealt(dealt.Spec, dealtMap);

            // Seat 0 discards marked tile 0 (1m); Seat 1 calls Pon on {0, 1, 2}.
            RoundPreparation discPrep = round.Prepare(RoundCommand.Discard(round.RoundId, 0, new TileId(0), new[] { 1 }));
            Assert.True(discPrep.IsReady);
            round = discPrep.Change!.NextState;

            RoundPreparation ponPrep = round.Prepare(RoundCommand.Pon(round.RoundId, 1, new TileId(0), new TileId(1), new TileId(2)));
            Assert.True(ponPrep.IsReady);
            round = ponPrep.Change!.NextState;

            CheatState cheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat().WithTileMarks(new TileMarkState(snailSeatMask: 15)), round.RoundId);
            TileMarkTransition mark = cheat.TileMarks.AddGroup(new TileMarkGroup(
                "g-pon",
                0,
                new[] { new TileId(0), new TileId(17), new TileId(18), new TileId(19) },
                round.RoundId,
                1));
            Assert.True(mark.Success);
            cheat = cheat.WithTileMarks(mark.State!);

            var melds = new Dictionary<int, IReadOnlyList<TableMeldFact>>
            {
                [1] = new[] { new TableMeldFact(ProtocolMeldType.Pon, new uint[] { 0, 1, 2 }, 0u, 0) }
            };
            TableProjectionContext ctx = V32Fixtures.Context(round, melds: melds);
            ctx.RevealMarkedTileLocations = true;
            PlayerSnapshotView snap0 = TableVisibilityProjection.ProjectPlayerSnapshot(round, cheat, 0, ctx);
            TableOwnerPrivateView owner0 = TableVisibilityProjection.ProjectOwnerPrivate(round, cheat, 0, ctx);
            PlayerSnapshotView revealed = TableProjectionContractMapper.MapPlayerSnapshot(
                snap0, owner0, new TableProjectionTimeContext(3000L), revealMarkedTileLocations: true);

            MarkedTileView ponTile0 = revealed.Private.Cheat!.OwnerTileMark!.Groups[0].Tiles.Single(t => t.TileId == 0u);
            Assert.Equal("EXPOSED_MELD", ponTile0.Area);
            Assert.Equal(1, ponTile0.Seat);
            Assert.Equal(0u, ponTile0.RiverPosition);
        }
    }
}
