using System;
using System.Collections.Generic;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Stacking;
using Xunit;

namespace Mahjong.Domain.Tests
{
    /// <summary>Tile-mark state rules: rounds registry, group shape, capacity, expiry (G-033).</summary>
    public class TileMarkStateTests
    {
        private static TileMarkGroup Group(string id, int seat, params int[] tileValues)
        {
            return Group(id, seat, CheatTestBench.RoundId, CheatTestBench.RoundOrdinal, tileValues);
        }

        private static TileMarkGroup Group(string id, int seat, string roundId, int roundOrdinal, params int[] tileValues)
        {
            var tiles = new TileId[tileValues.Length];
            for (int i = 0; i < tileValues.Length; i++)
            {
                tiles[i] = new TileId(tileValues[i]);
            }

            return new TileMarkGroup(id, seat, tiles, roundId, roundOrdinal);
        }

        [Fact]
        public void OwlRewardsOnlyOpponentCopiesAndSuppressedTargetsAfterPaying()
        {
            var marks = new TileMarkState(owlSeatMask: 1).RegisterDealtRound("r1").State;
            marks = marks.AddGroup(Group("mine", 0, "r1", 1, 0, 1, 2)).State;
            marks = marks.AddGroup(Group("other", 1, "r1", 1, 3, 4, 5)).State;
            var state = CheatTestBench.InitialState().WithTileMarks(marks);
            var opening = ShuffleSeeThroughResolver.Resolve(new ShuffleSelection?[]
            {
                new ShuffleSelection(seeThrough: true), new ShuffleSelection(ShuffleTarget.ChinitsuMan), null, null
            }, true);
            var next = opening.SettleOpening(state, "r2");
            Assert.Equal(46, next.Ledger.BalanceOf(0));
            Assert.Equal(10, next.Ledger.BalanceOf(1));
            Assert.Equal("mine", Assert.Single(next.TileMarks.Groups).GroupId);
            Assert.Same(next, opening.SettleOpening(next, "r2"));
            Assert.Equal(2, state.TileMarks.Groups.Count);
            Assert.Throws<InvalidOperationException>(() => opening.SettleOpening(
                CheatTestBench.InitialState(9).WithTileMarks(marks), "r2"));
            var noOwl = opening.SettleOpening(CheatTestBench.InitialState(), "r2");
            Assert.Equal(30, noOwl.Ledger.BalanceOf(0));
        }

        [Fact]
        public void SimultaneousOwlsCountBeforeClearingAndDoNotCountTheirOwnPlans()
        {
            var marks = new TileMarkState(owlSeatMask: 3).RegisterDealtRound("r1").State;
            marks = marks.AddGroup(Group("a", 0, "r1", 1, 0, 1, 2)).State;
            marks = marks.AddGroup(Group("b", 1, "r1", 1, 3, 4, 5)).State;
            var opening = ShuffleSeeThroughResolver.Resolve(new ShuffleSelection?[]
            {
                new ShuffleSelection(ShuffleTarget.Daisangen, true), new ShuffleSelection(seeThrough: true),
                new ShuffleSelection(ShuffleTarget.Kokushi), new ShuffleSelection(ShuffleTarget.ChinitsuPin)
            }, true);
            var next = opening.SettleOpening(CheatTestBench.InitialState().WithTileMarks(marks), "r2");
            Assert.Equal(26, next.Ledger.BalanceOf(0));
            Assert.Equal(66, next.Ledger.BalanceOf(1));
            Assert.Empty(next.TileMarks.Groups);
            Assert.Equal(0, opening.EffectiveCasterCount);
        }

