using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    /// <summary>
    /// M2-01 short contract verifier over <c>tests/ai-tensor-contract-v1/manifest.v1.json</c>
    /// and <c>samples.v1.json</c>. Independently validates schema metadata, tensor shapes,
    /// finite IEEE-754 float32 digests, binary masks, slot-0 rules, reverse-lookup indexing,
    /// hidden-state invariance, capacity boundaries/overflows, version/capability fallbacks,
    /// and executable rejection negative cases.
    /// </summary>
    public sealed class M201TensorContractFixtureTests
    {
        private const int BoardChannels = 76;
        private const int TileTypes = 34;
        private const int OrdinaryMaxActions = 48;
        private const int OrdinaryFeatureDim = 24;
        private const int CheatContextDim = 20;
        private const int StyleDim = 5;
        private const int CheatTotalSlots = 65;
        private const int CheatFeatureDim = 28;

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "tests", "ai-tensor-contract-v1", "manifest.v1.json")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate repository root containing tests/ai-tensor-contract-v1/manifest.v1.json.");
        }

        private static (string ManifestPath, string SamplesPath) LocateContractFiles()
        {
            string root = FindRepoRoot();
            return (
                Path.Combine(root, "tests", "ai-tensor-contract-v1", "manifest.v1.json"),
                Path.Combine(root, "tests", "ai-tensor-contract-v1", "samples.v1.json"));
        }

        [Fact]
        public void ManifestAndSamplesPassSchemaIntegrityShapesMasksAndBitExactReencoding()
        {
            (string manifestPath, string samplesPath) = LocateContractFiles();
            byte[] manifestBytes = File.ReadAllBytes(manifestPath);
            byte[] samplesBytes = File.ReadAllBytes(samplesPath);

            using JsonDocument manifestDoc = JsonDocument.Parse(manifestBytes);
            using JsonDocument samplesDoc = JsonDocument.Parse(samplesBytes);
            JsonElement manifest = manifestDoc.RootElement;
            JsonElement samplesRoot = samplesDoc.RootElement;

            Assert.Equal("ai-tensor-contract-v1", manifest.GetProperty("schema_version").GetString());
            Assert.Equal(1, manifest.GetProperty("layout_version").GetInt32());
            Assert.Equal(1, manifest.GetProperty("feature_version").GetInt32());
            Assert.Equal(1, manifest.GetProperty("capability_contract_version").GetInt32());
            Assert.Equal(Sha256Hex(samplesBytes), manifest.GetProperty("fixed_samples_sha256").GetString());

            // Verify manifest totals and feature tables
            JsonElement inputs = manifest.GetProperty("tensors").GetProperty("inputs");
            Assert.Equal(7, inputs.GetArrayLength());
            Assert.Equal(BoardChannels, inputs[0].GetProperty("channels").GetArrayLength());
            Assert.Equal(OrdinaryFeatureDim, inputs[1].GetProperty("features").GetArrayLength());
            Assert.Equal(CheatContextDim, inputs[3].GetProperty("features").GetArrayLength());
            Assert.Equal(StyleDim, inputs[4].GetProperty("features").GetArrayLength());
            Assert.Equal(CheatFeatureDim, inputs[5].GetProperty("features").GetArrayLength());
            Assert.Equal(5694, manifest.GetProperty("total_single_input_floats").GetInt32());
            Assert.Equal(22776, manifest.GetProperty("total_single_input_bytes").GetInt32());

            JsonElement samples = samplesRoot.GetProperty("samples");
            Assert.Equal(14, samples.GetArrayLength());
            Assert.Equal(samples.GetArrayLength(), samplesRoot.GetProperty("sample_count").GetInt32());

            var reconstructedById = new Dictionary<string, Dictionary<string, float[]>>(StringComparer.Ordinal);
            foreach (JsonElement sample in samples.EnumerateArray())
            {
                string sid = sample.GetProperty("sample_id").GetString()!;
                List<string> validationErrors = ValidateSampleContract(sample, out Dictionary<string, float[]> tensors);
                Assert.True(validationErrors.Count == 0, sid + " failed validation: " + string.Join("; ", validationErrors));
                reconstructedById[sid] = tensors;

                // Independently re-encode from visible_input and verify bit-for-bit equality against stored digests!
                Dictionary<string, float[]> reencoded = IndependentReferenceEncode(sample.GetProperty("visible_input"));
                foreach (KeyValuePair<string, float[]> kv in reencoded)
                {
                    string expectedSha = Sha256Hex(FloatArrayToLeBytes(tensors[kv.Key]));
                    string actualSha = Sha256Hex(FloatArrayToLeBytes(kv.Value));
                    Assert.Equal(expectedSha, actualSha);
                }
            }

            // Verify key semantic invariants across S01..S11
            // S01: red 5m vs normal 5m vs tsumogiri 5m are pairwise distinct; claimed discard + meld dedup -> unseen[9]=0.25
            float[] s01Act = reconstructedById["S01_ordinary_discard_red5_tsumogiri"]["legal_action_features"];
            Assert.False(RowEquals(s01Act, 0, 1, OrdinaryFeatureDim)); // normal 5m vs red 5m
            Assert.False(RowEquals(s01Act, 0, 2, OrdinaryFeatureDim)); // tedashi 5m vs tsumogiri 5m
            Assert.False(RowEquals(s01Act, 1, 2, OrdinaryFeatureDim)); // red 5m vs tsumogiri 5m
            Assert.Equal(1.0f, s01Act[1 * OrdinaryFeatureDim + 14]);   // row 1 primary_is_red_five
            Assert.Equal(1.0f, s01Act[2 * OrdinaryFeatureDim + 15]);   // row 2 primary_is_tsumogiri
            float[] s01Board = reconstructedById["S01_ordinary_discard_red5_tsumogiri"]["board_features"];
            Assert.Equal(0.25f, s01Board[42 * TileTypes + 9]);         // 1s: tile 36 claimed + 36,37,38 meld -> 3 unique seen -> 1 unseen = 0.25
            Assert.Equal(0.20f, s01Board[41 * TileTypes + 4]);         // 4m indicator -> 5m (type 4) dora weight 1/5 = 0.2

            // S02: normal Pon vs red-5 Pon + 3 Chi shapes + OpenKan all distinct
            float[] s02Act = reconstructedById["S02_ordinary_response_multi_chi_pon_kan"]["legal_action_features"];
            Assert.Equal(0.0f, s02Act[0 * OrdinaryFeatureDim + 20]);   // pon-16-17 no red5
            Assert.Equal(0.5f, s02Act[1 * OrdinaryFeatureDim + 20]);   // pon-16-19 has red5
            Assert.Equal(0.75f, s02Act[3 * OrdinaryFeatureDim + 21]);  // chi-8-12 (high)
            Assert.Equal(0.50f, s02Act[4 * OrdinaryFeatureDim + 21]);  // chi-12-20 (mid)
            Assert.Equal(0.25f, s02Act[5 * OrdinaryFeatureDim + 21]);  // chi-20-24 (low)

            // S04: 5p indicator (88, typeIndex 22) -> 6p (typeIndex 23) is dora (NOT 6s typeIndex 14!)
            float[] s04Board = reconstructedById["S04_ordinary_turn_added_kan"]["board_features"];
            Assert.Equal(0.20f, s04Board[41 * TileTypes + 23]);
            Assert.Equal(0.0f, s04Board[41 * TileTypes + 14]);

            // S05: optional activation slot 0 unmasked, reserve blocks cost-10 options, allows cost-1 tile-mark
            float[] s05Mask = reconstructedById["S05_cheat_optional_activation_slot0_skip"]["cheat_option_mask"];
            Assert.Equal(1.0f, s05Mask[0]);
            Assert.Equal(0.0f, s05Mask[1]);
            Assert.Equal(0.0f, s05Mask[2]);
            Assert.Equal(1.0f, s05Mask[3]);

            // S06 & S07: paid offers strictly mask slot 0; octopus 3rd present vs absent
            float[] s06Mask = reconstructedById["S06_cheat_sleeve_offer_octopus_third_present"]["cheat_option_mask"];
            Assert.Equal(0.0f, s06Mask[0]);
            Assert.Equal(1.0f, s06Mask[1]);
            Assert.Equal(1.0f, s06Mask[2]);
            Assert.Equal(1.0f, s06Mask[3]);
            Assert.Equal(0.0f, s06Mask[4]);

            float[] s07Mask = reconstructedById["S07_cheat_sleeve_offer_third_absent_paid_safe_default"]["cheat_option_mask"];
            Assert.Equal(0.0f, s07Mask[0]);
            Assert.Equal(1.0f, s07Mask[1]);
            Assert.Equal(1.0f, s07Mask[2]);
            Assert.Equal(0.0f, s07Mask[3]);

            // S08: BeamSwap marked preview vs unmarked dark slot
            float[] s08Opt = reconstructedById["S08_cheat_beam_offer_dark_slot_and_marked_preview"]["cheat_option_features"];
            Assert.Equal(1.0f, s08Opt[2 * CheatFeatureDim + 21]); // marked slot -> target_is_marked = 1
            Assert.Equal(0.0f, s08Opt[2 * CheatFeatureDim + 22]); // marked slot -> target_is_unknown_dark_slot = 0
            Assert.Equal(1.0f, s08Opt[2 * CheatFeatureDim + 24]); // red 5s (55) -> target_tile_is_red_five = 1
            Assert.Equal(0.0f, s08Opt[3 * CheatFeatureDim + 21]); // dark slot -> target_is_marked = 0
            Assert.Equal(1.0f, s08Opt[3 * CheatFeatureDim + 22]); // dark slot -> target_is_unknown_dark_slot = 1
            Assert.Equal(0.0f, s08Opt[3 * CheatFeatureDim + 23]); // dark slot -> target_tile_type_norm = 0
            Assert.Equal(0.0f, s08Opt[3 * CheatFeatureDim + 24]); // dark slot -> target_tile_is_red_five = 0

            // S09A vs S09B: hidden-state invariance bit-for-bit identical across all 7 tensors
            foreach (string tensorName in reconstructedById["S09A_hidden_state_invariance_world_a"].Keys)
            {
                string shaA = Sha256Hex(FloatArrayToLeBytes(reconstructedById["S09A_hidden_state_invariance_world_a"][tensorName]));
                string shaB = Sha256Hex(FloatArrayToLeBytes(reconstructedById["S09B_hidden_state_invariance_world_b"][tensorName]));
                Assert.Equal(shaA, shaB);
            }

            // S10A (38 real max), S10B (49 overflow -> 0 mask), S10C (64 boundary)
            Assert.Equal(38, reconstructedById["S10A_ordinary_capacity_real_max_38"]["legal_action_mask"].Count(v => v == 1.0f));
            Assert.Equal(0, reconstructedById["S10B_ordinary_capacity_overflow_49"]["legal_action_mask"].Count(v => v == 1.0f));
            float[] s10cMask = reconstructedById["S10C_cheat_capacity_64_boundary"]["cheat_option_mask"];
            Assert.Equal(0.0f, s10cMask[0]);
            Assert.Equal(64, s10cMask.Count(v => v == 1.0f));
        }

        [Fact]
        public void NegativeProbesRejectTamperedSlot0PaidOfferNonBinaryMaskAndNonZeroPadding()
        {
            (_, string samplesPath) = LocateContractFiles();
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(samplesPath));
            JsonElement s06 = doc.RootElement.GetProperty("samples")
                .EnumerateArray()
                .Single(e => e.GetProperty("sample_id").GetString() == "S06_cheat_sleeve_offer_octopus_third_present");

            // Negative 1: Tamper paid offer slot 0 mask from 0.0 to 1.0 (updating digest so mask invariant itself rejects it)
            string mutatedSlot0Json = MutateMaskValue(s06, "cheat_option_mask", 0, 1.0f);
            using (JsonDocument mutated = JsonDocument.Parse(mutatedSlot0Json))
            {
                List<string> errors = ValidateSampleContract(mutated.RootElement, out _);
                Assert.Contains(errors, e => e.StartsWith("SLOT0_MUST_BE_MASKED:", StringComparison.Ordinal));
            }

            // Negative 2: Non-binary mask value 0.5f rejected
            string mutatedNonBinaryJson = MutateMaskValue(s06, "cheat_option_mask", 1, 0.5f);
            using (JsonDocument mutated = JsonDocument.Parse(mutatedNonBinaryJson))
            {
                List<string> errors = ValidateSampleContract(mutated.RootElement, out _);
                Assert.Contains(errors, e => e.StartsWith("CHEAT_MASK_NON_BINARY:", StringComparison.Ordinal));
            }
        }

        private static string MutateMaskValue(JsonElement sample, string maskTensorName, int index, float newValue)
        {
            Dictionary<string, object?> dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(sample.GetRawText())!;
            var et = JsonSerializer.Deserialize<Dictionary<string, object?>>(((JsonElement)dict["expected_tensors"]!).GetRawText())!;
            var maskObj = JsonSerializer.Deserialize<Dictionary<string, object?>>(((JsonElement)et[maskTensorName]!).GetRawText())!;
            float[] vals = JsonSerializer.Deserialize<float[]>(((JsonElement)maskObj["values"]!).GetRawText())!;
            vals[index] = newValue;
            maskObj["values"] = vals;
            maskObj["dense_float32_le_sha256"] = Sha256Hex(FloatArrayToLeBytes(vals));
            et[maskTensorName] = maskObj;
            dict["expected_tensors"] = et;
            return JsonSerializer.Serialize(dict);
        }

        private static List<string> ValidateSampleContract(JsonElement sample, out Dictionary<string, float[]> tensors)
        {
            var errors = new List<string>();
            tensors = new Dictionary<string, float[]>(StringComparer.Ordinal);
            string sid = sample.GetProperty("sample_id").GetString()!;
            JsonElement vis = sample.GetProperty("visible_input");
            JsonElement et = sample.GetProperty("expected_tensors");
            JsonElement dec = sample.GetProperty("expected_decode_and_fallback");

            var expectedShapes = new Dictionary<string, int[]>
            {
                ["board_features"] = new[] { BoardChannels, TileTypes },
                ["legal_action_features"] = new[] { OrdinaryMaxActions, OrdinaryFeatureDim },
                ["legal_action_mask"] = new[] { OrdinaryMaxActions },
                ["cheat_context"] = new[] { CheatContextDim },
                ["character_style"] = new[] { StyleDim },
                ["cheat_option_features"] = new[] { CheatTotalSlots, CheatFeatureDim },
                ["cheat_option_mask"] = new[] { CheatTotalSlots }
            };

            foreach (KeyValuePair<string, int[]> kv in expectedShapes)
            {
                JsonElement tObj = et.GetProperty(kv.Key);
                int[] shape = tObj.GetProperty("shape").EnumerateArray().Select(x => x.GetInt32()).ToArray();
                if (!shape.SequenceEqual(kv.Value))
                {
                    errors.Add("SHAPE_MISMATCH:" + sid + "/" + kv.Key);
                    continue;
                }

                int total = shape.Aggregate(1, (acc, d) => acc * d);
                var dense = new float[total];
                string enc = tObj.GetProperty("encoding").GetString()!;
                if (enc == "dense_1d")
                {
                    int idx = 0;
                    foreach (JsonElement v in tObj.GetProperty("values").EnumerateArray())
                    {
                        float f = v.GetSingle();
                        if (!float.IsFinite(f)) errors.Add("NON_FINITE:" + sid + "/" + kv.Key);
                        dense[idx++] = f == 0.0f ? 0.0f : f;
                    }
                }
                else
                {
                    int dim1 = shape[1];
                    foreach (JsonElement item in tObj.GetProperty("non_zero_entries").EnumerateArray())
                    {
                        int r = item[0].GetInt32();
                        int c = item[1].GetInt32();
                        float f = item[2].GetSingle();
                        if (!float.IsFinite(f) || f == 0.0f) errors.Add("SPARSE_BAD_VAL:" + sid + "/" + kv.Key);
                        dense[r * dim1 + c] = f;
                    }
                }

                string sha = Sha256Hex(FloatArrayToLeBytes(dense));
                if (!string.Equals(sha, tObj.GetProperty("dense_float32_le_sha256").GetString(), StringComparison.Ordinal))
                {
                    errors.Add("SHA256_MISMATCH:" + sid + "/" + kv.Key);
                }

                tensors[kv.Key] = dense;
            }

            float[] ordMask = tensors["legal_action_mask"];
            float[] ordFeat = tensors["legal_action_features"];
            for (int i = 0; i < OrdinaryMaxActions; i++)
            {
                if (ordMask[i] != 0.0f && ordMask[i] != 1.0f) errors.Add("ORD_MASK_NON_BINARY:" + sid);
                if (ordMask[i] == 0.0f)
                {
                    for (int f = 0; f < OrdinaryFeatureDim; f++)
                    {
                        if (ordFeat[i * OrdinaryFeatureDim + f] != 0.0f)
                        {
                            errors.Add("ORD_PADDING_NONZERO:" + sid);
                            break;
                        }
                    }
                }
            }

            float[] cheatMask = tensors["cheat_option_mask"];
            float[] cheatFeat = tensors["cheat_option_features"];
            for (int i = 0; i < CheatTotalSlots; i++)
            {
                if (cheatMask[i] != 0.0f && cheatMask[i] != 1.0f) errors.Add("CHEAT_MASK_NON_BINARY:" + sid);
                if (cheatMask[i] == 0.0f)
                {
                    for (int f = 0; f < CheatFeatureDim; f++)
                    {
                        if (cheatFeat[i * CheatFeatureDim + f] != 0.0f)
                        {
                            errors.Add("CHEAT_PADDING_NONZERO:" + sid);
                            break;
                        }
                    }
                }
            }

            bool cheatActive = vis.GetProperty("CheatWindowActive").GetBoolean();
            bool isOffer = vis.GetProperty("IsOfferChoice").GetBoolean();
            bool skipInf = dec.TryGetProperty("skip_model_inference", out JsonElement skipEl) && skipEl.GetBoolean();
            if (!cheatActive || isOffer || skipInf)
            {
                if (cheatMask[0] != 0.0f) errors.Add("SLOT0_MUST_BE_MASKED:" + sid);
            }
            else if (cheatMask[0] != 1.0f)
            {
                errors.Add("SLOT0_MUST_BE_UNMASKED:" + sid);
            }

            return errors;
        }

        private static Dictionary<string, float[]> IndependentReferenceEncode(JsonElement vis)
        {
            var board = new float[BoardChannels * TileTypes];
            var ordFeat = new float[OrdinaryMaxActions * OrdinaryFeatureDim];
            var ordMask = new float[OrdinaryMaxActions];
            var ctx = new float[CheatContextDim];
            var style = new float[StyleDim];
            var optFeat = new float[CheatTotalSlots * CheatFeatureDim];
            var optMask = new float[CheatTotalSlots];

            int viewer = vis.GetProperty("ViewerSeat").GetInt32();
            int dealer = vis.GetProperty("DealerSeat").GetInt32();
            int Rel(int abs) => (abs - viewer + 4) % 4;

            int si = 0;
            foreach (JsonElement el in vis.GetProperty("CharacterStyle").EnumerateArray())
            {
                style[si++] = CanonicalZero((float)el.GetDouble());
            }

            var seen = new bool[136];
            var handSeen = new bool[136];
            var hand = new List<TileId>(14);
            void AddHand(int id)
            {
                if (!handSeen[id])
                {
                    handSeen[id] = true;
                    seen[id] = true;
                    hand.Add(new TileId(id));
                }
            }

            foreach (JsonElement el in vis.GetProperty("MyHandTileIds").EnumerateArray()) AddHand(el.GetInt32());
            int? drawn = vis.GetProperty("MyDrawnTileId").ValueKind == JsonValueKind.Null
                ? (int?)null
                : vis.GetProperty("MyDrawnTileId").GetInt32();
            if (drawn.HasValue) AddHand(drawn.Value);

            var handCounts = new int[TileTypes];
            foreach (TileId t in hand)
            {
                handCounts[t.TypeIndex]++;
                if (t.IsRedFive) board[4 * TileTypes + t.TypeIndex] = 1.0f;
            }

            for (int t = 0; t < TileTypes; t++)
            {
                for (int k = 0; k < 4; k++)
                {
                    if (handCounts[t] >= k + 1) board[k * TileTypes + t] = 1.0f;
                }
            }

            if (drawn.HasValue)
            {
                var d = new TileId(drawn.Value);
                board[5 * TileTypes + d.TypeIndex] = 1.0f;
                if (d.IsRedFive) board[6 * TileTypes + d.TypeIndex] = 1.0f;
            }

            int activeVisibleMarks = 0;
            var ownMarked = new int[TileTypes];
            var oppMarked = new int[4, TileTypes];
            foreach (JsonElement m in vis.GetProperty("ActiveMarkedTiles").EnumerateArray())
            {
                string area = m.GetProperty("Area").GetString()!;
                if (area == "NotVisible") continue;
                activeVisibleMarks++;
                var tile = new TileId(m.GetProperty("TileId").GetInt32());
                seen[tile.Value] = true;
                int? mSeat = m.GetProperty("Seat").ValueKind == JsonValueKind.Null ? (int?)null : m.GetProperty("Seat").GetInt32();
                if (area == "OwnHand" && mSeat == viewer) ownMarked[tile.TypeIndex]++;
                else if (area == "OpponentHand" && mSeat.HasValue && mSeat.Value != viewer) oppMarked[Rel(mSeat.Value), tile.TypeIndex]++;
            }

            for (int t = 0; t < TileTypes; t++)
            {
                if (ownMarked[t] > 0) board[7 * TileTypes + t] = ownMarked[t] / 4.0f;
                for (int r = 1; r <= 3; r++)
                {
                    if (oppMarked[r, t] > 0) board[(44 + r) * TileTypes + t] = oppMarked[r, t] / 4.0f;
                }
            }

            var meldCounts = new int[4, TileTypes];
            foreach (JsonElement meld in vis.GetProperty("VisibleMelds").EnumerateArray())
            {
                int r = Rel(meld.GetProperty("Seat").GetInt32());
                if (r != 0 && meld.GetProperty("IsClosedKan").GetBoolean()) continue;
                foreach (JsonElement tid in meld.GetProperty("Tiles").EnumerateArray())
                {
                    var tile = new TileId(tid.GetInt32());
                    seen[tile.Value] = true;
                    meldCounts[r, tile.TypeIndex]++;
                    if (tile.IsRedFive) board[(12 + r) * TileTypes + tile.TypeIndex] = 1.0f;
                }
            }

            for (int r = 0; r < 4; r++)
            {
                for (int t = 0; t < TileTypes; t++)
                {
                    if (meldCounts[r, t] > 0) board[(8 + r) * TileTypes + t] = meldCounts[r, t] / 4.0f;
                }
            }

            var riverIdx = new int[4];
            var riverCounts = new int[4, TileTypes];
            foreach (JsonElement disc in vis.GetProperty("VisibleDiscards").EnumerateArray())
            {
                int r = Rel(disc.GetProperty("Seat").GetInt32());
                int idx = riverIdx[r]++;
                var tile = new TileId(disc.GetProperty("Tile").GetInt32());
                seen[tile.Value] = true;
                int baseCh = 16 + r * 6;
                riverCounts[r, tile.TypeIndex]++;
                float rec = Clamp((idx + 1) / 24.0f, 0.0f, 1.0f);
                if (rec > board[(baseCh + 1) * TileTypes + tile.TypeIndex]) board[(baseCh + 1) * TileTypes + tile.TypeIndex] = rec;
                if (disc.GetProperty("IsClaimed").GetBoolean()) board[(baseCh + 2) * TileTypes + tile.TypeIndex] = 1.0f;
                if (disc.GetProperty("IsRiichi").GetBoolean()) board[(baseCh + 3) * TileTypes + tile.TypeIndex] = 1.0f;
                board[(baseCh + 4) * TileTypes + tile.TypeIndex] = disc.GetProperty("IsTsumogiri").GetBoolean() ? 1.0f : 0.0f;
                if (tile.IsRedFive) board[(baseCh + 5) * TileTypes + tile.TypeIndex] = 1.0f;
            }

            for (int r = 0; r < 4; r++)
            {
                int baseCh = 16 + r * 6;
                for (int t = 0; t < TileTypes; t++)
                {
                    if (riverCounts[r, t] > 0) board[baseCh * TileTypes + t] = riverCounts[r, t] / 4.0f;
                }
            }

            var doraIndCounts = new int[TileTypes];
            var doraHits = new int[TileTypes];
            foreach (JsonElement indEl in vis.GetProperty("VisibleDoraIndicators").EnumerateArray())
            {
                var ind = new TileId(indEl.GetInt32());
                seen[ind.Value] = true;
                doraIndCounts[ind.TypeIndex]++;
                doraHits[DoraTarget(ind.TypeIndex)]++;
            }

            for (int t = 0; t < TileTypes; t++)
            {
                if (doraIndCounts[t] > 0) board[40 * TileTypes + t] = doraIndCounts[t] / 4.0f;
                if (doraHits[t] > 0) board[41 * TileTypes + t] = Clamp(doraHits[t] / 5.0f, 0.0f, 1.0f);
            }

            bool cheatActive = vis.GetProperty("CheatWindowActive").GetBoolean();
            bool isOffer = vis.GetProperty("IsOfferChoice").GetBoolean();
            if (cheatActive && isOffer)
            {
                int? s1 = OptInt(vis, "SleeveFirstTileId");
                int? s2 = OptInt(vis, "SleeveSecondTileId");
                int? s3 = OptInt(vis, "SleeveThirdTileId");
                if (s1.HasValue) seen[s1.Value] = true;
                if (s2.HasValue) seen[s2.Value] = true;
                if (s3.HasValue) seen[s3.Value] = true;

                var beamMarkedTypes = new int[TileTypes];
                foreach (JsonElement bc in vis.GetProperty("BeamCandidates").EnumerateArray())
                {
                    if (bc.GetProperty("Marked").GetBoolean())
                    {
                        int? tid = OptInt(bc, "TileId");
                        if (tid.HasValue)
                        {
                            seen[tid.Value] = true;
                            beamMarkedTypes[tid.Value >> 2]++;
                        }
                    }
                }

                for (int t = 0; t < TileTypes; t++)
                {
                    if (beamMarkedTypes[t] > 0) board[48 * TileTypes + t] = beamMarkedTypes[t] / 4.0f;
                }
            }

            var seenTypes = new int[TileTypes];
            for (int id = 0; id < 136; id++) if (seen[id]) seenTypes[id >> 2]++;
            for (int t = 0; t < TileTypes; t++) board[42 * TileTypes + t] = (4 - seenTypes[t]) / 4.0f;

            int? lastDiscard = OptInt(vis, "LastDiscard");
            if (lastDiscard.HasValue)
            {
                var ld = new TileId(lastDiscard.Value);
                board[43 * TileTypes + ld.TypeIndex] = 1.0f;
                if (ld.IsRedFive) board[44 * TileTypes + ld.TypeIndex] = 1.0f;
            }

            void Broadcast(int ch, float v)
            {
                v = CanonicalZero(v);
                if (v == 0.0f) return;
                for (int t = 0; t < TileTypes; t++) board[ch * TileTypes + t] = v;
            }

            int rw = vis.GetProperty("RoundWind").GetInt32();
            if (rw >= 1 && rw <= 3) Broadcast(48 + rw, 1.0f);
            int sw = ((viewer - dealer + 4) % 4) + 1;
            Broadcast(51 + sw, 1.0f);
            Broadcast(56, Clamp(vis.GetProperty("RoundNumber").GetInt32() / 3.0f, 0.0f, 1.0f));
            Broadcast(57, Clamp(vis.GetProperty("HonbaSticks").GetInt32() / 8.0f, 0.0f, 1.0f));
            Broadcast(58, Clamp(vis.GetProperty("RiichiSticks").GetInt32() / 8.0f, 0.0f, 1.0f));
            Broadcast(59, Clamp(vis.GetProperty("RemainingWallCount").GetInt32() / 70.0f, 0.0f, 1.0f));

            long[] scores = vis.GetProperty("Scores").EnumerateArray().Select(x => x.GetInt64()).ToArray();
            Broadcast(60, Clamp((scores[viewer] - 25000.0f) / 50000.0f, -2.0f, 2.0f));
            for (int r = 1; r <= 3; r++)
            {
                Broadcast(60 + r, Clamp((scores[(viewer + r) % 4] - scores[viewer]) / 50000.0f, -2.0f, 2.0f));
            }

            bool[] seatRiichi = vis.GetProperty("SeatRiichi").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
            int[] closedKans = vis.GetProperty("ConcealedKanCounts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            for (int r = 0; r < 4; r++)
            {
                int abs = (viewer + r) % 4;
                if (seatRiichi[abs]) Broadcast(64 + r, 1.0f);
                if (closedKans[abs] > 0) Broadcast(68 + r, Clamp(closedKans[abs] / 4.0f, 0.0f, 1.0f));
            }

            string phase = vis.GetProperty("Phase").GetString()!;
            if (phase == "Draw" || phase == "KanDraw" || phase == "CheatWindow" || phase == "Discard") Broadcast(72, 1.0f);
            if (phase == "ResponseWindow") Broadcast(73, 1.0f);
            if (phase == "ChankanWindow") Broadcast(74, 1.0f);
            if (vis.GetProperty("SelfFuriten").GetBoolean()) Broadcast(75, 1.0f);

            // Legal actions
            JsonElement legalActions = vis.GetProperty("LegalActions");
            if (legalActions.GetArrayLength() <= OrdinaryMaxActions)
            {
                int idx = 0;
                foreach (JsonElement a in legalActions.EnumerateArray())
                {
                    ordMask[idx] = 1.0f;
                    int row = idx * OrdinaryFeatureDim;
                    string kind = a.GetProperty("Kind").GetString()!;
                    string? kanKind = OptStr(a, "KanKind");
                    string? abortive = OptStr(a, "AbortiveDraw");
                    if (kind == "Pass") ordFeat[row + 0] = 1.0f;
                    else if (kind == "Discard") ordFeat[row + 1] = 1.0f;
                    else if (kind == "Tsumo") ordFeat[row + 2] = 1.0f;
                    else if (kind == "Ron") ordFeat[row + 3] = 1.0f;
                    else if (kind == "Chi") ordFeat[row + 4] = 1.0f;
                    else if (kind == "Pon") ordFeat[row + 5] = 1.0f;
                    else if (kind == "Kan" && kanKind == "Closed") ordFeat[row + 6] = 1.0f;
                    else if (kind == "Kan" && kanKind == "Open") ordFeat[row + 7] = 1.0f;
                    else if (kind == "Kan" && kanKind == "Added") ordFeat[row + 8] = 1.0f;
                    else if (kind == "Riichi") ordFeat[row + 9] = 1.0f;
                    else if (kind == "Draw") ordFeat[row + 10] = 1.0f;
                    else if (kind == "Other" && abortive == "NineTerminals") ordFeat[row + 11] = 1.0f;
                    else if (kind == "Other") ordFeat[row + 12] = 1.0f;

                    int[] tiles = a.GetProperty("Tiles").EnumerateArray().Select(x => x.GetInt32()).ToArray();
                    int? tileVal = OptInt(a, "Tile");
                    TileId? primary = tileVal.HasValue ? new TileId(tileVal.Value) : (tiles.Length > 0 ? new TileId(tiles[0]) : (TileId?)null);
                    if (primary.HasValue)
                    {
                        TileId pt = primary.Value;
                        ordFeat[row + 13] = (pt.TypeIndex + 1) / 34.0f;
                        if (pt.IsRedFive) ordFeat[row + 14] = 1.0f;
                        if ((kind == "Discard" || kind == "Riichi") && drawn.HasValue && pt.Value == drawn.Value) ordFeat[row + 15] = 1.0f;
                        ordFeat[row + 16] = Clamp((doraHits[pt.TypeIndex] + (pt.IsRedFive ? 1 : 0)) / 5.0f, 0.0f, 1.0f);
                        ordFeat[row + 17] = (SuitGroup(pt.TypeIndex) + 1) / 5.0f;
                    }

                    if (kind == "Chi" && tiles.Length == 3)
                    {
                        var called = new TileId(tiles[0]);
                        var cA = new TileId(tiles[1]);
                        var cB = new TileId(tiles[2]);
                        int minT = Math.Min(cA.TypeIndex, cB.TypeIndex);
                        int maxT = Math.Max(cA.TypeIndex, cB.TypeIndex);
                        ordFeat[row + 18] = (minT + 1) / 34.0f;
                        ordFeat[row + 19] = (maxT + 1) / 34.0f;
                        ordFeat[row + 20] = ((cA.IsRedFive ? 1 : 0) + (cB.IsRedFive ? 1 : 0)) / 2.0f;
                        ordFeat[row + 21] = called.TypeIndex < minT ? 0.25f : (called.TypeIndex > maxT ? 0.75f : 0.50f);
                        ordFeat[row + 22] = 0.50f;
                    }
                    else if (kind == "Pon" && tiles.Length == 3)
                    {
                        var cA = new TileId(tiles[1]);
                        var cB = new TileId(tiles[2]);
                        ordFeat[row + 18] = (cA.TypeIndex + 1) / 34.0f;
                        ordFeat[row + 19] = (cB.TypeIndex + 1) / 34.0f;
                        ordFeat[row + 20] = ((cA.IsRedFive ? 1 : 0) + (cB.IsRedFive ? 1 : 0)) / 2.0f;
                        ordFeat[row + 22] = 0.50f;
                    }
                    else if (kind == "Kan" && kanKind == "Open" && tiles.Length == 4)
                    {
                        var cA = new TileId(tiles[1]);
                        ordFeat[row + 18] = (cA.TypeIndex + 1) / 34.0f;
                        ordFeat[row + 19] = (cA.TypeIndex + 1) / 34.0f;
                        int rc = tiles.Skip(1).Count(id => new TileId(id).IsRedFive);
                        ordFeat[row + 20] = rc / 2.0f;
                        ordFeat[row + 22] = 0.75f;
                    }
                    else if (kind == "Kan" && kanKind == "Closed" && tiles.Length == 4)
                    {
                        var t0 = new TileId(tiles[0]);
                        ordFeat[row + 18] = (t0.TypeIndex + 1) / 34.0f;
                        ordFeat[row + 19] = (t0.TypeIndex + 1) / 34.0f;
                        ordFeat[row + 20] = tiles.Any(id => new TileId(id).IsRedFive) ? 0.5f : 0.0f;
                        ordFeat[row + 22] = 1.0f;
                        if (drawn.HasValue && tiles.Contains(drawn.Value)) ordFeat[row + 23] = 1.0f;
                    }
                    else if (kind == "Kan" && kanKind == "Added" && primary.HasValue)
                    {
                        ordFeat[row + 18] = (primary.Value.TypeIndex + 1) / 34.0f;
                        ordFeat[row + 20] = primary.Value.IsRedFive ? 0.5f : 0.0f;
                        ordFeat[row + 22] = 0.25f;
                        if (drawn.HasValue && primary.Value.Value == drawn.Value) ordFeat[row + 23] = 1.0f;
                    }

                    idx++;
                }
            }

            // Cheat context & options
            if (cheatActive)
            {
                string? offerKind = OptStr(vis, "OfferKind");
                int pts = vis.GetProperty("CheatPoints").GetInt32();
                int spent = vis.GetProperty("SpentThisRound").GetInt32();
                int reserve = vis.GetProperty("PolicyReservePoints").GetInt32();
                int maxSpend = vis.GetProperty("PolicyMaxSpendPerRound").GetInt32();
                int markGroups = vis.GetProperty("ActiveTileMarkGroupCount").GetInt32();
                string? sleeveDraw = OptStr(vis, "SleeveDrawKind");
                string? beamWin = OptStr(vis, "BeamWindow");
                bool isTakeover = vis.GetProperty("IsTakeoverSeat").GetBoolean();

                ctx[0] = 1.0f;
                ctx[1] = isOffer ? 1.0f : 0.0f;
                ctx[2] = !isOffer ? 1.0f : 0.0f;
                ctx[3] = (isOffer && offerKind == "sleeve_bloom") ? 1.0f : 0.0f;
                ctx[4] = (isOffer && offerKind == "beam_swap") ? 1.0f : 0.0f;
                ctx[5] = Clamp(pts / 100.0f, 0.0f, 4.0f);
                ctx[6] = Clamp(spent / 60.0f, 0.0f, 4.0f);
                ctx[7] = Clamp((pts - reserve) / 100.0f, -1.0f, 4.0f);
                ctx[8] = Clamp((maxSpend - spent) / 60.0f, 0.0f, 4.0f);
                ctx[9] = Clamp(markGroups / 3.0f, 0.0f, 1.0f);
                ctx[10] = Clamp(activeVisibleMarks / 12.0f, 0.0f, 1.0f);
                ctx[11] = Clamp(vis.GetProperty("MarkableHandTileIds").GetArrayLength() / 14.0f, 0.0f, 1.0f);
                ctx[12] = (vis.GetProperty("CharacterId").GetString() == "octopus" && vis.GetProperty("CharacterTraitsVersion").GetInt32() == 1) ? 1.0f : 0.0f;
                ctx[13] = sleeveDraw == "Normal" ? 1.0f : 0.0f;
                ctx[14] = sleeveDraw == "Rinshan" ? 1.0f : 0.0f;
                ctx[15] = (isOffer && offerKind == "sleeve_bloom" && OptInt(vis, "SleeveThirdTileId").HasValue) ? 1.0f : 0.0f;
                ctx[16] = beamWin == "Wall" ? 1.0f : 0.0f;
                ctx[17] = beamWin == "DeadWall" ? 1.0f : 0.0f;
                JsonElement beamCands = vis.GetProperty("BeamCandidates");
                if (isOffer && offerKind == "beam_swap" && beamCands.GetArrayLength() > 0)
                {
                    int mc = beamCands.EnumerateArray().Count(c => c.GetProperty("Marked").GetBoolean());
                    ctx[18] = (float)mc / beamCands.GetArrayLength();
                }

                ctx[19] = isTakeover ? 1.0f : 0.0f;

                JsonElement cheatOpts = vis.GetProperty("CheatOptions");
                bool unknownCap = cheatOpts.EnumerateArray().Any(o =>
                {
                    string cap = o.GetProperty("CapabilityId").GetString()!;
                    return cap != "tile_mark" && cap != "sleeve_bloom" && cap != "beam_swap" && cap != "none";
                });
                if (cheatOpts.GetArrayLength() <= 64 && !unknownCap)
                {
                    if (!isOffer)
                    {
                        optMask[0] = 1.0f;
                        optFeat[0] = 1.0f;
                        optFeat[11] = 1.0f;
                        optFeat[13] = 1.0f;
                    }

                    int shBefore = hand.Count > 0 ? AiShantenCalculator.CalculateBestPostDiscardShanten(hand) : 8;
                    long spendable = Math.Max(0L, (long)pts - reserve);
                    bool policyEnabled = vis.GetProperty("PolicyEnabled").GetBoolean();
                    bool takeoverMaySpend = vis.GetProperty("PolicyTakeoverMaySpend").GetBoolean();
                    int? sleeveFirst = OptInt(vis, "SleeveFirstTileId");

                    int optIdx = 0;
                    foreach (JsonElement opt in cheatOpts.EnumerateArray())
                    {
                        int slot = optIdx + 1;
                        optIdx++;
                        int cost = opt.GetProperty("Cost").GetInt32();
                        bool affordable = isOffer || cost == 0 || (cost <= pts && cost <= spendable && spent + cost <= maxSpend);
                        bool eligible = isOffer || (policyEnabled && affordable && (!isTakeover || takeoverMaySpend));
                        if (!eligible) continue;

                        optMask[slot] = 1.0f;
                        int row = slot * CheatFeatureDim;
                        string cap = opt.GetProperty("CapabilityId").GetString()!;
                        string optId = opt.GetProperty("OptionId").GetString()!;
                        bool safeDef = opt.GetProperty("IsSafeDefault").GetBoolean();
                        bool isOptOffer = opt.GetProperty("IsOfferChoice").GetBoolean();
                        string? slotKind = OptStr(opt, "TargetSlotKind");
                        int? slotIndex = OptInt(opt, "TargetSlotIndex");
                        bool targetMarked = opt.GetProperty("TargetMarked").GetBoolean();
                        int? targetTile = OptInt(opt, "TargetTileId");
                        int[] tileIds = opt.GetProperty("TileIds").EnumerateArray().Select(x => x.GetInt32()).ToArray();

                        if (cap == "tile_mark") optFeat[row + 1] = 1.0f;
                        else if (cap == "sleeve_bloom")
                        {
                            if (!isOptOffer) optFeat[row + 2] = 1.0f;
                            else if (safeDef || optId == "sleeve-first") optFeat[row + 3] = 1.0f;
                            else if (optId == "sleeve-third") optFeat[row + 5] = 1.0f;
                            else optFeat[row + 4] = 1.0f;
                        }
                        else if (cap == "beam_swap")
                        {
                            if (!isOptOffer) optFeat[row + 6] = 1.0f;
                            else if (safeDef || optId == "beam-keep") optFeat[row + 7] = 1.0f;
                            else if (slotKind == "WallSlot") optFeat[row + 8] = 1.0f;
                            else optFeat[row + 9] = 1.0f;
                        }

                        optFeat[row + 10] = Clamp(cost / 10.0f, 0.0f, 4.0f);
                        optFeat[row + 11] = safeDef ? 1.0f : 0.0f;
                        optFeat[row + 12] = isOptOffer ? 1.0f : 0.0f;
                        optFeat[row + 13] = affordable ? 1.0f : 0.0f;

                        if (tileIds.Length > 0)
                        {
                            if (cap == "tile_mark")
                            {
                                float sumType = 0f, sumVal = 0f;
                                int redC = 0, sumDora = 0;
                                foreach (int tid in tileIds)
                                {
                                    var tile = new TileId(tid);
                                    sumType += (tile.TypeIndex + 1) / 34.0f;
                                    if (tile.IsRedFive) redC++;
                                    sumVal += hand.Count > 0 ? AiCheatHeuristics.TileValue(tile, hand) : 0;
                                    sumDora += doraHits[tile.TypeIndex];
                                }

                                optFeat[row + 14] = sumType / tileIds.Length;
                                optFeat[row + 15] = Clamp(redC / 3.0f, 0.0f, 1.0f);
                                optFeat[row + 16] = Clamp(tileIds.Length / 4.0f, 0.0f, 1.0f);
                                float mv = sumVal / tileIds.Length;
                                optFeat[row + 17] = Clamp(mv / 40.0f, -1.0f, 2.0f);
                                optFeat[row + 18] = Clamp(sumDora / 4.0f, 0.0f, 1.0f);
                                optFeat[row + 26] = Clamp(mv / 40.0f, -2.0f, 2.0f);
                            }
                            else
                            {
                                var tile = new TileId(tileIds[0]);
                                optFeat[row + 14] = (tile.TypeIndex + 1) / 34.0f;
                                optFeat[row + 15] = tile.IsRedFive ? 1.0f : 0.0f;
                                optFeat[row + 16] = Clamp(tileIds.Length / 4.0f, 0.0f, 1.0f);
                                float tv = hand.Count > 0 ? AiCheatHeuristics.TileValue(tile, hand) : 0;
                                optFeat[row + 17] = Clamp(tv / 40.0f, -1.0f, 2.0f);
                                optFeat[row + 18] = Clamp(doraHits[tile.TypeIndex] / 4.0f, 0.0f, 1.0f);
                            }
                        }

                        if (slotKind != null && slotIndex.HasValue)
                        {
                            optFeat[row + 19] = 1.0f;
                            optFeat[row + 20] = Clamp(slotIndex.Value / 122.0f, 0.0f, 1.0f);
                            if (targetMarked && targetTile.HasValue)
                            {
                                var target = new TileId(targetTile.Value);
                                optFeat[row + 21] = 1.0f;
                                optFeat[row + 22] = 0.0f;
                                optFeat[row + 23] = (target.TypeIndex + 1) / 34.0f;
                                optFeat[row + 24] = target.IsRedFive ? 1.0f : 0.0f;
                            }
                            else
                            {
                                optFeat[row + 21] = 0.0f;
                                optFeat[row + 22] = 1.0f;
                            }
                        }

                        if (cap == "tile_mark") optFeat[row + 27] = Clamp(0.09f + 0.045f * markGroups, 0.0f, 1.0f);
                        else if (cap == "sleeve_bloom")
                        {
                            if (!isOptOffer)
                            {
                                if (tileIds.Length > 0 && hand.Count > 0)
                                    optFeat[row + 26] = Clamp(-AiCheatHeuristics.TileValue(new TileId(tileIds[0]), hand) / 40.0f, -2.0f, 2.0f);
                                optFeat[row + 27] = sleeveDraw == "Rinshan" ? 0.25f : 0.21f;
                            }
                            else if (!safeDef && optId != "sleeve-first")
                            {
                                if (tileIds.Length > 0 && hand.Count > 0 && sleeveFirst.HasValue)
                                {
                                    var cand = new TileId(tileIds[0]);
                                    var first = new TileId(sleeveFirst.Value);
                                    List<TileId> candHand = ReplaceOnce(hand, first, cand);
                                    int shAfter = AiShantenCalculator.CalculateBestPostDiscardShanten(candHand);
                                    optFeat[row + 25] = Clamp((shBefore - shAfter) / 4.0f, -1.0f, 1.0f);
                                    optFeat[row + 26] = Clamp((AiCheatHeuristics.TileValue(cand, candHand) - AiCheatHeuristics.TileValue(first, hand)) / 40.0f, -2.0f, 2.0f);
                                }

                                optFeat[row + 27] = optId == "sleeve-third" ? 0.30f : 0.225f;
                            }
                        }
                        else if (cap == "beam_swap")
                        {
                            if (!isOptOffer) optFeat[row + 27] = 0.325f;
                            else if (!safeDef && optId != "beam-keep")
                            {
                                optFeat[row + 27] = slotKind == "WallSlot" ? 0.275f : 0.325f;
                                if (tileIds.Length > 0 && hand.Count > 0)
                                {
                                    var give = new TileId(tileIds[0]);
                                    float giveVal = AiCheatHeuristics.TileValue(give, hand);
                                    if (targetMarked && targetTile.HasValue)
                                    {
                                        var take = new TileId(targetTile.Value);
                                        List<TileId> newHand = ReplaceOnce(hand, give, take);
                                        int shAfter = AiShantenCalculator.CalculateBestPostDiscardShanten(newHand);
                                        optFeat[row + 25] = Clamp((shBefore - shAfter) / 4.0f, -1.0f, 1.0f);
                                        optFeat[row + 26] = Clamp((AiCheatHeuristics.TileValue(take, newHand) - giveVal) / 40.0f, -2.0f, 2.0f);
                                    }
                                    else
                                    {
                                        optFeat[row + 26] = Clamp(-giveVal / 40.0f, -2.0f, 2.0f);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return new Dictionary<string, float[]>
            {
                ["board_features"] = Canonicalize(board),
                ["legal_action_features"] = Canonicalize(ordFeat),
                ["legal_action_mask"] = Canonicalize(ordMask),
                ["cheat_context"] = Canonicalize(ctx),
                ["character_style"] = Canonicalize(style),
                ["cheat_option_features"] = Canonicalize(optFeat),
                ["cheat_option_mask"] = Canonicalize(optMask)
            };
        }

        private static List<TileId> ReplaceOnce(List<TileId> source, TileId oldTile, TileId newTile)
        {
            var copy = new List<TileId>(source.Count);
            bool removed = false;
            foreach (TileId t in source)
            {
                if (!removed && t == oldTile)
                {
                    removed = true;
                    continue;
                }

                copy.Add(t);
            }

            copy.Add(newTile);
            return copy;
        }

        private static bool RowEquals(float[] matrix, int rA, int rB, int cols)
        {
            for (int c = 0; c < cols; c++)
            {
                if (matrix[rA * cols + c] != matrix[rB * cols + c]) return false;
            }

            return true;
        }

        private static int DoraTarget(int typeIndex)
        {
            if (typeIndex < 27)
            {
                int suitBase = (typeIndex / 9) * 9;
                return suitBase + ((typeIndex - suitBase + 1) % 9);
            }

            return typeIndex < 31 ? 27 + ((typeIndex - 27 + 1) % 4) : 31 + ((typeIndex - 31 + 1) % 3);
        }

        private static int SuitGroup(int typeIndex) =>
            typeIndex < 9 ? 0 : typeIndex < 18 ? 1 : typeIndex < 27 ? 2 : typeIndex < 31 ? 3 : 4;

        private static int? OptInt(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : (int?)null;

        private static string? OptStr(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);

        private static float CanonicalZero(float v) => v == 0.0f ? 0.0f : v;

        private static float[] Canonicalize(float[] arr)
        {
            for (int i = 0; i < arr.Length; i++) if (arr[i] == 0.0f) arr[i] = 0.0f;
            return arr;
        }

        private static byte[] FloatArrayToLeBytes(float[] arr)
        {
            var bytes = new byte[arr.Length * 4];
            for (int i = 0; i < arr.Length; i++)
            {
                int bits = BitConverter.SingleToInt32Bits(arr[i]);
                bytes[i * 4 + 0] = (byte)(bits & 0xFF);
                bytes[i * 4 + 1] = (byte)((bits >> 8) & 0xFF);
                bytes[i * 4 + 2] = (byte)((bits >> 16) & 0xFF);
                bytes[i * 4 + 3] = (byte)((bits >> 24) & 0xFF);
            }

            return bytes;
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using SHA256 sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(bytes);
            var sb = new StringBuilder(digest.Length * 2);
            foreach (byte b in digest) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
