using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class RuntimeCheatArmingTests
    {
        private const int InitialPoints = 100;

        private static ActorHarness CreateRuntimeHarness(
            string roundId = "rt-actor-1",
            string characterId = PlayerCharacterIds.Player,
            long baseMillis = 4_000L,
            long reserveMillis = 20_000L,
            bool aiSeat1 = false,
            bool confirmSeat0 = false,
            bool automaticFourKans = true,
            RoundStateMachine? initialRound = null,
            SeatCharacters? characters = null)
        {
            var clock = new ManualTableClock { Now = 1_000L };
            var commitPort = new RecordingCommitPort();
            var sink = new RecordingPublicationSink(commitPort);
            RoundStateMachine round = initialRound ?? RoundStateMachine.CreateDealt(
                new RoundSpec(
                    roundId,
                    0,
                    1,
                    0,
                    0,
                    new long[] { 25_000L, 25_000L, 25_000L, 25_000L },
                    0,
                    confirmSeatZeroDraw: confirmSeat0,
                    automaticFourKans: automaticFourKans),
                TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0));
            CheatEconomyConfig eco = V32Fixtures.Economy(InitialPoints);
            CheatState cheat = V32Fixtures.WithRegisteredRound(
                CheatState.Initialize(eco, characterId, CheatLifecycleMode.RuntimeArming),
                round.RoundId);
            if (characters != null) cheat = cheat.WithSeatCharacters(characters);
            var options = new TableActorOptions
            {
                RoomId = "room-1",
                MailboxCapacity = 16,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(baseMillis, reserveMillis, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(
                    SeatControllerKind.LocalHuman,
                    aiSeat1 ? SeatControllerKind.Computer : SeatControllerKind.LocalHuman,
                    SeatControllerKind.LocalHuman,
                    SeatControllerKind.LocalHuman),
                CheatEconomy = eco,
                SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                InitialCheatState = cheat
            };
            var actor = new TableActor(options, round, commitPort, clock, sink);
            return new ActorHarness(actor, clock, commitPort, sink, round);
        }

        [Fact]
        public async Task ComputerOctopusCanSubmitItsThirdCandidateThroughTheActor()
        {
            var token = TestContext.Current.CancellationToken;
            var seats = new SeatCharacters(new[] { "player", "octopus", "player", "player" });
            for (int i = 0; i < 200; i++)
            {
                string rid = "computer-octopus-" + i;
                await using ActorHarness h = CreateRuntimeHarness(rid, aiSeat1: true, characters: seats);
                var arm = ArmEnvelope(rid, 1, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-sb", 0L, 1);
                Assert.Equal(TableOperationStatus.Accepted, (await h.Actor.SubmitCheatAsync(arm, token)).Status);
                TileId tile = h.InitialRound.Tiles.DrawnTile!.Value.Tile;
                var discard = new LegalActionOption(LegalActionKind.Discard, 0, tile, "d0", new[] { tile });
                var decision = new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L, new[] { discard }, tile);
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(decision)).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(P31Fixtures.Command(
                    RoundCommand.Discard(rid, 0, tile), 1, "discard", new DecisionId("d0")))).Status);

                var offer = GetCheat(h.Actor).SleeveBloom.ImmediateOffer!;
                var capture = await h.Actor.CaptureAiCheatOpportunityAsync(1, cancellationToken: token);
                var plan = capture.Opportunity!.PlanFor("sleeve-third");
                Assert.Equal(offer.ThirdTile.HasValue, plan != null);
                if (plan == null) continue;
                var result = await h.Actor.SubmitAiCheatAsync(plan, cancellationToken: token);
                Assert.Equal(TableOperationStatus.Accepted, result.Status);
                Assert.Equal(offer.ThirdTile, h.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile);
                Assert.Null(GetCheat(h.Actor).SleeveBloom.ImmediateOffer);
                return;
            }
            Assert.Fail("Expected a deterministic third candidate for a computer seat.");
        }

        private static CheatState GetCheat(TableActor actor) =>
            (CheatState)typeof(TableActor)
                .GetField("_cheat", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;

        private static TableCheatCommandEnvelope ArmEnvelope(
            string roundId,
            int seat,
            ArmedDrawCheatKind kind,
            ulong expectedVersion,
            string requestId,
            long? expectedRev = null,
            int? expectedOrdinal = null,
            ulong controlEpoch = 0UL,
            RequestScopeId? scopeId = null,
            long recoveryGeneration = 0L,
            ulong ownerEpoch = 1UL)
        {
            return new TableCheatCommandEnvelope(
                new RoundCheatCommand(
                    roundId,
                    seat,
                    RoundCheatAction.ArmDrawCheat,
                    requestId,
                    RoundCheatPayload.ArmDrawCheat(kind, expectedRev, expectedOrdinal)),
                new RequestId(requestId),
                new StateVersion(expectedVersion),
                new OwnerEpoch(ownerEpoch),
                new ControlEpoch(controlEpoch),
                decisionId: null,
                recoveryGeneration: recoveryGeneration,
                scopeId ?? new RequestScopeId("scope-1"),
                "ARM_DRAW_CHEAT",
                TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes(requestId)));
        }

        [Fact]
        public async Task AC01_AC16_ArmSwitchDisarm_DoesNotInvalidateConcurrentAction_AndRedactsPrivateState()
        {
            await using ActorHarness harness = CreateRuntimeHarness();
            RoundStateMachine round = harness.InitialRound;

            // Open decision for Seat 0 at state version 0.
            TileId discard0 = round.Tiles.DrawnTile!.Value.Tile;
            var d0 = new PendingDecision(
                new DecisionKey(round.RoundId, 0, "d-0"),
                0L,
                new[] { new LegalActionOption(LegalActionKind.Discard, 0, discard0, "d0", new[] { discard0 }) },
                discard0);
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(d0)).Status);

            // Seat 1 arms SleeveBloom, switches to BeamSwap, then disarms -> bumps StateVersion without breaking Seat 0's ExpectedStateVersion!
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 1, ArmedDrawCheatKind.SleeveBloom, 0UL, "s1-arm-1", 0L, 1), TestContext.Current.CancellationToken)).Status);
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 1, ArmedDrawCheatKind.BeamSwap, 1UL, "s1-arm-2", 1L, 1), TestContext.Current.CancellationToken)).Status);
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 1, ArmedDrawCheatKind.None, 2UL, "s1-arm-none", 2L, 1), TestContext.Current.CancellationToken)).Status);

            // Check visibility isolation across seats & spectator after Seat 1 arms BeamSwap again.
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 1, ArmedDrawCheatKind.BeamSwap, 3UL, "s1-arm-beam", 3L, 1), TestContext.Current.CancellationToken)).Status);

            RoundStateMachine liveRound = harness.Actor.GetRoundStateForHost();
            CheatState liveCheat = GetCheat(harness.Actor);
            TableProjectionContext ctx = V32Fixtures.Context(liveRound);
            PlayerSnapshotView seat1Proj = TableVisibilityProjection.ProjectPlayerSnapshot(liveRound, liveCheat, 1, ctx);
            PlayerSnapshotView seat0Proj = TableVisibilityProjection.ProjectPlayerSnapshot(liveRound, liveCheat, 0, ctx);
            PublicSnapshotView pubProj = TableVisibilityProjection.ProjectPublicSnapshot(liveRound, ctx);

            Assert.Equal((uint)ArmedDrawCheatKind.BeamSwap, seat1Proj.Private.Cheat!.ArmedCheatKind);
            Assert.Equal(1U, seat1Proj.Private.Cheat.CheatLifecycleMode);
            Assert.Equal((uint)ArmedDrawCheatKind.None, seat0Proj.Private.Cheat!.ArmedCheatKind);
            Assert.NotNull(pubProj);

            // Seat 0 submits discard with the PRE-ARMING ExpectedStateVersion = 0UL -> STILL ACCEPTED (does not fail StaleStateVersion)!
            TableOperationResult discardResult = await harness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Discard(round.RoundId, 0, discard0), 0, "s0-disc", new DecisionId("d-0")));
            Assert.Equal(TableOperationStatus.Accepted, discardResult.Status);

            // Duplicate idempotency replay of Seat 1's arming returns same receipt with zero extra state change.
            TableOperationResult replay = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 1, ArmedDrawCheatKind.BeamSwap, 3UL, "s1-arm-beam", 3L, 1),
                TestContext.Current.CancellationToken);
            Assert.True(replay.Status == TableOperationStatus.Accepted || replay.Status == TableOperationStatus.Replayed);
        }

        [Fact]
        public async Task AC11_BeamSwapProjectionRedactsUnmarkedTiles_AndRevealsOnlyMarkedOnes()
        {
            await using ActorHarness harness = CreateRuntimeHarness();
            RoundStateMachine round = harness.InitialRound;

            // Seat 0 arms BeamSwap -> declares ClosedKan -> Rinshan offers BeamSwap!
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.BeamSwap, 0UL, "arm-beam-0", 0L, 1), TestContext.Current.CancellationToken)).Status);

            TileId d0 = round.Tiles.DrawnTile!.Value.Tile;
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(new PendingDecision(
                new DecisionKey(round.RoundId, 0, "kan-d"),
                0L,
                new[]
                {
                    new LegalActionOption(LegalActionKind.Kan, 0, new TileId(0), "closed-kan-0", new[] { new TileId(0), new TileId(1), new TileId(2), new TileId(3) }),
                    new LegalActionOption(LegalActionKind.Discard, 0, d0, "disc", new[] { d0 })
                },
                d0))).Status);

            TableOperationResult kanRes = await harness.SubmitAsync(P31Fixtures.Command(
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)),
                1, "kan-1", new DecisionId("kan-d")));
            Assert.Equal(TableOperationStatus.Accepted, kanRes.Status);

            RoundStateMachine liveRound = harness.Actor.GetRoundStateForHost();
            CheatState liveCheat = GetCheat(harness.Actor);
            var melds = new Dictionary<int, IReadOnlyList<TableMeldFact>>
            {
                [0] = new[] { new TableMeldFact(ProtocolMeldType.ClosedKan, new uint[] { 0, 1, 2, 3 }, 0u, -1) }
            };
            TableProjectionContext ctx = V32Fixtures.Context(liveRound, melds: melds);
            TableOwnerPrivateView owner0 = TableVisibilityProjection.ProjectOwnerPrivate(liveRound, liveCheat, 0, ctx);
            PlayerSnapshotView baseSnap = TableVisibilityProjection.ProjectPlayerSnapshot(liveRound, liveCheat, 0, ctx);
            PlayerSnapshotView redacted = TableProjectionContractMapper.MapPlayerSnapshot(
                baseSnap,
                owner0,
                new TableProjectionTimeContext(1_000L, 1_000L));
            Assert.NotNull(redacted.Private.Cheat!.OwnerBeamSwap);
            Assert.All(redacted.Private.Cheat.OwnerBeamSwap!.Candidates, c =>
            {
                Assert.False(string.IsNullOrEmpty(c.CandidateId));
                Assert.Null(c.TileId); // Unmarked slots are strictly redacted to null!
            });
            Assert.Equal(90L, redacted.Private.Cheat.CheatPoints);
        }

        [Fact]
        public async Task AC12_AC13_OfferChoiceAndDiscardShareSingleTurnDeadline_AndTimeoutDoesTsumogiriWithoutRefund()
        {
            await using ActorHarness harness = CreateRuntimeHarness(baseMillis: 4_000L, reserveMillis: 20_000L);
            RoundStateMachine round = harness.InitialRound;

            // Open Turn 0 decision at t=1_000ms -> deadline 25_000ms.
            TileId d0 = round.Tiles.DrawnTile!.Value.Tile;
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(new PendingDecision(
                new DecisionKey(round.RoundId, 0, "turn-0"),
                0L,
                new[]
                {
                    new LegalActionOption(LegalActionKind.Kan, 0, new TileId(0), "ck0", new[] { new TileId(0), new TileId(1), new TileId(2), new TileId(3) }),
                    new LegalActionOption(LegalActionKind.Discard, 0, d0, "disc", new[] { d0 })
                },
                d0))).Status);

            // Arm SleeveBloom, advance clock 1.5s (now=2_500ms), declare ClosedKan -> Suspends turn with 2.5s base left!
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-sb", 0L, 1), TestContext.Current.CancellationToken)).Status);
            harness.Clock.Now = 2_500L;
            Assert.Equal(TableOperationStatus.Accepted, (await harness.SubmitAsync(P31Fixtures.Command(
                RoundCommand.ClosedKan(round.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)),
                1, "ck-0", new DecisionId("turn-0")))).Status);

            // Re-open decision while OfferPending AFTER a 1s handoff delay (now=3_500ms) -> deadline MUST STILL BE 25_000ms (1.5s base + 20s reserve left)!
            harness.Clock.Now = 3_500L;
            TileId rinDrawn = harness.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(new PendingDecision(
                new DecisionKey(round.RoundId, 0, "offer-0"),
                0L,
                new[] { new LegalActionOption(LegalActionKind.Discard, 0, rinDrawn, "disc-rin", new[] { rinDrawn }) },
                rinDrawn))).Status);
            var clockField = (DecisionClock)typeof(TableActor)
                .GetField("_decisionClock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(harness.Actor)!;
            Assert.Equal(25_000L, clockField.Timing(0)!.DeadlineMillis);

            // Advance past deadline (now=26_000ms) and TickAsync -> Offer expires (First) + auto-tsumogiri once, fee NOT refunded (90pts)!
            harness.Clock.Now = 26_000L;
            TableTickResult tick = await harness.TickAsync();
            Assert.Contains(tick.Entries, e => e.Kind == TickEntryKind.Timeout && e.Seat == 0);

            RoundStateMachine afterRound = harness.Actor.GetRoundStateForHost();
            CheatState afterCheat = GetCheat(harness.Actor);
            Assert.Equal(90, afterCheat.Ledger.BalanceOf(0));
            Assert.Null(afterCheat.SleeveBloom.ImmediateOffer);
            Assert.Equal(1, afterRound.CurrentSeat);
            Assert.Contains(rinDrawn, afterRound.Tiles.TilesInZone(TileZone.Discard, 0));
        }

        [Fact]
        public async Task AC15_TakeoverClearsUnTriggeredArming_AndPreservesPendingOfferWithNewControlEpoch()
        {
            await using ActorHarness harness = CreateRuntimeHarness();
            RoundStateMachine round = harness.InitialRound;

            // Arm SleeveBloom on Seat 0 (un-triggered), then Takeover -> arming clears cleanly + epoch increments!
            Assert.Equal(TableOperationStatus.Accepted,
                (await harness.Actor.SubmitCheatAsync(ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-pre-to", 0L, 1), TestContext.Current.CancellationToken)).Status);
            TableControlResult disc = await harness.DisconnectAsync(0, 0UL);
            Assert.Equal(TableControlStatus.Changed, disc.Status);
            long nextEpoch = disc.Snapshot!.Seats[0].ControlEpoch;
            TableControlResult tk = await harness.RequestTakeoverAsync(0, (ulong)nextEpoch);
            Assert.True(tk.Status == TableControlStatus.Changed, tk.Status + " / " + tk.ReasonCode + ": " + tk.Detail);

            CheatState afterTk = GetCheat(harness.Actor);
            TableSnapshot snapAfter = await harness.GetSnapshotAsync();
            Assert.Equal(ArmedDrawCheatKind.None, afterTk.Arming.ArmedKind(0));
            Assert.Equal(100, afterTk.Ledger.BalanceOf(0));

            // Old epoch arm command is rejected with StaleControlEpoch!
            TableOperationResult staleCtrl = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.BeamSwap, snapAfter.StateVersion.Value, "stale-arm", afterTk.Arming.ArmRevision(0), afterTk.Arming.NextDrawOrdinal(0), controlEpoch: 0UL),
                TestContext.Current.CancellationToken);
            Assert.Equal(TableOperationStatus.Rejected, staleCtrl.Status);
            Assert.Equal(TableRuntimeReasonCode.StaleControlEpoch, staleCtrl.ReasonCode);
        }

        [Fact]
        public void AC18_CheckpointCodecPreservesTurnContinuationAndLegacyV6Compatibility()
        {
            // 1. RuntimeArming cheat & turn continuation clock round-trip faithfully.
            CheatEconomyConfig eco = V32Fixtures.Economy(InitialPoints);
            CheatState rtCheat = V32Fixtures.WithRegisteredRound(
                CheatState.Initialize(eco, PlayerCharacterIds.Octopus, CheatLifecycleMode.RuntimeArming),
                "r-rec");
            rtCheat = rtCheat.WithArming(rtCheat.Arming.WithArmed(0, ArmedDrawCheatKind.BeamSwap));
            byte[] v7Bytes = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(rtCheat));
            TableCheatLedgerCheckpoint decodedV7 = TableCheatLedgerCheckpointCodec.Decode(v7Bytes);
            CheatState restoredCheat = decodedV7.FullState!;
            Assert.Equal(CheatLifecycleMode.RuntimeArming, restoredCheat.LifecycleMode);
            Assert.Equal(ArmedDrawCheatKind.BeamSwap, restoredCheat.Arming.ArmedKind(0));

            // Timing codec preserves TurnContinuation across serialization.
            var clock = new DecisionClock(new DecisionClockConfig(4_000L, 20_000L, ReserveScope.Round));
            clock.BeginRound("r-rec", 0L);
            var key = new DecisionKey("r-rec", 0, "offer");
            clock.Open(key, 1_000L);
            clock.SuspendInTurn(key, 3_200L);
            TableTimingCheckpoint timingCp = TableCheckpointFactory.CaptureTiming(clock, Array.Empty<PendingDecision>(), 0L, 3_200UL, "boot");
            byte[] timingBytes = TableTimingCheckpointCodec.Encode(timingCp);
            TableTimingCheckpoint decodedTiming = TableTimingCheckpointCodec.Decode(timingBytes);
            Assert.Equal(1_800L, decodedTiming.TurnContinuationBaseMillis[0]);
            Assert.Equal("r-rec", decodedTiming.TurnContinuationRoundIds[0]);

            // 2. Legacy default CheatState encodes cleanly as v6 and decodes as Legacy.
            CheatState legacyCheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(InitialPoints), "r-legacy");
            byte[] v6Bytes = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(legacyCheat));
            TableCheatLedgerCheckpoint decodedV6 = TableCheatLedgerCheckpointCodec.Decode(v6Bytes);
            Assert.Equal(CheatLifecycleMode.Legacy, decodedV6.FullState!.LifecycleMode);
        }

        [Fact]
        public async Task AC01_Negative_ActorRejectsOmittedAndStaleArmFences()
        {
            await using ActorHarness harness = CreateRuntimeHarness("rt-neg-fences");
            RoundStateMachine round = harness.InitialRound;

            // Omitted fences rejected; state stays un-armed.
            TableOperationResult omitted = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "omitted", null, null),
                TestContext.Current.CancellationToken);
            Assert.Equal(TableOperationStatus.Rejected, omitted.Status);
            Assert.Equal(ArmedDrawCheatKind.None, GetCheat(harness.Actor).Arming.ArmedKind(0));

            // Explicit (0, 1) succeeds.
            TableOperationResult armed = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "armed", 0L, 1),
                TestContext.Current.CancellationToken);
            Assert.Equal(TableOperationStatus.Accepted, armed.Status);

            // Stale cancel omitting fences from old StateVersion=0 is rejected and preserves SleeveBloom.
            TableOperationResult staleOmit = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.None, 0UL, "stale-cancel", null, null),
                TestContext.Current.CancellationToken);
            Assert.Equal(TableOperationStatus.Rejected, staleOmit.Status);
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, GetCheat(harness.Actor).Arming.ArmedKind(0));

            // Stale revision or stale ordinal rejected.
            TableOperationResult staleRev = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.None, 1UL, "stale-rev", 0L, 1),
                TestContext.Current.CancellationToken);
            Assert.Equal(TableOperationStatus.Rejected, staleRev.Status);
            TableOperationResult staleOrd = await harness.Actor.SubmitCheatAsync(
                ArmEnvelope(round.RoundId, 0, ArmedDrawCheatKind.None, 1UL, "stale-ord", 1L, 0),
                TestContext.Current.CancellationToken);
            Assert.Equal(TableOperationStatus.Rejected, staleOrd.Status);
            Assert.Equal(ArmedDrawCheatKind.SleeveBloom, GetCheat(harness.Actor).Arming.ArmedKind(0));
        }

        [Fact]
        public async Task AC08_AC12_AC13_ConfirmDraw_AddedKanChankanWait_ChoiceWins_AndOfferOnlyTimeoutPreserveAnchor()
        {
            // 1. Auto-draw offer visible WITHOUT PendingDecision: expires cleanly at exact anchored deadline.
            await using (ActorHarness offerOnly = CreateRuntimeHarness("rt-offer-only"))
            {
                RoundStateMachine r = offerOnly.InitialRound;
                Assert.Equal(TableOperationStatus.Accepted,
                    (await offerOnly.Actor.SubmitCheatAsync(ArmEnvelope(r.RoundId, 1, ArmedDrawCheatKind.BeamSwap, 0UL, "arm-s1", 0L, 1), TestContext.Current.CancellationToken)).Status);

                // Seat 0 discards at t=1_000 -> Seat 1 auto-draws & BeamSwapOffer opens WITHOUT any PendingDecision for Seat 1!
                TileId d0 = r.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await offerOnly.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(r.RoundId, 0, "d0"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "disc0", new[] { d0 }) }, d0))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await offerOnly.SubmitAsync(P31Fixtures.Command(RoundCommand.Discard(r.RoundId, 0, d0), 1, "disc-0", new DecisionId("d0")))).Status);

                CheatState c1 = GetCheat(offerOnly.Actor);
                Assert.NotNull(c1.BeamSwap.Offer);
                Assert.Equal(90, c1.Ledger.BalanceOf(1));
                RoundStateMachine live1 = offerOnly.Actor.GetRoundStateForHost();
                PlayerSnapshotView mapped = TableProjectionContractMapper.MapPlayerSnapshot(
                    TableVisibilityProjection.ProjectPlayerSnapshot(live1, c1, 1, V32Fixtures.Context(live1)),
                    TableVisibilityProjection.ProjectOwnerPrivate(live1, c1, 1, V32Fixtures.Context(live1)),
                    new TableProjectionTimeContext(offerOnly.Clock.Now, offerOnly.Clock.Now));
                Assert.NotNull(mapped.Private.Cheat!.OwnerBeamSwap);

                // Advance clock to t=24_999 -> NOT due yet; advance to t=25_000 -> expires cleanly with no PendingDecision!
                offerOnly.Clock.Now = 24_999L;
                TableTickResult earlyTick = await offerOnly.TickAsync();
                Assert.DoesNotContain(earlyTick.Entries, e => e.Kind == TickEntryKind.Timeout && e.Seat == 1);
                Assert.NotNull(GetCheat(offerOnly.Actor).BeamSwap.Offer);

                offerOnly.Clock.Now = 25_000L;
                TableTickResult dueTick = await offerOnly.TickAsync();
                Assert.Contains(dueTick.Entries, e => e.Kind == TickEntryKind.Timeout && e.Seat == 1);
                Assert.Null(GetCheat(offerOnly.Actor).BeamSwap.Offer);
                Assert.Equal(90, GetCheat(offerOnly.Actor).Ledger.BalanceOf(1));
                Assert.Equal(2, offerOnly.Actor.GetRoundStateForHost().CurrentSeat);
            }

            // 2. Choice wins BEFORE deadline -> discard keeps original deadline; ConfirmDraw + Chankan AddedKan keep single deadline.
            var addedAssignments = new[]
            {
                (0, new TileId(0)), (1, new TileId(1)), (2, new TileId(29)), (3, new TileId(28)),
                (4, new TileId(36)), (16, new TileId(2)), (53, new TileId(32)), (54, new TileId(3))
            };
            RoundStateMachine addedInit = RoundStateMachine.CreateDealt(
                new RoundSpec("rt-added-wait", 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0, automaticFourKans: true),
                TilePositionMap.CreateDealt(CraftedWall(addedAssignments), 0));
            await using (ActorHarness chankan = CreateRuntimeHarness("rt-added-wait", initialRound: addedInit))
            {
                string rid = addedInit.RoundId;
                async Task OpenAndPlay(int seat, string id, RoundCommand cmd, int version)
                {
                    TileId? drawn = chankan.Actor.GetRoundStateForHost().Tiles.DrawnTile?.Tile;
                    Assert.Equal(TableOperationStatus.Configured, (await chankan.OpenDecisionAsync(new PendingDecision(
                        new DecisionKey(rid, seat, id), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, seat, drawn ?? new TileId(0), id, drawn.HasValue ? new[] { drawn.Value } : Array.Empty<TileId>()) },
                        drawn))).Status);
                    Assert.Equal(TableOperationStatus.Accepted, (await chankan.SubmitAsync(P31Fixtures.Command(cmd, version, id, new DecisionId(id)))).Status);
                }

                await OpenAndPlay(0, "p0", RoundCommand.Discard(rid, 0, addedInit.Tiles.DrawnTile!.Value.Tile), 0);
                await OpenAndPlay(1, "p1", RoundCommand.Discard(rid, 1, new TileId(32)), 1);
                // Seat 2 discards 1m(3) with Seat 0 Pon eligible -> Seat 0 Pons!
                Assert.Equal(TableOperationStatus.Configured, (await chankan.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(rid, 2, "p2"), 0L,
                    new[] { new LegalActionOption(LegalActionKind.Discard, 2, new TileId(3), "p2", new[] { new TileId(3) }) }, new TileId(3)))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await chankan.SubmitAsync(P31Fixtures.Command(
                    RoundCommand.Discard(rid, 2, new TileId(3), new[] { 0 }), 2, "p2", new DecisionId("p2")))).Status);
                Assert.Equal(TableOperationStatus.Configured, (await chankan.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(rid, 0, "pon0"), 0L,
                    new[] { new LegalActionOption(LegalActionKind.Pon, 0, new TileId(3), "pon0", new[] { new TileId(0), new TileId(1) }) }, null))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await chankan.SubmitAsync(P31Fixtures.Command(
                    RoundCommand.Pon(rid, 0, new TileId(3), new TileId(0), new TileId(1)), 3, "pon0", new DecisionId("pon0")))).Status);
                await OpenAndPlay(0, "p0d", RoundCommand.Discard(rid, 0, new TileId(28)), 4);
                for (int i = 0; i < 3; i++)
                {
                    int cur = chankan.Actor.GetRoundStateForHost().CurrentSeat;
                    await OpenAndPlay(cur, "cyc-" + i, RoundCommand.Discard(rid, cur, chankan.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile), 5 + i);
                }

                // Turn for AddedKan opens at t=10_000 -> original deadline = 34_000 (4s base + 20s reserve).
                chankan.Clock.Now = 10_000L;
                TileId drawn1m = chankan.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await chankan.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(rid, 0, "ak-turn"), 0L,
                    new[] { new LegalActionOption(LegalActionKind.Discard, 0, drawn1m, "d", new[] { drawn1m }) }, drawn1m))).Status);
                Assert.Equal(TableOperationStatus.Accepted,
                    (await chankan.Actor.SubmitCheatAsync(ArmEnvelope(rid, 0, ArmedDrawCheatKind.BeamSwap, 8UL, "arm-ak", 0L, GetCheat(chankan.Actor).Arming.NextDrawOrdinal(0)), TestContext.Current.CancellationToken)).Status);

                // At t=12_000ms (2s elapsed), Seat 0 declares AddedKan with Seat 1 Chankan eligible!
                chankan.Clock.Now = 12_000L;
                Assert.Equal(TableOperationStatus.Accepted, (await chankan.SubmitAsync(P31Fixtures.Command(
                    RoundCommand.AddedKan(rid, 0, new TileId(2), new[] { 1 }), 9, "ak-cmd", new DecisionId("ak-turn")))).Status);

                // Seat 1 waits 3_500ms in ChankanWindow before Passing at t=15_500ms!
                Assert.Equal(TableOperationStatus.Configured, (await chankan.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(rid, 1, "chk-1"), 0L,
                    new[] { new LegalActionOption(LegalActionKind.Pass, 1, null, "pass", Array.Empty<TileId>()) }, null))).Status);
                chankan.Clock.Now = 15_500L;
                Assert.Equal(TableOperationStatus.Accepted, (await chankan.SubmitAsync(P31Fixtures.Command(
                    RoundCommand.Pass(rid, 1), 10, "chk-pass", new DecisionId("chk-1")))).Status);
                Assert.NotNull(GetCheat(chankan.Actor).BeamSwap.Offer);

                // Choice wins at t=16_500ms, then discard decision opens at t=17_500ms -> deadline MUST STILL BE 34_000ms!
                string beamId = GetCheat(chankan.Actor).BeamSwap.Offer!.OfferId;
                chankan.Clock.Now = 16_500L;
                Assert.Equal(TableOperationStatus.Accepted, (await chankan.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    new RoundCheatCommand(rid, 0, RoundCheatAction.SubmitBeamSwapChoice, "bs-keep",
                        RoundCheatPayload.BeamSwapChoice(beamId, BeamSwapAction.KeepOriginal, null, null)),
                    new RequestId("bs-keep"), new StateVersion(11UL), new OwnerEpoch(1), new ControlEpoch(0), null, 0,
                    new RequestScopeId("scope-1"), "SUBMIT_BEAM_SWAP_CHOICE", TablePayloadSha256.Compute(new byte[] { 1 })),
                    TestContext.Current.CancellationToken)).Status);

                chankan.Clock.Now = 17_500L;
                TileId discTile = chankan.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await chankan.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(rid, 0, "ak-disc"), 0L,
                    new[] { new LegalActionOption(LegalActionKind.Discard, 0, discTile, "d", new[] { discTile }) }, discTile))).Status);
                var clockAfter = (DecisionClock)typeof(TableActor).GetField("_decisionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(chankan.Actor)!;
                Assert.Equal(34_000L, clockAfter.Timing(0)!.DeadlineMillis);
            }
        }

        [Fact]
        public async Task AC15_Takeover_AtomicOnPortFailure_GraceExpiry_DurableRecovery_PaidOfferSurvives_ReclaimBumpsEpoch()
        {
            // 1. Non-durable RecordingCommitPort.FailNext() atomically refuses Takeover + disarm (no split Takeover + SleeveBloom state!).
            await using (ActorHarness failHarness = CreateRuntimeHarness("rt-ac15-fail"))
            {
                RoundStateMachine r = failHarness.InitialRound;
                Assert.Equal(TableOperationStatus.Accepted,
                    (await failHarness.Actor.SubmitCheatAsync(ArmEnvelope(r.RoundId, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-0", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TableControlResult disc = await failHarness.DisconnectAsync(0, 0UL);
                Assert.Equal(TableControlStatus.Changed, disc.Status);

                failHarness.CommitPort.FailNext();
                TableControlResult failedTk = await failHarness.RequestTakeoverAsync(0, (ulong)disc.Snapshot!.Seats[0].ControlEpoch);
                Assert.Equal(TableControlStatus.Failed, failedTk.Status);
                TableControlSnapshot ctrlAfter = await failHarness.Actor.GetControlSnapshotAsync(TestContext.Current.CancellationToken);
                Assert.NotEqual(SeatControllerKind.Takeover, ctrlAfter.Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.SleeveBloom, GetCheat(failHarness.Actor).Arming.ArmedKind(0));
            }

            // 2. Durable InMemoryTableStore: ExplicitTakeover clears arming atomically inside ONE CommitControlAsync; recovery agrees 100%; Takeover AI cannot spend!
            await using (DurableHarness dur = await CreateDurableRuntimeHarnessAsync("dur-ac15-tk"))
            {
                var armDur = await dur.Actor.SubmitCheatAsync(ArmEnvelope(
                    "dur-ac15-tk", 0, ArmedDrawCheatKind.BeamSwap, 0UL, "dur-arm", 0L, 1,
                    scopeId: dur.Scope.ScopeId, recoveryGeneration: 1L, ownerEpoch: 2UL), TestContext.Current.CancellationToken);
                Assert.True(armDur.Status == TableOperationStatus.Accepted, $"{armDur.Status} / {armDur.ReasonCode}: {armDur.Detail}");
                TableControlResult disc = await dur.Actor.DisconnectAsync(0, new OwnerEpoch(2UL), new ControlEpoch(0UL), "disc", TestContext.Current.CancellationToken);
                TableControlResult tk = await dur.Actor.RequestTakeoverAsync(0, new OwnerEpoch(2UL), new ControlEpoch((ulong)disc.Snapshot!.Seats[0].ControlEpoch), "tk", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Changed, tk.Status);
                Assert.Equal(ArmedDrawCheatKind.None, GetCheat(dur.Actor).Arming.ArmedKind(0));
                Assert.Equal(CheatSkipReasons.TakeoverCleared, GetCheat(dur.Actor).Arming.SkipReason(0));

                // Recover from store directly -> checkpoint atomically carries BOTH Takeover AND cleared arming!
                var recSvc = new TableRecoveryService(dur.Store, dur.Store, dur.Store, dur.Clock);
                TableRecoveryResult rec = await recSvc.RecoverAsync(
                    DurableHarness.Room,
                    new TableRecoveryOptions(DurableHarness.Owner, DurableHarness.Boot, 1, TimeSpan.FromMinutes(10), 1_000L, DurableHarness.Room),
                    TestContext.Current.CancellationToken);
                Assert.True(rec.Recovered, rec.ReasonCode + ": " + rec.Detail);
                Assert.Equal(SeatControllerKind.Takeover, rec.Baseline!.Control!.State.Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.None, rec.Baseline.Cheat!.Arming.ArmedKind(0));
                Assert.Equal(CheatSkipReasons.TakeoverCleared, rec.Baseline.Cheat.Arming.SkipReason(0));
            }

            // 2b. Durable OutcomeUnknown during Takeover -> Actor enters Faulted and recovery reconciles BOTH Takeover + cleared arming!
            await using (DurableHarness unk = await CreateDurableRuntimeHarnessAsync("dur-ac15-unk"))
            {
                Assert.Equal(TableOperationStatus.Accepted,
                    (await unk.Actor.SubmitCheatAsync(ArmEnvelope(
                        "dur-ac15-unk", 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "unk-arm", 0L, 1,
                        scopeId: unk.Scope.ScopeId, recoveryGeneration: 1L, ownerEpoch: 2UL), TestContext.Current.CancellationToken)).Status);
                TableControlResult discUnk = await unk.Actor.DisconnectAsync(0, new OwnerEpoch(2UL), new ControlEpoch(0UL), "disc-unk", TestContext.Current.CancellationToken);
                unk.Store.ArmedFaultPoint = TableStoreFaultPoint.AfterApplyBeforeReturn;
                TableControlResult tkUnk = await unk.Actor.RequestTakeoverAsync(0, new OwnerEpoch(2UL), new ControlEpoch((ulong)discUnk.Snapshot!.Seats[0].ControlEpoch), "tk-unk", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Failed, tkUnk.Status);
                Assert.Equal(TableRuntimeReasonCode.CommitOutcomeUnknown, tkUnk.ReasonCode);

                TableControlResult afterFault = await unk.Actor.ReclaimControlAsync(0, new OwnerEpoch(2UL), new ControlEpoch(1UL), "blocked-faulted", TestContext.Current.CancellationToken);
                Assert.NotEqual(TableControlStatus.Changed, afterFault.Status);

                TableRecoveryResult recUnk = await unk.Actor.RecoverFromStoreAsync(TestContext.Current.CancellationToken);
                Assert.True(recUnk.Recovered, recUnk.ReasonCode + ": " + recUnk.Detail);
                Assert.Equal(SeatControllerKind.Takeover, recUnk.Baseline!.Control!.State.Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.None, GetCheat(unk.Actor).Arming.ArmedKind(0));
                Assert.Equal(CheatSkipReasons.TakeoverCleared, GetCheat(unk.Actor).Arming.SkipReason(0));
            }

            // 3. Already-paid pending offer survives Takeover + GraceExpiry with original deadline; Takeover cannot spend new points; Reclaim bumps epoch!
            await using (ActorHarness paidOffer = CreateRuntimeHarness("rt-ac15-paid"))
            {
                RoundStateMachine r = paidOffer.InitialRound;
                Assert.Equal(TableOperationStatus.Accepted,
                    (await paidOffer.Actor.SubmitCheatAsync(ArmEnvelope(r.RoundId, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-paid", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TileId d0 = r.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await paidOffer.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(r.RoundId, 0, "k-0"), 0L, new[] { new LegalActionOption(LegalActionKind.Kan, 0, new TileId(0), "ck", new[] { new TileId(0), new TileId(1), new TileId(2), new TileId(3) }) }, d0))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await paidOffer.SubmitAsync(P31Fixtures.Command(RoundCommand.ClosedKan(r.RoundId, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)), 1, "ck-paid", new DecisionId("k-0")))).Status);

                CheatState beforeTk = GetCheat(paidOffer.Actor);
                Assert.NotNull(beforeTk.SleeveBloom.ImmediateOffer);
                Assert.Equal(90, beforeTk.Ledger.BalanceOf(0));

                TableControlResult disc = await paidOffer.DisconnectAsync(0, 0UL);
                TableControlResult tk = await paidOffer.RequestTakeoverAsync(0, (ulong)disc.Snapshot!.Seats[0].ControlEpoch);
                Assert.Equal(TableControlStatus.Changed, tk.Status);

                // Paid offer & original 25,000ms deadline preserved across Takeover; Takeover AI has NO paid cheat initiation plan!
                CheatState duringTk = GetCheat(paidOffer.Actor);
                Assert.NotNull(duringTk.SleeveBloom.ImmediateOffer);
                var clockTk = (DecisionClock)typeof(TableActor).GetField("_decisionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(paidOffer.Actor)!;
                Assert.Equal(25_000L, clockTk.TurnContinuationDeadlineMillis(0, r.RoundId));
                TableAiCheatCaptureResult aiCapture = await paidOffer.Actor.CaptureAiCheatOpportunityAsync(
                    0, allowTakeoverPaidCheats: false, TestContext.Current.CancellationToken);
                Assert.Equal(TableAiCheatCaptureStatus.Captured, aiCapture.Status);
                Assert.All(aiCapture.Opportunity!.Plans, p => Assert.Equal(0, p.Option.Cost));

                // Reclaim bumps epoch again, old epoch choice rejected, new epoch choice succeeds!
                long tkEpoch = tk.Snapshot!.Seats[0].ControlEpoch;
                TableControlResult reclaim = await paidOffer.Actor.ReclaimControlAsync(0, new OwnerEpoch(1UL), new ControlEpoch((ulong)tkEpoch), "reclaim", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Changed, reclaim.Status);
                long recEpoch = reclaim.Snapshot!.Seats[0].ControlEpoch;
                Assert.True(recEpoch > tkEpoch);

                TableOperationResult oldChoice = await paidOffer.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    new RoundCheatCommand(r.RoundId, 0, RoundCheatAction.SubmitSleeveBloomChoice, "old-ep",
                        RoundCheatPayload.SleeveBloomChoice(duringTk.SleeveBloom.ImmediateOffer!.OfferId, SleeveBloomKeep.Second)),
                    new RequestId("old-ep"), new StateVersion(2), new OwnerEpoch(1), new ControlEpoch((ulong)tkEpoch), null, 0,
                    new RequestScopeId("scope-1"), "SUBMIT_SLEEVE_BLOOM_CHOICE", TablePayloadSha256.Compute(new byte[] { 2 })),
                    TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, oldChoice.Status);
                Assert.Equal(TableRuntimeReasonCode.StaleControlEpoch, oldChoice.ReasonCode);

                TableOperationResult newChoice = await paidOffer.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    new RoundCheatCommand(r.RoundId, 0, RoundCheatAction.SubmitSleeveBloomChoice, "new-ep",
                        RoundCheatPayload.SleeveBloomChoice(duringTk.SleeveBloom.ImmediateOffer!.OfferId, SleeveBloomKeep.Second)),
                    new RequestId("new-ep"), new StateVersion(2), new OwnerEpoch(1), new ControlEpoch((ulong)recEpoch), null, 0,
                    new RequestScopeId("scope-1"), "SUBMIT_SLEEVE_BLOOM_CHOICE", TablePayloadSha256.Compute(new byte[] { 3 })),
                    TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, newChoice.Status);
                Assert.Null(GetCheat(paidOffer.Actor).SleeveBloom.ImmediateOffer);
            }
        }

        [Fact]
        public async Task AC18_DurableRecovery_PreDraw_OfferPendingAdjustsTurnContinuation_AndLegacyPaidPrebookedDeliversOnce()
        {
            // 1. Pre-draw armed & OfferPending durable recovery adjusts TurnContinuation across downtime and never double-charges!
            await using (DurableHarness dur = await CreateDurableRuntimeHarnessAsync("dur-ac18-rt", confirmSeat0: true))
            {
                // Advance 4 discards so Seat 0 returns to RoundPhase.Draw (with confirmSeatZeroDraw=true).
                int v = 0;
                uint ow = 2;
                long rg = 1;
                for (int s = 0; s < 4; s++)
                {
                    TileId drawnS = dur.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                    Assert.Equal(TableOperationStatus.Configured, (await dur.Actor.OpenDecisionAsync(new PendingDecision(
                        new DecisionKey("dur-ac18-rt", s, "init-" + s), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, s, drawnS, "d", new[] { drawnS }) }, drawnS), TestContext.Current.CancellationToken)).Status);
                    TableOperationResult dRes = await dur.SubmitAsync(dur.Envelope(
                        RoundCommand.Discard("dur-ac18-rt", s, drawnS),
                        v++, "d-" + s, api: "DISCARD", ownerEpoch: ow, decisionId: "init-" + s, recoveryGeneration: rg));
                    Assert.True(dRes.Status == TableOperationStatus.Accepted, $"{dRes.Status} / {dRes.ReasonCode}: {dRes.Detail}");
                }

                var arm18 = await dur.Actor.SubmitCheatAsync(ArmEnvelope(
                    "dur-ac18-rt", 0, ArmedDrawCheatKind.SleeveBloom, (ulong)v, "arm", 0L, GetCheat(dur.Actor).Arming.NextDrawOrdinal(0),
                    scopeId: dur.Scope.ScopeId, recoveryGeneration: rg, ownerEpoch: ow), TestContext.Current.CancellationToken);
                Assert.True(arm18.Status == TableOperationStatus.Accepted, $"{arm18.Status} / {arm18.ReasonCode}: {arm18.Detail}");
                v++;

                // Checkpoint & live actor recover before draw -> still armed cleanly (ownerEpoch 2 -> 3, recoveryGen 1 -> 2)!
                await dur.SaveCheckpointAsync();
                TableRecoveryResult recPreDraw = await dur.Actor.RecoverFromStoreAsync(TestContext.Current.CancellationToken);
                Assert.True(recPreDraw.Recovered, recPreDraw.ReasonCode + ": " + recPreDraw.Detail);
                Assert.Equal(ArmedDrawCheatKind.SleeveBloom, recPreDraw.Baseline!.Cheat!.Arming.ArmedKind(0));
                ow = 3;
                rg = 2;

                // Trigger ConfirmDraw (DrawTile) -> opens OfferPending & anchors TurnContinuation at t=1_000 -> deadline 25_000 (4s base + 20s reserve).
                dur.Clock.Now = 1_000L;
                Assert.Equal(TableOperationStatus.Configured, (await dur.Actor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey("dur-ac18-rt", 0, "kd"), 0L,
                    new[] { new LegalActionOption(LegalActionKind.Draw, 0, null, "draw", Array.Empty<TileId>()) }, null), TestContext.Current.CancellationToken)).Status);
                dur.Clock.Now = 2_000L; // 1s elapsed before DrawTile
                TableOperationResult ckRes = await dur.SubmitAsync(dur.Envelope(
                    RoundCommand.Draw("dur-ac18-rt", 0),
                    v, "ck", api: "DRAW", ownerEpoch: ow, decisionId: "kd", recoveryGeneration: rg));
                Assert.True(ckRes.Status == TableOperationStatus.Accepted, $"{ckRes.Status} / {ckRes.ReasonCode}: {ckRes.Detail}");
                Assert.NotNull(GetCheat(dur.Actor).SleeveBloom.ImmediateOffer);

                // Advance clock by 2,500ms same-boot downtime -> AdjustTiming consumes remaining 2.5s base on TurnContinuation + grants 1s grace once!
                dur.Clock.Now = 4_500L;
                var svc2 = new TableRecoveryService(dur.Store, dur.Store, dur.Store, dur.Clock);
                TableRecoveryResult recOffer = await svc2.RecoverAsync(
                    DurableHarness.Room,
                    new TableRecoveryOptions(
                        DurableHarness.Owner,
                        DurableHarness.Boot,
                        1,
                        TimeSpan.FromMinutes(10),
                        1_000L,
                        DurableHarness.Room,
                        cheatEconomy: V32Fixtures.Economy(InitialPoints),
                        sleeveBloomConfig: V32Fixtures.SleeveConfig()),
                    TestContext.Current.CancellationToken);
                Assert.True(recOffer.Recovered, recOffer.ReasonCode + ": " + recOffer.Detail);
                Assert.Equal(90, recOffer.Baseline!.Cheat!.Ledger.BalanceOf(0));
                Assert.NotNull(recOffer.Baseline!.Cheat!.SleeveBloom.ImmediateOffer);
                Assert.Equal(500L, recOffer.Baseline!.Timing!.TurnContinuationBaseMillis![0]);
            }

            // 2. Legacy v6 checkpoint with PaidPrebooked (SleeveBloomReservation) delivers paid tile ONCE after recovery!
            RoundStateMachine legRound = RoundStateMachine.CreateDealt(
                new RoundSpec("leg-prebook", 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0),
                TilePositionMap.CreateDealt(RecordedRandomDraw.Standard("leg-prebook"), 0));
            CheatEconomyConfig legEco = V32Fixtures.Economy(InitialPoints);
            CheatState legCheat = V32Fixtures.WithRegisteredRound(
                CheatState.Initialize(legEco, PlayerCharacterIds.Player, CheatLifecycleMode.Legacy),
                legRound.RoundId);
            legCheat = legCheat.WithSleeveBloom(legCheat.SleeveBloom.WithOpenedWindow(1, 1, out string winId));
            CheatTransition offAct = CheatSubmission.ActivateOffTurnSleeveBloom(
                legCheat, legRound.Tiles,
                new CheatTurnContext(0, RoundPhase.CheatWindow, false, new bool[4], 1, legRound.RoundId, 1, SleeveBloomDrawKind.Normal, 1_000L, "b"),
                legEco, V32Fixtures.SleeveConfig(), 1, "ot-act", winId);
            Assert.True(offAct.Success);
            CheatTransition offPick = CheatSubmission.ChooseOffTurnSleeveBloom(
                offAct.State!, legRound.Tiles,
                new CheatTurnContext(0, RoundPhase.CheatWindow, false, new bool[4], 1, legRound.RoundId, 1, SleeveBloomDrawKind.Normal, 1_100L, "b"),
                1, offAct.State!.SleeveBloom.OffTurnOfferFor(1)!.OfferId, SleeveBloomKeep.Second);
            Assert.True(offPick.Success);
            legCheat = offPick.State!;
            Assert.NotNull(legCheat.SleeveBloom.ReservationFor(1));
            Assert.Equal(90, legCheat.Ledger.BalanceOf(1));

            byte[] v6Blob = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(legCheat));
            CheatState recoveredLeg = TableCheatLedgerCheckpointCodec.Decode(v6Blob).FullState!;
            Assert.Equal(CheatLifecycleMode.Legacy, recoveredLeg.LifecycleMode);
            Assert.NotNull(recoveredLeg.SleeveBloom.ReservationFor(1));
            TileId reservedTile = recoveredLeg.SleeveBloom.ReservationFor(1)!.Tile;

            RoundCommand disc0 = RoundCommand.Discard(legRound.RoundId, 0, legRound.Tiles.DrawnTile!.Value.Tile);
            RoundCheatPreparation deliv = RoundCheatTransition.PrepareDiscardDelivery(legRound, recoveredLeg, disc0, 1_200L);
            Assert.True(deliv.IsReady, deliv.Error + "/" + deliv.CheatError + ": " + deliv.Message);
            RoundStateMachine deliveredRound = legRound.Install(deliv.Change!.RoundChange).State!;
            Assert.Equal(reservedTile, deliveredRound.Tiles.DrawnTile!.Value.Tile);
            Assert.Null(deliv.Change.CheatState.SleeveBloom.ReservationFor(1));
            Assert.Equal(90, deliv.Change.CheatState.Ledger.BalanceOf(1));
            Assert.True(TilePositionMap.Validate(deliveredRound.Tiles).IsValid);
        }

        [Fact]
        public async Task AC08_AC12_AC13_AC18_OfferDeadlineMatrix_BothCheats_PauseResume_IdempotentReplay_And_DurablePureOfferRecovery()
        {
            static DecisionClock ClockOf(TableActor actor) =>
                (DecisionClock)typeof(TableActor).GetField("_decisionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(actor)!;

            // 1. Both BeamSwap & SleeveBloom, BOTH pure-offer and open-decision:
            //    choice BEFORE deadline succeeds (and its duplicate receipt remains Replayed AFTER deadline),
            //    fresh choice AT/AFTER deadline (before Tick) is rejected DEADLINE_EXPIRED leaving tiles/balance/offer intact,
            //    and Tick then executes default fallback + tsumogiri once with response window advancing cleanly.
            foreach (ArmedDrawCheatKind cheatKind in new[] { ArmedDrawCheatKind.BeamSwap, ArmedDrawCheatKind.SleeveBloom })
            {
                foreach (bool withOpenDecision in new[] { false, true })
                {
                    string rid = $"r3-deadline-{cheatKind}-{withOpenDecision}";
                    await using ActorHarness h = CreateRuntimeHarness(rid, aiSeat1: false);
                    Assert.Equal(TableOperationStatus.Accepted,
                        (await h.Actor.SubmitCheatAsync(ArmEnvelope(rid, 1, cheatKind, 0UL, "arm", 0L, 1), TestContext.Current.CancellationToken)).Status);

                    TileId d0 = h.InitialRound.Tiles.DrawnTile!.Value.Tile;
                    Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                        new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L,
                            new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "d0", new[] { d0 }) }, d0))).Status);
                    Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(
                        P31Fixtures.Command(RoundCommand.Discard(rid, 0, d0), 1, "disc0", new DecisionId("d0")))).Status);

                    if (withOpenDecision)
                    {
                        TileId d1 = h.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                        Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                            new PendingDecision(new DecisionKey(rid, 1, "d1"), 0L,
                                new[] { new LegalActionOption(LegalActionKind.Discard, 1, d1, "d1", new[] { d1 }) }, d1))).Status);
                    }
                    else
                    {
                        Assert.Null(h.Actor.GetPendingDecisionId(1));
                    }

                    CheatState stBefore = GetCheat(h.Actor);
                    Assert.Equal(90, stBefore.Ledger.BalanceOf(1));
                    string offerId = cheatKind == ArmedDrawCheatKind.BeamSwap
                        ? stBefore.BeamSwap.Offer!.OfferId
                        : stBefore.SleeveBloom.ImmediateOffer!.OfferId;

                    // At exact deadline 25,000ms (before Tick): Human choice is REJECTED DEADLINE_EXPIRED; AI submission also REJECTED DEADLINE_EXPIRED;
                    // tiles, offer and balance remain completely unchanged.
                    h.Clock.Now = 25_000L;
                    ulong hashBefore = h.Actor.GetRoundStateForHost().Tiles.StateHash;
                    RoundCheatCommand lateHumanCmd = cheatKind == ArmedDrawCheatKind.BeamSwap
                        ? new RoundCheatCommand(rid, 1, RoundCheatAction.SubmitBeamSwapChoice, "late-h",
                            RoundCheatPayload.BeamSwapChoice(offerId, BeamSwapAction.Swap, stBefore.BeamSwap.Offer!.EligibleHandTileIds[0], null, candidateId: "cand-0"))
                        : new RoundCheatCommand(rid, 1, RoundCheatAction.SubmitSleeveBloomChoice, "late-h",
                            RoundCheatPayload.SleeveBloomChoice(offerId, SleeveBloomKeep.Second));
                    TableOperationResult lateHuman = await h.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                        lateHumanCmd, new RequestId("late-h"), new StateVersion(2), new OwnerEpoch(1), new ControlEpoch(0),
                        withOpenDecision ? new DecisionId("d1") : null, 0, new RequestScopeId("scope-1"), "CHOICE", TablePayloadSha256.Compute(new byte[] { 1 })),
                        TestContext.Current.CancellationToken);
                    Assert.Equal(TableOperationStatus.Rejected, lateHuman.Status);
                    Assert.Equal(TableRuntimeReasonCode.DeadlineExpired, lateHuman.ReasonCode);
                    Assert.Equal(hashBefore, h.Actor.GetRoundStateForHost().Tiles.StateHash);
                    Assert.Equal(90, GetCheat(h.Actor).Ledger.BalanceOf(1));
                    Assert.True(cheatKind == ArmedDrawCheatKind.BeamSwap
                        ? GetCheat(h.Actor).BeamSwap.Offer != null
                        : GetCheat(h.Actor).SleeveBloom.ImmediateOffer != null);

                    // Tick settles default fallback + tsumogiri once, advances to Seat 2, and leaves balance at 90 (no refund).
                    TableTickResult tick = await h.TickAsync();
                    Assert.Single(tick.Entries);
                    Assert.Equal(TickEntryKind.Timeout, tick.Entries[0].Kind);
                    Assert.Equal(1, tick.Entries[0].Seat);
                    Assert.Equal(2, h.Actor.GetRoundStateForHost().CurrentSeat);
                    Assert.Equal(90, GetCheat(h.Actor).Ledger.BalanceOf(1));
                    Assert.Null(GetCheat(h.Actor).BeamSwap.Offer);
                    Assert.Null(GetCheat(h.Actor).SleeveBloom.ImmediateOffer);

                    // Subsequent late choice remains rejected cleanly after Tick too.
                    h.Clock.Now = 26_000L;
                    ulong vNow = (await h.GetSnapshotAsync()).StateVersion.Value;
                    TableOperationResult afterTickLate = await h.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                        lateHumanCmd, new RequestId("late-after-tick"), new StateVersion(vNow), new OwnerEpoch(1), new ControlEpoch(0),
                        null, 0, new RequestScopeId("scope-1"), "CHOICE", TablePayloadSha256.Compute(new byte[] { 2 })),
                        TestContext.Current.CancellationToken);
                    Assert.Equal(TableOperationStatus.Rejected, afterTickLate.Status);
                }
            }

            // 2. Choice BEFORE deadline succeeds + idempotent receipt replay still returns Accepted even AFTER deadline passes!
            {
                const string rid = "r3-before-replay";
                await using ActorHarness h = CreateRuntimeHarness(rid);
                Assert.Equal(TableOperationStatus.Accepted,
                    (await h.Actor.SubmitCheatAsync(ArmEnvelope(rid, 1, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-r", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TileId d0 = h.InitialRound.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "d0", new[] { d0 }) }, d0))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(P31Fixtures.Command(RoundCommand.Discard(rid, 0, d0), 1, "disc0", new DecisionId("d0")))).Status);
                string sbOfferId = GetCheat(h.Actor).SleeveBloom.ImmediateOffer!.OfferId;

                h.Clock.Now = 24_999L;
                var okEnv = new TableCheatCommandEnvelope(
                    new RoundCheatCommand(rid, 1, RoundCheatAction.SubmitSleeveBloomChoice, "choice-ok", RoundCheatPayload.SleeveBloomChoice(sbOfferId, SleeveBloomKeep.Second)),
                    new RequestId("choice-ok"), new StateVersion(2), new OwnerEpoch(1), new ControlEpoch(0),
                    null, 0, new RequestScopeId("scope-1"), "SUBMIT_SLEEVE_BLOOM_CHOICE", TablePayloadSha256.Compute(new byte[] { 3 }));
                TableOperationResult ok = await h.Actor.SubmitCheatAsync(okEnv, TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, ok.Status);

                h.Clock.Now = 30_000L;
                TableOperationResult replay = await h.Actor.SubmitCheatAsync(okEnv, TestContext.Current.CancellationToken);
                Assert.True(replay.Status == TableOperationStatus.Accepted || replay.Status == TableOperationStatus.Replayed,
                    $"Expected receipt replay priority but got {replay.Status}/{replay.ReasonCode}");
            }

            // 3. Pause / Resume on pure offer shifts deadline and blocks submissions while paused.
            {
                const string rid = "r3-pause-pure";
                await using ActorHarness h = CreateRuntimeHarness(rid);
                Assert.Equal(TableOperationStatus.Accepted,
                    (await h.Actor.SubmitCheatAsync(ArmEnvelope(rid, 1, ArmedDrawCheatKind.BeamSwap, 0UL, "arm-p", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TileId d0 = h.InitialRound.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "d0", new[] { d0 }) }, d0))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(P31Fixtures.Command(RoundCommand.Discard(rid, 0, d0), 1, "disc0", new DecisionId("d0")))).Status);
                string offerId = GetCheat(h.Actor).BeamSwap.Offer!.OfferId;

                DecisionClock dc = ClockOf(h.Actor);
                dc.Pause(5_000L);
                h.Clock.Now = 25_000L;
                var keepCmd = new RoundCheatCommand(rid, 1, RoundCheatAction.SubmitBeamSwapChoice, "paused-keep",
                    RoundCheatPayload.BeamSwapChoice(offerId, BeamSwapAction.KeepOriginal, null, null, candidateId: null));
                TableOperationResult whilePaused = await h.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    keepCmd, new RequestId("paused-keep"), new StateVersion(2), new OwnerEpoch(1), new ControlEpoch(0),
                    null, 0, new RequestScopeId("scope-1"), "CHOICE", TablePayloadSha256.Compute(new byte[] { 4 })), TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, whilePaused.Status);
                Assert.Equal(TableRuntimeReasonCode.DecisionMismatch, whilePaused.ReasonCode);

                // Resume at t=26_000 (paused 21_000ms -> new anchored deadline = 46_000ms): original 25_000ms + pause shift allows t=45_999!
                dc.Resume(26_000L);
                h.Clock.Now = 45_999L;
                var resumedKeepCmd = new RoundCheatCommand(rid, 1, RoundCheatAction.SubmitBeamSwapChoice, "resumed-keep",
                    RoundCheatPayload.BeamSwapChoice(offerId, BeamSwapAction.KeepOriginal, null, null, candidateId: null));
                TableOperationResult afterResume = await h.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    resumedKeepCmd, new RequestId("resumed-keep"), new StateVersion(2), new OwnerEpoch(1), new ControlEpoch(0),
                    null, 0, new RequestScopeId("scope-1"), "CHOICE", TablePayloadSha256.Compute(new byte[] { 6 })), TestContext.Current.CancellationToken);
                Assert.True(afterResume.Status == TableOperationStatus.Accepted,
                    $"Expected Accepted after Resume, got {afterResume.Status}/{afterResume.ReasonCode}: {afterResume.Detail}; turnDeadline={dc.TurnContinuationDeadlineMillis(1, rid)}");
            }

            // 4. Durable recovery preserves anchored pure-offer deadline and enforces DeadlineExpired before Tick.
            {
                const string rid = "dur-r3-pure-late";
                await using DurableHarness dur = await CreateDurableRuntimeHarnessAsync(rid, confirmSeat0: false);
                uint ow = 2;
                long rg = 1;
                Assert.Equal(TableOperationStatus.Accepted, (await dur.Actor.SubmitCheatAsync(
                    ArmEnvelope(rid, 1, ArmedDrawCheatKind.BeamSwap, 0UL, "arm1", 0L, 1, scopeId: dur.Scope.ScopeId, recoveryGeneration: rg, ownerEpoch: ow),
                    TestContext.Current.CancellationToken)).Status);
                TileId d0 = dur.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await dur.Actor.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "d0", new[] { d0 }) }, d0),
                    TestContext.Current.CancellationToken)).Status);
                dur.Clock.Now = 2_000L;
                Assert.Equal(TableOperationStatus.Accepted, (await dur.SubmitAsync(
                    dur.Envelope(RoundCommand.Discard(rid, 0, d0), 1, "disc0", api: "DISCARD", ownerEpoch: ow, decisionId: "d0", recoveryGeneration: rg))).Status);
                Assert.NotNull(GetCheat(dur.Actor).BeamSwap.Offer);
                await dur.SaveCheckpointAsync();

                dur.Clock.Now = 4_000L;
                TableRecoveryResult rec = await dur.Actor.RecoverFromStoreAsync(TestContext.Current.CancellationToken);
                Assert.True(rec.Recovered, rec.ReasonCode + ": " + rec.Detail);
                ow = 3;
                rg = 2;
                string recOfferId = GetCheat(dur.Actor).BeamSwap.Offer!.OfferId;
                long anchoredDeadline = ClockOf(dur.Actor).TurnContinuationDeadlineMillis(1, rid)!.Value;
                dur.Clock.Now = anchoredDeadline;
                ulong preHash = dur.Actor.GetRoundStateForHost().Tiles.StateHash;
                ulong durVer = (await dur.Actor.GetSnapshotAsync(TestContext.Current.CancellationToken)).StateVersion.Value;
                TableOperationResult lateAfterRec = await dur.Actor.SubmitCheatAsync(new TableCheatCommandEnvelope(
                    new RoundCheatCommand(rid, 1, RoundCheatAction.SubmitBeamSwapChoice, "rec-late",
                        RoundCheatPayload.BeamSwapChoice(recOfferId, BeamSwapAction.KeepOriginal, null, null)),
                    new RequestId("rec-late"), new StateVersion(durVer), new OwnerEpoch(ow), new ControlEpoch(0),
                    null, rg, dur.Scope.ScopeId, "CHOICE", TablePayloadSha256.Compute(new byte[] { 5 })), TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, lateAfterRec.Status);
                Assert.Equal(TableRuntimeReasonCode.DeadlineExpired, lateAfterRec.ReasonCode);
                Assert.Equal(preHash, dur.Actor.GetRoundStateForHost().Tiles.StateHash);

                TableTickResult tick = await dur.Actor.TickAsync(TableTickRequest.Empty, TestContext.Current.CancellationToken);
                Assert.Single(tick.Entries);
                Assert.Equal(TickEntryKind.Timeout, tick.Entries[0].Kind);
                Assert.Null(GetCheat(dur.Actor).BeamSwap.Offer);
                Assert.Equal(90, GetCheat(dur.Actor).Ledger.BalanceOf(1));
            }
        }

        [Fact]
        public async Task AC15_AC18_DualPortTakeoverAndGraceExpiry_AtomicAndRetryableOnBothPortFailures()
        {
            static async Task<(TableActor Actor, ManualTableClock Clock, RecordingCommitPort CommitPort, RecordingControlCommitPort ControlPort, RoundStateMachine Round)> CreateDualPortActorAsync(
                string roundId,
                DisconnectPolicy? disconnectPolicy = null)
            {
                var clock = new ManualTableClock { Now = 1_000L };
                var commitPort = new RecordingCommitPort();
                var sink = new RecordingPublicationSink(commitPort);
                var controlPort = new RecordingControlCommitPort();
                RoundStateMachine round = RoundStateMachine.CreateDealt(
                    new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0, automaticFourKans: true),
                    TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0));
                CheatEconomyConfig eco = V32Fixtures.Economy(InitialPoints);
                CheatState cheat = V32Fixtures.WithRegisteredRound(CheatState.Initialize(eco, PlayerCharacterIds.Player, CheatLifecycleMode.RuntimeArming), roundId);
                var options = new TableActorOptions
                {
                    RoomId = "room-dp",
                    MailboxCapacity = 16,
                    ControlReserve = 16,
                    DecisionClockConfig = new DecisionClockConfig(4_000L, 20_000L, ReserveScope.Round),
                    DisconnectPolicy = disconnectPolicy ?? new TableActorOptions().DisconnectPolicy,
                    InitialControllers = P31Fixtures.Controllers(SeatControllerKind.LocalHuman, SeatControllerKind.LocalHuman, SeatControllerKind.LocalHuman, SeatControllerKind.LocalHuman),
                    CheatEconomy = eco,
                    SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                    InitialCheatState = cheat
                };
                var actor = new TableActor(options, round, commitPort, clock, sink, controlPort);
                return await Task.FromResult((actor, clock, commitPort, controlPort, round));
            }

            static long ReadControlPortVersion(RecordingControlCommitPort port) =>
                (long)typeof(RecordingControlCommitPort).GetField("_version", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(port)!;

            // 1. Disarm commit fails first: controlPort stays at version=1 (NOT committed), Seat stays LocalHuman, arm stays intact; retry succeeds atomically!
            {
                const string rid = "dp-disarm-fail";
                (TableActor actor, ManualTableClock clk1, RecordingCommitPort commitPort, RecordingControlCommitPort controlPort, RoundStateMachine r1) = await CreateDualPortActorAsync(rid);
                await using TableActor actorScope1 = actor;

                Assert.Equal(TableOperationStatus.Accepted,
                    (await actor.SubmitCheatAsync(ArmEnvelope(rid, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-1", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TableControlResult disc = await actor.DisconnectAsync(0, new OwnerEpoch(1UL), new ControlEpoch(0UL), "disc", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Changed, disc.Status);
                long epoch = disc.Snapshot!.Seats[0].ControlEpoch;

                commitPort.FailNext();
                TableControlResult fail1 = await actor.RequestTakeoverAsync(0, new OwnerEpoch(1UL), new ControlEpoch((ulong)epoch), "tk-fail", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Failed, fail1.Status);
                Assert.Equal(1L, ReadControlPortVersion(controlPort));
                Assert.Equal(SeatControllerKind.LocalHuman, (await actor.GetControlSnapshotAsync(TestContext.Current.CancellationToken)).Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.SleeveBloom, GetCheat(actor).Arming.ArmedKind(0));

                TableControlResult retry = await actor.RequestTakeoverAsync(0, new OwnerEpoch(1UL), new ControlEpoch((ulong)epoch), "tk-retry", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Changed, retry.Status);
                Assert.Equal(2L, ReadControlPortVersion(controlPort));
                Assert.Equal(SeatControllerKind.Takeover, (await actor.GetControlSnapshotAsync(TestContext.Current.CancellationToken)).Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.None, GetCheat(actor).Arming.ArmedKind(0));
            }

            // 2. Disarm succeeds THEN controlCommitPort fails: Actor syncs with committed disarm (no stuck state, arm cleared),
            //    controlPort stays at version=1, and same-epoch retry completes Takeover cleanly with version=2!
            {
                const string rid = "dp-ctrl-fail";
                (TableActor actor, ManualTableClock clk2, RecordingCommitPort cp2, RecordingControlCommitPort controlPort, RoundStateMachine r2) = await CreateDualPortActorAsync(rid);
                await using TableActor actorScope2 = actor;

                Assert.Equal(TableOperationStatus.Accepted,
                    (await actor.SubmitCheatAsync(ArmEnvelope(rid, 0, ArmedDrawCheatKind.BeamSwap, 0UL, "arm-2", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TableControlResult disc = await actor.DisconnectAsync(0, new OwnerEpoch(1UL), new ControlEpoch(0UL), "disc2", TestContext.Current.CancellationToken);
                long epoch = disc.Snapshot!.Seats[0].ControlEpoch;

                controlPort.FailNext();
                TableControlResult fail2 = await actor.RequestTakeoverAsync(0, new OwnerEpoch(1UL), new ControlEpoch((ulong)epoch), "tk-ctrl-fail", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Failed, fail2.Status);
                Assert.Equal(TableRuntimeReasonCode.ControlCommitFailed, fail2.ReasonCode);
                Assert.Equal(1L, ReadControlPortVersion(controlPort));
                Assert.Equal(SeatControllerKind.LocalHuman, (await actor.GetControlSnapshotAsync(TestContext.Current.CancellationToken)).Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.None, GetCheat(actor).Arming.ArmedKind(0));

                TableControlResult retry = await actor.RequestTakeoverAsync(0, new OwnerEpoch(1UL), new ControlEpoch((ulong)epoch), "tk-ctrl-retry", TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Changed, retry.Status);
                Assert.Equal(2L, ReadControlPortVersion(controlPort));
                Assert.Equal(SeatControllerKind.Takeover, retry.Snapshot!.Seats[0].Kind);
                Assert.True(retry.Snapshot.Seats[0].ControlEpoch > epoch);

                ulong vOldEp = (await actor.GetSnapshotAsync(TestContext.Current.CancellationToken)).StateVersion.Value;
                TableOperationResult oldEpoch = await actor.SubmitCheatAsync(ArmEnvelope(
                    rid, 0, ArmedDrawCheatKind.SleeveBloom, vOldEp, "old-ep", 2L, 1, controlEpoch: (ulong)epoch), TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, oldEpoch.Status);
                Assert.Equal(TableRuntimeReasonCode.StaleControlEpoch, oldEpoch.ReasonCode);
            }

            // 3. GraceExpiry through dual-port path: FailNext refuses cleanly -> retry succeeds -> Takeover + cleared arming!
            {
                const string rid = "dp-grace-fail";
                (TableActor actor, ManualTableClock clock, RecordingCommitPort commitPort, RecordingControlCommitPort controlPort, RoundStateMachine r3) =
                    await CreateDualPortActorAsync(rid, new DisconnectPolicy(DisconnectMode.GraceThenAi, 10_000L));
                await using TableActor actorScope3 = actor;

                Assert.Equal(TableOperationStatus.Accepted,
                    (await actor.SubmitCheatAsync(ArmEnvelope(rid, 0, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-g", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TableControlResult disc = await actor.DisconnectAsync(0, new OwnerEpoch(1UL), new ControlEpoch(0UL), "disc-g", TestContext.Current.CancellationToken);
                long epoch = disc.Snapshot!.Seats[0].ControlEpoch;
                clock.Now = 11_000L;
                var fence = new TableGraceExpiryFence(0, rid, new OwnerEpoch(1UL), new ControlEpoch((ulong)epoch), 11_000L, 0L);

                commitPort.FailNext();
                TableControlResult failG = await actor.ExpireGraceAsync(fence, TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Failed, failG.Status);
                Assert.Equal(ArmedDrawCheatKind.SleeveBloom, GetCheat(actor).Arming.ArmedKind(0));
                Assert.Equal(1L, ReadControlPortVersion(controlPort));

                TableControlResult retryG = await actor.ExpireGraceAsync(fence, TestContext.Current.CancellationToken);
                Assert.Equal(TableControlStatus.Changed, retryG.Status);
                Assert.Equal(SeatControllerKind.Takeover, retryG.Snapshot!.Seats[0].Kind);
                Assert.Equal(ArmedDrawCheatKind.None, GetCheat(actor).Arming.ArmedKind(0));
                Assert.Equal(2L, ReadControlPortVersion(controlPort));
            }
        }

        [Fact]
        public async Task AC14_AC15_AC16_AiOfferWithOpenDecision_KeepAndSwap_RebuildsLegalActions_And_TakeoverSpendTransition()
        {
            // 1. BeamSwap AI offer with open PendingDecision: Swap physically mutates drawn tile, suspends turn clock keeping 25_000ms deadline,
            //    rejects stale pre-decision capture & stale DecisionId, and accepts new Discard of mutated tile!
            {
                const string rid = "r3-ai-open-swap";
                await using ActorHarness h = CreateRuntimeHarness(rid, aiSeat1: true);
                Assert.Equal(TableOperationStatus.Accepted,
                    (await h.Actor.SubmitCheatAsync(ArmEnvelope(rid, 1, ArmedDrawCheatKind.BeamSwap, 0UL, "arm-ai", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TileId d0 = h.InitialRound.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "d0", new[] { d0 }) }, d0))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(P31Fixtures.Command(RoundCommand.Discard(rid, 0, d0), 1, "disc0", new DecisionId("d0")))).Status);

                TableAiCheatCaptureResult preCap = await h.Actor.CaptureAiCheatOpportunityAsync(1, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(TableAiCheatCaptureStatus.Captured, preCap.Status);
                TableAiCheatPlan preSwapPlan = preCap.Opportunity!.Plans.First(p => p.Option.OptionId.StartsWith("beam-swap-", StringComparison.Ordinal));
                Assert.Null(preSwapPlan.Envelope.DecisionId);

                // Open ordinary discard decision "d1" for AI Seat 1 at t=4_000 (anchored deadline remains 25_000).
                h.Clock.Now = 4_000L;
                TileId originalDrawn = h.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 1, "d1"), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, 1, originalDrawn, "d1", new[] { originalDrawn }) }, originalDrawn))).Status);

                // Stale pre-decision AI plan (without DecisionId="d1") is REJECTED DecisionMismatch!
                TableOperationResult staleAi = await h.Actor.SubmitAiCheatAsync(preSwapPlan, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, staleAi.Status);
                Assert.Equal(TableRuntimeReasonCode.DecisionMismatch, staleAi.ReasonCode);

                // Fresh capture includes DecisionId="d1"; submitting entity-mutating "beam-swap-*" succeeds!
                h.Clock.Now = 6_000L;
                TableAiCheatCaptureResult openCap = await h.Actor.CaptureAiCheatOpportunityAsync(1, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(TableAiCheatCaptureStatus.Captured, openCap.Status);
                TableAiCheatPlan openSwapPlan = openCap.Opportunity!.Plans.First(p => p.Option.OptionId.StartsWith("beam-swap-", StringComparison.Ordinal));
                Assert.Equal("d1", openSwapPlan.Envelope.DecisionId!.Value.Value);
                BeamSwapOffer offerBefore = GetCheat(h.Actor).BeamSwap.Offer!;
                string? candId = openSwapPlan.Envelope.CheatCommand.Payload.CandidateId;
                Assert.NotNull(candId);
                int candIdx = int.Parse(candId!.Substring("cand-".Length), System.Globalization.CultureInfo.InvariantCulture);
                TileId swappedTarget = offerBefore.Candidates[candIdx].Tile;
                ulong preSwapHash = h.Actor.GetRoundStateForHost().Tiles.StateHash;

                TableOperationResult swapRes = await h.Actor.SubmitAiCheatAsync(openSwapPlan, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, swapRes.Status);
                Assert.Null(h.Actor.GetPendingDecisionId(1));
                Assert.Null(GetCheat(h.Actor).BeamSwap.Offer);
                RoundStateMachine postSwapRound = h.Actor.GetRoundStateForHost();
                Assert.True(TilePositionMap.Validate(postSwapRound.Tiles).IsValid);
                Assert.NotEqual(preSwapHash, postSwapRound.Tiles.StateHash);
                TilePosition swappedPos = postSwapRound.Tiles[swappedTarget];
                Assert.Equal(TileZone.Hand, swappedPos.Zone);
                Assert.Equal(1, swappedPos.Seat);

                // Submitting ordinary Discard using stale "d1" is rejected; reopening "d2" keeps deadline=25_000 and accepts new tile discard!
                h.Clock.Now = 7_500L;
                ulong vPostSwap = (await h.GetSnapshotAsync()).StateVersion.Value;
                TableOperationResult staleDisc = await h.Actor.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.Discard(rid, 1, postSwapRound.Tiles.DrawnTile!.Value.Tile), (int)vPostSwap, "stale-d1", new DecisionId("d1")),
                    TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, staleDisc.Status);

                TileId newDrawn = postSwapRound.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 1, "d2"), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, 1, newDrawn, "d2", new[] { newDrawn }) }, newDrawn))).Status);
                var clk = (DecisionClock)typeof(TableActor).GetField("_decisionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(h.Actor)!;
                Assert.Equal(25_000L, clk.Timing(1)!.DeadlineMillis);
                Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.Discard(rid, 1, newDrawn), (int)vPostSwap, "d2-ok", new DecisionId("d2")))).Status);
            }

            // 1b. AI KeepOriginal + SleeveBloom with open PendingDecision both succeed preserving anchored deadline.
            {
                const string rid = "r3-ai-open-keep";
                await using ActorHarness h = CreateRuntimeHarness(rid, aiSeat1: true);
                Assert.Equal(TableOperationStatus.Accepted,
                    (await h.Actor.SubmitCheatAsync(ArmEnvelope(rid, 1, ArmedDrawCheatKind.SleeveBloom, 0UL, "arm-sb", 0L, 1), TestContext.Current.CancellationToken)).Status);
                TileId d0 = h.InitialRound.Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 0, "d0"), 0L, new[] { new LegalActionOption(LegalActionKind.Discard, 0, d0, "d0", new[] { d0 }) }, d0))).Status);
                Assert.Equal(TableOperationStatus.Accepted, (await h.SubmitAsync(P31Fixtures.Command(RoundCommand.Discard(rid, 0, d0), 1, "disc0", new DecisionId("d0")))).Status);

                h.Clock.Now = 3_500L;
                TileId d1 = h.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 1, "d1"), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, 1, d1, "d1", new[] { d1 }) }, d1))).Status);

                TableAiCheatCaptureResult cap = await h.Actor.CaptureAiCheatOpportunityAsync(1, cancellationToken: TestContext.Current.CancellationToken);
                TableAiCheatPlan keepSecondPlan = cap.Opportunity!.PlanFor("sleeve-second")!;
                Assert.Equal("d1", keepSecondPlan.Envelope.DecisionId!.Value.Value);

                h.Clock.Now = 5_000L;
                TableOperationResult sbRes = await h.Actor.SubmitAiCheatAsync(keepSecondPlan, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, sbRes.Status);
                Assert.Null(h.Actor.GetPendingDecisionId(1));
                Assert.Null(GetCheat(h.Actor).SleeveBloom.ImmediateOffer);

                h.Clock.Now = 6_000L;
                TileId newD1 = h.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(TableOperationStatus.Configured, (await h.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(rid, 1, "d2"), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, 1, newD1, "d2", new[] { newD1 }) }, newD1))).Status);
                var clk = (DecisionClock)typeof(TableActor).GetField("_decisionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(h.Actor)!;
                Assert.Equal(25_000L, clk.Timing(1)!.DeadlineMillis);
            }

            // 2. Takeover permission transition: plan captured with allowTakeoverPaidCheats=true CANNOT be submitted when false,
            //    subsequent ClosedKan Rinshan draw does NOT trigger/charge, then allowTakeoverPaidCheats=true succeeds and charges 10 ONCE!
            {
                const string rid = "r3-ai-takeover-perm";
                await using ActorHarness h = CreateRuntimeHarness(rid);
                TableControlResult disc = await h.DisconnectAsync(0, 0UL);
                TableControlResult tk = await h.RequestTakeoverAsync(0, (ulong)disc.Snapshot!.Seats[0].ControlEpoch);
                Assert.Equal(TableControlStatus.Changed, tk.Status);
                ulong tkEpoch = (ulong)tk.Snapshot!.Seats[0].ControlEpoch;

                TableAiCheatCaptureResult capTrue = await h.Actor.CaptureAiCheatOpportunityAsync(0, allowTakeoverPaidCheats: true, TestContext.Current.CancellationToken);
                Assert.Equal(TableAiCheatCaptureStatus.Captured, capTrue.Status);
                TableAiCheatPlan armBeamPlan = capTrue.Opportunity!.PlanFor("arm-beam")!;

                TableOperationResult denied = await h.Actor.SubmitAiCheatAsync(armBeamPlan, allowTakeoverPaidCheats: false, TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Rejected, denied.Status);
                Assert.Equal(TableRuntimeReasonCode.TakeoverCheatSpendForbidden, denied.ReasonCode);
                Assert.Equal(ArmedDrawCheatKind.None, GetCheat(h.Actor).Arming.ArmedKind(0));

                TableOperationResult kan1 = await h.Actor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.ClosedKan(rid, 0, new TileId(0), new TileId(1), new TileId(2), new TileId(3)),
                    new RequestId("ck-1"), (await h.GetSnapshotAsync()).StateVersion, new OwnerEpoch(1UL), new ControlEpoch(tkEpoch), null, 0), TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, kan1.Status);
                Assert.Equal(100, GetCheat(h.Actor).Ledger.BalanceOf(0));
                Assert.Null(GetCheat(h.Actor).BeamSwap.Offer);

                // Now allowTakeoverPaidCheats=true arms cleanly and triggers ONCE on the 2nd ClosedKan Rinshan draw!
                TableAiCheatCaptureResult capAllow = await h.Actor.CaptureAiCheatOpportunityAsync(0, allowTakeoverPaidCheats: true, TestContext.Current.CancellationToken);
                TableAiCheatPlan armSleevePlan = capAllow.Opportunity!.PlanFor("arm-sleeve")!;
                TableOperationResult allowed = await h.Actor.SubmitAiCheatAsync(armSleevePlan, allowTakeoverPaidCheats: true, TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, allowed.Status);
                Assert.Equal(ArmedDrawCheatKind.SleeveBloom, GetCheat(h.Actor).Arming.ArmedKind(0));

                TableOperationResult kan2 = await h.Actor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.ClosedKan(rid, 0, new TileId(16), new TileId(17), new TileId(18), new TileId(19)),
                    new RequestId("ck-2"), (await h.GetSnapshotAsync()).StateVersion, new OwnerEpoch(1UL), new ControlEpoch(tkEpoch), null, 0), TestContext.Current.CancellationToken);
                Assert.Equal(TableOperationStatus.Accepted, kan2.Status);
                Assert.Equal(90, GetCheat(h.Actor).Ledger.BalanceOf(0));
                Assert.NotNull(GetCheat(h.Actor).SleeveBloom.ImmediateOffer);
                Assert.True(TilePositionMap.Validate(h.Actor.GetRoundStateForHost().Tiles).IsValid);
            }
        }

        private static RecordedRandomDraw CraftedWall(IReadOnlyList<(int Slot, TileId Tile)> placements)
        {
            var placed = new Dictionary<int, int>();
            var used = new HashSet<int>();
            for (int i = 0; i < placements.Count; i++)
            {
                placed[placements[i].Slot] = placements[i].Tile.Value;
                used.Add(placements[i].Tile.Value);
            }

            var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(t => !used.Contains(t)));
            var wall = new TileId[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                wall[i] = new TileId(placed.TryGetValue(i, out int specific) ? specific : remaining.Dequeue());
            }

            return RecordedRandomDraw.Create("crafted-rt", wall);
        }

        private static async Task<DurableHarness> CreateDurableRuntimeHarnessAsync(string roundId, bool confirmSeat0 = false)
        {
            CheatEconomyConfig eco = V32Fixtures.Economy(InitialPoints);
            RoundStateMachine round = RoundStateMachine.CreateDealt(
                new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0, confirmSeatZeroDraw: confirmSeat0, automaticFourKans: true),
                TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0));
            CheatState cheat = CheatState.Initialize(eco, PlayerCharacterIds.Player, CheatLifecycleMode.RuntimeArming);
            CheatState registeredCheat = V32Fixtures.WithRegisteredRound(cheat, round.RoundId);
            var source = new TestProjectionSource
            {
                CheatOverride = registeredCheat,
                EventFactsFactory = request => WireEventFacts.Build(
                    request,
                    new WireEventFactOptions
                    {
                        KanMeld = new MeldView(ProtocolMeldType.ClosedKan, new uint[] { 0, 1, 2, 3 }, null, ProtocolConstants.NoSeat)
                    })
            };
            TableTimingCheckpoint initialTiming = new TableTimingCheckpoint(
                round.RoundId,
                new[] { 20_000L, 20_000L, 20_000L, 20_000L },
                Array.Empty<TableRecoveredDecision>(),
                (ulong)DurableHarness.UtcBase,
                1_000L,
                DurableHarness.Boot);
            TableCheckpoint initial = TableCheckpointFactory.Create(
                DurableHarness.Room,
                round,
                new StateVersion(0UL),
                new EventSeq(0UL),
                new TableControlCheckpoint(DurableHarness.DefaultControl(), 0L),
                initialTiming,
                1,
                DurableHarness.Boot,
                (ulong)DurableHarness.UtcBase,
                TableCheatLedgerCheckpoint.FromCheatState(registeredCheat),
                TableProjectionFactsCodec.Encode(source.Capture(new TableProjectionContextRequest(
                    DurableHarness.Room,
                    round,
                    new StateVersion(0UL),
                    new EventSeq(0UL),
                    new OwnerEpoch(1UL),
                    0L,
                    0L,
                    1_000L,
                    DurableHarness.UtcBase,
                    Array.Empty<TableEventRecord>()))),
                0L,
                1_000L);
            DurableHarness harness = await DurableHarness.CreateAsync(
                initialCheckpoint: initial,
                configure: options =>
                {
                    options.DecisionClockConfig = new DecisionClockConfig(4_000L, 20_000L, ReserveScope.Round);
                    options.CheatEconomy = eco;
                    options.SleeveBloomConfig = V32Fixtures.SleeveConfig();
                    options.InitialCheatState = cheat;
                },
                projectionSource: source);
            TableRecoveryResult bootRec = await harness.Actor.RecoverFromStoreAsync(TestContext.Current.CancellationToken);
            Assert.True(bootRec.Recovered, bootRec.ReasonCode + ": " + bootRec.Detail);
            return harness;
        }
    }
}
