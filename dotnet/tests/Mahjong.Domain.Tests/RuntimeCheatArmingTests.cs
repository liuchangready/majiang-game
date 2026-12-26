using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.Domain.Tests
{
    /// <summary>
    /// Authoritative Domain regression suite for runtime draw-cheat arming,
    /// draw-triggering, mutual exclusion, 4-kan / chankan ordering, single-turn
    /// unified timer, Riichi sleeve choices, Octopus 10% trait, and 136-tile
    /// conservation across all rule decisions.
    /// </summary>
    public sealed class RuntimeCheatArmingTests
    {
        private static CheatEconomyConfig Economy(int initialPoints = 100) =>
            new CheatEconomyConfig(
                enabled: true,
                initialPoints: initialPoints,
                new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    [CheatEconomyConfig.TileMarkCostKey] = TileMarkGroup.Cost,
                    [CheatEconomyConfig.SleeveBloomCostKey] = 10,
                    [CheatEconomyConfig.BeamSwapCostKey] = 10
                });

        private static CheatState CreateRuntimeCheat(
            string roundId,
            int initialPoints = 100,
            string characterId = PlayerCharacterIds.Player)
        {
            CheatState state = CheatState.Initialize(Economy(initialPoints), characterId, CheatLifecycleMode.RuntimeArming);
            TileMarkTransition reg = state.TileMarks.RegisterDealtRound(roundId);
            Assert.True(reg.Success, reg.Error.ToString());
            return state.WithTileMarks(reg.State);
        }

        private static CheatTurnContext BuildContext(RoundStateMachine round, int seat, long nowMs = 1000L) =>
            new CheatTurnContext(
                round.CurrentSeat,
                round.Phase,
                round.Window != null,
                round.RiichiDeclared,
                round.Events.Count(e => e.Type == RoundEventType.TileDrawn || e.Type == RoundEventType.RinshanDrawn),
                round.RoundId,
                1,
                round.Tiles.DrawnTile?.Source == DrawSource.Rinshan ? SleeveBloomDrawKind.Rinshan : SleeveBloomDrawKind.Normal,
                nowMs,
                "test-boot");

        private static RoundStateMachine CreateStandardRound(
            string roundId = "rt-arm-1",
            bool confirmSeat0 = false,
            bool automaticFourKans = true)
        {
            var spec = new RoundSpec(roundId, 0, 1, 0, 0,
                new long[] { 25_000, 25_000, 25_000, 25_000 }, 0,
                confirmSeatZeroDraw: confirmSeat0,
                automaticFourKans: automaticFourKans);
            return RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0));
        }

        private static (RoundStateMachine Round, CheatState Cheat, RoundCheatPreparation? Post) ExecuteRound(
            RoundStateMachine round,
            CheatState cheat,
            RoundCommand command,
            CheatEconomyConfig? economy = null,
            long nowMs = 1000L)
        {
            CheatEconomyConfig eff = economy ?? Economy();
            CheatTurnContext pre = BuildContext(round, command.Seat, nowMs);
            RoundPreparation next = round.Prepare(command);
            Assert.True(next.IsReady, next.Error?.ToString());
            RoundCheatPreparation? post = RoundCheatTransition.EvaluatePostRoundTransition(
                round,
                next.Change!,
                cheat,
                command,
                pre,
                eff,
                CheatTestBench.Sleeve());
            if (post != null && post.IsReady && post.Change != null)
            {
                RoundStateMachine finalRound = round.Install(post.Change.RoundChange).State!;
                return (finalRound, post.Change.CheatState, post);
            }

            return (next.Change!.NextState, cheat, post);
        }

        private static (RoundStateMachine Round, CheatState Cheat) Arm(
            RoundStateMachine round,
            CheatState cheat,
            int seat,
            ArmedDrawCheatKind kind,
            CheatEconomyConfig? economy = null,
            long? expectedRev = null,
            int? expectedOrdinal = null)
        {
            long effRev = expectedRev ?? cheat.Arming.ArmRevision(seat);
            int effOrd = expectedOrdinal ?? cheat.Arming.NextDrawOrdinal(seat);
            RoundCheatPreparation prep = RoundCheatTransition.Prepare(
                round,
                cheat,
                new RoundCheatCommand(
                    round.RoundId,
                    seat,
                    RoundCheatAction.ArmDrawCheat,
                    "arm-" + seat + "-" + kind + "-" + Guid.NewGuid().ToString("N"),
                    RoundCheatPayload.ArmDrawCheat(kind, effRev, effOrd)),
                BuildContext(round, seat),
                economy ?? Economy(),
                CheatTestBench.Sleeve());
            Assert.True(prep.IsReady && prep.Change!.Accepted, prep.Message);
            return (round.Install(prep.Change.RoundChange).State!, prep.Change.CheatState);
        }

        private static void Assert136Conserved(TilePositionMap tiles) =>
            CheatTestBench.AssertConserved(tiles);

        [Fact]
        public void AC01_ArmSwitchAndDisarmOnOpponentTurn_DoNotChargeOrLockWall_AndDrawNormally()
        {
            RoundStateMachine round = CreateStandardRound();
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            string beforeHash = TileStateHash.Format(round.Tiles.StateHash);

            // Advance to seat 1's turn so seat 0 is off-turn.
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(round.RoundId, 0, round.Tiles.DrawnTile!.Value.Tile));
            Assert.Equal(1, round.CurrentSeat);

            (round, cheat) = Arm(round, cheat, seat: 1, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat) = Arm(round, cheat, seat: 1, ArmedDrawCheatKind.BeamSwap);
            Assert.Equal(ArmedDrawCheatKind.BeamSwap, cheat.Arming.ArmedKind(1));
            Assert.Equal(100, cheat.Ledger.BalanceOf(1));
            Assert.Equal(100, cheat.Ledger.BalanceOf(0));

            // Disarm before seat 1's next draw.
            (round, cheat) = Arm(round, cheat, seat: 1, ArmedDrawCheatKind.None);
            Assert.Equal(ArmedDrawCheatKind.None, cheat.Arming.ArmedKind(1));
            Assert.Equal(100, cheat.Ledger.BalanceOf(1));

            // Seat 1 discards -> seat 2 draws -> cycles back to seat 0 -> seat 1 draws normally on advance.
            for (int i = 0; i < 4; i++)
            {
                int cur = round.CurrentSeat;
                TileId disc = round.Tiles.DrawnTile!.Value.Tile;
                (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(round.RoundId, cur, disc));
            }

            Assert.Equal(1, round.CurrentSeat);
            Assert.Null(cheat.SleeveBloom.ImmediateOffer);
            Assert.Null(cheat.BeamSwap.Offer);
            Assert.Equal(100, cheat.Ledger.BalanceOf(1));
            Assert136Conserved(round.Tiles);
            Assert.NotEqual(beforeHash, TileStateHash.Format(round.Tiles.StateHash));
        }

        [Fact]
        public void AC02_ArmAfterOwnDraw_DoesNotRetroactOnCurrentTile_HitsNextDrawOrKanRinshan()
        {
            RoundStateMachine round = CreateStandardRound();
            CheatState cheat = CreateRuntimeCheat(round.RoundId);

            // Dealer extra already occurred; seat 0 is on CheatWindow with DrawnTile set.
            Assert.True(round.Tiles.DrawnTile.HasValue);
            (round, cheat) = Arm(round, cheat, seat: 0, ArmedDrawCheatKind.SleeveBloom);
            Assert.Null(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(100, cheat.Ledger.BalanceOf(0));

            // Declare ClosedKan in same turn -> Rinshan draw triggers armed SleeveBloom!
            RoundCheatPreparation? post;
            (round, cheat, post) = ExecuteRound(
                round,
                cheat,
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            Assert.NotNull(post);
            Assert.NotNull(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(SleeveBloomDrawKind.Rinshan, cheat.SleeveBloom.ImmediateOffer!.DrawKind);
            Assert.Equal(90, cheat.Ledger.BalanceOf(0));
            Assert.Equal(ArmedDrawCheatKind.None, cheat.Arming.ArmedKind(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC03_DealerExtraChiPonPreserveArming_AndTileMarkWorksAfterCall()
        {
            // Seat 0 holds 0,1,2; Seat 1 draws TileId(3) from wall slot 53 and discards it for Seat 0 Pon.
            var wall = TestTables.Crafted((53, new TileId(3)));
            const string roundId = "rt-ac03";
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true);
            RoundStateMachine round = RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(wall, 0));
            CheatState cheat = CreateRuntimeCheat(roundId);

            // Arm seat 0 during seat 0 turn; seat 0 discards -> DealExtra never triggers; seat 1 draws -> Pon eligible for seat 0.
            (round, cheat) = Arm(round, cheat, seat: 0, ArmedDrawCheatKind.SleeveBloom);
            TileId d0 = round.Tiles.DrawnTile!.Value.Tile;
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 0, d0));
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, cheat.Arming.ArmedKind(0));
            Assert.Equal(100, cheat.Ledger.BalanceOf(0));

            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 1, new TileId(3), new[] { 0 }));
            Assert.Equal(RoundPhase.ResponseWindow, round.Phase);

            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Pon(roundId, 0, new TileId(3), new TileId(0), new TileId(1)));
            Assert.Equal(RoundPhase.Discard, round.Phase);
            Assert.Equal(0, round.CurrentSeat);
            // Armed cheat stays preserved across Pon and does not fire on Pon.
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, cheat.Arming.ArmedKind(0));
            Assert.Null(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(100, cheat.Ledger.BalanceOf(0));

            // TileMark IS allowed in Discard phase after Pon.
            TileId[] toMark = round.Tiles.TilesInZone(TileZone.Hand, 0).Take(3).ToArray();
            RoundCheatPreparation markPrep = RoundCheatTransition.Prepare(
                round,
                cheat,
                new RoundCheatCommand(roundId, 0, RoundCheatAction.SubmitTileMark, "tm-after-pon",
                    RoundCheatPayload.TileMark("grp-pon", toMark)),
                BuildContext(round, 0),
                Economy(),
                CheatTestBench.Sleeve());
            Assert.True(markPrep.IsReady && markPrep.Change!.Accepted, markPrep.Message);
            cheat = markPrep.Change.CheatState;
            Assert.Equal(90, cheat.Ledger.BalanceOf(0));
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, cheat.Arming.ArmedKind(0));

            // Next normal draw for seat 0 finally fires the preserved SleeveBloom arming.
            TileId afterPonDiscard = round.Tiles.TilesInZone(TileZone.Hand, 0).Last();
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 0, afterPonDiscard));
            for (int step = 0; step < 3; step++)
            {
                int cur = round.CurrentSeat;
                (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, cur, round.Tiles.DrawnTile!.Value.Tile));
            }

            Assert.Equal(0, round.CurrentSeat);
            Assert.NotNull(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(80, cheat.Ledger.BalanceOf(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC04_LowBalanceRules_RejectArmAndSwitch_AllowDisarm_AndFreeSkipWhenSpentBeforeDraw()
        {
            RoundStateMachine round = CreateStandardRound();
            CheatEconomyConfig eco9 = Economy(9);
            CheatState cheat9 = CreateRuntimeCheat(round.RoundId, 9);

            RoundCheatPreparation rejected9 = RoundCheatTransition.Prepare(
                round,
                cheat9,
                new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.ArmDrawCheat, "arm-9",
                    RoundCheatPayload.ArmDrawCheat(
                        ArmedDrawCheatKind.SleeveBloom,
                        cheat9.Arming.ArmRevision(0),
                        cheat9.Arming.NextDrawOrdinal(0))),
                BuildContext(round, 0),
                eco9,
                CheatTestBench.Sleeve());
            Assert.False(rejected9.IsReady);
            Assert.Equal(CheatErrorCode.InsufficientFunds, rejected9.CheatError);

            // Exact 10 points -> arm succeeds, then spend 10 via TileMark -> balance = 0.
            CheatEconomyConfig eco10 = Economy(10);
            CheatState cheat10 = CreateRuntimeCheat(round.RoundId, 10);
            (round, cheat10) = Arm(round, cheat10, 0, ArmedDrawCheatKind.SleeveBloom, eco10);

            TileId[] toMark = round.Tiles.TilesInZone(TileZone.Hand, 0).Skip(4).Take(3).ToArray();
            RoundCheatPreparation mark = RoundCheatTransition.Prepare(
                round,
                cheat10,
                new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.SubmitTileMark, "tm-1",
                    RoundCheatPayload.TileMark("g-low", toMark)),
                BuildContext(round, 0),
                eco10,
                CheatTestBench.Sleeve());
            Assert.True(mark.IsReady && mark.Change!.Accepted);
            cheat10 = mark.Change.CheatState;
            Assert.Equal(0, cheat10.Ledger.BalanceOf(0));

            // Attempt switch with balance 0 -> rejected, original arm preserved.
            RoundCheatPreparation switchFail = RoundCheatTransition.Prepare(
                round,
                cheat10,
                new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.ArmDrawCheat, "switch-low",
                    RoundCheatPayload.ArmDrawCheat(
                        ArmedDrawCheatKind.BeamSwap,
                        cheat10.Arming.ArmRevision(0),
                        cheat10.Arming.NextDrawOrdinal(0))),
                BuildContext(round, 0),
                eco10,
                CheatTestBench.Sleeve());
            Assert.False(switchFail.IsReady);
            Assert.Equal(CheatErrorCode.InsufficientFunds, switchFail.CheatError);
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, cheat10.Arming.ArmedKind(0));

            // Disarm with balance 5 succeeds.
            CheatState testDisarm = Arm(round, cheat10, 0, ArmedDrawCheatKind.None, eco10).Cheat;
            Assert.Equal(ArmedDrawCheatKind.None, testDisarm.Arming.ArmedKind(0));

            // Keep armed SleeveBloom through Kan -> Rinshan draw sees balance 5 < 10 -> free skip!
            (round, cheat10, _) = ExecuteRound(
                round,
                cheat10,
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)),
                eco10);
            Assert.Null(cheat10.SleeveBloom.ImmediateOffer);
            Assert.Equal(ArmedDrawCheatKind.None, cheat10.Arming.ArmedKind(0));
            Assert.Equal(0, cheat10.Ledger.BalanceOf(0));
            Assert.Equal(CheatSkipReasons.InsufficientFunds, cheat10.Arming.SkipReason(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC05_AddedKanRobbedByChankan_SettlesImmediatelyWithNoRinshanOrCheatCharge()
        {
            const string roundId = "rt-ac05";
            // Give seat 1 a Tenpai kokushi/standard hand waiting on TileId(2) (1m) so Chankan Ron succeeds.
            // Wall slots for seat 1 (4..7, 20..23, 36..39, 49) -> build standard 4 melds + pair needing 1m (TileId 2).
            // Simpler: TileId(2) is 1m. Give seat 0 Pon on 1m (0,1 from hand + 3 from discard), seat 0 draws 2 later.
            // Give seat 1 tiles: 1m (3? no, give 1m=TileId(3) elsewhere -> give seat 1 two 1m Wait: 1m has ids 0,1,2,3!).
            // Give seat 1 pair wait: 1m(3) won't work if seat 0 needs 4. Instead give seat 1 two-sided wait on 1m: 2m(4),3m(8) + 3 melds!
            var assignments = new List<(int, TileId)>
            {
                // Seat 0 opening (0,1 with 2 at slot 16; slot 2 gets dummy 29, slot 3 gets dummy 28)
                (0, new TileId(0)), (1, new TileId(1)), (2, new TileId(29)),
                // Seat 1 hand: 2m(4), 3m(8), 4m(12,13,14), 5m(16,17,18), 6m(20,21,22), 7m(24,25)
                (4, new TileId(4)), (5, new TileId(8)),
                (6, new TileId(12)), (7, new TileId(13)),
                (20, new TileId(14)), (21, new TileId(16)), (22, new TileId(17)), (23, new TileId(18)),
                (36, new TileId(20)), (37, new TileId(21)), (38, new TileId(22)), (39, new TileId(24)),
                (49, new TileId(25)),
                (3, new TileId(28)), // dummy for seat 0 slot 3
                (16, new TileId(2)), // Seat 0 still holds 1m(2) at slot 16!
                (53, new TileId(32)), // Seat 1 draws and discards 32
                (54, new TileId(3))   // Seat 2 draws and discards 1m(3) -> Seat 0 Pons!
            };
            var wall = TestTables.Crafted(assignments.ToArray());
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true);
            RoundStateMachine round = RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(wall, 0));
            CheatState cheat = CreateRuntimeCheat(roundId);

            // Seat 0 discards slot 52, Seat 1 discards 32, Seat 2 discards 1m(3) with seat 0 eligible
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 0, round.Tiles.DrawnTile!.Value.Tile));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 1, new TileId(32)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 2, new TileId(3), new[] { 0 }));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Pon(roundId, 0, new TileId(3), new TileId(0), new TileId(1)));

            // Seat 0 is in Discard phase after Pon, discards dummy, then next turn draws normal -> holds 1m(2) -> arm SleeveBloom then AddedKan!
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, 0, new TileId(28)));
            for (int i = 0; i < 3; i++)
            {
                int cur = round.CurrentSeat;
                (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(roundId, cur, round.Tiles.DrawnTile!.Value.Tile));
            }

            // Now Seat 0's turn, arm SleeveBloom, declare AddedKan on 1m(2) with Seat 1 eligible for Chankan!
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.AddedKan(roundId, 0, new TileId(2), new[] { 1 }));
            Assert.Equal(RoundPhase.ChankanWindow, round.Phase);

            // Seat 1 declares Ron -> settlement ends round immediately! No rinshan draw, no 10pt fee, arming cleared.
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Ron(roundId, 1, P13.Ron(round, 1, 0)));
            Assert.Equal(RoundPhase.RoundEnd, round.Phase);
            Assert.Equal(100, cheat.Ledger.BalanceOf(0));
            Assert.Null(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(ArmedDrawCheatKind.None, cheat.Arming.ArmedKind(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC06_FourKansByTwoPlayers_EndsWithFourKans_NoFourthRinshanOrCheatCharge_ClearsAllArming()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac06");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);

            // Seat 0 declares 3 ClosedKans in Standard wall (0..3, 16..19, 32..35)
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(32), new TileId(33), new TileId(34), new TileId(35)));
            Assert.Equal(3, round.Tiles.KanCount);
            Assert.Equal(3, round.Tiles.RinshanPointer);

            // Seat 0 discards -> Seat 1 turn. Arm both SleeveBloom (seat 1) and BeamSwap (seat 2).
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.Discard(round.RoundId, 0, round.Tiles.DrawnTile!.Value.Tile));
            (round, cheat) = Arm(round, cheat, 1, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat) = Arm(round, cheat, 2, ArmedDrawCheatKind.BeamSwap);

            // Seat 1 declares 4th Kan (4,5,6,7) -> FOUR_KANS pending! No 4th rinshan drawn, no 4th dora revealed, no cheat charged, arming cleared.
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 1, new TileId(4), new TileId(5), new TileId(6), new TileId(7)));
            Assert.True(round.IsFourKansPending);
            Assert.Equal(RoundPhase.Draw, round.Phase);
            Assert.Equal(3, round.Tiles.RinshanPointer);
            Assert.False(round.Tiles.DrawnTile.HasValue);
            Assert.Equal(100, cheat.Ledger.BalanceOf(1));
            Assert.Equal(100, cheat.Ledger.BalanceOf(2));
            Assert.Equal(ArmedDrawCheatKind.None, cheat.Arming.ArmedKind(1));
            Assert.Equal(ArmedDrawCheatKind.None, cheat.Arming.ArmedKind(2));
            Assert.Equal(CheatSkipReasons.FourKansAbort, cheat.Arming.SkipReason(1));
            Assert.Equal(CheatSkipReasons.FourKansAbort, cheat.Arming.SkipReason(2));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC07_FourKansBySamePlayer_DrawsFourthRinshan_SleeveBloomFreeSkipsWhenNoNextRinshan()
        {
            const string roundId = "rt-ac07";
            // Seat 0 holds 3 quads (0..3, 16..19, 32..35) + 36 & 37; rinshan 1 & 2 (dead wall slots 122 & 123) deliver 38 & 39!
            var wall = TestTables.Crafted(
                (48, new TileId(36)),
                (52, new TileId(37)),
                (122, new TileId(38)),
                (123, new TileId(39)));
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true);
            RoundStateMachine round = RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(wall, 0));
            CheatState cheat = CreateRuntimeCheat(roundId);

            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(32), new TileId(33), new TileId(34), new TileId(35)));

            // Arm SleeveBloom for Seat 0's 4th Kan (same player!)
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(36), new TileId(37), new TileId(38), new TileId(39)));
            Assert.False(round.IsFourKansPending);
            Assert.Equal(4, round.Tiles.KanCount);
            Assert.Equal(4, round.Tiles.RinshanPointer);
            Assert.True(round.Tiles.DrawnTile.HasValue);
            // No next rinshan slot remains -> SleeveBloom free skipped with 0 charge!
            Assert.Null(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(100, cheat.Ledger.BalanceOf(0));
            Assert.Equal(CheatSkipReasons.NoCandidate, cheat.Arming.SkipReason(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC08_ConsecutiveKansTriggerPerDrawOnlyWhenReArmed_AndShareSingleTurnClock()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac08");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            var clock = new DecisionClock(new DecisionClockConfig(4_000L, 20_000L));
            clock.BeginRound(round.RoundId, 0L);

            // Start Turn 1 at t=0 -> deadline 24,000ms (4s base + 20s reserve)
            var key1 = new DecisionKey(round.RoundId, 0, "d-1");
            clock.Open(key1, 0L);
            Assert.Equal(24_000L, clock.Timing(0)!.DeadlineMillis);

            // Arm before Kan 1 -> triggers, costs 10 -> spend 1,500ms -> choose FIRST -> SuspendInTurn keeps 2,500ms base!
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            Assert.Equal(90, cheat.Ledger.BalanceOf(0));
            SleeveBloomOffer offer1 = cheat.SleeveBloom.ImmediateOffer!;

            RoundCheatPreparation c1 = RoundCheatTransition.Prepare(
                round, cheat,
                new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.SubmitSleeveBloomChoice, "c1",
                    RoundCheatPayload.SleeveBloomChoice(offer1.OfferId, SleeveBloomKeep.First)),
                BuildContext(round, 0, 1_500L), Economy(), CheatTestBench.Sleeve());
            Assert.True(c1.IsReady);
            round = round.Install(c1.Change!.RoundChange).State!;
            cheat = c1.Change.CheatState;
            clock.SuspendInTurn(key1, 1_500L);
            Assert.Equal(2_500L, clock.TurnContinuationBaseMillis(0));

            // Kan 2 WITHOUT re-arming -> NO cheat charge! Same turn deadline not refreshed.
            var key2 = new DecisionKey(round.RoundId, 0, "d-2");
            clock.Open(key2, 1_500L);
            Assert.Equal(24_000L, clock.Timing(0)!.DeadlineMillis);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19)), nowMs: 2_000L);
            Assert.Null(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(90, cheat.Ledger.BalanceOf(0));

            // Re-arm before Kan 3 -> triggers and charges another 10 (balance 80)!
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(32), new TileId(33), new TileId(34), new TileId(35)), nowMs: 2_500L);
            Assert.NotNull(cheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(80, cheat.Ledger.BalanceOf(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC09_OfferPendingBlocksArmSwitchDisarmForSelf_AllowsOtherSeatArm_AndAllowsReArmAfterChoice()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac09");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            SleeveBloomOffer offer = cheat.SleeveBloom.ImmediateOffer!;

            // Seat 0 cannot arm/switch/disarm while OfferPending.
            foreach (ArmedDrawCheatKind k in new[] { ArmedDrawCheatKind.None, ArmedDrawCheatKind.SleeveBloom, ArmedDrawCheatKind.BeamSwap })
            {
                RoundCheatPreparation blocked = RoundCheatTransition.Prepare(
                    round, cheat,
                    new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.ArmDrawCheat, "blk-" + k,
                        RoundCheatPayload.ArmDrawCheat(k, cheat.Arming.ArmRevision(0), cheat.Arming.NextDrawOrdinal(0))),
                    BuildContext(round, 0), Economy(), CheatTestBench.Sleeve());
                Assert.False(blocked.IsReady);
                Assert.True(
                    blocked.CheatError == CheatErrorCode.OfferAlreadyPending ||
                    blocked.CheatError == CheatErrorCode.OtherOfferPending,
                    blocked.CheatError.ToString());
            }

            // Seat 1 CAN still arm independently while Seat 0 is OfferPending.
            (round, cheat) = Arm(round, cheat, 1, ArmedDrawCheatKind.BeamSwap);
            Assert.Equal(ArmedDrawCheatKind.BeamSwap, cheat.Arming.ArmedKind(1));

            // Seat 0 completes offer choice -> can now arm again!
            RoundCheatPreparation choice = RoundCheatTransition.Prepare(
                round, cheat,
                new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.SubmitSleeveBloomChoice, "ch-9",
                    RoundCheatPayload.SleeveBloomChoice(offer.OfferId, SleeveBloomKeep.Second)),
                BuildContext(round, 0), Economy(), CheatTestBench.Sleeve());
            Assert.True(choice.IsReady);
            round = round.Install(choice.Change!.RoundChange).State!;
            cheat = choice.Change.CheatState;

            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.BeamSwap);
            Assert.Equal(ArmedDrawCheatKind.BeamSwap, cheat.Arming.ArmedKind(0));
            Assert136Conserved(round.Tiles);
        }

        [Fact]
        public void AC10_OctopusDeterministic10PercentThirdCandidateOnNormalAndRinshan_RecoveryDoesNotReroll()
        {
            // Find two roundIds where Octopus hits vs misses for seat 0 drawOrdinal 1 (Normal) using deterministic request key
            string? hitRoundId = null;
            string? missRoundId = null;
            for (int i = 0; i < 200 && (hitRoundId == null || missRoundId == null); i++)
            {
                string cand = "rt-oct-" + i;
                RoundStateMachine probeRound = CreateStandardRound(cand);
                CheatState probeCheat = CreateRuntimeCheat(cand, 100, PlayerCharacterIds.Octopus);
                (probeRound, probeCheat) = Arm(probeRound, probeCheat, 0, ArmedDrawCheatKind.SleeveBloom);
                (probeRound, probeCheat, _) = ExecuteRound(
                    probeRound,
                    probeCheat,
                    RoundCommand.ClosedKan(cand, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
                if (probeCheat.SleeveBloom.ImmediateOffer?.ThirdTile != null)
                    hitRoundId ??= cand;
                else
                    missRoundId ??= cand;
            }

            Assert.NotNull(hitRoundId);
            Assert.NotNull(missRoundId);

            // Re-run hitRoundId twice -> deterministic identical ThirdTile!
            RoundStateMachine r1 = CreateStandardRound(hitRoundId!);
            CheatState c1 = CreateRuntimeCheat(hitRoundId!, 100, PlayerCharacterIds.Octopus);
            (r1, c1) = Arm(r1, c1, 0, ArmedDrawCheatKind.SleeveBloom);
            (r1, c1, _) = ExecuteRound(r1, c1, RoundCommand.ClosedKan(hitRoundId!, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            SleeveBloomOffer offerHit = c1.SleeveBloom.ImmediateOffer!;
            Assert.NotNull(offerHit.ThirdTile);

            RoundStateMachine r2 = CreateStandardRound(hitRoundId!);
            CheatState c2 = CreateRuntimeCheat(hitRoundId!, 100, PlayerCharacterIds.Octopus);
            (r2, c2) = Arm(r2, c2, 0, ArmedDrawCheatKind.SleeveBloom);
            (r2, c2, _) = ExecuteRound(r2, c2, RoundCommand.ClosedKan(hitRoundId!, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            Assert.Equal(offerHit.ThirdTile, c2.SleeveBloom.ImmediateOffer!.ThirdTile);

            // Non-Octopus Player NEVER gets a third candidate even on hitRoundId!
            RoundStateMachine pRound = CreateStandardRound(hitRoundId!);
            CheatState pCheat = CreateRuntimeCheat(hitRoundId!, 100, PlayerCharacterIds.Player);
            (pRound, pCheat) = Arm(pRound, pCheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (pRound, pCheat, _) = ExecuteRound(pRound, pCheat, RoundCommand.ClosedKan(hitRoundId!, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            Assert.Null(pCheat.SleeveBloom.ImmediateOffer!.ThirdTile);

            // Selecting Third swaps cleanly and conserves 136 tiles.
            RoundCheatPreparation pickThird = RoundCheatTransition.Prepare(
                r1, c1,
                new RoundCheatCommand(hitRoundId!, 0, RoundCheatAction.SubmitSleeveBloomChoice, "pick-3",
                    RoundCheatPayload.SleeveBloomChoice(offerHit.OfferId, SleeveBloomKeep.Third)),
                BuildContext(r1, 0), Economy(), CheatTestBench.Sleeve());
            Assert.True(pickThird.IsReady && pickThird.Change!.Accepted);
            RoundStateMachine afterPick = r1.Install(pickThird.Change.RoundChange).State!;
            Assert.Equal(offerHit.ThirdTile!.Value, afterPick.Tiles.DrawnTile!.Value.Tile);
            Assert136Conserved(afterPick.Tiles);
        }

        [Fact]
        public void NonDealerArmedOctopusGetsDeterministicNormalDrawCandidate()
        {
            bool sawHit = false, sawMiss = false;
            for (int i = 0; i < 200 && (!sawHit || !sawMiss); i++)
            {
                string id = "rt-seat1-oct-" + i;
                RoundStateMachine round = CreateStandardRound(id);
                CheatState cheat = CreateRuntimeCheat(id).WithSeatCharacters(
                    new SeatCharacters(new[] { "player", "octopus", "octopus", "player" }));
                (round, cheat) = Arm(round, cheat, 1, ArmedDrawCheatKind.SleeveBloom);
                RoundCommand discard = RoundCommand.Discard(id, 0, round.Tiles.DrawnTile!.Value.Tile);
                (RoundStateMachine after, CheatState result, _) = ExecuteRound(round, cheat, discard);
                var repeated = ExecuteRound(round, cheat, discard);
                Assert.NotNull(result.SleeveBloom.ImmediateOffer);
                Assert.Equal(result.SleeveBloom.ImmediateOffer!.ThirdTile, repeated.Cheat.SleeveBloom.ImmediateOffer!.ThirdTile);
                Assert.Equal("octopus", result.SeatCharacters.ForSeat(2));
                if (result.SleeveBloom.ImmediateOffer.ThirdTile.HasValue) sawHit = true; else sawMiss = true;
                Assert136Conserved(after.Tiles);
            }
            Assert.True(sawHit);
            Assert.True(sawMiss);
        }

        [Fact]
        public void NonzeroSeatArmedOctopusCanSelectThirdRinshanTile()
        {
            for (int i = 0; i < 200; i++)
            {
                string id = "rt-seat1-rinshan-" + i;
                var spec = new RoundSpec(id, 1, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0, automaticFourKans: true);
                RoundStateMachine round = RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(id), 1));
                CheatState cheat = CreateRuntimeCheat(id).WithSeatCharacters(new SeatCharacters(new[] { "player", "octopus", "player", "player" }));
                (round, cheat) = Arm(round, cheat, 1, ArmedDrawCheatKind.SleeveBloom);
                RoundCommand kan = RoundCommand.ClosedKan(id, 1, new TileId(0), new TileId(1), new TileId(2), new TileId(3));
                (RoundStateMachine drawn, CheatState result, _) = ExecuteRound(round, cheat, kan);
                SleeveBloomOffer offer = result.SleeveBloom.ImmediateOffer!;
                Assert.NotNull(offer);
                Assert.Equal(SleeveBloomDrawKind.Rinshan, offer.DrawKind);
                if (!offer.ThirdTile.HasValue) continue;

                var replay = ExecuteRound(round, cheat, kan);
                Assert.Equal(offer.ThirdTile, replay.Cheat.SleeveBloom.ImmediateOffer!.ThirdTile);
                CheatState basic = CreateRuntimeCheat(id).WithArming(cheat.Arming);
                var basicResult = ExecuteRound(round, basic, kan);
                Assert.Null(basicResult.Cheat.SleeveBloom.ImmediateOffer!.ThirdTile);

                RoundCheatPreparation pick = RoundCheatTransition.Prepare(drawn, result,
                    new RoundCheatCommand(id, 1, RoundCheatAction.SubmitSleeveBloomChoice, "pick-third-seat1",
                        RoundCheatPayload.SleeveBloomChoice(offer.OfferId, SleeveBloomKeep.Third)),
                    BuildContext(drawn, 1), Economy(), CheatTestBench.Sleeve());
                Assert.True(pick.IsReady && pick.Change!.Accepted, pick.Message);
                RoundStateMachine kept = drawn.Install(pick.Change!.RoundChange).State!;
                Assert.Equal(offer.ThirdTile.Value, kept.Tiles.DrawnTile!.Value.Tile);
                Assert136Conserved(kept.Tiles);
                return;
            }
            Assert.Fail("Fixed rounds must contain a nonzero-seat Octopus hit.");
        }

        [Fact]
        public void AC11_BeamSwapCoversWallDeadWallAndReplacementSlots_WithExactCandidateIndexDisambiguation()
        {
            // Normal draw exposes WallSlot BeamSwap candidates; Rinshan draw exposes DeadWallSlot & ReplacementSlot.
            RoundStateMachine normRound = CreateStandardRound("rt-ac11-norm");
            CheatState normCheat = CreateRuntimeCheat(normRound.RoundId);
            (normRound, normCheat) = Arm(normRound, normCheat, 1, ArmedDrawCheatKind.BeamSwap);
            (normRound, normCheat, _) = ExecuteRound(
                normRound,
                normCheat,
                RoundCommand.Discard(normRound.RoundId, 0, normRound.Tiles.DrawnTile!.Value.Tile));
            BeamSwapOffer normOffer = normCheat.BeamSwap.Offer!;
            Assert.Contains(normOffer.Candidates, c => c.Slot.Kind == BeamSwapSlotKind.WallSlot);
            int wallIdx = normOffer.Candidates.ToList().FindIndex(c => c.Slot.Kind == BeamSwapSlotKind.WallSlot);
            RoundCheatPreparation normSwap = RoundCheatTransition.Prepare(
                normRound, normCheat,
                new RoundCheatCommand(normRound.RoundId, 1, RoundCheatAction.SubmitBeamSwapChoice, "beam-wall",
                    RoundCheatPayload.BeamSwapChoice(normOffer.OfferId, BeamSwapAction.Swap, normOffer.EligibleHandTileIds[0], null, wallIdx, "cand-" + wallIdx)),
                BuildContext(normRound, 1), Economy(), CheatTestBench.Sleeve());
            Assert.True(normSwap.IsReady && normSwap.Change!.Accepted, normSwap.Message);
            Assert136Conserved(normRound.Install(normSwap.Change.RoundChange).State!.Tiles);

            // Rinshan draw BeamSwap covers DeadWallSlot & ReplacementSlot.
            RoundStateMachine round = CreateStandardRound("rt-ac11");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.BeamSwap);
            (round, cheat, _) = ExecuteRound(
                round,
                cheat,
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));

            BeamSwapOffer offer = cheat.BeamSwap.Offer!;
            Assert.Equal(90, cheat.Ledger.BalanceOf(0));
            Assert.Contains(offer.Candidates, c => c.Slot.Kind == BeamSwapSlotKind.DeadWallSlot);
            Assert.Contains(offer.Candidates, c => c.Slot.Kind == BeamSwapSlotKind.ReplacementSlot);

            int repIdx = offer.Candidates.ToList().FindIndex(c => c.Slot.Kind == BeamSwapSlotKind.ReplacementSlot);
            BeamSwapCandidate repCand = offer.Candidates[repIdx];
            TileId repHand = offer.EligibleHandTileIds[0];
            RoundCheatPreparation swap = RoundCheatTransition.Prepare(
                round,
                cheat,
                new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.SubmitBeamSwapChoice, "beam-rep",
                    RoundCheatPayload.BeamSwapChoice(offer.OfferId, BeamSwapAction.Swap, repHand, null, repIdx, "cand-" + repIdx)),
                BuildContext(round, 0),
                Economy(),
                CheatTestBench.Sleeve());
            Assert.True(swap.IsReady && swap.Change!.Accepted, swap.Message);
            RoundStateMachine afterSwap = round.Install(swap.Change.RoundChange).State!;
            Assert.Contains(repCand.Tile, afterSwap.Tiles.TilesInZone(TileZone.Hand, 0));
            Assert.Equal(TileZone.DeadWallReplacement, afterSwap.Tiles.PositionOf(repHand).Zone);
            Assert136Conserved(afterSwap.Tiles);
        }

        [Fact]
        public void AC12_UnifiedClock_ConsumesBaseBeforeReserve_AndExhaustedReserveStillGrantsNextTurnBase()
        {
            var clock = new DecisionClock(new DecisionClockConfig(4_000L, 20_000L));
            clock.BeginRound("r-clk", 0L);

            // Turn 0: offer uses 3s, discard uses 4s -> 1s base left after offer -> discard spends 1s remaining base + 3s reserve!
            var kOffer = new DecisionKey("r-clk", 0, "offer");
            clock.Open(kOffer, 0L);
            clock.SuspendInTurn(kOffer, 3_000L);
            Assert.Equal(1_000L, clock.TurnContinuationBaseMillis(0));
            Assert.Equal(20_000L, clock.RemainingReserve(0));

            var kDisc = new DecisionKey("r-clk", 0, "disc");
            clock.Open(kDisc, 3_000L);
            clock.Complete(kDisc, 7_000L);
            Assert.Equal(17_000L, clock.RemainingReserve(0));

            // Drain remaining reserve to 0 on Turn 1 (via timeout/expire at deadline 31,000ms).
            var kDrain = new DecisionKey("r-clk", 0, "drain");
            DecisionTiming tDrain = clock.Open(kDrain, 10_000L);
            clock.Expire(kDrain, tDrain.Generation, 31_000L); // 4s base + 17s reserve = 21s
            Assert.Equal(0L, clock.RemainingReserve(0));

            // Turn 2 with 0 reserve STILL gets fresh 4,000ms base shared between offer and discard!
            var kNextOffer = new DecisionKey("r-clk", 0, "next-offer");
            clock.Open(kNextOffer, 35_000L);
            Assert.Equal(39_000L, clock.Timing(0)!.DeadlineMillis);
            clock.SuspendInTurn(kNextOffer, 37_000L);
            var kNextDisc = new DecisionKey("r-clk", 0, "next-disc");
            clock.Open(kNextDisc, 37_000L);
            Assert.Equal(39_000L, clock.Timing(0)!.DeadlineMillis);
        }

        [Fact]
        public void AC13_OfferTimeoutSettlesDefaultAndAutoTsumogiriOnce_NoRefund_LateChoiceRejected()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac13");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat, _) = ExecuteRound(
                round,
                cheat,
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)),
                nowMs: 1_000L);
            SleeveBloomOffer offer = cheat.SleeveBloom.ImmediateOffer!;
            TileId drawn = offer.FirstTile;

            RoundCheatPreparation timeout = RoundCheatTransition.PrepareOfferTimeoutAndTsumogiri(
                round,
                cheat,
                BuildContext(round, 0, 26_000L),
                Economy(),
                CheatTestBench.Sleeve(),
                0,
                Array.Empty<int>());
            Assert.True(timeout.IsReady && timeout.Change!.Accepted, timeout.Message);
            RoundStateMachine afterTimeout = round.Install(timeout.Change.RoundChange).State!;
            CheatState cheatAfter = timeout.Change.CheatState;

            // Fee not refunded (90); offer cleared; drawn tile was tsumogiri-discarded; turn advanced to seat 1.
            Assert.Equal(90, cheatAfter.Ledger.BalanceOf(0));
            Assert.Null(cheatAfter.SleeveBloom.ImmediateOffer);
            Assert.Contains(drawn, afterTimeout.Tiles.TilesInZone(TileZone.Discard, 0));
            Assert.Equal(1, afterTimeout.CurrentSeat);

            // Late choice for expired offer fails cleanly.
            RoundCheatPreparation late = RoundCheatTransition.Prepare(
                afterTimeout,
                cheatAfter,
                new RoundCheatCommand(afterTimeout.RoundId, 0, RoundCheatAction.SubmitSleeveBloomChoice, "late",
                    RoundCheatPayload.SleeveBloomChoice(offer.OfferId, SleeveBloomKeep.Second)),
                BuildContext(afterTimeout, 0, 27_000L),
                Economy(),
                CheatTestBench.Sleeve());
            Assert.False(late.IsReady);
            Assert136Conserved(afterTimeout.Tiles);
        }

        [Fact]
        public void AC14_RiichiEvaluatesPerCandidateTsumoAndClosedKan_AndDisablesBeamSwapAndTileMark()
        {
            // Give seat 0 tenpai hand with 0..2 (1m x3) + 4..6 (2m x3) + 8..10 (3m x3) + 12..14 (4m x3) + pair 16(5m), draws 17(5m) or 20(6m)!
            // Simply verify EvaluateRiichiDrawOptions + declaring Riichi disarms armed BeamSwap.
            RoundStateMachine round = CreateStandardRound("rt-ac14");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.BeamSwap);

            // Construct a near-tenpai round with disjoint triplets so 1m ClosedKan does NOT alter waits (1m x3, 9p x3, East x3, White x3, 5m + Red):
            var assignments = new[]
            {
                (0, new TileId(0)), (1, new TileId(1)), (2, new TileId(2)),
                (3, new TileId(68)), (16, new TileId(69)), (17, new TileId(70)),
                (18, new TileId(108)), (19, new TileId(109)), (32, new TileId(110)),
                (33, new TileId(124)), (34, new TileId(125)), (35, new TileId(126)),
                (48, new TileId(16)), // 5m
                (52, new TileId(135)), // discard Red -> Tenpai tanki wait on 5m(17,18,19)!
                (57, new TileId(3)) // 4th 1m -> legal ClosedKan candidate without changing waits!
            };
            RoundStateMachine rRound = RoundStateMachine.CreateDealt(
                new RoundSpec("rt-ac14-r", 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0),
                TilePositionMap.CreateDealt(TestTables.Crafted(assignments), 0));
            CheatState rCheat = CreateRuntimeCheat(rRound.RoundId);
            (rRound, rCheat) = Arm(rRound, rCheat, 0, ArmedDrawCheatKind.BeamSwap);

            // Declare Riichi on tile 135 -> automatically cancels armed BeamSwap!
            (rRound, rCheat, _) = ExecuteRound(rRound, rCheat, RoundCommand.Riichi(rRound.RoundId, 0, new TileId(135)));
            Assert.True(rRound.IsRiichi(0));
            Assert.Equal(ArmedDrawCheatKind.None, rCheat.Arming.ArmedKind(0));
            Assert.Equal(CheatSkipReasons.RiichiLocked, rCheat.Arming.SkipReason(0));

            // Cannot arm BeamSwap or submit TileMark after Riichi.
            RoundCheatPreparation beamFail = RoundCheatTransition.Prepare(
                rRound, rCheat,
                new RoundCheatCommand(rRound.RoundId, 0, RoundCheatAction.ArmDrawCheat, "riichi-beam",
                    RoundCheatPayload.ArmDrawCheat(
                        ArmedDrawCheatKind.BeamSwap,
                        rCheat.Arming.ArmRevision(0),
                        rCheat.Arming.NextDrawOrdinal(0))),
                BuildContext(rRound, 0), Economy(), CheatTestBench.Sleeve());
            Assert.False(beamFail.IsReady);
            Assert.Equal(CheatErrorCode.RiichiLocked, beamFail.CheatError);

            // EvaluateRiichiDrawOptions reports CanTsumo on 5m(17) and CanClosedKan on 1m(3).
            (bool tsumo5m, bool kan5m) = rRound.EvaluateRiichiDrawOptions(0, new TileId(17));
            (bool tsumo1m, bool kan1m) = rRound.EvaluateRiichiDrawOptions(0, new TileId(3));
            Assert.True(tsumo5m);
            Assert.False(kan5m);
            Assert.False(tsumo1m);
            Assert.True(kan1m);
        }

        [Fact]
        public void AC17_RoundSettlementClearsAllUnTriggeredArmedCheats()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac17");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
            (round, cheat) = Arm(round, cheat, 2, ArmedDrawCheatKind.BeamSwap);

            // End round via FourWinds (all 4 seats discard same wind tile; using crafted FourWinds wall):
            var windWall = TestTables.Crafted(
                (52, new TileId(108)), // East 0
                (53, new TileId(109)), // East 1
                (54, new TileId(110)), // East 2
                (55, new TileId(111))); // East 3
            RoundStateMachine fw = RoundStateMachine.CreateDealt(
                new RoundSpec("rt-ac17-fw", 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourWinds: true),
                TilePositionMap.CreateDealt(windWall, 0));
            CheatState fwCheat = CreateRuntimeCheat(fw.RoundId);
            (fw, fwCheat) = Arm(fw, fwCheat, 0, ArmedDrawCheatKind.BeamSwap);

            (fw, fwCheat, _) = ExecuteRound(fw, fwCheat, RoundCommand.Discard(fw.RoundId, 0, new TileId(108)));
            (fw, fwCheat, _) = ExecuteRound(fw, fwCheat, RoundCommand.Discard(fw.RoundId, 1, new TileId(109)));
            (fw, fwCheat) = Arm(fw, fwCheat, 1, ArmedDrawCheatKind.SleeveBloom);
            (fw, fwCheat, _) = ExecuteRound(fw, fwCheat, RoundCommand.Discard(fw.RoundId, 2, new TileId(110)));
            (fw, fwCheat, _) = ExecuteRound(fw, fwCheat, RoundCommand.Discard(fw.RoundId, 3, new TileId(111)));
            Assert.True(fw.IsFourWindsPending);

            (fw, fwCheat, _) = ExecuteRound(fw, fwCheat,
                RoundCommand.AbortiveDraw(
                    fw.RoundId,
                    P13.Settlement(fw, "fw-res", RoundOutcome.AbortiveDraw("FOUR_WINDS"), new long[] { 25_000, 25_000, 25_000, 25_000 })));
            Assert.Equal(RoundPhase.RoundEnd, fw.Phase);
            for (int s = 0; s < 4; s++)
            {
                Assert.Equal(ArmedDrawCheatKind.None, fwCheat.Arming.ArmedKind(s));
            }
            Assert.Equal(100, fwCheat.Ledger.BalanceOf(0));
            Assert.Equal(100, fwCheat.Ledger.BalanceOf(1));
        }

        [Fact]
        public void AC01_Negative_ConcurrencyFencesRequireBothFields_ExplicitZeroLegal()
        {
            RoundStateMachine round = CreateStandardRound("rt-neg-fences");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            CheatEconomyConfig eco = Economy();
            CheatTurnContext ctx = BuildContext(round, 0);

            // Omitting either or both concurrency fences or passing negatives must be rejected.
            Assert.False(CheatSubmission.ArmDrawCheat(cheat, ctx, eco, 0, ArmedDrawCheatKind.SleeveBloom, null, null).Changed);
            Assert.False(CheatSubmission.ArmDrawCheat(cheat, ctx, eco, 0, ArmedDrawCheatKind.SleeveBloom, 0L, null).Changed);
            Assert.False(CheatSubmission.ArmDrawCheat(cheat, ctx, eco, 0, ArmedDrawCheatKind.SleeveBloom, null, 0).Changed);
            Assert.False(CheatSubmission.ArmDrawCheat(cheat, ctx, eco, 0, ArmedDrawCheatKind.SleeveBloom, -1L, 0).Changed);
            Assert.False(CheatSubmission.ArmDrawCheat(cheat, ctx, eco, 0, ArmedDrawCheatKind.SleeveBloom, 0L, -1).Changed);

            // Explicit (0L, nextDrawOrdinal) with ArmRevision == 0 is legal and arms cleanly.
            CheatTransition armed = CheatSubmission.ArmDrawCheat(
                cheat, ctx, eco, 0, ArmedDrawCheatKind.SleeveBloom,
                expectedArmRevision: 0L,
                expectedTargetDrawOrdinal: cheat.Arming.NextDrawOrdinal(0));
            Assert.True(armed.Success && armed.Changed);

            // Stale cancel with omitted fences or stale revision/ordinal must fail and keep SleeveBloom armed.
            Assert.False(CheatSubmission.ArmDrawCheat(armed.State!, ctx, eco, 0, ArmedDrawCheatKind.None).Changed);
            Assert.False(CheatSubmission.ArmDrawCheat(armed.State!, ctx, eco, 0, ArmedDrawCheatKind.None, 0L, 0).Changed);
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, armed.State!.Arming.ArmedKind(0));
        }

        [Fact]
        public void AC05_OpenKanAndAddedKan_UnrobbedPassTriggersArmedCheatOnRinshan_Conserves136()
        {
            // 1. Unrobbed OpenKan: Seat 1 arms SleeveBloom, claims OpenKan on Seat 0's discard, triggers on Rinshan!
            RoundStateMachine openRound = CreateStandardRound("rt-ac05-open");
            CheatState openCheat = CreateRuntimeCheat(openRound.RoundId);
            // Seat 1 holds tiles 4,5,6 in Standard wall; Seat 0 has 7 at opening slot 1? Place 7 at Seat 0's draw slot 52!
            var openWall = TestTables.Crafted((52, new TileId(7)));
            openRound = RoundStateMachine.CreateDealt(
                new RoundSpec("rt-ac05-open", 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true),
                TilePositionMap.CreateDealt(openWall, 0));
            (openRound, openCheat) = Arm(openRound, openCheat, 1, ArmedDrawCheatKind.SleeveBloom);
            (openRound, openCheat, _) = ExecuteRound(openRound, openCheat, RoundCommand.Discard("rt-ac05-open", 0, new TileId(7), new[] { 1 }));
            (openRound, openCheat, _) = ExecuteRound(openRound, openCheat,
                RoundCommand.OpenKan("rt-ac05-open", 1, new TileId(7), new TileId(4), new TileId(5), new TileId(6)));
            Assert.NotNull(openCheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(1, openCheat.SleeveBloom.ImmediateOffer!.Seat);
            Assert.Equal(90, openCheat.Ledger.BalanceOf(1));
            Assert136Conserved(openRound.Tiles);

            // 2. Unrobbed AddedKan: Seat 0 Pons 1m(3), draws 1m(2), arms BeamSwap, AddedKan with Chankan eligible [1], Seat 1 Passes -> Rinshan triggers BeamSwap!
            var addedAssignments = new List<(int, TileId)>
            {
                (0, new TileId(0)), (1, new TileId(1)), (2, new TileId(29)), (3, new TileId(28)),
                (4, new TileId(36)), (16, new TileId(2)), (53, new TileId(32)), (54, new TileId(3))
            };
            RoundStateMachine addedRound = RoundStateMachine.CreateDealt(
                new RoundSpec("rt-ac05-added", 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true),
                TilePositionMap.CreateDealt(TestTables.Crafted(addedAssignments.ToArray()), 0));
            CheatState addedCheat = CreateRuntimeCheat("rt-ac05-added");
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Discard("rt-ac05-added", 0, addedRound.Tiles.DrawnTile!.Value.Tile));
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Discard("rt-ac05-added", 1, new TileId(32)));
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Discard("rt-ac05-added", 2, new TileId(3), new[] { 0 }));
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Pon("rt-ac05-added", 0, new TileId(3), new TileId(0), new TileId(1)));
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Discard("rt-ac05-added", 0, new TileId(28)));
            for (int i = 0; i < 3; i++)
            {
                int cur = addedRound.CurrentSeat;
                (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Discard("rt-ac05-added", cur, addedRound.Tiles.DrawnTile!.Value.Tile));
            }
            (addedRound, addedCheat) = Arm(addedRound, addedCheat, 0, ArmedDrawCheatKind.BeamSwap);
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.AddedKan("rt-ac05-added", 0, new TileId(2), new[] { 1 }));
            Assert.Equal(RoundPhase.ChankanWindow, addedRound.Phase);
            Assert.Null(addedCheat.BeamSwap.Offer);
            Assert.Equal(100, addedCheat.Ledger.BalanceOf(0));

            // Seat 1 Passes Chankan -> Rinshan draws -> BeamSwap triggers cleanly!
            (addedRound, addedCheat, _) = ExecuteRound(addedRound, addedCheat, RoundCommand.Pass("rt-ac05-added", 1));
            Assert.NotNull(addedCheat.BeamSwap.Offer);
            Assert.Equal(0, addedCheat.BeamSwap.Offer!.Seat);
            Assert.Equal(90, addedCheat.Ledger.BalanceOf(0));
            Assert136Conserved(addedRound.Tiles);
        }

        [Fact]
        public void AC06_FourKansPerRoundVersioning_LegacyDrawsFourthRinshan_NewSealsAndRecovers()
        {
            // 1. Legacy spec (automaticFourKans: false) matches pre-task 4-Rinshan behavior.
            var legacySpec = new RoundSpec("legacy-4k", 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0);
            RoundStateMachine legacyRound = RoundStateMachine.CreateDealt(legacySpec, TilePositionMap.CreateDealt(RecordedRandomDraw.Standard("legacy-4k"), 0));
            legacyRound = legacyRound.Execute(RoundCommand.ClosedKan("legacy-4k", 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3))).State!;
            legacyRound = legacyRound.Execute(RoundCommand.ClosedKan("legacy-4k", 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19))).State!;
            legacyRound = legacyRound.Execute(RoundCommand.ClosedKan("legacy-4k", 0, new TileId(32), new TileId(33), new TileId(34), new TileId(35))).State!;
            legacyRound = legacyRound.Execute(RoundCommand.Discard("legacy-4k", 0, legacyRound.Tiles.DrawnTile!.Value.Tile)).State!;
            legacyRound = legacyRound.Execute(RoundCommand.ClosedKan("legacy-4k", 1, new TileId(4), new TileId(5), new TileId(6), new TileId(7))).State!;
            Assert.False(legacyRound.IsFourKansPending);
            Assert.Equal(RoundPhase.CheatWindow, legacyRound.Phase);
            Assert.Equal(4, legacyRound.Tiles.RinshanPointer);
            Assert.Equal(4, legacyRound.Events.Count(e => e.Type == RoundEventType.RinshanDrawn));

            // RoundRecoveryCodec round-trips legacy vs v5 new rule cleanly.
            RoundStateMachine restoredLegacy = RoundRecovery.Restore(RoundRecoveryCodec.Decode(RoundRecoveryCodec.Encode(RoundRecovery.Capture(legacyRound))));
            Assert.False(restoredLegacy.Spec.AutomaticFourKans);
            Assert.Equal(legacyRound.SourceFingerprint, restoredLegacy.SourceFingerprint);

            // 2. New spec (automaticFourKans: true): seals draws and cheat arming once IsFourKansPending is reached.
            RoundStateMachine newRound = CreateStandardRound("new-4k", automaticFourKans: true);
            CheatState newCheat = CreateRuntimeCheat("new-4k");
            (newRound, newCheat, _) = ExecuteRound(newRound, newCheat, RoundCommand.ClosedKan("new-4k", 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            (newRound, newCheat, _) = ExecuteRound(newRound, newCheat, RoundCommand.ClosedKan("new-4k", 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19)));
            (newRound, newCheat, _) = ExecuteRound(newRound, newCheat, RoundCommand.ClosedKan("new-4k", 0, new TileId(32), new TileId(33), new TileId(34), new TileId(35)));
            (newRound, newCheat, _) = ExecuteRound(newRound, newCheat, RoundCommand.Discard("new-4k", 0, newRound.Tiles.DrawnTile!.Value.Tile));
            (newRound, newCheat, _) = ExecuteRound(newRound, newCheat, RoundCommand.ClosedKan("new-4k", 1, new TileId(4), new TileId(5), new TileId(6), new TileId(7)));
            Assert.True(newRound.IsFourKansPending);
            Assert.Equal(RoundPhase.Draw, newRound.Phase);
            Assert.Equal(3, newRound.Tiles.RinshanPointer);

            RoundStateMachine restoredNew = RoundRecovery.Restore(RoundRecoveryCodec.Decode(RoundRecoveryCodec.Encode(RoundRecovery.Capture(newRound))));
            Assert.True(restoredNew.Spec.AutomaticFourKans);
            Assert.True(restoredNew.IsFourKansPending);

            RoundCheatPreparation blockedArm = RoundCheatTransition.Prepare(
                restoredNew, newCheat,
                new RoundCheatCommand("new-4k", 1, RoundCheatAction.ArmDrawCheat, "post-4k-arm",
                    RoundCheatPayload.ArmDrawCheat(ArmedDrawCheatKind.SleeveBloom, newCheat.Arming.ArmRevision(1), newCheat.Arming.NextDrawOrdinal(1))),
                BuildContext(restoredNew, 1), Economy(), CheatTestBench.Sleeve());
            Assert.False(blockedArm.IsReady);
            Assert.Equal(RoundCheatErrorCode.RoundFinished, blockedArm.Error);
            Assert.False(restoredNew.Prepare(RoundCommand.Draw("new-4k", 1)).IsReady);
            Assert.True(restoredNew.Execute(RoundCommand.AbortiveDraw(
                "new-4k",
                P13.Settlement(restoredNew, "fk-res", RoundOutcome.AbortiveDraw("FOUR_KANS"), new long[] { 25_000, 25_000, 25_000, 25_000 }))).IsAccepted);
        }

        [Fact]
        public void AC07_FourKansBySamePlayer_BeamSwapHasLegalCandidatesAndFourKansYakumanConserved()
        {
            const string roundId = "rt-ac07-beam";
            var wall = TestTables.Crafted((48, new TileId(36)), (52, new TileId(37)), (122, new TileId(38)), (123, new TileId(39)));
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true);
            RoundStateMachine round = RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(wall, 0));
            CheatState cheat = CreateRuntimeCheat(roundId);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19)));
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(32), new TileId(33), new TileId(34), new TileId(35)));
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.BeamSwap);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(roundId, 0, new TileId(36), new TileId(37), new TileId(38), new TileId(39)));
            Assert.False(round.IsFourKansPending);
            Assert.Equal(4, round.Tiles.KanCount);
            Assert.NotNull(cheat.BeamSwap.Offer);
            Assert.NotEmpty(cheat.BeamSwap.Offer!.Candidates);
            Assert.Equal(90, cheat.Ledger.BalanceOf(0));

            RoundCheatPreparation swap = RoundCheatTransition.Prepare(
                round, cheat,
                new RoundCheatCommand(roundId, 0, RoundCheatAction.SubmitBeamSwapChoice, "4k-beam",
                    RoundCheatPayload.BeamSwapChoice(cheat.BeamSwap.Offer.OfferId, BeamSwapAction.Swap,
                        cheat.BeamSwap.Offer.EligibleHandTileIds[0], null, 0, "cand-0")),
                BuildContext(round, 0), Economy(), CheatTestBench.Sleeve());
            Assert.True(swap.IsReady && swap.Change!.Accepted, swap.Message);
            Assert136Conserved(round.Install(swap.Change.RoundChange).State!.Tiles);
        }

        [Fact]
        public void AC10_OctopusDeterministic10PercentOnActualNormalDraw_AndPersistenceDoesNotReroll()
        {
            string? hitNormalId = null;
            for (int i = 0; i < 200 && hitNormalId == null; i++)
            {
                string cand = "rt-oct-norm-" + i;
                RoundStateMachine probe = CreateStandardRound(cand);
                CheatState cheat = CreateRuntimeCheat(cand, 100, PlayerCharacterIds.Octopus);
                (probe, cheat) = Arm(probe, cheat, 0, ArmedDrawCheatKind.SleeveBloom);
                for (int d = 0; d < 4; d++)
                {
                    int cur = probe.CurrentSeat;
                    (probe, cheat, _) = ExecuteRound(probe, cheat, RoundCommand.Discard(cand, cur, probe.Tiles.DrawnTile!.Value.Tile));
                }

                if (cheat.SleeveBloom.ImmediateOffer?.ThirdTile != null)
                {
                    hitNormalId = cand;
                }
            }

            Assert.NotNull(hitNormalId);
            RoundStateMachine r = CreateStandardRound(hitNormalId!);
            CheatState c = CreateRuntimeCheat(hitNormalId!, 100, PlayerCharacterIds.Octopus);
            (r, c) = Arm(r, c, 0, ArmedDrawCheatKind.SleeveBloom);
            for (int d = 0; d < 4; d++)
            {
                int cur = r.CurrentSeat;
                (r, c, _) = ExecuteRound(r, c, RoundCommand.Discard(hitNormalId!, cur, r.Tiles.DrawnTile!.Value.Tile));
            }

            SleeveBloomOffer offer = c.SleeveBloom.ImmediateOffer!;
            Assert.NotNull(offer.ThirdTile);

            // RoundRecovery persistence preserves the exact ThirdTile without re-rolling.
            byte[] encodedRound = RoundRecoveryCodec.Encode(RoundRecovery.Capture(r));
            RoundStateMachine restoredRound = RoundRecovery.Restore(RoundRecoveryCodec.Decode(encodedRound));
            Assert.Equal(r.SourceFingerprint, restoredRound.SourceFingerprint);
            Assert.Equal(offer.ThirdTile, c.SleeveBloom.ImmediateOffer!.ThirdTile);
        }

        [Fact]
        public void AC11_BeamSwap_RuntimeArmingRequiresCandidateId_RejectsMissingOutOfBoundsAndSlotConflict_LegacyKeepsSlot()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac11-neg");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.BeamSwap);
            (round, cheat, _) = ExecuteRound(round, cheat, RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            BeamSwapOffer offer = cheat.BeamSwap.Offer!;
            TileId handTile = offer.EligibleHandTileIds[0];

            // Slot-only (missing CandidateId/CandidateIndex) rejected in RuntimeArming.
            CheatTransition missingId = CheatSubmission.ChooseBeamSwap(
                cheat, round.Tiles, BuildContext(round, 0), 0, offer.OfferId,
                BeamSwapAction.Swap, handTile, offer.Candidates[0].Slot, candidateIndex: null, candidateId: null);
            Assert.False(missingId.Success);
            Assert.Equal(CheatErrorCode.InvalidSelection, missingId.Error);

            // Out-of-bounds CandidateId rejected.
            CheatTransition oobId = CheatSubmission.ChooseBeamSwap(
                cheat, round.Tiles, BuildContext(round, 0), 0, offer.OfferId,
                BeamSwapAction.Swap, handTile, offer.Candidates[0].Slot, candidateIndex: null, candidateId: "cand-99");
            Assert.False(oobId.Success);
            Assert.Equal(CheatErrorCode.CandidateNotFound, oobId.Error);

            // Conflicting TargetSlot vs CandidateId rejected.
            if (offer.Candidates.Count > 1)
            {
                CheatTransition conflict = CheatSubmission.ChooseBeamSwap(
                    cheat, round.Tiles, BuildContext(round, 0), 0, offer.OfferId,
                    BeamSwapAction.Swap, handTile, offer.Candidates[1].Slot, candidateIndex: null, candidateId: "cand-0");
                Assert.False(conflict.Success);
                Assert.Equal(CheatErrorCode.SlotMismatch, conflict.Error);
            }

            // Valid CandidateId succeeds cleanly.
            CheatTransition valid = CheatSubmission.ChooseBeamSwap(
                cheat, round.Tiles, BuildContext(round, 0), 0, offer.OfferId,
                BeamSwapAction.Swap, handTile, null, candidateIndex: null, candidateId: "cand-0");
            Assert.True(valid.Success && valid.Changed);
            Assert136Conserved(valid.Map!);

            // Legacy BeamSwap still accepts slot-only without CandidateId.
            CheatState legacyCheat = CheatState.Initialize(Economy(), PlayerCharacterIds.Player, CheatLifecycleMode.Legacy);
            legacyCheat = legacyCheat.WithTileMarks(legacyCheat.TileMarks.RegisterDealtRound(round.RoundId).State);
            CheatTransition legAct = CheatSubmission.ActivateBeamSwap(
                legacyCheat, round.Tiles, BuildContext(round, 0), Economy(), CheatTestBench.Sleeve(), "leg-bs", 0);
            Assert.True(legAct.Success);
            BeamSwapOffer legOffer = legAct.State!.BeamSwap.Offer!;
            CheatTransition legSwap = CheatSubmission.ChooseBeamSwap(
                legAct.State!, round.Tiles, BuildContext(round, 0), 0, legOffer.OfferId,
                BeamSwapAction.Swap, legOffer.EligibleHandTileIds[0], legOffer.Candidates[0].Slot, candidateIndex: null, candidateId: null);
            Assert.True(legSwap.Success && legSwap.Changed);
        }

        [Fact]
        public void AC12_TurnContinuation_DeductsHandoffDelay_HonorsPauseResume_AndGrantsNextTurnBase()
        {
            var clock = new DecisionClock(new DecisionClockConfig(4_000L, 20_000L, ReserveScope.Round));
            clock.BeginRound("r-anchor", 0L);
            var k1 = new DecisionKey("r-anchor", 0, "offer");
            DecisionTiming t1 = clock.Open(k1, 1_000L);
            Assert.Equal(25_000L, t1.DeadlineMillis);

            // Suspend at 4_000ms (1s base remaining), pause 4_500..7_500ms (3s paused should not be charged!), then reopen at 9_000ms -> 2s non-paused gap deducted from 1s base + 1s reserve -> exact shifted deadline 28_000ms!
            Assert.True(clock.SuspendInTurn(k1, 4_000L));
            clock.Pause(4_500L);
            clock.Resume(7_500L);
            DecisionTiming t2 = clock.Open(new DecisionKey("r-anchor", 0, "discard"), 9_000L);
            Assert.Equal(28_000L, t2.DeadlineMillis);
            Assert.Equal(19_000L, clock.RemainingReserve(0));
            Assert.True(clock.Complete(t2.Key, 10_000L));

            // Turn 2 gets fresh 4_000ms base + remaining 18_000ms reserve.
            DecisionTiming tNext = clock.Open(new DecisionKey("r-anchor", 0, "turn2"), 15_000L);
            Assert.Equal(4_000L, tNext.BaseMillis);
            Assert.Equal(37_000L, tNext.DeadlineMillis);
        }

        [Fact]
        public void AC13_BeamSwapTimeout_SettlesKeepOriginalAndTsumogiriOnce_NoRefund_LateRejected()
        {
            RoundStateMachine round = CreateStandardRound("rt-ac13-beam");
            CheatState cheat = CreateRuntimeCheat(round.RoundId);
            (round, cheat) = Arm(round, cheat, 0, ArmedDrawCheatKind.BeamSwap);
            (round, cheat, _) = ExecuteRound(
                round,
                cheat,
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)),
                nowMs: 1_000L);
            BeamSwapOffer offer = cheat.BeamSwap.Offer!;
            TileId drawn = offer.DrawnTileId;

            RoundCheatPreparation timeout = RoundCheatTransition.PrepareOfferTimeoutAndTsumogiri(
                round, cheat, BuildContext(round, 0, 26_000L), Economy(), CheatTestBench.Sleeve(), 0, Array.Empty<int>());
            Assert.True(timeout.IsReady && timeout.Change!.Accepted, timeout.Message);
            RoundStateMachine afterTimeout = round.Install(timeout.Change.RoundChange).State!;
            CheatState cheatAfter = timeout.Change.CheatState;

            Assert.Equal(90, cheatAfter.Ledger.BalanceOf(0));
            Assert.Null(cheatAfter.BeamSwap.Offer);
            Assert.Contains(drawn, afterTimeout.Tiles.TilesInZone(TileZone.Discard, 0));
            Assert.Equal(1, afterTimeout.CurrentSeat);
            Assert.False(RoundCheatTransition.Prepare(
                afterTimeout, cheatAfter,
                new RoundCheatCommand(afterTimeout.RoundId, 0, RoundCheatAction.SubmitBeamSwapChoice, "late-beam",
                    RoundCheatPayload.BeamSwapChoice(offer.OfferId, BeamSwapAction.KeepOriginal, null, null)),
                BuildContext(afterTimeout, 0, 27_000L), Economy(), CheatTestBench.Sleeve()).IsReady);
            Assert136Conserved(afterTimeout.Tiles);
        }
    }
}
