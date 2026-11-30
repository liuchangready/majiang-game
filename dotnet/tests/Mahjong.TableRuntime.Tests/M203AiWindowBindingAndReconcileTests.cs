using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class M203AiWindowBindingAndReconcileTests
    {
        private sealed class SteppingClock : ITableClock
        {
            public long MonotonicMillis { get; set; } = 1_000L;
            public long UtcNowMs { get; set; } = 1_700_000_000_000L;
        }

        private sealed class NoopCommitPort : ITableCommitPort
        {
            public ValueTask<TableCommitResult> CommitAsync(TableCommitRequest request, CancellationToken cancellationToken) =>
                new ValueTask<TableCommitResult>(TableCommitResult.Committed());
        }

        private static RoundStateMachine BuildTurnRound(string roundId = "r-m203-bind")
        {
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            var order = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
            var wall = TilePositionMap.CreateDealt(RecordedRandomDraw.Create(roundId + "-seed", order), 0);
            return RoundStateMachine.CreateDealt(spec, wall, RoundPhase.CheatWindow);
        }

        private static TableActorOptions BuildTableOptions(string roomId)
        {
            return new TableActorOptions
            {
                RoomId = roomId,
                InitialControllers = new Dictionary<int, SeatControllerKind>
                {
                    [0] = SeatControllerKind.Computer,
                    [1] = SeatControllerKind.Computer,
                    [2] = SeatControllerKind.Computer,
                    [3] = SeatControllerKind.Computer
                },
                DecisionClockConfig = new DecisionClockConfig(20_000L, 3_000L, ReserveScope.Round),
                CheatEconomy = new CheatEconomyConfig(true, 100, new Dictionary<string, int>
                {
                    [CheatEconomyConfig.TileMarkCostKey] = 1,
                    [CheatEconomyConfig.SleeveBloomCostKey] = 10,
                    [CheatEconomyConfig.BeamSwapCostKey] = 10
                }),
                SleeveBloomConfig = new SleeveBloomConfig(true, 5_000L)
            };
        }

        [Fact]
        public async Task RevalidateAiWindow_AcceptsCurrentAndRejectsStaleSessionRoundVersionControlAndDeadline()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new SteppingClock();
            RoundStateMachine round = BuildTurnRound();
            var options = BuildTableOptions("room-m203-reval");

            await using var actor = new TableActor(options, round, new NoopCommitPort(), clock);
            IReadOnlyList<TileId> hand = round.Tiles.TilesInZone(TileZone.Hand, 0);
            var pending = new PendingDecision(
                new DecisionKey(round.RoundId, 0, "dec-reval-0"),
                0L,
                new[] { new LegalActionOption(LegalActionKind.Discard, 0, hand[0]) },
                round.Tiles.DrawnTile?.Tile);
            Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(pending, ct)).Status);

            TableAiObservationResult cap = await actor.CaptureAiObservationAsync(0, ct);
            Assert.True(cap.IsCaptured);
            AiWindowBinding validBinding = AiWindowBinding.FromObservation(cap);

            TableOperationResult ok = await actor.RevalidateAiWindowAsync(validBinding, ct);
            Assert.Equal(TableOperationStatus.Configured, ok.Status);

            // Wrong session id
            var badSession = new AiWindowBinding(
                "other-room", validBinding.RoundId, 0, AiEncodingWindowKind.Ordinary, validBinding.Phase,
                validBinding.StateVersion, validBinding.ControlEpoch, validBinding.OwnerEpoch,
                validBinding.RecoveryGeneration, validBinding.DecisionId,
                decisionDeadlineMillis: validBinding.DecisionDeadlineMillis);
            Assert.Equal(TableRuntimeReasonCode.RoundMismatch, (await actor.RevalidateAiWindowAsync(badSession, ct)).ReasonCode);

            // Wrong round id
            var badRound = new AiWindowBinding(
                validBinding.SessionId, "other-round", 0, AiEncodingWindowKind.Ordinary, validBinding.Phase,
                validBinding.StateVersion, validBinding.ControlEpoch, validBinding.OwnerEpoch,
                validBinding.RecoveryGeneration, validBinding.DecisionId,
                decisionDeadlineMillis: validBinding.DecisionDeadlineMillis);
            Assert.Equal(TableRuntimeReasonCode.RoundMismatch, (await actor.RevalidateAiWindowAsync(badRound, ct)).ReasonCode);

            // Wrong state version
            var badVer = new AiWindowBinding(
                validBinding.SessionId, validBinding.RoundId, 0, AiEncodingWindowKind.Ordinary, validBinding.Phase,
                new StateVersion(999), validBinding.ControlEpoch, validBinding.OwnerEpoch,
                validBinding.RecoveryGeneration, validBinding.DecisionId,
                decisionDeadlineMillis: validBinding.DecisionDeadlineMillis);
            Assert.Equal(TableRuntimeReasonCode.StaleStateVersion, (await actor.RevalidateAiWindowAsync(badVer, ct)).ReasonCode);

            // Wrong recovery generation
            var badRec = new AiWindowBinding(
                validBinding.SessionId, validBinding.RoundId, 0, AiEncodingWindowKind.Ordinary, validBinding.Phase,
                validBinding.StateVersion, validBinding.ControlEpoch, validBinding.OwnerEpoch,
                validBinding.RecoveryGeneration + 1, validBinding.DecisionId,
                decisionDeadlineMillis: validBinding.DecisionDeadlineMillis);
            Assert.Equal(TableRuntimeReasonCode.StaleRecoveryGeneration, (await actor.RevalidateAiWindowAsync(badRec, ct)).ReasonCode);

            // Reclaim control -> epoch bumps to 1 so old epoch-0 binding fails with StaleControlEpoch,
            // while an epoch-1 binding fails with SeatNotAutomated because seat 0 is now Human.
            Assert.Equal(TableControlStatus.Changed, (await actor.ReclaimControlAsync(
                0, new OwnerEpoch(1), new ControlEpoch(0), "human-reclaim", ct)).Status);
            TableOperationResult afterReclaimOldEpoch = await actor.RevalidateAiWindowAsync(validBinding, ct);
            Assert.Equal(TableOperationStatus.Rejected, afterReclaimOldEpoch.Status);
            Assert.Equal(TableRuntimeReasonCode.StaleControlEpoch, afterReclaimOldEpoch.ReasonCode);

            var humanEpochBinding = new AiWindowBinding(
                validBinding.SessionId, validBinding.RoundId, 0, AiEncodingWindowKind.Ordinary, validBinding.Phase,
                validBinding.StateVersion, 1L, validBinding.OwnerEpoch,
                validBinding.RecoveryGeneration, validBinding.DecisionId,
                decisionDeadlineMillis: validBinding.DecisionDeadlineMillis);
            TableOperationResult afterReclaimHuman = await actor.RevalidateAiWindowAsync(humanEpochBinding, ct);
            Assert.Equal(TableOperationStatus.Rejected, afterReclaimHuman.Status);
            Assert.Equal(TableRuntimeReasonCode.SeatNotAutomated, afterReclaimHuman.ReasonCode);

            // Takeover back -> epoch bumped to 2 -> old binding (epoch 0) fails with StaleControlEpoch
            Assert.Equal(TableControlStatus.Changed, (await actor.RequestTakeoverAsync(
                0, new OwnerEpoch(1), new ControlEpoch(1), "takeover-again", ct)).Status);
            TableOperationResult afterTakeover = await actor.RevalidateAiWindowAsync(validBinding, ct);
            Assert.Equal(TableRuntimeReasonCode.StaleControlEpoch, afterTakeover.ReasonCode);

            // Capture fresh binding at epoch 2, then advance clock past deadline -> DeadlineExpired
            TableAiObservationResult cap2 = await actor.CaptureAiObservationAsync(0, ct);
            AiWindowBinding binding2 = AiWindowBinding.FromObservation(cap2);
            clock.MonotonicMillis = binding2.DecisionDeadlineMillis!.Value;
            TableOperationResult atDeadline = await actor.RevalidateAiWindowAsync(binding2, ct);
            Assert.Equal(TableRuntimeReasonCode.DeadlineExpired, atDeadline.ReasonCode);
        }

        [Fact]
        public async Task ReconcileAiRequest_FindsCommittedOrdinaryAndCheatReceiptsAndDetectsConflicts()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new SteppingClock();
            RoundStateMachine initial = BuildTurnRound("r-m203-reconcile");
            // Seat 0's dealt 14th tile is DealExtra; discard once so Seat 1 draws Normally and can activate SleeveBloom.
            RoundTransition s0Disc = initial.Execute(RoundCommand.Discard("r-m203-reconcile", 0, initial.Tiles.DrawnTile!.Value.Tile, Array.Empty<int>()));
            Assert.True(s0Disc.IsAccepted);
            RoundStateMachine round = s0Disc.State!;
            var options = BuildTableOptions("room-m203-rec");

            await using var actor = new TableActor(options, round, new NoopCommitPort(), clock);

            // 1. Cheat request reconciliation (Seat 1)
            TableAiCheatCaptureResult cheatCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(cheatCap.IsCaptured);
            TableAiCheatPlan sleevePlan = cheatCap.Opportunity!.PlanFor("sleeve-activate")!;
            AiWindowBinding cheatBinding = sleevePlan.BindRequestIdentity(
                AiWindowBinding.FromCheatOpportunity(cheatCap.Opportunity, options.RoomId, round.Phase, false));

            // Before submit -> NotFound
            Assert.Equal(AiReceiptReconcileStatus.NotFound, (await actor.ReconcileAiRequestAsync(cheatBinding, ct)).Status);

            // Submit cheat
            TableOperationResult cheatCommit = await actor.SubmitAiCheatAsync(sleevePlan, false, ct);
            Assert.Equal(TableOperationStatus.Accepted, cheatCommit.Status);

            // Reconcile same original request -> Reconciled!
            AiReceiptReconcileResult cheatRec = await actor.ReconcileAiRequestAsync(cheatBinding, ct);
            Assert.Equal(AiReceiptReconcileStatus.Reconciled, cheatRec.Status);
            Assert.NotNull(cheatRec.ReceiptResult);
            Assert.Equal(TableOperationStatus.Accepted, cheatRec.ReceiptResult!.Status);

            // Different payload digest with same RequestId -> Conflict!
            AiWindowBinding badDigest = cheatBinding.WithRequestIdentity(
                cheatBinding.ScopeId,
                cheatBinding.RequestId!.Value,
                cheatBinding.Api!,
                TablePayloadSha256.Compute(new byte[] { 1, 2, 3, 4 }));
            Assert.Equal(AiReceiptReconcileStatus.Conflict, (await actor.ReconcileAiRequestAsync(badDigest, ct)).Status);

            // Resolve immediate sleeve offer so we can open ordinary decision
            TableAiCheatCaptureResult offerCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            TableAiCheatPlan firstPlan = offerCap.Opportunity!.PlanFor("sleeve-first")!;
            Assert.Equal(TableOperationStatus.Accepted, (await actor.SubmitAiCheatAsync(firstPlan, false, ct)).Status);

            // 2. Ordinary request reconciliation (non-durable in-memory)
            RoundStateMachine cur = actor.GetRoundStateForHost();
            IReadOnlyList<TileId> hand = cur.Tiles.TilesInZone(TileZone.Hand, 1);
            var pending = new PendingDecision(
                new DecisionKey(cur.RoundId, 1, "dec-rec-ord"),
                0L,
                new[] { new LegalActionOption(LegalActionKind.Discard, 1, hand[0]) },
                cur.Tiles.DrawnTile?.Tile);
            Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(pending, ct)).Status);

            TableAiObservationResult obsCap = await actor.CaptureAiObservationAsync(1, ct);
            AiWindowBinding ordBinding = AiWindowBinding.FromObservation(obsCap);
            var reqId = new RequestId("ord-rec-req-1");
            TablePayloadSha256 ordSha = TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes("ord-rec-1"));
            AiWindowBinding boundOrd = ordBinding.WithRequestIdentity(new RequestScopeId("scope-1"), reqId, "AI_DISCARD", ordSha);

            Assert.Equal(AiReceiptReconcileStatus.NotFound, (await actor.ReconcileAiRequestAsync(boundOrd, ct)).Status);

            TableOperationResult ordCommit = await actor.SubmitAsync(
                new TableCommandEnvelope(
                    RoundCommand.Discard(cur.RoundId, 1, hand[0]),
                    reqId,
                    new StateVersion((ulong)obsCap.Observation!.StateVersion),
                    obsCap.OwnerEpoch,
                    new ControlEpoch(0),
                    new DecisionId("dec-rec-ord"),
                    obsCap.RecoveryGeneration,
                    new RequestScopeId("scope-1"),
                    "AI_DISCARD",
                    ordSha,
                    obsCap.Observation.DecisionDeadlineMillis),
                ct);
            Assert.Equal(TableOperationStatus.Accepted, ordCommit.Status);

            AiReceiptReconcileResult ordRec = await actor.ReconcileAiRequestAsync(boundOrd, ct);
            Assert.Equal(AiReceiptReconcileStatus.Reconciled, ordRec.Status);
            Assert.Equal(TableOperationStatus.Accepted, ordRec.ReceiptResult!.Status);
        }

        private sealed class ToggleFaultReceiptStore : IReceiptStore
        {
            private readonly IReceiptStore _inner;
            public ToggleFaultReceiptStore(IReceiptStore inner) => _inner = inner;
            public bool ThrowOnLookup { get; set; }

            public ValueTask<TableDurableReceipt?> TryGetAsync(
                string accountId,
                RequestScopeId scopeId,
                RequestId requestId,
                CancellationToken cancellationToken)
            {
                if (ThrowOnLookup)
                {
                    throw new InvalidOperationException("Simulated receipt store outage.");
                }

                return _inner.TryGetAsync(accountId, scopeId, requestId, cancellationToken);
            }
        }

        [Fact]
        public async Task ReconcileAiRequest_CoversPersistedRejection_WrongSeatSession_LookupOutage_AndColdCheat()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            RoundStateMachine round = BuildTurnRound("r-m203-rec-matrix");
            var cheatCfg = new CheatEconomyConfig(true, 120, new Dictionary<string, int>
            {
                [CheatEconomyConfig.TileMarkCostKey] = 1,
                [CheatEconomyConfig.SleeveBloomCostKey] = 10,
                [CheatEconomyConfig.BeamSwapCostKey] = 10
            });
            CheatLedger ledger = CheatLedger.Initialize(cheatCfg);
            TableControlCheckpoint computerControl = new TableControlCheckpoint(
                new ControlRegistry(
                    new DisconnectPolicy(),
                    P31Fixtures.Controllers(
                        SeatControllerKind.Computer, SeatControllerKind.Computer,
                        SeatControllerKind.Computer, SeatControllerKind.Computer)).Capture(),
                0L);
            TableCheckpoint initialCp = DurableHarness.InitialCheckpoint(round, ledger, control: computerControl);

            await using DurableHarness h = await DurableHarness.CreateAsync(
                ledger: ledger,
                initialCheckpoint: initialCp,
                configure: opts =>
                {
                    opts.DecisionClockConfig = new DecisionClockConfig(20_000L, 3_000L, ReserveScope.Round);
                    opts.InitialControllers = P31Fixtures.Controllers(
                        SeatControllerKind.Computer, SeatControllerKind.Computer,
                        SeatControllerKind.Computer, SeatControllerKind.Computer);
                    opts.CheatEconomy = cheatCfg;
                    opts.SleeveBloomConfig = new SleeveBloomConfig(true, 5_000L);
                });
            TableRecoveryResult rec0 = await h.Actor.RecoverFromStoreAsync(ct);
            Assert.True(rec0.Status == TableRecoveryStatus.Recovered, rec0.ReasonCode + ": " + rec0.Detail);

            string seat1Acct = "local-" + DurableHarness.Room + "-seat1";
            TableScopeRecord s1ScopeRec = h.Scopes.Issue(
                seat1Acct, TableScopeRole.Player, DurableHarness.Room, 0, ulong.MaxValue, "sc-seat1");
            RequestScopeId scope1 = s1ScopeRec.ScopeId;

            AiWindowBinding cheatOriginal;
            AiWindowBinding rejectedOrdinaryBinding;
            AiWindowBinding seat1OrdBinding;

            // Advance seat 0 cleanly through the durable actor so seat 1 draws normally and enters CheatWindow.
            TableAiCheatCaptureResult s0Cap = await h.Actor.CaptureAiCheatOpportunityAsync(0, false, ct);
            Assert.True(s0Cap.IsCaptured);
            AiWindowBinding s0Bind = AiWindowBinding.FromCheatOpportunity(s0Cap.Opportunity!, DurableHarness.Room, round.Phase, false);
            TileId s0DiscardTile = h.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
            TableScopeRecord s0ScopeRec = h.Scopes.Issue("local-" + DurableHarness.Room + "-seat0", TableScopeRole.Player, DurableHarness.Room, 0, ulong.MaxValue, "sc-seat0");
            Assert.Equal(TableOperationStatus.Accepted, (await h.Actor.SubmitAsync(new TableCommandEnvelope(
                RoundCommand.Discard(round.RoundId, 0, s0DiscardTile),
                new RequestId("req-s0-setup"),
                s0Bind.StateVersion,
                s0Bind.OwnerEpoch,
                new ControlEpoch((ulong)s0Bind.ControlEpoch),
                null,
                s0Bind.RecoveryGeneration,
                s0ScopeRec.ScopeId,
                "DISCARD",
                TablePayloadSha256.Compute(new byte[] { 1, 2 })), ct)).Status);

            // Seat 1 paid cheat committed cleanly.
            TableAiCheatCaptureResult cheatCap = await h.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(cheatCap.IsCaptured);
            TableAiCheatPlan sleevePlan = cheatCap.Opportunity!.PlanFor("sleeve-activate")!;
            cheatOriginal = sleevePlan.BindRequestIdentity(
                AiWindowBinding.FromCheatOpportunity(cheatCap.Opportunity, DurableHarness.Room, round.Phase, false));
            Assert.Equal(TableOperationStatus.Accepted, (await h.Actor.SubmitAiCheatAsync(sleevePlan, false, ct)).Status);

            // Resolve immediate sleeve offer and open ordinary decision on seat 1.
            TableAiCheatCaptureResult offerCap = await h.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.Equal(TableOperationStatus.Accepted, (await h.Actor.SubmitAiCheatAsync(offerCap.Opportunity!.PlanFor("sleeve-first")!, false, ct)).Status);

            RoundStateMachine cur = h.Actor.GetRoundStateForHost();
            IReadOnlyList<TileId> hand1 = cur.Tiles.TilesInZone(TileZone.Hand, 1);
            Assert.Equal(TableOperationStatus.Configured, (await h.Actor.OpenDecisionAsync(
                new PendingDecision(new DecisionKey(cur.RoundId, 1, "dec-rec-s1"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 1, hand1[0]) }, cur.Tiles.DrawnTile?.Tile), ct)).Status);

            TableAiObservationResult cap1 = await h.Actor.CaptureAiObservationAsync(1, ct);
            // First commit a durable REJECTED receipt (business/domain rejection: tile from seat 2 is not in seat 1's hand).
            var reqRejected = new RequestId("req-ord-s1-rej");
            TablePayloadSha256 shaRej = TablePayloadSha256.Compute(new byte[] { 40, 50, 60 });
            TileId notInSeat1Hand = cur.Tiles.TilesInZone(TileZone.Hand, 2)[0];
            rejectedOrdinaryBinding = new AiWindowBinding(
                DurableHarness.Room, cur.RoundId, 1, AiEncodingWindowKind.Ordinary, RoundPhase.Discard,
                new StateVersion((ulong)cap1.Observation!.StateVersion), 0L, cap1.OwnerEpoch, cap1.RecoveryGeneration,
                decisionId: "dec-rec-s1", scopeId: scope1, requestId: reqRejected, api: "AI_DISCARD", payloadSha256: shaRej);
            TableOperationResult rejSubmit = await h.Actor.SubmitAsync(new TableCommandEnvelope(
                RoundCommand.Discard(cur.RoundId, 1, notInSeat1Hand),
                reqRejected,
                new StateVersion((ulong)cap1.Observation!.StateVersion),
                cap1.OwnerEpoch,
                new ControlEpoch(0),
                new DecisionId("dec-rec-s1"),
                cap1.RecoveryGeneration,
                scope1,
                "AI_DISCARD",
                shaRej,
                cap1.Observation.DecisionDeadlineMillis), ct);
            Assert.Equal(TableOperationStatus.Rejected, rejSubmit.Status);

            var reqAccepted = new RequestId("req-ord-s1-ok");
            TablePayloadSha256 shaOk = TablePayloadSha256.Compute(new byte[] { 10, 20, 30 });
            seat1OrdBinding = AiWindowBinding.FromObservation(cap1).WithRequestIdentity(scope1, reqAccepted, "AI_DISCARD", shaOk);

            // Commit durable accepted request for seat 1 on the same open decision.
            Assert.Equal(TableOperationStatus.Accepted, (await h.Actor.SubmitAsync(new TableCommandEnvelope(
                RoundCommand.Discard(cur.RoundId, 1, hand1[0]),
                reqAccepted,
                new StateVersion((ulong)cap1.Observation!.StateVersion),
                cap1.OwnerEpoch,
                new ControlEpoch(0),
                new DecisionId("dec-rec-s1"),
                cap1.RecoveryGeneration,
                scope1,
                "AI_DISCARD",
                shaOk,
                cap1.Observation.DecisionDeadlineMillis), ct)).Status);

            // 1) Wrong session rejected.
            AiWindowBinding wrongSession = new AiWindowBinding(
                "wrong-room", cheatOriginal.RoundId, cheatOriginal.Seat, cheatOriginal.WindowKind,
                cheatOriginal.Phase, cheatOriginal.StateVersion, cheatOriginal.ControlEpoch, cheatOriginal.OwnerEpoch,
                cheatOriginal.RecoveryGeneration, cheatOriginal.DecisionId, cheatOriginal.OfferId, cheatOriginal.WindowId,
                cheatOriginal.DecisionDeadlineMillis, cheatOriginal.OfferDeadlineMillis, false,
                cheatOriginal.ScopeId, cheatOriginal.RequestId, cheatOriginal.Api, cheatOriginal.PayloadSha256);
            Assert.Equal(AiReceiptReconcileStatus.Failed, (await h.Actor.ReconcileAiRequestAsync(wrongSession, ct)).Status);

            // 2) Wrong seat isolated on both cheat binding and durable receipt scope.
            AiWindowBinding wrongSeatCheat = new AiWindowBinding(
                DurableHarness.Room, cheatOriginal.RoundId, 0, cheatOriginal.WindowKind,
                cheatOriginal.Phase, cheatOriginal.StateVersion, cheatOriginal.ControlEpoch, cheatOriginal.OwnerEpoch,
                cheatOriginal.RecoveryGeneration, cheatOriginal.DecisionId, cheatOriginal.OfferId, cheatOriginal.WindowId,
                cheatOriginal.DecisionDeadlineMillis, cheatOriginal.OfferDeadlineMillis, false,
                cheatOriginal.ScopeId, cheatOriginal.RequestId, cheatOriginal.Api, cheatOriginal.PayloadSha256);
            Assert.Equal(AiReceiptReconcileStatus.Failed, (await h.Actor.ReconcileAiRequestAsync(wrongSeatCheat, ct)).Status);

            AiWindowBinding wrongSeatOrd = new AiWindowBinding(
                DurableHarness.Room, seat1OrdBinding.RoundId, 0, AiEncodingWindowKind.Ordinary,
                RoundPhase.Discard, seat1OrdBinding.StateVersion, seat1OrdBinding.ControlEpoch, seat1OrdBinding.OwnerEpoch,
                seat1OrdBinding.RecoveryGeneration, seat1OrdBinding.DecisionId, scopeId: scope1,
                requestId: reqAccepted, api: "AI_DISCARD", payloadSha256: shaOk);
            Assert.Equal(AiReceiptReconcileStatus.Failed, (await h.Actor.ReconcileAiRequestAsync(wrongSeatOrd, ct)).Status);

            // Cold recovery into fresh actor instance with toggleable receipt store outage.
            await h.Actor.DisposeAsync();
            h.Clock.Now += 600_001L;
            TableLeaseAcquireResult lease2 = await h.Store.AcquireAsync(DurableHarness.Room, "owner-2", TimeSpan.FromMinutes(10), ct);
            Assert.True(lease2.Acquired, lease2.Detail);

            var faultingReceipts = new ToggleFaultReceiptStore(h.Store);
            var durable2 = new TableDurableContext(
                h.Store, faultingReceipts, h.Store, h.Store, h.Scopes,
                "owner-2", TimeSpan.FromMinutes(10), "boot-2", 1, DurableHarness.Room)
            {
                CheatLedgerProvider = () => ledger,
                CheatStateProvider = () => new CheatState(ledger, new TileMarkState(), new SleeveBloomState(), new BeamSwapState()),
                RecoveryStateSink = new RecordingRecoveryStateSink()
            };

            var legacy2 = new RecordingCommitPort();
            var opts2 = new TableActorOptions
            {
                RoomId = DurableHarness.Room,
                MailboxCapacity = 16,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(20_000L, 3_000L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(
                    SeatControllerKind.Computer, SeatControllerKind.Computer,
                    SeatControllerKind.Computer, SeatControllerKind.Computer),
                InitialOwnerEpoch = lease2.Lease!.OwnerEpoch,
                CheatEconomy = cheatCfg,
                SleeveBloomConfig = new SleeveBloomConfig(true, 5_000L)
            };

            await using var actor2 = new TableActor(
                opts2, round, legacy2, h.Clock, new RecordingPublicationSink(legacy2), null, h.ProjectionSource, null, durable2);
            TableRecoveryResult recInit = await actor2.RecoverFromStoreAsync(ct);
            Assert.Equal(TableRecoveryStatus.Recovered, recInit.Status);

            // 3) Persisted Rejected receipt reconciles as Replayed with IsSuccess == false (NEVER treated as Accepted).
            AiReceiptReconcileResult rejRec = await actor2.ReconcileAiRequestAsync(rejectedOrdinaryBinding, ct);
            Assert.Equal(AiReceiptReconcileStatus.Reconciled, rejRec.Status);
            Assert.NotNull(rejRec.ReceiptResult);
            Assert.Equal(TableOperationStatus.Replayed, rejRec.ReceiptResult!.Status);
            Assert.False(rejRec.ReceiptResult.IsSuccess);
            Assert.NotNull(rejRec.ReceiptResult.Receipt);
            Assert.False(rejRec.ReceiptResult.Receipt!.IsAccepted);

            // 4) Cold recovered INTERNAL_AI_CHEAT verifies digest and API strictly.
            AiReceiptReconcileResult coldCheatOk = await actor2.ReconcileAiRequestAsync(cheatOriginal, ct);
            Assert.Equal(AiReceiptReconcileStatus.Reconciled, coldCheatOk.Status);
            Assert.True(coldCheatOk.ReceiptResult!.IsSuccess);
            AiWindowBinding badCheatApi = cheatOriginal.WithRequestIdentity(
                cheatOriginal.ScopeId, cheatOriginal.RequestId!.Value, "OTHER_API", cheatOriginal.PayloadSha256!.Value);
            Assert.Equal(AiReceiptReconcileStatus.Conflict, (await actor2.ReconcileAiRequestAsync(badCheatApi, ct)).Status);

            // 5) Outage on receipt lookup returns Failed cleanly (never NotFound or unhandled throw).
            faultingReceipts.ThrowOnLookup = true;
            try
            {
                AiReceiptReconcileResult outageRes = await actor2.ReconcileAiRequestAsync(seat1OrdBinding, ct);
                Assert.Equal(AiReceiptReconcileStatus.Failed, outageRes.Status);
            }
            finally
            {
                faultingReceipts.ThrowOnLookup = false;
            }

            AiReceiptReconcileResult ordOk = await actor2.ReconcileAiRequestAsync(seat1OrdBinding, ct);
            Assert.Equal(AiReceiptReconcileStatus.Reconciled, ordOk.Status);
            Assert.True(ordOk.ReceiptResult!.IsSuccess);
        }
    }
}
