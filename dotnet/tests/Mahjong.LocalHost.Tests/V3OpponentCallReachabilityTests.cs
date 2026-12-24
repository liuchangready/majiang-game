using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.LocalHost;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class V3OpponentCallReachabilityTests
    {
        private readonly ITestOutputHelper _output;
        public V3OpponentCallReachabilityTests(ITestOutputHelper output) { _output = output; }

        [Fact]
        public Task PlayerSessionPonSmoke() => PlayerSessionReceivesRealAiCallAndLaterDiscard(2, RoundMeldKind.Pon);
        [Fact]
        public Task PlayerSessionSeatOnePonSmoke() => PlayerSessionReceivesRealAiCallAndLaterDiscard(1, RoundMeldKind.Pon);
        [Fact]
        public Task PlayerSessionChiSmoke() => PlayerSessionReceivesRealAiCallAndLaterDiscard(1, RoundMeldKind.Chi);
        [Fact]
        public Task PlayerSessionClosedKanPlaceholderSmoke() => PlayerSessionReceivesRealAiCallAndLaterDiscard(3, RoundMeldKind.ClosedKan);

        [Theory]
        [InlineData(1, RoundMeldKind.Chi)] [InlineData(2, RoundMeldKind.Chi)] [InlineData(3, RoundMeldKind.Chi)]
        [InlineData(1, RoundMeldKind.Pon)] [InlineData(2, RoundMeldKind.Pon)] [InlineData(3, RoundMeldKind.Pon)]
        [InlineData(1, RoundMeldKind.OpenKan)] [InlineData(2, RoundMeldKind.OpenKan)] [InlineData(3, RoundMeldKind.OpenKan)]
        [InlineData(1, RoundMeldKind.ClosedKan)] [InlineData(2, RoundMeldKind.ClosedKan)] [InlineData(3, RoundMeldKind.ClosedKan)]
        [InlineData(1, RoundMeldKind.AddedKan)] [InlineData(2, RoundMeldKind.AddedKan)] [InlineData(3, RoundMeldKind.AddedKan)]
        public async Task ControlledAiCallIsAcceptedAndHasLaterLegalDiscard(int caller, RoundMeldKind kind)
        {
            await using var harness = new P41Harness();
            var policy = new Mahjong.Unity.Tests.PlayMode.V3ControlledCallPolicy(caller, kind);
            var observer = new Observer();
            harness.Options.InitialRound = Mahjong.Unity.Tests.PlayMode.V3ControlledCallFixtures.BuildInitial(caller, kind);
            if (kind != RoundMeldKind.ClosedKan)
                Assert.True(LocalCandidateProvider.DeriveEligibleSeatsForDiscard(harness.Options.InitialRound, Mahjong.Unity.Tests.PlayMode.V3ControlledCallFixtures.SourceSeat(caller, kind),
                    TileId.FromTypeIndex(4, 3), null, null).Contains(caller), "The fixture must make the requested response legal.");
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.UseFourSecondTurns = true;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                DiscardDelay = TimeSpan.FromSeconds(2), OrdinaryPolicyTimeout = TimeSpan.FromSeconds(8) };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, timeout.Token);
            LocalTableRuntime runtime = room.AuthorityForTest!;
            while (!observer.Records.Any(r => r.Seat == caller && r.ReasonCode == "ORDINARY_FORCED_APPLIED" &&
                r.Detail == "Accepted:" + (kind == RoundMeldKind.Chi ? "Chi" : kind == RoundMeldKind.Pon ? "Pon" : "Kan")))
            {
                harness.Clock.MonotonicMillis += 100; harness.Clock.UtcNowMs += 100;
                await Task.Delay(20, timeout.Token);
            }
            long acceptedVersion = observer.Records.First(r => r.Seat == caller && r.ReasonCode == "ORDINARY_FORCED_APPLIED" &&
                r.Detail == "Accepted:" + (kind == RoundMeldKind.Chi ? "Chi" : kind == RoundMeldKind.Pon ? "Pon" : "Kan")).StateVersion;
            // Advance only the injected test clock; the production two-second minimum remains configured.
            harness.Clock.MonotonicMillis += 2100; harness.Clock.UtcNowMs += 2100;
            while (!observer.Records.Any(r => r.Seat == caller && r.ReasonCode == "ORDINARY_FORCED_APPLIED" && r.Detail == "Accepted:Discard" && r.StateVersion > acceptedVersion))
            { harness.Clock.MonotonicMillis += 100; harness.Clock.UtcNowMs += 100; await Task.Delay(20, timeout.Token); }
            var records = await runtime.StoreForTest.LoadEventsAfterAsync(harness.Options.RoomId, new EventSeq(0), timeout.Token);
            RoundEventType wanted = kind == RoundMeldKind.Chi ? RoundEventType.ChiDeclared : kind == RoundMeldKind.Pon ? RoundEventType.PonDeclared : RoundEventType.KanDeclared;
            var calls = records.Where(r => r.Type == wanted && r.Seat == caller).ToArray();
            Assert.True(calls.Length == 1, "The controlled run must commit exactly one target call.");
            TableEventRecord call = calls[0];
            TableEventRecord? nextDiscard = records.FirstOrDefault(r => r.Type == RoundEventType.TileDiscarded && r.Seat == caller && r.Seq.Value > call.Seq.Value);
            Assert.True(nextDiscard != null, "A later discard must be accepted.");
            TableEventProjectionInput input = Assert.IsType<TableEventProjectionInput>(TableEventProjection.FromRoundEvent(call));
            var viewer = Assert.IsType<TableProjectedEvent>(TableEventProjection.Project(input, TableProjectionAudience.ForSeat(0), new TableProjectionPolicy()));
            var spectator = Assert.IsType<TableProjectedEvent>(TableEventProjection.Project(input, TableProjectionAudience.Spectator, new TableProjectionPolicy()));
            Assert.Equal(call.Seq, viewer.EventSeq); Assert.Equal((uint)call.Ordinal, viewer.EventOrdinal);
            Assert.Equal(viewer.EventSeq, spectator.EventSeq);
            if (kind == RoundMeldKind.ClosedKan) { Assert.Empty(viewer.TileIds); Assert.Empty(spectator.TileIds); }
            var nextInput = Assert.IsType<TableEventProjectionInput>(TableEventProjection.FromRoundEvent(nextDiscard!));
            var nextVisible = Assert.IsType<TableProjectedEvent>(TableEventProjection.Project(nextInput, TableProjectionAudience.ForSeat(0), new TableProjectionPolicy()));
            Assert.Equal(nextDiscard!.Seq, nextVisible.EventSeq);
            RoundStateMachine state = runtime.ActorForTest.GetRoundStateForHost();
            Assert.True(state.Melds.Any(m => m.Seat == caller && m.Kind == kind), "The authorized meld kind must match the target.");
            Assert.Equal(136, TilePositionMap.Validate(state.Tiles).AssignedCount);
            _output.WriteLine($"seat={caller} kind={kind} seq={call.Seq.Value} ordinal={call.Ordinal} next=Public:TileDiscarded next_seq={nextDiscard!.Seq.Value} next_ordinal={nextDiscard.Ordinal}");
        }

        [Theory]
        [InlineData(1, RoundMeldKind.Chi)] [InlineData(2, RoundMeldKind.Chi)] [InlineData(3, RoundMeldKind.Chi)]
        [InlineData(1, RoundMeldKind.Pon)] [InlineData(2, RoundMeldKind.Pon)] [InlineData(3, RoundMeldKind.Pon)]
        [InlineData(1, RoundMeldKind.OpenKan)] [InlineData(2, RoundMeldKind.OpenKan)] [InlineData(3, RoundMeldKind.OpenKan)]
        [InlineData(1, RoundMeldKind.ClosedKan)] [InlineData(2, RoundMeldKind.ClosedKan)] [InlineData(3, RoundMeldKind.ClosedKan)]
        [InlineData(1, RoundMeldKind.AddedKan)] [InlineData(2, RoundMeldKind.AddedKan)] [InlineData(3, RoundMeldKind.AddedKan)]
        public Task PlayerSessionReceivesRealAiCallAndLaterDiscard(int caller, RoundMeldKind kind) =>
            PlayerSessionRun(caller, kind, false);

        [Theory]
        [InlineData(1, RoundMeldKind.Pon)] [InlineData(2, RoundMeldKind.Pon)] [InlineData(3, RoundMeldKind.Pon)]
        [InlineData(1, RoundMeldKind.OpenKan)] [InlineData(2, RoundMeldKind.OpenKan)] [InlineData(3, RoundMeldKind.OpenKan)]
        public Task PlayerDiscardCanBeClaimed(int caller, RoundMeldKind kind) => PlayerSessionRun(caller, kind, true);

        private async Task PlayerSessionRun(int caller, RoundMeldKind kind, bool humanSource)
        {
            await using var harness = new P41Harness();
            var policy = new Mahjong.Unity.Tests.PlayMode.V3ControlledCallPolicy(caller, kind, true, humanSource);
            var observer = new Observer();
            harness.Options.InitialRound = Mahjong.Unity.Tests.PlayMode.V3ControlledCallFixtures.BuildInitial(caller, kind, humanSource);
            if (kind != RoundMeldKind.ClosedKan)
                Assert.True(LocalCandidateProvider.DeriveEligibleSeatsForDiscard(harness.Options.InitialRound, Mahjong.Unity.Tests.PlayMode.V3ControlledCallFixtures.SourceSeat(caller, kind, humanSource),
                    TileId.FromTypeIndex(4, 3), null, null).Contains(caller), "The fixture must make the requested response legal.");
            harness.Options.Environment = LocalHostEnvironment.System;
            harness.Options.SeatPlan = LocalTableSeatPlan.SingleHumanSeatZero;
            harness.Options.UseFourSecondTurns = true;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                DiscardDelay = TimeSpan.FromSeconds(2), OrdinaryPolicyTimeout = TimeSpan.FromSeconds(8) };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            ITableChannel channel = await LocalTableHost.CreateChannelAsync(harness.Options, timeout.Token);
            string ticket = LocalTableHost.IssueTicket(harness.Options);
            await channel.OpenAsync(new TableChannelConnectRequest(ticket, "v3-player-session", null), timeout.Token);
            var session = new TableSession(channel, new InMemoryOutboxStore());
            var events = new ConcurrentQueue<TableVisibleEvent>();
            var receipts = new ConcurrentQueue<string>();
            var humanActions = new List<string>();
            session.ReceiptResolved += (_, args) => receipts.Enqueue(args.Resolution.ReceiptStatus + ":" + args.Resolution.ReasonCode);
            session.SnapshotChanged += (_, args) => { foreach (var ev in args.VisibleEventBatch.PlayableEvents) events.Enqueue(ev); };
            using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            Task pump = Task.CompletedTask;
            try
            {
                await session.OpenAsync(new TableSessionOpenRequest(ticket, "v3-player-session"), timeout.Token);
                pump = Task.Run(async () => { try { while (!pumpStop.IsCancellationRequested) await session.PumpOnceAsync(pumpStop.Token); } catch (OperationCanceledException) { } }, pumpStop.Token);
                while (session.State != TableConnectionState.Ready)
                {
                    if (session.State == TableConnectionState.Faulted) throw new InvalidOperationException("Player baseline faulted: " + session.LastError);
                    if (pump.IsFaulted) await pump;
                    await Task.Delay(20, timeout.Token);
                }
                Assert.Equal(0, session.Binding!.SeatId);
                policy.Release();
                bool Matches(TableVisibleEvent ev) => ev.Seat == caller &&
                    (kind == RoundMeldKind.Chi ? ev.Type == ProtocolEventType.ChiDeclared : kind == RoundMeldKind.Pon ? ev.Type == ProtocolEventType.PonDeclared :
                    ev.Type == ProtocolEventType.KanDeclared && ev.Payload.KanType == (kind == RoundMeldKind.OpenKan ? ProtocolMeldType.OpenKan :
                        kind == RoundMeldKind.ClosedKan ? ProtocolMeldType.ClosedKan : ProtocolMeldType.AddedKan));
                string? lastDecision = null;
                TableVisibleEvent? call = null, next = null;
                long diagnosticStart = Environment.TickCount64;
                while (call == null || next == null)
                {
                    if (session.State == TableConnectionState.Faulted)
                        throw new InvalidOperationException("Player session faulted: " + session.LastError);
                    if (((kind == RoundMeldKind.Pon && (caller == 1 || caller == 2)) || (kind == RoundMeldKind.Chi && caller == 1)) &&
                        Environment.TickCount64 - diagnosticStart > 12000)
                        throw new InvalidOperationException("No target event; state=" + session.State + " publicTypes=" +
                            string.Join(",", events.Select(e => e.Type.ToString() + ":" + e.Seat)) + " decisions=" +
                            string.Join(",", observer.Records.Select(r => r.Seat + ":" + r.ReasonCode + ":" + r.Detail)) +
                            " phase=" + session.PlayerSnapshot?.PublicView?.Board?.Phase + " actionTypes=" +
                            string.Join(",", session.PlayerSnapshot?.PrivateView?.Decision?.Actions.Select(a => a.ActionType.ToString()) ?? Array.Empty<string>()) +
                            " human=" + string.Join(",", humanActions) + " sourcePublicMatches=" + events.Any(e => e.Type == ProtocolEventType.TileDiscarded && e.Seat == 0 && e.TileId == (uint)TileId.FromTypeIndex(4, 3).Value) +
                            " receipts=" + string.Join(",", receipts) + " error=" + session.LastError);
                    call ??= events.FirstOrDefault(Matches);
                    if (call != null) next = events.FirstOrDefault(ev => ev.Seat == caller && ev.Type == ProtocolEventType.TileDiscarded && ev.EventSeq > call.EventSeq);
                    var snapshot = session.PlayerSnapshot;
                    var decision = snapshot?.PrivateView?.Decision;
                    if (decision != null && decision.DecisionId != lastDecision)
                    {
                        uint desired = (uint)TileId.FromTypeIndex(4, 3).Value;
                        bool needsSource = kind != RoundMeldKind.ClosedKan && Mahjong.Unity.Tests.PlayMode.V3ControlledCallFixtures.SourceSeat(caller, kind, humanSource) == 0 && call == null;
                        var option = decision.Actions.FirstOrDefault(a => a.ActionType == (uint)ProtocolActionType.Pass) ??
                            (needsSource ? decision.Actions.FirstOrDefault(a => a.ActionType == (uint)ProtocolActionType.DiscardTile && a.TileIds.Contains(desired)) : null) ??
                            decision.Actions.FirstOrDefault(a => a.ActionType == (uint)ProtocolActionType.DiscardTile && a.TileIds.Count > 0);
                        if (option != null)
                        {
                            lastDecision = decision.DecisionId;
                            var action = (ProtocolActionType)option.ActionType;
                            uint selected = needsSource && option.TileIds.Contains(desired)
                                ? desired : option.TileIds.Count > 0 ? option.TileIds[0] : 0;
                            uint[]? tiles = action == ProtocolActionType.DiscardTile ? new[] { selected } : null;
                            humanActions.Add(action + (action == ProtocolActionType.DiscardTile ? ":source=" + (selected == desired) : string.Empty));
                            var payload = CommandPayloadFactory.SubmitAction(snapshot!.RoundId, decision.DecisionId, decision.ControlEpoch, action, tileIds: tiles);
                            string requestId = "v3-matrix-" + Guid.NewGuid().ToString("N");
                            var command = new ProtocolCommand(CommandKind.SubmitAction, payload, new RequestId(requestId),
                                session.Binding.Scope.ScopeId, new StateVersion(snapshot.StateVersion), new RoundId(snapshot.RoundId),
                                decisionId: new DecisionId(decision.DecisionId), controlEpoch: new ControlEpoch(decision.ControlEpoch));
                            var resolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                            EventHandler<TableReceiptResolvedEventArgs> receiptHandler = (_, args) =>
                            { if (args.Command.RequestId == requestId) resolved.TrySetResult(args); };
                            session.ReceiptResolved += receiptHandler;
                            try
                            {
                                Assert.True((await session.SubmitAsync(command, timeout.Token)).Sent);
                                var receipt = await resolved.Task.WaitAsync(timeout.Token);
                                if (receipt.Resolution.ReceiptStatus == ReceiptStatus.Rejected && receipt.Resolution.ReasonCode == "STALE_STATE_VERSION")
                                {
                                    while (session.PlayerSnapshot != null && session.PlayerSnapshot.StateVersion <= snapshot.StateVersion)
                                        await Task.Delay(20, timeout.Token);
                                    lastDecision = null;
                                }
                                else Assert.True(receipt.Resolution.ReceiptStatus == ReceiptStatus.Applied,
                                    "Player action rejected: " + receipt.Resolution.ReasonCode);
                            }
                            finally { session.ReceiptResolved -= receiptHandler; }
                        }
                    }
                    await Task.Delay(20, timeout.Token);
                }
                Assert.Equal(ProtocolEventVisibility.Public, call.Visibility);
                if (kind == RoundMeldKind.ClosedKan)
                {
                    Assert.Empty(call.TileIds);
                    var player = session.PlayerSnapshot!.PublicView.Board!.Players.Single(p => p.Seat == caller);
                    var placeholder = Assert.Single(player.ConcealedMelds);
                    Assert.Equal(Mahjong.Contracts.Wire.MeldType.ClosedKan, placeholder.Type);
                    Assert.Equal(4u, placeholder.TileCount);
                    Assert.Equal(-1, placeholder.FromSeat);
                    Assert.DoesNotContain(player.Melds, m => m.Type == Mahjong.Contracts.Wire.MeldType.ClosedKan);
                }
                Assert.NotNull(observer.Records.FirstOrDefault(r => r.Seat == caller && r.ReasonCode == "ORDINARY_FORCED_APPLIED" &&
                    r.Detail == "Accepted:" + (kind == RoundMeldKind.Chi ? "Chi" : kind == RoundMeldKind.Pon ? "Pon" : "Kan")));
                _output.WriteLine($"seat={caller} kind={kind} seq={call.EventSeq} ordinal={call.EventOrdinal} next=Public:TileDiscarded next_seq={next.EventSeq} next_ordinal={next.EventOrdinal}");
            }
            finally
            {
                policy.Release(); pumpStop.Cancel();
                try { await pump; } catch (OperationCanceledException) { } catch (InvalidOperationException) when (session.State == TableConnectionState.Faulted) { }
                await session.CloseAsync("TEST_DONE", CancellationToken.None);
                await channel.CloseAsync(new TableChannelCloseReason("TEST_DONE", true), CancellationToken.None);
            }
        }

        private sealed class Observer : ILocalAiDecisionObserver
        {
            public ConcurrentQueue<LocalAiDecisionRecord> Records { get; } = new ConcurrentQueue<LocalAiDecisionRecord>();
            public void OnDecision(LocalAiDecisionRecord record) => Records.Enqueue(record);
        }

    }
}
