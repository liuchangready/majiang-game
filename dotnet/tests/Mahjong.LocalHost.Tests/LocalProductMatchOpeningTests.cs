#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalProductMatchOpeningTests
    {
        [Fact]
        public async Task ExhaustiveDrawFromRealHostPublishesAuthorizedTenpaiAndScores()
        {
            await using var harness = new P41Harness();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            CancellationToken ct = timeout.Token;
            const string roundId = "real-exhaustive-projection";
            int[] tenpai = { 0, 1, 2, 8, 9, 10, 72, 73, 74, 52, 53, 54, 36 };
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            TileId[] order = Enumerable.Range(0, TileId.Count).Select(id => new TileId(id)).ToArray();
            var initialLayout = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("real-draw-layout", order), 0);
            int[] handSlots = initialLayout.TilesInZone(TileZone.Hand, 0).Take(13)
                .Select(tile => Array.IndexOf(order, tile)).ToArray();
            for (int i = 0; i < tenpai.Length; i++)
            {
                int from = Array.IndexOf(order, new TileId(tenpai[i]));
                (order[from], order[handSlots[i]]) = (order[handSlots[i]], order[from]);
            }
            var dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("real-draw", order), 0);
            harness.Options.InitialRound = RoundStateMachine.CreateDealt(spec, dealt);
            harness.Options.SeatPlan = LocalTableSeatPlan.AllFourHumanSeats;
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            var sessions = new TableSession[4];
            var pumps = new Task[4];
            using var pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                for (int seat = 0; seat < 4; seat++)
                {
                    LocalTableConnectionTicket ticket = room.CreatePlayerTicket(seat);
                    ITableChannel channel = await room.ConnectAsync(ticket, ct);
                    var session = new TableSession(channel, new InMemoryOutboxStore());
                    sessions[seat] = session;
                    await session.OpenAsync(new TableSessionOpenRequest(ticket.Value, "real-draw-seat-" + seat), ct);
                    pumps[seat] = Task.Run(async () =>
                    {
                        try { while (!pumpCancellation.IsCancellationRequested) await session.PumpOnceAsync(pumpCancellation.Token); }
                        catch (OperationCanceledException) { }
                    }, ct);
                }
                var applied = new System.Collections.Generic.HashSet<string>();
                var tried = new System.Collections.Generic.HashSet<string>();
                int requests = 0;
                while (sessions[0].PlayerSnapshot?.PublicView?.Board?.Phase != GamePhase.RoundEnd)
                {
                    ct.ThrowIfCancellationRequested();
                    bool submitted = false;
                    for (int seat = 0; seat < 4; seat++)
                    {
                        var session = sessions[seat];
                        Assert.True(session.State != TableConnectionState.Faulted, session.LastError);
                        PlayerSnapshot? current = session.PlayerSnapshot;
                        var decision = current?.PrivateView?.Decision;
                        if (decision == null || applied.Contains(seat + ":" + decision.DecisionId)) continue;
                        string attemptKey = seat + ":" + decision.DecisionId + ":" + current!.StateVersion;
                        if (!tried.Add(attemptKey)) continue;
                        var action = decision.Actions.FirstOrDefault(item => item.ActionType == (uint)ProtocolActionType.Pass)
                            ?? decision.Actions.FirstOrDefault(item => item.ActionType == (uint)ProtocolActionType.DiscardTile &&
                                (!current.PrivateView.HasDrawnTileId || item.TileIds.Contains(current.PrivateView.DrawnTileId)))
                            ?? decision.Actions.FirstOrDefault(item => item.ActionType == (uint)ProtocolActionType.DiscardTile);
                        if (action == null) continue;
                        var actionType = (ProtocolActionType)action.ActionType;
                        uint[] tiles = actionType == ProtocolActionType.DiscardTile && current.PrivateView.HasDrawnTileId && action.TileIds.Contains(current.PrivateView.DrawnTileId)
                            ? new[] { current.PrivateView.DrawnTileId } : action.TileIds.ToArray();
                        string request = "real-draw-action-" + ++requests;
                        var resolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                        EventHandler<TableReceiptResolvedEventArgs> handler = (_, args) =>
                        {
                            if (args.Command.Key.RequestId.Value == request) resolved.TrySetResult(args);
                        };
                        session.ReceiptResolved += handler;
                        try
                        {
                            var payload = CommandPayloadFactory.SubmitAction(current.RoundId, decision.DecisionId,
                                decision.ControlEpoch, actionType, optionId: action.OptionId, tileIds: tiles);
                            var command = new ProtocolCommand(CommandKind.SubmitAction, payload, new RequestId(request),
                                session.Binding!.Scope.ScopeId, new StateVersion(current.StateVersion), new RoundId(current.RoundId),
                                new DecisionId(decision.DecisionId), new ControlEpoch(decision.ControlEpoch));
                            Assert.True((await session.SubmitAsync(command, ct)).Sent);
                            TableReceiptResolvedEventArgs receipt = await resolved.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                            if (receipt.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied)
                                applied.Add(seat + ":" + decision.DecisionId);
                            else
                                Assert.Equal("STALE_STATE_VERSION", receipt.Resolution.ReasonCode);
                        }
                        finally { session.ReceiptResolved -= handler; }
                        submitted = true;
                        break;
                    }
                    if (!submitted) await Task.Delay(5, ct);
                }
                PlayerSnapshot snapshot = sessions[0].PlayerSnapshot!;
                Assert.Equal(TableConnectionState.Ready, sessions[0].State);
                Assert.Equal(0, snapshot.PrivateView.Seat);
                var draw = Assert.Single(snapshot.PublicView.SettlementEvents, item => item.DrawGame != null).DrawGame;
                Assert.Equal("EXHAUSTIVE_DRAW", draw.Reason);
                Assert.Contains(0, draw.TenpaiPlayers);
                Assert.InRange(draw.TenpaiPlayers.Count, 1, 3);
                var scores = snapshot.PublicView.Board.Scores.OrderBy(score => score.Seat).Select(score => score.Score).ToArray();
                Assert.Equal(4, scores.Length);
                Assert.Equal(100000, scores.Sum());
                Assert.True(scores[0] > 25000, "The authorized tenpai seat must receive real noten payments.");
                Assert.Contains(scores, score => score < 25000);
            }
            finally
            {
                pumpCancellation.Cancel();
                foreach (Task? pump in pumps) if (pump != null) try { await pump; } catch (OperationCanceledException) { }
                foreach (TableSession? session in sessions) if (session != null) await session.CloseAsync("REAL_DRAW_PROJECTION_DONE", CancellationToken.None);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task FourthFirstDiscardSettlesOnlyFourMatchingWinds(bool sameWind)
        {
            await using var harness = new P41Harness();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            CancellationToken ct = timeout.Token;
            var lastTile = new TileId(sameWind ? 108 : 112);
            RoundStateMachine opening = DealFourWindsFixture(lastTile);
            if (sameWind)
            {
                RoundStateMachine firstGo = opening;
                for (int seat = 1; seat < 4; seat++)
                    firstGo = firstGo.Execute(RoundCommand.Discard(firstGo.RoundId, seat,
                        new TileId(108 + seat), Array.Empty<int>())).State!;
                RoundTransition window = firstGo.Execute(RoundCommand.Discard(firstGo.RoundId, 0, lastTile, new[] { 1 }));
                Assert.Equal(RoundPhase.ResponseWindow, window.State!.Phase);
                Assert.False(window.State.IsFourWindsPending);
                RoundStateMachine pending = window.State.Execute(RoundCommand.Pass(firstGo.RoundId, 1)).State!;
                Assert.True(pending.IsFourWindsPending);
                Assert.Equal(firstGo.Tiles.WallRemaining, pending.Tiles.WallRemaining);
                RoundStateMachine restored = RoundRecoveryCodec.Decode(RoundRecoveryCodec.Encode(
                    RoundRecovery.Capture(pending))).ToStateMachine();
                Assert.True(restored.IsFourWindsPending);
                Assert.False(restored.Execute(RoundCommand.Draw(restored.RoundId, 1)).IsAccepted);
            }

            harness.Options.InitialRound = opening;
            harness.Options.SeatPlan = LocalTableSeatPlan.AllFourHumanSeats;
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            async Task<(TableSession Session, LocalTableRuntime Runtime)> ConnectAsync(int seat)
            {
                LocalTableConnectionTicket ticket = room.CreatePlayerTicket(seat);
                ITableChannel channel = await room.ConnectAsync(ticket, ct);
                var session = new TableSession(channel, new InMemoryOutboxStore());
                await session.OpenAsync(new TableSessionOpenRequest(ticket.Value, "four-winds-seat-" + seat), ct);
                while (session.State != TableConnectionState.Ready)
                {
                    Assert.True(session.State != TableConnectionState.Faulted,
                        session.LastError + " " + DebugTerminationSink.LastTermination?.Detail);
                    await session.PumpOnceAsync(ct);
                }
                return (session, ((LocalTableChannel)channel).RuntimeForMatch!);
            }

            async Task<PlayerSnapshot> DiscardAsync(TableSession session, int seat, TileId tile)
            {
                while (session.PlayerSnapshot?.PrivateView?.Decision == null) await session.PumpOnceAsync(ct);
                PlayerSnapshot before = session.PlayerSnapshot!;
                var decision = before.PrivateView.Decision;
                var discard = decision.Actions.Single(action =>
                    action.ActionType == (uint)ProtocolActionType.DiscardTile && action.TileIds.Contains((uint)tile.Value));
                var payload = CommandPayloadFactory.SubmitAction(before.RoundId, decision.DecisionId,
                    decision.ControlEpoch, ProtocolActionType.DiscardTile, tileIds: discard.TileIds.ToArray(), optionId: discard.OptionId);
                var command = new ProtocolCommand(CommandKind.SubmitAction, payload, new RequestId("first-discard-" + seat),
                    session.Binding!.Scope.ScopeId, new StateVersion(before.StateVersion), new RoundId(before.RoundId),
                    new DecisionId(decision.DecisionId), new ControlEpoch(decision.ControlEpoch));
                Assert.True((await session.SubmitAsync(command, ct)).Sent);
                return before;
            }

            (TableSession player, LocalTableRuntime runtime) = await ConnectAsync(0);
            var sessions = new[] { player, (await ConnectAsync(1)).Session, (await ConnectAsync(2)).Session,
                (await ConnectAsync(3)).Session };
            for (int seat = 1; seat < sessions.Length; seat++)
                await DiscardAsync(sessions[seat], seat, new TileId(108 + seat));

            PlayerSnapshot before = await DiscardAsync(player, 0, lastTile);

            var expectedPhase = sameWind ? GamePhase.RoundEnd : GamePhase.CheatWindow;
            try
            {
                do { await player.PumpOnceAsync(ct); }
                while (player.PlayerSnapshot!.StateVersion <= before.StateVersion ||
                       player.PlayerSnapshot.PublicView.Board.Phase != expectedPhase);
            }
            catch (OperationCanceledException exception)
            {
                var authority = runtime.ActorForTest.GetRoundStateForHost();
                throw new InvalidOperationException(
                    "Client=" + player.PlayerSnapshot?.PublicView.Board.Phase + "; authority=" + authority.Phase +
                    "; pendingFourWinds=" + authority.IsFourWindsPending + "; projection=" + runtime.ActorForTest.PublicationFault +
                    "; driver=" + runtime.DriverForTest.DescribeDriverForTest(), exception);
            }
            PlayerSnapshot after = player.PlayerSnapshot;
            Assert.Equal(before.PublicView.Board.WallRemaining - (sameWind ? 0U : 1U), after.PublicView.Board.WallRemaining);
            if (sameWind)
            {
                Assert.Equal("FOUR_WINDS", Assert.Single(after.PublicView.SettlementEvents, item => item.DrawGame != null).DrawGame.Reason);
                Assert.Equal(before.PublicView.Board.Scores.Select(score => score.Score), after.PublicView.Board.Scores.Select(score => score.Score));
            }
            else
            {
                Assert.Equal(1, after.PublicView.Board.CurrentSeat);
                Assert.Empty(after.PublicView.SettlementEvents);
            }

            foreach (TableSession session in sessions) await session.CloseAsync("TEST_DONE", ct);
        }

        private static RoundStateMachine DealFourWindsFixture(TileId lastTile)
        {
            const int dealerSeat = 1;
            var spec = new RoundSpec("four-winds", dealerSeat, 1, 0, 0,
                new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0, automaticFourWinds: true);
            TileId[] order = Enumerable.Range(0, TileId.Count).Select(id => new TileId(id)).ToArray();
            TilePositionMap layout = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("layout", order), dealerSeat);
            for (int seat = 0; seat < 4; seat++)
            {
                TileId anchor = layout.TilesInZone(TileZone.Hand, seat).First(tile => tile.TypeIndex < 27);
                int from = Array.IndexOf(order, seat == 0 ? lastTile : new TileId(108 + seat));
                int to = Array.IndexOf(order, anchor);
                (order[from], order[to]) = (order[to], order[from]);
            }

            return RoundStateMachine.CreateDealt(spec,
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("winds", order), dealerSeat));
        }

        [Fact]
        public void SinglePlayerBudgetRejectsUnknownLength()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                Mahjong.Domain.Cheat.CheatEconomyConfig.SinglePlayerInitialPoints((MatchLength)255));
        }

        [Theory]
        [InlineData(MatchLength.Tonpuusen, false, 120)]
        [InlineData(MatchLength.Tonpuusen, true, 50)]
        [InlineData(MatchLength.Hanchan, true, 100)]
        public async Task MatchRoundAppliesOpeningChoiceAndKeepsTileConservation(
            MatchLength length, bool singlePlayer, int startingPoints)
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            int roundAiCreated = 0;
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = Path.Combine(harness.Root, "product-opening"),
                MatchId = "product-opening",
                OwnerInstanceId = "product-opening-owner",
                Environment = harness.Options.Environment,
                Rules = new MatchRuleConfig(length),
                UseSinglePlayerBudget = singlePlayer,
                RoundAiFactory = () =>
                {
                    roundAiCreated++;
                    return new LocalAiOptions();
                }
            };
            LocalMatchCoordinator match = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                match.ConfigureNextRound("octopus", false, new ShuffleSelection?[]
                {
                    new ShuffleSelection(ShuffleTarget.Kokushi), null, null, null
                });
                LocalMatchRound round = await match.OpenRoundAsync(ct);
                Assert.Equal(1, roundAiCreated);
                var session = new TableSession(round.Channel, new InMemoryOutboxStore());
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(TimeSpan.FromSeconds(5));
                await session.OpenAsync(new TableSessionOpenRequest(round.Ticket, "product-opening-client"), connect.Token);
                while (session.State != TableConnectionState.Ready)
                    await session.PumpOnceAsync(connect.Token);
                LocalTableRuntime runtime = ((LocalTableChannel)round.Channel).RuntimeForMatch!;
                Assert.True(runtime.StoreForTest.UsesFourSecondTurns);
                TableTimingSnapshot timing = await runtime.ActorForTest.GetTimingSnapshotAsync(ct);
                Assert.All(timing.Seats, seat => Assert.Equal(20_000L, seat.RemainingReserveMillis));
                for (int attempt = 0; timing.Seats[0].Timing == null && attempt < 100; attempt++)
                {
                    await Task.Delay(20, ct);
                    timing = await runtime.ActorForTest.GetTimingSnapshotAsync(ct);
                }
                DecisionTiming firstTurn = Assert.IsType<DecisionTiming>(timing.Seats[0].Timing);
                Assert.Equal(4_000L, firstTurn.BaseMillis);
                Assert.Equal(24_000L, firstTurn.DeadlineMillis - firstTurn.OpensAtMillis);

                RoundStateMachine state = runtime.ActorForTest.GetRoundStateForHost();
                Assert.False(state.Spec.ConfirmSeatZeroDraw);
                ConservationReport conservation = TilePositionMap.Validate(state.Tiles);
                Assert.True(conservation.IsValid);
                Assert.Equal(136, conservation.AssignedCount);
                int[] expected = { startingPoints - 30, startingPoints, startingPoints, startingPoints };
                Assert.Equal(expected, runtime.ActorForTest.GetCheatLedgerForHost().Balances);
                Assert.Throws<InvalidOperationException>(() =>
                    match.ConfigureNextRound("player", false, null));
                await session.CloseAsync("TEST_DONE", CancellationToken.None);
                LocalMatchRound recovered = await match.OpenRoundAsync(ct);
                Assert.Equal(round.RoundId, recovered.RoundId);
                Assert.Equal(2, roundAiCreated);
                await recovered.Channel.OpenAsync(
                    new TableChannelConnectRequest(recovered.Ticket, "product-opening-recovered", null), ct);
                LocalTableRuntime recoveredRuntime = ((LocalTableChannel)recovered.Channel).RuntimeForMatch!;
                Assert.True(recoveredRuntime.StoreForTest.UsesFourSecondTurns);
                Assert.Equal(expected, recoveredRuntime.ActorForTest.GetCheatLedgerForHost().Balances);
            }
            finally
            {
                await match.DisposeAsync();
            }
        }

        [Fact]
        public void MatchClockSpendsOnlyTimeOverFourSecondsAndResetsForNextRound()
        {
            var clock = new DecisionClock(LocalSnapshotFacts.ConfigureDecisionClock(useFourSecondTurns: true));
            clock.BeginRound("east-1", 0L);

            DecisionTiming first = clock.Open(new DecisionKey("east-1", 0, "first"), 0L);
            Assert.True(clock.Complete(first.Key, 4_000L));
            Assert.Equal(20_000L, clock.RemainingReserve(0));

            DecisionTiming second = clock.Open(new DecisionKey("east-1", 0, "second"), 12_000L);
            Assert.True(clock.Complete(second.Key, 19_000L));
            Assert.Equal(17_000L, clock.RemainingReserve(0));
            Assert.Equal(20_000L, clock.RemainingReserve(1));

            DecisionTiming third = clock.Open(new DecisionKey("east-1", 0, "third"), 30_000L);
            Assert.Equal(51_000L, third.DeadlineMillis);
            Assert.False(clock.Expire(third.Key, third.Generation, 50_999L));
            Assert.True(clock.Expire(third.Key, third.Generation, 51_000L));
            Assert.Equal(0L, clock.RemainingReserve(0));
            DecisionTiming fourth = clock.Open(new DecisionKey("east-1", 0, "fourth"), 60_000L);
            Assert.Equal(64_000L, fourth.DeadlineMillis);

            clock.BeginRound("east-2", 65_000L);
            DecisionTiming nextRound = clock.Open(new DecisionKey("east-2", 0, "first"), 65_000L);
            Assert.Equal(89_000L, nextRound.DeadlineMillis);
        }

        [Fact]
        public async Task LegacyRoundRetainsItsClockWhenReopenedWithNewMatchOptions()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            harness.Options.AutoPlay = false;
            await using (LocalTableRuntime initial = await LocalTableRuntime.OpenAsync(harness.Options, ct))
            {
                TableTimingSnapshot timing = await initial.ActorForTest.GetTimingSnapshotAsync(ct);
                Assert.All(timing.Seats, seat => Assert.Equal(3_000L, seat.RemainingReserveMillis));
            }

            harness.Options.UseFourSecondTurns = true;
            await using LocalTableRuntime restored = await LocalTableRuntime.OpenAsync(harness.Options, ct);
            Assert.False(restored.StoreForTest.UsesFourSecondTurns);
            TableTimingSnapshot recovered = await restored.ActorForTest.GetTimingSnapshotAsync(ct);
            Assert.All(recovered.Seats, seat => Assert.Equal(3_000L, seat.RemainingReserveMillis));
        }

        [Fact]
        public async Task AutoDrawHumanSeatAtWallZero_SettlesExhaustiveDrawInsteadOfStallingInDrawPhase()
        {
            await using var harness = new P41Harness();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            CancellationToken ct = timeout.Token;

            const int dealerSeat = 2;
            // Interleave kinds (stride 3 mod 34, copys spread across table) and make seat 0 tsumogiri so WallRemaining hits 0 cleanly.
            var interleaved = new TileId[TileId.Count];
            int write = 0;
            for (int copy = 0; copy < 4; copy++)
            {
                for (int step = 0; step < 34; step++)
                {
                    int kind = (step * 5 + copy * 7) % 34;
                    interleaved[write++] = new TileId(kind * 4 + copy);
                }
            }

            var spec = new RoundSpec("wallzero-autodraw", dealerSeat, 1, 0, 0,
                new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0,
                confirmSeatZeroDraw: false, automaticFourWinds: false, automaticFourKans: true);
            RoundStateMachine initial = RoundStateMachine.CreateDealt(spec,
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("wallzero", interleaved), dealerSeat),
                RoundPhase.CheatWindow);

            harness.Options.ConfirmSeatZeroDraw = false;
            harness.Options.InitialRound = initial;
            harness.Options.SeatPlan = LocalTableSeatPlan.SingleHumanSeatZero;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, AllowCheats = false };
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableConnectionTicket ticket = room.CreatePlayerTicket(0);
            ITableChannel channel = await room.ConnectAsync(ticket, ct);
            var session = new TableSession(channel, new InMemoryOutboxStore());
            await session.OpenAsync(new TableSessionOpenRequest(ticket.Value, "wallzero-human"), ct);

            string? lastDecisionId = null;
            int reqCounter = 0;
            while (!ct.IsCancellationRequested)
            {
                RoundStateMachine live = room.AuthorityForTest!.ActorForTest.GetRoundStateForHost();
                if (live.Phase == RoundPhase.RoundEnd)
                {
                    RoundResult? result = live.GetResult();
                    Assert.NotNull(result);
                    Assert.Equal(RoundOutcomeKind.ExhaustiveDraw, result!.Outcome.Kind);
                    break;
                }

                using (var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    pumpCts.CancelAfter(30);
                    try { await session.PumpOnceAsync(pumpCts.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }

                PlayerSnapshot? snap = session.PlayerSnapshot;
                Mahjong.Contracts.Wire.DecisionView? dec = snap?.PrivateView?.Decision;
                if (snap != null && dec != null &&
                    !string.Equals(dec.DecisionId, lastDecisionId, StringComparison.Ordinal))
                {
                    Mahjong.Contracts.Wire.LegalActionView? chosen = dec.Actions.FirstOrDefault(a => a.ActionType == (uint)ProtocolActionType.DiscardTile)
                        ?? dec.Actions.FirstOrDefault(a => a.ActionType == (uint)ProtocolActionType.Pass)
                        ?? dec.Actions.FirstOrDefault();
                    if (chosen != null)
                    {
                        lastDecisionId = dec.DecisionId;
                        string reqId = "wz-" + (++reqCounter);
                        BusinessPayload payload = CommandPayloadFactory.SubmitAction(
                            snap.RoundId,
                            dec.DecisionId,
                            dec.ControlEpoch,
                            (ProtocolActionType)chosen.ActionType,
                            optionId: chosen.OptionId,
                            tileIds: chosen.TileIds.ToArray());
                        var cmd = new ProtocolCommand(
                            CommandKind.SubmitAction,
                            payload,
                            new RequestId(reqId),
                            session.Binding!.Scope.ScopeId,
                            new StateVersion(snap.StateVersion),
                            new RoundId(snap.RoundId),
                            decisionId: new DecisionId(dec.DecisionId),
                            controlEpoch: new ControlEpoch(dec.ControlEpoch));
                        await session.SubmitAsync(cmd, ct);
                    }
                }
            }

            RoundStateMachine finalState = room.AuthorityForTest!.ActorForTest.GetRoundStateForHost();
            Assert.True(finalState.Phase == RoundPhase.RoundEnd,
                $"Expected RoundEnd after WallRemaining==0, got phase={finalState.Phase} wall={finalState.Tiles.WallRemaining} driver={room.AuthorityForTest.DriverForTest.DescribeDriverForTest()}");
            await session.CloseAsync("TEST_DONE", CancellationToken.None);
        }
    }
}
