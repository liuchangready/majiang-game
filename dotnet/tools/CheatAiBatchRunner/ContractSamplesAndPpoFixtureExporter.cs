using System.Globalization;
using System.Text.Json;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal static class ContractSamplesAndPpoFixtureExporter
{
    public static int RunDatasetSelfTest()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "m204-selftest-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        try
        {
            var zeroInputs = new AiEncodedInputsSnapshot(
                new float[AiFeatureEncoder.BoardLength],
                new float[AiFeatureEncoder.LegalActionFeaturesLength],
                new float[AiFeatureEncoder.LegalActionMaskLength],
                new float[AiFeatureEncoder.CheatContextDim],
                new float[AiFeatureEncoder.StyleDim],
                new float[AiFeatureEncoder.CheatOptionFeaturesLength],
                new float[AiFeatureEncoder.CheatOptionMaskLength]);
            zeroInputs.LegalActionMask[0] = 1.0f;
            zeroInputs.LegalActionMask[1] = 1.0f;
            zeroInputs.LegalActionFeatures[0] = 1.0f;
            zeroInputs.LegalActionFeatures[24] = 1.0f;

            var collector = new DatasetEpisodeCollector();
            // 1. Same request submitted, reconciled, and replayed -> deduplicated to 1 row with Replayed=true.
            collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st", 0, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                10L, null, null, 1L, 0L, "dec-1", "", "", "req-dup-1", "ORD|room-st|round-st|0|10",
                LocalAiProfiles.Basic, LocalAiProfiles.Basic, "teacher", "baseline-basic@heuristic-v1",
                2, 0, "discard-0", "mahjong", 0,
                "pending", false, "Pending", false, "", "", false, false, false, false, false,
                false, 0.0f, false, 0.0f, true, zeroInputs));
            collector.OnRequestReconciled(new LocalAiDatasetReconcileTrace(
                "room-st", "round-st", 0, AiEncodingWindowKind.Ordinary, "ORD|room-st|round-st|0|10",
                "req-dup-1", true, "Replayed", "", 11L, 5L));
            collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st", 0, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                10L, 11L, 5L, 1L, 0L, "dec-1", "", "", "req-dup-1", "ORD|room-st|round-st|0|10",
                LocalAiProfiles.Basic, LocalAiProfiles.Basic, "teacher", "baseline-basic@heuristic-v1",
                2, 0, "discard-0", "mahjong", 0,
                "accepted", true, "Replayed", true, "", "", false, false, false, false, false,
                false, 0.0f, false, 0.0f, true, zeroInputs));

            // 2. Rejected, soft-timeout, and authoritative-timeout rows -> all bc_eligible=0, bc_label_index=-1.
            collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st", 1, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                12L, 12L, null, 1L, 0L, "dec-2", "", "", "req-rej-2", "ORD|room-st|round-st|1|12",
                LocalAiProfiles.Basic, LocalAiProfiles.Basic, "teacher", "baseline-basic@heuristic-v1",
                2, 1, "discard-4", "mahjong", 0,
                "rejected", false, "Rejected", false, "STALE_STATE", "", false, false, false, true, false,
                false, 0.0f, false, 0.0f, true, zeroInputs));
            collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st", 2, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                13L, 14L, 6L, 1L, 0L, "dec-3", "", "", "req-soft-3", "ORD|room-st|round-st|2|13",
                LocalAiProfiles.ModelInference, LocalAiProfiles.ModelInference, "fallback", "model@v1",
                2, 0, "discard-0", "mahjong", 0,
                "soft_timeout", true, "Accepted", false, "SOFT_TIMEOUT", "SOFT_TIMEOUT", true, true, false, false, false,
                false, 0.0f, false, 0.0f, true, zeroInputs));
            collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st", 3, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                14L, 15L, 7L, 1L, 0L, "dec-4", "", "", "req-to-4", "",
                LocalAiProfiles.Basic, LocalAiProfiles.Basic, "fallback", "baseline-basic@heuristic-v1",
                0, -1, "timeout-default", "mahjong", 0,
                "authoritative_timeout", false, "Accepted", false, "TIMEOUT", "AUTHORITATIVE_TIMEOUT", true, false, true, false, false,
                false, 0.0f, false, 0.0f, false, null));

            // 3. Pending model step (e.g., MailboxFull non-admission) retried & accepted -> single row preserving log_prob/value!
            var ppoCollector = new DatasetEpisodeCollector();
            ppoCollector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st-ppo", 0, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                20L, null, null, 1L, 0L, "dec-5", "", "", "req-mb-5", "ORD|room-st|round-st-ppo|0|20",
                LocalAiProfiles.ModelInference, LocalAiProfiles.ModelInference, "model", "model@v1",
                2, 0, "discard-0", "mahjong", 0,
                "pending", false, "MailboxFull", false, "MAILBOX_FULL", "", false, false, false, false, false,
                true, -0.35f, true, 0.42f, true, zeroInputs));
            ppoCollector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st-ppo", 0, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                20L, 21L, 8L, 1L, 0L, "dec-5", "", "", "req-mb-5", "ORD|room-st|round-st-ppo|0|20",
                LocalAiProfiles.ModelInference, LocalAiProfiles.ModelInference, "model", "model@v1",
                2, 0, "discard-0", "mahjong", 0,
                "accepted", true, "Accepted", false, "", "", false, false, false, false, false,
                true, -0.35f, true, 0.42f, true, zeroInputs));

            // 4. Cold recovery sourceless reconcile -> diagnostic row with no PPO/BC leakage.
            ppoCollector.OnRequestReconciled(new LocalAiDatasetReconcileTrace(
                "room-st", "round-st-ppo", 1, AiEncodingWindowKind.CheatOptionalActivation, "CHT|room-st|round-st-ppo|1|30",
                "req-cold-6", true, "Replayed", "", 31L, 9L));

            // 5. Soft timeout fallback + authoritative rejection -> retains multi-fault diagnostic flags & truncates PPO.
            ppoCollector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st-ppo", 0, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                22L, 23L, null, 1L, 0L, "dec-7", "", "", "req-soft-rej-7", "ORD|room-st|round-st-ppo|0|22",
                LocalAiProfiles.ModelInference, LocalAiProfiles.ModelInference, "fallback", "model@v1",
                2, 0, "discard-0", "mahjong", 0,
                "soft_timeout", false, "Rejected", false, "STALE_STATE", "SOFT_TIMEOUT", true, true, false, true, false,
                false, 0.0f, false, 0.0f, true, zeroInputs));

            // 6. Capacity overflow fallback + authoritative rejection -> retains multi-fault diagnostic flags with zero eligibility.
            ppoCollector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                "room-st", "round-st-ppo", 2, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                24L, 24L, null, 1L, 0L, "dec-8", "", "", "req-ovf-rej-8", "ORD|room-st|round-st-ppo|2|24",
                LocalAiProfiles.ModelInference, LocalAiProfiles.ModelInference, "fallback", "model@v1",
                2, -1, "overflow-fallback", "mahjong", 0,
                "capacity_overflow_fallback", false, "Rejected", false, "STALE_STATE", "ORDINARY_CAPACITY_OVERFLOW", true, false, false, true, true,
                false, 0.0f, false, 0.0f, false, null));

            var seatMeta = Enumerable.Range(0, 4).Select(s => (object)new { seat = s, profile_id = LocalAiProfiles.Basic }).ToArray();
            using var exporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = tempDir,
                RulesetVersion = "v5-riichi-standard-1",
                RulesetVersionNumber = 1,
                ShardMaxSamples = 100,
                TrainRatio = 1.0,
                ValRatio = 0.0,
                TestRatio = 0.0,
                AiCheatsEnabled = false,
                ExportMode = "self-test",
                SeatMetadata = seatMeta,
                OverrideSplit = "train",
            });
            exporter.AddEpisode(
                "round-st", "base-0x0000000000000001", "self-test", "pair-st", 0, "self-test", "0x0000000000000001",
                new[] { "0x01", "0x02", "0x03", "0x04" },
                null, true, collector);
            exporter.AddEpisode(
                "round-st-ppo", "base-0x0000000000000002", "self-test", "pair-st", 0, "self-test", "0x0000000000000002",
                new[] { "0x01", "0x02", "0x03", "0x04" },
                new LocalRoundSummary(
                    roomId: "room-st",
                    roundId: "round-st-ppo",
                    finished: true,
                    phase: "RoundEnded",
                    stateVersion: 31L,
                    outcomeCode: "EXHAUSTIVE_DRAW",
                    winnerSeat: -1,
                    loserSeat: -1,
                    finalScores: new long[] { 25000, 25000, 25000, 25000 },
                    remainingRiichiSticks: 0,
                    wallAssignedCount: 136,
                    wallConserved: true,
                    conservationErrors: Array.Empty<string>(),
                    cheatBalances: new[] { 120, 120, 120, 120 },
                    cheatUsage: Array.Empty<LocalCheatUsage>()),
                true,
                ppoCollector);
            DatasetPublishResult pub = exporter.CommitAndPublish();
            if (pub.TotalSamples != 8 || pub.BcEligibleSamples != 1 || pub.PpoValidSteps != 0 ||
                pub.ReplayedDeduplicatedCount != 3 || pub.RejectedSamples != 3 ||
                pub.SoftTimeoutSamples != 2 || pub.AuthoritativeTimeoutSamples != 1)
            {
                Console.Error.WriteLine("FAIL dataset self-test unexpected counts.");
                return 1;
            }

            if (!VerifyAtomicPpoSidecarCommitBoundary(tempDir))
            {
                return 1;
            }

            // 7. Hard --shard-max-samples boundary: flush prior shard BEFORE adding an episode that would exceed the cap,
            //    keeping single episodes intact, preserving exact boundary (3 + 2 == 5), and preserving PPO indices.
            string hardCapDir = Path.Combine(tempDir, "hard-cap-pos");
            using (var capExporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = hardCapDir,
                RulesetVersion = "v5-riichi-standard-1",
                RulesetVersionNumber = 1,
                ShardMaxSamples = 5,
                TrainRatio = 1.0,
                ValRatio = 0.0,
                TestRatio = 0.0,
                AiCheatsEnabled = false,
                ExportMode = "self-test-hard-cap",
                SeatMetadata = seatMeta,
                OverrideSplit = "train",
            }))
            {
                static DatasetEpisodeCollector MakeTeacherEpisode(string roundId, int count)
                {
                    var z = new AiEncodedInputsSnapshot(
                        new float[AiFeatureEncoder.BoardLength],
                        new float[AiFeatureEncoder.LegalActionFeaturesLength],
                        new float[AiFeatureEncoder.LegalActionMaskLength],
                        new float[AiFeatureEncoder.CheatContextDim],
                        new float[AiFeatureEncoder.StyleDim],
                        new float[AiFeatureEncoder.CheatOptionFeaturesLength],
                        new float[AiFeatureEncoder.CheatOptionMaskLength]);
                    z.LegalActionMask[0] = 1.0f;
                    var c = new DatasetEpisodeCollector();
                    for (int k = 0; k < count; k++)
                    {
                        c.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                            "room-cap", roundId, k % 4, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                            10L + k, 11L + k, 1L + k, 1L, 0L, $"dec-{roundId}-{k}", "", "", $"req-{roundId}-{k}",
                            $"ORD|room-cap|{roundId}|{k % 4}|{10L + k}",
                            LocalAiProfiles.Basic, LocalAiProfiles.Basic, "teacher", "baseline-basic@heuristic-v1",
                            1, 0, "discard-0", "mahjong", 0,
                            "accepted", true, "Accepted", false, "", "", false, false, false, false, false,
                            false, 0.0f, false, 0.0f, true, z));
                    }
                    return c;
                }

                // Ep1: 3 rows; Ep2: 2 rows -> 3+2=5 (exact boundary, fits in shard 0 and flushes)
                capExporter.AddEpisode("ep-1", "base-0x0000000000000011", "self-test", "", 0, "self-test", "0x0000000000000011",
                    new[] { "0x01", "0x02", "0x03", "0x04" }, null, true, MakeTeacherEpisode("ep-1", 3));
                capExporter.AddEpisode("ep-2", "base-0x0000000000000012", "self-test", "", 0, "self-test", "0x0000000000000012",
                    new[] { "0x01", "0x02", "0x03", "0x04" }, null, true, MakeTeacherEpisode("ep-2", 2));
                // Ep3: 3 rows -> shard 1 has 3; Ep4: 3 rows -> 3+3=6 > 5 -> must flush shard 1 first, Ep4 goes to shard 2!
                capExporter.AddEpisode("ep-3", "base-0x0000000000000013", "self-test", "", 0, "self-test", "0x0000000000000013",
                    new[] { "0x01", "0x02", "0x03", "0x04" }, null, true, MakeTeacherEpisode("ep-3", 3));
                capExporter.AddEpisode("ep-4", "base-0x0000000000000014", "self-test", "", 0, "self-test", "0x0000000000000014",
                    new[] { "0x01", "0x02", "0x03", "0x04" }, null, true, MakeTeacherEpisode("ep-4", 3));

                DatasetPublishResult capPub = capExporter.CommitAndPublish();
                if (capPub.TotalEpisodes != 4 || capPub.TotalSamples != 11 || capPub.BcEligibleSamples != 11 || capPub.ShardCount != 3)
                {
                    Console.Error.WriteLine($"FAIL hard-cap positive counts: episodes={capPub.TotalEpisodes} samples={capPub.TotalSamples} shards={capPub.ShardCount}");
                    return 1;
                }

                using JsonDocument capManifest = JsonDocument.Parse(File.ReadAllBytes(capPub.ManifestPath));
                int[] counts = capManifest.RootElement.GetProperty("shards").EnumerateArray()
                    .Select(s => s.GetProperty("sample_count").GetInt32()).ToArray();
                if (!counts.SequenceEqual(new[] { 5, 3, 3 }) || counts.Any(c => c > 5))
                {
                    Console.Error.WriteLine("FAIL hard-cap shard counts mismatch: " + string.Join(",", counts));
                    return 1;
                }
            }

            // 8. Negative hard-cap: single episode exceeding ShardMaxSamples must fail-closed without publishing output.
            string negCapDir = Path.Combine(tempDir, "hard-cap-neg");
            bool threwHardCap = false;
            using (var negExporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = negCapDir,
                RulesetVersion = "v5-riichi-standard-1",
                RulesetVersionNumber = 1,
                ShardMaxSamples = 2,
                TrainRatio = 1.0,
                ValRatio = 0.0,
                TestRatio = 0.0,
                AiCheatsEnabled = false,
                ExportMode = "self-test-hard-cap-neg",
                SeatMetadata = seatMeta,
                OverrideSplit = "train",
            }))
            {
                var zNeg = new AiEncodedInputsSnapshot(
                    new float[AiFeatureEncoder.BoardLength],
                    new float[AiFeatureEncoder.LegalActionFeaturesLength],
                    new float[AiFeatureEncoder.LegalActionMaskLength],
                    new float[AiFeatureEncoder.CheatContextDim],
                    new float[AiFeatureEncoder.StyleDim],
                    new float[AiFeatureEncoder.CheatOptionFeaturesLength],
                    new float[AiFeatureEncoder.CheatOptionMaskLength]);
                zNeg.LegalActionMask[0] = 1.0f;
                var negCol = new DatasetEpisodeCollector();
                for (int k = 0; k < 3; k++)
                {
                    negCol.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                        "room-neg", "ep-neg", k, "Discard", AiEncodingWindowKind.Ordinary, "ordinary",
                        10L + k, 11L + k, 1L + k, 1L, 0L, $"dec-neg-{k}", "", "", $"req-neg-{k}",
                        $"ORD|room-neg|ep-neg|{k}|{10L + k}",
                        LocalAiProfiles.Basic, LocalAiProfiles.Basic, "teacher", "baseline-basic@heuristic-v1",
                        1, 0, "discard-0", "mahjong", 0,
                        "accepted", true, "Accepted", false, "", "", false, false, false, false, false,
                        false, 0.0f, false, 0.0f, true, zNeg));
                }

                try
                {
                    negExporter.AddEpisode("ep-neg", "base-0x0000000000000021", "self-test", "", 0, "self-test", "0x0000000000000021",
                        new[] { "0x01", "0x02", "0x03", "0x04" }, null, true, negCol);
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("exceeding hard shard cap", StringComparison.Ordinal))
                {
                    threwHardCap = true;
                }
            }
            if (!threwHardCap || Directory.Exists(negCapDir))
            {
                Console.Error.WriteLine($"FAIL hard-cap negative: threw={threwHardCap}, dirExists={Directory.Exists(negCapDir)}");
                return 1;
            }

            Console.WriteLine("PASS dataset self-test: samples=8 bcEligible=1 ppoValid=0 replayedDedup=3 rejected=3 softTimeout=2 authTimeout=1 atomicSidecarCommit=pass hardCapPos=[5,3,3] hardCapNeg=rejected");
            return 0;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static bool VerifyAtomicPpoSidecarCommitBoundary(string tempDir)
    {
        var seatMeta = Enumerable.Range(0, 4).Select(s => (object)new { seat = s, profile_id = "onnx-cpu" }).ToArray();
        DatasetExportOptions MakeOpts(string outPath) => new()
        {
            OutputDirectory = outPath,
            RulesetVersion = "v5-riichi-standard-1",
            RulesetVersionNumber = 1,
            ShardMaxSamples = 100,
            TrainRatio = 0.8,
            ValRatio = 0.1,
            TestRatio = 0.1,
            AiCheatsEnabled = false,
            ExportMode = "ppo-rounds-localhost",
            SeatMetadata = seatMeta,
            RequirePpoSidecar = true,
        };

        void AssertNoFinalOutput(string outPath)
        {
            if (Directory.Exists(outPath) || File.Exists(outPath))
                throw new InvalidOperationException($"Half-published output exists: {outPath}");
            if (File.Exists(outPath + ".ppo_sidecar.json") || File.Exists(outPath + ".ppo_sidecar.sha256"))
                throw new InvalidOperationException($"Unexpected sibling sidecar file exists for {outPath}");
        }

        // 1. Occupied destination (existing directory or existing file) rejects upfront and preserves sentinel.
        string outOccDir = Path.Combine(tempDir, "occ-dir");
        Directory.CreateDirectory(outOccDir);
        File.WriteAllText(Path.Combine(outOccDir, "keep.txt"), "SENTINEL_DIR");
        bool threw = false;
        try { using var _ = DatasetExporter.CreateExclusive(MakeOpts(outOccDir)); }
        catch (IOException) { threw = true; }
        if (!threw || File.ReadAllText(Path.Combine(outOccDir, "keep.txt")) != "SENTINEL_DIR")
        {
            Console.Error.WriteLine("FAIL occupied output dir did not reject/preserve sentinel.");
            return false;
        }

        string outOccFile = Path.Combine(tempDir, "occ-file");
        File.WriteAllText(outOccFile, "SENTINEL_FILE");
        threw = false;
        try { using var _ = DatasetExporter.CreateExclusive(MakeOpts(outOccFile)); }
        catch (IOException) { threw = true; }
        if (!threw || File.ReadAllText(outOccFile) != "SENTINEL_FILE")
        {
            Console.Error.WriteLine("FAIL occupied output file did not reject/preserve sentinel.");
            return false;
        }

        // 2. Real Windows FileShare.Read handle held on staged ppo_sidecar.json + commit failure at before_output_move:
        //    no final path becomes readable before commit; after closing handle, same-path retry succeeds cleanly.
        string outReadLock = Path.Combine(tempDir, "read-handle-repro");
        string leafReadLock = Path.GetFileName(outReadLock);
        FileStream? readHandle = null;
        threw = false;
        try
        {
            using (var exp = DatasetExporter.CreateExclusive(MakeOpts(outReadLock)))
            {
                try
                {
                    exp.CommitAndPublish(
                        CancellationToken.None,
                        manifestSha => System.Text.Encoding.UTF8.GetBytes("{\"dataset_manifest_sha256\":\"" + manifestSha + "\"}"),
                        stage =>
                        {
                            if (stage != "before_output_move") return;
                            AssertNoFinalOutput(outReadLock);
                            string staged = Directory.GetDirectories(tempDir, leafReadLock + ".staging-*").Single();
                            readHandle = new FileStream(
                                Path.Combine(staged, "ppo_sidecar.json"),
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.Read);
                            throw new IOException("Injected final publication failure while read handle is open.");
                        });
                }
                catch (IOException) { threw = true; }
            }
            if (!threw)
            {
                Console.Error.WriteLine("FAIL read-handle failure did not throw.");
                return false;
            }
            AssertNoFinalOutput(outReadLock);
        }
        finally
        {
            readHandle?.Dispose();
        }
        AssertNoFinalOutput(outReadLock);

        // Same-path retry immediately after handle close MUST succeed without manual cleanup!
        using (var retry = DatasetExporter.CreateExclusive(MakeOpts(outReadLock)))
        {
            DatasetPublishResult res = retry.CommitAndPublish(
                CancellationToken.None,
                manifestSha => System.Text.Encoding.UTF8.GetBytes("{\"dataset_manifest_sha256\":\"" + manifestSha + "\"}"));
            if (res.PpoSidecar == null ||
                !File.Exists(res.ManifestPath) ||
                !File.Exists(Path.Combine(outReadLock, "ppo_sidecar.json")) ||
                !File.Exists(Path.Combine(outReadLock, "ppo_sidecar.sha256")))
            {
                Console.Error.WriteLine("FAIL same-path retry after read-handle close failed.");
                return false;
            }
            string shaTxt = File.ReadAllText(res.Sha256ManifestPath);
            if (!shaTxt.Contains("  ppo_sidecar.json\n", StringComparison.Ordinal) ||
                !shaTxt.Contains("  ppo_sidecar.sha256\n", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("FAIL sha256.txt missing co-located sidecar entries.");
                return false;
            }
        }

        // 3. Cancellation / normal failure removes staging dir too and allows same-path retry.
        string outCancel = Path.Combine(tempDir, "cancel-commit");
        string leafCancel = Path.GetFileName(outCancel);
        using var cts = new CancellationTokenSource();
        threw = false;
        using (var exp = DatasetExporter.CreateExclusive(MakeOpts(outCancel)))
        {
            try
            {
                exp.CommitAndPublish(
                    cts.Token,
                    manifestSha => System.Text.Encoding.UTF8.GetBytes("{\"manifest\":\"" + manifestSha + "\"}"),
                    stage => { if (stage == "before_output_move") cts.Cancel(); });
            }
            catch (OperationCanceledException) { threw = true; }
        }
        if (!threw) { Console.Error.WriteLine("FAIL cancel-commit did not throw."); return false; }
        AssertNoFinalOutput(outCancel);
        if (Directory.GetFileSystemEntries(tempDir, leafCancel + ".*").Length > 0)
        {
            Console.Error.WriteLine("FAIL cancel-commit left staging/lock artifacts.");
            return false;
        }

        using (var retryCancel = DatasetExporter.CreateExclusive(MakeOpts(outCancel)))
        {
            DatasetPublishResult res2 = retryCancel.CommitAndPublish(
                CancellationToken.None,
                manifestSha => System.Text.Encoding.UTF8.GetBytes("{\"dataset_manifest_sha256\":\"" + manifestSha + "\"}"));
            if (res2.PpoSidecar == null || !File.Exists(res2.PpoSidecar.SidecarPath))
            {
                Console.Error.WriteLine("FAIL retry after cancel did not publish cleanly.");
                return false;
            }
        }
        return true;
    }

    public static DatasetPublishResult ExportContractSamples(string samplesPath, string outputDirectory)
    {
        if (!File.Exists(samplesPath))
            throw new FileNotFoundException("Contract samples file not found: " + samplesPath, samplesPath);

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(samplesPath));
        JsonElement root = doc.RootElement;
        JsonElement samples = root.GetProperty("samples");

        var seatMeta = Enumerable.Range(0, 4).Select(s => (object)new
        {
            seat = s,
            profile_id = "contract-fixture",
            strategy_id = "contract-fixture",
            policy_kind = "teacher",
            teacher_or_model_version = "contract-samples-v1",
            cheat_enabled = true,
            character_id = s == 2 ? PlayerCharacterIds.Octopus : PlayerCharacterIds.Player,
        }).ToArray();

        using var exporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
        {
            OutputDirectory = outputDirectory,
            RulesetVersion = "v5-riichi-standard-1",
            RulesetVersionNumber = 1,
            ShardMaxSamples = 4096,
            TrainRatio = 1.0,
            ValRatio = 0.0,
            TestRatio = 0.0,
            AiCheatsEnabled = true,
            ExportMode = "contract-samples-v1",
            SeatMetadata = seatMeta,
            OverrideSplit = "train",
        });

        var buffers = new AiEncodedBuffers();
        int idx = 0;
        foreach (JsonElement sample in samples.EnumerateArray())
        {
            idx++;
            string sid = sample.GetProperty("sample_id").GetString()!;
            JsonElement binding = sample.GetProperty("host_binding");
            JsonElement vis = sample.GetProperty("visible_input");
            JsonElement dec = sample.GetProperty("expected_decode_and_fallback");

            int seat = vis.GetProperty("ViewerSeat").GetInt32();
            string sessionId = binding.GetProperty("session_id").GetString()!;
            string roundId = binding.GetProperty("round_id").GetString()!;
            long stateVersion = binding.GetProperty("state_version").GetInt64();
            long controlEpoch = binding.GetProperty("control_epoch").GetInt64();
            long recoveryGen = binding.GetProperty("recovery_generation").GetInt64();
            string decisionId = OptStr(binding, "decision_id") ?? string.Empty;
            string offerId = OptStr(binding, "offer_id") ?? string.Empty;
            bool cheatActive = vis.GetProperty("CheatWindowActive").GetBoolean();
            bool skipInf = dec.TryGetProperty("skip_model_inference", out JsonElement skipEl) && skipEl.GetBoolean();

            var collector = new DatasetEpisodeCollector();
            if (!cheatActive)
            {
                (AiObservation obs, AiEncodingTableContext ctx, CharacterStyle style) = BuildOrdinaryInput(sample, vis);
                AiFeatureEncodingResult encRes = AiFeatureEncoder.EncodeOrdinary(obs, buffers.AsInputSpans(), ctx, style);

                int selectedIdx = encRes.IsSuccess && !skipInf && dec.TryGetProperty("selected_index", out JsonElement selEl)
                    ? selEl.GetInt32()
                    : -1;
                string optId = encRes.IsSuccess && selectedIdx >= 0 && selectedIdx < obs.LegalActions.Count
                    ? (obs.LegalActions[selectedIdx].OptionId ?? obs.LegalActions[selectedIdx].Kind.ToString())
                    : string.Empty;
                bool overflow = string.Equals(encRes.ReasonCode, "ORDINARY_CAPACITY_OVERFLOW", StringComparison.Ordinal);

                collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                    roomId: sessionId,
                    roundId: roundId,
                    seat: seat,
                    phase: obs.Phase.ToString(),
                    windowKind: AiEncodingWindowKind.Ordinary,
                    actionHead: "ordinary",
                    stateVersion: stateVersion,
                    authoritativeStateVersionAfter: encRes.IsSuccess ? stateVersion + 1 : null,
                    eventSeq: encRes.IsSuccess ? idx : null,
                    controlEpoch: controlEpoch,
                    recoveryGeneration: recoveryGen,
                    decisionId: decisionId,
                    offerId: offerId,
                    windowId: string.Empty,
                    requestId: "contract-" + sid,
                    windowKey: "contract|" + sid,
                    profileId: "contract-fixture",
                    strategyId: "contract-fixture",
                    policyKind: encRes.IsSuccess && !skipInf ? "teacher" : "fallback",
                    teacherOrModelVersion: "contract-samples-v1",
                    legalOptionCount: obs.LegalActions.Count,
                    selectedIndex: selectedIdx,
                    selectedOptionId: optId,
                    selectedCapabilityId: "mahjong",
                    optionCost: 0,
                    decisionStatus: overflow ? "capacity_overflow_fallback" : (encRes.IsSuccess ? "accepted" : "fallback"),
                    authoritativeAccepted: encRes.IsSuccess && !skipInf,
                    receiptStatus: encRes.IsSuccess && !skipInf ? "Accepted" : "Fallback",
                    replayed: false,
                    reasonCode: encRes.ReasonCode,
                    fallbackReasonCode: encRes.IsSuccess ? string.Empty : encRes.ReasonCode,
                    isFallback: !encRes.IsSuccess || skipInf,
                    isSoftTimeout: false,
                    isAuthoritativeTimeout: false,
                    isRejected: false,
                    isCapacityOverflow: overflow,
                    hasBehaviorLogProb: false,
                    behaviorLogProb: 0.0f,
                    hasValueEstimate: false,
                    valueEstimate: 0.0f,
                    encodedInputsValid: encRes.IsSuccess,
                    inputs: encRes.IsSuccess ? AiEncodedInputsSnapshot.CloneFrom(buffers) : null));
            }
            else
            {
                (AiCheatOpportunity opp, ScoredCheatVisibleContext visCtx, int spent,
                    AiEncodingTableContext ctx, AiCheatPolicy policy, CharacterStyle style) = BuildCheatInput(sample, vis);

                AiTensorContractVersion expectedVer = string.Equals(sid, "S11_version_and_capability_incompatibility", StringComparison.Ordinal)
                    ? new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1)
                    : AiTensorContractVersion.Current;

                AiFeatureEncodingResult encRes = AiFeatureEncoder.EncodeCheat(
                    opp, visCtx, spent, buffers.AsInputSpans(), ctx, policy, style, expectedVer);

                int selectedIdx = encRes.IsSuccess && !skipInf && dec.TryGetProperty("selected_index", out JsonElement selEl)
                    ? selEl.GetInt32()
                    : -1;
                string optId = selectedIdx == 0
                    ? "none"
                    : (encRes.IsSuccess && selectedIdx >= 1 && selectedIdx - 1 < opp.Options.Count
                        ? opp.Options[selectedIdx - 1].OptionId
                        : string.Empty);
                string capId = selectedIdx == 0
                    ? "none"
                    : (encRes.IsSuccess && selectedIdx >= 1 && selectedIdx - 1 < opp.Options.Count
                        ? opp.Options[selectedIdx - 1].CapabilityId
                        : string.Empty);
                int cost = encRes.IsSuccess && selectedIdx >= 1 && selectedIdx - 1 < opp.Options.Count
                    ? opp.Options[selectedIdx - 1].Cost
                    : 0;
                bool isOptionalSkip = encRes.IsSuccess && !skipInf && selectedIdx == 0 && !opp.IsOfferChoice;
                bool overflow = string.Equals(encRes.ReasonCode, "CHEAT_CAPACITY_OVERFLOW", StringComparison.Ordinal);

                collector.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                    roomId: sessionId,
                    roundId: roundId,
                    seat: seat,
                    phase: ctx.Phase.ToString(),
                    windowKind: opp.IsOfferChoice ? AiEncodingWindowKind.CheatPaidOffer : AiEncodingWindowKind.CheatOptionalActivation,
                    actionHead: "cheat",
                    stateVersion: stateVersion,
                    authoritativeStateVersionAfter: (encRes.IsSuccess && !skipInf && selectedIdx >= 1) ? stateVersion + 1 : null,
                    eventSeq: (encRes.IsSuccess && !skipInf && selectedIdx >= 1) ? idx : null,
                    controlEpoch: controlEpoch,
                    recoveryGeneration: recoveryGen,
                    decisionId: decisionId,
                    offerId: offerId,
                    windowId: string.Empty,
                    requestId: isOptionalSkip ? string.Empty : "contract-" + sid,
                    windowKey: "contract|" + sid,
                    profileId: "contract-fixture",
                    strategyId: "contract-fixture",
                    policyKind: encRes.IsSuccess && !skipInf ? "teacher" : "fallback",
                    teacherOrModelVersion: "contract-samples-v1",
                    legalOptionCount: opp.Options.Count,
                    selectedIndex: selectedIdx,
                    selectedOptionId: optId,
                    selectedCapabilityId: capId,
                    optionCost: cost,
                    decisionStatus: !encRes.IsSuccess || skipInf ? "fallback" : (isOptionalSkip ? "optional_skip" : "accepted"),
                    authoritativeAccepted: encRes.IsSuccess && !skipInf && selectedIdx >= 1,
                    receiptStatus: !encRes.IsSuccess || skipInf ? "Fallback" : (isOptionalSkip ? "SkippedNoSubmission" : "Accepted"),
                    replayed: false,
                    reasonCode: encRes.ReasonCode,
                    fallbackReasonCode: encRes.IsSuccess ? string.Empty : encRes.ReasonCode,
                    isFallback: !encRes.IsSuccess || skipInf,
                    isSoftTimeout: false,
                    isAuthoritativeTimeout: false,
                    isRejected: false,
                    isCapacityOverflow: overflow,
                    hasBehaviorLogProb: false,
                    behaviorLogProb: 0.0f,
                    hasValueEstimate: false,
                    valueEstimate: 0.0f,
                    encodedInputsValid: encRes.IsSuccess,
                    inputs: encRes.IsSuccess ? AiEncodedInputsSnapshot.CloneFrom(buffers) : null));
            }

            string seedHex = "0x" + ((ulong)idx).ToString("X16", CultureInfo.InvariantCulture);
            exporter.AddEpisode(
                episodeId: sid,
                groupId: "contract-" + sid,
                provenance: "contract-samples-v1",
                pairId: "-",
                rotationIndex: seat,
                leg: "contract",
                baseSeedHex: seedHex,
                seatSeedHexes: new[] { seedHex, seedHex, seedHex, seedHex },
                summary: null,
                conserved: true,
                collector: collector);
        }

        return exporter.CommitAndPublish();
    }

    public static async Task<DatasetPublishResult> ExportShortPpoFixtureAsync(
        string outputDirectory,
        ulong seed,
        int roundTimeoutMs)
    {
        var session = new PpoFixtureModelSession(seed);
        string tempRoundsRoot = Path.Combine(Path.GetTempPath(), "mahjong-ppo-fixture-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(tempRoundsRoot);

        try
        {
            var seatProfiles = new CharacterAiProfile[4];
            var seatMeta = new object[4];
            for (int seat = 0; seat < 4; seat++)
            {
                ulong seatSeed = PairedRunPlan.DeriveSeatStrategySeed(seed, seat);
                seatProfiles[seat] = new CharacterAiProfile(
                    profileId: "ppo-fixture-s" + seat,
                    strategyId: LocalAiProfiles.ModelInference,
                    style: CharacterStyle.Neutral,
                    cheatPolicy: new AiCheatPolicy(enabled: false),
                    modelVersion: session.ModelVersion,
                    fallbackStrategyId: LocalAiProfiles.Basic,
                    seed: seatSeed);
                seatMeta[seat] = new
                {
                    seat,
                    profile_id = seatProfiles[seat].ProfileId,
                    strategy_id = LocalAiProfiles.ModelInference,
                    policy_kind = "model",
                    teacher_or_model_version = session.ModelVersion,
                    cheat_enabled = false,
                    character_id = PlayerCharacterIds.Player,
                };
            }

            using var exporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = outputDirectory,
                RulesetVersion = "v5-riichi-standard-1",
                RulesetVersionNumber = 1,
                ShardMaxSamples = 4096,
                TrainRatio = 1.0,
                ValRatio = 0.0,
                TestRatio = 0.0,
                AiCheatsEnabled = false,
                ExportMode = "synthetic-ppo-fixture",
                SeatMetadata = seatMeta,
                OverrideSplit = "train",
            });

            ulong shuffleSeed = PairedRunPlan.DeriveShuffleSeed(seed);
            ulong strategyBase = PairedRunPlan.DeriveStrategyBaseSeed(seed);
            string[] seatSeedHexes = Enumerable.Range(0, 4)
                .Select(s => "0x" + PairedRunPlan.DeriveSeatStrategySeed(seed, s).ToString("X16", CultureInfo.InvariantCulture))
                .ToArray();

            var collector = new DatasetEpisodeCollector();
            var hostOptions = new LocalTableHostOptions
            {
                SaveDirectory = Path.Combine(tempRoundsRoot, "ppo-round-1"),
                RoomId = "ppo-fixture-r1",
                RulesetVersion = 1,
                OwnerInstanceId = "cheat-ai-ppo-fixture",
                LeaseDuration = TimeSpan.FromMinutes(5),
                AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                Environment = CreateDeterministicEnv(shuffleSeed),
                SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                CharacterIds = new[]
                {
                    PlayerCharacterIds.Player, PlayerCharacterIds.Player,
                    PlayerCharacterIds.Player, PlayerCharacterIds.Player
                },
                Ai = new LocalAiOptions
                {
                    Seed = strategyBase,
                    SeatProfiles = seatProfiles,
                    ModelSession = session,
                    InferenceScheduler = new AiInferenceSchedulerOptions
                    {
                        MaxConcurrentWorkers = 2,
                        MaxSoftBudgetMs = 30.0,
                        MinRemainingMsForInference = 15,
                        SubmitReserveMs = 20.0,
                    },
                },
                AiDatasetObserver = collector,
            };

            Directory.CreateDirectory(hostOptions.SaveDirectory);
            LocalRoundSummary? summary = null;
            using var roundTimeout = new CancellationTokenSource(roundTimeoutMs);
            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hostOptions, roundTimeout.Token).ConfigureAwait(false))
            {
                while (true)
                {
                    roundTimeout.Token.ThrowIfCancellationRequested();
                    try
                    {
                        summary = await LocalTableHost.GetRoundSummaryAsync(hostOptions.SaveDirectory, roundTimeout.Token).ConfigureAwait(false);
                        if (summary.Finished) break;
                    }
                    catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
                    {
                    }
                    await Task.Delay(25, roundTimeout.Token).ConfigureAwait(false);
                }
            }

            bool conserved = summary != null &&
                             summary.Finished &&
                             summary.WallConserved &&
                             summary.WallAssignedCount == 136 &&
                             summary.ConservationErrors.Count == 0;

            exporter.AddEpisode(
                episodeId: summary?.RoundId ?? "ppo-fixture-r1",
                groupId: "base-0x" + seed.ToString("X16", CultureInfo.InvariantCulture),
                provenance: "synthetic-ppo-fixture",
                pairId: "ppo-fixture",
                rotationIndex: 0,
                leg: "ppo-fixture",
                baseSeedHex: "0x" + seed.ToString("X16", CultureInfo.InvariantCulture),
                seatSeedHexes: seatSeedHexes,
                summary: summary,
                conserved: conserved,
                collector: collector);

            return exporter.CommitAndPublish();
        }
        finally
        {
            try { Directory.Delete(tempRoundsRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class PpoFixtureModelSession : IModelInferenceSession
    {
        private readonly object _gate = new();
        private readonly int[] _seatCalls = new int[4];
        private ulong _rngState;

        public PpoFixtureModelSession(ulong seed)
        {
            _rngState = seed ^ 0xA5A5A5A55A5A5A5AUL;
        }

        public string ModelVersion => "ppo-fixture-policy-v0";
        public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;

        public IModelInferenceCancelHandle CreateCancelHandle() => new ManagedModelInferenceCancelHandle();

        public Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            // Determine viewer seat from BoardFeatures is not needed; use deterministic counter + mask.
            int callSeat = InferSeatFromCallSequence();
            int validCount = 0;
            int[] validSlots = new int[AiFeatureEncoder.OrdinaryMaxActions];
            for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
            {
                if (buffers.LegalActionMask[i] == 1.0f)
                {
                    validSlots[validCount++] = i;
                }
            }

            if (validCount == 0)
            {
                return Task.FromResult(ModelInferenceOutcome.Failed("NO_VALID_MASK"));
            }

            int callNum;
            ulong rngDraw;
            lock (_gate)
            {
                callNum = ++_seatCalls[callSeat];
                _rngState += 0x9E3779B97F4A7C15UL;
                ulong z = _rngState;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                rngDraw = z ^ (z >> 31);
            }

            // Inject clear deterministic PPO fault/truncation cases on specific seat calls:
            // - Seat 1 call 3: backend failure -> triggers fallback and truncates seat 1 trajectory.
            if (callSeat == 1 && callNum == 3)
            {
                return Task.FromResult(ModelInferenceOutcome.Failed("INJECTED_PPO_TRUNCATION_FAULT"));
            }

            int pickedIdx = validSlots[(int)(rngDraw % (ulong)validCount)];

            // - Seat 2 call 3: missing behavior_log_prob & value_estimate -> explicitly invalid PPO step, truncates seat 2.
            if (callSeat == 2 && callNum == 3)
            {
                return Task.FromResult(ModelInferenceOutcome.FromSelectedSlot(pickedIdx));
            }

            float uniformLogProb = MathF.Log(1.0f / validCount);
            float valueEst = 0.05f * ((callNum % 5) - 2);
            buffers.Value[0] = valueEst;
            return Task.FromResult(ModelInferenceOutcome.FromSampledSlot(pickedIdx, uniformLogProb, valueEst));
        }

        private int InferSeatFromCallSequence()
        {
            lock (_gate)
            {
                return (_seatCalls[0] + _seatCalls[1] + _seatCalls[2] + _seatCalls[3]) % 4;
            }
        }
    }

    private static LocalHostEnvironment CreateDeterministicEnv(ulong seed)
    {
        ulong state = seed;
        int idCounter = 0;
        object gate = new();

        ulong NextU64()
        {
            lock (gate)
            {
                state += 0x9E3779B97F4A7C15UL;
                ulong z = state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        return new LocalHostEnvironment
        {
            NextInt = bound => (int)(NextU64() % (ulong)bound),
            NextDouble = () => NextU64() / (double)ulong.MaxValue,
            NewId = () => "ppo-fix-" + seed.ToString("X16", CultureInfo.InvariantCulture) + "-" +
                          Interlocked.Increment(ref idCounter).ToString(CultureInfo.InvariantCulture),
        };
    }

    internal static (AiObservation Observation, AiEncodingTableContext Context, CharacterStyle Style)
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

        TileId[] myHand = vis.GetProperty("MyHandTileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
        TileId? drawn = OptInt(vis, "MyDrawnTileId") is int d ? new TileId(d) : null;

        var myMelds = new List<AiVisibleMeld>();
        var visibleMelds = new List<AiVisibleMeld>();
        foreach (JsonElement m in vis.GetProperty("VisibleMelds").EnumerateArray())
        {
            int mSeat = m.GetProperty("Seat").GetInt32();
            bool isClosedKan = m.GetProperty("IsClosedKan").GetBoolean();
            if (mSeat != seat && isClosedKan) continue;
            TileId[] tiles = m.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            var meld = new AiVisibleMeld(mSeat, tiles);
            if (mSeat == seat) myMelds.Add(meld);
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

        TileId[] dora = vis.GetProperty("VisibleDoraIndicators").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
        long[] scores = vis.GetProperty("Scores").EnumerateArray().Select(x => x.GetInt64()).ToArray();

        var legalActions = new List<LegalActionOption>();
        var facts = new List<BasicCandidateFacts>();
        foreach (JsonElement a in vis.GetProperty("LegalActions").EnumerateArray())
        {
            var kind = (LegalActionKind)Enum.Parse(typeof(LegalActionKind), a.GetProperty("Kind").GetString()!);
            TileId? tile = OptInt(a, "Tile") is int tv ? new TileId(tv) : null;
            string? optId = OptStr(a, "OptionId");
            TileId[] tiles = a.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            var opt = new LegalActionOption(kind, seat, tile, optId, tiles);
            legalActions.Add(opt);

            if (kind == LegalActionKind.Kan)
            {
                var kk = (BasicKanKind)Enum.Parse(typeof(BasicKanKind), a.GetProperty("KanKind").GetString()!);
                facts.Add(new BasicCandidateFacts(opt, kanKind: kk));
            }
            else if (kind == LegalActionKind.Other)
            {
                string? ab = OptStr(a, "AbortiveDraw");
                BasicAbortiveDrawKind? abKind = ab != null ? (BasicAbortiveDrawKind)Enum.Parse(typeof(BasicAbortiveDrawKind), ab) : null;
                facts.Add(new BasicCandidateFacts(opt, abortiveDraw: abKind));
            }
        }

        bool[] seatRiichi = vis.GetProperty("SeatRiichi").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
        int[] closedKans = vis.GetProperty("ConcealedKanCounts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        TileId? lastDiscard = OptInt(vis, "LastDiscard") is int ld ? new TileId(ld) : null;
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

    internal static (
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

        IReadOnlyList<AiTileMarkGroupFacts> markGroups = BuildMarkGroups(vis, roundId);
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

            TileId[] optTiles = o.GetProperty("TileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            TileId? targetTile = OptInt(o, "TargetTileId") is int tt ? new TileId(tt) : null;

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
            beamCands.Add(new AiBeamSwapCandidateFacts(slot, bc.GetProperty("Marked").GetBoolean(), OptInt(bc, "TileId")));
        }

        AiSleeveBloomDrawKind? sleeveDraw = OptStr(vis, "SleeveDrawKind") is string sdk
            ? (AiSleeveBloomDrawKind)Enum.Parse(typeof(AiSleeveBloomDrawKind), sdk)
            : null;
        AiBeamSwapWindow? beamWin = OptStr(vis, "BeamWindow") is string bw
            ? (AiBeamSwapWindow)Enum.Parse(typeof(AiBeamSwapWindow), bw)
            : null;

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
            sleeveFirstTileId: OptInt(vis, "SleeveFirstTileId") is int s1 ? new TileId(s1) : null,
            sleeveSecondTileId: OptInt(vis, "SleeveSecondTileId") is int s2 ? new TileId(s2) : null,
            sleeveThirdTileId: OptInt(vis, "SleeveThirdTileId") is int s3 ? new TileId(s3) : null,
            beamWindow: beamWin,
            beamCandidates: beamCands,
            markableHandTileIds: vis.GetProperty("MarkableHandTileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray(),
            activeTileMarkGroups: markGroups);

        TileId[] myHand = vis.GetProperty("MyHandTileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
        TileId? drawn = OptInt(vis, "MyDrawnTileId") is int d ? new TileId(d) : null;

        var ownMelds = new List<AiVisibleMeld>();
        var visibleMelds = new List<AiVisibleMeld>();
        foreach (JsonElement m in vis.GetProperty("VisibleMelds").EnumerateArray())
        {
            int mSeat = m.GetProperty("Seat").GetInt32();
            bool isClosedKan = m.GetProperty("IsClosedKan").GetBoolean();
            if (mSeat != seat && isClosedKan) continue;
            TileId[] tiles = m.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            var meld = new AiVisibleMeld(mSeat, tiles);
            if (mSeat == seat) ownMelds.Add(meld);
            else visibleMelds.Add(meld);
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
            visibleDoraIndicators: vis.GetProperty("VisibleDoraIndicators").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray(),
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
            lastDiscard: OptInt(vis, "LastDiscard") is int ld ? new TileId(ld) : null,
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
        if (groupCount == 0 && markedList.Count == 0) return Array.Empty<AiTileMarkGroupFacts>();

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
                    var area = (AiTileMarkArea)Enum.Parse(typeof(AiTileMarkArea), m.GetProperty("Area").GetString()!);
                    int? mSeat = OptInt(m, "Seat");
                    AiRiverPositionFacts? river = area == AiTileMarkArea.Discard && mSeat.HasValue
                        ? new AiRiverPositionFacts(roundId, mSeat.Value, 0)
                        : null;
                    groupTiles.Add(new AiMarkedTileFacts(tid, area, mSeat, river));
                }
                else
                {
                    while (usedIds.Contains(filler)) filler--;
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

    private static int? OptInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.Number ? val.GetInt32() : null;

    private static long? OptLong(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.Number ? val.GetInt64() : null;

    private static string? OptStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.String ? val.GetString() : null;
}
