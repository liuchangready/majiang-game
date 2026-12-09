using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mahjong.Ai;
using Mahjong.Domain.Cheat;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal static partial class Program
{
    private const string DefaultProfile = LocalAiProfiles.RandomCheatBasic;
    internal const string OnnxCpuProfile = "onnx-cpu";

    private static int Main(string[] args)
    {
        return MainAsync(args).GetAwaiter().GetResult();
    }

    private static async Task<int> MainAsync(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test-paired-statistics")
        {
            return RunPairedStatisticsSelfTest();
        }

        if (args.Length == 1 && args[0] == "--self-test-dataset-export")
        {
            return ContractSamplesAndPpoFixtureExporter.RunDatasetSelfTest();
        }

        if (args.Length == 1 && args[0] == "--self-test-model-reference-schema")
        {
            return OnnxPreflightRunner.RunReferenceSchemaSelfTest();
        }

        if (args.Length == 1 && args[0] == "--self-test-onnx-paired")
        {
            return await OnnxPairedSelfTest.RunAsync().ConfigureAwait(false);
        }

        if (args.Length == 1 && args[0] == "--self-test-export-coordinator")
        {
            return await ExportOrderCoordinator.RunSelfTestAsync().ConfigureAwait(false);
        }

        if (args.Length == 1 && args[0] == "--self-test-ppo-sampling")
        {
            return await OnnxPpoSamplingInferenceSession.RunSelfTestAsync().ConfigureAwait(false);
        }

        if (args.Length >= 1 && args[0] == "--preflight-onnx")
        {
            return await RunOnnxPreflightAsync(args).ConfigureAwait(false);
        }

        var options = RunnerOptions.Parse(args);
        if (options == null)
        {
            PrintUsage();
            return 2;
        }

        if (options.PlanPairs > 0)
        {
            return await RunPlanOnlyAsync(options).ConfigureAwait(false);
        }

        if (options.ExportDataset)
        {
            return await RunDatasetExportDispatchAsync(options).ConfigureAwait(false);
        }

        if (options.RunPairs > 0)
        {
            return await RunPairedBatchAsync(options).ConfigureAwait(false);
        }

        if (options.SeatProfiles.Count > 0)
        {
            string[] unavailable = options.SeatProfiles
                .Where(profile => !LocalAiProfiles.IsKnown(profile) || UsesModelProfile(profile))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (unavailable.Length > 0)
            {
                Console.Error.WriteLine("NOT_RUN: unavailable or unsupported profile(s) for single-mode --rounds: " + string.Join(",", unavailable) + ".");
                return 3;
            }

            if (options.SeatProfiles.Count != 4)
            {
                Console.Error.WriteLine(
                    "NOT_RUN: --seat-profiles=[" + string.Join(",", options.SeatProfiles) +
                    "]; four-seat LocalHost execution requires exactly 4 profiles.");
                return 3;
            }
        }

        return await RunSingleModeAsync(options).ConfigureAwait(false);
    }

    private static bool IsKnownRunnerProfile(string? profileId) =>
        LocalAiProfiles.IsKnown(profileId) ||
        string.Equals(profileId, OnnxCpuProfile, StringComparison.Ordinal);

    private static bool UsesModelProfile(string? profileId) =>
        string.Equals(profileId, LocalAiProfiles.ModelInference, StringComparison.Ordinal) ||
        string.Equals(profileId, OnnxCpuProfile, StringComparison.Ordinal);

    private static void PrintUsage()
    {
        Console.Error.WriteLine(
            "usage:\n" +
            "  CheatAiBatchRunner --rounds N [--seed N] [--output DIR] [--round-timeout-seconds N] [--overall-timeout-minutes N] [--seat-profiles P0,P1,P2,P3] [--disable-ai-cheats]\n" +
            "  CheatAiBatchRunner --plan-pairs N [--seed N] [--candidate-profile ID] [--control-profile ID] [--output DIR]\n" +
            "  CheatAiBatchRunner --run-pairs N [--seed N] [--candidate-profile ID] [--control-profile ID] [--opponent-profile ID] [--character-ids C0,C1,C2,C3] [--ruleset-version V] [--max-spend-per-round M] [--reserve-points R] [--disable-ai-cheats] [--model-dir DIR | --model-manifest FILE] [--onnx-model FILE] [--contract-manifest FILE] [--onnx-intra-op-threads N] [--onnx-inter-op-threads N] [--round-timeout-seconds N | --round-timeout-ms MS] [--overall-timeout-minutes N | --overall-timeout-ms MS] [--preregistration-path FILE] [--preregistration-sha256 HEX] [--output DIR]\n" +
            "  CheatAiBatchRunner --export-dataset --output DIR [--rounds N | --hanchan-matches N | --run-pairs N] [--seed N] [--seat-profiles P0,P1,P2,P3] [--paired-rotations] [--disable-ai-cheats] [--authorized-seats all|target|0,1,2,3] [--shard-max-samples N] [--split-ratios 0.8,0.1,0.1] [--export-workers N] [--ppo-sample-seed N --model-dir DIR|--model-manifest FILE [--ppo-truncation-mode MODE]]\n" +
            "  CheatAiBatchRunner --export-dataset --export-contract-samples FILE --output DIR\n" +
            "  CheatAiBatchRunner --export-dataset --export-ppo-fixture --output DIR [--seed N]\n" +
            "  CheatAiBatchRunner --preflight-onnx --output DIR [--model-dir DIR] [--samples-path FILE] [--iterations N]\n" +
            "  CheatAiBatchRunner --self-test-paired-statistics\n" +
            "  CheatAiBatchRunner --self-test-onnx-paired\n" +
            "  CheatAiBatchRunner --self-test-export-coordinator");
    }

    private static async Task<int> RunOnnxPreflightAsync(string[] args)
    {
        string outputDir = string.Empty;
        string? modelDir = null;
        string? samplesPath = null;
        int iterations = 500;
        for (int i = 1; i < args.Length; i++)
        {
            string flag = args[i];
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("ERROR: missing value for " + flag);
                return 2;
            }
            string val = args[++i];
            switch (flag)
            {
                case "--output":
                    outputDir = val;
                    break;
                case "--model-dir":
                    modelDir = val;
                    break;
                case "--samples-path":
                    samplesPath = val;
                    break;
                case "--iterations":
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out iterations) || iterations < 1)
                    {
                        Console.Error.WriteLine("ERROR: invalid --iterations value: " + val);
                        return 2;
                    }
                    break;
                default:
                    Console.Error.WriteLine("ERROR: unknown --preflight-onnx option: " + flag);
                    return 2;
            }
        }

        try
        {
            return await OnnxPreflightRunner.RunAsync(outputDir, modelDir, samplesPath, iterations).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: ONNX preflight failed: " + ex);
            return 1;
        }
    }

    private static async Task<int> RunPlanOnlyAsync(RunnerOptions options)
    {
        PairedRunPlan.Plan plan = PairedRunPlan.Create(
            options.PlanPairs,
            options.Seed,
            options.CandidateProfile,
            options.ControlProfile);
        PairedStatistics.Summary statistics = PairedStatistics.Calculate(plan);
        (string planPath, string pairedManifestPath) result;
        try
        {
            result = await WritePairedPlanExclusiveAsync(options.OutputDirectory, plan, statistics)
                .ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("ERROR: paired output was not published: " + exception.Message);
            return 2;
        }
        catch (UnauthorizedAccessException exception)
        {
            Console.Error.WriteLine("ERROR: paired output was not published: " + exception.Message);
            return 2;
        }

        Console.WriteLine("NOT_RUN: paired plan generated; execution requires --run-pairs.");
        Console.WriteLine("requestedPairs=" + statistics.RequestedPairs + " plannedPairs=" + plan.Pairs.Length +
            " simulatedRounds=0 completePairs=" + statistics.CompletePairs +
            " failedPairs=" + statistics.FailedPairs + " timeoutPairs=" + statistics.TimedOutPairs +
            " notRunPairs=" + statistics.NotRunPairs + " partialPairs=" + statistics.PartialPairs + " mean=" +
            (statistics.MeanDifference?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") +
            " ci=[" + (statistics.Lower95?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") +
            "," + (statistics.Upper95?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") + "]");
        Console.WriteLine("paired_plan=" + result.planPath);
        Console.WriteLine("manifest=" + result.pairedManifestPath);
        return 3;
    }

    private static async Task<int> RunDatasetExportDispatchAsync(RunnerOptions options)
    {
        if (!string.IsNullOrEmpty(options.ExportContractSamplesPath))
        {
            try
            {
                DatasetPublishResult res = ContractSamplesAndPpoFixtureExporter.ExportContractSamples(
                    options.ExportContractSamplesPath,
                    options.OutputDirectory);
                PrintDatasetPublishSummary("contract-samples", res);
                return 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException or ArgumentException)
            {
                Console.Error.WriteLine("ERROR: contract sample dataset export failed: " + ex.Message);
                return 2;
            }
        }

        if (options.ExportPpoFixture)
        {
            try
            {
                DatasetPublishResult res = await ContractSamplesAndPpoFixtureExporter.ExportShortPpoFixtureAsync(
                    options.OutputDirectory,
                    options.Seed,
                    (int)options.EffectiveRoundTimeout.TotalMilliseconds).ConfigureAwait(false);
                PrintDatasetPublishSummary("synthetic-ppo-fixture", res);
                return 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Console.Error.WriteLine("ERROR: PPO fixture export failed: " + ex.Message);
                return 2;
            }
        }

        if (!TryParseAuthorizedSeats(options.AuthorizedSeatsArg, options.RunPairs > 0 || options.PairedRotations, out bool[]? fixedAuthorized, out bool targetSeatOnly))
        {
            Console.Error.WriteLine("ERROR: invalid --authorized-seats value: " + options.AuthorizedSeatsArg);
            return 2;
        }

        if (options.RunPairs > 0)
        {
            return await RunDatasetPairedExportAsync(options, fixedAuthorized, targetSeatOnly).ConfigureAwait(false);
        }

        if (options.SeatProfiles.Count > 0)
        {
            bool allowModelProfiles = options.PpoSampleSeed.HasValue;
            string[] unavailable = options.SeatProfiles
                .Where(profile => !IsKnownRunnerProfile(profile) || (!allowModelProfiles && UsesModelProfile(profile)))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (unavailable.Length > 0)
            {
                Console.Error.WriteLine("NOT_RUN: unavailable or unsupported profile(s) for --export-dataset: " + string.Join(",", unavailable) + ".");
                return 3;
            }

            if (options.SeatProfiles.Count != 4)
            {
                Console.Error.WriteLine(
                    "NOT_RUN: --seat-profiles=[" + string.Join(",", options.SeatProfiles) +
                    "]; four-seat LocalHost execution requires exactly 4 profiles.");
                return 3;
            }
        }

        if (options.PpoSampleSeed.HasValue)
        {
            if (!options.DisableAiCheats)
            {
                Console.Error.WriteLine("ERROR: --ppo-sample-seed requires --disable-ai-cheats (L1 no-cheat PPO contract).");
                return 2;
            }

            if (options.SeatProfiles.Count != 4 || !options.SeatProfiles.Any(UsesModelProfile))
            {
                Console.Error.WriteLine("ERROR: --ppo-sample-seed requires --seat-profiles with at least one model profile ('onnx-cpu' or 'model-inference').");
                return 2;
            }
        }

        if (options.HanchanMatches > 0)
        {
            return await RunHanchanPpoExportAsync(options, fixedAuthorized!).ConfigureAwait(false);
        }

        return await RunDatasetRoundsExportAsync(options, fixedAuthorized, targetSeatOnly).ConfigureAwait(false);
    }

    private static async Task<int> RunDatasetPairedExportAsync(
        RunnerOptions options,
        bool[]? fixedAuthorized,
        bool targetSeatOnly)
    {
        string[] profilesToCheck = new[]
        {
            options.CandidateProfile,
            options.ControlProfile,
            options.OpponentProfile,
        };
        string[] unavailable = profilesToCheck
            .Where(profile => !LocalAiProfiles.IsKnown(profile) || UsesModelProfile(profile))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (unavailable.Length > 0)
        {
            Console.Error.WriteLine("NOT_RUN: unavailable or unsupported profile(s) for --export-dataset: " + string.Join(",", unavailable) + ".");
            return 3;
        }

        string rulesetVerStr = options.RulesetVersion == 1
            ? "v5-riichi-standard-1"
            : "v5-riichi-ruleset-" + options.RulesetVersion.ToString(CultureInfo.InvariantCulture);
        var seatMeta = new object[]
        {
            new { role = "candidate", profile_id = options.CandidateProfile, cheat_enabled = !options.DisableAiCheats && !string.Equals(options.CandidateProfile, LocalAiProfiles.Basic, StringComparison.Ordinal) },
            new { role = "control", profile_id = options.ControlProfile, cheat_enabled = !options.DisableAiCheats && !string.Equals(options.ControlProfile, LocalAiProfiles.Basic, StringComparison.Ordinal) },
            new { role = "opponent", profile_id = options.OpponentProfile, cheat_enabled = !options.DisableAiCheats && !string.Equals(options.OpponentProfile, LocalAiProfiles.Basic, StringComparison.Ordinal) },
        };

        DatasetExporter exporter;
        try
        {
            exporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = options.OutputDirectory,
                RulesetVersion = rulesetVerStr,
                RulesetVersionNumber = options.RulesetVersion,
                ShardMaxSamples = options.ShardMaxSamples,
                TrainRatio = options.TrainRatio,
                ValRatio = options.ValRatio,
                TestRatio = options.TestRatio,
                AiCheatsEnabled = !options.DisableAiCheats,
                ExportMode = "paired-localhost",
                SeatMetadata = seatMeta,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("ERROR: dataset output was not published: " + ex.Message);
            return 2;
        }

        string tempRoundsRoot = Path.Combine(Path.GetTempPath(), "mahjong-ds-paired-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(tempRoundsRoot);
        using var cancellation = new CancellationTokenSource(options.EffectiveOverallTimeout);
        var stopwatch = Stopwatch.StartNew();
        int totalLegs = options.RunPairs * 8;
        int completedLegs = 0;

        try
        {
            using (exporter)
            {
                using var heartbeat = new Timer(
                    _ =>
                    {
                        Console.WriteLine(
                            "heartbeat stage=export-paired elapsed=" + stopwatch.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) +
                            " completed=" + Volatile.Read(ref completedLegs) + "/" + totalLegs);
                    },
                    null,
                    TimeSpan.FromSeconds(30),
                    TimeSpan.FromSeconds(30));
                for (int pairIndex = 1; pairIndex <= options.RunPairs; pairIndex++)
                {
                    ulong pairSeed = PairedRunPlan.DerivePairSeed(options.Seed, pairIndex);
                    string pairId = "pair-" + pairIndex.ToString("D4", CultureInfo.InvariantCulture);
                    string groupId = "base-0x" + pairSeed.ToString("X16", CultureInfo.InvariantCulture);

                    for (int rotationIndex = 0; rotationIndex < 4; rotationIndex++)
                    {
                        ulong rotationSeed = PairedRunPlan.DeriveRotationSeed(pairSeed, rotationIndex);
                        bool[] authSeats = targetSeatOnly
                            ? Enumerable.Range(0, 4).Select(s => s == rotationIndex).ToArray()
                            : (fixedAuthorized ?? new[] { true, true, true, true });

                        foreach ((string legName, string targetProfile) in new[] { ("candidate", options.CandidateProfile), ("control", options.ControlProfile) })
                        {
                            cancellation.Token.ThrowIfCancellationRequested();
                            ulong shuffleSeed = PairedRunPlan.DeriveShuffleSeed(rotationSeed);
                            ulong strategyBaseSeed = PairedRunPlan.DeriveStrategyBaseSeed(rotationSeed);
                            var seatSeeds = new ulong[4];
                            var seatProfiles = new CharacterAiProfile[4];
                            for (int seat = 0; seat < 4; seat++)
                            {
                                seatSeeds[seat] = PairedRunPlan.DeriveSeatStrategySeed(rotationSeed, seat);
                                string seatProfileId = seat == rotationIndex ? targetProfile : options.OpponentProfile;
                                seatProfiles[seat] = BuildSeatProfile(
                                    seatProfileId,
                                    seatSeeds[seat],
                                    options.MaxSpendPerRound,
                                    options.ReservePoints,
                                    options.DisableAiCheats);
                            }

                            string roomId = pairId + "-r" + rotationIndex.ToString(CultureInfo.InvariantCulture) + "-" + legName;
                            string saveDir = Path.Combine(tempRoundsRoot, pairId, "r" + rotationIndex.ToString(CultureInfo.InvariantCulture) + "-" + legName);
                            Directory.CreateDirectory(saveDir);

                            var collector = new DatasetEpisodeCollector();
                            var environment = new DeterministicEnvironment(shuffleSeed);
                            var hostOptions = new LocalTableHostOptions
                            {
                                SaveDirectory = saveDir,
                                RoomId = roomId,
                                RulesetVersion = options.RulesetVersion,
                                OwnerInstanceId = "cheat-ai-dataset-exporter",
                                LeaseDuration = TimeSpan.FromMinutes(10),
                                AutoFlushInterval = TimeSpan.FromMilliseconds(250),
                                Environment = environment.Create(),
                                SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                                CharacterIds = options.CharacterIds,
                                Ai = new LocalAiOptions
                                {
                                    Seed = strategyBaseSeed,
                                    SeatProfiles = seatProfiles,
                                },
                                AiDatasetObserver = collector,
                                AiDatasetAuthorizedSeats = authSeats,
                            };

                            LocalRoundSummary? summary = null;
                            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hostOptions, cancellation.Token).ConfigureAwait(false))
                            {
                                using var roundTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                                roundTimeout.CancelAfter(options.EffectiveRoundTimeout);
                                summary = await WaitForTerminalAsync(saveDir, roundTimeout.Token).ConfigureAwait(false);
                            }

                            bool conserved = summary != null &&
                                             summary.Finished &&
                                             summary.WallConserved &&
                                             summary.WallAssignedCount == 136 &&
                                             summary.ConservationErrors.Count == 0 &&
                                             summary.FinalScores.Count == 4 &&
                                             summary.RemainingRiichiSticks >= 0 &&
                                             summary.FinalScores.Sum(score => (decimal)score) + (decimal)summary.RemainingRiichiSticks * 1000m == 100_000m;
                            if (!conserved)
                            {
                                Console.Error.WriteLine($"ERROR: round invariant failed on {roomId}; dataset was not published.");
                                return 1;
                            }

                            string episodeId = !string.IsNullOrWhiteSpace(summary!.RoundId) ? summary.RoundId : (roomId + "-r1");
                            exporter.AddEpisode(
                                episodeId: episodeId,
                                groupId: groupId,
                                provenance: "real-localhost-paired",
                                pairId: pairId,
                                rotationIndex: rotationIndex,
                                leg: legName,
                                baseSeedHex: "0x" + pairSeed.ToString("X16", CultureInfo.InvariantCulture),
                                seatSeedHexes: seatSeeds.Select(s => "0x" + s.ToString("X16", CultureInfo.InvariantCulture)).ToArray(),
                                summary: summary,
                                conserved: true,
                                collector: collector,
                                authorizedSeats: authSeats);
                            Interlocked.Increment(ref completedLegs);
                        }
                    }
                }

                heartbeat.Change(Timeout.Infinite, Timeout.Infinite);
                cancellation.Token.ThrowIfCancellationRequested();
                DatasetPublishResult published = exporter.CommitAndPublish(cancellation.Token);
                PrintDatasetPublishSummary("paired-localhost", published);
                return 0;
            }
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("ERROR: dataset paired export timed out or was cancelled; output was not published.");
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempRoundsRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<int> RunDatasetRoundsExportAsync(
        RunnerOptions options,
        bool[]? fixedAuthorized,
        bool targetSeatOnly)
    {
        string[] baseProfiles = options.SeatProfiles.Count == 4
            ? options.SeatProfiles.ToArray()
            : new[]
            {
                options.DisableAiCheats ? LocalAiProfiles.Basic : DefaultProfile,
                options.DisableAiCheats ? LocalAiProfiles.Basic : DefaultProfile,
                options.DisableAiCheats ? LocalAiProfiles.Basic : DefaultProfile,
                options.DisableAiCheats ? LocalAiProfiles.Basic : DefaultProfile,
            };

        (ValidatedOnnxSessionHandle? onnxHandle, int onnxErrorExit) = options.PpoSampleSeed.HasValue
            ? await PrepareOnnxSessionIfNeededAsync(options, baseProfiles).ConfigureAwait(false)
            : (null, 0);
        if (onnxErrorExit != 0)
        {
            return onnxErrorExit;
        }
        using ValidatedOnnxSessionHandle? ownedOnnxHandle = onnxHandle;

        string rulesetVerStr = options.RulesetVersion == 1
            ? "v5-riichi-standard-1"
            : "v5-riichi-ruleset-" + options.RulesetVersion.ToString(CultureInfo.InvariantCulture);
        var seatMeta = Enumerable.Range(0, 4).Select(s => (object)new
        {
            seat = s,
            profile_id = baseProfiles[s],
            cheat_enabled = !options.DisableAiCheats && !string.Equals(baseProfiles[s], LocalAiProfiles.Basic, StringComparison.Ordinal) && !string.Equals(baseProfiles[s], LocalAiProfiles.LegacyHeuristic, StringComparison.Ordinal),
            character_id = options.CharacterIds[s],
            model_id = UsesModelProfile(baseProfiles[s]) ? ownedOnnxHandle?.Info.ModelId : null,
            onnx_sha256 = UsesModelProfile(baseProfiles[s]) ? ownedOnnxHandle?.Info.OnnxSha256 : null,
            ppo_sampling = UsesModelProfile(baseProfiles[s]) && options.PpoSampleSeed.HasValue,
            ppo_sample_seed = UsesModelProfile(baseProfiles[s]) && options.PpoSampleSeed.HasValue
                ? "0x" + options.PpoSampleSeed.Value.ToString("X16", CultureInfo.InvariantCulture)
                : null,
        }).ToArray();

        string exportMode = options.PpoSampleSeed.HasValue
            ? (options.PairedRotations ? "ppo-rounds-rotated-localhost" : "ppo-rounds-localhost")
            : (options.PairedRotations ? "rounds-rotated-localhost" : "rounds-localhost");

        bool requirePpoSidecar = ownedOnnxHandle != null && options.PpoSampleSeed.HasValue;
        DatasetExporter exporter;
        try
        {
            exporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = options.OutputDirectory,
                RulesetVersion = rulesetVerStr,
                RulesetVersionNumber = options.RulesetVersion,
                ShardMaxSamples = options.ShardMaxSamples,
                TrainRatio = options.TrainRatio,
                ValRatio = options.ValRatio,
                TestRatio = options.TestRatio,
                AiCheatsEnabled = !options.DisableAiCheats,
                ExportMode = exportMode,
                SeatMetadata = seatMeta,
                RequirePpoSidecar = requirePpoSidecar,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("ERROR: dataset output was not published: " + ex.Message);
            return 2;
        }

        string tempRoundsRoot = Path.Combine(Path.GetTempPath(), "mahjong-ds-rounds-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(tempRoundsRoot);
        using var cancellation = new CancellationTokenSource(options.EffectiveOverallTimeout);
        var stopwatch = Stopwatch.StartNew();
        int rotationCount = options.PairedRotations ? 4 : 1;
        long totalEpisodesLong = (long)options.Rounds * rotationCount;
        if (totalEpisodesLong <= 0 || totalEpisodesLong > int.MaxValue)
        {
            Console.Error.WriteLine($"ERROR: rounds * rotations ({options.Rounds} * {rotationCount} = {totalEpisodesLong}) exceeds supported range.");
            return 2;
        }
        int totalEpisodes = checked((int)totalEpisodesLong);
        int workers = Math.Min(options.ExportWorkers, Math.Max(1, totalEpisodes));
        int completedEpisodes = 0;

        try
        {
            using (exporter)
            {
                using var heartbeat = new Timer(
                    _ =>
                    {
                        Console.WriteLine(
                            "heartbeat stage=export-rounds elapsed=" + stopwatch.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) +
                            " completed=" + Volatile.Read(ref completedEpisodes) + "/" + totalEpisodes +
                            " workers=" + workers);
                    },
                    null,
                    TimeSpan.FromSeconds(30),
                    TimeSpan.FromSeconds(30));

                var ppoSidecarEpisodes = new List<object>();

                async Task<(string EpisodeId, string GroupId, string PairId, int RotationIndex, string BaseSeedHex, string[] SeatSeedHexes, LocalRoundSummary Summary, DatasetEpisodeCollector Collector, bool[] AuthSeats, object? SidecarEpisode)> RunOneRoundAsync(int jobIdx, CancellationToken ct)
                {
                    int index = (jobIdx / rotationCount) + 1;
                    int rotation = jobIdx % rotationCount;
                    ulong roundBaseSeed = options.Seed + (ulong)index * 0x9E3779B97F4A7C15UL;
                    string groupId = "base-0x" + roundBaseSeed.ToString("X16", CultureInfo.InvariantCulture);

                    ct.ThrowIfCancellationRequested();
                    ulong effectiveSeed = options.PairedRotations
                        ? PairedRunPlan.DeriveRotationSeed(roundBaseSeed, rotation)
                        : roundBaseSeed;
                    ulong shuffleSeed = PairedRunPlan.DeriveShuffleSeed(effectiveSeed);
                    ulong strategyBase = PairedRunPlan.DeriveStrategyBaseSeed(effectiveSeed);
                    bool[] authSeats = targetSeatOnly
                        ? Enumerable.Range(0, 4).Select(s => s == rotation).ToArray()
                        : (fixedAuthorized ?? new[] { true, true, true, true });

                    var seatSeeds = new ulong[4];
                    var seatProfiles = new CharacterAiProfile[4];
                    var charIds = new string[4];
                    for (int seat = 0; seat < 4; seat++)
                    {
                        int srcIdx = (seat - rotation + 4) % 4;
                        seatSeeds[seat] = PairedRunPlan.DeriveSeatStrategySeed(effectiveSeed, seat);
                        seatProfiles[seat] = BuildSeatProfile(
                            baseProfiles[srcIdx],
                            seatSeeds[seat],
                            options.MaxSpendPerRound,
                            options.ReservePoints,
                            options.DisableAiCheats,
                            ownedOnnxHandle?.Info);
                        charIds[seat] = options.CharacterIds[srcIdx];
                    }

                    string roomId = "ds-" + index.ToString("D4", CultureInfo.InvariantCulture) + "-r" + rotation.ToString(CultureInfo.InvariantCulture);
                    string saveDir = Path.Combine(tempRoundsRoot, roomId);
                    Directory.CreateDirectory(saveDir);

                    var collector = new DatasetEpisodeCollector();
                    var environment = new DeterministicEnvironment(shuffleSeed);
                    LocalHostEnvironment localEnv = environment.Create();
                    OnnxPpoSamplingInferenceSession? ppoSession = null;
                    int? injectedFaultCall = null;
                    string injectedFaultKind = string.Empty;
                    int roundSampleOrdinal = 0;
                    if (options.PpoSampleSeed.HasValue && ownedOnnxHandle != null)
                    {
                        roundSampleOrdinal = ((index - 1) * rotationCount) + rotation + 1;
                        ulong roundSampleSeed = OnnxPpoSamplingInferenceSession.DeriveRoundSamplingSeed(
                            options.PpoSampleSeed.Value,
                            roundSampleOrdinal);
                        PpoControllableMonotonicClock? clock = null;
                        if (!string.IsNullOrEmpty(options.PpoTruncationMode) &&
                            !string.Equals(options.PpoTruncationMode, "none", StringComparison.Ordinal))
                        {
                            injectedFaultCall = 4;
                            injectedFaultKind = string.Equals(options.PpoTruncationMode, "mixed", StringComparison.Ordinal)
                                ? (((index - 1) % 3) switch
                                {
                                    0 => "soft_timeout",
                                    1 => "nan_output",
                                    _ => "auth_timeout",
                                })
                                : options.PpoTruncationMode;
                            if (injectedFaultKind is "soft_timeout" or "auth_timeout")
                            {
                                clock = new PpoControllableMonotonicClock();
                                localEnv.Clock = clock;
                            }
                        }

                        ppoSession = new OnnxPpoSamplingInferenceSession(
                            ownedOnnxHandle.Session,
                            roundSampleSeed,
                            injectedFaultCall,
                            injectedFaultKind,
                            clock);
                    }

                    var hostOptions = new LocalTableHostOptions
                    {
                        SaveDirectory = saveDir,
                        RoomId = roomId,
                        RulesetVersion = options.RulesetVersion,
                        OwnerInstanceId = "cheat-ai-dataset-exporter",
                        LeaseDuration = TimeSpan.FromMinutes(10),
                        AutoFlushInterval = TimeSpan.FromMilliseconds(250),
                        Environment = localEnv,
                        SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                        CharacterIds = charIds,
                        Ai = new LocalAiOptions
                        {
                            Seed = strategyBase,
                            SeatProfiles = seatProfiles,
                            ModelSession = ppoSession,
                        },
                        AiDatasetObserver = collector,
                        AiDatasetAuthorizedSeats = authSeats,
                    };

                    try
                    {
                        LocalRoundSummary? summary = null;
                        LocalTableRecoveryCapture? recoveryCapture = null;
                        await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hostOptions, ct).ConfigureAwait(false))
                        {
                            using var roundTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            roundTimeout.CancelAfter(options.EffectiveRoundTimeout);
                            summary = await WaitForTerminalAsync(saveDir, roundTimeout.Token).ConfigureAwait(false);
                            if (ppoSession != null)
                            {
                                recoveryCapture = await LocalTableHost.CaptureRecoveryAsync(saveDir, roundTimeout.Token).ConfigureAwait(false);
                            }
                        }

                        bool conserved = summary != null &&
                                         summary.Finished &&
                                         summary.WallConserved &&
                                         summary.WallAssignedCount == 136 &&
                                         summary.ConservationErrors.Count == 0 &&
                                         summary.FinalScores.Count == 4 &&
                                         summary.RemainingRiichiSticks >= 0 &&
                                         summary.FinalScores.Sum(score => (decimal)score) + (decimal)summary.RemainingRiichiSticks * 1000m == 100_000m;
                        if (!conserved)
                        {
                            throw new InvalidOperationException($"round invariant failed on {roomId}; dataset was not published.");
                        }

                        if (ppoSession != null)
                        {
                            if (injectedFaultCall.HasValue && ppoSession.FaultsTriggered == 0)
                            {
                                throw new InvalidOperationException(
                                    $"controlled PPO truncation fault '{injectedFaultKind}' at call {injectedFaultCall.Value} did not trigger on {roomId} (calls={ppoSession.CallCount}).");
                            }

                            Console.WriteLine(
                                "ppo_round_done room=" + roomId +
                                " roundId=" + (summary!.RoundId ?? roomId) +
                                " groupId=" + groupId +
                                " sampleSeed=0x" + ppoSession.SamplingSeed.ToString("X16", CultureInfo.InvariantCulture) +
                                " modelCalls=" + ppoSession.CallCount +
                                " faultKind=" + (string.IsNullOrEmpty(injectedFaultKind) ? "none" : injectedFaultKind) +
                                " faultsTriggered=" + ppoSession.FaultsTriggered +
                                " outcome=" + summary.OutcomeCode +
                                " wall=" + summary.WallAssignedCount +
                                " scores=[" + string.Join(",", summary.FinalScores) + "]" +
                                " riichiSticks=" + summary.RemainingRiichiSticks);
                        }

                        string episodeId = !string.IsNullOrWhiteSpace(summary!.RoundId) ? summary.RoundId : roomId;
                        object? sidecarEpisode = null;
                        if (ppoSession != null)
                        {
                            if (recoveryCapture == null)
                            {
                                throw new InvalidOperationException($"Missing authoritative recovery capture on PPO round {roomId}.");
                            }

                            sidecarEpisode = BuildPpoSidecarEpisode(
                                episodeId,
                                groupId,
                                roomId,
                                rotation,
                                roundSampleOrdinal,
                                "0x" + roundBaseSeed.ToString("X16", CultureInfo.InvariantCulture),
                                ppoSession,
                                recoveryCapture,
                                collector,
                                authSeats);
                        }

                        Interlocked.Increment(ref completedEpisodes);
                        return (
                            episodeId,
                            groupId,
                            "round-" + index.ToString("D4", CultureInfo.InvariantCulture),
                            rotation,
                            "0x" + roundBaseSeed.ToString("X16", CultureInfo.InvariantCulture),
                            seatSeeds.Select(s => "0x" + s.ToString("X16", CultureInfo.InvariantCulture)).ToArray(),
                            summary,
                            collector,
                            authSeats,
                            sidecarEpisode);
                    }
                    finally
                    {
                        try { Directory.Delete(saveDir, recursive: true); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }

                await ExportOrderCoordinator.RunOrderedAsync(
                    totalItems: totalEpisodes,
                    maxWorkers: workers,
                    runItemAsync: RunOneRoundAsync,
                    consumeOrdered: (_, res) =>
                    {
                        exporter.AddEpisode(
                            episodeId: res.EpisodeId,
                            groupId: res.GroupId,
                            provenance: "real-localhost-rounds",
                            pairId: res.PairId,
                            rotationIndex: res.RotationIndex,
                            leg: "rounds",
                            baseSeedHex: res.BaseSeedHex,
                            seatSeedHexes: res.SeatSeedHexes,
                            summary: res.Summary,
                            conserved: true,
                            collector: res.Collector,
                            authorizedSeats: res.AuthSeats);
                        if (res.SidecarEpisode != null)
                        {
                            ppoSidecarEpisodes.Add(res.SidecarEpisode);
                        }
                    },
                    cancellationToken: cancellation.Token).ConfigureAwait(false);

                heartbeat.Change(Timeout.Infinite, Timeout.Infinite);
                cancellation.Token.ThrowIfCancellationRequested();
                Func<string, byte[]>? buildSidecarJson = requirePpoSidecar
                    ? datasetManifestSha => BuildPpoSidecarBytes(
                        datasetManifestSha,
                        ownedOnnxHandle!.Info,
                        options.PpoSampleSeed!.Value,
                        options.PpoTruncationMode,
                        options.PairedRotations,
                        rotationCount,
                        baseProfiles,
                        ppoSidecarEpisodes)
                    : null;
                DatasetPublishResult published = exporter.CommitAndPublish(cancellation.Token, buildSidecarJson);
                PrintDatasetPublishSummary(exportMode, published);
                if (requirePpoSidecar && published.PpoSidecar != null)
                {
                    Console.WriteLine(
                        "ppo_export_model modelId=" + ownedOnnxHandle!.Info.ModelId +
                        " manifestSha256=" + ownedOnnxHandle.Info.ManifestSha256 +
                        " onnxSha256=" + ownedOnnxHandle.Info.OnnxSha256 +
                        " ppoSampleSeed=0x" + options.PpoSampleSeed!.Value.ToString("X16", CultureInfo.InvariantCulture) +
                        " truncationMode=" + (string.IsNullOrEmpty(options.PpoTruncationMode) ? "none" : options.PpoTruncationMode));
                    Console.WriteLine("ppo_sidecar=" + published.PpoSidecar.SidecarPath);
                    Console.WriteLine("ppo_sidecar_sha256=" + published.PpoSidecar.SidecarSha256);
                }
                return 0;
            }
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("ERROR: dataset rounds export timed out or was cancelled; output was not published.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempRoundsRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static object BuildPpoSidecarEpisode(
        string episodeId,
        string groupId,
        string roomId,
        int rotationIndex,
        int roundSampleOrdinal,
        string baseSeedHex,
        OnnxPpoSamplingInferenceSession ppoSession,
        LocalTableRecoveryCapture recoveryCapture,
        DatasetEpisodeCollector collector,
        bool[] authSeats)
    {
        var requestsById = new Dictionary<string, LocalTableRecoveryRequestFact>(StringComparer.Ordinal);
        foreach (LocalTableRecoveryRequestFact req in recoveryCapture.Facts.Requests)
        {
            requestsById[req.RequestId] = req;
        }

        PpoSamplingCallTrace[] cleanCalls = ppoSession.SnapshotTraces()
            .Where(t => string.IsNullOrEmpty(t.FaultInjected) &&
                        t.SampledSlot.HasValue &&
                        t.RngDrawIndex.HasValue &&
                        t.BehaviorLogProb.HasValue &&
                        t.ValueEstimate.HasValue)
            .ToArray();
        int cleanCursor = 0;

        var traces = collector.Snapshot();
        int[] seatStepCounter = new int[4];
        var records = new List<object>();
        for (int i = 0; i < traces.Count; i++)
        {
            var item = traces[i];
            LocalAiDatasetWindowTrace t = item.Trace;
            int seat = t.Seat;
            if (seat < 0 || seat > 3) continue;
            if (authSeats != null && !authSeats[seat]) continue;
            int stepInSeat = seatStepCounter[seat]++;

            if (string.Equals(t.PolicyKind, "model", StringComparison.Ordinal) &&
                item.AuthoritativeAccepted &&
                !t.IsFallback &&
                !t.IsSoftTimeout &&
                !t.IsAuthoritativeTimeout &&
                !item.IsRejected &&
                item.HasBehaviorLogProb &&
                item.HasValueEstimate)
            {
                if (t.ActionEvidence == null)
                {
                    throw new InvalidOperationException(
                        $"Accepted PPO model trace {episodeId}:s{seat}:step{stepInSeat} is missing ActionEvidence.");
                }

                if (!requestsById.TryGetValue(t.RequestId, out LocalTableRecoveryRequestFact? authFact) || !authFact.Confirmed)
                {
                    throw new InvalidOperationException(
                        $"Accepted PPO model trace {episodeId}:s{seat}:step{stepInSeat} req={t.RequestId} missing confirmed authority request fact.");
                }

                if (!string.Equals(authFact.PayloadSha256, t.ActionEvidence.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"PayloadSha256 mismatch on {episodeId}:s{seat}:step{stepInSeat} req={t.RequestId}: " +
                        $"driver={t.ActionEvidence.PayloadSha256} vs authority={authFact.PayloadSha256}");
                }

                if (!string.Equals(authFact.EventSeq, item.EventSeq?.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
                    !string.Equals(authFact.CommandVersion, item.StateVersionAfter?.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Receipt version/event mismatch on {episodeId}:s{seat}:step{stepInSeat} req={t.RequestId}");
                }

                PpoSamplingCallTrace? matchedCall = null;
                while (cleanCursor < cleanCalls.Length)
                {
                    PpoSamplingCallTrace cand = cleanCalls[cleanCursor++];
                    if (cand.SampledSlot == t.SelectedIndex &&
                        cand.BehaviorLogProb == item.BehaviorLogProb &&
                        cand.ValueEstimate == item.ValueEstimate)
                    {
                        matchedCall = cand;
                        break;
                    }
                }

                if (matchedCall == null)
                {
                    throw new InvalidOperationException(
                        $"Could not match PPO sampling RNG trace for {episodeId}:s{seat}:step{stepInSeat} slot={t.SelectedIndex}");
                }

                records.Add(new
                {
                    seat,
                    step_index_in_seat_episode = stepInSeat,
                    round_id = t.RoundId,
                    state_version = t.StateVersion,
                    authoritative_state_version_after = item.StateVersionAfter,
                    decision_id = t.DecisionId,
                    request_id = t.RequestId,
                    event_seq = item.EventSeq,
                    receipt_status = item.ReceiptStatus,
                    selected_index = t.SelectedIndex,
                    sampled_slot = matchedCall.SampledSlot!.Value,
                    rng_draw_index = matchedCall.RngDrawIndex!.Value,
                    rng_unit_draw = matchedCall.RngUnitDraw!.Value,
                    behavior_log_prob = item.BehaviorLogProb,
                    value_estimate = item.ValueEstimate,
                    frozen_legal_actions = t.ActionEvidence.FrozenLegalActions.Select(a => new
                    {
                        slot = a.Slot,
                        kind = a.Kind,
                        option_id = a.OptionId,
                        tile_id = a.TileId,
                        tile_ids = a.TileIds,
                        kan_kind = a.KanKind,
                        abortive_draw = a.AbortiveDraw,
                    }).ToArray(),
                    applied_action = new
                    {
                        command_api = t.ActionEvidence.CommandApi,
                        command_action = t.ActionEvidence.CommandAction,
                        command_tile_id = t.ActionEvidence.CommandTileId,
                        command_meld_tile_ids = t.ActionEvidence.CommandMeldTileIds,
                        payload_sha256 = t.ActionEvidence.PayloadSha256,
                        abortive_draw_reason = t.ActionEvidence.AbortiveDrawReason,
                    },
                    authority_request_fact = new
                    {
                        account_id = authFact.AccountId,
                        scope_id = authFact.ScopeId,
                        request_id = authFact.RequestId,
                        receipt_id = authFact.ReceiptId,
                        confirmed = authFact.Confirmed,
                        status = authFact.Status,
                        payload_sha256 = authFact.PayloadSha256,
                        evaluated_state_version = authFact.EvaluatedStateVersion,
                        command_version = authFact.CommandVersion,
                        event_seq = authFact.EventSeq,
                    },
                });
            }
        }

        return new
        {
            episode_id = episodeId,
            group_id = groupId,
            room_id = roomId,
            rotation_index = rotationIndex,
            round_sample_ordinal = roundSampleOrdinal,
            base_seed_hex = baseSeedHex,
            round_sample_seed_hex = "0x" + ppoSession.SamplingSeed.ToString("X16", CultureInfo.InvariantCulture),
            authority_save_sha256 = recoveryCapture.Facts.AuthoritySaveSha256,
            authority_state_hash = recoveryCapture.Facts.StateHash,
            authority_event_seq = recoveryCapture.Facts.EventSeq,
            records,
        };
    }

    private static byte[] BuildPpoSidecarBytes(
        string datasetManifestSha,
        ValidatedOnnxModelInfo modelInfo,
        ulong masterSampleSeed,
        string truncationMode,
        bool pairedRotations,
        int rotationCount,
        string[] baseSeatProfiles,
        List<object> episodes,
        IReadOnlyList<object>? hanchanMatches = null)
    {
        var doc = new
        {
            schema_version = "mahjong-ppo-action-sidecar-v1",
            dataset_manifest_sha256 = datasetManifestSha,
            model_binding = new
            {
                model_id = modelInfo.ModelId,
                onnx_sha256 = modelInfo.OnnxSha256,
                onnx_manifest_sha256 = modelInfo.ManifestSha256,
                contract_manifest_sha256 = modelInfo.ContractManifestSha256,
                master_ppo_sample_seed_hex = "0x" + masterSampleSeed.ToString("X16", CultureInfo.InvariantCulture),
                truncation_mode = string.IsNullOrEmpty(truncationMode) ? "none" : truncationMode,
                paired_rotations = pairedRotations,
                rotation_count = rotationCount,
                base_seat_profiles = baseSeatProfiles,
            },
            episodes,
        };

        object sidecar = hanchanMatches == null
            ? doc
            : new
            {
                doc.schema_version,
                doc.dataset_manifest_sha256,
                doc.model_binding,
                doc.episodes,
                hanchan_matches = hanchanMatches,
            };
        return JsonSerializer.SerializeToUtf8Bytes(sidecar, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        });
    }

    private static bool TryParseAuthorizedSeats(
        string arg,
        bool allowTargetKeyword,
        out bool[]? fixedSeats,
        out bool targetOnly)
    {
        fixedSeats = null;
        targetOnly = false;
        if (string.Equals(arg, "all", StringComparison.OrdinalIgnoreCase))
        {
            fixedSeats = new[] { true, true, true, true };
            return true;
        }

        if (string.Equals(arg, "target", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowTargetKeyword)
            {
                return false;
            }
            targetOnly = true;
            return true;
        }

        string[] parts = arg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var mask = new bool[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seat) || seat < 0 || seat > 3)
            {
                return false;
            }
            mask[seat] = true;
        }
        fixedSeats = mask;
        return true;
    }

    private static void PrintDatasetPublishSummary(string mode, DatasetPublishResult res)
    {
        Console.WriteLine(
            "dataset_export_done mode=" + mode +
            " episodes=" + res.TotalEpisodes +
            " samples=" + res.TotalSamples +
            " bcEligible=" + res.BcEligibleSamples +
            " ppoValid=" + res.PpoValidSteps +
            " rejected=" + res.RejectedSamples +
            " fallback=" + res.FallbackSamples +
            " softTimeout=" + res.SoftTimeoutSamples +
            " authTimeout=" + res.AuthoritativeTimeoutSamples +
            " replayedDedup=" + res.ReplayedDeduplicatedCount +
            " shards=" + res.ShardCount);
        Console.WriteLine("dataset_manifest=" + res.ManifestPath);
        Console.WriteLine("sha256_manifest=" + res.Sha256ManifestPath);
    }

    internal static async Task<int> RunPairedBatchAsync(RunnerOptions options)
    {
        string[] profilesToCheck = new[]
        {
            options.CandidateProfile,
            options.ControlProfile,
            options.OpponentProfile,
        };
        string[] unavailable = profilesToCheck
            .Where(profile => !IsKnownRunnerProfile(profile))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (unavailable.Length > 0)
        {
            Console.Error.WriteLine("NOT_RUN: unavailable profile(s): " + string.Join(",", unavailable) + ".");
            return 3;
        }

        bool candidateUsesModel = UsesModelProfile(options.CandidateProfile);
        bool controlUsesModel = UsesModelProfile(options.ControlProfile);
        bool opponentUsesModel = UsesModelProfile(options.OpponentProfile);
        if (candidateUsesModel || controlUsesModel || opponentUsesModel)
        {
            if (!candidateUsesModel || controlUsesModel || opponentUsesModel)
            {
                Console.Error.WriteLine(
                    "ERROR: ONNX paired runner only supports a model profile on --candidate-profile; " +
                    $"--control-profile ('{options.ControlProfile}') and --opponent-profile ('{options.OpponentProfile}') must be non-model profiles.");
                return 2;
            }

            if (!options.DisableAiCheats)
            {
                Console.Error.WriteLine(
                    "ERROR: ONNX paired runner requires --disable-ai-cheats (no-cheat contract: all 4 seats must disable AI cheats).");
                return 2;
            }
        }

        string fullOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.OutputDirectory));
        string? parent = Path.GetDirectoryName(fullOutput);
        string leaf = Path.GetFileName(fullOutput);
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(leaf))
        {
            Console.Error.WriteLine("ERROR: paired output must name a new child directory: " + fullOutput);
            return 2;
        }

        Directory.CreateDirectory(parent);
        if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
        {
            Console.Error.WriteLine("ERROR: paired output was not published: Output directory is already occupied: " + fullOutput);
            return 2;
        }

        (ValidatedOnnxSessionHandle? onnxHandle, int onnxErrorExit) =
            await PrepareOnnxSessionIfNeededAsync(options, profilesToCheck).ConfigureAwait(false);
        if (onnxErrorExit != 0)
        {
            return onnxErrorExit;
        }
        using ValidatedOnnxSessionHandle? ownedOnnxHandle = onnxHandle;

        string lockPath = Path.Combine(parent, "." + leaf + ".paired-run.lock");
        FileStream outputLock;
        try
        {
            outputLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("ERROR: paired output lock failed: " + exception.Message);
            return 2;
        }
        catch (UnauthorizedAccessException exception)
        {
            Console.Error.WriteLine("ERROR: paired output lock failed: " + exception.Message);
            return 2;
        }

        string stagingDirectory = fullOutput + ".staging-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        try
        {
            if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
            {
                Console.Error.WriteLine("ERROR: paired output was not published: Output directory became occupied: " + fullOutput);
                return 2;
            }

            Directory.CreateDirectory(stagingDirectory);
            string roundsDirectory = Path.Combine(stagingDirectory, "rounds");
            Directory.CreateDirectory(roundsDirectory);
            string decisionsPath = Path.Combine(stagingDirectory, "decisions.jsonl");
            string pairedRoundsPath = Path.Combine(stagingDirectory, "paired-rounds.jsonl");
            string pairedPlanPath = Path.Combine(stagingDirectory, "paired-plan.json");

            var stopwatch = Stopwatch.StartNew();
            DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
            var pairedPairs = new List<PairedRunPlan.Pair>(options.RunPairs);
            var telemetries = new List<PairedRoundTelemetry>(options.RunPairs * 8);
            int executedRounds = 0;
            int completedRounds = 0;
            int failedRounds = 0;
            int timedOutRounds = 0;
            int currentPairIndex = 0;
            int currentRotationIndex = 0;
            string currentLegName = "-";

            using var cancellation = new CancellationTokenSource(options.EffectiveOverallTimeout);
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            using var heartbeat = new Timer(
                _ =>
                {
                    Console.WriteLine(
                        "heartbeat elapsed=" + stopwatch.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) +
                        " executed=" + Volatile.Read(ref executedRounds) + "/" + (options.RunPairs * 8) +
                        " completed=" + Volatile.Read(ref completedRounds) +
                        " failed=" + Volatile.Read(ref failedRounds) +
                        " timeout=" + Volatile.Read(ref timedOutRounds) +
                        " currentPair=" + Volatile.Read(ref currentPairIndex) + "/" + options.RunPairs +
                        " rotation=" + Volatile.Read(ref currentRotationIndex) +
                        " leg=" + Volatile.Read(ref currentLegName));
                    Console.Out.Flush();
                },
                null,
                TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(30));

            await using (var decisionsWriter = new StreamWriter(
                new FileStream(decisionsPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)))
            await using (var pairedRoundsWriter = new StreamWriter(
                new FileStream(pairedRoundsPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)))
            {
                for (int pairIndex = 1; pairIndex <= options.RunPairs; pairIndex++)
                {
                    Volatile.Write(ref currentPairIndex, pairIndex);
                    ulong pairSeed = PairedRunPlan.DerivePairSeed(options.Seed, pairIndex);
                    string pairId = "pair-" + pairIndex.ToString("D4", CultureInfo.InvariantCulture);
                    var rotations = new List<PairedRunPlan.Rotation>(4);

                    for (int rotationIndex = 0; rotationIndex < 4; rotationIndex++)
                    {
                        Volatile.Write(ref currentRotationIndex, rotationIndex);
                        ulong rotationSeed = PairedRunPlan.DeriveRotationSeed(pairSeed, rotationIndex);

                        Volatile.Write(ref currentLegName, "candidate");
                        (PairedRunPlan.Leg candidateLeg, PairedRoundTelemetry? candidateTelemetry) =
                            await ExecutePairedLegAsync(
                                pairId,
                                pairIndex,
                                rotationIndex,
                                "candidate",
                                options.CandidateProfile,
                                rotationSeed,
                                options,
                                ownedOnnxHandle,
                                roundsDirectory,
                                decisionsWriter,
                                pairedRoundsWriter,
                                cancellation.Token).ConfigureAwait(false);
                        UpdateCounters(candidateLeg.Status, candidateTelemetry != null, ref executedRounds,
                            ref completedRounds, ref failedRounds, ref timedOutRounds);
                        if (candidateTelemetry != null) telemetries.Add(candidateTelemetry);

                        Volatile.Write(ref currentLegName, "control");
                        (PairedRunPlan.Leg controlLeg, PairedRoundTelemetry? controlTelemetry) =
                            await ExecutePairedLegAsync(
                                pairId,
                                pairIndex,
                                rotationIndex,
                                "control",
                                options.ControlProfile,
                                rotationSeed,
                                options,
                                ownedOnnxHandle,
                                roundsDirectory,
                                decisionsWriter,
                                pairedRoundsWriter,
                                cancellation.Token).ConfigureAwait(false);
                        UpdateCounters(controlLeg.Status, controlTelemetry != null, ref executedRounds,
                            ref completedRounds, ref failedRounds, ref timedOutRounds);
                        if (controlTelemetry != null) telemetries.Add(controlTelemetry);

                        rotations.Add(new PairedRunPlan.Rotation(rotationIndex, rotationSeed, candidateLeg, controlLeg));
                    }

                    pairedPairs.Add(new PairedRunPlan.Pair(pairId, pairIndex, pairSeed, rotations.ToArray()));
                }

                await decisionsWriter.FlushAsync().ConfigureAwait(false);
                await pairedRoundsWriter.FlushAsync().ConfigureAwait(false);
            }

            if (ownedOnnxHandle != null)
            {
                ownedOnnxHandle.Dispose();
            }

            stopwatch.Stop();
            var plan = new PairedRunPlan.Plan(
                "plan",
                options.Seed,
                options.RunPairs,
                options.CandidateProfile,
                options.ControlProfile,
                pairedPairs.ToArray(),
                "Executed real LocalTableHost four-seat paired rotation batch. Same shuffle stream per rotation; independent shuffle and per-seat strategy streams.");
            PairedStatistics.Summary statistics = PairedStatistics.Calculate(plan);
            BehaviorAggregate behaviorAggregate = ComputeBehaviorAggregate(telemetries, options);
            ReconciliationAggregate reconciliationSummary = ComputeReconciliationAggregate(telemetries);

            object? onnxModelConfig = ownedOnnxHandle == null
                ? null
                : new
                {
                    modelId = ownedOnnxHandle.Info.ModelId,
                    manifestSchemaVersion = ownedOnnxHandle.Info.ManifestSchemaVersion,
                    manifestPath = ownedOnnxHandle.Info.ManifestPath,
                    manifestSha256 = ownedOnnxHandle.Info.ManifestSha256,
                    onnxPath = ownedOnnxHandle.Info.OnnxPath,
                    onnxSizeBytes = ownedOnnxHandle.Info.OnnxSizeBytes,
                    onnxSha256 = ownedOnnxHandle.Info.OnnxSha256,
                    contractManifestPath = string.IsNullOrEmpty(ownedOnnxHandle.Info.ContractManifestPath) ? null : ownedOnnxHandle.Info.ContractManifestPath,
                    contractSchemaVersion = ownedOnnxHandle.Info.ContractSchemaVersion,
                    contractLayoutVersion = ownedOnnxHandle.Info.ContractLayoutVersion,
                    contractFeatureVersion = ownedOnnxHandle.Info.ContractFeatureVersion,
                    contractCapabilityVersion = ownedOnnxHandle.Info.ContractCapabilityVersion,
                    contractManifestSha256 = ownedOnnxHandle.Info.ContractManifestSha256,
                    intraOpNumThreads = ownedOnnxHandle.Info.IntraOpNumThreads,
                    interOpNumThreads = ownedOnnxHandle.Info.InterOpNumThreads,
                    coldLoadMs = ownedOnnxHandle.Info.ColdLoadMs,
                    warmupRuns = ownedOnnxHandle.Info.WarmupRuns,
                    warmupMaxMs = ownedOnnxHandle.Info.WarmupMaxMs,
                    sessionsCreated = 1,
                    sessionsDisposed = ownedOnnxHandle.IsDisposed ? 1 : 0,
                };

            var executionConfig = new
            {
                mode = "run-pairs",
                masterSeed = "0x" + options.Seed.ToString("X16", CultureInfo.InvariantCulture),
                masterSeedDecimal = options.Seed,
                requestedPairs = options.RunPairs,
                requestedRounds = options.RunPairs * 8,
                candidateProfileId = options.CandidateProfile,
                controlProfileId = options.ControlProfile,
                opponentProfileId = options.OpponentProfile,
                characterIds = options.CharacterIds,
                rulesetVersion = options.RulesetVersion,
                aiCheatsEnabled = !options.DisableAiCheats,
                maxSpendPerRound = options.DisableAiCheats ? 0 : options.MaxSpendPerRound,
                reservePoints = options.ReservePoints,
                roundTimeoutMs = (long)options.EffectiveRoundTimeout.TotalMilliseconds,
                overallTimeoutMs = (long)options.EffectiveOverallTimeout.TotalMilliseconds,
                preregistrationPath = string.IsNullOrEmpty(options.PreregistrationPath) ? null : options.PreregistrationPath,
                preregistrationSha256 = string.IsNullOrEmpty(options.PreregistrationSha256) ? null : options.PreregistrationSha256,
                onnxModel = onnxModelConfig,
                startedUtc,
                finishedUtc = DateTimeOffset.UtcNow,
                totalWallClockMilliseconds = (long)stopwatch.Elapsed.TotalMilliseconds,
                commandLine = Environment.CommandLine,
            };

            await using (var stream = new FileStream(pairedPlanPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    new { executionConfig, plan, statistics, behaviorAggregate, reconciliationSummary },
                    JsonOptions).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            string stagedManifestPath = Path.Combine(stagingDirectory, "sha256.txt");
            string manifest = BuildManifest(stagingDirectory, stagedManifestPath);
            await using (var stream = new FileStream(stagedManifestPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(manifest).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            Directory.Move(stagingDirectory, fullOutput);

            bool allCompleteAndReconciled =
                statistics.CompletePairs == options.RunPairs &&
                statistics.FailedPairs == 0 &&
                statistics.TimedOutPairs == 0 &&
                statistics.NotRunPairs == 0 &&
                statistics.PartialPairs == 0 &&
                reconciliationSummary.AllPassed;

            Console.WriteLine(
                "paired_run_done requestedPairs=" + statistics.RequestedPairs +
                " executedRounds=" + executedRounds +
                " completePairs=" + statistics.CompletePairs +
                " failedPairs=" + statistics.FailedPairs +
                " timeoutPairs=" + statistics.TimedOutPairs +
                " notRunPairs=" + statistics.NotRunPairs +
                " partialPairs=" + statistics.PartialPairs +
                " completeRounds=" + statistics.CompleteRounds +
                " failedRounds=" + statistics.FailedRounds +
                " timeoutRounds=" + statistics.TimedOutRounds +
                " notRunRounds=" + statistics.NotRunRounds +
                " reconciliationPassed=" + reconciliationSummary.AllPassed +
                " mean=" + (statistics.MeanDifference?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") +
                " ci=[" + (statistics.Lower95?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") +
                "," + (statistics.Upper95?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") + "]" +
                " totalMs=" + stopwatch.ElapsedMilliseconds);
            Console.WriteLine("paired_plan=" + Path.Combine(fullOutput, "paired-plan.json"));
            Console.WriteLine("paired_rounds_jsonl=" + Path.Combine(fullOutput, "paired-rounds.jsonl"));
            Console.WriteLine("decisions_jsonl=" + Path.Combine(fullOutput, "decisions.jsonl"));
            Console.WriteLine("manifest=" + Path.Combine(fullOutput, "sha256.txt"));
            if (ownedOnnxHandle != null)
            {
                Console.WriteLine(
                    "onnx_run_summary modelId=" + ownedOnnxHandle.Info.ModelId +
                    " manifestSha256=" + ownedOnnxHandle.Info.ManifestSha256 +
                    " onnxSha256=" + ownedOnnxHandle.Info.OnnxSha256 +
                    " sessionDisposed=" + ownedOnnxHandle.IsDisposed +
                    " candidateModelAccepted=" + behaviorAggregate.Candidate.ModelOrdinaryAccepted +
                    " candidateFallbacks=" + behaviorAggregate.Candidate.OrdinaryFallbacks +
                    " candidateTimeoutDefaults=" + behaviorAggregate.Candidate.TimeoutDefaults +
                    " candidateSchedulerSucceeded=" + behaviorAggregate.Candidate.SchedulerModelSucceeded +
                    " controlModelAccepted=" + behaviorAggregate.Control.ModelOrdinaryAccepted +
                    " controlSchedulerRequests=" + behaviorAggregate.Control.SchedulerTotalRequests);
            }
            if (statistics.FirstFailure != null)
            {
                Console.Error.WriteLine(
                    "first_failure pair=" + statistics.FirstFailure.PairId +
                    " rotation=" + statistics.FirstFailure.RotationIndex +
                    " leg=" + statistics.FirstFailure.Leg +
                    " roundId=" + statistics.FirstFailure.RoundId +
                    " detail=" + statistics.FirstFailure.Detail);
            }

            return allCompleteAndReconciled ? 0 : 1;
        }
        finally
        {
            outputLock.Dispose();
            try { File.Delete(lockPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void UpdateCounters(
        string status,
        bool wasExecuted,
        ref int executedRounds,
        ref int completedRounds,
        ref int failedRounds,
        ref int timedOutRounds)
    {
        if (wasExecuted) Interlocked.Increment(ref executedRounds);
        if (status == "complete") Interlocked.Increment(ref completedRounds);
        else if (status == "failed") Interlocked.Increment(ref failedRounds);
        else if (status == "timeout") Interlocked.Increment(ref timedOutRounds);
    }

    private static async Task<(PairedRunPlan.Leg Leg, PairedRoundTelemetry? Telemetry)> ExecutePairedLegAsync(
        string pairId,
        int pairIndex,
        int rotationIndex,
        string legName,
        string targetProfileId,
        ulong rotationSeed,
        RunnerOptions options,
        ValidatedOnnxSessionHandle? onnxHandle,
        string roundsDirectory,
        StreamWriter decisionsWriter,
        StreamWriter pairedRoundsWriter,
        CancellationToken overallToken)
    {
        string expectedRoundId = pairId + "-r" + rotationIndex.ToString(CultureInfo.InvariantCulture) + "-" + legName + "-r1";
        if (overallToken.IsCancellationRequested)
        {
            const string reason = "NOT_RUN: overall timeout or cancellation before leg execution.";
            return (new PairedRunPlan.Leg(targetProfileId, rotationIndex, rotationSeed, "not-run",
                reason, string.Empty, Array.Empty<PairedRunPlan.RoundEvidence>()), null);
        }

        ulong shuffleSeed = PairedRunPlan.DeriveShuffleSeed(rotationSeed);
        ulong strategyBaseSeed = PairedRunPlan.DeriveStrategyBaseSeed(rotationSeed);
        var seatSeeds = new ulong[4];
        var seatProfiles = new CharacterAiProfile[4];
        bool isCandidateLeg = string.Equals(legName, "candidate", StringComparison.Ordinal);
        bool legUsesModel = isCandidateLeg && UsesModelProfile(targetProfileId);
        if (!legUsesModel && UsesModelProfile(targetProfileId))
        {
            throw new InvalidOperationException("Control leg must never bind a model profile: " + targetProfileId);
        }
        if (UsesModelProfile(options.OpponentProfile))
        {
            throw new InvalidOperationException("Opponent seats must never bind a model profile: " + options.OpponentProfile);
        }
        for (int seat = 0; seat < 4; seat++)
        {
            seatSeeds[seat] = PairedRunPlan.DeriveSeatStrategySeed(rotationSeed, seat);
            string seatProfileId = seat == rotationIndex ? targetProfileId : options.OpponentProfile;
            seatProfiles[seat] = BuildSeatProfile(
                seatProfileId,
                seatSeeds[seat],
                options.MaxSpendPerRound,
                options.ReservePoints,
                options.DisableAiCheats,
                onnxHandle?.Info);
        }

        string roomId = pairId + "-r" + rotationIndex.ToString(CultureInfo.InvariantCulture) + "-" + legName;
        string saveDirectory = Path.Combine(roundsDirectory, pairId, "r" + rotationIndex.ToString(CultureInfo.InvariantCulture) + "-" + legName);
        Directory.CreateDirectory(saveDirectory);

        var recorder = new DecisionRecorder();
        var environment = new DeterministicEnvironment(shuffleSeed);
        IModelInferenceSession? legSession = legUsesModel ? onnxHandle?.Session : null;
        var hostOptions = new LocalTableHostOptions
        {
            SaveDirectory = saveDirectory,
            RoomId = roomId,
            RulesetVersion = options.RulesetVersion,
            OwnerInstanceId = "cheat-ai-paired-runner",
            LeaseDuration = TimeSpan.FromMinutes(10),
            AutoFlushInterval = TimeSpan.FromMilliseconds(250),
            Environment = environment.Create(),
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
            CharacterIds = options.CharacterIds,
            Ai = new LocalAiOptions
            {
                Seed = strategyBaseSeed,
                SeatProfiles = seatProfiles,
                ModelSession = legSession,
            },
            AiDecisionObserver = recorder,
        };

        var roundWatch = Stopwatch.StartNew();
        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
        LocalRoundSummary? summary = null;
        string status = "failed";
        string error = string.Empty;
        IReadOnlyList<LocalAiSeatBindingSnapshot> seatBindings = Array.Empty<LocalAiSeatBindingSnapshot>();
        AiInferenceMetricsSnapshot? postShutdownMetrics = null;
        LocalTableRoom? room = null;

        try
        {
            room = await LocalTableHost.OpenRoomAsync(hostOptions, overallToken).ConfigureAwait(false);
            seatBindings = room.GetAiSeatBindings();
            using var roundTimeout = CancellationTokenSource.CreateLinkedTokenSource(overallToken);
            roundTimeout.CancelAfter(options.EffectiveRoundTimeout);
            summary = await WaitForTerminalAsync(saveDirectory, roundTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!overallToken.IsCancellationRequested)
        {
            status = "timeout";
            error = "ROUND_TIMEOUT after " + (long)options.EffectiveRoundTimeout.TotalMilliseconds + "ms";
        }
        catch (OperationCanceledException)
        {
            status = "timeout";
            error = "OVERALL_CANCELLED_DURING_ROUND";
        }
        catch (Exception exception)
        {
            status = "failed";
            error = exception.GetType().Name + ": " + exception.Message;
        }
        finally
        {
            if (room != null)
            {
                await room.DisposeAsync().ConfigureAwait(false);
                postShutdownMetrics = room.GetAiInferenceMetrics();
                if (seatBindings.Count == 0)
                {
                    seatBindings = room.GetAiSeatBindings();
                }
            }
        }

        roundWatch.Stop();
        DateTimeOffset finishedUtc = DateTimeOffset.UtcNow;
        DecisionRecord[] decisions = recorder.Snapshot();
        HashSet<string> fallbackDecisionKeys = CollectFallbackDecisionKeys(decisions);

        string roundId = summary != null && !string.IsNullOrWhiteSpace(summary.RoundId) ? summary.RoundId : expectedRoundId;
        bool? terminal = summary?.Finished;
        long[]? finalScores = summary?.FinalScores.ToArray();
        int? remainingRiichi = summary?.RemainingRiichiSticks;
        int? wallAssigned = summary?.WallAssignedCount;
        bool? wallConserved = summary?.WallConserved;
        string[]? conservationErrors = summary?.ConservationErrors.ToArray();
        int[] cheatBalances = summary?.CheatBalances.ToArray() ?? Array.Empty<int>();
        SeatCheatUsageRecord[] seatCheatUsage = summary?.SeatCheatUsage
            .Select(u => new SeatCheatUsageRecord { Seat = u.Seat, Reason = u.Reason, Count = u.Count, SpentPoints = u.SpentPoints })
            .ToArray() ?? Array.Empty<SeatCheatUsageRecord>();

        RoundReconciliation reconciliation = ReconcileRound(
            summary,
            decisions,
            options.DisableAiCheats,
            legUsesModel,
            rotationIndex,
            seatBindings,
            postShutdownMetrics);
        bool passed = false;

        if (summary != null && string.IsNullOrEmpty(error))
        {
            bool conservationOk = summary.Finished &&
                summary.WallConserved &&
                summary.WallAssignedCount == 136 &&
                summary.ConservationErrors.Count == 0 &&
                summary.FinalScores.Count == 4 &&
                summary.RemainingRiichiSticks >= 0 &&
                summary.FinalScores.Sum(score => (decimal)score) + (decimal)summary.RemainingRiichiSticks * 1000m == 100_000m;
            if (!conservationOk)
            {
                status = "failed";
                error = "INVARIANT_FAILED: terminal=" + summary.Finished + " wall=" + summary.WallAssignedCount +
                    " conserved=" + summary.WallConserved + " errors=[" + string.Join("; ", summary.ConservationErrors) + "]";
            }
            else if (!reconciliation.Passed)
            {
                status = "failed";
                error = "RECONCILIATION_FAILED: " + reconciliation.Error;
            }
            else
            {
                status = "complete";
                passed = true;
            }
        }
        else if (string.IsNullOrEmpty(error))
        {
            status = "failed";
            error = "ROUND_SUMMARY_UNAVAILABLE";
        }

        for (int i = 0; i < decisions.Length; i++)
        {
            DecisionRecord d = decisions[i];
            string decisionSource = ResolveDecisionSource(d, fallbackDecisionKeys);
            await decisionsWriter.WriteLineAsync(JsonSerializer.Serialize(
                new
                {
                    pairId,
                    pairIndex,
                    rotationIndex,
                    leg = legName,
                    targetSeat = rotationIndex,
                    targetProfileId,
                    d.RoundId,
                    d.Seat,
                    d.Phase,
                    d.DecisionKind,
                    decisionSource,
                    d.OptionId,
                    d.CapabilityId,
                    d.Status,
                    d.ReasonCode,
                    d.Detail,
                    d.StateVersion,
                    d.AuthoritativeStateVersionAfter,
                    d.ControlEpoch,
                    d.RecoveryGeneration,
                    d.DecisionId,
                    d.RequestId,
                    d.OfferId,
                    d.WindowId,
                    d.IsOfferChoice,
                    d.HasThirdCandidate,
                    d.SafeDefaultOptionId,
                    d.LegalOptionCount,
                    d.LegalCapabilities,
                    d.CheatPointsBefore,
                    d.SpentThisRoundBefore,
                    d.OptionCost,
                    d.EventSeq,
                    d.ReceiptStatus,
                    d.Replayed,
                    d.IsDefaultResolution,
                    d.ProfileId,
                    d.StrategyId,
                },
                JsonOptionsCompact)).ConfigureAwait(false);
        }

        await decisionsWriter.FlushAsync().ConfigureAwait(false);

        RoundBehaviorStats behaviorStats = ComputeRoundBehaviorStats(
            decisions,
            fallbackDecisionKeys,
            seatCheatUsage,
            rotationIndex,
            postShutdownMetrics);
        var telemetry = new PairedRoundTelemetry
        {
            PairId = pairId,
            PairIndex = pairIndex,
            RotationIndex = rotationIndex,
            Leg = legName,
            TargetSeat = rotationIndex,
            TargetProfileId = targetProfileId,
            OpponentProfileId = options.OpponentProfile,
            CharacterIds = options.CharacterIds,
            RulesetVersion = options.RulesetVersion,
            RotationSeedHex = "0x" + rotationSeed.ToString("X16", CultureInfo.InvariantCulture),
            ShuffleSeedHex = "0x" + shuffleSeed.ToString("X16", CultureInfo.InvariantCulture),
            SeatSeedHexes = seatSeeds.Select(s => "0x" + s.ToString("X16", CultureInfo.InvariantCulture)).ToArray(),
            RoomId = roomId,
            RoundId = roundId,
            Status = status,
            Terminal = terminal ?? false,
            Passed = passed,
            OutcomeCode = summary?.OutcomeCode ?? string.Empty,
            WinnerSeat = summary?.WinnerSeat ?? -1,
            LoserSeat = summary?.LoserSeat ?? -1,
            FinalScores = finalScores ?? Array.Empty<long>(),
            RemainingRiichiSticks = remainingRiichi ?? 0,
            WallAssignedCount = wallAssigned ?? 0,
            WallConserved = wallConserved ?? false,
            ConservationErrors = conservationErrors ?? Array.Empty<string>(),
            CheatBalances = cheatBalances,
            SeatCheatUsage = seatCheatUsage,
            StateVersion = summary?.StateVersion ?? 0L,
            DurationMilliseconds = roundWatch.ElapsedMilliseconds,
            StartedUtc = startedUtc,
            FinishedUtc = finishedUtc,
            Error = error,
            ModelSessionBound = legSession != null,
            SeatBindings = seatBindings.Select(b => new SeatBindingTelemetry
            {
                Seat = b.Seat,
                ProfileId = b.ProfileId,
                RequestedStrategyId = b.RequestedStrategyId,
                EffectiveStrategyId = b.EffectiveStrategyId,
                ModelVersion = b.ModelVersion,
                UsesModelInference = b.UsesModelInference,
                IsDegradedFallback = b.IsDegradedFallback,
                FallbackReason = b.FallbackReason,
                CheatsEnabled = b.CheatsEnabled,
            }).ToArray(),
            InferenceMetrics = postShutdownMetrics == null ? null : InferenceMetricsTelemetry.FromSnapshot(postShutdownMetrics),
            Reconciliation = reconciliation,
            BehaviorStats = behaviorStats,
        };

        await pairedRoundsWriter.WriteLineAsync(JsonSerializer.Serialize(telemetry, JsonOptionsCompact)).ConfigureAwait(false);
        await pairedRoundsWriter.FlushAsync().ConfigureAwait(false);

        var roundEvidence = new PairedRunPlan.RoundEvidence(
            roundId,
            rotationIndex,
            rotationSeed,
            rotationIndex,
            status,
            terminal,
            passed,
            finalScores,
            remainingRiichi,
            wallAssigned,
            wallConserved,
            conservationErrors,
            error);
        var leg = new PairedRunPlan.Leg(
            targetProfileId,
            rotationIndex,
            rotationSeed,
            status,
            string.Empty,
            error,
            new[] { roundEvidence });
        return (leg, telemetry);
    }

    private static async Task<(ValidatedOnnxSessionHandle? Handle, int ErrorExitCode)> PrepareOnnxSessionIfNeededAsync(
        RunnerOptions options,
        IEnumerable<string> usedProfiles)
    {
        bool anyModelProfile = usedProfiles.Any(UsesModelProfile);
        if (!anyModelProfile)
        {
            if (options.HasAnyOnnxOption)
            {
                Console.Error.WriteLine(
                    "ERROR: ONNX model options (--model-dir/--model-manifest/--onnx-model/--contract-manifest/--onnx-*-op-threads) " +
                    "require an explicit model profile ('" + OnnxCpuProfile + "' or '" + LocalAiProfiles.ModelInference + "').");
                return (null, 2);
            }

            return (null, 0);
        }

        try
        {
            var req = new OnnxCandidateLoadRequest
            {
                ModelDir = string.IsNullOrEmpty(options.ModelDir) ? null : options.ModelDir,
                ModelManifestPath = string.IsNullOrEmpty(options.ModelManifestPath) ? null : options.ModelManifestPath,
                OnnxModelPath = string.IsNullOrEmpty(options.OnnxModelPath) ? null : options.OnnxModelPath,
                ContractManifestPath = string.IsNullOrEmpty(options.ContractManifestPath) ? null : options.ContractManifestPath,
                IntraOpNumThreads = options.OnnxIntraOpThreads,
                InterOpNumThreads = options.OnnxInterOpThreads,
            };
            ValidatedOnnxSessionHandle handle = await OnnxCandidateModelLoader.ValidateAndLoadAsync(req).ConfigureAwait(false);
            return (handle, 0);
        }
        catch (OnnxModelValidationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return (null, ex.ExitCode);
        }
    }

    private static HashSet<string> CollectFallbackDecisionKeys(DecisionRecord[] decisions)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < decisions.Length; i++)
        {
            DecisionRecord d = decisions[i];
            if ((d.DecisionKind == "ordinary-fallback" || d.DecisionKind == "cheat-fallback") &&
                !string.IsNullOrWhiteSpace(d.DecisionId))
            {
                keys.Add($"{d.RoundId}|{d.Seat}|{d.DecisionId}|{d.StateVersion}");
            }
        }

        return keys;
    }

    private static string ResolveDecisionSource(DecisionRecord d, HashSet<string> fallbackDecisionKeys)
    {
        if (d.DecisionKind == "timeout-default")
        {
            return "timeout-default";
        }

        if (d.DecisionKind == "strategy-fallback")
        {
            return "strategy-fallback";
        }

        if (d.DecisionKind == "ordinary-fallback" || d.DecisionKind == "cheat-fallback")
        {
            return "fallback";
        }

        if (d.DecisionKind == "cheat-skip")
        {
            if (string.Equals(d.ReasonCode, "MODEL_SKIPPED", StringComparison.Ordinal))
            {
                return "model";
            }

            if (string.Equals(d.ReasonCode, "CHEAT_DISABLED", StringComparison.Ordinal) ||
                string.Equals(d.ReasonCode, "STRATEGY_SKIPPED", StringComparison.Ordinal))
            {
                return "heuristic";
            }

            return "fallback";
        }

        if (!string.IsNullOrWhiteSpace(d.DecisionId) &&
            fallbackDecisionKeys.Contains($"{d.RoundId}|{d.Seat}|{d.DecisionId}|{d.StateVersion}"))
        {
            return "fallback";
        }

        return string.Equals(d.StrategyId, LocalAiProfiles.ModelInference, StringComparison.Ordinal)
            ? "model"
            : "heuristic";
    }

    private static CharacterAiProfile BuildSeatProfile(
        string profileId,
        ulong seatSeed,
        int maxSpend,
        int reservePoints,
        bool disableAiCheats = false,
        ValidatedOnnxModelInfo? onnxModel = null)
    {
        var cheatPolicy = disableAiCheats
            ? new AiCheatPolicy(enabled: false, maxSpendPerRound: 0, reservePoints: reservePoints)
            : new AiCheatPolicy(enabled: true, maxSpendPerRound: maxSpend, reservePoints: reservePoints);

        if (UsesModelProfile(profileId))
        {
            if (onnxModel == null)
            {
                throw new InvalidOperationException("ONNX model metadata is required for model profile: " + profileId);
            }

            return CharacterAiProfile.CreateModel(
                profileId: profileId,
                style: CharacterStyle.Neutral,
                cheatPolicy: cheatPolicy,
                modelVersion: onnxModel.ModelId,
                fallbackStrategyId: LocalAiProfiles.Basic,
                seed: seatSeed);
        }

        return profileId switch
        {
            LocalAiProfiles.ScoredCheatBasic => CharacterAiProfile.CreateScoredBasic(
                profileId,
                CharacterStyle.Neutral,
                cheatPolicy,
                seed: seatSeed),
            LocalAiProfiles.RandomCheatBasic => CharacterAiProfile.CreateRandomCheatBasic(
                profileId,
                cheatPolicy,
                CharacterStyle.Neutral,
                seed: seatSeed),
            LocalAiProfiles.Basic => CharacterAiProfile.CreateBasic(
                profileId,
                CharacterStyle.Neutral,
                new AiCheatPolicy(enabled: false, maxSpendPerRound: 0, reservePoints: 0),
                seed: seatSeed),
            LocalAiProfiles.LegacyHeuristic => CharacterAiProfile.CreateLegacyHeuristic(
                profileId,
                new AiCheatPolicy(enabled: false, maxSpendPerRound: 0, reservePoints: 0),
                seed: seatSeed),
            _ => throw new ArgumentException("Unknown AI profile: " + profileId, nameof(profileId)),
        };
    }

    private static RoundReconciliation ReconcileRound(
        LocalRoundSummary? summary,
        DecisionRecord[] decisions,
        bool disableAiCheats,
        bool legUsesModel,
        int targetSeat,
        IReadOnlyList<LocalAiSeatBindingSnapshot> seatBindings,
        AiInferenceMetricsSnapshot? postShutdownMetrics)
    {
        if (summary == null)
        {
            return new RoundReconciliation { Passed = false, Error = "Summary missing." };
        }

        if (summary.CheatBalances.Count != 4)
        {
            return new RoundReconciliation { Passed = false, Error = "CheatBalances length != 4." };
        }

        if (disableAiCheats)
        {
            if (summary.SeatCheatUsage.Count != 0 || summary.CheatBalances.Any(b => b != 120))
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = "AI cheats were disabled (--disable-ai-cheats), but authoritative cheat usage or balance change occurred.",
                };
            }

            if (decisions.Any(d => d.DecisionKind == "cheat" && d.Status == "accepted"))
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = "AI cheats were disabled (--disable-ai-cheats), but an accepted cheat decision was recorded.",
                };
            }

            if (seatBindings.Count == 4 && seatBindings.Any(b => b.CheatsEnabled))
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = "AI cheats were disabled (--disable-ai-cheats), but seat binding reported CheatsEnabled=true.",
                };
            }
        }

        if (seatBindings.Count != 4)
        {
            return new RoundReconciliation { Passed = false, Error = "SeatBindings length != 4." };
        }

        if (legUsesModel)
        {
            LocalAiSeatBindingSnapshot targetBinding = seatBindings[targetSeat];
            if (!targetBinding.UsesModelInference ||
                targetBinding.IsDegradedFallback ||
                !string.Equals(targetBinding.EffectiveStrategyId, LocalAiProfiles.ModelInference, StringComparison.Ordinal))
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = $"Target seat {targetSeat} did not bind cleanly to model-inference (strategy={targetBinding.EffectiveStrategyId}, degraded={targetBinding.IsDegradedFallback}, reason={targetBinding.FallbackReason}).",
                };
            }

            for (int seat = 0; seat < 4; seat++)
            {
                if (seat != targetSeat && (seatBindings[seat].UsesModelInference || seatBindings[seat].IsDegradedFallback))
                {
                    return new RoundReconciliation
                    {
                        Passed = false,
                        Error = $"Opponent seat {seat} unexpectedly bound to model-inference on candidate leg (targetSeat={targetSeat}).",
                    };
                }
            }

            if (postShutdownMetrics == null)
            {
                return new RoundReconciliation { Passed = false, Error = "Post-shutdown AI inference metrics missing on model leg." };
            }

            if (postShutdownMetrics.InUseSlotCount != 0 ||
                postShutdownMetrics.CancelledPendingExitSlotCount != 0 ||
                postShutdownMetrics.ShutdownTimedOutWorkersCount != 0 ||
                postShutdownMetrics.AvailableSlotCount != postShutdownMetrics.MaxConcurrentWorkers)
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = $"Scheduler worker/slot release incomplete after room shutdown (avail={postShutdownMetrics.AvailableSlotCount}/{postShutdownMetrics.MaxConcurrentWorkers}, inUse={postShutdownMetrics.InUseSlotCount}, pendingExit={postShutdownMetrics.CancelledPendingExitSlotCount}, shutdownTimeouts={postShutdownMetrics.ShutdownTimedOutWorkersCount}).",
                };
            }
        }
        else
        {
            if (postShutdownMetrics != null)
            {
                return new RoundReconciliation { Passed = false, Error = "Non-model leg unexpectedly created an AI inference scheduler." };
            }

            if (seatBindings.Any(b => b.UsesModelInference))
            {
                return new RoundReconciliation { Passed = false, Error = "Non-model leg unexpectedly bound a seat to model-inference." };
            }
        }

        // Verify per-seat ledger conservation: initial 120 - balance == sum(SeatCheatUsage) == sum(accepted cheat OptionCost).
        for (int seat = 0; seat < 4; seat++)
        {
            int ledgerSpent = 120 - summary.CheatBalances[seat];
            int usageSpent = summary.SeatCheatUsage.Where(u => u.Seat == seat).Sum(u => u.SpentPoints);
            if (ledgerSpent != usageSpent)
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = $"Seat {seat} ledger spent ({ledgerSpent}) != SeatCheatUsage ({usageSpent}).",
                };
            }

            int acceptedCost = decisions
                .Where(d => d.Seat == seat && d.DecisionKind == "cheat" && d.Status == "accepted")
                .Sum(d => d.OptionCost ?? 0);
            if (acceptedCost != ledgerSpent)
            {
                return new RoundReconciliation
                {
                    Passed = false,
                    Error = $"Seat {seat} accepted cheat OptionCost ({acceptedCost}) != ledger spent ({ledgerSpent}).",
                };
            }
        }

        // Verify correlation keys on every submitted decision and receipt.
        var ordinarySelectedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (DecisionRecord d in decisions)
        {
            if (d.DecisionKind == "ordinary" && d.Status == "selected")
            {
                if (string.IsNullOrWhiteSpace(d.DecisionId) || d.LegalOptionCount <= 0 || string.IsNullOrWhiteSpace(d.LegalCapabilities))
                {
                    return new RoundReconciliation { Passed = false, Error = "Ordinary selected record missing DecisionId or legal opportunity facts." };
                }

                ordinarySelectedKeys.Add($"{d.RoundId}|{d.Seat}|{d.DecisionId}|{d.StateVersion}");
            }
            else if ((d.DecisionKind == "ordinary" && d.Status == "accepted") || d.DecisionKind == "ordinary-rejected")
            {
                string key = $"{d.RoundId}|{d.Seat}|{d.DecisionId}|{d.StateVersion}";
                if (!ordinarySelectedKeys.Contains(key))
                {
                    return new RoundReconciliation { Passed = false, Error = $"Ordinary submission ({key}) lacks matching selected opportunity record." };
                }

                if (string.IsNullOrWhiteSpace(d.RequestId) || string.IsNullOrWhiteSpace(d.ReceiptStatus))
                {
                    return new RoundReconciliation { Passed = false, Error = $"Ordinary submission ({key}) missing RequestId or ReceiptStatus." };
                }

                if (d.Status == "accepted" && (!d.EventSeq.HasValue || !d.AuthoritativeStateVersionAfter.HasValue))
                {
                    return new RoundReconciliation { Passed = false, Error = $"Accepted ordinary submission ({key}) missing EventSeq or AuthoritativeStateVersionAfter." };
                }
            }
            else if (d.DecisionKind == "cheat" || d.DecisionKind == "cheat-fallback")
            {
                if (d.LegalOptionCount <= 0 || string.IsNullOrWhiteSpace(d.LegalCapabilities))
                {
                    return new RoundReconciliation { Passed = false, Error = "Cheat submission missing real legal opportunity counts/capabilities." };
                }

                if (d.DecisionKind == "cheat" &&
                    (string.IsNullOrWhiteSpace(d.RequestId) || string.IsNullOrWhiteSpace(d.ReceiptStatus) ||
                     !d.EventSeq.HasValue || !d.AuthoritativeStateVersionAfter.HasValue))
                {
                    return new RoundReconciliation { Passed = false, Error = "Accepted cheat record missing RequestId/ReceiptStatus/EventSeq/StateVersionAfter." };
                }
            }
            else if (d.DecisionKind == "cheat-skip")
            {
                if (d.LegalOptionCount <= 0 || string.IsNullOrWhiteSpace(d.LegalCapabilities))
                {
                    return new RoundReconciliation { Passed = false, Error = "Cheat-skip record missing real legal opportunity facts." };
                }
            }
        }

        return new RoundReconciliation
        {
            Passed = true,
            TotalDecisions = decisions.Length,
            OrdinarySelectedCount = ordinarySelectedKeys.Count,
            CheatOpportunityWindows = decisions.Count(d => d.DecisionKind is "cheat" or "cheat-skip" or "cheat-fallback"),
        };
    }

    private static RoundBehaviorStats ComputeRoundBehaviorStats(
        DecisionRecord[] decisions,
        HashSet<string> fallbackDecisionKeys,
        SeatCheatUsageRecord[] seatCheatUsage,
        int targetSeat,
        AiInferenceMetricsSnapshot? metrics)
    {
        var stats = new RoundBehaviorStats();
        foreach (DecisionRecord d in decisions)
        {
            if (d.Seat != targetSeat)
            {
                continue;
            }

            string decisionSource = ResolveDecisionSource(d, fallbackDecisionKeys);
            if (d.DecisionKind == "ordinary" && d.Status == "selected")
            {
                stats.OrdinaryWindows++;
                if (decisionSource == "model") stats.ModelOrdinarySelected++;
                else if (decisionSource == "fallback") stats.FallbackOrdinarySelected++;
                else if (decisionSource == "heuristic") stats.HeuristicOrdinarySelected++;

                if (HasCapability(d.LegalCapabilities, "Riichi")) stats.RiichiOpportunities++;
                if (HasCapability(d.LegalCapabilities, "Chi") ||
                    HasCapability(d.LegalCapabilities, "Pon") ||
                    HasCapability(d.LegalCapabilities, "Kan")) stats.MeldOpportunities++;
                if (HasCapability(d.LegalCapabilities, "Tsumo") ||
                    HasCapability(d.LegalCapabilities, "Ron")) stats.WinOpportunities++;
            }
            else if (d.DecisionKind == "ordinary" && d.Status == "accepted")
            {
                if (decisionSource == "model") stats.ModelOrdinaryAccepted++;
                else if (decisionSource == "fallback") stats.FallbackOrdinaryAccepted++;
                else if (decisionSource == "heuristic") stats.HeuristicOrdinaryAccepted++;

                if (d.OptionId.StartsWith("riichi", StringComparison.OrdinalIgnoreCase)) stats.RiichiAccepted++;
                else if (d.OptionId.StartsWith("chi", StringComparison.OrdinalIgnoreCase) ||
                         d.OptionId.StartsWith("pon", StringComparison.OrdinalIgnoreCase) ||
                         d.OptionId.StartsWith("closed-kan", StringComparison.OrdinalIgnoreCase) ||
                         d.OptionId.StartsWith("open-kan", StringComparison.OrdinalIgnoreCase) ||
                         d.OptionId.StartsWith("added-kan", StringComparison.OrdinalIgnoreCase)) stats.MeldAccepted++;
                else if (string.Equals(d.OptionId, "tsumo", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(d.OptionId, "ron", StringComparison.OrdinalIgnoreCase)) stats.WinAccepted++;
            }
            else if (d.DecisionKind == "ordinary-rejected")
            {
                if (decisionSource == "model") stats.ModelOrdinaryRejected++;
            }
            else if (d.DecisionKind == "ordinary-fallback")
            {
                stats.OrdinaryFallbacks++;
            }
            else if (d.DecisionKind is "cheat" or "cheat-skip" or "cheat-fallback")
            {
                if (!d.IsOfferChoice)
                {
                    if (HasCapability(d.LegalCapabilities, "tile_mark")) stats.TileMarkOpportunities++;
                    if (HasCapability(d.LegalCapabilities, "sleeve_bloom")) stats.SleeveBloomOpportunities++;
                    if (HasCapability(d.LegalCapabilities, "beam_swap")) stats.BeamSwapOpportunities++;

                    if (d.DecisionKind == "cheat-skip") stats.CheatSkips++;
                    else if (d.DecisionKind == "cheat" && d.Status == "accepted")
                    {
                        if (d.CapabilityId == "tile_mark") stats.TileMarkActivationsAccepted++;
                        else if (d.CapabilityId == "sleeve_bloom") stats.SleeveBloomActivationsAccepted++;
                        else if (d.CapabilityId == "beam_swap") stats.BeamSwapActivationsAccepted++;
                    }
                    else if (d.DecisionKind == "cheat-fallback")
                    {
                        stats.CheatRejected++;
                    }
                }
                else
                {
                    stats.CheatOfferWindows++;
                    if (d.CapabilityId == "sleeve_bloom" && d.HasThirdCandidate) stats.ThirdCandidateAppearances++;
                    if (d.IsDefaultResolution) stats.SafeDefaultResolutions++;
                    if (d.DecisionKind == "cheat-fallback") stats.CheatRejected++;
                }
            }
            else if (d.DecisionKind == "timeout-default")
            {
                stats.TimeoutDefaults++;
            }
            else if (d.DecisionKind == "strategy-fallback")
            {
                stats.StrategyFallbacks++;
            }
        }

        if (metrics != null)
        {
            stats.SchedulerTotalRequests = metrics.TotalRequests;
            stats.SchedulerModelSucceeded = metrics.ModelSucceededCount;
            stats.SchedulerSoftTimeouts = metrics.SoftTimeoutCount;
            stats.SchedulerBackendErrorFallbacks = metrics.BackendErrorFallbackCount;
            stats.SchedulerBackendCancelled = metrics.BackendCancelledCount;
            stats.SchedulerInvalidOutputFallbacks = metrics.InvalidOutputFallbackCount;
            stats.SchedulerEncodingFallbacks = metrics.EncodingFallbackCount;
            stats.SchedulerBudgetSkipped = metrics.BudgetSkippedCount;
            stats.SchedulerAuthoritativeDeadlines = metrics.AuthoritativeDeadlineReachedCount;
            stats.SchedulerLateResultsDiscarded = metrics.LateResultDiscardedCount;
            stats.SchedulerInvalidatedResultsDiscarded = metrics.InvalidatedResultDiscardedCount;
            stats.SchedulerShutdownTimedOutWorkers = metrics.ShutdownTimedOutWorkersCount;
            stats.SchedulerPostShutdownInUseSlots = metrics.InUseSlotCount;
            stats.SchedulerPostShutdownCancelledPendingSlots = metrics.CancelledPendingExitSlotCount;
        }

        stats.TargetSeatSpentPoints = seatCheatUsage.Where(u => u.Seat == targetSeat).Sum(u => u.SpentPoints);
        return stats;
    }

    private static bool HasCapability(string summary, string key)
    {
        if (string.IsNullOrEmpty(summary)) return false;
        string[] parts = summary.Split(',');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            int colon = part.IndexOf(':');
            string name = colon >= 0 ? part[..colon] : part;
            if (string.Equals(name, key, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static BehaviorAggregate ComputeBehaviorAggregate(List<PairedRoundTelemetry> telemetries, RunnerOptions options)
    {
        return new BehaviorAggregate
        {
            Candidate = AggregateLegBehavior(telemetries.Where(t => t.Leg == "candidate" && t.Status == "complete"), options.CandidateProfile),
            Control = AggregateLegBehavior(telemetries.Where(t => t.Leg == "control" && t.Status == "complete"), options.ControlProfile),
        };
    }

    private static LegBehaviorAggregate AggregateLegBehavior(IEnumerable<PairedRoundTelemetry> items, string profileId)
    {
        var list = items.ToList();
        return new LegBehaviorAggregate
        {
            ProfileId = profileId,
            CompleteRounds = list.Count,
            TotalSpentPoints = list.Sum(t => t.BehaviorStats.TargetSeatSpentPoints),
            OrdinaryWindows = list.Sum(t => t.BehaviorStats.OrdinaryWindows),
            RiichiOpportunities = list.Sum(t => t.BehaviorStats.RiichiOpportunities),
            RiichiAccepted = list.Sum(t => t.BehaviorStats.RiichiAccepted),
            MeldOpportunities = list.Sum(t => t.BehaviorStats.MeldOpportunities),
            MeldAccepted = list.Sum(t => t.BehaviorStats.MeldAccepted),
            WinOpportunities = list.Sum(t => t.BehaviorStats.WinOpportunities),
            WinAccepted = list.Sum(t => t.BehaviorStats.WinAccepted),
            TileMarkOpportunities = list.Sum(t => t.BehaviorStats.TileMarkOpportunities),
            TileMarkActivationsAccepted = list.Sum(t => t.BehaviorStats.TileMarkActivationsAccepted),
            SleeveBloomOpportunities = list.Sum(t => t.BehaviorStats.SleeveBloomOpportunities),
            SleeveBloomActivationsAccepted = list.Sum(t => t.BehaviorStats.SleeveBloomActivationsAccepted),
            BeamSwapOpportunities = list.Sum(t => t.BehaviorStats.BeamSwapOpportunities),
            BeamSwapActivationsAccepted = list.Sum(t => t.BehaviorStats.BeamSwapActivationsAccepted),
            CheatSkips = list.Sum(t => t.BehaviorStats.CheatSkips),
            CheatOfferWindows = list.Sum(t => t.BehaviorStats.CheatOfferWindows),
            ThirdCandidateAppearances = list.Sum(t => t.BehaviorStats.ThirdCandidateAppearances),
            SafeDefaultResolutions = list.Sum(t => t.BehaviorStats.SafeDefaultResolutions),
            CheatRejected = list.Sum(t => t.BehaviorStats.CheatRejected),
            TimeoutDefaults = list.Sum(t => t.BehaviorStats.TimeoutDefaults),
            StrategyFallbacks = list.Sum(t => t.BehaviorStats.StrategyFallbacks),
            ModelOrdinarySelected = list.Sum(t => t.BehaviorStats.ModelOrdinarySelected),
            ModelOrdinaryAccepted = list.Sum(t => t.BehaviorStats.ModelOrdinaryAccepted),
            ModelOrdinaryRejected = list.Sum(t => t.BehaviorStats.ModelOrdinaryRejected),
            FallbackOrdinarySelected = list.Sum(t => t.BehaviorStats.FallbackOrdinarySelected),
            FallbackOrdinaryAccepted = list.Sum(t => t.BehaviorStats.FallbackOrdinaryAccepted),
            HeuristicOrdinarySelected = list.Sum(t => t.BehaviorStats.HeuristicOrdinarySelected),
            HeuristicOrdinaryAccepted = list.Sum(t => t.BehaviorStats.HeuristicOrdinaryAccepted),
            OrdinaryFallbacks = list.Sum(t => t.BehaviorStats.OrdinaryFallbacks),
            SchedulerTotalRequests = list.Sum(t => t.BehaviorStats.SchedulerTotalRequests),
            SchedulerModelSucceeded = list.Sum(t => t.BehaviorStats.SchedulerModelSucceeded),
            SchedulerSoftTimeouts = list.Sum(t => t.BehaviorStats.SchedulerSoftTimeouts),
            SchedulerBackendErrorFallbacks = list.Sum(t => t.BehaviorStats.SchedulerBackendErrorFallbacks),
            SchedulerBackendCancelled = list.Sum(t => t.BehaviorStats.SchedulerBackendCancelled),
            SchedulerInvalidOutputFallbacks = list.Sum(t => t.BehaviorStats.SchedulerInvalidOutputFallbacks),
            SchedulerEncodingFallbacks = list.Sum(t => t.BehaviorStats.SchedulerEncodingFallbacks),
            SchedulerBudgetSkipped = list.Sum(t => t.BehaviorStats.SchedulerBudgetSkipped),
            SchedulerAuthoritativeDeadlines = list.Sum(t => t.BehaviorStats.SchedulerAuthoritativeDeadlines),
            SchedulerLateResultsDiscarded = list.Sum(t => t.BehaviorStats.SchedulerLateResultsDiscarded),
            SchedulerInvalidatedResultsDiscarded = list.Sum(t => t.BehaviorStats.SchedulerInvalidatedResultsDiscarded),
            SchedulerShutdownTimedOutWorkers = list.Sum(t => t.BehaviorStats.SchedulerShutdownTimedOutWorkers),
            SchedulerPostShutdownInUseSlots = list.Sum(t => t.BehaviorStats.SchedulerPostShutdownInUseSlots),
            SchedulerPostShutdownCancelledPendingSlots = list.Sum(t => t.BehaviorStats.SchedulerPostShutdownCancelledPendingSlots),
        };
    }

    private static ReconciliationAggregate ComputeReconciliationAggregate(List<PairedRoundTelemetry> telemetries)
    {
        int failed = telemetries.Count(t => t.Status == "complete" && !t.Reconciliation.Passed);
        int checkedRounds = telemetries.Count(t => t.Status == "complete");
        return new ReconciliationAggregate
        {
            CheckedCompleteRounds = checkedRounds,
            PassedRounds = checkedRounds - failed,
            FailedRounds = failed,
            AllPassed = failed == 0,
        };
    }

    private static async Task<int> RunSingleModeAsync(RunnerOptions options)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        string decisionsPath = Path.Combine(options.OutputDirectory, "decisions.jsonl");
        string roundsDirectory = Path.Combine(options.OutputDirectory, "rounds");
        Directory.CreateDirectory(roundsDirectory);
        string runPath = Path.Combine(options.OutputDirectory, "run.json");

        string profileLabel = options.SeatProfiles.Count == 4
            ? string.Join(",", options.SeatProfiles)
            : DefaultProfile;

        var stopwatch = Stopwatch.StartNew();
        var results = new List<RoundRecord>();
        int completed = 0;
        int failed = 0;
        string firstFailure = string.Empty;
        using var cancellation = new CancellationTokenSource(options.EffectiveOverallTimeout);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        using var heartbeat = new Timer(
            _ =>
            {
                Console.WriteLine(
                    "heartbeat elapsed=" + stopwatch.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) +
                    " completed=" + Volatile.Read(ref completed) +
                    " failed=" + Volatile.Read(ref failed) +
                    " currentRound=" + Math.Min(options.Rounds, Volatile.Read(ref completed) + Volatile.Read(ref failed) + 1));
                Console.Out.Flush();
            },
            null,
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(30));

        await using (var decisions = new StreamWriter(
            new FileStream(decisionsPath, FileMode.Create, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false)))
        {
            for (int index = 1; index <= options.Rounds; index++)
            {
                if (cancellation.IsCancellationRequested)
                {
                    firstFailure = string.IsNullOrEmpty(firstFailure)
                        ? "CANCELLED_BEFORE_ROUND_" + index.ToString(CultureInfo.InvariantCulture)
                        : firstFailure;
                    break;
                }

                ulong roundSeed = options.Seed + (ulong)index * 0x9E3779B97F4A7C15UL;
                var record = new RoundRecord
                {
                    RoundIndex = index,
                    Seed = roundSeed,
                    StartedUtc = DateTimeOffset.UtcNow,
                };
                var recorder = new DecisionRecorder();
                string roomId = "cheatai-" + index.ToString("D3", CultureInfo.InvariantCulture);
                string roundDirectory = Path.Combine(
                    roundsDirectory,
                    "round-" + index.ToString("D3", CultureInfo.InvariantCulture));

                Console.WriteLine(
                    "round_start index=" + index +
                    " seed=0x" + roundSeed.ToString("X16", CultureInfo.InvariantCulture) +
                    " room=" + roomId +
                    " dir=" + roundDirectory);
                Console.Out.Flush();

                try
                {
                    Directory.CreateDirectory(roundDirectory);
                    ulong shuffleSeed = options.SeatProfiles.Count == 4
                        ? PairedRunPlan.DeriveShuffleSeed(roundSeed)
                        : roundSeed;
                    var environment = new DeterministicEnvironment(shuffleSeed);
                    LocalAiOptions aiOptions;
                    if (options.SeatProfiles.Count == 4)
                    {
                        var seatProfiles = new CharacterAiProfile[4];
                        for (int seat = 0; seat < 4; seat++)
                        {
                            ulong seatSeed = PairedRunPlan.DeriveSeatStrategySeed(roundSeed, seat);
                            seatProfiles[seat] = BuildSeatProfile(
                                options.SeatProfiles[seat],
                                seatSeed,
                                options.MaxSpendPerRound,
                                options.ReservePoints,
                                options.DisableAiCheats);
                        }

                        aiOptions = new LocalAiOptions
                        {
                            Seed = PairedRunPlan.DeriveStrategyBaseSeed(roundSeed),
                            SeatProfiles = seatProfiles,
                        };
                    }
                    else
                    {
                        aiOptions = new LocalAiOptions
                        {
                            ProfileId = DefaultProfile,
                            Seed = roundSeed,
                            AllowCheats = !options.DisableAiCheats,
                            MaxSpendPerRound = options.DisableAiCheats ? 0 : options.MaxSpendPerRound,
                            ReservePoints = options.ReservePoints,
                        };
                    }

                    var hostOptions = new LocalTableHostOptions
                    {
                        SaveDirectory = roundDirectory,
                        RoomId = roomId,
                        RulesetVersion = options.RulesetVersion,
                        OwnerInstanceId = "cheat-ai-runner",
                        LeaseDuration = TimeSpan.FromMinutes(10),
                        AutoFlushInterval = TimeSpan.FromMilliseconds(250),
                        Environment = environment.Create(),
                        SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                        CharacterIds = options.CharacterIds,
                        Ai = aiOptions,
                        AiDecisionObserver = recorder,
                    };

                    await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(
                        hostOptions,
                        cancellation.Token).ConfigureAwait(false))
                    {
                        using var roundTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                            cancellation.Token);
                        roundTimeout.CancelAfter(options.EffectiveRoundTimeout);
                        LocalRoundSummary summary = await WaitForTerminalAsync(
                            roundDirectory,
                            roundTimeout.Token).ConfigureAwait(false);

                        record.RoomId = roomId;
                        record.RoundId = summary.RoundId;
                        record.OutcomeCode = summary.OutcomeCode;
                        record.WinnerSeat = summary.WinnerSeat;
                        record.LoserSeat = summary.LoserSeat;
                        record.FinalScores = summary.FinalScores.ToArray();
                        record.RemainingRiichiSticks = summary.RemainingRiichiSticks;
                        record.WallAssignedCount = summary.WallAssignedCount;
                        record.WallConserved = summary.WallConserved;
                        record.ConservationErrors = summary.ConservationErrors.ToArray();
                        record.CheatBalances = summary.CheatBalances.ToArray();
                        record.CheatUsage = summary.CheatUsage
                            .Select(usage => new CheatUsageRecord
                            {
                                Reason = usage.Reason,
                                Count = usage.Count,
                                SpentPoints = usage.SpentPoints,
                            })
                            .ToArray();
                        record.Terminal = summary.Finished;
                        record.StateVersion = summary.StateVersion;
                    }
                }
                catch (Exception exception)
                {
                    record.Error = exception.ToString();
                    record.Terminal = false;
                }

                record.DurationMilliseconds = (long)stopwatch.Elapsed.TotalMilliseconds -
                    results.Sum(item => item.DurationMilliseconds);
                record.FinishedUtc = DateTimeOffset.UtcNow;
                record.Decisions = recorder.Snapshot();
                record.DecisionCount = record.Decisions.Length;
                record.OrdinaryDecisionCount = record.Decisions.Count(
                    item => string.Equals(item.DecisionKind, "ordinary", StringComparison.Ordinal));
                record.CheatAcceptedCount = record.Decisions.Count(
                    item => string.Equals(item.DecisionKind, "cheat", StringComparison.Ordinal));
                record.CheatChargeCount = record.CheatUsage.Sum(usage => usage.Count);
                record.CheatRejectedCount = record.Decisions.Count(
                    item => string.Equals(item.DecisionKind, "cheat-fallback", StringComparison.Ordinal));
                record.FallbackCount = record.Decisions.Count(
                    item => item.DecisionKind.EndsWith("-fallback", StringComparison.Ordinal));

                bool sane = record.Terminal &&
                    record.WallConserved &&
                    record.WallAssignedCount == 136 &&
                    record.FinalScores.Length == 4 &&
                    record.FinalScores.Sum() + record.RemainingRiichiSticks * 1000L == 100_000L;
                record.Passed = sane && string.IsNullOrEmpty(record.Error);
                results.Add(record);

                string roundPath = Path.Combine(
                    roundsDirectory,
                    "round-" + index.ToString("D3", CultureInfo.InvariantCulture) + ".json");
                await File.WriteAllTextAsync(
                    roundPath,
                    JsonSerializer.Serialize(record, JsonOptions),
                    new UTF8Encoding(false)).ConfigureAwait(false);

                for (int i = 0; i < record.Decisions.Length; i++)
                {
                    DecisionRecord decision = record.Decisions[i];
                    await decisions.WriteLineAsync(JsonSerializer.Serialize(
                        new
                        {
                            roundIndex = index,
                            seed = "0x" + roundSeed.ToString("X16", CultureInfo.InvariantCulture),
                            decision.RoundId,
                            decision.Seat,
                            decision.Phase,
                            decision.DecisionKind,
                            decision.OptionId,
                            decision.CapabilityId,
                            decision.Status,
                            decision.ReasonCode,
                            decision.Detail,
                            decision.StateVersion,
                            decision.DecisionId,
                            decision.RequestId,
                            decision.LegalOptionCount,
                            decision.LegalCapabilities,
                            decision.ReceiptStatus,
                            decision.ProfileId,
                            decision.StrategyId,
                        },
                        JsonOptionsCompact)).ConfigureAwait(false);
                }

                await decisions.FlushAsync().ConfigureAwait(false);

                Console.WriteLine(
                    "round_done index=" + index +
                    " passed=" + record.Passed +
                    " terminal=" + record.Terminal +
                    " outcome=" + (string.IsNullOrEmpty(record.OutcomeCode) ? "-" : record.OutcomeCode) +
                    " winner=" + record.WinnerSeat +
                    " scores=[" + string.Join(",", record.FinalScores) + "]" +
                    " durationMs=" + record.DurationMilliseconds +
                    " cheats=" + record.CheatChargeCount +
                    " wall=" + record.WallAssignedCount +
                    " conserved=" + record.WallConserved);
                Console.Out.Flush();

                if (!record.Passed)
                {
                    failed++;
                    firstFailure = string.IsNullOrEmpty(firstFailure)
                        ? "ROUND_" + index.ToString(CultureInfo.InvariantCulture) + ": " +
                          (string.IsNullOrEmpty(record.Error) ? "INVARIANT_FAILED" : record.Error)
                        : firstFailure;
                    break;
                }

                completed++;
            }
        }

        stopwatch.Stop();
        var run = new RunSummary
        {
            StartedUtc = results.Count == 0 ? DateTimeOffset.UtcNow : results[0].StartedUtc,
            FinishedUtc = DateTimeOffset.UtcNow,
            TotalWallClockMilliseconds = (long)stopwatch.Elapsed.TotalMilliseconds,
            RequestedRounds = options.Rounds,
            CompletedRounds = completed,
            FailedRounds = failed,
            NotRunRounds = options.Rounds - completed - failed,
            OverallPassed = completed == options.Rounds && failed == 0,
            FirstFailure = firstFailure,
            MasterSeed = options.Seed,
            ProfileId = profileLabel,
            CommandLine = Environment.CommandLine,
            TotalCheatCharges = results.Sum(item => item.CheatChargeCount),
            TotalCheatSpentPoints = results
                .SelectMany(item => item.CheatUsage)
                .Sum(usage => usage.SpentPoints),
            CheatUsageByReason = results
                .SelectMany(item => item.CheatUsage)
                .GroupBy(usage => usage.Reason, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => new CheatUsageRecord
                    {
                        Reason = group.Key,
                        Count = group.Sum(usage => usage.Count),
                        SpentPoints = group.Sum(usage => usage.SpentPoints),
                    },
                    StringComparer.Ordinal),
            OutcomeCounts = results
                .GroupBy(item => item.OutcomeCode, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal),
            AverageRoundMilliseconds = results.Count == 0
                ? 0d
                : results.Average(item => item.DurationMilliseconds),
            Rounds = results.ToArray(),
        };

        await File.WriteAllTextAsync(
            runPath,
            JsonSerializer.Serialize(run, JsonOptions),
            new UTF8Encoding(false)).ConfigureAwait(false);

        string manifestPath = Path.Combine(options.OutputDirectory, "sha256.txt");
        WriteManifest(options.OutputDirectory, manifestPath);

        Console.WriteLine(
            "run_done requested=" + options.Rounds +
            " completed=" + completed +
            " failed=" + failed +
            " notRun=" + run.NotRunRounds +
            " totalMs=" + run.TotalWallClockMilliseconds +
            " passed=" + run.OverallPassed);
        Console.WriteLine("run_json=" + runPath);
        Console.WriteLine("decisions_jsonl=" + decisionsPath);
        Console.WriteLine("rounds_dir=" + roundsDirectory);
        Console.WriteLine("manifest=" + manifestPath);
        if (!run.OverallPassed)
        {
            Console.Error.WriteLine("first_failure=" + (string.IsNullOrEmpty(firstFailure) ? "UNKNOWN" : firstFailure));
        }

        return run.OverallPassed ? 0 : 1;
    }

    private static int RunPairedStatisticsSelfTest()
    {
        try
        {
            PairedRunPlan.Plan notRunPlan = PairedRunPlan.Create(2, 20261127, "candidate", "control");
            PairedStatistics.Summary notRun = PairedStatistics.Calculate(notRunPlan);
            if (notRun.CompletePairs != 0 || notRun.NotRunPairs != 2 || notRun.CompleteRounds != 0 ||
                notRun.MeanDifference != null || notRun.Lower95 != null || notRun.Upper95 != null ||
                notRun.FirstFailure != null)
                throw new InvalidOperationException("plan-only NOT_RUN statistics mismatch");

            PairedRunPlan.Plan completePlan = BuildCompleteStatisticsFixture();
            PairedStatistics.Summary sample = PairedStatistics.Calculate(completePlan);
            double expectedHalfWidth = PairedStatistics.T95Critical(1) * 40d;
            if (sample.RequestedPairs != 2 || sample.CompletePairs != 2 || sample.CompleteRounds != 16 ||
                sample.FailedPairs != 0 || sample.TimedOutPairs != 0 || sample.NotRunPairs != 0 ||
                sample.MeanDifference != 0d || sample.Lower95 != -expectedHalfWidth ||
                sample.Upper95 != expectedHalfWidth || sample.FirstFailure != null)
                throw new InvalidOperationException("two-pair evidence-backed mean/CI fixture mismatch");

            double df1 = PairedStatistics.T95Critical(1);
            double df3 = PairedStatistics.T95Critical(3);
            double df10 = PairedStatistics.T95Critical(10);
            if (Math.Abs(df1 - 12.7062047364) > 1e-9 ||
                Math.Abs(df3 - 3.18244630528) > 1e-9 ||
                Math.Abs(df10 - 2.22813885196) > 1e-9)
                throw new InvalidOperationException("Student-t critical value mismatch");

            PairedRunPlan.Plan oneComplete = SetPair(completePlan, 1, _ => CreateNotRunPair(completePlan, 1));
            PairedStatistics.Summary shortSample = PairedStatistics.Calculate(oneComplete);
            if (shortSample.MeanDifference != null || shortSample.Lower95 != null || shortSample.Upper95 != null ||
                shortSample.CompletePairs != 1 || shortSample.NotRunPairs != 1)
                throw new InvalidOperationException("insufficient sample must not report an estimate");

            PairedRunPlan.Plan failedPlan = CreateFailedPlan("failed", "failure at candidate rotation 0");
            PairedStatistics.Summary failed = PairedStatistics.Calculate(failedPlan);
            if (failed.FailedPairs != 1 || failed.TimedOutPairs != 0 || failed.NotRunPairs != 0 ||
                failed.CompletePairs != 0 || failed.FirstFailure == null || failed.FirstFailure.PairIndex != 1 ||
                failed.FirstFailure.RotationIndex != 0 || failed.FirstFailure.Leg != "candidate" ||
                failed.FirstFailure.RoundId != "pair-0001-candidate-r0" ||
                failed.FirstFailure.Detail != "failure at candidate rotation 0")
                throw new InvalidOperationException("failed pair/first failure evidence mismatch");

            PairedRunPlan.Plan timeoutPlan = CreateFailedPlan("timeout", "timeout at candidate rotation 0");
            PairedStatistics.Summary timedOut = PairedStatistics.Calculate(timeoutPlan);
            if (timedOut.TimedOutPairs != 1 || timedOut.FailedPairs != 0 || timedOut.FirstFailure == null ||
                timedOut.FirstFailure.Detail != "timeout at candidate rotation 0")
                throw new InvalidOperationException("timeout pair/first failure evidence mismatch");

            PairedStatistics.Summary partial = PairedStatistics.Calculate(CreatePartialPlan(mixed: false));
            if (partial.CompletePairs != 0 || partial.PartialPairs != 1 || partial.CompleteRounds != 1 ||
                partial.NotRunRounds != 7 || partial.FailedRounds != 0 || partial.TimedOutRounds != 0 ||
                partial.MeanDifference != null || partial.Lower95 != null || partial.Upper95 != null)
                throw new InvalidOperationException("partial cancellation count/classification mismatch");

            PairedStatistics.Summary mixed = PairedStatistics.Calculate(CreatePartialPlan(mixed: true));
            if (mixed.CompletePairs != 0 || mixed.TimedOutPairs != 1 || mixed.FailedPairs != 0 ||
                mixed.CompleteRounds != 1 || mixed.TimedOutRounds != 1 || mixed.FailedRounds != 1 ||
                mixed.NotRunRounds != 5 || mixed.MeanDifference != null || mixed.Lower95 != null ||
                mixed.Upper95 != null || mixed.FirstFailure == null || mixed.FirstFailure.PairId != "pair-0001" ||
                mixed.FirstFailure.RotationIndex != 0 || mixed.FirstFailure.Leg != "candidate" ||
                mixed.FirstFailure.RoundId != "pair-0001-candidate-r0" || mixed.FirstFailure.Detail != "first timeout")
                throw new InvalidOperationException("mixed partial batch counts/first failure mismatch");

            AssertPairedEvidenceRejected("candidate identity changed in one leg", SetLeg(completePlan, 1, 0, "candidate",
                leg => leg with { ProfileId = "different-candidate" }));
            AssertPairedEvidenceRejected("candidate identity changed across second pair", SetPair(completePlan, 1, pair => pair with
            {
                Rotations = pair.Rotations.Select(rotation => rotation with
                {
                    Candidate = rotation.Candidate with { ProfileId = "different-candidate" },
                }).ToArray(),
            }));
            AssertPairedEvidenceRejected("control identity changed across second pair", SetPair(completePlan, 1, pair => pair with
            {
                Rotations = pair.Rotations.Select(rotation => rotation with
                {
                    Control = rotation.Control with { ProfileId = "different-control" },
                }).ToArray(),
            }));

            AssertPairedEvidenceRejected("missing planned leg", SetPair(completePlan, 0, pair => pair with
            {
                Rotations = pair.Rotations.Select(rotation => rotation.RotationIndex == 0
                    ? rotation with { Control = null! } : rotation).ToArray(),
            }));
            AssertPairedEvidenceRejected("missing rotation", SetLeg(completePlan, 0, 0, "candidate",
                leg => leg with { Rounds = Array.Empty<PairedRunPlan.RoundEvidence>() }));
            AssertPairedEvidenceRejected("wrong seat", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { TargetSeat = (leg.TargetSeat + 1) % 4 } } }));
            AssertPairedEvidenceRejected("wrong rotation", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { RotationIndex = 1 } } }));
            AssertPairedEvidenceRejected("wrong seed", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { Seed = leg.Seed + 1 } } }));
            AssertPairedEvidenceRejected("duplicate round evidence", SetLeg(SetLeg(completePlan, 0, 0, "control", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { RoundId = "pair-0001-candidate-r0" } } }), 0, 1, "candidate",
                leg => leg with { Rounds = new[] { leg.Rounds[0] with { RoundId = "pair-0001-candidate-r0" } } }));
            AssertPairedEvidenceRejected("tile conservation", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { WallAssignedCount = 135 } } }));
            AssertPairedEvidenceRejected("non-terminal round", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { Terminal = false } } }));
            AssertPairedEvidenceRejected("passed false in complete leg", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { Passed = false } } }));
            AssertPairedEvidenceRejected("wall conservation assertion", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { WallConserved = false } } }));
            AssertPairedEvidenceRejected("conservation errors non-empty", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { ConservationErrors = new[] { "tile 1 missing" } } } }));
            AssertPairedEvidenceRejected("negative riichi sticks", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { RemainingRiichiSticks = -1 } } }));
            AssertPairedEvidenceRejected("point conservation", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with
                    { FinalScores = leg.Rounds[0].FinalScores!.Select((score, index) => index == 0 ? score + 1 : score).ToArray() } } }));
            AssertPairedEvidenceRejected("empty failure detail", SetLeg(failedPlan, 0, 0, "candidate", leg =>
                leg with { FirstFailure = string.Empty }));
            AssertPairedEvidenceRejected("timeout without failure evidence", SetLeg(timeoutPlan, 0, 0, "candidate", leg =>
                leg with
                {
                    FirstFailure = string.Empty,
                    Rounds = new[] { leg.Rounds[0] with { Error = string.Empty } },
                }));
            AssertPairedEvidenceRejected("wrong pair seed", SetPair(completePlan, 0, pair => pair with { PairSeed = pair.PairSeed + 1 }));

            if (notRunPlan.Pairs.Length != 2 || notRunPlan.Pairs.Any(pair => pair.Rotations.Length != 4 ||
                    pair.Rotations.Any(rotation => rotation.Candidate.Seed != rotation.Control.Seed ||
                        rotation.Candidate.TargetSeat != rotation.RotationIndex || rotation.Control.TargetSeat != rotation.RotationIndex ||
                        rotation.Candidate.Status != "not-run" || rotation.Control.Status != "not-run" ||
                        rotation.Candidate.Rounds.Length != 0 || rotation.Control.Rounds.Length != 0)))
                throw new InvalidOperationException("deterministic paired plan mismatch");

            PairedRunPlan.Plan samePlan = PairedRunPlan.Create(2, 20261127, "candidate", "control");
            if (!notRunPlan.Pairs.Select(pair => pair.PairSeed).SequenceEqual(samePlan.Pairs.Select(pair => pair.PairSeed)))
                throw new InvalidOperationException("paired plan seed derivation is not deterministic");

            // Verify shuffle & per-seat strategy seed isolation.
            ulong rSeed = PairedRunPlan.DeriveRotationSeed(PairedRunPlan.DerivePairSeed(20261128UL, 1), 0);
            ulong shuf = PairedRunPlan.DeriveShuffleSeed(rSeed);
            ulong stratBase = PairedRunPlan.DeriveStrategyBaseSeed(rSeed);
            ulong[] sSeeds = Enumerable.Range(0, 4).Select(seat => PairedRunPlan.DeriveSeatStrategySeed(rSeed, seat)).ToArray();
            if (new[] { rSeed, shuf, stratBase }.Concat(sSeeds).Distinct().Count() != 7)
                throw new InvalidOperationException("shuffle and per-seat strategy seeds collided");

            Console.WriteLine("PASS paired evidence tool fixtures: complete=2 failed=1 timeout=1 notRun=2; exact mean/95% CI; partial=1 complete/7 not-run; mixed=1 complete/1 timeout/1 failed/5 not-run with timeout first failure; profile identity mutations rejected; missing leg/round, wrong seat/rotation/seed, duplicate evidence, non-terminal, tile/point conservation errors and empty failure detail rejected; n<2 unavailable; df1/3/10 criticals; shuffle/seat seed isolation verified");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL paired statistics: " + exception);
            return 1;
        }
    }

    private static PairedRunPlan.Plan BuildCompleteStatisticsFixture()
    {
        PairedRunPlan.Plan plan = PairedRunPlan.Create(2, 20261127, "candidate", "control");
        PairedRunPlan.Pair[] pairs = plan.Pairs.Select(pair => pair with
        {
            Rotations = pair.Rotations.Select(rotation =>
            {
                long candidateTarget = pair.PairIndex == 1 ? 25_010L : 24_990L;
                PairedRunPlan.Leg candidate = MakeCompleteLeg(pair, rotation, rotation.Candidate,
                    "candidate", candidateTarget);
                PairedRunPlan.Leg control = MakeCompleteLeg(pair, rotation, rotation.Control,
                    "control", 25_000L);
                return rotation with { Candidate = candidate, Control = control };
            }).ToArray(),
        }).ToArray();
        return plan with { Pairs = pairs };
    }

    private static PairedRunPlan.Leg MakeCompleteLeg(PairedRunPlan.Pair pair,
        PairedRunPlan.Rotation rotation, PairedRunPlan.Leg leg, string role, long targetScore)
    {
        long[] scores = Enumerable.Repeat(25_000L, 4).ToArray();
        scores[leg.TargetSeat] = targetScore;
        scores[(leg.TargetSeat + 1) % 4] += 25_000L - targetScore;
        var evidence = new PairedRunPlan.RoundEvidence(
            pair.PairId + "-" + role + "-r" + rotation.RotationIndex,
            rotation.RotationIndex, rotation.Seed, leg.TargetSeat, "complete", true, true,
            scores, 0, 136, true, Array.Empty<string>(), string.Empty);
        return leg with
        {
            Status = "complete",
            NotRunReason = string.Empty,
            FirstFailure = string.Empty,
            Rounds = new[] { evidence },
        };
    }

    private static PairedRunPlan.Plan CreateFailedPlan(string status, string error)
    {
        PairedRunPlan.Plan plan = PairedRunPlan.Create(1, 20261127, "candidate", "control");
        PairedRunPlan.Pair pair = plan.Pairs[0];
        PairedRunPlan.Rotation[] rotations = pair.Rotations.Select(rotation => rotation with
        {
            Candidate = rotation.RotationIndex == 0
                ? rotation.Candidate with
                {
                    Status = status, NotRunReason = string.Empty, FirstFailure = error,
                    Rounds = new[] { new PairedRunPlan.RoundEvidence(
                        pair.PairId + "-candidate-r0", 0, rotation.Seed, rotation.Candidate.TargetSeat,
                        status, false, false, null, null, null, null, null, error) },
                }
                : rotation.Candidate,
        }).ToArray();
        return plan with { Pairs = new[] { pair with { Rotations = rotations } } };
    }

    private static PairedRunPlan.Plan CreatePartialPlan(bool mixed)
    {
        PairedRunPlan.Plan plan = PairedRunPlan.Create(1, 20261127, "candidate", "control");
        PairedRunPlan.Pair pair = plan.Pairs[0];
        PairedRunPlan.Rotation[] rotations = pair.Rotations.Select(rotation => rotation with
        {
            Candidate = mixed && rotation.RotationIndex == 1
                ? CreateFailureLeg(pair, rotation, rotation.Candidate, "failed", "later failure")
                : rotation.Candidate,
        }).ToArray();
        PairedRunPlan.Rotation first = rotations[0] with
        {
            Candidate = MakeCompleteLeg(pair, rotations[0], rotations[0].Candidate, "candidate", 25_000),
        };
        rotations[0] = first;
        if (!mixed)
        {
            rotations[0] = first with
            {
                Control = first.Control with { NotRunReason = "NOT_RUN: cancelled before execution." },
            };
        }
        else
        {
            rotations[0] = first with
            {
                Candidate = CreateFailureLeg(pair, first, first.Candidate, "timeout", "first timeout"),
                Control = MakeCompleteLeg(pair, first, first.Control, "control", 25_000),
            };
        }
        return plan with { Pairs = new[] { pair with { Rotations = rotations } } };
    }

    private static PairedRunPlan.Leg CreateFailureLeg(PairedRunPlan.Pair pair,
        PairedRunPlan.Rotation rotation, PairedRunPlan.Leg leg, string status, string error) => leg with
    {
        Status = status,
        NotRunReason = string.Empty,
        FirstFailure = error,
        Rounds = new[] { new PairedRunPlan.RoundEvidence(pair.PairId + "-" +
            (ReferenceEquals(leg, rotation.Candidate) ? "candidate" : "control") + "-r" + rotation.RotationIndex,
            rotation.RotationIndex, rotation.Seed, leg.TargetSeat, status, false, false,
            null, null, null, null, null, error) },
    };

    private static PairedRunPlan.Plan SetPair(PairedRunPlan.Plan plan, int pairArrayIndex,
        Func<PairedRunPlan.Pair, PairedRunPlan.Pair> update) => plan with
    {
        Pairs = plan.Pairs.Select((pair, index) => index == pairArrayIndex ? update(pair) : pair).ToArray(),
    };

    private static PairedRunPlan.Plan SetLeg(PairedRunPlan.Plan plan, int pairArrayIndex,
        int rotationIndex, string role, Func<PairedRunPlan.Leg, PairedRunPlan.Leg> update) =>
        SetPair(plan, pairArrayIndex, pair => pair with
        {
            Rotations = pair.Rotations.Select(rotation => rotation.RotationIndex != rotationIndex ? rotation :
                role == "candidate"
                    ? rotation with { Candidate = update(rotation.Candidate) }
                    : rotation with { Control = update(rotation.Control) }).ToArray(),
        });

    private static PairedRunPlan.Pair CreateNotRunPair(PairedRunPlan.Plan plan, int pairArrayIndex) =>
        PairedRunPlan.Create(plan.RequestedPairs, plan.MasterSeed, "candidate", "control").Pairs[pairArrayIndex];

    private static void AssertPairedEvidenceRejected(string name, PairedRunPlan.Plan plan)
    {
        try
        {
            _ = PairedStatistics.Calculate(plan);
        }
        catch (ArgumentException)
        {
            return;
        }
        throw new InvalidOperationException("invalid paired evidence was accepted: " + name);
    }

    private static async Task<LocalRoundSummary> WaitForTerminalAsync(
        string saveDirectory,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LocalRoundSummary summary;
            try
            {
                summary = await LocalTableHost.GetRoundSummaryAsync(
                    saveDirectory,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (LocalTableException exception) when (exception.ErrorKind == LocalTableErrorKind.Unavailable)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (summary.Finished)
            {
                return summary;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void WriteManifest(string root, string manifestPath)
    {
        File.WriteAllText(manifestPath, BuildManifest(root, manifestPath), new UTF8Encoding(false));
    }

    private static async Task<(string planPath, string manifestPath)> WritePairedPlanExclusiveAsync(
        string outputDirectory, PairedRunPlan.Plan plan, PairedStatistics.Summary statistics)
    {
        string fullOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string parent = Path.GetDirectoryName(fullOutput) ?? Directory.GetCurrentDirectory();
        string leaf = Path.GetFileName(fullOutput);
        if (string.IsNullOrWhiteSpace(leaf)) throw new IOException("Output directory must name a new child directory.");
        Directory.CreateDirectory(parent);
        if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
            throw new IOException("Output directory is already occupied: " + fullOutput);

        string lockPath = Path.Combine(parent, "." + leaf + ".paired-plan.lock");
        FileStream outputLock = new(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        string stagingDirectory = fullOutput + ".staging-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        try
        {
            if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
                throw new IOException("Output directory became occupied before publication: " + fullOutput);
            Directory.CreateDirectory(stagingDirectory);
            string stagedPlanPath = Path.Combine(stagingDirectory, "paired-plan.json");
            await using (var stream = new FileStream(stagedPlanPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, new { plan, statistics }, JsonOptions)
                    .ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            string stagedManifestPath = Path.Combine(stagingDirectory, "sha256.txt");
            string manifest = BuildManifest(stagingDirectory, stagedManifestPath);
            await using (var stream = new FileStream(stagedManifestPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(manifest).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            Directory.Move(stagingDirectory, fullOutput);
            return (Path.Combine(fullOutput, "paired-plan.json"), Path.Combine(fullOutput, "sha256.txt"));
        }
        finally
        {
            outputLock.Dispose();
            try { File.Delete(lockPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string BuildManifest(string root, string manifestPath)
    {
        var builder = new StringBuilder();
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !string.Equals(path, manifestPath, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (string file in files)
        {
            using FileStream stream = File.OpenRead(file);
            byte[] hash = SHA256.HashData(stream);
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            builder.Append(Convert.ToHexString(hash).ToLowerInvariant())
                .Append("  ").Append(relative).Append('\n');
        }
        return builder.ToString();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions JsonOptionsCompact = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class DeterministicEnvironment
    {
        private readonly ulong _seed;
        private ulong _state;
        private int _id;

        public DeterministicEnvironment(ulong seed)
        {
            _seed = seed;
            _state = seed;
        }

        public LocalHostEnvironment Create()
        {
            return new LocalHostEnvironment
            {
                NextInt = NextInt,
                NextDouble = () => NextUInt64() / (double)ulong.MaxValue,
                NewId = () => "ai-id-" + (_seed.ToString("X16", CultureInfo.InvariantCulture)) + "-" +
                              Interlocked.Increment(ref _id).ToString(CultureInfo.InvariantCulture),
            };
        }

        private int NextInt(int bound)
        {
            if (bound <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(bound));
            }

            return (int)(NextUInt64() % (ulong)bound);
        }

        private ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    private sealed class DecisionRecorder : ILocalAiDecisionObserver
    {
        private readonly object _gate = new();
        private readonly List<DecisionRecord> _records = new();

        public void OnDecision(LocalAiDecisionRecord record)
        {
            lock (_gate)
            {
                _records.Add(new DecisionRecord
                {
                    RoundId = record.RoundId,
                    Seat = record.Seat,
                    Phase = record.Phase,
                    DecisionKind = record.DecisionKind,
                    OptionId = record.OptionId,
                    CapabilityId = record.CapabilityId,
                    Status = record.Status,
                    ReasonCode = record.ReasonCode,
                    Detail = record.Detail,
                    StateVersion = record.StateVersion,
                    ProfileId = record.ProfileId,
                    StrategyId = record.StrategyId,
                    ControlEpoch = record.ControlEpoch,
                    RecoveryGeneration = record.RecoveryGeneration,
                    DecisionId = record.DecisionId,
                    RequestId = record.RequestId,
                    OfferId = record.OfferId,
                    WindowId = record.WindowId,
                    IsOfferChoice = record.IsOfferChoice,
                    HasThirdCandidate = record.HasThirdCandidate,
                    SafeDefaultOptionId = record.SafeDefaultOptionId,
                    LegalOptionCount = record.LegalOptionCount,
                    LegalCapabilities = record.LegalCapabilities,
                    CheatPointsBefore = record.CheatPointsBefore,
                    SpentThisRoundBefore = record.SpentThisRoundBefore,
                    OptionCost = record.OptionCost,
                    AuthoritativeStateVersionAfter = record.AuthoritativeStateVersionAfter,
                    EventSeq = record.EventSeq,
                    ReceiptStatus = record.ReceiptStatus,
                    Replayed = record.Replayed,
                    IsDefaultResolution = record.IsDefaultResolution,
                });
            }
        }

        public DecisionRecord[] Snapshot()
        {
            lock (_gate)
            {
                return _records.ToArray();
            }
        }
    }

    internal sealed class RunnerOptions
    {
        public int Rounds { get; private set; } = 100;
        public ulong Seed { get; private set; } = 20261111UL;
        public string OutputDirectory { get; private set; } = string.Empty;
        public int RoundTimeoutSeconds { get; private set; } = 180;
        public int RoundTimeoutMs { get; private set; }
        public int OverallTimeoutMinutes { get; private set; } = 120;
        public int OverallTimeoutMs { get; private set; }
        public List<string> SeatProfiles { get; } = new();
        public int PlanPairs { get; private set; }
        public int RunPairs { get; private set; }
        public string CandidateProfile { get; private set; } = "candidate";
        public string ControlProfile { get; private set; } = "control";
        public string OpponentProfile { get; private set; } = LocalAiProfiles.Basic;
        public string[] CharacterIds { get; private set; } =
            { PlayerCharacterIds.Octopus, PlayerCharacterIds.Octopus, PlayerCharacterIds.Octopus, PlayerCharacterIds.Octopus };
        public int RulesetVersion { get; private set; } = 1;
        public int MaxSpendPerRound { get; private set; } = 60;
        public int ReservePoints { get; private set; }
        public string PreregistrationPath { get; private set; } = string.Empty;
        public string PreregistrationSha256 { get; private set; } = string.Empty;
        public bool ExportDataset { get; private set; }
        public bool DisableAiCheats { get; private set; }
        public bool PairedRotations { get; private set; }
        public string AuthorizedSeatsArg { get; private set; } = "all";
        public int ShardMaxSamples { get; private set; } = 4096;
        public int ExportWorkers { get; private set; } = 1;
        public double TrainRatio { get; private set; } = 0.8;
        public double ValRatio { get; private set; } = 0.1;
        public double TestRatio { get; private set; } = 0.1;
        public string ExportContractSamplesPath { get; private set; } = string.Empty;
        public bool ExportPpoFixture { get; private set; }
        public string ModelDir { get; private set; } = string.Empty;
        public string ModelManifestPath { get; private set; } = string.Empty;
        public string OnnxModelPath { get; private set; } = string.Empty;
        public string ContractManifestPath { get; private set; } = string.Empty;
        public int OnnxIntraOpThreads { get; private set; } = 1;
        public int OnnxInterOpThreads { get; private set; } = 1;
        public ulong? PpoSampleSeed { get; private set; }
        public int HanchanMatches { get; private set; }
        public string PpoTruncationMode { get; private set; } = string.Empty;
        private bool HasOnnxThreadsOption { get; set; }
        public bool HasAnyOnnxOption =>
            !string.IsNullOrEmpty(ModelDir) ||
            !string.IsNullOrEmpty(ModelManifestPath) ||
            !string.IsNullOrEmpty(OnnxModelPath) ||
            !string.IsNullOrEmpty(ContractManifestPath) ||
            HasOnnxThreadsOption;

        public TimeSpan EffectiveRoundTimeout => RoundTimeoutMs > 0
            ? TimeSpan.FromMilliseconds(RoundTimeoutMs)
            : TimeSpan.FromSeconds(RoundTimeoutSeconds);

        public TimeSpan EffectiveOverallTimeout => OverallTimeoutMs > 0
            ? TimeSpan.FromMilliseconds(OverallTimeoutMs)
            : TimeSpan.FromMinutes(OverallTimeoutMinutes);

        private bool HasRoundsOption { get; set; }
        private bool HasSeatProfilesOption { get; set; }
        private bool HasCandidateProfileOption { get; set; }
        private bool HasControlProfileOption { get; set; }
        private bool HasOpponentProfileOption { get; set; }
        private bool HasCharacterIdsOption { get; set; }
        private bool HasRulesetVersionOption { get; set; }
        private bool HasMaxSpendOption { get; set; }
        private bool HasReservePointsOption { get; set; }
        private bool HasRoundTimeoutOption { get; set; }
        private bool HasOverallTimeoutOption { get; set; }
        private bool HasPreregOption { get; set; }

        public static RunnerOptions? Parse(string[] args)
        {
            var options = new RunnerOptions();
            var seenOptions = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                string name = args[i];
                if (!seenOptions.Add(name)) return null;

                switch (name)
                {
                    case "--export-dataset":
                        options.ExportDataset = true;
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        {
                            string maybeDir = args[++i];
                            if (string.IsNullOrWhiteSpace(maybeDir)) return null;
                            options.OutputDirectory = Path.GetFullPath(maybeDir);
                        }
                        continue;
                    case "--disable-ai-cheats":
                        options.DisableAiCheats = true;
                        continue;
                    case "--paired-rotations":
                        options.PairedRotations = true;
                        continue;
                    case "--export-ppo-fixture":
                        options.ExportPpoFixture = true;
                        continue;
                }

                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return null;
                }

                string value = args[++i];
                switch (name)
                {
                    case "--rounds":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rounds) || rounds < 1)
                            return null;
                        options.Rounds = rounds;
                        options.HasRoundsOption = true;
                        break;
                    case "--seed":
                        if (!ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed))
                            return null;
                        options.Seed = seed;
                        break;
                    case "--output":
                        options.OutputDirectory = Path.GetFullPath(value);
                        break;
                    case "--seat-profiles":
                        string[] profiles = value.Split(',', StringSplitOptions.None)
                            .Select(profile => profile.Trim()).ToArray();
                        if (profiles.Length < 2 || profiles.Length > 4 || profiles.Any(string.IsNullOrWhiteSpace))
                            return null;
                        options.SeatProfiles.AddRange(profiles);
                        options.HasSeatProfilesOption = true;
                        break;
                    case "--plan-pairs":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int planPairs) || planPairs < 1)
                            return null;
                        options.PlanPairs = planPairs;
                        break;
                    case "--run-pairs":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int runPairs) || runPairs < 1)
                            return null;
                        options.RunPairs = runPairs;
                        break;
                    case "--candidate-profile":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.CandidateProfile = value;
                        options.HasCandidateProfileOption = true;
                        break;
                    case "--control-profile":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.ControlProfile = value;
                        options.HasControlProfileOption = true;
                        break;
                    case "--opponent-profile":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.OpponentProfile = value;
                        options.HasOpponentProfileOption = true;
                        break;
                    case "--character-ids":
                        string[] chars = value.Split(',', StringSplitOptions.None)
                            .Select(c => c.Trim()).ToArray();
                        if (chars.Length != 4 || chars.Any(c => !PlayerCharacterIds.IsSupported(c)))
                            return null;
                        options.CharacterIds = chars;
                        options.HasCharacterIdsOption = true;
                        break;
                    case "--ruleset-version":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ruleset) || ruleset != 1)
                            return null;
                        options.RulesetVersion = ruleset;
                        options.HasRulesetVersionOption = true;
                        break;
                    case "--max-spend-per-round":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxSpend) || maxSpend < 0)
                            return null;
                        options.MaxSpendPerRound = maxSpend;
                        options.HasMaxSpendOption = true;
                        break;
                    case "--reserve-points":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int reserve) || reserve < 0)
                            return null;
                        options.ReservePoints = reserve;
                        options.HasReservePointsOption = true;
                        break;
                    case "--round-timeout-seconds":
                        if (options.RoundTimeoutMs > 0 ||
                            !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roundTimeout) || roundTimeout < 1)
                            return null;
                        options.RoundTimeoutSeconds = roundTimeout;
                        options.HasRoundTimeoutOption = true;
                        break;
                    case "--round-timeout-ms":
                        if (options.HasRoundTimeoutOption ||
                            !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roundTimeoutMs) || roundTimeoutMs < 1)
                            return null;
                        options.RoundTimeoutMs = roundTimeoutMs;
                        options.HasRoundTimeoutOption = true;
                        break;
                    case "--overall-timeout-minutes":
                        if (options.OverallTimeoutMs > 0 ||
                            !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int overallTimeout) || overallTimeout < 1)
                            return null;
                        options.OverallTimeoutMinutes = overallTimeout;
                        options.HasOverallTimeoutOption = true;
                        break;
                    case "--overall-timeout-ms":
                        if (options.HasOverallTimeoutOption ||
                            !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int overallTimeoutMs) || overallTimeoutMs < 1)
                            return null;
                        options.OverallTimeoutMs = overallTimeoutMs;
                        options.HasOverallTimeoutOption = true;
                        break;
                    case "--preregistration-path":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.PreregistrationPath = Path.GetFullPath(value);
                        options.HasPreregOption = true;
                        break;
                    case "--preregistration-sha256":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.PreregistrationSha256 = value.Trim();
                        options.HasPreregOption = true;
                        break;
                    case "--authorized-seats":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.AuthorizedSeatsArg = value.Trim();
                        break;
                    case "--shard-max-samples":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxSamples) || maxSamples < 1)
                            return null;
                        options.ShardMaxSamples = maxSamples;
                        break;
                    case "--export-workers":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int exportWorkers) || exportWorkers < 1 || exportWorkers > 64)
                            return null;
                        options.ExportWorkers = exportWorkers;
                        break;
                    case "--split-ratios":
                        string[] ratioParts = value.Split(',', StringSplitOptions.None);
                        if (ratioParts.Length != 3 ||
                            !double.TryParse(ratioParts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double rTrain) ||
                            !double.TryParse(ratioParts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double rVal) ||
                            !double.TryParse(ratioParts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double rTest) ||
                            !double.IsFinite(rTrain) || !double.IsFinite(rVal) || !double.IsFinite(rTest) ||
                            rTrain < 0.0 || rVal < 0.0 || rTest < 0.0 ||
                            Math.Abs((rTrain + rVal + rTest) - 1.0) > 1e-5)
                        {
                            return null;
                        }
                        options.TrainRatio = rTrain;
                        options.ValRatio = rVal;
                        options.TestRatio = rTest;
                        break;
                    case "--export-contract-samples":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.ExportContractSamplesPath = Path.GetFullPath(value);
                        break;
                    case "--model-dir":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.ModelDir = Path.GetFullPath(value);
                        break;
                    case "--model-manifest":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.ModelManifestPath = Path.GetFullPath(value);
                        break;
                    case "--onnx-model":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.OnnxModelPath = Path.GetFullPath(value);
                        break;
                    case "--contract-manifest":
                        if (string.IsNullOrWhiteSpace(value)) return null;
                        options.ContractManifestPath = Path.GetFullPath(value);
                        break;
                    case "--onnx-intra-op-threads":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intraThreads) || intraThreads < 1)
                            return null;
                        options.OnnxIntraOpThreads = intraThreads;
                        options.HasOnnxThreadsOption = true;
                        break;
                    case "--onnx-inter-op-threads":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int interThreads) || interThreads < 1)
                            return null;
                        options.OnnxInterOpThreads = interThreads;
                        options.HasOnnxThreadsOption = true;
                        break;
                    case "--hanchan-matches":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int matchCount) || matchCount < 1)
                            return null;
                        options.HanchanMatches = matchCount;
                        break;
                    case "--ppo-sample-seed":
                        if (!TryParseUInt64Seed(value, out ulong ppoSeed))
                            return null;
                        options.PpoSampleSeed = ppoSeed;
                        break;
                    case "--ppo-truncation-mode":
                        if (value is not ("none" or "mixed" or "soft_timeout" or "nan_output" or "backend_fault" or "auth_timeout" or "missing_telemetry"))
                            return null;
                        options.PpoTruncationMode = value;
                        break;
                    default:
                        return null;
                }
            }

            if (options.PlanPairs > 0 && options.RunPairs > 0) return null;
            if ((options.ExportPpoFixture || !string.IsNullOrEmpty(options.ExportContractSamplesPath)) && !options.ExportDataset)
            {
                return null;
            }
            if (options.ExportPpoFixture && !string.IsNullOrEmpty(options.ExportContractSamplesPath))
            {
                return null;
            }

            if (options.PlanPairs > 0 &&
                (options.HasRoundsOption || options.HasSeatProfilesOption ||
                 options.HasOpponentProfileOption || options.HasCharacterIdsOption ||
                 options.HasRulesetVersionOption || options.HasMaxSpendOption ||
                 options.HasReservePointsOption || options.HasPreregOption ||
                 options.HasRoundTimeoutOption || options.HasOverallTimeoutOption ||
                 options.ExportDataset || options.HasAnyOnnxOption))
            {
                return null;
            }

            bool ppoDatasetExport = options.ExportDataset &&
                                   options.PpoSampleSeed.HasValue &&
                                   options.RunPairs == 0 &&
                                   !options.ExportPpoFixture &&
                                   string.IsNullOrEmpty(options.ExportContractSamplesPath);
            if (options.HanchanMatches > 0 &&
                (!ppoDatasetExport || options.HasRoundsOption || options.PairedRotations || options.PlanPairs > 0 ||
                 options.RulesetVersion != 1 || options.PpoTruncationMode is not ("" or "none")))
            {
                return null;
            }

            if ((options.PpoSampleSeed.HasValue || !string.IsNullOrEmpty(options.PpoTruncationMode)) && !ppoDatasetExport)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(options.PpoTruncationMode) && !options.PpoSampleSeed.HasValue)
            {
                return null;
            }

            if (options.HasAnyOnnxOption &&
                ((options.ExportDataset && !ppoDatasetExport) || (!options.ExportDataset && options.RunPairs == 0)))
            {
                return null;
            }

            if (options.RunPairs > 0)
            {
                if ((long)options.RunPairs * 8L > int.MaxValue)
                    return null;
                if (options.HasRoundsOption || options.HasSeatProfilesOption)
                    return null;
                if (!options.HasCandidateProfileOption)
                    options.CandidateProfile = LocalAiProfiles.ScoredCheatBasic;
                if (!options.HasControlProfileOption)
                    options.ControlProfile = LocalAiProfiles.RandomCheatBasic;
            }
            else if (options.PlanPairs > 0)
            {
                if ((long)options.PlanPairs * 8L > int.MaxValue)
                    return null;
            }
            else
            {
                if (options.HasCandidateProfileOption || options.HasControlProfileOption ||
                    options.HasOpponentProfileOption || options.HasPreregOption)
                    return null;
            }

            if (options.ExportDataset)
            {
                if (string.IsNullOrWhiteSpace(options.OutputDirectory))
                {
                    return null;
                }
                if (options.RunPairs == 0 && string.IsNullOrEmpty(options.ExportContractSamplesPath) && !options.ExportPpoFixture)
                {
                    long totalEpisodes = (long)options.Rounds * (options.PairedRotations ? 4L : 1L);
                    if (totalEpisodes <= 0 || totalEpisodes > int.MaxValue)
                    {
                        return null;
                    }
                }
            }
            else if (string.IsNullOrEmpty(options.OutputDirectory))
            {
                options.OutputDirectory = Path.Combine(
                    Directory.GetCurrentDirectory(),
                    "build",
                    "cheat-ai-100",
                    Guid.NewGuid().ToString("N"));
            }

            return options;
        }

        private static bool TryParseUInt64Seed(string raw, out ulong value)
        {
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return ulong.TryParse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            }

            return ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }

    private sealed class PairedRoundTelemetry
    {
        public string PairId { get; set; } = string.Empty;
        public int PairIndex { get; set; }
        public int RotationIndex { get; set; }
        public string Leg { get; set; } = string.Empty;
        public int TargetSeat { get; set; }
        public string TargetProfileId { get; set; } = string.Empty;
        public string OpponentProfileId { get; set; } = string.Empty;
        public string[] CharacterIds { get; set; } = Array.Empty<string>();
        public int RulesetVersion { get; set; }
        public string RotationSeedHex { get; set; } = string.Empty;
        public string ShuffleSeedHex { get; set; } = string.Empty;
        public string[] SeatSeedHexes { get; set; } = Array.Empty<string>();
        public string RoomId { get; set; } = string.Empty;
        public string RoundId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool Terminal { get; set; }
        public bool Passed { get; set; }
        public string OutcomeCode { get; set; } = string.Empty;
        public int WinnerSeat { get; set; } = -1;
        public int LoserSeat { get; set; } = -1;
        public long[] FinalScores { get; set; } = Array.Empty<long>();
        public int RemainingRiichiSticks { get; set; }
        public int WallAssignedCount { get; set; }
        public bool WallConserved { get; set; }
        public string[] ConservationErrors { get; set; } = Array.Empty<string>();
        public int[] CheatBalances { get; set; } = Array.Empty<int>();
        public SeatCheatUsageRecord[] SeatCheatUsage { get; set; } = Array.Empty<SeatCheatUsageRecord>();
        public long StateVersion { get; set; }
        public long DurationMilliseconds { get; set; }
        public DateTimeOffset StartedUtc { get; set; }
        public DateTimeOffset FinishedUtc { get; set; }
        public string Error { get; set; } = string.Empty;
        public bool ModelSessionBound { get; set; }
        public SeatBindingTelemetry[] SeatBindings { get; set; } = Array.Empty<SeatBindingTelemetry>();
        public InferenceMetricsTelemetry? InferenceMetrics { get; set; }
        public RoundReconciliation Reconciliation { get; set; } = new();
        public RoundBehaviorStats BehaviorStats { get; set; } = new();
    }

    private sealed class SeatBindingTelemetry
    {
        public int Seat { get; set; }
        public string ProfileId { get; set; } = string.Empty;
        public string RequestedStrategyId { get; set; } = string.Empty;
        public string EffectiveStrategyId { get; set; } = string.Empty;
        public string ModelVersion { get; set; } = string.Empty;
        public bool UsesModelInference { get; set; }
        public bool IsDegradedFallback { get; set; }
        public string FallbackReason { get; set; } = string.Empty;
        public bool CheatsEnabled { get; set; }
    }

    private sealed class InferenceMetricsTelemetry
    {
        public long TotalRequests { get; set; }
        public long ModelSucceededCount { get; set; }
        public long EncodingFallbackCount { get; set; }
        public long BudgetSkippedCount { get; set; }
        public long RemainingBelowMinimumCount { get; set; }
        public long NonPositiveBudgetCount { get; set; }
        public long CircuitBreakerOpenSkipCount { get; set; }
        public long SlotUnavailableCount { get; set; }
        public long AuthoritativeDeadlineReachedCount { get; set; }
        public long SoftTimeoutCount { get; set; }
        public long BackendErrorFallbackCount { get; set; }
        public long BackendCancelledCount { get; set; }
        public long InvalidOutputFallbackCount { get; set; }
        public long LateResultDiscardedCount { get; set; }
        public long InvalidatedResultDiscardedCount { get; set; }
        public long StaleWindowRejectedCount { get; set; }
        public long ReconciledOriginalRequestCount { get; set; }
        public long CircuitBreakerTripsCount { get; set; }
        public long ShutdownTimedOutWorkersCount { get; set; }
        public int MaxConcurrentWorkers { get; set; }
        public int PeakConcurrentWorkers { get; set; }
        public int AvailableSlotCount { get; set; }
        public int InUseSlotCount { get; set; }
        public int CancelledPendingExitSlotCount { get; set; }

        public static InferenceMetricsTelemetry FromSnapshot(AiInferenceMetricsSnapshot m) => new()
        {
            TotalRequests = m.TotalRequests,
            ModelSucceededCount = m.ModelSucceededCount,
            EncodingFallbackCount = m.EncodingFallbackCount,
            BudgetSkippedCount = m.BudgetSkippedCount,
            RemainingBelowMinimumCount = m.RemainingBelowMinimumCount,
            NonPositiveBudgetCount = m.NonPositiveBudgetCount,
            CircuitBreakerOpenSkipCount = m.CircuitBreakerOpenSkipCount,
            SlotUnavailableCount = m.SlotUnavailableCount,
            AuthoritativeDeadlineReachedCount = m.AuthoritativeDeadlineReachedCount,
            SoftTimeoutCount = m.SoftTimeoutCount,
            BackendErrorFallbackCount = m.BackendErrorFallbackCount,
            BackendCancelledCount = m.BackendCancelledCount,
            InvalidOutputFallbackCount = m.InvalidOutputFallbackCount,
            LateResultDiscardedCount = m.LateResultDiscardedCount,
            InvalidatedResultDiscardedCount = m.InvalidatedResultDiscardedCount,
            StaleWindowRejectedCount = m.StaleWindowRejectedCount,
            ReconciledOriginalRequestCount = m.ReconciledOriginalRequestCount,
            CircuitBreakerTripsCount = m.CircuitBreakerTripsCount,
            ShutdownTimedOutWorkersCount = m.ShutdownTimedOutWorkersCount,
            MaxConcurrentWorkers = m.MaxConcurrentWorkers,
            PeakConcurrentWorkers = m.PeakConcurrentWorkers,
            AvailableSlotCount = m.AvailableSlotCount,
            InUseSlotCount = m.InUseSlotCount,
            CancelledPendingExitSlotCount = m.CancelledPendingExitSlotCount,
        };
    }

    private sealed class SeatCheatUsageRecord
    {
        public int Seat { get; set; }
        public string Reason { get; set; } = string.Empty;
        public int Count { get; set; }
        public int SpentPoints { get; set; }
    }

    private sealed class RoundReconciliation
    {
        public bool Passed { get; set; }
        public string Error { get; set; } = string.Empty;
        public int TotalDecisions { get; set; }
        public int OrdinarySelectedCount { get; set; }
        public int CheatOpportunityWindows { get; set; }
    }

    private sealed class ReconciliationAggregate
    {
        public int CheckedCompleteRounds { get; set; }
        public int PassedRounds { get; set; }
        public int FailedRounds { get; set; }
        public bool AllPassed { get; set; }
    }

    private sealed class RoundBehaviorStats
    {
        public int TargetSeatSpentPoints { get; set; }
        public int OrdinaryWindows { get; set; }
        public int RiichiOpportunities { get; set; }
        public int RiichiAccepted { get; set; }
        public int MeldOpportunities { get; set; }
        public int MeldAccepted { get; set; }
        public int WinOpportunities { get; set; }
        public int WinAccepted { get; set; }
        public int TileMarkOpportunities { get; set; }
        public int TileMarkActivationsAccepted { get; set; }
        public int SleeveBloomOpportunities { get; set; }
        public int SleeveBloomActivationsAccepted { get; set; }
        public int BeamSwapOpportunities { get; set; }
        public int BeamSwapActivationsAccepted { get; set; }
        public int CheatSkips { get; set; }
        public int CheatOfferWindows { get; set; }
        public int ThirdCandidateAppearances { get; set; }
        public int SafeDefaultResolutions { get; set; }
        public int CheatRejected { get; set; }
        public int TimeoutDefaults { get; set; }
        public int StrategyFallbacks { get; set; }
        public int ModelOrdinarySelected { get; set; }
        public int ModelOrdinaryAccepted { get; set; }
        public int ModelOrdinaryRejected { get; set; }
        public int FallbackOrdinarySelected { get; set; }
        public int FallbackOrdinaryAccepted { get; set; }
        public int HeuristicOrdinarySelected { get; set; }
        public int HeuristicOrdinaryAccepted { get; set; }
        public int OrdinaryFallbacks { get; set; }
        public long SchedulerTotalRequests { get; set; }
        public long SchedulerModelSucceeded { get; set; }
        public long SchedulerSoftTimeouts { get; set; }
        public long SchedulerBackendErrorFallbacks { get; set; }
        public long SchedulerBackendCancelled { get; set; }
        public long SchedulerInvalidOutputFallbacks { get; set; }
        public long SchedulerEncodingFallbacks { get; set; }
        public long SchedulerBudgetSkipped { get; set; }
        public long SchedulerAuthoritativeDeadlines { get; set; }
        public long SchedulerLateResultsDiscarded { get; set; }
        public long SchedulerInvalidatedResultsDiscarded { get; set; }
        public long SchedulerShutdownTimedOutWorkers { get; set; }
        public int SchedulerPostShutdownInUseSlots { get; set; }
        public int SchedulerPostShutdownCancelledPendingSlots { get; set; }
    }

    private sealed class BehaviorAggregate
    {
        public LegBehaviorAggregate Candidate { get; set; } = new();
        public LegBehaviorAggregate Control { get; set; } = new();
    }

    private sealed class LegBehaviorAggregate
    {
        public string ProfileId { get; set; } = string.Empty;
        public int CompleteRounds { get; set; }
        public int TotalSpentPoints { get; set; }
        public int OrdinaryWindows { get; set; }
        public int RiichiOpportunities { get; set; }
        public int RiichiAccepted { get; set; }
        public int MeldOpportunities { get; set; }
        public int MeldAccepted { get; set; }
        public int WinOpportunities { get; set; }
        public int WinAccepted { get; set; }
        public int TileMarkOpportunities { get; set; }
        public int TileMarkActivationsAccepted { get; set; }
        public int SleeveBloomOpportunities { get; set; }
        public int SleeveBloomActivationsAccepted { get; set; }
        public int BeamSwapOpportunities { get; set; }
        public int BeamSwapActivationsAccepted { get; set; }
        public int CheatSkips { get; set; }
        public int CheatOfferWindows { get; set; }
        public int ThirdCandidateAppearances { get; set; }
        public int SafeDefaultResolutions { get; set; }
        public int CheatRejected { get; set; }
        public int TimeoutDefaults { get; set; }
        public int StrategyFallbacks { get; set; }
        public int ModelOrdinarySelected { get; set; }
        public int ModelOrdinaryAccepted { get; set; }
        public int ModelOrdinaryRejected { get; set; }
        public int FallbackOrdinarySelected { get; set; }
        public int FallbackOrdinaryAccepted { get; set; }
        public int HeuristicOrdinarySelected { get; set; }
        public int HeuristicOrdinaryAccepted { get; set; }
        public int OrdinaryFallbacks { get; set; }
        public long SchedulerTotalRequests { get; set; }
        public long SchedulerModelSucceeded { get; set; }
        public long SchedulerSoftTimeouts { get; set; }
        public long SchedulerBackendErrorFallbacks { get; set; }
        public long SchedulerBackendCancelled { get; set; }
        public long SchedulerInvalidOutputFallbacks { get; set; }
        public long SchedulerEncodingFallbacks { get; set; }
        public long SchedulerBudgetSkipped { get; set; }
        public long SchedulerAuthoritativeDeadlines { get; set; }
        public long SchedulerLateResultsDiscarded { get; set; }
        public long SchedulerInvalidatedResultsDiscarded { get; set; }
        public long SchedulerShutdownTimedOutWorkers { get; set; }
        public long SchedulerPostShutdownInUseSlots { get; set; }
        public long SchedulerPostShutdownCancelledPendingSlots { get; set; }
    }

    private sealed class RunSummary
    {
        public DateTimeOffset StartedUtc { get; set; }
        public DateTimeOffset FinishedUtc { get; set; }
        public long TotalWallClockMilliseconds { get; set; }
        public int RequestedRounds { get; set; }
        public int CompletedRounds { get; set; }
        public int FailedRounds { get; set; }
        public int NotRunRounds { get; set; }
        public bool OverallPassed { get; set; }
        public string FirstFailure { get; set; } = string.Empty;
        public ulong MasterSeed { get; set; }
        public string ProfileId { get; set; } = string.Empty;
        public string CommandLine { get; set; } = string.Empty;
        public int TotalCheatCharges { get; set; }
        public int TotalCheatSpentPoints { get; set; }
        public Dictionary<string, CheatUsageRecord> CheatUsageByReason { get; set; } = new();
        public Dictionary<string, int> OutcomeCounts { get; set; } = new();
        public double AverageRoundMilliseconds { get; set; }
        public RoundRecord[] Rounds { get; set; } = Array.Empty<RoundRecord>();
    }

    private sealed class RoundRecord
    {
        public int RoundIndex { get; set; }
        public ulong Seed { get; set; }
        public string RoomId { get; set; } = string.Empty;
        public string RoundId { get; set; } = string.Empty;
        public DateTimeOffset StartedUtc { get; set; }
        public DateTimeOffset FinishedUtc { get; set; }
        public long DurationMilliseconds { get; set; }
        public bool Terminal { get; set; }
        public bool Passed { get; set; }
        public string OutcomeCode { get; set; } = string.Empty;
        public int WinnerSeat { get; set; } = -1;
        public int LoserSeat { get; set; } = -1;
        public long[] FinalScores { get; set; } = Array.Empty<long>();
        public int RemainingRiichiSticks { get; set; }
        public int WallAssignedCount { get; set; }
        public bool WallConserved { get; set; }
        public string[] ConservationErrors { get; set; } = Array.Empty<string>();
        public int[] CheatBalances { get; set; } = Array.Empty<int>();
        public CheatUsageRecord[] CheatUsage { get; set; } = Array.Empty<CheatUsageRecord>();
        public long StateVersion { get; set; }
        public string Error { get; set; } = string.Empty;
        public DecisionRecord[] Decisions { get; set; } = Array.Empty<DecisionRecord>();
        public int DecisionCount { get; set; }
        public int OrdinaryDecisionCount { get; set; }
        public int CheatAcceptedCount { get; set; }
        public int CheatChargeCount { get; set; }
        public int CheatRejectedCount { get; set; }
        public int FallbackCount { get; set; }
    }

    private sealed class CheatUsageRecord
    {
        public string Reason { get; set; } = string.Empty;
        public int Count { get; set; }
        public int SpentPoints { get; set; }
    }

    private sealed class DecisionRecord
    {
        public string RoundId { get; set; } = string.Empty;
        public int Seat { get; set; }
        public string Phase { get; set; } = string.Empty;
        public string DecisionKind { get; set; } = string.Empty;
        public string OptionId { get; set; } = string.Empty;
        public string CapabilityId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string ReasonCode { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public long StateVersion { get; set; }
        public string ProfileId { get; set; } = string.Empty;
        public string StrategyId { get; set; } = string.Empty;
        public long ControlEpoch { get; set; }
        public long RecoveryGeneration { get; set; }
        public string DecisionId { get; set; } = string.Empty;
        public string RequestId { get; set; } = string.Empty;
        public string OfferId { get; set; } = string.Empty;
        public string WindowId { get; set; } = string.Empty;
        public bool IsOfferChoice { get; set; }
        public bool HasThirdCandidate { get; set; }
        public string SafeDefaultOptionId { get; set; } = string.Empty;
        public int LegalOptionCount { get; set; }
        public string LegalCapabilities { get; set; } = string.Empty;
        public int? CheatPointsBefore { get; set; }
        public int? SpentThisRoundBefore { get; set; }
        public int? OptionCost { get; set; }
        public long? AuthoritativeStateVersionAfter { get; set; }
        public long? EventSeq { get; set; }
        public string ReceiptStatus { get; set; } = string.Empty;
        public bool Replayed { get; set; }
        public bool IsDefaultResolution { get; set; }
    }

    internal static class ExportOrderCoordinator
    {
        public sealed record ExecutionStats(int LaunchedCount, int WhenAnyWaitCount);

        public static async Task<ExecutionStats> RunOrderedAsync<T>(
            int totalItems,
            int maxWorkers,
            Func<int, CancellationToken, Task<T>> runItemAsync,
            Action<int, T> consumeOrdered,
            CancellationToken cancellationToken)
        {
            if (totalItems < 0) throw new ArgumentOutOfRangeException(nameof(totalItems));
            if (maxWorkers < 1) throw new ArgumentOutOfRangeException(nameof(maxWorkers));
            if (totalItems == 0) return new ExecutionStats(0, 0);

            int workers = Math.Min(maxWorkers, totalItems);
            var activeTasks = new Dictionary<int, Task<T>>(workers);
            var completedResults = new Dictionary<int, T>();
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            int nextLaunch = 0;
            int nextFlush = 0;
            int whenAnyWaits = 0;

            try
            {
                while (nextFlush < totalItems)
                {
                    linkedCts.Token.ThrowIfCancellationRequested();

                    while (completedResults.Remove(nextFlush, out T? readyItem))
                    {
                        linkedCts.Token.ThrowIfCancellationRequested();
                        consumeOrdered(nextFlush, readyItem);
                        nextFlush++;
                    }

                    if (nextFlush >= totalItems)
                    {
                        break;
                    }

                    while (nextLaunch < totalItems &&
                           activeTasks.Count < workers &&
                           (nextLaunch - nextFlush) < (workers * 2))
                    {
                        linkedCts.Token.ThrowIfCancellationRequested();
                        int jobIdx = nextLaunch++;
                        activeTasks[jobIdx] = Task.Run(() => runItemAsync(jobIdx, linkedCts.Token), linkedCts.Token);
                    }

                    if (activeTasks.Count == 0)
                    {
                        throw new InvalidOperationException(
                            $"ExportOrderCoordinator stalled with no active tasks at index {nextFlush}/{totalItems}.");
                    }

                    whenAnyWaits++;
                    Task<T> finished = await Task.WhenAny(activeTasks.Values).ConfigureAwait(false);
                    int finishedIdx = -1;
                    foreach (KeyValuePair<int, Task<T>> kvp in activeTasks)
                    {
                        if (ReferenceEquals(kvp.Value, finished))
                        {
                            finishedIdx = kvp.Key;
                            break;
                        }
                    }

                    if (finishedIdx < 0)
                    {
                        throw new InvalidOperationException("Completed task missing from activeTasks.");
                    }

                    activeTasks.Remove(finishedIdx);
                    T result = await finished.ConfigureAwait(false);
                    completedResults[finishedIdx] = result;
                }

                linkedCts.Token.ThrowIfCancellationRequested();
                return new ExecutionStats(nextLaunch, whenAnyWaits);
            }
            catch
            {
                try { linkedCts.Cancel(); }
                catch (ObjectDisposedException) { }

                if (activeTasks.Count > 0)
                {
                    await Task.WhenAll(activeTasks.Values.Select(ObserveAndIgnoreAsync)).ConfigureAwait(false);
                }

                throw;
            }
        }

        private static async Task ObserveAndIgnoreAsync<T>(Task<T> task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        public static async Task<int> RunSelfTestAsync()
        {
            // 1. Slow-head / full-window / remaining-items (> 2*workers) non-spin verification (D-2-01)
            var headGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var index3Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var consumed = new List<int>();
            int activeCount = 0;
            int maxActiveObserved = 0;
            int maxLaunchedMinusConsumed = 0;
            var runTask = RunOrderedAsync<int>(
                totalItems: 7,
                maxWorkers: 2,
                runItemAsync: async (idx, ct) =>
                {
                    int curActive = Interlocked.Increment(ref activeCount);
                    while (true)
                    {
                        int prev = Volatile.Read(ref maxActiveObserved);
                        if (curActive <= prev || Interlocked.CompareExchange(ref maxActiveObserved, curActive, prev) == prev)
                            break;
                    }
                    int winSpan = (idx + 1) - consumed.Count;
                    if (winSpan > Volatile.Read(ref maxLaunchedMinusConsumed))
                    {
                        Volatile.Write(ref maxLaunchedMinusConsumed, winSpan);
                    }
                    try
                    {
                        if (idx == 0)
                        {
                            return await headGate.Task.WaitAsync(ct).ConfigureAwait(false);
                        }
                        if (idx == 3)
                        {
                            index3Done.TrySetResult(true);
                        }
                        return idx;
                    }
                    finally
                    {
                        Interlocked.Decrement(ref activeCount);
                    }
                },
                consumeOrdered: (_, val) => consumed.Add(val),
                cancellationToken: CancellationToken.None);

            await index3Done.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await Task.Delay(150).ConfigureAwait(false);
            if (runTask.IsCompleted)
            {
                Console.Error.WriteLine("FAIL: RunOrderedAsync finished before slow head completed.");
                return 1;
            }
            if (consumed.Count != 0)
            {
                Console.Error.WriteLine("FAIL: out-of-order flush while head 0 was blocked: " + string.Join(",", consumed));
                return 1;
            }

            headGate.TrySetResult(0);
            ExecutionStats stats1 = await runTask.ConfigureAwait(false);
            if (!consumed.SequenceEqual(new[] { 0, 1, 2, 3, 4, 5, 6 }))
            {
                Console.Error.WriteLine("FAIL: out-of-order or incomplete consumption: " + string.Join(",", consumed));
                return 1;
            }
            if (stats1.WhenAnyWaitCount > 7)
            {
                Console.Error.WriteLine($"FAIL: busy-spin detected in ExportOrderCoordinator: waits={stats1.WhenAnyWaitCount}");
                return 1;
            }
            if (maxActiveObserved > 2)
            {
                Console.Error.WriteLine($"FAIL: bounded worker limit exceeded: maxActive={maxActiveObserved} > 2");
                return 1;
            }

            // 2. Worker exception triggers cancel + full worker drain before return
            int launched2 = 0;
            int drained2 = 0;
            try
            {
                await RunOrderedAsync<int>(
                    totalItems: 6,
                    maxWorkers: 3,
                    runItemAsync: async (idx, ct) =>
                    {
                        Interlocked.Increment(ref launched2);
                        try
                        {
                            if (idx == 1)
                            {
                                throw new InvalidOperationException("worker-boom");
                            }
                            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                            return idx;
                        }
                        finally
                        {
                            await Task.Delay(30, CancellationToken.None).ConfigureAwait(false);
                            Interlocked.Increment(ref drained2);
                        }
                    },
                    consumeOrdered: (_, _) => { },
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);
                Console.Error.WriteLine("FAIL: expected worker-boom exception.");
                return 1;
            }
            catch (InvalidOperationException ex) when (ex.Message == "worker-boom")
            {
                if (Volatile.Read(ref drained2) != Volatile.Read(ref launched2))
                {
                    Console.Error.WriteLine($"FAIL: worker-boom returned before full drain: drained={drained2} launched={launched2}");
                    return 1;
                }
            }

            // 3. Consumer (AddEpisode) exception triggers cancel + full worker drain before return
            int launched3 = 0;
            int drained3 = 0;
            try
            {
                await RunOrderedAsync<int>(
                    totalItems: 6,
                    maxWorkers: 3,
                    runItemAsync: async (idx, ct) =>
                    {
                        Interlocked.Increment(ref launched3);
                        try
                        {
                            if (idx == 0)
                            {
                                return 0;
                            }
                            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                            return idx;
                        }
                        finally
                        {
                            await Task.Delay(30, CancellationToken.None).ConfigureAwait(false);
                            Interlocked.Increment(ref drained3);
                        }
                    },
                    consumeOrdered: (idx, _) =>
                    {
                        if (idx == 0) throw new IOException("consumer-boom");
                    },
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);
                Console.Error.WriteLine("FAIL: expected consumer-boom exception.");
                return 1;
            }
            catch (IOException ex) when (ex.Message == "consumer-boom")
            {
                if (Volatile.Read(ref drained3) != Volatile.Read(ref launched3))
                {
                    Console.Error.WriteLine($"FAIL: consumer-boom returned before full drain: drained={drained3} launched={launched3}");
                    return 1;
                }
            }

            // 4. Timeout cancellation drains all active workers before returning
            int launched4 = 0;
            int drained4 = 0;
            using var cts4 = new CancellationTokenSource(50);
            try
            {
                await RunOrderedAsync<int>(
                    totalItems: 4,
                    maxWorkers: 2,
                    runItemAsync: async (idx, ct) =>
                    {
                        Interlocked.Increment(ref launched4);
                        try
                        {
                            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                            return idx;
                        }
                        finally
                        {
                            await Task.Delay(30, CancellationToken.None).ConfigureAwait(false);
                            Interlocked.Increment(ref drained4);
                        }
                    },
                    consumeOrdered: (_, _) => { },
                    cancellationToken: cts4.Token).ConfigureAwait(false);
                Console.Error.WriteLine("FAIL: expected OperationCanceledException.");
                return 1;
            }
            catch (OperationCanceledException)
            {
                if (Volatile.Read(ref drained4) != Volatile.Read(ref launched4))
                {
                    Console.Error.WriteLine($"FAIL: cancel returned before full drain: drained={drained4} launched={launched4}");
                    return 1;
                }
            }

            Console.WriteLine(
                $"PASS export coordinator self-test: slowHeadWaits={stats1.WhenAnyWaitCount} " +
                $"workerDrain={drained2}/{launched2} consumerDrain={drained3}/{launched3} cancelDrain={drained4}/{launched4}");
            return 0;
        }
    }
}