        [Fact]
        public void SkunkRollsPerTileOnceAndOnlyKeepsExtendedCopiesForTheThirdRound()
        {
            var state = new TileMarkState(skunkSeatMask: 1, skunkSeed: 0).RegisterDealtRound("r1").State;
            for (int i = 0; i < 12; i += 3)
            {
                var request = Group("g" + i, 0, "r1", 1, i, i + 1, i + 2);
                state = state.AddGroup(request).State;
                Assert.Same(state, state.AddGroup(request).State);
            }
            Assert.Equal(5, state.Groups[0].ExtendedMask);
            Assert.Equal(3, state.Groups[0].ExpiryAt(1));
            Assert.Equal(4, state.Groups[0].ExpiryAt(2));
            for (int i = 1; i <= 3; i++)
            {
                Assert.Equal(12, state.MarkedTilesForSeat(0).Count);
                state = state.CompleteRound("r" + i).State.RegisterDealtRound("r" + (i + 1)).State;
            }
            Assert.Equal(8, state.MarkedTilesForSeat(0).Count);
            Assert.DoesNotContain(new TileId(1), state.MarkedTilesForSeat(0));
            Assert.Contains(new TileId(2), state.MarkedTilesForSeat(0));
            var refill = state.AddGroup(Group("new", 0, "r4", 4, 1, 3, 7));
            Assert.True(refill.Success);
            Assert.Equal(5, refill.State.Groups.Count);
            Assert.Equal(11, refill.State.MarkedTilesForSeat(0).Count);
            Assert.False(refill.State.AddGroup(Group("extra", 0, "r4", 4, 12, 13, 14)).Success);
            Assert.Empty(state.CompleteRound("r4").State.Groups);
            Assert.Single(refill.State.CompleteRound("r4").State.Groups);
        }

        [Fact]
        public void RegisterDealtRound_AdvancesOrdinalAndRequiresSettlement()
        {
            var state = new TileMarkState();
            Assert.Equal(0, state.DealtRoundOrdinal);

            TileMarkTransition first = state.RegisterDealtRound("r1");
            Assert.True(first.Success);
            Assert.Equal(1, first.State.DealtRoundOrdinal);

            Assert.True(ReferenceEquals(first.State, first.State.RegisterDealtRound("r1").State), "same id must replay");

            TileMarkTransition second = first.State.RegisterDealtRound("r2");
            Assert.False(second.Success);
            Assert.Equal(TileMarkError.PreviousRoundNotSettled, second.Error);

            TileMarkTransition settled = first.State.CompleteRound("r1");
            Assert.True(settled.Success);
            TileMarkTransition next = settled.State.RegisterDealtRound("r2");
            Assert.True(next.Success);
            Assert.Equal(2, next.State.DealtRoundOrdinal);
        }

        [Fact]
        public void AddGroup_ShapeCapacityOverlapAndReplay()
        {
            var state = new TileMarkState();
            state = state.RegisterDealtRound(CheatTestBench.RoundId).State;

            TileMarkTransition added = state.AddGroup(Group("g1", 0, 0, 1, 2));
            Assert.True(added.Success);
            Assert.Single(added.State.Groups);

            Assert.True(ReferenceEquals(added.State, added.State.AddGroup(Group("g1", 0, 0, 1, 2)).State), "identical content replays");

            Assert.False(added.State.AddGroup(Group("g1", 0, 4, 5, 6)).Success);
            Assert.Equal(TileMarkError.GroupIdConflict, added.State.AddGroup(Group("g1", 0, 4, 5, 6)).Error);

            TileMarkState three = added.State
                .AddGroup(Group("g2", 0, 4, 5, 6)).State
                .AddGroup(Group("g3", 0, 8, 9, 10)).State;
            Assert.Equal(3, three.Groups.Count);

            var four = three.AddGroup(Group("four", 0, 3, 7, 11)).State;
            Assert.Equal(12, four.MarkedTilesForSeat(0).Count);
            Assert.False(four.AddGroup(Group("g4", 0, 12, 13, 14)).Success);
            Assert.Equal(TileMarkError.GroupLimitExceeded, four.AddGroup(Group("g4", 0, 12, 13, 14)).Error);

            Assert.False(added.State.AddGroup(Group("g2", 0, 0, 4, 5)).Success);
            Assert.Equal(TileMarkError.TileOverlap, added.State.AddGroup(Group("g2", 0, 0, 4, 5)).Error);

            TileMarkTransition crossSeat = added.State.AddGroup(Group("other", 1, 0, 1, 2));
            Assert.True(crossSeat.Success, "different seats may mark the same tiles");
        }

        [Fact]
        public void AddGroup_RequiresCurrentUnsettledRound()
        {
            var state = new TileMarkState();
            Assert.False(state.AddGroup(Group("g1", 0, 0, 1, 2)).Success);

            TileMarkState registered = state.RegisterDealtRound("r1").State;
            TileMarkState settled = registered.CompleteRound("r1").State;
            Assert.False(settled.AddGroup(Group("g1", 0, 0, 1, 2)).Success);
            Assert.Equal(TileMarkError.RoundAlreadySettled, settled.AddGroup(Group("g1", 0, 0, 1, 2)).Error);
        }

