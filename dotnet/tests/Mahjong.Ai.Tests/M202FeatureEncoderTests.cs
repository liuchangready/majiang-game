using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.Ai.Tests
{
    /// <summary>
    /// M2-02 acceptance tests running the production <see cref="AiFeatureEncoder"/> directly
    /// against all 14 frozen samples in <c>tests/ai-tensor-contract-v1/samples.v1.json</c>,
    /// verifying bit-exact IEEE-754 LE SHA-256 digests, staged fail-closed fallbacks without
    /// buffer truncation or half-written state, reverse-lookup to verbatim captured candidates,
    /// and steady-state zero managed heap allocation in both ordinary and cheat hot paths.
    /// </summary>
    public sealed class M202FeatureEncoderTests
    {
        private readonly ITestOutputHelper _output;

        public M202FeatureEncoderTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void ProductionEncoderMatchesAll14FrozenSamplesBitExactAndStagedFallbacks()
        {
            (string manifestPath, string samplesPath) = LocateContractFiles();
            using JsonDocument manifestDoc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            using JsonDocument samplesDoc = JsonDocument.Parse(File.ReadAllBytes(samplesPath));

            JsonElement manifest = manifestDoc.RootElement;
            var expectedVersion = new AiTensorContractVersion(
                manifest.GetProperty("schema_version").GetString()!,
                manifest.GetProperty("layout_version").GetInt32(),
                manifest.GetProperty("feature_version").GetInt32(),
                manifest.GetProperty("capability_contract_version").GetInt32());
            Assert.Equal(AiTensorContractVersion.Current, expectedVersion);

            JsonElement samples = samplesDoc.RootElement.GetProperty("samples");
            Assert.Equal(14, samples.GetArrayLength());

            var buffers = new AiEncodedBuffers();
            var sampleDigests = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

            foreach (JsonElement sample in samples.EnumerateArray())
            {
                string sid = sample.GetProperty("sample_id").GetString()!;
                JsonElement vis = sample.GetProperty("visible_input");
                JsonElement expectedTensors = sample.GetProperty("expected_tensors");
                JsonElement expectedDecode = sample.GetProperty("expected_decode_and_fallback");
                bool cheatActive = vis.GetProperty("CheatWindowActive").GetBoolean();
                bool skipInf = expectedDecode.TryGetProperty("skip_model_inference", out JsonElement skipEl) &&
                               skipEl.GetBoolean();

                AiFeatureEncodingResult result;
                AiObservation? builtObservation = null;
                AiCheatOpportunity? builtOpportunity = null;

                // Pre-dirty buffers to prove encoder never leaves stale or half-written values.
                PreFillBuffers(buffers, -777.0f);

                if (!cheatActive)
                {
                    (AiObservation obs, AiEncodingTableContext ctx, CharacterStyle style) =
                        BuildOrdinaryInput(sample, vis);
                    builtObservation = obs;
                    result = AiFeatureEncoder.EncodeOrdinary(
                        obs,
                        buffers.AsInputSpans(),
                        ctx,
                        style,
                        expectedVersion);
                }
                else
                {
                    (AiCheatOpportunity opp, ScoredCheatVisibleContext visCtx, int spent, AiEncodingTableContext ctx,
                        AiCheatPolicy policy, CharacterStyle style) = BuildCheatInput(sample, vis);
                    builtOpportunity = opp;
                    result = AiFeatureEncoder.EncodeCheat(
                        opp,
                        visCtx,
                        spent,
                        buffers.AsInputSpans(),
                        ctx,
                        policy,
                        style,
                        expectedVersion);
                }

                Dictionary<string, string> actualDigests = ComputeInputDigests(buffers);
                sampleDigests[sid] = actualDigests;

                if (!skipInf)
                {
                    Assert.True(result.IsSuccess, sid + " expected encoding success, got " + result.ReasonCode);
                    Assert.False(result.SkipModelInference);
                    Assert.Equal(string.Empty, result.ReasonCode);

                    foreach (KeyValuePair<string, string> kv in actualDigests)
                    {
                        string expectedSha = expectedTensors.GetProperty(kv.Key)
                            .GetProperty("dense_float32_le_sha256").GetString()!;
                        Assert.True(
                            string.Equals(expectedSha, kv.Value, StringComparison.Ordinal),
                            sid + " tensor " + kv.Key + " SHA mismatch: expected=" + expectedSha + " actual=" + kv.Value);
                    }

                    // Verify reverse lookup recovers the verbatim captured candidate instance.
                    string head = expectedDecode.GetProperty("head").GetString()!;
                    int selectedIndex = expectedDecode.GetProperty("selected_index").GetInt32();
                    if (head == "ordinary")
                    {
                        Assert.NotNull(builtObservation);
                        Assert.True(AiFeatureEncoder.TryResolveOrdinaryCandidate(
                            builtObservation!,
                            buffers.LegalActionMask,
                            selectedIndex,
                            out LegalActionOption? chosen));
                        Assert.NotNull(chosen);
                        Assert.Same(builtObservation!.LegalActions[selectedIndex], chosen);
                    }
                    else
                    {
                        Assert.NotNull(builtOpportunity);
                        Assert.True(AiFeatureEncoder.TryResolveCheatCandidate(
                            builtOpportunity!,
                            buffers.CheatOptionMask,
                            selectedIndex,
                            out AiCheatOption? chosen));
                        if (selectedIndex == 0)
                        {
                            Assert.Null(chosen);
                        }
                        else
                        {
                            Assert.NotNull(chosen);
                            Assert.Same(builtOpportunity!.Options[selectedIndex - 1], chosen);
                            string expectedOptId = expectedDecode.GetProperty("expected_original_option_id").GetString()!;
                            Assert.Equal(expectedOptId, chosen!.OptionId);
                        }
                    }
                }
                else
                {
                    Assert.False(result.IsSuccess);
                    Assert.True(result.SkipModelInference);
                    string expectedReason = expectedDecode.GetProperty("fallback_reason").GetString()!;
                    Assert.Equal(expectedReason, result.ReasonCode);

                    if (sid == "S10B_ordinary_capacity_overflow_49")
                    {
                        Assert.Equal(AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic, result.FallbackKind);
                        Assert.All(buffers.LegalActionMask, v => Assert.Equal(0.0f, v));
                        Assert.All(buffers.LegalActionFeatures, v => Assert.Equal(0.0f, v));
                        foreach (KeyValuePair<string, string> kv in actualDigests)
                        {
                            string expectedSha = expectedTensors.GetProperty(kv.Key)
                                .GetProperty("dense_float32_le_sha256").GetString()!;
                            Assert.Equal(expectedSha, kv.Value);
                        }
                    }
                    else if (sid == "S11_version_and_capability_incompatibility")
                    {
                        Assert.Equal(AiEncodingFallbackKind.CheatPaidOfferSafeDefault, result.FallbackKind);
                        Assert.Equal(
                            expectedDecode.GetProperty("expected_paid_offer_fallback_option_id").GetString(),
                            result.SafeDefaultOptionId);
                        Assert.All(buffers.CheatOptionMask, v => Assert.Equal(0.0f, v));
                        Assert.All(buffers.CheatOptionFeatures, v => Assert.Equal(0.0f, v));
                        Assert.Equal(
                            expectedTensors.GetProperty("cheat_option_mask").GetProperty("dense_float32_le_sha256").GetString(),
                            actualDigests["cheat_option_mask"]);
                        Assert.Equal(
                            expectedTensors.GetProperty("cheat_option_features").GetProperty("dense_float32_le_sha256").GetString(),
                            actualDigests["cheat_option_features"]);
                        Assert.Equal(
                            expectedTensors.GetProperty("board_features").GetProperty("dense_float32_le_sha256").GetString(),
                            actualDigests["board_features"]);

                        // Also test S11's layout_version=2 incompatibility across ordinary & cheat paths.
                        JsonElement compat = sample.GetProperty("compatibility_check");
                        var incompatibleVersion = new AiTensorContractVersion(
                            compat.GetProperty("model_schema_version").GetString()!,
                            compat.GetProperty("model_layout_version").GetInt32(),
                            1,
                            1);

                        PreFillBuffers(buffers, 12.5f);
                        AiFeatureEncodingResult cheatVerFail = AiFeatureEncoder.EncodeCheat(
                            builtOpportunity!,
                            BuildCheatInput(sample, vis).VisibleContext,
                            0,
                            buffers.AsInputSpans(),
                            expectedVersion: incompatibleVersion);
                        Assert.False(cheatVerFail.IsSuccess);
                        Assert.Equal(
                            compat.GetProperty("expected_rejection_code").GetString(),
                            cheatVerFail.ReasonCode);
                        Assert.Equal(AiEncodingFallbackKind.CheatPaidOfferSafeDefault, cheatVerFail.FallbackKind);
                        Assert.Equal("shadow-keep", cheatVerFail.SafeDefaultOptionId);
                        AssertAllBuffersZero(buffers);
                    }
                }
            }

            // PAIR-01-HIDDEN-STATE: S09A vs S09B must be 100% bit-exact across all 7 tensors.
            foreach (string tensorName in sampleDigests["S09A_hidden_state_invariance_world_a"].Keys)
            {
                Assert.Equal(
                    sampleDigests["S09A_hidden_state_invariance_world_a"][tensorName],
                    sampleDigests["S09B_hidden_state_invariance_world_b"][tensorName]);
            }
        }

        [Fact]
        public void FailClosedOnMissingBasicContextOverflowVersionMismatchAndInvalidContext()
        {
            var buffers = new AiEncodedBuffers();
            var scores = new long[] { 25000, 25000, 25000, 25000 };
            var hand = Enumerable.Range(0, 13).Select(i => new TileId(i * 4)).ToArray();
            var actions = new[]
            {
                new LegalActionOption(LegalActionKind.Discard, 0, hand[0]),
                new LegalActionOption(LegalActionKind.Kan, 0, hand[1], "closed-kan-1",
                    new[] { hand[1], new TileId(5), new TileId(6), new TileId(7) })
            };

            // 1. Missing BasicContext -> fail closed, buffers cleared (even when pre-dirtied).
            var obsWithoutBasic = new AiObservation(
                "sess-1",
                new DecisionKey("round-1", 0, "dec-1"),
                1,
                1,
                10000,
                RoundPhase.Discard,
                0,
                1,
                0,
                0,
                0,
                60,
                hand,
                hand[0],
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleDiscard>(),
                new[] { new TileId(128) },
                scores,
                actions,
                basicContext: null);

            PreFillBuffers(buffers, 42.0f);
            AiFeatureEncodingResult missingBasicRes = AiFeatureEncoder.EncodeOrdinary(
                obsWithoutBasic, buffers.AsInputSpans());
            Assert.False(missingBasicRes.IsSuccess);
            Assert.True(missingBasicRes.SkipModelInference);
            Assert.Equal("MISSING_BASIC_CONTEXT", missingBasicRes.ReasonCode);
            Assert.Equal(AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic, missingBasicRes.FallbackKind);
            AssertAllBuffersZero(buffers);

            // 2. Incompatible schema/feature/capability version -> fail closed and zeroed.
            var validBasic = new BasicAiContext(
                0,
                false,
                null,
                new[] { new BasicCandidateFacts(actions[1], kanKind: BasicKanKind.Closed) });
            var obsWithBasic = new AiObservation(
                "sess-1",
                new DecisionKey("round-1", 0, "dec-1"),
                1,
                1,
                10000,
                RoundPhase.Discard,
                0,
                1,
                0,
                0,
                0,
                60,
                hand,
                hand[0],
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleDiscard>(),
                new[] { new TileId(128) },
                scores,
                actions,
                basicContext: validBasic);

            foreach (AiTensorContractVersion badVer in new[]
            {
                new AiTensorContractVersion("ai-tensor-contract-v99", 1, 1, 1),
                new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1),
                new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 1, 2, 1),
                new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 1, 1, 2)
            })
            {
                PreFillBuffers(buffers, 99.0f);
                AiFeatureEncodingResult verRes = AiFeatureEncoder.EncodeOrdinary(
                    obsWithBasic, buffers.AsInputSpans(), expectedVersion: badVer);
                Assert.False(verRes.IsSuccess);
                Assert.Equal(AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic, verRes.FallbackKind);
                AssertAllBuffersZero(buffers);
            }

            // 3. Invalid encoding context (mismatched DiscardTsumogiriFlags length) -> fail closed.
            var badCtx = new AiEncodingTableContext(discardTsumogiriFlags: new[] { true });
            PreFillBuffers(buffers, 15.0f);
            AiFeatureEncodingResult badCtxRes = AiFeatureEncoder.EncodeOrdinary(
                obsWithBasic, buffers.AsInputSpans(), encodingContext: badCtx);
            Assert.False(badCtxRes.IsSuccess);
            Assert.Equal("INVALID_ENCODING_CONTEXT", badCtxRes.ReasonCode);
            AssertAllBuffersZero(buffers);

            // 4. Cheat capacity overflow (65 options > 64):
            //    - Paid offer finds IsSafeDefault even when located at index 64 (never truncates!).
            //    - Optional activation falls back to slot 0 skip.
            var paidOverflowOpts = new List<AiCheatOption>(65);
            for (int i = 0; i < 64; i++)
            {
                paidOverflowOpts.Add(new AiCheatOption(
                    "beam-swap-" + i,
                    "beam_swap",
                    0,
                    isSafeDefault: false,
                    isOfferChoice: true,
                    tileIds: new[] { hand[0] },
                    targetSlot: new AiBeamSwapSlotFacts(AiBeamSwapSlotKind.WallSlot, i)));
            }

            paidOverflowOpts.Add(new AiCheatOption(
                "beam-keep",
                "beam_swap",
                0,
                isSafeDefault: true,
                isOfferChoice: true));

            var paidOverflowOpp = new AiCheatOpportunity(
                0, "round-ovf", 1, 1, 80, isOfferChoice: true, paidOverflowOpts,
                beamWindow: AiBeamSwapWindow.Wall,
                beamCandidates: new[] { new AiBeamSwapCandidateFacts(new AiBeamSwapSlotFacts(AiBeamSwapSlotKind.WallSlot, 0), false) });
            var visCtx = new ScoredCheatVisibleContext(hand, hand[0], scores: scores, remainingWallCount: 50);

            PreFillBuffers(buffers, 7.0f);
            AiFeatureEncodingResult paidOvfRes = AiFeatureEncoder.EncodeCheat(
                paidOverflowOpp, visCtx, 0, buffers.AsInputSpans(), policy: new AiCheatPolicy(enabled: true));
            Assert.False(paidOvfRes.IsSuccess);
            Assert.Equal("CHEAT_CAPACITY_OVERFLOW", paidOvfRes.ReasonCode);
            Assert.Equal(AiEncodingFallbackKind.CheatPaidOfferSafeDefault, paidOvfRes.FallbackKind);
            Assert.Equal("beam-keep", paidOvfRes.SafeDefaultOptionId);
            Assert.All(buffers.CheatOptionMask, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.CheatOptionFeatures, v => Assert.Equal(0.0f, v));

            var optOverflowOpts = Enumerable.Range(0, 65)
                .Select(i => new AiCheatOption("tile-mark-" + i, "tile_mark", 1, false, false))
                .ToArray();
            var optOverflowOpp = new AiCheatOpportunity(0, "round-ovf", 1, 1, 80, isOfferChoice: false, optOverflowOpts);
            AiFeatureEncodingResult optOvfRes = AiFeatureEncoder.EncodeCheat(
                optOverflowOpp, visCtx, 0, buffers.AsInputSpans(), policy: new AiCheatPolicy(enabled: true));
            Assert.False(optOvfRes.IsSuccess);
            Assert.Equal("CHEAT_CAPACITY_OVERFLOW", optOvfRes.ReasonCode);
            Assert.Equal(AiEncodingFallbackKind.CheatOptionalSlot0Skip, optOvfRes.FallbackKind);
            Assert.Null(optOvfRes.SafeDefaultOptionId);
            Assert.All(buffers.CheatOptionMask, v => Assert.Equal(0.0f, v));

            // 5. Missing visible context for cheat -> fail closed & cleared buffers.
            PreFillBuffers(buffers, 5.0f);
            AiFeatureEncodingResult missingVisRes = AiFeatureEncoder.EncodeCheat(
                paidOverflowOpp, null, 0, buffers.AsInputSpans());
            Assert.False(missingVisRes.IsSuccess);
            Assert.Equal("MISSING_VISIBLE_CONTEXT", missingVisRes.ReasonCode);
            Assert.Equal("beam-keep", missingVisRes.SafeDefaultOptionId);
            AssertAllBuffersZero(buffers);

            // 6. Reverse lookup guards: reject slot 0 on paid offer, reject masked slot.
            Assert.Throws<InvalidOperationException>(() => AiFeatureEncoder.ResolveCheatCandidate(paidOverflowOpp, 0));
            var maskZeros = new float[AiFeatureEncoder.CheatOptionMaskLength];
            Assert.False(AiFeatureEncoder.TryResolveCheatCandidate(paidOverflowOpp, maskZeros, 1, out _));
        }

        [Fact]
        public void SteadyStateZeroManagedAllocationAndTimingOver1000Iterations()
        {
            (_, string samplesPath) = LocateContractFiles();
            using JsonDocument samplesDoc = JsonDocument.Parse(File.ReadAllBytes(samplesPath));
            JsonElement samples = samplesDoc.RootElement.GetProperty("samples");

            JsonElement s02 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S02_ordinary_response_multi_chi_pon_kan");
            JsonElement s05 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S05_cheat_optional_activation_slot0_skip");
            JsonElement s06 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S06_cheat_sleeve_offer_octopus_third_present");
            JsonElement s08 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S08_cheat_beam_offer_dark_slot_and_marked_preview");

            (AiObservation ordObs, AiEncodingTableContext ordCtx, CharacterStyle ordStyle) =
                BuildOrdinaryInput(s02, s02.GetProperty("visible_input"));
            (AiCheatOpportunity optOpp, ScoredCheatVisibleContext optVis, int optSpent,
                AiEncodingTableContext optCtx, AiCheatPolicy _, CharacterStyle _) =
                BuildCheatInput(s05, s05.GetProperty("visible_input"));
            (AiCheatOpportunity sleeveOpp, ScoredCheatVisibleContext sleeveVis, int sleeveSpent,
                AiEncodingTableContext sleeveCtx, AiCheatPolicy sleevePolicy, CharacterStyle sleeveStyle) =
                BuildCheatInput(s06, s06.GetProperty("visible_input"));
            (AiCheatOpportunity beamOpp, ScoredCheatVisibleContext beamVis, int beamSpent,
                AiEncodingTableContext beamCtx, AiCheatPolicy beamPolicy, CharacterStyle beamStyle) =
                BuildCheatInput(s08, s08.GetProperty("visible_input"));

            var buffers = new AiEncodedBuffers();
            AiTensorContractVersion ver = AiTensorContractVersion.Current;

            // Warmup JIT & static initializers.
            _ = Stopwatch.GetTimestamp();
            for (int w = 0; w < 64; w++)
            {
                AiFeatureEncodingResult r1 = AiFeatureEncoder.EncodeOrdinary(
                    ordObs, buffers.AsInputSpans(), ordCtx, ordStyle, ver);
                AiFeatureEncodingResult r2 = AiFeatureEncoder.EncodeCheat(
                    sleeveOpp, sleeveVis, sleeveSpent, buffers.AsInputSpans(), sleeveCtx, sleevePolicy, sleeveStyle, ver);
                AiFeatureEncodingResult r3 = AiFeatureEncoder.EncodeCheat(
                    beamOpp, beamVis, beamSpent, buffers.AsInputSpans(), beamCtx, beamPolicy, beamStyle, ver);
                AiFeatureEncodingResult r4 = AiFeatureEncoder.EncodeCheat(
                    optOpp, optVis, buffers.AsInputSpans(), optCtx);
                AiFeatureEncodingResult r5 = AiFeatureEncoder.EncodeCheat(
                    optOpp, optVis, optSpent, buffers.AsInputSpans(), optCtx);
                Assert.True(r1.IsSuccess && r2.IsSuccess && r3.IsSuccess && r4.IsSuccess && r5.IsSuccess);
            }

            const int iterations = 2000;

            // Ordinary hot path (single-threaded steady-state measurement, excluding test/capture overhead).
            long ordBefore = GC.GetAllocatedBytesForCurrentThread();
            long ordT0 = Stopwatch.GetTimestamp();
            int ordSum = 0;
            for (int i = 0; i < iterations; i++)
            {
                AiFeatureEncodingResult res = AiFeatureEncoder.EncodeOrdinary(
                    ordObs, buffers.AsInputSpans(), ordCtx, ordStyle, ver);
                ordSum += res.ActiveCandidateCount;
            }
            long ordT1 = Stopwatch.GetTimestamp();
            long ordAfter = GC.GetAllocatedBytesForCurrentThread();
            long ordAllocated = ordAfter - ordBefore;
            double ordElapsedMs = (ordT1 - ordT0) * 1000.0 / Stopwatch.Frequency;

            // Cheat hot path with explicit policy (alternating sleeve offer + beam swap with shanten & TileValue).
            long cheatBefore = GC.GetAllocatedBytesForCurrentThread();
            long cheatT0 = Stopwatch.GetTimestamp();
            int cheatSum = 0;
            for (int i = 0; i < iterations; i++)
            {
                AiFeatureEncodingResult res = (i & 1) == 0
                    ? AiFeatureEncoder.EncodeCheat(
                        sleeveOpp, sleeveVis, sleeveSpent, buffers.AsInputSpans(), sleeveCtx, sleevePolicy, sleeveStyle, ver)
                    : AiFeatureEncoder.EncodeCheat(
                        beamOpp, beamVis, beamSpent, buffers.AsInputSpans(), beamCtx, beamPolicy, beamStyle, ver);
                cheatSum += res.ActiveCandidateCount;
            }
            long cheatT1 = Stopwatch.GetTimestamp();
            long cheatAfter = GC.GetAllocatedBytesForCurrentThread();
            long cheatAllocated = cheatAfter - cheatBefore;
            double cheatElapsedMs = (cheatT1 - cheatT0) * 1000.0 / Stopwatch.Frequency;

            // D-1-03: Both default-policy EncodeCheat overloads (policy omitted) must allocate 0 B.
            long def7Before = GC.GetAllocatedBytesForCurrentThread();
            long def7T0 = Stopwatch.GetTimestamp();
            int def7Sum = 0;
            for (int i = 0; i < iterations; i++)
            {
                AiFeatureEncodingResult res = (i & 1) == 0
                    ? AiFeatureEncoder.EncodeCheat(optOpp, optVis, buffers.AsInputSpans(), optCtx)
                    : AiFeatureEncoder.EncodeCheat(sleeveOpp, sleeveVis, buffers.AsInputSpans(), sleeveCtx);
                def7Sum += res.ActiveCandidateCount;
            }
            long def7T1 = Stopwatch.GetTimestamp();
            long def7After = GC.GetAllocatedBytesForCurrentThread();
            long def7Allocated = def7After - def7Before;
            double def7ElapsedMs = (def7T1 - def7T0) * 1000.0 / Stopwatch.Frequency;

            long def8Before = GC.GetAllocatedBytesForCurrentThread();
            long def8T0 = Stopwatch.GetTimestamp();
            int def8Sum = 0;
            for (int i = 0; i < iterations; i++)
            {
                AiFeatureEncodingResult res = (i & 1) == 0
                    ? AiFeatureEncoder.EncodeCheat(optOpp, optVis, optSpent, buffers.AsInputSpans(), optCtx)
                    : AiFeatureEncoder.EncodeCheat(beamOpp, beamVis, beamSpent, buffers.AsInputSpans(), beamCtx);
                def8Sum += res.ActiveCandidateCount;
            }
            long def8T1 = Stopwatch.GetTimestamp();
            long def8After = GC.GetAllocatedBytesForCurrentThread();
            long def8Allocated = def8After - def8Before;
            double def8ElapsedMs = (def8T1 - def8T0) * 1000.0 / Stopwatch.Frequency;

            _output.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "M2-02_ZERO_ALLOC_BENCH iterations={0} ord_alloc_bytes={1} ord_total_ms={2:F3} ord_us_per_call={3:F3} cheat_alloc_bytes={4} cheat_total_ms={5:F3} cheat_us_per_call={6:F3} def7_alloc_bytes={7} def7_total_ms={8:F3} def7_us_per_call={9:F3} def8_alloc_bytes={10} def8_total_ms={11:F3} def8_us_per_call={12:F3} guard={13}/{14}/{15}/{16}",
                iterations,
                ordAllocated,
                ordElapsedMs,
                (ordElapsedMs * 1000.0) / iterations,
                cheatAllocated,
                cheatElapsedMs,
                (cheatElapsedMs * 1000.0) / iterations,
                def7Allocated,
                def7ElapsedMs,
                (def7ElapsedMs * 1000.0) / iterations,
                def8Allocated,
                def8ElapsedMs,
                (def8ElapsedMs * 1000.0) / iterations,
                ordSum,
                cheatSum,
                def7Sum,
                def8Sum));

            Assert.True(ordSum > 0);
            Assert.True(cheatSum > 0);
            Assert.True(def7Sum > 0);
            Assert.True(def8Sum > 0);
            Assert.Equal(0L, ordAllocated);
            Assert.Equal(0L, cheatAllocated);
            Assert.Equal(0L, def7Allocated);
            Assert.Equal(0L, def8Allocated);
        }

        [Fact]
        public void EncodeCheat_NearIntMaxBudget_PreventsOverflowAndRespectsPaidOffers()
        {
            (_, string samplesPath) = LocateContractFiles();
            using JsonDocument samplesDoc = JsonDocument.Parse(File.ReadAllBytes(samplesPath));
            JsonElement samples = samplesDoc.RootElement.GetProperty("samples");
            JsonElement s05 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S05_cheat_optional_activation_slot0_skip");
            JsonElement s06 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S06_cheat_sleeve_offer_octopus_third_present");

            (AiCheatOpportunity optOpp, ScoredCheatVisibleContext optVis, _,
                AiEncodingTableContext optCtx, _, CharacterStyle optStyle) =
                BuildCheatInput(s05, s05.GetProperty("visible_input"));

            var maxBudgetPolicy = new AiCheatPolicy(
                enabled: true,
                maxSpendPerRound: int.MaxValue,
                reservePoints: 0);

            var buffers = new AiEncodedBuffers();

            // Overflow check: spentThisRound = int.MaxValue, option cost > 0 => MUST be masked out without int wrap.
            AiFeatureEncodingResult overflowRes = AiFeatureEncoder.EncodeCheat(
                optOpp, optVis, int.MaxValue, buffers.AsInputSpans(), optCtx, maxBudgetPolicy, optStyle);
            Assert.True(overflowRes.IsSuccess);
            Assert.Equal(1.0f, buffers.CheatOptionMask[0]); // Skip slot 0 stays valid
            for (int slot = 1; slot <= optOpp.Options.Count; slot++)
            {
                if (optOpp.Options[slot - 1].Cost > 0)
                {
                    Assert.Equal(0.0f, buffers.CheatOptionMask[slot]);
                    for (int f = 0; f < AiFeatureEncoder.CheatFeatureDim; f++)
                    {
                        Assert.Equal(0.0f, buffers.CheatOptionFeatures[(slot * AiFeatureEncoder.CheatFeatureDim) + f]);
                    }
                }
            }

            // Positive boundary: exact fit at int.MaxValue (spent = int.MaxValue - firstCost) must be eligible!
            int firstCost = optOpp.Options[0].Cost;
            Assert.True(firstCost > 0);
            AiFeatureEncodingResult exactFitRes = AiFeatureEncoder.EncodeCheat(
                optOpp, optVis, int.MaxValue - firstCost, buffers.AsInputSpans(), optCtx, maxBudgetPolicy, optStyle);
            Assert.True(exactFitRes.IsSuccess);
            Assert.Equal(1.0f, buffers.CheatOptionMask[1]);

            // Paid offer bypass: even with spentThisRound = int.MaxValue and disabled policy, paid offer options remain active.
            (AiCheatOpportunity paidOpp, ScoredCheatVisibleContext paidVis, _,
                AiEncodingTableContext paidCtx, _, CharacterStyle paidStyle) =
                BuildCheatInput(s06, s06.GetProperty("visible_input"));
            var zeroBudgetDisabledPolicy = new AiCheatPolicy(
                enabled: false,
                maxSpendPerRound: 0,
                reservePoints: int.MaxValue,
                capabilityToggles: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["tile_mark"] = false,
                    ["sleeve_bloom"] = false,
                    ["beam_swap"] = false
                });
            AiFeatureEncodingResult paidRes = AiFeatureEncoder.EncodeCheat(
                paidOpp, paidVis, int.MaxValue, buffers.AsInputSpans(), paidCtx, zeroBudgetDisabledPolicy, paidStyle);
            Assert.True(paidRes.IsSuccess);
            Assert.Equal(0.0f, buffers.CheatOptionMask[0]);
            Assert.Equal(1.0f, buffers.CheatOptionMask[1]);
        }

        [Fact]
        public void EncodeCheat_IgnoresUnauthorizedExposedMeldTileMark()
        {
            (_, string samplesPath) = LocateContractFiles();
            using JsonDocument samplesDoc = JsonDocument.Parse(File.ReadAllBytes(samplesPath));
            JsonElement samples = samplesDoc.RootElement.GetProperty("samples");
            JsonElement s05 = samples.EnumerateArray()
                .Single(s => s.GetProperty("sample_id").GetString() == "S05_cheat_optional_activation_slot0_skip");

            (AiCheatOpportunity optOpp, ScoredCheatVisibleContext optVis, int optSpent,
                AiEncodingTableContext optCtx, AiCheatPolicy optPolicy, CharacterStyle optStyle) =
                BuildCheatInput(s05, s05.GetProperty("visible_input"));

            // Find an unseen 4-copy tile type (not present in hand, melds, discards, dora, or marks).
            var cleanBuf = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(
                optOpp,
                optVis,
                optSpent,
                cleanBuf.AsInputSpans(),
                new AiEncodingTableContext(
                    discardTsumogiriFlags: optCtx.DiscardTsumogiriFlags,
                    seatRiichi: optCtx.SeatRiichi,
                    concealedKanCounts: new[] { 0, 1, 0, 0 },
                    selfFuriten: optCtx.SelfFuriten,
                    activeTileMarkGroups: Array.Empty<AiTileMarkGroupFacts>(),
                    roundNumber: optCtx.RoundNumber,
                    honbaSticks: optCtx.HonbaSticks,
                    riichiSticks: optCtx.RiichiSticks,
                    phase: optCtx.Phase,
                    characterId: optCtx.CharacterId,
                    characterTraitsVersion: optCtx.CharacterTraitsVersion,
                    isTakeoverSeat: optCtx.IsTakeoverSeat,
                    lastDiscard: optCtx.LastDiscard),
                optPolicy,
                optStyle).IsSuccess);

            int hiddenType = -1;
            for (int t = 0; t < AiFeatureEncoder.TileTypes; t++)
            {
                if (Math.Abs(cleanBuf.BoardFeatures[(42 * 34) + t] - 1.0f) < 1e-6f)
                {
                    hiddenType = t;
                    break;
                }
            }
            Assert.True(hiddenType >= 0);

            int hiddenTileId = hiddenType * 4;
            int oppSeat = (optOpp.Seat + 1) % 4;
            var leakedMark = new AiTileMarkGroupFacts(
                "forged-opp-kan-mark",
                optCtx.Phase.ToString(),
                1,
                4,
                2,
                false,
                new[]
                {
                    new AiMarkedTileFacts(hiddenTileId, AiTileMarkArea.ExposedMeld, oppSeat, null),
                    new AiMarkedTileFacts(hiddenTileId + 1, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(hiddenTileId + 2, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(hiddenTileId + 3, AiTileMarkArea.NotVisible)
                });

            var dirtyBuf = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(
                optOpp,
                optVis,
                optSpent,
                dirtyBuf.AsInputSpans(),
                new AiEncodingTableContext(
                    discardTsumogiriFlags: optCtx.DiscardTsumogiriFlags,
                    seatRiichi: optCtx.SeatRiichi,
                    concealedKanCounts: new[] { 0, 1, 0, 0 },
                    selfFuriten: optCtx.SelfFuriten,
                    activeTileMarkGroups: new[] { leakedMark },
                    roundNumber: optCtx.RoundNumber,
                    honbaSticks: optCtx.HonbaSticks,
                    riichiSticks: optCtx.RiichiSticks,
                    phase: optCtx.Phase,
                    characterId: optCtx.CharacterId,
                    characterTraitsVersion: optCtx.CharacterTraitsVersion,
                    isTakeoverSeat: optCtx.IsTakeoverSeat,
                    lastDiscard: optCtx.LastDiscard),
                optPolicy,
                optStyle).IsSuccess);

            Assert.Equal(1.0f, dirtyBuf.BoardFeatures[(42 * 34) + hiddenType]);
            Assert.Equal(0.0f, dirtyBuf.CheatContext[10]); // activeVisibleMarks == 0
        }

        [Fact]
        public void EncodeCheat_AuthorizedMeldMarksContributeChannel10_WhileOpponentClosedKanExcluded()
        {
            const int viewerSeat = 1;
            const int oppSeat = 2;

            // Public Pon on seat 2 contains marked tile 0 (1m); unseen 1m should be 1/4 = 0.25 and cheat_context[10] = 1/12.
            var publicPonMark = new AiTileMarkGroupFacts(
                "grp-public-pon",
                "round-d202",
                1,
                4,
                2,
                false,
                new[]
                {
                    new AiMarkedTileFacts(0, AiTileMarkArea.ExposedMeld, oppSeat, null),
                    new AiMarkedTileFacts(12, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(16, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(20, AiTileMarkArea.NotVisible)
                });
            var oppPonOpp = new AiCheatOpportunity(viewerSeat, "round-d202", 1, 1, 80, false, Array.Empty<AiCheatOption>(),
                activeTileMarkGroups: new[] { publicPonMark });
            var oppPonVis = new ScoredCheatVisibleContext(
                new[] { new TileId(8), new TileId(9), new TileId(10) },
                visibleMelds: new[] { new AiVisibleMeld(oppSeat, new[] { new TileId(0), new TileId(1), new TileId(2) }) });
            var bufPon = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(oppPonOpp, oppPonVis, bufPon.AsInputSpans()).IsSuccess);
            Assert.Equal(1.0f / 12.0f, bufPon.CheatContext[10]);
            Assert.Equal(0.25f, bufPon.BoardFeatures[42 * 34]);

            // Viewer's own ClosedKan contains marked tile 4 (2m) -> contributes 1/12 and unseen_2m = 0.0.
            var ownKanMark = new AiTileMarkGroupFacts(
                "grp-own-kan",
                "round-d202",
                1,
                4,
                2,
                false,
                new[]
                {
                    new AiMarkedTileFacts(4, AiTileMarkArea.ExposedMeld, viewerSeat, null),
                    new AiMarkedTileFacts(12, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(16, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(20, AiTileMarkArea.NotVisible)
                });
            var ownKanOpp = new AiCheatOpportunity(viewerSeat, "round-d202", 1, 1, 80, false, Array.Empty<AiCheatOption>(),
                activeTileMarkGroups: new[] { ownKanMark });
            var ownKanMeld = new AiVisibleMeld(viewerSeat, new[] { new TileId(4), new TileId(5), new TileId(6), new TileId(7) });
            var ownKanVis = new ScoredCheatVisibleContext(
                new[] { new TileId(8), new TileId(9), new TileId(10) },
                ownMelds: new[] { ownKanMeld },
                visibleMelds: new[] { ownKanMeld });
            var bufOwnKan = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(ownKanOpp, ownKanVis, bufOwnKan.AsInputSpans()).IsSuccess);
            Assert.Equal(1.0f / 12.0f, bufOwnKan.CheatContext[10]);
            Assert.Equal(0.0f, bufOwnKan.BoardFeatures[(42 * 34) + 1]);

            // Negative control: opponent ClosedKan tile absent from visibleMelds contributes 0 and unseen_3p remains 1.0.
            var forgedClosedKanMark = new AiTileMarkGroupFacts(
                "grp-opp-closed-kan",
                "round-d202",
                1,
                4,
                2,
                false,
                new[]
                {
                    new AiMarkedTileFacts(80, AiTileMarkArea.ExposedMeld, oppSeat, null),
                    new AiMarkedTileFacts(84, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(88, AiTileMarkArea.NotVisible),
                    new AiMarkedTileFacts(92, AiTileMarkArea.NotVisible)
                });
            var closedKanOpp = new AiCheatOpportunity(viewerSeat, "round-d202", 1, 1, 80, false, Array.Empty<AiCheatOption>(),
                activeTileMarkGroups: new[] { forgedClosedKanMark });
            var closedKanCtx = new AiEncodingTableContext(
                concealedKanCounts: new[] { 0, 0, 1, 0 });
            var bufClosedKan = new AiEncodedBuffers();
            Assert.True(AiFeatureEncoder.EncodeCheat(closedKanOpp, oppPonVis, bufClosedKan.AsInputSpans(), closedKanCtx).IsSuccess);
            Assert.Equal(0.0f, bufClosedKan.CheatContext[10]);
            Assert.Equal(1.0f, bufClosedKan.BoardFeatures[(42 * 34) + 20]); // 80 >> 2 == 20 (3p)
        }

        private static (AiObservation Observation, AiEncodingTableContext Context, CharacterStyle Style)
            BuildOrdinaryInput(JsonElement sample, JsonElement vis)
        {
            JsonElement binding = sample.GetProperty("host_binding");
            int seat = vis.GetProperty("ViewerSeat").GetInt32();
            string sessionId = binding.GetProperty("session_id").GetString()!;
            string roundId = binding.GetProperty("round_id").GetString()!;
            string decisionId = binding.GetProperty("decision_id").GetString()!;
            long stateVersion = binding.GetProperty("state_version").GetInt64();
            long controlEpoch = binding.GetProperty("control_epoch").GetInt64();
            long deadline = binding.GetProperty("decision_deadline_millis").GetInt64();
            RoundPhase phase = (RoundPhase)Enum.Parse(typeof(RoundPhase), vis.GetProperty("Phase").GetString()!);

            var myHand = vis.GetProperty("MyHandTileIds").EnumerateArray()
                .Select(x => new TileId(x.GetInt32())).ToArray();
            TileId? drawn = OptInt(vis, "MyDrawnTileId") is int d ? new TileId(d) : (TileId?)null;

            var myMelds = new List<AiVisibleMeld>();
            var visibleMelds = new List<AiVisibleMeld>();
            foreach (JsonElement m in vis.GetProperty("VisibleMelds").EnumerateArray())
            {
                int mSeat = m.GetProperty("Seat").GetInt32();
                bool isClosedKan = m.GetProperty("IsClosedKan").GetBoolean();
                if (mSeat != seat && isClosedKan)
                {
                    continue;
                }

                var tiles = m.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                var meld = new AiVisibleMeld(mSeat, tiles);
                if (mSeat == seat)
                {
                    myMelds.Add(meld);
                }

                visibleMelds.Add(meld);
            }

            var visibleDiscards = new List<AiVisibleDiscard>();
            var tsumogiriFlags = new List<bool>();
            foreach (JsonElement disc in vis.GetProperty("VisibleDiscards").EnumerateArray())
            {
                visibleDiscards.Add(new AiVisibleDiscard(
                    disc.GetProperty("Seat").GetInt32(),
                    new TileId(disc.GetProperty("Tile").GetInt32()),
                    disc.GetProperty("IsRiichi").GetBoolean(),
                    disc.GetProperty("IsClaimed").GetBoolean()));
                tsumogiriFlags.Add(disc.GetProperty("IsTsumogiri").GetBoolean());
            }

            var dora = vis.GetProperty("VisibleDoraIndicators").EnumerateArray()
                .Select(x => new TileId(x.GetInt32())).ToArray();
            var scores = vis.GetProperty("Scores").EnumerateArray().Select(x => x.GetInt64()).ToArray();

            var legalActions = new List<LegalActionOption>();
            var facts = new List<BasicCandidateFacts>();
            foreach (JsonElement a in vis.GetProperty("LegalActions").EnumerateArray())
            {
                LegalActionKind kind = (LegalActionKind)Enum.Parse(
                    typeof(LegalActionKind),
                    a.GetProperty("Kind").GetString()!);
                TileId? tile = OptInt(a, "Tile") is int tv ? new TileId(tv) : (TileId?)null;
                string? optId = OptStr(a, "OptionId");
                TileId[] tiles = a.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                var opt = new LegalActionOption(kind, seat, tile, optId, tiles);
                legalActions.Add(opt);

                if (kind == LegalActionKind.Kan)
                {
                    BasicKanKind kk = (BasicKanKind)Enum.Parse(
                        typeof(BasicKanKind),
                        a.GetProperty("KanKind").GetString()!);
                    facts.Add(new BasicCandidateFacts(opt, kanKind: kk));
                }
                else if (kind == LegalActionKind.Other)
                {
                    string? ab = OptStr(a, "AbortiveDraw");
                    BasicAbortiveDrawKind? abKind = ab != null
                        ? (BasicAbortiveDrawKind)Enum.Parse(typeof(BasicAbortiveDrawKind), ab)
                        : (BasicAbortiveDrawKind?)null;
                    facts.Add(new BasicCandidateFacts(opt, abortiveDraw: abKind));
                }
            }

            bool[] seatRiichi = vis.GetProperty("SeatRiichi").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
            int[] closedKans = vis.GetProperty("ConcealedKanCounts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            TileId? lastDiscard = OptInt(vis, "LastDiscard") is int ld ? new TileId(ld) : (TileId?)null;
            var basic = new BasicAiContext(seat, seatRiichi[seat], lastDiscard, facts);

            var obs = new AiObservation(
                sessionId,
                new DecisionKey(roundId, seat, decisionId),
                controlEpoch,
                stateVersion,
                deadline,
                phase,
                vis.GetProperty("DealerSeat").GetInt32(),
                vis.GetProperty("RoundWind").GetInt32(),
                vis.GetProperty("RoundNumber").GetInt32(),
                vis.GetProperty("HonbaSticks").GetInt32(),
                vis.GetProperty("RiichiSticks").GetInt32(),
                vis.GetProperty("RemainingWallCount").GetInt32(),
                myHand,
                drawn,
                myMelds,
                visibleMelds,
                visibleDiscards,
                dora,
                scores,
                legalActions,
                basic);

            var ctx = new AiEncodingTableContext(
                discardTsumogiriFlags: tsumogiriFlags,
                seatRiichi: seatRiichi,
                concealedKanCounts: closedKans,
                selfFuriten: vis.GetProperty("SelfFuriten").GetBoolean(),
                activeTileMarkGroups: BuildMarkGroups(vis, roundId),
                roundNumber: obs.RoundNumber,
                honbaSticks: obs.HonbaSticks,
                riichiSticks: obs.RiichiSticks,
                phase: obs.Phase,
                lastDiscard: lastDiscard,
                characterId: vis.GetProperty("CharacterId").GetString(),
                characterTraitsVersion: vis.GetProperty("CharacterTraitsVersion").GetInt32(),
                isTakeoverSeat: vis.GetProperty("IsTakeoverSeat").GetBoolean());

            return (obs, ctx, ParseStyle(vis));
        }

        private static (
            AiCheatOpportunity Opportunity,
            ScoredCheatVisibleContext VisibleContext,
            int SpentThisRound,
            AiEncodingTableContext EncodingContext,
            AiCheatPolicy Policy,
            CharacterStyle Style)
            BuildCheatInput(JsonElement sample, JsonElement vis)
        {
            JsonElement binding = sample.GetProperty("host_binding");
            int seat = vis.GetProperty("ViewerSeat").GetInt32();
            string roundId = binding.GetProperty("round_id").GetString()!;
            long stateVersion = binding.GetProperty("state_version").GetInt64();
            long controlEpoch = binding.GetProperty("control_epoch").GetInt64();
            string? decisionId = OptStr(binding, "decision_id");
            long? decisionDeadline = OptLong(binding, "decision_deadline_millis");
            string? offerId = OptStr(binding, "offer_id");

            var markGroups = BuildMarkGroups(vis, roundId);
            var options = new List<AiCheatOption>();
            foreach (JsonElement o in vis.GetProperty("CheatOptions").EnumerateArray())
            {
                AiBeamSwapSlotFacts? targetSlot = null;
                string? slotKindStr = OptStr(o, "TargetSlotKind");
                int? slotIdx = OptInt(o, "TargetSlotIndex");
                if (slotKindStr != null && slotIdx.HasValue)
                {
                    targetSlot = new AiBeamSwapSlotFacts(
                        (AiBeamSwapSlotKind)Enum.Parse(typeof(AiBeamSwapSlotKind), slotKindStr),
                        slotIdx.Value);
                }

                TileId[] optTiles = o.GetProperty("TileIds").EnumerateArray()
                    .Select(x => new TileId(x.GetInt32())).ToArray();
                TileId? targetTile = OptInt(o, "TargetTileId") is int tt ? new TileId(tt) : (TileId?)null;

                options.Add(new AiCheatOption(
                    o.GetProperty("OptionId").GetString()!,
                    o.GetProperty("CapabilityId").GetString()!,
                    o.GetProperty("Cost").GetInt32(),
                    o.GetProperty("IsSafeDefault").GetBoolean(),
                    o.GetProperty("IsOfferChoice").GetBoolean(),
                    optTiles,
                    targetSlot,
                    o.GetProperty("TargetMarked").GetBoolean(),
                    targetTile));
            }

            var beamCands = new List<AiBeamSwapCandidateFacts>();
            foreach (JsonElement bc in vis.GetProperty("BeamCandidates").EnumerateArray())
            {
                var slot = new AiBeamSwapSlotFacts(
                    (AiBeamSwapSlotKind)Enum.Parse(typeof(AiBeamSwapSlotKind), bc.GetProperty("SlotKind").GetString()!),
                    bc.GetProperty("SlotIndex").GetInt32());
                beamCands.Add(new AiBeamSwapCandidateFacts(
                    slot,
                    bc.GetProperty("Marked").GetBoolean(),
                    OptInt(bc, "TileId")));
            }

            AiSleeveBloomDrawKind? sleeveDraw = OptStr(vis, "SleeveDrawKind") is string sdk
                ? (AiSleeveBloomDrawKind)Enum.Parse(typeof(AiSleeveBloomDrawKind), sdk)
                : (AiSleeveBloomDrawKind?)null;
            AiBeamSwapWindow? beamWin = OptStr(vis, "BeamWindow") is string bw
                ? (AiBeamSwapWindow)Enum.Parse(typeof(AiBeamSwapWindow), bw)
                : (AiBeamSwapWindow?)null;

            var opp = new AiCheatOpportunity(
                seat,
                roundId,
                stateVersion,
                controlEpoch,
                vis.GetProperty("CheatPoints").GetInt32(),
                vis.GetProperty("IsOfferChoice").GetBoolean(),
                options,
                decisionId: decisionId,
                decisionDeadlineMillis: decisionDeadline,
                offerId: offerId,
                sleeveDrawKind: sleeveDraw,
                sleeveFirstTileId: OptInt(vis, "SleeveFirstTileId") is int s1 ? new TileId(s1) : (TileId?)null,
                sleeveSecondTileId: OptInt(vis, "SleeveSecondTileId") is int s2 ? new TileId(s2) : (TileId?)null,
                sleeveThirdTileId: OptInt(vis, "SleeveThirdTileId") is int s3 ? new TileId(s3) : (TileId?)null,
                beamWindow: beamWin,
                beamCandidates: beamCands,
                markableHandTileIds: vis.GetProperty("MarkableHandTileIds").EnumerateArray()
                    .Select(x => new TileId(x.GetInt32())).ToArray(),
                activeTileMarkGroups: markGroups);

            var myHand = vis.GetProperty("MyHandTileIds").EnumerateArray()
                .Select(x => new TileId(x.GetInt32())).ToArray();
            TileId? drawn = OptInt(vis, "MyDrawnTileId") is int d ? new TileId(d) : (TileId?)null;

            var ownMelds = new List<AiVisibleMeld>();
            var visibleMelds = new List<AiVisibleMeld>();
            foreach (JsonElement m in vis.GetProperty("VisibleMelds").EnumerateArray())
            {
                int mSeat = m.GetProperty("Seat").GetInt32();
                bool isClosedKan = m.GetProperty("IsClosedKan").GetBoolean();
                if (mSeat != seat && isClosedKan)
                {
                    // Apply §6 G-01 projection rule (opponent closed kan never enters VisibleMelds).
                    continue;
                }

                var tiles = m.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                var meld = new AiVisibleMeld(mSeat, tiles);
                if (mSeat == seat)
                {
                    ownMelds.Add(meld);
                }
                else
                {
                    visibleMelds.Add(meld);
                }
            }

            var visibleDiscards = new List<AiVisibleDiscard>();
            var tsumogiriFlags = new List<bool>();
            foreach (JsonElement disc in vis.GetProperty("VisibleDiscards").EnumerateArray())
            {
                visibleDiscards.Add(new AiVisibleDiscard(
                    disc.GetProperty("Seat").GetInt32(),
                    new TileId(disc.GetProperty("Tile").GetInt32()),
                    disc.GetProperty("IsRiichi").GetBoolean(),
                    disc.GetProperty("IsClaimed").GetBoolean()));
                tsumogiriFlags.Add(disc.GetProperty("IsTsumogiri").GetBoolean());
            }

            bool[] seatRiichi = vis.GetProperty("SeatRiichi").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
            int[] closedKans = vis.GetProperty("ConcealedKanCounts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            var visCtx = new ScoredCheatVisibleContext(
                ownHandTileIds: myHand,
                ownDrawnTileId: drawn,
                ownMelds: ownMelds,
                visibleMelds: visibleMelds,
                visibleDiscards: visibleDiscards,
                visibleDoraIndicators: vis.GetProperty("VisibleDoraIndicators").EnumerateArray()
                    .Select(x => new TileId(x.GetInt32())).ToArray(),
                scores: vis.GetProperty("Scores").EnumerateArray().Select(x => x.GetInt64()).ToArray(),
                isRiichi: seatRiichi[seat],
                remainingWallCount: vis.GetProperty("RemainingWallCount").GetInt32(),
                dealerSeat: vis.GetProperty("DealerSeat").GetInt32(),
                roundWind: vis.GetProperty("RoundWind").GetInt32(),
                characterId: vis.GetProperty("CharacterId").GetString());

            var encCtx = new AiEncodingTableContext(
                discardTsumogiriFlags: tsumogiriFlags,
                seatRiichi: seatRiichi,
                concealedKanCounts: closedKans,
                selfFuriten: vis.GetProperty("SelfFuriten").GetBoolean(),
                activeTileMarkGroups: markGroups,
                roundNumber: vis.GetProperty("RoundNumber").GetInt32(),
                honbaSticks: vis.GetProperty("HonbaSticks").GetInt32(),
                riichiSticks: vis.GetProperty("RiichiSticks").GetInt32(),
                phase: (RoundPhase)Enum.Parse(typeof(RoundPhase), vis.GetProperty("Phase").GetString()!),
                lastDiscard: OptInt(vis, "LastDiscard") is int ld ? new TileId(ld) : (TileId?)null,
                characterId: vis.GetProperty("CharacterId").GetString(),
                characterTraitsVersion: vis.GetProperty("CharacterTraitsVersion").GetInt32(),
                isTakeoverSeat: vis.GetProperty("IsTakeoverSeat").GetBoolean());

            var policy = new AiCheatPolicy(
                enabled: vis.GetProperty("PolicyEnabled").GetBoolean(),
                maxSpendPerRound: vis.GetProperty("PolicyMaxSpendPerRound").GetInt32(),
                reservePoints: vis.GetProperty("PolicyReservePoints").GetInt32(),
                takeoverMaySpend: vis.GetProperty("PolicyTakeoverMaySpend").GetBoolean());

            int spent = vis.GetProperty("SpentThisRound").GetInt32();
            return (opp, visCtx, spent, encCtx, policy, ParseStyle(vis));
        }

        private static IReadOnlyList<AiTileMarkGroupFacts> BuildMarkGroups(JsonElement vis, string roundId)
        {
            int groupCount = vis.GetProperty("ActiveTileMarkGroupCount").GetInt32();
            var markedList = vis.GetProperty("ActiveMarkedTiles").EnumerateArray().ToList();
            if (groupCount == 0 && markedList.Count == 0)
            {
                return Array.Empty<AiTileMarkGroupFacts>();
            }

            // Build valid 4-tile groups for AiTileMarkGroupFacts, filling unused slots with unique
            // NotVisible tiles (which are ignored by the encoder and only count toward groupCount).
            var usedIds = new HashSet<int>(markedList.Select(m => m.GetProperty("TileId").GetInt32()));
            var result = new List<AiTileMarkGroupFacts>();
            int cursor = 0;
            int filler = 135;
            for (int g = 0; g < Math.Max(groupCount, (markedList.Count + 3) / 4); g++)
            {
                var groupTiles = new List<AiMarkedTileFacts>(4);
                for (int k = 0; k < 4; k++)
                {
                    if (cursor < markedList.Count)
                    {
                        JsonElement m = markedList[cursor++];
                        int tid = m.GetProperty("TileId").GetInt32();
                        AiTileMarkArea area = (AiTileMarkArea)Enum.Parse(
                            typeof(AiTileMarkArea),
                            m.GetProperty("Area").GetString()!);
                        int? mSeat = OptInt(m, "Seat");
                        AiRiverPositionFacts? river = area == AiTileMarkArea.Discard && mSeat.HasValue
                            ? new AiRiverPositionFacts(roundId, mSeat.Value, 0)
                            : null;
                        groupTiles.Add(new AiMarkedTileFacts(tid, area, mSeat, river));
                    }
                    else
                    {
                        while (usedIds.Contains(filler))
                        {
                            filler--;
                        }

                        usedIds.Add(filler);
                        groupTiles.Add(new AiMarkedTileFacts(filler, AiTileMarkArea.NotVisible));
                    }
                }

                result.Add(new AiTileMarkGroupFacts("grp-" + g, roundId, 1, 4, 2, false, groupTiles));
            }

            return result;
        }

        private static CharacterStyle ParseStyle(JsonElement vis)
        {
            double[] s = vis.GetProperty("CharacterStyle").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            return new CharacterStyle(s[0], s[1], s[2], s[3], s[4]);
        }

        private static void PreFillBuffers(AiEncodedBuffers buffers, float value)
        {
            Array.Fill(buffers.BoardFeatures, value);
            Array.Fill(buffers.LegalActionFeatures, value);
            Array.Fill(buffers.LegalActionMask, value);
            Array.Fill(buffers.CheatContext, value);
            Array.Fill(buffers.CharacterStyle, value);
            Array.Fill(buffers.CheatOptionFeatures, value);
            Array.Fill(buffers.CheatOptionMask, value);
        }

        private static void AssertAllBuffersZero(AiEncodedBuffers buffers)
        {
            Assert.All(buffers.BoardFeatures, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.LegalActionFeatures, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.LegalActionMask, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.CheatContext, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.CharacterStyle, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.CheatOptionFeatures, v => Assert.Equal(0.0f, v));
            Assert.All(buffers.CheatOptionMask, v => Assert.Equal(0.0f, v));
        }

        private static Dictionary<string, string> ComputeInputDigests(AiEncodedBuffers buffers)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["board_features"] = Sha256Le(buffers.BoardFeatures),
                ["legal_action_features"] = Sha256Le(buffers.LegalActionFeatures),
                ["legal_action_mask"] = Sha256Le(buffers.LegalActionMask),
                ["cheat_context"] = Sha256Le(buffers.CheatContext),
                ["character_style"] = Sha256Le(buffers.CharacterStyle),
                ["cheat_option_features"] = Sha256Le(buffers.CheatOptionFeatures),
                ["cheat_option_mask"] = Sha256Le(buffers.CheatOptionMask)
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

        private static int? OptInt(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : (int?)null;

        private static long? OptLong(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : (long?)null;

        private static string? OptStr(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static (string ManifestPath, string SamplesPath) LocateContractFiles()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string manifest = Path.Combine(dir.FullName, "tests", "ai-tensor-contract-v1", "manifest.v1.json");
                string samples = Path.Combine(dir.FullName, "tests", "ai-tensor-contract-v1", "samples.v1.json");
                if (File.Exists(manifest) && File.Exists(samples))
                {
                    return (manifest, samples);
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate tests/ai-tensor-contract-v1/");
        }
    }
}
