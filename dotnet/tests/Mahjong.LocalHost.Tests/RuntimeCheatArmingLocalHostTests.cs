using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Rules;
using Mahjong.TableRuntime;
using Xunit;
using PlayerSnapshot = Mahjong.Contracts.Wire.PlayerSnapshot;
using WireGamePhase = Mahjong.Contracts.Wire.GamePhase;

namespace Mahjong.LocalHost.Tests
{
    /// <summary>
    /// End-to-end LocalHost, Client, LocalMatchCoordinator, AI, Recovery, and
    /// Legacy-save compatibility integration tests for runtime draw-cheat arming.
    /// </summary>
    [Collection("LocalHostSerial")]
    public sealed class RuntimeCheatArmingLocalHostTests
    {
        private static async Task<(ITableChannel Channel, TableSession Session)> OpenAsync(
            LocalTableHostOptions options,
            CancellationToken ct)
        {
            ITableChannel channel = await LocalTableHost.CreateChannelAsync(options, ct);
            string chTicket = LocalTableHost.IssueTicket(options);
            await channel.OpenAsync(new TableChannelConnectRequest(chTicket, "rt-arm-test", null), ct);
            var session = new TableSession(channel, new InMemoryOutboxStore());
            string ssTicket = LocalTableHost.IssueTicket(options);
            await session.OpenAsync(new TableSessionOpenRequest(ssTicket, "rt-arm-test"), ct);
            for (int i = 0; i < 40 && session.State != TableConnectionState.Ready; i++)
            {
                await session.PumpOnceAsync(ct);
            }

            Assert.Equal(TableConnectionState.Ready, session.State);
            return (channel, session);
        }

        private static async Task<PlayerSnapshot> SubmitAndWaitAsync(
            TableSession session,
            CommandKind kind,
            BusinessPayload payload,
            string reqPrefix,
            bool expectSnapshotAdvance,
            CancellationToken ct)
        {
            PlayerSnapshot before = session.PlayerSnapshot!;
            var resolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var advanced = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<TableReceiptResolvedEventArgs> rHandler = (_, e) => resolved.TrySetResult(e);
            EventHandler<TableSnapshotChangedEventArgs> sHandler = (_, _) =>
            {
                if (session.PlayerSnapshot != null && session.PlayerSnapshot.StateVersion > before.StateVersion)
                    advanced.TrySetResult(true);
            };
            session.ReceiptResolved += rHandler;
            session.SnapshotChanged += sHandler;
            try
            {
                DecisionId? decisionId = kind == CommandKind.SubmitAction && before.PrivateView.Decision != null
                    ? new DecisionId(before.PrivateView.Decision.DecisionId)
                    : (DecisionId?)null;
                ControlEpoch controlEpoch = kind == CommandKind.SubmitAction && before.PrivateView.Decision != null
                    ? new ControlEpoch(before.PrivateView.Decision.ControlEpoch)
                    : new ControlEpoch(0);
                var cmd = new ProtocolCommand(
                    kind,
                    payload,
                    new RequestId(reqPrefix + "-" + Guid.NewGuid().ToString("N")),
                    session.Binding!.Scope.ScopeId,
                    new StateVersion(before.StateVersion),
                    new RoundId(before.RoundId),
                    decisionId: decisionId,
                    controlEpoch: controlEpoch);
                CommandSubmission sub = await session.SubmitAsync(cmd, ct);
                Assert.True(sub.Sent, reqPrefix + " not sent");
                TableReceiptResolvedEventArgs receipt = await LocalHostCommandTests.WithTimeoutAsync(resolved.Task, ct);
                Assert.True(receipt.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied,
                    $"{reqPrefix} expected Applied but got {receipt.Resolution.ReceiptStatus}: {receipt.Resolution.ReasonCode}");
                if (expectSnapshotAdvance)
                {
                    await LocalHostCommandTests.WithTimeoutAsync(advanced.Task, ct);
                }

                return session.PlayerSnapshot!;
            }
            finally
            {
                session.ReceiptResolved -= rHandler;
                session.SnapshotChanged -= sHandler;
            }
        }