        [Fact]
        public void GroupsExpireTwoDealtRoundsAfterCreation()
        {
            var state = new TileMarkState();
            state = state.RegisterDealtRound("r1").State;
            state = state.AddGroup(Group("g1", 0, "r1", 1, 0, 1, 2)).State;
            Assert.Single(state.Groups);
            Assert.Equal(3, state.Groups[0].ExpiresAfterRoundOrdinal);

            state = CompleteAndRegister(state, "r1", "r2");
            state = CompleteAndRegister(state, "r2", "r3");
            Assert.Single(state.Groups);
            Assert.Empty(state.CompleteRound("r3").State.Groups);

            TileMarkState final = CompleteAndRegister(state, "r3", "r4").CompleteRound("r4").State;
            Assert.Empty(final.Groups);
            Assert.Equal(4, final.SettledRoundIds.Count);
        }

        [Fact]
        public void LaterGroupsDoNotRefreshTheFirstGroupOrDelayCapacityRelease()
        {
            TileMarkState state = new TileMarkState().RegisterDealtRound("r1").State;
            state = state.AddGroup(Group("a", 0, "r1", 1, 0, 1, 2)).State;
            state = CompleteAndRegister(state, "r1", "r2");
            state = state.AddGroup(Group("b", 0, "r2", 2, 3, 4, 5)).State;
            state = CompleteAndRegister(state, "r2", "r3");
            Assert.Equal(2, state.Groups.Count);
            Assert.Equal(0, state.Groups[0].ExpiresAfterRoundOrdinal - state.DealtRoundOrdinal);
            Assert.Equal(1, state.Groups[1].ExpiresAfterRoundOrdinal - state.DealtRoundOrdinal);

            state = CompleteAndRegister(state, "r3", "r4");
            Assert.Equal("b", Assert.Single(state.Groups).GroupId);
            Assert.True(state.AddGroup(Group("c", 0, "r4", 4, 0, 1, 2)).Success);
        }

        private static TileMarkState CompleteAndRegister(TileMarkState state, string completeId, string nextId)
        {
            TileMarkTransition completed = state.CompleteRound(completeId);
            Assert.True(completed.Success, completed.Error.ToString());
            TileMarkTransition registered = completed.State.RegisterDealtRound(nextId);
            Assert.True(registered.Success, registered.Error.ToString());
            return registered.State;
        }

        [Fact]
        public void ClearOperations_KeepHistoryAndReplayNoOps()
        {
            var state = new TileMarkState();
            state = state.RegisterDealtRound(CheatTestBench.RoundId).State;
            state = state.AddGroup(Group("g1", 0, 0, 1, 2)).State;
            state = state.AddGroup(Group("g2", 1, 4, 5, 6)).State;

            Assert.Same(state, state.ApplySeeThrough(Array.Empty<int>()).State);
            Assert.Equal(0, Assert.Single(state.ApplySeeThrough(new[] { 0 }).State.Groups).OwnerSeat);
            Assert.Empty(state.ApplySeeThrough(new[] { 0, 1 }).State.Groups);
            Assert.False(state.ApplySeeThrough(new[] { 5 }).Success);

            TileMarkState cleared = state.ClearSeat(0).State;
            Assert.Single(cleared.Groups);
            Assert.Equal(1, cleared.Groups[0].OwnerSeat);
            Assert.Equal(1, cleared.DealtRoundOrdinal);

            Assert.True(ReferenceEquals(cleared, cleared.ClearSeat(0).State));

            var keep = new[] { 1, 2, 3 };
            TileMarkState except = state.ClearExcept(keep).State;
            Assert.Single(except.Groups);
            Assert.Equal(1, except.Groups[0].OwnerSeat);

            // keeping every seat drops nothing and returns the same instance
            Assert.True(ReferenceEquals(state, state.ClearExcept(new[] { 0, 1 }).State), "nothing dropped, same instance");

            TileMarkState emptied = state.ClearAll().State;
            Assert.Empty(emptied.Groups);
            Assert.True(ReferenceEquals(emptied, emptied.ClearAll().State), "no groups left, no change");
        }
    }

