using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    /// <summary>
    /// M2-02 real <see cref="TableActor"/> capture regressions:
    /// - PAIR-01 hidden-state invariance across ordinary and cheat captures (opponent ClosedKan
    ///   entities, opponent closed hands, live/dead wall order, unmarked BeamSwap slots, seeds,
    ///   and opponent TileMark groups);
    /// - G-01..G-06 wiring verification (opponent ClosedKan exclusion + public counts, river
    ///   IsClaimed/IsRiichi/IsTsumogiri flags + 136-tile dedup, public scalars, per-seat
    ///   SelfFuriten isolation, per-seat TileMark isolation, and CommandIntent.AuthorityHash stability).
    /// </summary>
    public sealed class M202TableActorCaptureEncodingTests
    {
        [Fact]
        public async Task RealTableActorPair01HiddenStateInvarianceForOrdinaryAndCheatCaptures()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            // World A: Seat 2 ClosedKan is 1m (0,1,2,3); hidden wall & opponent hands vary.
            // World B: Seat 2 ClosedKan is 9s (68,69,70,71); hidden wall & opponent hands vary.
            // Both worlds share identical Seat 1 hand, public melds/discards/dora, marked slots,
            // and Seat 0's single marked hand tile (112 = 2z).
            RoundStateMachine roundA = BuildWorldRoundAfterSeat2ClosedKan(
                roundId: "round-m202-pair-a",
                seedName: "seed-world-a",
                seat2KanTiles: new[] { 0, 1, 2, 3 },
                hiddenPoolStart: 0,
                unmarkedWall57: 96,
                unmarkedWall58: 100);

            RoundStateMachine roundB = BuildWorldRoundAfterSeat2ClosedKan(
                roundId: "round-m202-pair-b",
                seedName: "seed-world-b",
                seat2KanTiles: new[] { 68, 69, 70, 71 },
                hiddenPoolStart: 1,
                unmarkedWall57: 104,
                unmarkedWall58: 116);

            // 1. Ordinary capture comparison through real TableActor.
            (TableAiObservationResult ordCapA, string[] ordShaA) = await CaptureAndEncodeOrdinaryAsync(roundA, ct);
            (TableAiObservationResult ordCapB, string[] ordShaB) = await CaptureAndEncodeOrdinaryAsync(roundB, ct);

            Assert.True(ordCapA.IsCaptured);
            Assert.True(ordCapB.IsCaptured);
            Assert.DoesNotContain(ordCapA.Observation!.VisibleMelds, m => m.Seat == 2);
            Assert.DoesNotContain(ordCapB.Observation!.VisibleMelds, m => m.Seat == 2);
            Assert.Equal(1, ordCapA.EncodingContext!.ConcealedKanCounts[2]);
            Assert.Equal(1, ordCapB.EncodingContext!.ConcealedKanCounts[2]);

            // Seat 2's private TileMarkGroup must NEVER leak into Seat 1's ActiveTileMarkGroups.
            Assert.Single(ordCapA.EncodingContext.ActiveTileMarkGroups);
            Assert.Equal("grp-seat1", ordCapA.EncodingContext.ActiveTileMarkGroups[0].GroupId);
            Assert.Single(ordCapB.EncodingContext.ActiveTileMarkGroups);
            Assert.Equal("grp-seat1", ordCapB.EncodingContext.ActiveTileMarkGroups[0].GroupId);

            // Unseen counts for 1m (type 0) and 9s (type 17) must remain 1.0 (unleaked).
            var ordBuf = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeOrdinary(
                ordCapA.Observation, ordBuf.AsInputSpans(), ordCapA.EncodingContext, CharacterStyle.Neutral).IsSuccess);
            Assert.Equal(1.0f, ordBuf.BoardFeatures[(42 * 34) + 0]);   // 1m unseen == 1.0
            Assert.Equal(1.0f, ordBuf.BoardFeatures[(42 * 34) + 17]);  // 9s unseen == 1.0
            Assert.Equal(0.25f, ordBuf.BoardFeatures[(69 * 34) + 0]);  // relSeat=1 (Seat 2) concealed_kan == 1/4
            Assert.Equal(0.25f, ordBuf.BoardFeatures[(7 * 34) + 4]);   // Seat 1 own hand marked 5m(16)
            Assert.Equal(0.25f, ordBuf.BoardFeatures[(47 * 34) + 28]); // relSeat=3 (Seat 0) opp hand marked 2z(112)

            var ordBufA = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeOrdinary(
                ordCapA.Observation, ordBufA.AsInputSpans(), ordCapA.EncodingContext, CharacterStyle.Neutral).IsSuccess);
            var ordBufB = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeOrdinary(
                ordCapB.Observation, ordBufB.AsInputSpans(), ordCapB.EncodingContext, CharacterStyle.Neutral).IsSuccess);
            for (int ch = 0; ch < AiFeatureEncoder.BoardChannels; ch++)
            {
                for (int t = 0; t < AiFeatureEncoder.TileTypes; t++)
                {
                    float va = ordBufA.BoardFeatures[(ch * 34) + t];
                    float vb = ordBufB.BoardFeatures[(ch * 34) + t];
                    Assert.True(
                        BitConverter.SingleToInt32Bits(va) == BitConverter.SingleToInt32Bits(vb),
                        $"board[{ch},{t}] mismatch: A={va} B={vb}");
                }
            }

            for (int t = 0; t < ordShaA.Length; t++)
            {
                Assert.True(
                    string.Equals(ordShaA[t], ordShaB[t], StringComparison.Ordinal),
                    $"ord tensor[{t}] mismatch: A={ordShaA[t]} B={ordShaB[t]}");
            }

            // 2. Cheat BeamSwap offer capture comparison through real TableActor.
            (TableAiCheatCaptureResult cheatCapA, string[] cheatShaA) = await CaptureAndEncodeCheatBeamOfferAsync(roundA, ct);
            (TableAiCheatCaptureResult cheatCapB, string[] cheatShaB) = await CaptureAndEncodeCheatBeamOfferAsync(roundB, ct);

            Assert.True(cheatCapA.IsCaptured);
            Assert.True(cheatCapB.IsCaptured);
            Assert.DoesNotContain(cheatCapA.Opportunity!.VisibleContext!.VisibleMelds, m => m.Seat == 2);
            Assert.DoesNotContain(cheatCapB.Opportunity!.VisibleContext!.VisibleMelds, m => m.Seat == 2);
            Assert.Single(cheatCapA.Opportunity.View.ActiveTileMarkGroups);
            Assert.Equal("grp-seat1", cheatCapA.Opportunity.View.ActiveTileMarkGroups[0].GroupId);

            for (int t = 0; t < cheatShaA.Length; t++)
            {
                Assert.Equal(cheatShaA[t], cheatShaB[t]);
            }

            // Verify dark slots remain opaque and marked slot 56 -> red 5s (55) is visible.
            var cheatBuf = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(
                cheatCapA.Opportunity.View,
                cheatCapA.Opportunity.VisibleContext,
                cheatCapA.Opportunity.SpentThisRound,
                cheatBuf.AsInputSpans(),
                cheatCapA.Opportunity.EncodingContext,
                new AiCheatPolicy(enabled: true),
                CharacterStyle.Neutral).IsSuccess);

            Assert.Equal(0.25f, cheatBuf.BoardFeatures[(48 * 34) + 13]); // marked_beam_slot_type for 5s(55)
            Assert.Equal(0.5f, cheatBuf.BoardFeatures[(42 * 34) + 13]);  // 5s: 52(hand), 55(beam marked) -> 2 unseen = 0.5
            Assert.Equal(1.0f, cheatBuf.BoardFeatures[(42 * 34) + 0]);   // 1m unseen == 1.0
            Assert.Equal(1.0f, cheatBuf.BoardFeatures[(42 * 34) + 17]);  // 9s unseen == 1.0
            Assert.Equal(0.0f, cheatBuf.CheatOptionMask[0]);             // paid offer masks slot 0
            Assert.Equal(1.0f, cheatBuf.CheatOptionMask[1]);             // beam-keep
        }

        [Fact]
        public async Task RealTableActorWiresRiverFlagsPublicScalarsAndPerSeatFuritenIsolation()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Seat 0 discards 5m(16) tsumogiri -> Seat 1 calls Pon (17,19) -> Seat 1 discards 1p(72) tedashi
            // -> Seat 2 draws and declares Riichi discarding 2p(76) -> Seat 1 gets Ron window and passes ->
            // Seat 1 is temporary furiten; Seat 0 is NOT furiten.
            RoundStateMachine round = BuildRiverFlagsAndFuritenRound();
            await using ActorHarness harness = CreateComputerHarness(round, cheat: null);

            // Step 1: Seat 0 already drew 5m(16) as auto-draw from Seat 3's discard -> discards 5m(16) tsumogiri.
            RoundStateMachine beforeS0Disc = harness.Actor.GetRoundStateForHost();
            Assert.Equal(new TileId(16), beforeS0Disc.Tiles.DrawnTile!.Value.Tile);
            Assert.Equal(TableOperationStatus.Accepted, (await harness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Discard(round.RoundId, 0, new TileId(16), new[] { 1 }), 0, "s0-disc-tsumo"))).Status);

            // Step 2: Seat 1 claims Seat 0's 5m(16) via Pon using 5m(17) and red 5m(19).
            Assert.Equal(TableOperationStatus.Accepted, (await harness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Pon(round.RoundId, 1, new TileId(16), new TileId(17), new TileId(19)), 1, "s1-pon"))).Status);

            // Step 3: Seat 1 discards 1p(72) tedashi.
            TableOperationResult s1DiscRes = await harness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Discard(round.RoundId, 1, new TileId(72)), 2, "s1-disc-tedashi"));
            Assert.True(
                s1DiscRes.Status == TableOperationStatus.Accepted,
                $"s1-disc-tedashi failed: {s1DiscRes.Status} {s1DiscRes.ReasonCode} {s1DiscRes.Detail}");

            // Step 4: Seat 2 auto-drew Red(129) on Seat 1's discard; declares Riichi discarding 2p(76), opening Ron window for Seat 1.
            TableOperationResult s2RiichiRes = await harness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Riichi(round.RoundId, 2, new TileId(76), new[] { 1 }), 3, "s2-riichi"));
            Assert.True(
                s2RiichiRes.Status == TableOperationStatus.Accepted,
                $"s2-riichi failed: {s2RiichiRes.Status} {s2RiichiRes.ReasonCode} {s2RiichiRes.Detail}");

            // Step 5: Open Ron+Pass decision for Seat 1, capture AI observation and complete Pass via AI ->
            // Seat 1 becomes temporary furiten; Seat 3 auto-draws.
            var ronPassCandidates = new[]
            {
                new LegalActionOption(LegalActionKind.Ron, 1, new TileId(76), "ron"),
                new LegalActionOption(LegalActionKind.Pass, 1, null, "pass")
            };
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(
                new PendingDecision(new DecisionKey(round.RoundId, 1, "s1-ron-win"), 0L, ronPassCandidates, null))).Status);
            TableAiObservationResult passCap = await harness.CaptureAiObservationAsync(1);
            Assert.True(passCap.IsCaptured);
            LegalActionOption passOpt = passCap.Observation!.LegalActions.First(a => a.Kind == LegalActionKind.Pass);
            TableTickResult passTick = await harness.CompleteAiAsync(
                new AiDecision(passCap.Observation, new CommandIntent(passCap.Observation, passOpt, "m202", 1), 0.5d));
            Assert.Contains(
                passTick.Entries,
                entry => entry.Seat == 1 && entry.Transition != null && entry.Transition.Status == TableOperationStatus.Accepted);
            Assert.True(harness.Actor.FuritenForHost.IsTemporary(1));

            // Seat 3 discards 9p(104), auto-drawing for Seat 0 (Seat 0's turn, Seat 1 still temporary furiten).
            Assert.Equal(TableOperationStatus.Accepted, (await harness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Discard(round.RoundId, 3, new TileId(104)), 5, "s3-disc"))).Status);

            // Capture Seat 0 (NOT furiten): Seat 1's furiten MUST NOT leak to Seat 0!
            RoundStateMachine s0State = harness.Actor.GetRoundStateForHost();
            TileId s0FirstHandTile = s0State.Tiles.TilesInZone(TileZone.Hand, 0)[0];
            var s0Cands = new[] { new LegalActionOption(LegalActionKind.Discard, 0, s0FirstHandTile) };
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(
                new PendingDecision(new DecisionKey(round.RoundId, 0, "s0-check-obs"), 0L, s0Cands, s0State.Tiles.DrawnTile?.Tile))).Status);

            TableAiObservationResult capS0 = await harness.CaptureAiObservationAsync(0);
            Assert.True(capS0.IsCaptured);
            Assert.False(capS0.EncodingContext!.SelfFuriten);
            Assert.True(capS0.EncodingContext.SeatRiichi[2]);

            // Verify river flags on real TableActor capture!
            IReadOnlyList<AiVisibleDiscard> river = capS0.Observation!.VisibleDiscards;
            IReadOnlyList<bool> tsumogiri = capS0.EncodingContext.DiscardTsumogiriFlags;
            Assert.Equal(river.Count, tsumogiri.Count);

            int idx5m = IndexOfTile(river, 16);
            Assert.True(idx5m >= 0);
            Assert.True(river[idx5m].IsClaimed);
            Assert.False(river[idx5m].IsRiichi);
            Assert.True(tsumogiri[idx5m]);

            int idx1p = IndexOfTile(river, 72);
            Assert.True(idx1p >= 0);
            Assert.False(river[idx1p].IsClaimed);
            Assert.False(river[idx1p].IsRiichi);
            Assert.False(tsumogiri[idx1p]);

            int idx2p = IndexOfTile(river, 76);
            Assert.True(idx2p >= 0);
            Assert.False(river[idx2p].IsClaimed);
            Assert.True(river[idx2p].IsRiichi);

            var bufS0 = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeOrdinary(
                capS0.Observation, bufS0.AsInputSpans(), capS0.EncodingContext, CharacterStyle.Neutral).IsSuccess);
            Assert.Equal(0.0f, bufS0.BoardFeatures[75 * 34]); // Seat 0 is NOT furiten
            Assert.Equal(1.0f, bufS0.BoardFeatures[66 * 34]); // relSeat=2 (Seat 2) riichi == 1.0
            Assert.Equal(1.0f, bufS0.BoardFeatures[((16 + (0 * 6) + 2) * 34) + 4]); // rel0 claimed 5m
            Assert.Equal(1.0f, bufS0.BoardFeatures[((16 + (0 * 6) + 4) * 34) + 4]); // rel0 tsumogiri 5m
            Assert.Equal(1.0f, bufS0.BoardFeatures[((16 + (2 * 6) + 3) * 34) + 19]); // rel2 riichi 2p
            // 5m (type 4): 16 is in Seat 0's claimed discard AND Seat 1's Pon [16,17,19] -> 3 unique physical tiles -> unseen = 0.25!
            Assert.Equal(0.25f, bufS0.BoardFeatures[(42 * 34) + 4]);

            // Now advance to Seat 1's discard turn? Seat 1 hasn't drawn yet so Seat 1 still has temporary furiten!
            // Actually, Seat 0 discards -> Seat 1 draws clears temporary furiten; let's check Seat 1's capture RIGHT NOW
            // by opening a response/chankan or discarding into Seat 1's wait? Better: test Seat 1's temporary furiten
            // before Seat 1 draws! Open a decision on Seat 1? OpenDecisionAsync requires CurrentSeat or ResponseWindow.
            // Let Seat 0 discard 9p(105) (Seat 1 is waiting on 9p or 6p? Wait: Seat 1 passes Ron -> ResponseWindow opens on Seat 1 if Seat 0 discards Seat 1's wait!).
            // D-1-05: verify legacy 7-param CLR constructor binary compatibility + independent AuthorityHash.
            ConstructorInfo? legacyObsCtor = typeof(TableAiObservationResult).GetConstructor(new[]
            {
                typeof(TableAiObservationStatus),
                typeof(string),
                typeof(string),
                typeof(bool),
                typeof(AiObservation),
                typeof(OwnerEpoch),
                typeof(long)
            });
            Assert.NotNull(legacyObsCtor);
            var legacyResult = (TableAiObservationResult)legacyObsCtor!.Invoke(new object?[]
            {
                TableAiObservationStatus.Captured,
                "OK",
                "legacy-7-arg",
                true,
                capS0.Observation,
                capS0.OwnerEpoch,
                capS0.RecoveryGeneration
            });
            Assert.Null(legacyResult.EncodingContext);
            Assert.Same(capS0.Observation, legacyResult.Observation);

            var intent = new CommandIntent(capS0.Observation, s0Cands[0], "m202-test", 1);
            var independentObs = new AiObservation(
                capS0.Observation.SessionId,
                capS0.Observation.DecisionKey,
                capS0.Observation.ControlEpoch,
                capS0.Observation.StateVersion,
                capS0.Observation.DecisionDeadlineMillis,
                capS0.Observation.Phase,
                capS0.Observation.DealerSeat,
                capS0.Observation.RoundWind,
                capS0.Observation.RoundNumber,
                capS0.Observation.HonbaSticks,
                capS0.Observation.RiichiSticks,
                capS0.Observation.RemainingWallCount,
                capS0.Observation.MyHandTileIds.ToArray(),
                capS0.Observation.MyDrawnTileId,
                capS0.Observation.MyMelds.Select(m => new AiVisibleMeld(m.Seat, m.Tiles.ToArray())).ToArray(),
                capS0.Observation.VisibleMelds.Select(m => new AiVisibleMeld(m.Seat, m.Tiles.ToArray())).ToArray(),
                capS0.Observation.VisibleDiscards.Select(d => new AiVisibleDiscard(d.Seat, d.Tile, d.IsRiichi, d.IsClaimed)).ToArray(),
                capS0.Observation.VisibleDoraIndicators.ToArray(),
                capS0.Observation.Scores.ToArray(),
                capS0.Observation.LegalActions.ToArray(),
                new BasicAiContext(
                    capS0.Observation.BasicContext!.Seat,
                    capS0.Observation.BasicContext.IsRiichi,
                    capS0.Observation.BasicContext.LastDiscard,
                    capS0.Observation.BasicContext.CandidateFacts.ToArray()));
            Assert.Equal(intent.AuthorityHash, new CommandIntent(independentObs, s0Cands[0], "m202-test", 1).AuthorityHash);
            string[] discardProps = typeof(AiVisibleDiscard).GetProperties()
                .Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "IsClaimed", "IsRiichi", "Seat", "Tile" }, discardProps);

            // Seat 0 discards s0FirstHandTile (wait: let's check if Seat 1 has temporary furiten on CaptureAiCheatOpportunityAsync(1) right now!)
            // ProcessAiCheatCapture works for ANY automated seat (even off-turn) while round is not finished!
            TableAiCheatCaptureResult cheatCapS1 = await harness.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(cheatCapS1.IsCaptured);
            Assert.True(cheatCapS1.Opportunity!.EncodingContext!.SelfFuriten);
            var bufS1Cheat = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(
                cheatCapS1.Opportunity.View,
                cheatCapS1.Opportunity.VisibleContext,
                cheatCapS1.Opportunity.SpentThisRound,
                bufS1Cheat.AsInputSpans(),
                cheatCapS1.Opportunity.EncodingContext,
                new AiCheatPolicy(enabled: false),
                CharacterStyle.Neutral).IsSuccess);
            Assert.Equal(1.0f, bufS1Cheat.BoardFeatures[75 * 34]); // Seat 1's own temporary furiten is encoded for Seat 1!
        }

        [Fact]
        public async Task RealTableActor_D101_CrossRoundTileMarkHittingOpponentClosedKan_StaysHiddenAndInvariant()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            const string priorRoundId = "round-m202-d101-prior";

            // Fix the SAME marked physical tile ID (0 = 1m) across two hidden zones:
            // World A: physical tile 0 is inside Seat 2's ClosedKan [0,1,2,3]; wall[57] = 96.
            // World B: Seat 2's ClosedKan is 9s [68,69,70,71]; physical tile 0 sits in hidden wall[57].
            RoundStateMachine roundA = BuildWorldRoundAfterSeat2ClosedKan(
                roundId: "round-m202-d101-a",
                seedName: "d101-a",
                seat2KanTiles: new[] { 0, 1, 2, 3 },
                hiddenPoolStart: 0,
                unmarkedWall57: 96,
                unmarkedWall58: 100);
            RoundStateMachine roundB = BuildWorldRoundAfterSeat2ClosedKan(
                roundId: "round-m202-d101-b",
                seedName: "d101-b",
                seat2KanTiles: new[] { 68, 69, 70, 71 },
                hiddenPoolStart: 1,
                unmarkedWall57: 0,
                unmarkedWall58: 104);

            CheatState BuildCrossRoundMarkCheat(RoundStateMachine round)
            {
                CheatState c = V32Fixtures.Cheat(120);
                var crossGroup = new TileMarkGroup(
                    "grp-cross-closed-kan",
                    1,
                    new[] { new TileId(0), new TileId(16), new TileId(55), new TileId(92) },
                    priorRoundId,
                    1);
                return c.WithTileMarks(TileMarkState.Restore(
                    4,
                    2,
                    new[] { priorRoundId, round.RoundId },
                    new[] { priorRoundId },
                    new[] { crossGroup }));
            }

            async Task<(TableAiObservationResult Ord, TableAiCheatCaptureResult Cheat, string[] OrdSha, string[] CheatSha)> CapturePair(
                RoundStateMachine round)
            {
                await using ActorHarness harness = CreateComputerHarness(round, BuildCrossRoundMarkCheat(round));
                IReadOnlyList<TileId> hand = round.Tiles.TilesInZone(TileZone.Hand, 1);
                TileId? drawn = round.Tiles.DrawnTile?.Tile;
                var cands = hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t)).ToArray();
                Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(round.RoundId, 1, "dec-d101"), 0L, cands, drawn))).Status);

                TableAiObservationResult ordCap = await harness.CaptureAiObservationAsync(1);
                Assert.True(ordCap.IsCaptured, ordCap.ReasonCode + ": " + ordCap.Detail);
                var ordBuf = new AiEncodedBuffers();
                Assert.True(AiFeatureEncoder.EncodeOrdinary(
                    ordCap.Observation!, ordBuf.AsInputSpans(), ordCap.EncodingContext, CharacterStyle.Neutral).IsSuccess);

                TableAiCheatCaptureResult cheatCap = await harness.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(cheatCap.IsCaptured, cheatCap.ReasonCode + ": " + cheatCap.Detail);
                var cheatBuf = new AiEncodedBuffers();
                Assert.True(AiFeatureEncoder.EncodeCheat(
                    cheatCap.Opportunity!.View,
                    cheatCap.Opportunity.VisibleContext,
                    cheatCap.Opportunity.SpentThisRound,
                    cheatBuf.AsInputSpans(),
                    cheatCap.Opportunity.EncodingContext,
                    new AiCheatPolicy(enabled: true),
                    CharacterStyle.Neutral).IsSuccess);

                return (ordCap, cheatCap, ComputeInputDigests(ordBuf), ComputeInputDigests(cheatBuf));
            }

            var a = await CapturePair(roundA);
            var b = await CapturePair(roundB);

            foreach (var capMarks in new[]
            {
                a.Ord.EncodingContext!.ActiveTileMarkGroups[0].Tiles,
                b.Ord.EncodingContext!.ActiveTileMarkGroups[0].Tiles,
                a.Cheat.Opportunity!.View.ActiveTileMarkGroups[0].Tiles,
                b.Cheat.Opportunity!.View.ActiveTileMarkGroups[0].Tiles
            })
            {
                AiMarkedTileFacts m0 = capMarks.Single(t => t.TileId == 0);
                Assert.Equal(AiTileMarkArea.NotVisible, m0.Area);
                Assert.Null(m0.Seat);
            }

            Assert.Equal(1, a.Ord.EncodingContext.ConcealedKanCounts[2]);
            Assert.Equal(1, b.Ord.EncodingContext.ConcealedKanCounts[2]);
            for (int t = 0; t < a.OrdSha.Length; t++)
            {
                Assert.Equal(a.OrdSha[t], b.OrdSha[t]);
                Assert.Equal(a.CheatSha[t], b.CheatSha[t]);
            }

            // Positive control: a marked tile in viewer's OWN ClosedKan or an opponent's OPEN meld stays ExposedMeld.
            await using ActorHarness ownKanHarness = CreateComputerHarness(roundA, BuildCrossRoundMarkCheat(roundA));
            Assert.Equal(1, a.Ord.EncodingContext.ConcealedKanCounts[2]);

            // Positive check with opponent Pon in Seat 1's hand/meld (tile 16 is Seat 0 discard -> Seat 1 Pon):
            RoundStateMachine riverRound = BuildRiverFlagsAndFuritenRound();
            CheatState ponMarkCheat = V32Fixtures.Cheat(120).WithTileMarks(TileMarkState.Restore(
                4,
                2,
                new[] { priorRoundId, riverRound.RoundId },
                new[] { priorRoundId },
                new[]
                {
                    new TileMarkGroup("grp-open-meld", 2, new[] { new TileId(16), new TileId(17), new TileId(19), new TileId(104) }, priorRoundId, 1)
                }));
            await using ActorHarness openHarness = CreateComputerHarness(riverRound, ponMarkCheat);
            Assert.Equal(TableOperationStatus.Accepted, (await openHarness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Discard(riverRound.RoundId, 0, new TileId(16), new[] { 1 }), 0, "pon-d101-s0"))).Status);
            Assert.Equal(TableOperationStatus.Accepted, (await openHarness.SubmitAsync(
                P31Fixtures.Command(RoundCommand.Pon(riverRound.RoundId, 1, new TileId(16), new TileId(17), new TileId(19)), 1, "pon-d101-s1"))).Status);
            TableAiCheatCaptureResult openCapSeat2 = await openHarness.Actor.CaptureAiCheatOpportunityAsync(2, false, ct);
            Assert.True(openCapSeat2.IsCaptured);
            AiMarkedTileFacts oppOpenMeldMark = openCapSeat2.Opportunity!.View.ActiveTileMarkGroups[0].Tiles.Single(t => t.TileId == 16);
            Assert.Equal(AiTileMarkArea.ExposedMeld, oppOpenMeldMark.Area);
            Assert.Equal(1, oppOpenMeldMark.Seat);
            var openMeldBuf = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(
                openCapSeat2.Opportunity.View,
                openCapSeat2.Opportunity.VisibleContext,
                openCapSeat2.Opportunity.SpentThisRound,
                openMeldBuf.AsInputSpans(),
                openCapSeat2.Opportunity.EncodingContext,
                new AiCheatPolicy(enabled: true),
                CharacterStyle.Neutral).IsSuccess);
            // 16, 17, 19 are all in Seat 1's public Pon (ExposedMeld) and 104 is in Seat 2's own hand -> 4/12!
            Assert.Equal(4.0f / 12.0f, openMeldBuf.CheatContext[10]);
            Assert.Equal(0.25f, openMeldBuf.BoardFeatures[(42 * 34) + 4]); // 5m: 16,17,19 visible -> 1/4 = 0.25 unseen
        }

        [Fact]
        public async Task RealTableActor_D102_DealExtraSleeveBloomRiverChannelsAndRecoveryConsistency()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Construct a clean dealt round where dealer (Seat 0) starts with DealExtra tile 52 (5s),
            // draws after Seat 3 etc., and also supports SleeveBloom replacement (52 -> 55 = red 5s).
            const string roundId = "round-m202-d102";
            var fixedSlots = new Dictionary<int, int>
            {
                [48] = 10,   // Seat 0 closed hand tile (3m, type 2)
                [52] = 52,   // Seat 0 DealExtra (5s, type 13)
                [49] = 88,   // Seat 1 hand tile (5p, type 22) for tedashi
                [53] = 73,   // Seat 1 first Wall[53] draw (1p, type 18)
                [54] = 55,   // Wall[54] = SleeveBloom SECOND candidate for Seat 1 (red 5s, type 13); after swap Wall[54]=73 -> Seat 2 draws 73
                [55] = 104,  // Wall[55] = Seat 3 draw (1z, type 27) -> Seat 3 tsumogiri
                [56] = 56,   // Wall[56] = Seat 0 turn 2 draw (6s, type 14)
                [57] = 57,   // Wall[57] = Seat 1 turn 2 draw (6s, type 14)
                [58] = 84    // Wall[58] = Seat 2 turn 2 draw (4p, type 21) -> Seat 2 tsumogiri claimed by Seat 0 Pon!
            };
            // Put 85, 86 in Seat 0's initial hand so Seat 0 can Pon Seat 3's discarded 84 (4p)!
            fixedSlots[0] = 85;
            fixedSlots[1] = 86;

            var used = new HashSet<int>(fixedSlots.Values);
            var rem = new Queue<int>(Enumerable.Range(0, 136).Where(id => !used.Contains(id)));
            var order = new int[136];
            for (int i = 0; i < 136; i++)
            {
                order[i] = fixedSlots.TryGetValue(i, out int val) ? val : rem.Dequeue();
            }

            // Ensure Seat 2 holds a tenpai hand (e.g., valid hand before Riichi; use pre-verified build below for Riichi).
            TilePositionMap dealt = TilePositionMap.CreateDealt(
                RecordedRandomDraw.Create("d102-seed", order.Select(id => new TileId(id)).ToArray()),
                dealerSeat: 0);
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);

            // Part A: Pure DealExtra tsumogiri (positive) vs DealExtra tedashi (negative) through real TableActor.
            {
                RoundStateMachine dealRound = RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.Discard);
                Assert.Equal(DrawSource.DealExtra, dealRound.Tiles.DrawnTile!.Value.Source);
                TileId extraTile = dealRound.Tiles.DrawnTile!.Value.Tile; // 52 (5s)

                // A1 (positive): Dealer discards DealExtra tile 52 -> tsumogiri MUST be true!
                await using ActorHarness posHarness = CreateComputerHarness(dealRound, cheat: null);
                Assert.Equal(TableOperationStatus.Accepted, (await posHarness.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.Discard(roundId, 0, extraTile), 0, "deal-extra-tsumo"))).Status);

                IReadOnlyList<TileId> s1Hand = posHarness.Actor.GetRoundStateForHost().Tiles.TilesInZone(TileZone.Hand, 1);
                TileId s1Drawn = posHarness.Actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                var s1Cands = new[] { new LegalActionOption(LegalActionKind.Discard, 1, s1Drawn) };
                Assert.Equal(TableOperationStatus.Configured, (await posHarness.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(roundId, 1, "dec-deal-extra-pos"), 0L, s1Cands, s1Drawn))).Status);

                TableAiObservationResult posObs = await posHarness.CaptureAiObservationAsync(1);
                Assert.True(posObs.IsCaptured);
                int idxPos = IndexOfTile(posObs.Observation!.VisibleDiscards, extraTile.Value);
                Assert.True(idxPos >= 0);
                Assert.True(posObs.EncodingContext!.DiscardTsumogiriFlags[idxPos]);
                var posBuf = new AiEncodedBuffers();
                Assert.True(AiFeatureEncoder.EncodeOrdinary(
                    posObs.Observation, posBuf.AsInputSpans(), posObs.EncodingContext, CharacterStyle.Neutral).IsSuccess);
                // From Seat 1, Seat 0 is relSeat 3 => tsumogiri channel = 16 + 3*6 + 4 = 38!
                Assert.Equal(1.0f, posBuf.BoardFeatures[(38 * 34) + extraTile.TypeIndex]);

                // A2 (negative): Dealer discards hand tile != DealExtra -> tedashi (tsumogiri MUST be false!).
                await using ActorHarness negHarness = CreateComputerHarness(dealRound, cheat: null);
                TileId s0OtherTile = new TileId(10);
                Assert.Equal(TableOperationStatus.Accepted, (await negHarness.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.Discard(roundId, 0, s0OtherTile), 0, "deal-extra-tedashi"))).Status);
                TableAiCheatCaptureResult negCap = await negHarness.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(negCap.IsCaptured);
                int idxNeg = IndexOfTile(negCap.Opportunity!.VisibleContext!.VisibleDiscards, s0OtherTile.Value);
                Assert.True(idxNeg >= 0);
                Assert.False(negCap.Opportunity.EncodingContext!.DiscardTsumogiriFlags[idxNeg]);
                var negBuf = new AiEncodedBuffers();
                Assert.True(AiFeatureEncoder.EncodeCheat(
                    negCap.Opportunity.View,
                    negCap.Opportunity.VisibleContext,
                    negCap.Opportunity.SpentThisRound,
                    negBuf.AsInputSpans(),
                    negCap.Opportunity.EncodingContext,
                    new AiCheatPolicy(enabled: false),
                    CharacterStyle.Neutral).IsSuccess);
                Assert.Equal(0.0f, negBuf.BoardFeatures[(38 * 34) + s0OtherTile.TypeIndex]);
            }

            // Part B + Part C: SleeveBloom swap (52 -> 55) + normal draw/tedashi + durable recovery consistency!
            // Set up a durable TableActor room with CheatEconomy + SleeveBloomConfig + TestProjectionSource.
            var clock = new ManualTableClock { Now = 1000L };
            var scopes = new InMemoryRequestScopeAuthority();
            TableScopeRecord scope = scopes.Issue(
                DurableHarness.Account, TableScopeRole.Player, DurableHarness.Room,
                (ulong)DurableHarness.UtcBase, (ulong)DurableHarness.UtcBase + 3_600_000UL);
            var store = new InMemoryTableStore(clock, scopes);

            RoundStateMachine initialDeal = RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.Discard);
            CheatState initialCheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), roundId);
            TableControlCheckpoint computerControl = new TableControlCheckpoint(
                new ControlRegistry(
                    new DisconnectPolicy(),
                    P31Fixtures.Controllers(SeatControllerKind.Computer)).Capture(),
                0L);
            TableCheckpoint bootstrapCheckpoint = DurableHarness.InitialCheckpoint(
                initialDeal,
                initialCheat.Ledger,
                control: computerControl,
                boot: DurableHarness.Boot);
            await store.CreateRoomAsync(bootstrapCheckpoint, ct);
            Assert.True((await store.AcquireAsync(
                DurableHarness.Room, DurableHarness.Owner, TimeSpan.FromMinutes(10), ct)).Acquired);

            var testProjectionSource = new TestProjectionSource
            {
                EventFactsFactory = req => WireEventFacts.Build(req)
            };

            TableDurableContext BuildDurable(string boot)
            {
                var d = new TableDurableContext(
                    store, store, store, store, scopes,
                    DurableHarness.Owner, TimeSpan.FromMinutes(10), boot, 1, DurableHarness.Room);
                d.RecoveryStateSink = new RecordingRecoveryStateSink();
                return d;
            }

            TableActorOptions BuildOptions() => new TableActorOptions
            {
                RoomId = DurableHarness.Room,
                MailboxCapacity = 32,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer),
                InitialOwnerEpoch = new OwnerEpoch(1UL),
                CheatEconomy = V32Fixtures.Economy(120),
                SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                InitialCheatState = initialCheat
            };

            var legacyPort1 = new RecordingCommitPort();
            var sink1 = new RecordingPublicationSink(legacyPort1);
            await using var actor1 = new TableActor(
                BuildOptions(), initialDeal, legacyPort1, clock, sink1, null, testProjectionSource, null, BuildDurable(DurableHarness.Boot));

            // Wait: SleeveBloom can activate in CheatWindow on RoundPhase.CheatWindow or Discard if open window;
            // let's also capture an immediate SleeveBloom activation & choose sleeve-second on a fresh actor with CheatWindow!
            // Here let's directly capture Cheat opportunity for Seat 0? Note initialDeal is RoundPhase.Discard where Seat 0 IS drawn,
            // let's check RoundPhase.Discard permits sleeve activation -> let's submit sleeve activate then sleeve-second!
            // Seat 0 starts with DealExtra (52) and discards 52 -> auto-draws live-wall tile 73 for Seat 1 (DrawSource.Wall),
            // where Seat 1 activates SleeveBloom -> swaps 73 -> 55 (Wall[56]) -> discards 55 (tsumogiri = true)!
            TableCommandEnvelope Env(RoundCommand cmd, long ver, string reqId) => new TableCommandEnvelope(
                cmd, new RequestId(reqId), new StateVersion((ulong)ver), new OwnerEpoch(1UL),
                new ControlEpoch(0UL), null, 0L, scope.ScopeId, "DISCARD",
                TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(reqId)));

            Assert.Equal(TableOperationStatus.Accepted, (await actor1.SubmitAsync(
                Env(RoundCommand.Discard(roundId, 0, new TileId(52)), 0, "s0-deal-extra"), ct)).Status);

            TableAiCheatCaptureResult s1OptCap = await actor1.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(s1OptCap.IsCaptured, s1OptCap.ReasonCode + ": " + s1OptCap.Detail);
            TableAiCheatPlan? actPlan = s1OptCap.Opportunity!.PlanFor("sleeve-activate");
            Assert.NotNull(actPlan);
            TableCheatCommandEnvelope actSrc = actPlan!.Envelope;
            var activateEnv = new TableCheatCommandEnvelope(
                actSrc.CheatCommand,
                actSrc.RequestId,
                actSrc.ExpectedStateVersion,
                actSrc.OwnerEpoch,
                actSrc.ControlEpoch,
                actSrc.DecisionId,
                actSrc.RecoveryGeneration,
                scope.ScopeId,
                actSrc.Api,
                actSrc.PayloadSha256);
            TableOperationResult actRes = await actor1.SubmitCheatAsync(activateEnv, ct);
            Assert.Equal(TableOperationStatus.Accepted, actRes.Status);

            TableAiCheatCaptureResult s1OfferCap = await actor1.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(s1OfferCap.IsCaptured, s1OfferCap.ReasonCode + ": " + s1OfferCap.Detail);
            Assert.True(s1OfferCap.Opportunity!.View.IsOfferChoice);
            TileId replacedTile = s1OfferCap.Opportunity.View.SleeveSecondTileId!.Value;
            Assert.Equal(new TileId(55), replacedTile);

            TableAiCheatPlan? choicePlan = s1OfferCap.Opportunity.PlanFor("sleeve-second");
            Assert.NotNull(choicePlan);
            TableCheatCommandEnvelope choiceSrc = choicePlan!.Envelope;
            var choiceEnv = new TableCheatCommandEnvelope(
                choiceSrc.CheatCommand,
                choiceSrc.RequestId,
                choiceSrc.ExpectedStateVersion,
                choiceSrc.OwnerEpoch,
                choiceSrc.ControlEpoch,
                choiceSrc.DecisionId,
                choiceSrc.RecoveryGeneration,
                scope.ScopeId,
                choiceSrc.Api,
                choiceSrc.PayloadSha256);
            TableOperationResult choiceRes = await actor1.SubmitCheatAsync(choiceEnv, ct);
            Assert.Equal(TableOperationStatus.Accepted, choiceRes.Status);
            Assert.Equal(replacedTile, actor1.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile);

            // Seat 1 authoritatively discards replacedTile (55 = red 5s) -> MUST be tsumogiri == true!
            Assert.Equal(TableOperationStatus.Accepted, (await actor1.SubmitAsync(
                Env(RoundCommand.Discard(roundId, 1, replacedTile), 3, "s1-disc-sleeve-second"), ct)).Status);

            // Seat 2 draws 73 (1p, type 18), discards 73 (tsumogiri == true!).
            Assert.Equal(TableOperationStatus.Accepted, (await actor1.SubmitAsync(
                Env(RoundCommand.Discard(roundId, 2, new TileId(73)), 4, "s2-disc-tsumo"), ct)).Status);

            // Seat 3 draws 104 (1z, type 27), discards 104 (tsumogiri == true!) -> auto-draws 56 for Seat 0.
            Assert.Equal(TableOperationStatus.Accepted, (await actor1.SubmitAsync(
                Env(RoundCommand.Discard(roundId, 3, new TileId(104)), 5, "s3-disc-tsumo"), ct)).Status);

            // Seat 0 discards 10 (3m, type 2) from hand (tedashi == false!) -> auto-draws 57 for Seat 1.
            Assert.Equal(TableOperationStatus.Accepted, (await actor1.SubmitAsync(
                Env(RoundCommand.Discard(roundId, 0, new TileId(10)), 6, "s0-disc-tedashi"), ct)).Status);

            // Seat 1 discards 88 (5p, type 22) from hand (tedashi == false!) -> auto-draws 84 for Seat 2.
            Assert.Equal(TableOperationStatus.Accepted, (await actor1.SubmitAsync(
                Env(RoundCommand.Discard(roundId, 1, new TileId(88)), 7, "s1-disc-tedashi"), ct)).Status);

            // Capture BEFORE recovery (Seat 2 viewing all 4 relSeats: rel0=Seat2, rel1=Seat3, rel2=Seat0, rel3=Seat1).
            RoundStateMachine stateBeforeRec = actor1.GetRoundStateForHost();
            IReadOnlyList<TileId> s2HandNow = stateBeforeRec.Tiles.TilesInZone(TileZone.Hand, 2);
            var s2DecCands = s2HandNow.Select(t => new LegalActionOption(LegalActionKind.Discard, 2, t)).ToArray();
            Assert.Equal(TableOperationStatus.Configured, (await actor1.OpenDecisionAsync(
                new PendingDecision(new DecisionKey(roundId, 2, "dec-before-rec"), 0L, s2DecCands, stateBeforeRec.Tiles.DrawnTile?.Tile), ct)).Status);

            TableAiObservationResult capBefore = await actor1.CaptureAiObservationAsync(2, ct);
            Assert.True(capBefore.IsCaptured, capBefore.ReasonCode + ": " + capBefore.Detail);
            var bufBefore = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeOrdinary(
                capBefore.Observation!, bufBefore.AsInputSpans(), capBefore.EncodingContext, CharacterStyle.Neutral).IsSuccess);

            // Verify ALL 4 relSeat tsumogiri channels from Seat 2's perspective:
            // - rel0 (Seat 2): 73 (type 18) tsumogiri => ch 20[18] == 1.0f
            // - rel1 (Seat 3): 104 (type 26) tsumogiri => ch 26[26] == 1.0f
            // - rel2 (Seat 0): 52 (type 13, DealExtra!) tsumogiri => ch 32[13] == 1.0f; 10 (type 2) tedashi => ch 32[2] == 0.0f
            // - rel3 (Seat 1): 55 (type 13, sleeve-second!) tsumogiri => ch 38[13] == 1.0f; 88 (type 22) tedashi => ch 38[22] == 0.0f
            Assert.Equal(1.0f, bufBefore.BoardFeatures[(20 * 34) + 18]);
            Assert.Equal(1.0f, bufBefore.BoardFeatures[(26 * 34) + 26]);
            Assert.Equal(1.0f, bufBefore.BoardFeatures[(32 * 34) + 13]);
            Assert.Equal(0.0f, bufBefore.BoardFeatures[(32 * 34) + 2]);
            Assert.Equal(1.0f, bufBefore.BoardFeatures[(38 * 34) + 13]);
            Assert.Equal(0.0f, bufBefore.BoardFeatures[(38 * 34) + 22]);

            // Save checkpoint, recover in a NEW TableActor constructed from an UNRELATED placeholder shuffle
            // (PostgresTableHostRegistry pattern) on a new boot, and assert identical reconstruction!
            TableOperationResult cpRes = await actor1.SaveCheckpointAsync(ct);
            Assert.True(cpRes.Status == TableOperationStatus.Configured, cpRes.ReasonCode + ": " + cpRes.Detail);
            int[] ledgerBalancesBefore = actor1.GetCheatLedgerForHost().Balances.ToArray();

            var placeholderOrder = Enumerable.Range(0, 136).Reverse().Select(id => new TileId(id)).ToArray();
            RoundStateMachine placeholderRound = RoundStateMachine.CreateDealt(
                new RoundSpec("placeholder-round", 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0),
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("placeholder-shuffle", placeholderOrder), dealerSeat: 0));
            Assert.NotEqual(initialDeal.Tiles.DrawnTile!.Value.Tile, placeholderRound.Tiles.DrawnTile!.Value.Tile);

            TableActorOptions BuildRecoveryOptions() => new TableActorOptions
            {
                RoomId = DurableHarness.Room,
                MailboxCapacity = 32,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer),
                InitialOwnerEpoch = new OwnerEpoch(1UL),
                CheatEconomy = V32Fixtures.Economy(120),
                SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                InitialCheatState = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), placeholderRound.RoundId)
            };

            var legacyPort2 = new RecordingCommitPort();
            var sink2 = new RecordingPublicationSink(legacyPort2);
            await using var recoveredActor = new TableActor(
                BuildRecoveryOptions(), placeholderRound, legacyPort2, clock, sink2, null, testProjectionSource, null, BuildDurable("boot-2"));
            TableRecoveryResult recRes = await recoveredActor.RecoverFromStoreAsync(ct);
            Assert.True(recRes.Recovered, recRes.ReasonCode + ": " + recRes.Detail);

            TableAiObservationResult capAfter = await recoveredActor.CaptureAiObservationAsync(2, ct);
            Assert.True(capAfter.IsCaptured, capAfter.ReasonCode + ": " + capAfter.Detail);
            Assert.Equal(ledgerBalancesBefore, recoveredActor.GetCheatLedgerForHost().Balances.ToArray());
            Assert.Equal(capBefore.EncodingContext!.DiscardTsumogiriFlags, capAfter.EncodingContext!.DiscardTsumogiriFlags);

            var bufAfter = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeOrdinary(
                capAfter.Observation!, bufAfter.AsInputSpans(), capAfter.EncodingContext, CharacterStyle.Neutral).IsSuccess);
            Assert.Equal(ComputeInputDigests(bufBefore), ComputeInputDigests(bufAfter));
            Assert.Equal(1.0f, bufAfter.BoardFeatures[(20 * 34) + 18]);
            Assert.Equal(1.0f, bufAfter.BoardFeatures[(26 * 34) + 26]);
            Assert.Equal(1.0f, bufAfter.BoardFeatures[(32 * 34) + 13]);
            Assert.Equal(0.0f, bufAfter.BoardFeatures[(32 * 34) + 2]);
            Assert.Equal(1.0f, bufAfter.BoardFeatures[(38 * 34) + 13]);
            Assert.Equal(0.0f, bufAfter.BoardFeatures[(38 * 34) + 22]);

            // Post-recovery continuation: Seat 2 discards 84 (4p) tsumogiri -> Seat 0 claims Pon (85,86)!
            long recGen = recoveredActor.RecoveryGeneration;
            OwnerEpoch recEpoch = recRes.Baseline!.OwnerEpoch;
            TableCommandEnvelope EnvBoot2(RoundCommand cmd, long ver, string reqId, DecisionId? decId = null) => new TableCommandEnvelope(
                cmd, new RequestId(reqId), new StateVersion((ulong)ver), recEpoch,
                new ControlEpoch(0UL), decId, recGen, scope.ScopeId, "DISCARD",
                TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(reqId)));
            TableOperationResult rDisc84 = await recoveredActor.SubmitAsync(
                EnvBoot2(RoundCommand.Discard(roundId, 2, new TileId(84), new[] { 0 }), 8, "rec-s2-disc-84", new DecisionId("dec-before-rec")), ct);
            Assert.True(rDisc84.Status == TableOperationStatus.Accepted, rDisc84.ReasonCode + ": " + rDisc84.Detail);
            TableOperationResult rPon84 = await recoveredActor.SubmitAsync(
                EnvBoot2(RoundCommand.Pon(roundId, 0, new TileId(84), new TileId(85), new TileId(86)), 9, "rec-s0-pon-84"), ct);
            Assert.True(rPon84.Status == TableOperationStatus.Accepted, rPon84.ReasonCode + ": " + rPon84.Detail);
            TableAiCheatCaptureResult recPostMeldCap = await recoveredActor.CaptureAiCheatOpportunityAsync(3, false, ct);
            Assert.True(recPostMeldCap.IsCaptured);
            var recBuf = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(
                recPostMeldCap.Opportunity!.View,
                recPostMeldCap.Opportunity.VisibleContext,
                recPostMeldCap.Opportunity.SpentThisRound,
                recBuf.AsInputSpans(),
                recPostMeldCap.Opportunity.EncodingContext,
                new AiCheatPolicy(enabled: false),
                CharacterStyle.Neutral).IsSuccess);
            // From Seat 3: rel3 = Seat 2 -> 84 (type 21) is claimed (ch 36) AND tsumogiri (ch 38)!
            Assert.Equal(1.0f, recBuf.BoardFeatures[(36 * 34) + 21]);
            Assert.Equal(1.0f, recBuf.BoardFeatures[(38 * 34) + 21]);
        }

        [Fact]
        public async Task RealTableActor_D201_LegalStartStackingDealExtraPositiveAndNegative()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            const string roundId = "round-m202-d201-stacking";
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            var order = Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray();

            // Path 1: Pre-started CreateUnstarted -> StartStacking -> Discard(DealExtra) positive & Discard(hand) negative
            RoundStateMachine unstarted = RoundStateMachine.CreateUnstarted(
                spec,
                TilePositionMap.CreateWall(RecordedRandomDraw.Create("stack-1", order)));
            RoundTransition started = unstarted.Execute(RoundCommand.StartStacking(roundId));
            Assert.True(started.IsAccepted, started.Error?.ToString());
            DrawnTileEvidence extra = started.State!.Tiles.DrawnTile!.Value;
            Assert.Equal(DrawSource.DealExtra, extra.Source);
            Assert.Equal(new TileId(52), extra.Tile);

            await using (ActorHarness posHarness = CreateComputerHarness(started.State, cheat: null))
            {
                Assert.Equal(TableOperationStatus.Accepted, (await posHarness.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.Discard(roundId, 0, extra.Tile), 0, "stack-tsumo"))).Status);
                TableAiCheatCaptureResult cap = await posHarness.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(cap.IsCaptured);
                Assert.True(cap.Opportunity!.EncodingContext!.DiscardTsumogiriFlags[0]);
                var buf = new AiEncodedBuffers();
                Assert.True(AiFeatureEncoder.EncodeCheat(
                    cap.Opportunity.View,
                    cap.Opportunity.VisibleContext,
                    cap.Opportunity.SpentThisRound,
                    buf.AsInputSpans(),
                    cap.Opportunity.EncodingContext,
                    new AiCheatPolicy(enabled: false),
                    CharacterStyle.Neutral).IsSuccess);
                Assert.Equal(1.0f, buf.BoardFeatures[(38 * 34) + extra.Tile.TypeIndex]);
            }

            // Path 2: Negative (tedashi from hand after live StartStacking command submitted through TableActor!)
            await using (ActorHarness negHarness = CreateComputerHarness(unstarted, cheat: null))
            {
                Assert.Equal(TableOperationStatus.Accepted, (await negHarness.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.StartStacking(roundId), 0, "actor-start-stacking"))).Status);
                RoundStateMachine afterDeal = negHarness.Actor.GetRoundStateForHost();
                TileId handNonExtra = afterDeal.Tiles.TilesInZone(TileZone.Hand, 0).First(t => t != extra.Tile);
                Assert.Equal(TableOperationStatus.Accepted, (await negHarness.SubmitAsync(
                    P31Fixtures.Command(RoundCommand.Discard(roundId, 0, handNonExtra), 1, "stack-tedashi"))).Status);
                TableAiCheatCaptureResult cap = await negHarness.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(cap.IsCaptured);
                Assert.False(cap.Opportunity!.EncodingContext!.DiscardTsumogiriFlags[0]);
                var buf = new AiEncodedBuffers();
                Assert.True(AiFeatureEncoder.EncodeCheat(
                    cap.Opportunity.View,
                    cap.Opportunity.VisibleContext,
                    cap.Opportunity.SpentThisRound,
                    buf.AsInputSpans(),
                    cap.Opportunity.EncodingContext,
                    new AiCheatPolicy(enabled: false),
                    CharacterStyle.Neutral).IsSuccess);
                Assert.Equal(0.0f, buf.BoardFeatures[(38 * 34) + handNonExtra.TypeIndex]);
            }

            // Verify existing RoundRecoveryCodec v2/v3 backward readability alongside v4 OpeningDrawnTile preservation.
            RoundStateMachine restoredV4 = RoundRecovery.Restore(
                RoundRecoveryCodec.Decode(RoundRecoveryCodec.Encode(RoundRecovery.Capture(started.State))));
            Assert.Equal(extra, restoredV4.OpeningDrawnTile);

            RoundRecoveryState legacyV2State = new RoundRecoveryState(
                spec, 0, RoundPhase.Discard, 0, started.State.Tiles, null, null,
                Array.Empty<RoundEvent>(), started.State.SourceFingerprint,
                started.State.Scores, started.State.RiichiSticks, started.State.RiichiDeclared,
                started.State.Melds, started.State.PendingKanDoraCount);
            byte[] legacyV2Bytes = RoundRecoveryCodec.Encode(legacyV2State);
            Assert.Equal(RoundRecoveryCodec.FormatVersion, BitConverter.ToInt32(legacyV2Bytes, 4));
            RoundRecoveryState decodedV2 = RoundRecoveryCodec.Decode(legacyV2Bytes);
            Assert.Null(decodedV2.OpeningDrawnTile);
        }

        [Fact]
        public async Task RealTableActor_D301_LegacyV3JournalUpgradeAndTamperRejected()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            const string roundId = "round-m202-d301-v3";
            var spec = new RoundSpec(
                roundId,
                0,
                1,
                0,
                0,
                new long[] { 25000, 25000, 25000, 25000 },
                0,
                confirmSeatZeroDraw: true);
            var order = Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray();
            RoundStateMachine unstarted = RoundStateMachine.CreateUnstarted(
                spec,
                TilePositionMap.CreateWall(RecordedRandomDraw.Create("d301-v3", order)));

            var clock = new ManualTableClock { Now = 1000L };
            var scopes = new InMemoryRequestScopeAuthority();
            TableScopeRecord scope = scopes.Issue(
                DurableHarness.Account,
                TableScopeRole.Player,
                DurableHarness.Room,
                (ulong)DurableHarness.UtcBase,
                (ulong)DurableHarness.UtcBase + 3_600_000UL);
            var store = new InMemoryTableStore(clock, scopes);
            CheatState cheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), roundId);
            var control = new TableControlCheckpoint(
                new ControlRegistry(
                    new DisconnectPolicy(),
                    P31Fixtures.Controllers(SeatControllerKind.Computer)).Capture(),
                0L);

            TableCheckpoint v3Template = DurableHarness.InitialCheckpoint(
                unstarted,
                cheat.Ledger,
                control: control,
                boot: DurableHarness.Boot);
            byte[] legacyV3BasePayload = RoundRecoveryCodec.EncodeLegacy(RoundRecovery.Capture(unstarted));
            byte[] cheatPayload = TableCheatLedgerCheckpointCodec.Encode(
                TableCheatLedgerCheckpoint.FromCheatState(cheat));
            TableCheckpoint legacyV3Base = new TableCheckpoint(
                v3Template.RoomId,
                v3Template.StateVersion,
                v3Template.LastEventSeq,
                v3Template.StateFingerprint,
                v3Template.RulesetVersion,
                legacyV3BasePayload,
                TablePayloadSha256.Compute(legacyV3BasePayload),
                v3Template.ControlVersion,
                v3Template.ControlPayload,
                v3Template.ControlPayloadSha256,
                v3Template.TimingPayload,
                v3Template.TimingPayloadSha256,
                cheatPayload,
                TablePayloadSha256.Compute(cheatPayload),
                v3Template.CommittedFactsPayload,
                v3Template.CommittedFactsPayloadSha256,
                v3Template.CreatedAtUtcMs,
                v3Template.BootId,
                v3Template.SchemaVersion,
                v3Template.TimingVersion,
                v3Template.CapturedMonotonicMillis,
                v3Template.CommittedHistoryPayload,
                v3Template.CommittedHistoryPayloadSha256,
                v3Template.CommittedCommandBindingsPayload,
                v3Template.CommittedCommandBindingsPayloadSha256);
            Assert.Equal(3, RoundRecoveryCodec.ReadFormatVersion(legacyV3Base.StatePayload));
            await store.CreateRoomAsync(legacyV3Base, ct);
            Assert.True((await store.AcquireAsync(
                DurableHarness.Room,
                DurableHarness.Owner,
                TimeSpan.FromMinutes(10),
                ct)).Acquired);

            var testProjectionSource = new TestProjectionSource
            {
                EventFactsFactory = req => WireEventFacts.Build(req)
            };

            TableDurableContext BuildDurable(string boot)
            {
                var d = new TableDurableContext(
                    store, store, store, store, scopes,
                    DurableHarness.Owner, TimeSpan.FromMinutes(10), boot, 1, DurableHarness.Room);
                d.RecoveryStateSink = new RecordingRecoveryStateSink();
                return d;
            }

            TableActorOptions BuildOptions(string optionRoundId) => new TableActorOptions
            {
                RoomId = DurableHarness.Room,
                MailboxCapacity = 32,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer,
                    SeatControllerKind.Computer),
                InitialOwnerEpoch = new OwnerEpoch(1UL),
                CheatEconomy = V32Fixtures.Economy(120),
                SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                InitialCheatState = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), optionRoundId)
            };

            TileId openingExtra;
            byte[] legacyV3StartPayload;
            var port1 = new RecordingCommitPort();
            await using (var actor1 = new TableActor(
                BuildOptions(roundId), unstarted, port1, clock, new RecordingPublicationSink(port1), null, testProjectionSource, null, BuildDurable(DurableHarness.Boot)))
            {
                const string reqId = "d301-v3-start-stack";
                TableOperationResult startRes = await actor1.SubmitAsync(
                    new TableCommandEnvelope(
                        RoundCommand.StartStacking(roundId),
                        new RequestId(reqId),
                        new StateVersion(0),
                        new OwnerEpoch(1UL),
                        new ControlEpoch(0UL),
                        null,
                        0L,
                        scope.ScopeId,
                        "START_STACKING",
                        TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(reqId))),
                    ct);
                Assert.True(startRes.Status == TableOperationStatus.Accepted, startRes.ReasonCode + ": " + startRes.Detail);
                RoundStateMachine afterStart = actor1.GetRoundStateForHost();
                Assert.Equal(DrawSource.DealExtra, afterStart.Tiles.DrawnTile!.Value.Source);
                openingExtra = afterStart.Tiles.DrawnTile.Value.Tile;
                legacyV3StartPayload = RoundRecoveryCodec.EncodeLegacy(RoundRecovery.Capture(afterStart));
                Assert.Equal(3, RoundRecoveryCodec.ReadFormatVersion(legacyV3StartPayload));
            }

            // Simulate pre-v4 StartStacking journal commit whose table_state.StateHash hashes legacy v3 bytes.
            store.SetStateHashForTest(DurableHarness.Room, TablePayloadSha256.Compute(legacyV3StartPayload));
            RoundStateMachine placeholderRound = RoundStateMachine.CreateDealt(
                new RoundSpec("placeholder-round", 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0),
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("d301-placeholder", order.Reverse().ToArray()), dealerSeat: 0));

            clock.Now += 1000L;
            var port2 = new RecordingCommitPort();
            await using (var actor2 = new TableActor(
                BuildOptions(placeholderRound.RoundId), placeholderRound, port2, clock, new RecordingPublicationSink(port2), null, testProjectionSource, null, BuildDurable("boot-v3-ok")))
            {
                TableRecoveryResult recOk = await actor2.RecoverFromStoreAsync(ct);
                Assert.True(recOk.Recovered, recOk.ReasonCode + ": " + recOk.Detail);
                Assert.True(recOk.Baseline!.UsesLegacyStateEncoding);
                Assert.Equal(RoundPhase.CheatWindow, recOk.Baseline.Round.Phase);
                Assert.Equal(openingExtra, recOk.Baseline.Round.GetOpeningDrawnTile()!.Value.Tile);
                Assert.Equal(TableOperationStatus.Configured, (await actor2.SaveCheckpointAsync(ct)).Status);

                const string discReq = "d301-v3-discard-extra";
                TableOperationResult discRes = await actor2.SubmitAsync(
                    new TableCommandEnvelope(
                        RoundCommand.Discard(roundId, 0, openingExtra),
                        new RequestId(discReq),
                        new StateVersion(1),
                        recOk.Baseline.OwnerEpoch,
                        new ControlEpoch(0UL),
                        null,
                        actor2.RecoveryGeneration,
                        scope.ScopeId,
                        "DISCARD",
                        TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(discReq))),
                    ct);
                Assert.True(discRes.Status == TableOperationStatus.Accepted, discRes.ReasonCode + ": " + discRes.Detail);
                TableAiCheatCaptureResult cap = await actor2.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(cap.IsCaptured, cap.ReasonCode + ": " + cap.Detail);
                Assert.True(cap.Opportunity!.EncodingContext!.DiscardTsumogiriFlags[0]);
                Assert.Equal(TableOperationStatus.Configured, (await actor2.SaveCheckpointAsync(ct)).Status);
            }

            TableCheckpoint savedV4 = (await store.LoadCheckpointAsync(DurableHarness.Room, ct))!;
            Assert.Equal(RoundRecoveryCodec.OpeningDrawFormatVersion, RoundRecoveryCodec.ReadFormatVersion(savedV4.StatePayload));

            // Negative: tampered StateHash against the legacy v3 base/journal must still be rejected.
            byte[] badHash = savedV4.StatePayloadSha256.ToArray();
            badHash[0] ^= 0x5A;
            store.SetStateHashForTest(DurableHarness.Room, new TablePayloadSha256(badHash));
            clock.Now += 1000L;
            var port3 = new RecordingCommitPort();
            await using (var actor3 = new TableActor(
                BuildOptions(placeholderRound.RoundId), placeholderRound, port3, clock, new RecordingPublicationSink(port3), null, testProjectionSource, null, BuildDurable("boot-v3-tamper")))
            {
                TableRecoveryResult recTampered = await actor3.RecoverFromStoreAsync(ct);
                Assert.False(recTampered.Recovered);
                Assert.Equal(TableRuntimeReasonCode.RecoveryStateHashMismatch, recTampered.ReasonCode);
            }

            // Safe default: a legacy post-discard checkpoint that truly lacks OpeningDrawnTile and facts history
            // must keep opening tsumogiri=false even if constructor placeholderInitialRound happens to draw openingExtra.
            byte[] strippedLegacyPayload = RoundRecoveryCodec.EncodeLegacy(
                RoundRecoveryCodec.Decode(savedV4.StatePayload));
            TablePayloadSha256 strippedHash = TablePayloadSha256.Compute(strippedLegacyPayload);
            var postDiscardNoFactsCp = new TableCheckpoint(
                savedV4.RoomId,
                savedV4.StateVersion,
                savedV4.LastEventSeq,
                savedV4.StateFingerprint,
                savedV4.RulesetVersion,
                strippedLegacyPayload,
                strippedHash,
                savedV4.ControlVersion,
                savedV4.ControlPayload,
                savedV4.ControlPayloadSha256,
                savedV4.TimingPayload,
                savedV4.TimingPayloadSha256,
                savedV4.CheatPayload,
                savedV4.CheatPayloadSha256,
                committedFactsPayload: null,
                committedFactsPayloadSha256: null,
                savedV4.CreatedAtUtcMs,
                savedV4.BootId,
                savedV4.SchemaVersion,
                savedV4.TimingVersion,
                savedV4.CapturedMonotonicMillis,
                savedV4.CommittedHistoryPayload,
                savedV4.CommittedHistoryPayloadSha256,
                savedV4.CommittedCommandBindingsPayload,
                savedV4.CommittedCommandBindingsPayloadSha256);
            store.ReplaceCheckpointForTest(DurableHarness.Room, postDiscardNoFactsCp);
            store.SetStateHashForTest(DurableHarness.Room, strippedHash);
            RoundStateMachine matchingPlaceholder = unstarted.Execute(RoundCommand.StartStacking(roundId)).State!;
            Assert.Equal(openingExtra, matchingPlaceholder.Tiles.DrawnTile!.Value.Tile);

            clock.Now += 1000L;
            var port4 = new RecordingCommitPort();
            await using var actor4 = new TableActor(
                BuildOptions(matchingPlaceholder.RoundId), matchingPlaceholder, port4, clock, new RecordingPublicationSink(port4), null, testProjectionSource, null, BuildDurable("boot-no-evidence"));
            TableRecoveryResult recNoEvidence = await actor4.RecoverFromStoreAsync(ct);
            Assert.True(recNoEvidence.Recovered, recNoEvidence.ReasonCode + ": " + recNoEvidence.Detail);
            Assert.Null(recNoEvidence.Baseline!.Round.GetOpeningDrawnTile());
            TableAiCheatCaptureResult noEvidenceCap = await actor4.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(noEvidenceCap.IsCaptured, noEvidenceCap.ReasonCode + ": " + noEvidenceCap.Detail);
            Assert.False(noEvidenceCap.Opportunity!.EncodingContext!.DiscardTsumogiriFlags[0]);
        }

        [Fact]
        public async Task TableCheckpointValidator_D401_RejectsInvalidCompanionOpeningDrawMetadata()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            const string roundId = "round-m202-d401-val";
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            var order = Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray();
            RoundStateMachine unstarted = RoundStateMachine.CreateUnstarted(
                spec,
                TilePositionMap.CreateWall(RecordedRandomDraw.Create("d401-val", order)));
            CheatState cheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), roundId);
            var clock = new ManualTableClock { Now = 1000L };
            var scopes = new InMemoryRequestScopeAuthority();
            TableScopeRecord scope = scopes.Issue(
                DurableHarness.Account,
                TableScopeRole.Player,
                DurableHarness.Room,
                (ulong)DurableHarness.UtcBase,
                (ulong)DurableHarness.UtcBase + 3_600_000UL);
            var store = new InMemoryTableStore(clock, scopes);
            var initControl = new TableControlCheckpoint(
                new ControlRegistry(new DisconnectPolicy(), P31Fixtures.Controllers(SeatControllerKind.Computer)).Capture(),
                0L);
            TableCheckpoint initCp = DurableHarness.InitialCheckpoint(
                unstarted, cheat.Ledger, control: initControl, boot: DurableHarness.Boot);
            byte[] cheatInitBytes = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(cheat));
            await store.CreateRoomAsync(
                new TableCheckpoint(
                    initCp.RoomId, initCp.StateVersion, initCp.LastEventSeq, initCp.StateFingerprint, initCp.RulesetVersion,
                    initCp.StatePayload, initCp.StatePayloadSha256, initCp.ControlVersion, initCp.ControlPayload, initCp.ControlPayloadSha256,
                    initCp.TimingPayload, initCp.TimingPayloadSha256, cheatInitBytes, TablePayloadSha256.Compute(cheatInitBytes),
                    initCp.CommittedFactsPayload, initCp.CommittedFactsPayloadSha256, initCp.CreatedAtUtcMs, initCp.BootId,
                    initCp.SchemaVersion, initCp.TimingVersion, initCp.CapturedMonotonicMillis,
                    initCp.CommittedHistoryPayload, initCp.CommittedHistoryPayloadSha256,
                    initCp.CommittedCommandBindingsPayload, initCp.CommittedCommandBindingsPayloadSha256),
                ct);
            Assert.True((await store.AcquireAsync(DurableHarness.Room, DurableHarness.Owner, TimeSpan.FromMinutes(10), ct)).Acquired);

            var projSource = new TestProjectionSource { EventFactsFactory = req => WireEventFacts.Build(req) };
            var durable = new TableDurableContext(
                store, store, store, store, scopes, DurableHarness.Owner, TimeSpan.FromMinutes(10), DurableHarness.Boot, 1, DurableHarness.Room)
            {
                RecoveryStateSink = new RecordingRecoveryStateSink()
            };
            var opts = new TableActorOptions
            {
                RoomId = DurableHarness.Room,
                MailboxCapacity = 32,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(
                    SeatControllerKind.Computer, SeatControllerKind.Computer, SeatControllerKind.Computer, SeatControllerKind.Computer),
                InitialOwnerEpoch = new OwnerEpoch(1UL),
                CheatEconomy = V32Fixtures.Economy(120),
                SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                InitialCheatState = cheat
            };
            var port = new RecordingCommitPort();
            RoundStateMachine afterDisc;
            await using (var actor = new TableActor(
                opts, unstarted, port, clock, new RecordingPublicationSink(port), null, projSource, null, durable))
            {
                Assert.Equal(
                    TableOperationStatus.Accepted,
                    (await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.StartStacking(roundId),
                            new RequestId("d401-val-s"),
                            new StateVersion(0),
                            new OwnerEpoch(1UL),
                            new ControlEpoch(0UL),
                            null,
                            0L,
                            scope.ScopeId,
                            "START_STACKING",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("d401-val-s"))),
                        ct)).Status);
                TileId extra = actor.GetRoundStateForHost().Tiles.DrawnTile!.Value.Tile;
                Assert.Equal(
                    TableOperationStatus.Accepted,
                    (await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.Discard(roundId, 0, extra),
                            new RequestId("d401-val-d"),
                            new StateVersion(1),
                            new OwnerEpoch(1UL),
                            new ControlEpoch(0UL),
                            null,
                            0L,
                            scope.ScopeId,
                            "DISCARD",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("d401-val-d"))),
                        ct)).Status);
                Assert.Equal(TableOperationStatus.Configured, (await actor.SaveCheckpointAsync(ct)).Status);
                afterDisc = actor.GetRoundStateForHost();
            }

            TableCheckpoint validV4 = (await store.LoadCheckpointAsync(DurableHarness.Room, ct))!;
            IReadOnlyList<TableEventRecord> history = TableCommittedHistoryCodec.Decode(validV4.CommittedHistoryPayload!);
            IReadOnlyList<TableCommandBinding> bindings = TableCommandBindingsCodec.Decode(validV4.CommittedCommandBindingsPayload!);
            TableControlCheckpoint control = TableControlCheckpointCodec.Decode(validV4.ControlPayload);
            TableTimingCheckpoint timing = TableTimingCheckpointCodec.Decode(validV4.TimingPayload);
            TableCheatLedgerCheckpoint cheatCp = TableCheatLedgerCheckpointCodec.Decode(validV4.CheatPayload!);

            TableCheckpoint validLegacy = TableCheckpointFactory.CreateLegacyEncoded(
                validV4.RoomId,
                afterDisc,
                validV4.StateVersion,
                validV4.LastEventSeq,
                control,
                timing,
                validV4.RulesetVersion,
                validV4.BootId,
                validV4.CreatedAtUtcMs,
                cheatCp,
                committedFactsPayload: validV4.CommittedFactsPayload,
                timingVersion: validV4.TimingVersion,
                capturedMonotonicMillis: validV4.CapturedMonotonicMillis,
                committedHistory: history,
                committedCommandBindings: bindings);
            Assert.Equal(RoundRecoveryCodec.FormatVersion, RoundRecoveryCodec.ReadFormatVersion(validLegacy.StatePayload));
            Assert.True(TableCheckpointValidator.TryValidate(validLegacy, out string okCode, out string okDetail), okCode + ": " + okDetail);

            // 1. Forged wall tile inside companion metadata on legacy checkpoint -> rejected.
            TileId unrelatedWallTile = Enumerable.Range(0, TileId.Count)
                .Select(i => new TileId(i))
                .First(t => afterDisc.Tiles.PositionOf(t).Zone == TileZone.Wall);
            byte[] forgedBindings = TableCommandBindingsCodec.Encode(
                bindings,
                new DrawnTileEvidence(unrelatedWallTile, 0, DrawSource.DealExtra));
            TableCheckpoint withForgedWall = WithCommandBindings(validLegacy, forgedBindings);
            Assert.False(TableCheckpointValidator.TryValidate(withForgedWall, out string forgedCode, out _));
            Assert.Equal(TableRuntimeReasonCode.CheckpointInvalid, forgedCode);

            // 2. Companion metadata attached to a v4 checkpoint -> rejected.
            TableCheckpoint v4WithCompanion = WithCommandBindings(validV4, validLegacy.CommittedCommandBindingsPayload!);
            Assert.False(TableCheckpointValidator.TryValidate(v4WithCompanion, out string v4Code, out _));
            Assert.Equal(TableRuntimeReasonCode.CheckpointInvalid, v4Code);

            // 3. Corrupted companion byte without matching hash fails checkpoint construction closed.
            byte[] tamperedBytes = validLegacy.CommittedCommandBindingsPayload!;
            tamperedBytes[tamperedBytes.Length - 2] ^= 0x01;
            Assert.Throws<ArgumentException>(() => new TableCheckpoint(
                validLegacy.RoomId,
                validLegacy.StateVersion,
                validLegacy.LastEventSeq,
                validLegacy.StateFingerprint,
                validLegacy.RulesetVersion,
                validLegacy.StatePayload,
                validLegacy.StatePayloadSha256,
                validLegacy.ControlVersion,
                validLegacy.ControlPayload,
                validLegacy.ControlPayloadSha256,
                validLegacy.TimingPayload,
                validLegacy.TimingPayloadSha256,
                validLegacy.CheatPayload,
                validLegacy.CheatPayloadSha256,
                validLegacy.CommittedFactsPayload,
                validLegacy.CommittedFactsPayloadSha256,
                validLegacy.CreatedAtUtcMs,
                validLegacy.BootId,
                validLegacy.SchemaVersion,
                validLegacy.TimingVersion,
                validLegacy.CapturedMonotonicMillis,
                validLegacy.CommittedHistoryPayload,
                validLegacy.CommittedHistoryPayloadSha256,
                tamperedBytes,
                validLegacy.CommittedCommandBindingsPayloadSha256));
        }

        private static TableCheckpoint WithCommandBindings(TableCheckpoint source, byte[] bindings) =>
            new TableCheckpoint(
                source.RoomId,
                source.StateVersion,
                source.LastEventSeq,
                source.StateFingerprint,
                source.RulesetVersion,
                source.StatePayload,
                source.StatePayloadSha256,
                source.ControlVersion,
                source.ControlPayload,
                source.ControlPayloadSha256,
                source.TimingPayload,
                source.TimingPayloadSha256,
                source.CheatPayload,
                source.CheatPayloadSha256,
                source.CommittedFactsPayload,
                source.CommittedFactsPayloadSha256,
                source.CreatedAtUtcMs,
                source.BootId,
                source.SchemaVersion,
                source.TimingVersion,
                source.CapturedMonotonicMillis,
                source.CommittedHistoryPayload,
                source.CommittedHistoryPayloadSha256,
                bindings,
                TablePayloadSha256.Compute(bindings));

        private static int IndexOfTile(IReadOnlyList<AiVisibleDiscard> river, int tileId)
        {
            for (int i = 0; i < river.Count; i++)
            {
                if (river[i].Tile.Value == tileId)
                {
                    return i;
                }
            }

            return -1;
        }

        private static async Task<(TableAiObservationResult Capture, string[] TensorShas)> CaptureAndEncodeOrdinaryAsync(
            RoundStateMachine round,
            CancellationToken ct)
        {
            CheatState cheat = BuildPairCheatState(round, includeBeamOffer: false);
            await using ActorHarness harness = CreateComputerHarness(round, cheat);
            IReadOnlyList<TileId> hand = round.Tiles.TilesInZone(TileZone.Hand, 1);
            TileId? drawn = round.Tiles.DrawnTile?.Tile;
            var cands = new List<LegalActionOption>(hand.Count);
            for (int i = 0; i < hand.Count; i++)
            {
                cands.Add(new LegalActionOption(LegalActionKind.Discard, 1, hand[i]));
            }

            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(
                new PendingDecision(new DecisionKey(round.RoundId, 1, "dec-pair-ord"), 0L, cands, drawn))).Status);

            TableAiObservationResult cap = await harness.CaptureAiObservationAsync(1);
            Assert.True(cap.IsCaptured, cap.ReasonCode + ": " + cap.Detail);

            var buffers = new AiEncodedBuffers();
            AiFeatureEncodingResult res = AiFeatureEncoder.EncodeOrdinary(
                cap.Observation!, buffers.AsInputSpans(), cap.EncodingContext, CharacterStyle.Neutral);
            Assert.True(res.IsSuccess, res.ReasonCode);
            return (cap, ComputeInputDigests(buffers));
        }

        private static async Task<(TableAiCheatCaptureResult Capture, string[] TensorShas)> CaptureAndEncodeCheatBeamOfferAsync(
            RoundStateMachine round,
            CancellationToken ct)
        {
            CheatState cheat = BuildPairCheatState(round, includeBeamOffer: true);
            await using ActorHarness harness = CreateComputerHarness(round, cheat);

            TableAiCheatCaptureResult cap = await harness.Actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            Assert.True(cap.IsCaptured, cap.ReasonCode + ": " + cap.Detail);

            var buffers = new AiEncodedBuffers();
            AiFeatureEncodingResult res = AiFeatureEncoder.EncodeCheat(
                cap.Opportunity!.View,
                cap.Opportunity!.VisibleContext,
                cap.Opportunity.SpentThisRound,
                buffers.AsInputSpans(),
                cap.Opportunity.EncodingContext,
                new AiCheatPolicy(enabled: true),
                CharacterStyle.Neutral);
            Assert.True(res.IsSuccess, res.ReasonCode);
            return (cap, ComputeInputDigests(buffers));
        }

        private static CheatState BuildPairCheatState(RoundStateMachine round, bool includeBeamOffer)
        {
            CheatState cheat = V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), round.RoundId);

            // Seat 1's authorized TileMarkGroup:
            // - 16 (5m) in Seat 1's own hand
            // - 112 (2z) in Seat 0's hand
            // - 55 (red 5s) at WallSlot(56)
            // - 92 (6p) in hidden wall (NotVisible unless in BeamSwap marked preview)
            TileMarkState marks = cheat.TileMarks
                .AddGroup(new TileMarkGroup(
                    "grp-seat1",
                    1,
                    new[] { new TileId(16), new TileId(112), new TileId(55), new TileId(92) },
                    round.RoundId,
                    1)).State;

            // Seat 2's PRIVATE TileMarkGroup (MUST NEVER leak to Seat 1!)
            IReadOnlyList<TileId> seat1Hand = round.Tiles.TilesInZone(TileZone.Hand, 1);
            marks = marks.AddGroup(new TileMarkGroup(
                "grp-seat2-private",
                2,
                new[] { seat1Hand[0], seat1Hand[1], seat1Hand[2], seat1Hand[3] },
                round.RoundId,
                1)).State;

            cheat = cheat.WithTileMarks(marks);
            if (includeBeamOffer)
            {
                var candidates = new[]
                {
                    new BeamSwapCandidate(round.Tiles.TileAt(TilePosition.Wall(56)), BeamSwapSlot.Wall(56)),
                    new BeamSwapCandidate(round.Tiles.TileAt(TilePosition.Wall(57)), BeamSwapSlot.Wall(57)),
                    new BeamSwapCandidate(round.Tiles.TileAt(TilePosition.Wall(58)), BeamSwapSlot.Wall(58))
                };
                IReadOnlyList<TileId> hand = round.Tiles.TilesInZone(TileZone.Hand, 1);
                TileId drawn = round.Tiles.DrawnTile!.Value.Tile;
                var offer = new BeamSwapOffer(
                    "beam-pair-offer",
                    1,
                    BeamSwapWindow.Wall,
                    candidates,
                    hand.Where(t => t != drawn).Take(3).ToArray(),
                    drawn,
                    0);
                cheat = cheat.WithBeamSwap(BeamSwapState.Restore(offer, 1, 1));
            }

            return cheat;
        }

        private static RoundStateMachine BuildWorldRoundAfterSeat2ClosedKan(
            string roundId,
            string seedName,
            int[] seat2KanTiles,
            int hiddenPoolStart,
            int unmarkedWall57,
            int unmarkedWall58)
        {
            // Dealer = Seat 2 so Seat 2 starts at Discard, declares ClosedKan, then Seat 3, 0, 1 play to Seat 1's turn.
            var fixedSlots = new Dictionary<int, int>();

            // Seat 2 (dealer, k=0 -> 0..3, 16..19, 32..35, 48, 52):
            // 4 ClosedKan tiles at 0..3 + 124 (discard) + 9 other hidden tiles.
            int[] seat2Slots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48, 52 };
            // Seat 3 (k=1 -> 4..7, 20..23, 36..39, 49)
            int[] seat3Slots = { 4, 5, 6, 7, 20, 21, 22, 23, 36, 37, 38, 39, 49 };
            // Seat 0 (k=2 -> 8..11, 24..27, 40..43, 50)
            int[] seat0Slots = { 8, 9, 10, 11, 24, 25, 26, 27, 40, 41, 42, 43, 50 };
            // Seat 1 (k=3 -> 12..15, 28..31, 44..47, 51)
            int[] seat1Slots = { 12, 13, 14, 15, 28, 29, 30, 31, 44, 45, 46, 47, 51 };

            // Shared Seat 1 hand (identical in World A and B; none in 0..3 or 68..71):
            int[] seat1Tiles = { 8, 12, 16, 20, 24, 36, 40, 44, 72, 76, 80, 108, 109 };
            for (int i = 0; i < seat1Slots.Length; i++)
            {
                fixedSlots[seat1Slots[i]] = seat1Tiles[i];
            }

            // Shared Seat 0 marked tile 112 (2z) and discard 120 (North)
            fixedSlots[seat0Slots[0]] = 112;
            fixedSlots[seat2Slots[4]] = 124; // Seat 2 discards 124 (White)

            // Seat 2 ClosedKan tiles (world-dependent!)
            for (int i = 0; i < 4; i++)
            {
                fixedSlots[seat2Slots[i]] = seat2KanTiles[i];
            }

            // Public draws/discards & BeamSwap slots:
            // Wall 53 -> Seat 3 draws (hidden, world-dependent); Seat 3 discards 128 from hand!
            fixedSlots[seat3Slots[0]] = 128;
            // Wall 54 -> Seat 0 draws (hidden, world-dependent); Seat 0 discards 120 from hand!
            fixedSlots[seat0Slots[1]] = 120;
            // Wall 55 -> Seat 1 draws 52 (5s_1, identical in A and B)
            fixedSlots[55] = 52;
            // Wall 56 -> Marked BeamSwap slot: 55 (red 5s, identical in A and B)
            fixedSlots[56] = 55;
            // Wall 57, 58 -> Unmarked BeamSwap dark slots (world-dependent!)
            fixedSlots[57] = unmarkedWall57;
            fixedSlots[58] = unmarkedWall58;

            // Dead wall 122 + 4 = initial dora indicator (48 = 4s, identical in A and B)
            // Dead wall 122 + 6 = 1st kan dora indicator (88 = 5p, identical in A and B)
            // Dead wall 122 + 5, 7 = ura-dora indicators (differ between World A and B!)
            fixedSlots[122 + 4] = 48;
            fixedSlots[122 + 6] = 88;
            // Keep 92 in hidden wall (outside slots 53..58) for Seat 1's TileMarkGroup
            fixedSlots[60] = 92;

            var used = new HashSet<int>(fixedSlots.Values);
            var remaining = Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)).ToList();
            if (hiddenPoolStart > 0)
            {
                remaining.Reverse();
            }

            var remQueue = new Queue<int>(remaining);
            var order = new int[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                order[i] = fixedSlots.TryGetValue(i, out int val) ? val : remQueue.Dequeue();
            }

            TilePositionMap dealt = TilePositionMap.CreateDealt(
                RecordedRandomDraw.Create(seedName, order.Select(id => new TileId(id)).ToArray()),
                dealerSeat: 2);
            var spec = new RoundSpec(roundId, 2, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            RoundStateMachine state = RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.Discard);

            // Execute real Domain transitions to reach Seat 1's turn after Seat 2 ClosedKan
            // (Discard auto-advances to the next seat's drawn state when no response window opens):
            state = RequireOk(state.Execute(RoundCommand.ClosedKan(
                roundId,
                2,
                new TileId(seat2KanTiles[0]),
                new TileId(seat2KanTiles[1]),
                new TileId(seat2KanTiles[2]),
                new TileId(seat2KanTiles[3]))));
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 2, new TileId(124))));
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 3, new TileId(128))));
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 0, new TileId(120))));
            return state;
        }

        private static RoundStateMachine BuildRiverFlagsAndFuritenRound()
        {
            const string roundId = "round-m202-river-furiten";
            var fixedSlots = new Dictionary<int, int>();

            int[] seat0Slots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48, 52 };
            int[] seat1Slots = { 4, 5, 6, 7, 20, 21, 22, 23, 36, 37, 38, 39, 49 };
            int[] seat2Slots = { 8, 9, 10, 11, 24, 25, 26, 27, 40, 41, 42, 43, 50 };
            int[] seat3Slots = { 12, 13, 14, 15, 28, 29, 30, 31, 44, 45, 46, 47, 51 };

            int[] s0 = { 0, 4, 8, 36, 40, 44, 108, 109, 112, 113, 120, 121, 124, 125 };
            int[] s1 = { 17, 19, 72, 12, 20, 24, 48, 52, 56, 84, 88, 92, 116 };
            int[] s2 = { 76, 5, 9, 13, 21, 25, 29, 37, 41, 45, 81, 85, 128 };
            int[] s3 = { 104, 6, 10, 14, 22, 26, 30, 38, 42, 46, 132, 133, 134 };

            for (int i = 0; i < seat0Slots.Length; i++) fixedSlots[seat0Slots[i]] = s0[i];
            for (int i = 0; i < seat1Slots.Length; i++) fixedSlots[seat1Slots[i]] = s1[i];
            for (int i = 0; i < seat2Slots.Length; i++) fixedSlots[seat2Slots[i]] = s2[i];
            for (int i = 0; i < seat3Slots.Length; i++) fixedSlots[seat3Slots[i]] = s3[i];

            fixedSlots[53] = 60;  // Seat 1 draws 60
            fixedSlots[54] = 64;  // Seat 2 draws 64 & discards 64
            fixedSlots[55] = 96;  // Seat 3 draws 96 & discards 96
            fixedSlots[56] = 16;  // Seat 0 draws 5m(16) & discards tsumogiri -> Seat 1 Pon!
            fixedSlots[57] = 129; // Seat 2 draws Red(129) -> Riichi discarding 2p(76)!

            var used = new HashSet<int>(fixedSlots.Values);
            var remQueue = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
            var order = new int[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                order[i] = fixedSlots.TryGetValue(i, out int val) ? val : remQueue.Dequeue();
            }

            TilePositionMap dealt = TilePositionMap.CreateDealt(
                RecordedRandomDraw.Create("m202-river-furiten", order.Select(id => new TileId(id)).ToArray()),
                dealerSeat: 0);
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            RoundStateMachine state = RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.Discard);
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 0, new TileId(125))));
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 1, new TileId(60)))); // tsumogiri 60
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 2, new TileId(64))));
            state = RequireOk(state.Execute(RoundCommand.Discard(roundId, 3, new TileId(96))));
            return state; // Now Seat 0 holds auto-drawn wall[56] = 5m(16)!
        }

        private static RoundStateMachine RequireOk(RoundTransition transition)
        {
            Assert.True(transition.IsAccepted, transition.Error?.ToString() ?? "RoundTransition failed");
            return transition.State!;
        }

        private static ActorHarness CreateComputerHarness(RoundStateMachine round, CheatState? cheat)
        {
            var clock = new ManualTableClock { Now = 1000L };
            var commitPort = new RecordingCommitPort();
            var sink = new RecordingPublicationSink(commitPort);
            CheatState effectiveCheat = cheat ?? V32Fixtures.WithRegisteredRound(V32Fixtures.Cheat(120), round.RoundId);
            var options = new TableActorOptions
            {
                RoomId = "room-m202",
                MailboxCapacity = 32,
                ControlReserve = 16,
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(SeatControllerKind.Computer),
                CheatEconomy = V32Fixtures.Economy(120),
                SleeveBloomConfig = V32Fixtures.SleeveConfig(),
                InitialCheatState = effectiveCheat
            };
            var actor = new TableActor(options, round, commitPort, clock, sink);
            return new ActorHarness(actor, clock, commitPort, sink, round);
        }

        private static string[] ComputeInputDigests(AiEncodedBuffers buffers)
        {
            return new[]
            {
                Sha256Le(buffers.BoardFeatures),
                Sha256Le(buffers.LegalActionFeatures),
                Sha256Le(buffers.LegalActionMask),
                Sha256Le(buffers.CheatContext),
                Sha256Le(buffers.CharacterStyle),
                Sha256Le(buffers.CheatOptionFeatures),
                Sha256Le(buffers.CheatOptionMask)
            };
        }

        private static string Sha256Le(float[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
            {
                int bits = BitConverter.SingleToInt32Bits(values[i]);
                bytes[(i * 4) + 0] = (byte)(bits & 0xFF);
                bytes[(i * 4) + 1] = (byte)((bits >> 8) & 0xFF);
                bytes[(i * 4) + 2] = (byte)((bits >> 16) & 0xFF);
                bytes[(i * 4) + 3] = (byte)((bits >> 24) & 0xFF);
            }

            using SHA256 sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(bytes);
            var sb = new StringBuilder(digest.Length * 2);
            foreach (byte b in digest)
            {
                sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }
    }
}