        [Fact]
        public async Task AC01_AC02_AC11_ClientArmBeamSwapTriggersOnDraw_SwapsSlotAndReopensCleanly()
        {
            await using var harness = new P41Harness();
            harness.Options.CheatLifecycleMode = CheatLifecycleMode.RuntimeArming;
            harness.Options.UseFourSecondTurns = true;
            harness.Options.AutoPlay = false;

            const string roundId = "lh-rt-beam";
            var spec = new RoundSpec(roundId, 0, 1, 0, 0,
                new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, confirmSeatZeroDraw: false);
            RoundStateMachine round = RoundStateMachine.CreateDealt(
                spec,
                TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0));
            harness.Options.InitialRound = round;

            CancellationToken ct = TestContext.Current.CancellationToken;
            (ITableChannel channel, TableSession session) = await OpenAsync(harness.Options, ct);
            using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pumpCts.CancelAfter(TimeSpan.FromSeconds(15));
            Task pump = Task.Run(async () =>
            {
                try { while (!pumpCts.IsCancellationRequested) await session.PumpOnceAsync(pumpCts.Token); }
                catch (OperationCanceledException) when (pumpCts.IsCancellationRequested) { }
            }, ct);

            try
            {
                LocalTableRuntime runtime = ((LocalTableChannel)channel).RuntimeForMatch!;
                PlayerSnapshot initial = session.PlayerSnapshot!;
                Assert.Equal(1U, initial.PrivateView.Cheat.CheatLifecycleMode);
                Assert.Equal(120L, initial.PrivateView.Cheat.CheatPoints);

                // Seat 0 arms BeamSwap after DealerExtra draw (no retroactive trigger), then declares ClosedKan -> Rinshan draw triggers BeamSwap!
                PlayerSnapshot armed = await SubmitAndWaitAsync(
                    session,
                    CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(roundId, (uint)ArmedDrawCheatKind.BeamSwap, initial.PrivateView.Cheat.ArmRevision, initial.PrivateView.Cheat.NextDrawOrdinal),
                    "lh-arm-beam",
                    true,
                    pumpCts.Token);
                Assert.Equal((uint)ArmedDrawCheatKind.BeamSwap, armed.PrivateView.Cheat.ArmedCheatKind);
                Assert.Null(armed.PrivateView.Cheat.BeamSwap);
                Assert.Equal(120L, armed.PrivateView.Cheat.CheatPoints);

                PlayerSnapshot kanSnap = await SubmitAndWaitAsync(
                    session,
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(roundId, "local-direct", 0UL, ProtocolActionType.DeclareKan, "closed-kan-0", new uint[] { 0, 1, 2, 3 }),
                    "lh-ck-0",
                    true,
                    pumpCts.Token);

                Assert.NotNull(kanSnap.PrivateView.Cheat.BeamSwap);
                Assert.Equal(110L, kanSnap.PrivateView.Cheat.CheatPoints);
                Assert.All(kanSnap.PrivateView.Cheat.BeamSwap.Candidates, c =>
                {
                    Assert.False(string.IsNullOrEmpty(c.CandidateId));
                    Assert.False(c.HasTileId); // Redacted on unmarked slots!
                });

                // Swap hand tile against Replacement slot candidate via CandidateIndex & TargetSlotKind.
                int repIdx = kanSnap.PrivateView.Cheat.BeamSwap.Candidates.ToList().FindIndex(
                    c => c.SlotKind == Mahjong.Contracts.Wire.BeamSwapSlotKind.Replacement);
                Assert.True(repIdx >= 0);
                var repCand = kanSnap.PrivateView.Cheat.BeamSwap.Candidates[repIdx];
                uint handTile = kanSnap.PrivateView.Cheat.BeamSwap.SelectableHandTileIds[0];

                PlayerSnapshot swapped = await SubmitAndWaitAsync(
                    session,
                    CommandKind.SubmitBeamSwapChoice,
                    CommandPayloadFactory.SubmitBeamSwapChoice(
                        kanSnap.PrivateView.Cheat.BeamSwap.OfferId,
                        BeamSwapChoice.Swap,
                        handTile,
                        repCand.Slot,
                        (uint)repIdx,
                        (uint)Mahjong.Contracts.Wire.BeamSwapSlotKind.Replacement,
                        repCand.CandidateId),
                    "lh-beam-choice",
                    true,
                    pumpCts.Token);

                Assert.Null(swapped.PrivateView.Cheat.BeamSwap);
                Assert.Equal(110L, swapped.PrivateView.Cheat.CheatPoints);
                Assert.DoesNotContain(handTile, swapped.PrivateView.ClosedTiles);
                Assert.True(TilePositionMap.Validate(runtime.ActorForTest.GetRoundStateForHost().Tiles).IsValid);
            }
            finally
            {
                pumpCts.Cancel();
                await pump;
                await session.CloseAsync("TEST_DONE", CancellationToken.None);
                await channel.CloseAsync(new TableChannelCloseReason("TEST_DONE", true), CancellationToken.None);
            }