    /// <summary>G-032/G-033 engine level: tile-mark eligibility, atomic charge, rejections and replay.</summary>
    public class TileMarkEngineTests
    {
        private static IReadOnlyList<TileId> HandTiles(TilePositionMap map, int seat, params int[] ordinals)
        {
            IReadOnlyList<TileId> hand = map.TilesInZone(TileZone.Hand, seat);
            var tiles = new List<TileId>(ordinals.Length);
            for (int i = 0; i < ordinals.Length; i++)
            {
                tiles.Add(hand[ordinals[i]]);
            }

            return tiles;
        }

        [Fact]
        public void Success_ChargesOnce_DoesNotMoveTiles_AndEmitsPrivateEvents()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatState state = CheatTestBench.InitialState();
            CheatTurnContext context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);
            IReadOnlyList<TileId> tiles = HandTiles(map, 0, 0, 1, 2);

            CheatTransition result = CheatSubmission.ApplyTileMark(state, map, context, CheatTestBench.Economy(), 0, "req-1", "g1", tiles);

            Assert.True(result.Success, result.Message);
            Assert.True(result.Changed);
            Assert.Null(result.Map); // tile marks never move tiles
            Assert.Equal(2, result.Events.Count);
            Assert.Equal(CheatEventKind.CheatPointsChanged, result.Events[0].Kind);
            Assert.Equal(30, result.Events[0].NewBalance);
            Assert.Equal(CheatEventKind.TileMarkApplied, result.Events[1].Kind);

            CheatState next = result.State!;
            Assert.Equal(30, next.Ledger.BalanceOf(0));
            Assert.Single(next.Ledger.Entries);
            Assert.Equal("mark-0-req-1", next.Ledger.Entries[0].EntryId);
            Assert.Equal("TILE_MARK", next.Ledger.Entries[0].Reason);
            Assert.Single(next.TileMarks.GroupsForSeat(0));
            CheatTestBench.AssertConserved(map);
        }

        [Fact]
        public void PrivateView_ShowsGroupAndLedgerOnlyToOwner()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatState state = CheatTestBench.InitialState();
            CheatTurnContext context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);

            CheatTransition result = CheatSubmission.ApplyTileMark(
                state, map, context, CheatTestBench.Economy(), 0, "req-1", "g1", HandTiles(map, 0, 0, 1, 2));
            CheatState next = result.State!;

            CheatPrivateView owner = next.ViewFor(0);
            Assert.Equal(30, owner.Balance);
            Assert.Single(owner.Entries);
            Assert.Single(owner.MarkGroups);
            Assert.Equal("g1", owner.MarkGroups[0].GroupId);

            CheatPrivateView other = next.ViewFor(1);
            Assert.Equal(40, other.Balance);
            Assert.Empty(other.Entries);
            Assert.Empty(other.MarkGroups);
        }

        [Fact]
        public void Rejections_FailWithoutStateMapOrLedgerSideEffects()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatEconomyConfig economy = CheatTestBench.Economy();

            void Reject(string name, CheatTransition result, CheatErrorCode expected)
            {
                Assert.False(result.Success, name + " should be rejected but succeeded: " + result.Message);
                Assert.Equal(expected, result.Error);
                Assert.Null(result.State);
                Assert.Null(result.Map);
            }

            CheatState fresh = CheatTestBench.InitialState();
            CheatTurnContext actors = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);

            Reject("not your turn",
                CheatSubmission.ApplyTileMark(fresh, map, actors, economy, 1, "r", "g", HandTiles(map, 1, 0, 1, 2)),
                CheatErrorCode.NotYourTurn);

            Reject("wrong phase",
                CheatSubmission.ApplyTileMark(
                    fresh, map,
                    CheatTestBench.Context(0, RoundPhase.ResponseWindow, SleeveBloomDrawKind.DealExtra),
                    economy, 0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.WrongPhase);

            Reject("response window open",
                CheatSubmission.ApplyTileMark(
                    fresh, map,
                    CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra, responseWindow: true),
                    economy, 0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.ResponseWindowOpen);

            Reject("riichi locked",
                CheatSubmission.ApplyTileMark(
                    fresh, map,
                    CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra, riichi: new[] { true, false, false, false }),
                    economy, 0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.RiichiLocked);

            Reject("foreign hand tile",
                CheatSubmission.ApplyTileMark(fresh, map, actors, economy, 0, "r", "g", HandTiles(map, 1, 0, 1, 2)),
                CheatErrorCode.TileNotOwned);

            Reject("duplicate tile",
                CheatSubmission.ApplyTileMark(fresh, map, actors, economy, 0, "r", "g", HandTiles(map, 0, 0, 0, 1)),
                CheatErrorCode.InvalidSelection);

            Reject("wrong tile count",
                CheatSubmission.ApplyTileMark(fresh, map, actors, economy, 0, "r", "g", HandTiles(map, 0, 0, 1)),
                CheatErrorCode.InvalidSelection);

            Reject("four tiles are no longer a legal group",
                CheatSubmission.ApplyTileMark(fresh, map, actors, economy, 0, "r", "g", HandTiles(map, 0, 0, 1, 2, 3)),
                CheatErrorCode.InvalidSelection);

            Reject("old one-point fee",
                CheatSubmission.ApplyTileMark(fresh, map, actors,
                    new CheatEconomyConfig(true, 40, new Dictionary<string, int> { { CheatEconomyConfig.TileMarkCostKey, 1 } }),
                    0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.CostNotConfigured);

            Reject("insufficient funds",
                CheatSubmission.ApplyTileMark(
                    CheatTestBench.InitialState(9), map, actors, economy, 0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.InsufficientFunds);

            Reject("round not registered",
                CheatSubmission.ApplyTileMark(
                    CheatState.Initialize(economy), map, actors, economy, 0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.MarkRoundMismatch);

            Reject("disabled",
                CheatSubmission.ApplyTileMark(
                    fresh, map, actors,
                    new CheatEconomyConfig(false, 40, new Dictionary<string, int> { { CheatEconomyConfig.TileMarkCostKey, 10 } }),
                    0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.Disabled);

            Reject("cost not configured",
                CheatSubmission.ApplyTileMark(
                    fresh, map, actors,
                    new CheatEconomyConfig(true, 40, new Dictionary<string, int> { { CheatEconomyConfig.SleeveBloomCostKey, 10 } }),
                    0, "r", "g", HandTiles(map, 0, 0, 1, 2)),
                CheatErrorCode.CostNotConfigured);

            Assert.Equal(40, fresh.Ledger.BalanceOf(0));
            Assert.Empty(fresh.Ledger.Entries);
        }

        [Fact]
        public void EngineReplay_SameRequest_ReturnsOriginalResultWithoutStateChange()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatState state = CheatTestBench.InitialState();
            CheatTurnContext context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);
            IReadOnlyList<TileId> tiles = HandTiles(map, 0, 0, 1, 2);

            CheatTransition first = CheatSubmission.ApplyTileMark(state, map, context, CheatTestBench.Economy(), 0, "req-1", "g1", tiles);
            Assert.True(first.Success);
            CheatState once = first.State!;

            CheatTransition replay = CheatSubmission.ApplyTileMark(once, map, context, CheatTestBench.Economy(), 0, "req-1", "g1", tiles);

            Assert.True(replay.Success);
            Assert.False(replay.Changed);
            Assert.True(ReferenceEquals(replay.State, once), "replay must return the identical instance");
            Assert.Single(once.Ledger.Entries);
            Assert.Single(once.TileMarks.Groups);
            Assert.Equal(30, once.Ledger.BalanceOf(0));
        }

        [Fact]
        public void SameRequest_DifferentGroupContent_IsConflictWithZeroSideEffects()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatState state = CheatTestBench.InitialState();
            CheatTurnContext context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);
            CheatEconomyConfig economy = CheatTestBench.Economy();

            CheatTransition first = CheatSubmission.ApplyTileMark(
                state, map, context, economy, 0, "req-1", "g1", HandTiles(map, 0, 0, 1, 2));
            Assert.True(first.Success);
            CheatState once = first.State!;

            CheatTransition conflict = CheatSubmission.ApplyTileMark(
                once, map, context, economy, 0, "req-1", "g1", HandTiles(map, 0, 4, 5, 6));

            Assert.False(conflict.Success);
            Assert.Equal(CheatErrorCode.GroupIdConflict, conflict.Error);
            Assert.Null(conflict.State);
            Assert.Null(conflict.Map);
            Assert.Single(once.Ledger.Entries);
            Assert.Single(once.TileMarks.Groups);
            Assert.Equal(30, once.Ledger.BalanceOf(0));
        }

        [Fact]
        public void SnailRequiresFourAndPaysTenPerGroupUpToTwelve()
        {
            var map = CheatTestBench.CraftedOpening();
            var state = CheatTestBench.InitialState().WithTileMarks(
                new TileMarkState(1).RegisterDealtRound(CheatTestBench.RoundId).State);
            var context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);
            var economy = CheatTestBench.Economy();
            Assert.Equal(3, state.TileMarks.RequiredTiles(1));
            Assert.False(CheatSubmission.ApplyTileMark(state, map, context, economy, 0,
                "short", "short", HandTiles(map, 0, 0, 1, 2)).Success);
            for (int i = 0; i < 3; i++)
            {
                int n = 4 * i;
                var result = CheatSubmission.ApplyTileMark(state, map, context, economy, 0,
                    "req" + i, "group" + i, HandTiles(map, 0, n, n + 1, n + 2, n + 3));
                Assert.True(result.Success, result.Message);
                state = result.State!;
                Assert.Equal(30 - i * 10, state.Ledger.BalanceOf(0));
                Assert.Equal(n + 4, state.TileMarks.MarkedTilesForSeat(0).Count);
            }
            var overflow = CheatSubmission.ApplyTileMark(state, map, context, economy, 0,
                "extra", "extra", HandTiles(map, 0, 0, 1, 12, 13));
            Assert.Equal(CheatErrorCode.MarkCapacityExceeded, overflow.Error);
            Assert.Null(overflow.State);
        }

        [Fact]
        public void SeatCapacity_FourGroupsTwelveTiles_ThenRejected()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatState state = CheatTestBench.InitialState(50);
            CheatTurnContext context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);
            CheatEconomyConfig economy = CheatTestBench.Economy();

            CheatTransition g1 = CheatSubmission.ApplyTileMark(state, map, context, economy, 0, "r1", "g1", HandTiles(map, 0, 0, 1, 2));
            Assert.True(g1.Success, g1.Message);
            CheatTransition g2 = CheatSubmission.ApplyTileMark(g1.State!, map, context, economy, 0, "r2", "g2", HandTiles(map, 0, 4, 5, 6));
            Assert.True(g2.Success, g2.Message);
            CheatTransition g3 = CheatSubmission.ApplyTileMark(g2.State!, map, context, economy, 0, "r3", "g3", HandTiles(map, 0, 8, 9, 10));
            Assert.True(g3.Success, g3.Message);
            Assert.Equal(20, g3.State!.Ledger.BalanceOf(0));
            CheatTransition fourth = CheatSubmission.ApplyTileMark(
                g3.State, map, context, economy, 0, "four", "four", HandTiles(map, 0, 3, 7, 11));
            Assert.True(fourth.Success, fourth.Message);
            Assert.Equal(12, fourth.State!.TileMarks.MarkedTilesForSeat(0).Count);

            CheatTransition fifth = CheatSubmission.ApplyTileMark(
                fourth.State!, map, context, economy, 0, "r4", "fifth", HandTiles(map, 0, 12, 13, 4));
            Assert.False(fifth.Success);
            Assert.Equal(CheatErrorCode.MarkCapacityExceeded, fifth.Error);
            Assert.Null(fifth.State);
            Assert.Equal(10, fourth.State.Ledger.BalanceOf(0));
            Assert.Equal(4, fourth.State.TileMarks.Groups.Count);
        }

        [Fact]
        public void OverlappingTileBetweenGroups_IsRejectedAsAlreadyMarked()
        {
            TilePositionMap map = CheatTestBench.CraftedOpening();
            CheatState state = CheatTestBench.InitialState();
            CheatTurnContext context = CheatTestBench.Context(0, RoundPhase.CheatWindow, SleeveBloomDrawKind.DealExtra);
            CheatEconomyConfig economy = CheatTestBench.Economy();

            CheatTransition g1 = CheatSubmission.ApplyTileMark(state, map, context, economy, 0, "r1", "g1", HandTiles(map, 0, 0, 1, 2));
            Assert.True(g1.Success);

            CheatTransition g2 = CheatSubmission.ApplyTileMark(
                g1.State!, map, context, economy, 0, "r2", "g2", HandTiles(map, 0, 2, 4, 5));

            Assert.False(g2.Success);
            Assert.Equal(CheatErrorCode.AlreadyMarked, g2.Error);
            Assert.Null(g2.State);
            Assert.Single(g1.State!.TileMarks.Groups);
            Assert.Equal(30, g1.State.Ledger.BalanceOf(0));
        }
    }
}