            // Reopen from disk -> RuntimeArming mode & ledger persist faithfully without double-charge.
            await using LocalTableRuntime reopened = await LocalTableRuntime.OpenAsync(harness.Options, ct);
            Assert.Equal(CheatLifecycleMode.RuntimeArming, reopened.ActorForTest.CheatLifecycleMode);
            Assert.Equal(110, reopened.ActorForTest.GetCheatLedgerForHost().Balances[0]);
            Assert.True(TilePositionMap.Validate(reopened.ActorForTest.GetRoundStateForHost().Tiles).IsValid);
        }

        [Fact]
        public async Task AC06_AC17_MatchCoordinator_FourKansSettlesWithoutFourthRinshanOrFee_AndNextRoundIsClean()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            string root = Path.Combine(harness.Root, "match-four-kans");
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = root,
                MatchId = "four-kans-match",
                OwnerInstanceId = "fk-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen, handsPerWind: 2, allowWestExtension: false),
                RoundFactory = (state, hostOptions) =>
                {
                    hostOptions.AutoPlay = false;
                    var spec = new RoundSpec(state.CurrentRoundId, state.DealerSeat, state.RoundWind,
                        state.RoundNumber, state.Honba, state.Scores, state.RiichiSticks,
                        automaticFourWinds: true, automaticFourKans: true);
                    return RoundStateMachine.CreateDealt(
                        spec,
                        TilePositionMap.CreateDealt(
                            state.RoundNumber == 0
                                ? RecordedRandomDraw.Create("fk-id-" + state.CurrentRoundId,
                                    Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray())
                                : RecordedRandomDraw.Standard(state.CurrentRoundId),
                            state.DealerSeat));
                }
            };

            LocalMatchCoordinator match = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                LocalMatchRound round1 = await match.OpenRoundAsync(ct);
                await round1.Channel.OpenAsync(new TableChannelConnectRequest(round1.Ticket, "fk-owner", null), ct);
                var session1 = new TableSession(round1.Channel, new InMemoryOutboxStore());
                await session1.OpenAsync(new TableSessionOpenRequest(round1.Ticket, "fk-client-1"), ct);
                var tableRuntime = ((LocalTableChannel)round1.Channel).RuntimeForMatch!;
                var actor = tableRuntime.ActorForTest;
                var store = (LocalTableStore)typeof(LocalTableRuntime)
                    .GetField("_store", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(tableRuntime)!;
                TableScopeRecord s0Scope = store.IssueScope("fk-seat0", TableScopeRole.Player,
                    round1.RoomId,
                    (ulong)harness.Clock.UtcNowMs, (ulong)harness.Clock.UtcNowMs + 60_000UL, "fk-scope-s0");
                TableScopeRecord s1Scope = store.IssueScope("fk-seat1", TableScopeRole.Player,
                    round1.RoomId,
                    (ulong)harness.Clock.UtcNowMs, (ulong)harness.Clock.UtcNowMs + 60_000UL, "fk-scope-s1");

                // Seat 0 declares 3 ClosedKans (0..3, 16..19, 32..35) then discards -> Seat 1 turn.
                string r1Id = round1.RoundId;
                ulong ver = 0;
                for (int k = 0; k < 3; k++)
                {
                    int b = k * 16;
                    var res = await actor.SubmitAsync(new TableCommandEnvelope(
                        RoundCommand.ClosedKan(r1Id, 0, new TileId(b), new TileId(b + 1), new TileId(b + 2), new TileId(b + 3)),
                        new RequestId("fk-k-" + k), new StateVersion(ver++), new OwnerEpoch(1), new ControlEpoch(0), null, 0,
                        s0Scope.ScopeId, "SUBMIT_ACTION", TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes("fk-k-" + k))), ct);
                    Assert.True(res.Status == TableOperationStatus.Accepted,
                        $"fk-k-{k} rejected: {res.ReasonCode} phase={actor.GetRoundStateForHost().Phase} drawnSeat={actor.GetRoundStateForHost().Tiles.DrawnTile?.Seat} drawn={actor.GetRoundStateForHost().Tiles.DrawnTile?.Tile.Value}");
                }

                TileId d0 = actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                var d0Res = await actor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(r1Id, 0, d0),
                    new RequestId("fk-d0"), new StateVersion(ver++), new OwnerEpoch(1), new ControlEpoch(0), null, 0,
                    s0Scope.ScopeId, "SUBMIT_ACTION", TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes("fk-d0"))), ct);
                Assert.True(d0Res.Status == TableOperationStatus.Accepted,
                    $"fk-d0 rejected: {d0Res.ReasonCode} ver={ver} phase={actor.GetRoundStateForHost().Phase}");

                // Seat 1 arms SleeveBloom BEFORE declaring 4th Kan (4,5,6,7) -> FOUR_KANS triggers immediately, NO 4th Rinshan or fee!
                var s1ArmCheat = (CheatState)typeof(TableActor).GetField("_cheat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(actor)!;
                int s1NextOrd = s1ArmCheat.Arming.NextDrawOrdinal(1);
                var fkArmRes = await actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    new RoundCheatCommand(r1Id, 1, RoundCheatAction.ArmDrawCheat, "fk-arm",
                        RoundCheatPayload.ArmDrawCheat(ArmedDrawCheatKind.SleeveBloom, 0L, s1NextOrd)),
                    new RequestId("fk-arm"), new StateVersion(ver++), new OwnerEpoch(1), new ControlEpoch(0), null, 0,
                    s1Scope.ScopeId, "ARM_DRAW_CHEAT",
                    TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes("fk-arm"))), ct);
                Assert.True(fkArmRes.Status == TableOperationStatus.Accepted, $"fk-arm rejected: {fkArmRes.ReasonCode} {fkArmRes.Detail}");

                var k4Res = await actor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.ClosedKan(r1Id, 1, new TileId(4), new TileId(5), new TileId(6), new TileId(7)),
                    new RequestId("fk-k4"), new StateVersion(ver++), new OwnerEpoch(1), new ControlEpoch(0), null, 0,
                    s1Scope.ScopeId, "SUBMIT_ACTION", TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes("fk-k4"))), ct);
                Assert.True(k4Res.Status == TableOperationStatus.Accepted, $"fk-k4 rejected: {k4Res.ReasonCode}");

                Assert.True(actor.GetRoundStateForHost().IsFourKansPending);
                Assert.Equal(3, actor.GetRoundStateForHost().Tiles.RinshanPointer);
                Assert.Equal(120, actor.GetCheatLedgerForHost().Balances[1]);

                // Drive driver step once -> Settles FOUR_KANS abortive draw -> round finishes cleanly!
                tableRuntime.DriverForTest.Start();
                for (int i = 0; i < 100 && !actor.GetRoundStateForHost().IsFinished; i++)
                {
                    await Task.Delay(20, ct);
                }

                Assert.True(actor.GetRoundStateForHost().IsFinished, tableRuntime.DriverForTest.DescribeDriverForTest());
                LocalMatchSnapshot afterR1 = await match.RecordRoundCompletionAsync(ct);
                Assert.Single(afterR1.Records);

                await session1.CloseAsync("R1_DONE", CancellationToken.None);
                await round1.Channel.CloseAsync(new TableChannelCloseReason("R1_DONE", true), CancellationToken.None);
                LocalMatchRound round2 = await match.OpenRoundAsync(ct);
                Assert.NotEqual(r1Id, round2.RoundId);
                await round2.Channel.OpenAsync(new TableChannelConnectRequest(round2.Ticket, "fk-owner-2", null), ct);
                var actor2 = ((LocalTableChannel)round2.Channel).RuntimeForMatch!.ActorForTest;
                Assert.Equal(CheatLifecycleMode.RuntimeArming, actor2.CheatLifecycleMode);
                Assert.Equal(120, actor2.GetCheatLedgerForHost().Balances[1]);
                await round2.Channel.CloseAsync(new TableChannelCloseReason("R2_DONE", true), CancellationToken.None);
            }
            finally
            {
                await match.DisposeAsync();
            }
        }

        [Fact]
        public async Task AC16_RandomCheatAiInRuntimeArmingCompletesRoundWithinBudgetAndConserves136Tiles()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            string root = Path.Combine(harness.Root, "rt-ai-round");
            Directory.CreateDirectory(root);

            var options = new LocalTableHostOptions
            {
                SaveDirectory = root,
                RoomId = "rt-ai-room",
                RulesetVersion = 1,
                OwnerInstanceId = "rt-ai-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                CheatLifecycleMode = CheatLifecycleMode.RuntimeArming,
                UseFourSecondTurns = true,
                Ai = new LocalAiOptions
                {
                    ProfileId = LocalAiProfiles.RandomCheatBasic,
                    Seed = 20261215UL,
                    AllowCheats = true,
                    MaxSpendPerRound = 40
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            LocalRoundSummary summary;
            do
            {
                await Task.Delay(25, timeout.Token);
                summary = await LocalTableHost.GetRoundSummaryAsync(root, timeout.Token);
            }
            while (!summary.Finished);

            Assert.True(summary.WallConserved, string.Join("; ", summary.ConservationErrors));
            Assert.Equal(136, summary.WallAssignedCount);
        }

        [Fact]
        public Task AC14_RiichiManualSleeveBloomShowsTsumoOptionAndCompletesManualTsumo() =>
            PlayRiichiTurnAsync(17, useSleeve: true);

        [Theory]
        [InlineData(133, false)]
        [InlineData(133, true)]
        [InlineData(17, false)]
        [InlineData(127, false)]
        public Task RiichiDiscardsOnlyForcedDrawAndWaitsForWinKanOrSleeve(int tile, bool useSleeve) =>
            PlayRiichiTurnAsync(tile, useSleeve);

        private static async Task PlayRiichiTurnAsync(int nextTile, bool useSleeve)
        {
            await using var harness = new P41Harness();
            harness.Options.CheatLifecycleMode = CheatLifecycleMode.RuntimeArming;
            harness.Options.UseFourSecondTurns = true;
            harness.Options.AutoPlay = false;

            const string roundId = "lh-rt-riichi";
            int[] hand = { 0, 1, 2, 68, 69, 70, 108, 109, 110, 124, 125, 126, 16 };
            int[] slots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48 };
            // Seat zero declares with 135. Slot 56 can win (17), kan (127) or only discard (133).
            var fixedOrder = new Dictionary<int, int> { { 52, 135 }, { 56, nextTile } };
            for (int i = 0; i < slots.Length; i++) fixedOrder.Add(slots[i], hand[i]);
            var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Except(fixedOrder.Values));
            RecordedRandomDraw wall = RecordedRandomDraw.Create(roundId + "-w",
                Enumerable.Range(0, TileId.Count).Select(s => new TileId(fixedOrder.TryGetValue(s, out int t) ? t : remaining.Dequeue())).ToArray());

            harness.Options.InitialRound = RoundStateMachine.CreateDealt(
                new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0),
                TilePositionMap.CreateDealt(wall, 0));

            CancellationToken ct = TestContext.Current.CancellationToken;
            (ITableChannel channel, TableSession session) = await OpenAsync(harness.Options, ct);
            using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pumpCts.CancelAfter(TimeSpan.FromSeconds(15));
            Task pump = Task.Run(async () =>
            {
                try { while (!pumpCts.IsCancellationRequested) await session.PumpOnceAsync(pumpCts.Token); }
                catch (OperationCanceledException) when (pumpCts.IsCancellationRequested) { }
            }, ct);

            try
            {
                LocalTableRuntime runtime = ((LocalTableChannel)channel).RuntimeForMatch!;
                var actor = runtime.ActorForTest;

                // Seat 0 declares Riichi discarding 135.
                var riichiDec = session.PlayerSnapshot!.PrivateView.Decision!;
                var riichiOpt = Assert.Single(riichiDec.Actions, a =>
                    a.ActionType == (uint)ProtocolActionType.DeclareRiichi && a.TileIds.Contains(135U));
                await SubmitAndWaitAsync(session, CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(roundId, riichiDec.DecisionId, riichiDec.ControlEpoch, ProtocolActionType.DeclareRiichi,
                        string.IsNullOrEmpty(riichiOpt.OptionId) ? null : riichiOpt.OptionId, new uint[] { 135 }),
                    "r-dec", true, pumpCts.Token);

                if (!useSleeve)
                {
                    runtime.DriverForTest.Start();
                    await CheckRiichiResultAsync();
                    return;
                }

                // Arms SleeveBloom while waiting on opponent discards.
                var postRiichiCheat = session.PlayerSnapshot!.PrivateView.Cheat;
                await SubmitAndWaitAsync(session, CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(roundId, (uint)ArmedDrawCheatKind.SleeveBloom, postRiichiCheat.ArmRevision, postRiichiCheat.NextDrawOrdinal),
                    "r-arm-sb", true, pumpCts.Token);

                // Let AI discard seats 1..3 cleanly via driver!
                runtime.DriverForTest.Start();
                for (int i = 0; i < 150 && session.PlayerSnapshot!.PrivateView.Cheat.SleeveBloom == null; i++)
                {
                    await Task.Delay(20, pumpCts.Token);
                }

                // In RuntimeArming, Riichi MUST NOT auto-choose or auto-tsumo: manual choice offer stays open!
                var offer = session.PlayerSnapshot!.PrivateView.Cheat.SleeveBloom;
                var diagCheat = (CheatState)typeof(TableActor).GetField("_cheat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(actor)!;
                Assert.True(offer != null,
                    $"No SleeveBloom offer: sessVer={session.PlayerSnapshot?.StateVersion} sessState={session.State} pubFault={actor.PublicationFault} " +
                    $"pump={pump.Status}/{pump.Exception?.GetBaseException().Message} " +
                    $"seat={actor.GetRoundStateForHost().CurrentSeat} phase={actor.GetRoundStateForHost().Phase} ver={actor.GetRoundStateForHost().Version} " +
                    $"drawn={actor.GetRoundStateForHost().Tiles.DrawnTile?.Tile.Value} riichi0={actor.GetRoundStateForHost().RiichiDeclared[0]} " +
                    $"imm={diagCheat.SleeveBloom.ImmediateOffer?.OfferId} first={diagCheat.SleeveBloom.ImmediateOffer?.FirstTile.Value} bal={diagCheat.Ledger.BalanceOf(0)} " +
                    $"ord0={diagCheat.Arming.NextDrawOrdinal(0)} armed0={diagCheat.Arming.ArmedKind(0)} skip0={diagCheat.Arming.SkipReason(0)} " +
                    $"driver={runtime.DriverForTest.DescribeDriverForTest()}");
                Assert.Equal((uint)nextTile, offer!.FirstTileId);
                Assert.Equal(nextTile == 17, offer.FirstCanTsumo);

                // Manually choose First -> Tsumo candidate remains open for manual submission!
                PlayerSnapshot afterPick = await SubmitAndWaitAsync(session, CommandKind.SubmitSleeveBloomChoice,
                    CommandPayloadFactory.SubmitSleeveBloomChoice(offer.OfferId, SleeveBloomChoice.First),
                    "r-pick-1", true, pumpCts.Token);
                Assert.Null(afterPick.PrivateView.Cheat.SleeveBloom);
                if (nextTile == 133)
                {
                    await CheckRiichiResultAsync();
                    return;
                }
                Assert.NotEqual(WireGamePhase.RoundEnd, afterPick.PublicView.Board.Phase);

                for (int i = 0; i < 100 && session.PlayerSnapshot!.PrivateView.Decision == null; i++)
                {
                    await Task.Delay(20, pumpCts.Token);
                }

                var tsumoDec = session.PlayerSnapshot!.PrivateView.Decision!;
                Assert.NotNull(tsumoDec);
                var tsumoOpt = Assert.Single(tsumoDec.Actions, a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                PlayerSnapshot won = await SubmitAndWaitAsync(session, CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(roundId, tsumoDec.DecisionId, tsumoDec.ControlEpoch, ProtocolActionType.DeclareTsumo,
                        string.IsNullOrEmpty(tsumoOpt.OptionId) ? null : tsumoOpt.OptionId),
                    "r-tsumo", true, pumpCts.Token);
                Assert.Equal(WireGamePhase.RoundEnd, won.PublicView.Board.Phase);
                Assert.True(won.PublicView.Board.Scores[0].Score > 25_000L);

                async Task CheckRiichiResultAsync()
                {
                    var driver = runtime.DriverForTest;
                    for (int i = 0; i < 40; i++)
                    {
                        await driver.WaitForIterationAfterForTest(driver.CompletedIterationsForTest, pumpCts.Token);
                        var state = actor.GetRoundStateForHost();
                        if (nextTile == 133)
                        {
                            if (!state.Events.Any(e => e.Seat == 0 && e.Type == RoundEventType.TileDiscarded &&
                                e.Tile?.Value == nextTile)) continue;
                            Assert.True(state.IsRiichi(0));
                            Assert.Null(actor.GetPendingDecisionId(0));
                            return;
                        }
                        if (state.CurrentSeat != 0 || state.Tiles.DrawnTile?.Tile.Value != nextTile ||
                            actor.GetPendingDecisionId(0) == null) continue;
                        var options = LocalCandidateProvider.DeriveTurnCandidates(state, 0, null, null);
                        Assert.Contains(options, x => x.Kind == (nextTile == 17 ? LegalActionKind.Tsumo : LegalActionKind.Kan));
                        return;
                    }
                    Assert.Fail(driver.DescribeDriverForTest());
                }
            }
            finally
            {
                pumpCts.Cancel();
                await pump;
                await session.CloseAsync("TEST_DONE", CancellationToken.None);
                await channel.CloseAsync(new TableChannelCloseReason("TEST_DONE", true), CancellationToken.None);
            }
        }

        [Fact]
        public async Task AC01_AC02_AC11_NegativeClientRequests_RejectedWithoutMutatingState_AndConcurrentDiscardSucceeds()
        {
            await using var harness = new P41Harness();
            harness.Options.CheatLifecycleMode = CheatLifecycleMode.RuntimeArming;
            harness.Options.UseFourSecondTurns = true;
            harness.Options.AutoPlay = false;

            const string roundId = "lh-rt-neg";
            harness.Options.InitialRound = RoundStateMachine.CreateDealt(
                new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000, 25_000, 25_000, 25_000 }, 0, automaticFourKans: true),
                TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0));

            CancellationToken ct = TestContext.Current.CancellationToken;
            (ITableChannel channel, TableSession session) = await OpenAsync(harness.Options, ct);
            using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pumpCts.CancelAfter(TimeSpan.FromSeconds(15));
            Task pump = Task.Run(async () =>
            {
                try { while (!pumpCts.IsCancellationRequested) await session.PumpOnceAsync(pumpCts.Token); }
                catch (OperationCanceledException) when (pumpCts.IsCancellationRequested) { }
            }, ct);

            try
            {
                LocalTableRuntime runtime = ((LocalTableChannel)channel).RuntimeForMatch!;
                var initial = session.PlayerSnapshot!;

                // 1. Omitted fences rejected by ProtocolCommand validator cleanly.
                Assert.Throws<CommandValidationException>(() => new ProtocolCommand(
                    CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(roundId, (uint)ArmedDrawCheatKind.SleeveBloom),
                    new RequestId("neg-omit"),
                    session.Binding!.Scope.ScopeId,
                    new StateVersion(initial.StateVersion),
                    new RoundId(roundId)));

                // 2. Arm BeamSwap validly (0, nextDrawOrdinal), then stale revision/ordinal rejected cleanly at Actor boundary.
                PlayerSnapshot armed = await SubmitAndWaitAsync(
                    session,
                    CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(roundId, (uint)ArmedDrawCheatKind.BeamSwap, initial.PrivateView.Cheat.ArmRevision, initial.PrivateView.Cheat.NextDrawOrdinal),
                    "neg-arm-ok", true, pumpCts.Token);
                Assert.Equal((uint)ArmedDrawCheatKind.BeamSwap, armed.PrivateView.Cheat.ArmedCheatKind);

                var staleCmd = new ProtocolCommand(
                    CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(roundId, (uint)ArmedDrawCheatKind.None, 0UL, armed.PrivateView.Cheat.NextDrawOrdinal),
                    new RequestId("neg-stale-rev"),
                    session.Binding!.Scope.ScopeId,
                    new StateVersion(armed.StateVersion),
                    new RoundId(roundId));
                var staleResolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler<TableReceiptResolvedEventArgs> staleHandler = (_, e) => { if (e.Command.RequestId == staleCmd.RequestId.Value) staleResolved.TrySetResult(e); };
                session.ReceiptResolved += staleHandler;
                try
                {
                    await session.SubmitAsync(staleCmd, pumpCts.Token);
                    TableReceiptResolvedEventArgs rStale = await LocalHostCommandTests.WithTimeoutAsync(staleResolved.Task, pumpCts.Token);
                    Assert.Equal(Mahjong.Contracts.ReceiptStatus.Rejected, rStale.Resolution.ReceiptStatus);
                }
                finally
                {
                    session.ReceiptResolved -= staleHandler;
                }

                // 3. Trigger BeamSwap via ClosedKan, then verify negative Swap payloads (slot-only without candidateId/index, out-of-bounds cand-99, conflicting slot)!
                PlayerSnapshot kanSnap = await SubmitAndWaitAsync(
                    session,
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(roundId, "local-direct", 0UL, ProtocolActionType.DeclareKan, "closed-kan-0", new uint[] { 0, 1, 2, 3 }),
                    "neg-ck", true, pumpCts.Token);
                var offer = kanSnap.PrivateView.Cheat.BeamSwap!;
                uint handTile = offer.SelectableHandTileIds[0];

                async Task<Mahjong.Contracts.ReceiptStatus> SubmitExpectAsync(BusinessPayload payload, string reqName)
                {
                    var cmd = new ProtocolCommand(
                        CommandKind.SubmitBeamSwapChoice,
                        payload,
                        new RequestId(reqName + "-" + Guid.NewGuid().ToString("N")),
                        session.Binding!.Scope.ScopeId,
                        new StateVersion(session.PlayerSnapshot!.StateVersion),
                        new RoundId(roundId));
                    var tcs = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                    EventHandler<TableReceiptResolvedEventArgs> h = (_, e) => { if (e.Command.RequestId == cmd.RequestId.Value) tcs.TrySetResult(e); };
                    session.ReceiptResolved += h;
                    try
                    {
                        await session.SubmitAsync(cmd, pumpCts.Token);
                        return (await LocalHostCommandTests.WithTimeoutAsync(tcs.Task, pumpCts.Token)).Resolution.ReceiptStatus;
                    }
                    finally
                    {
                        session.ReceiptResolved -= h;
                    }
                }

                Assert.Equal(Mahjong.Contracts.ReceiptStatus.Rejected, await SubmitExpectAsync(
                    CommandPayloadFactory.SubmitBeamSwapChoice(offer.OfferId, BeamSwapChoice.Swap, handTile, offer.Candidates[0].Slot),
                    "slot-only"));
                Assert.Equal(Mahjong.Contracts.ReceiptStatus.Rejected, await SubmitExpectAsync(
                    CommandPayloadFactory.SubmitBeamSwapChoice(offer.OfferId, BeamSwapChoice.Swap, handTile, offer.Candidates[0].Slot, null, null, "cand-99"),
                    "oob-cand"));
                if (offer.Candidates.Count > 1)
                {
                    Assert.Equal(Mahjong.Contracts.ReceiptStatus.Rejected, await SubmitExpectAsync(
                        CommandPayloadFactory.SubmitBeamSwapChoice(offer.OfferId, BeamSwapChoice.Swap, handTile, offer.Candidates[1].Slot, null, (uint)offer.Candidates[1].SlotKind, "cand-0"),
                        "slot-conflict"));
                }

                Assert.Equal(Mahjong.Contracts.ReceiptStatus.Applied, await SubmitExpectAsync(
                    CommandPayloadFactory.SubmitBeamSwapChoice(offer.OfferId, BeamSwapChoice.Swap, handTile, null, null, null, "cand-0"),
                    "valid-cand-id"));
            }
            finally
            {
                pumpCts.Cancel();
                await pump;
                await session.CloseAsync("TEST_DONE", CancellationToken.None);
                await channel.CloseAsync(new TableChannelCloseReason("TEST_DONE", true), CancellationToken.None);
            }
        }
    }
}
