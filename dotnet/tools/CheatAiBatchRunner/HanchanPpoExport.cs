using System.Diagnostics;
using System.Globalization;
using Mahjong.Ai;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal static partial class Program
{
    private const string HanchanExportMode = "ppo-hanchan-localhost";
    private const int MaxRolloutHandsPerMatch = 128;

    private static async Task<int> RunHanchanPpoExportAsync(RunnerOptions options, bool[] authorizedSeats)
    {
        string[] profiles = options.SeatProfiles.ToArray();
        if (!authorizedSeats.Where((allowed, seat) => allowed && UsesModelProfile(profiles[seat])).Any())
        {
            Console.Error.WriteLine("ERROR: no model seat is authorized for the hanchan rollout.");
            return 2;
        }

        var (handle, error) = await PrepareOnnxSessionIfNeededAsync(options, profiles).ConfigureAwait(false);
        if (error != 0 || handle == null) return error != 0 ? error : 2;
        using var model = handle;
        using var cancellation = new CancellationTokenSource(options.EffectiveOverallTimeout);
        ConsoleCancelEventHandler cancel = (_, args) =>
        {
            args.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        var watch = Stopwatch.StartNew();
        int completedMatches = 0;
        int completedHands = 0;
        using var heartbeat = new Timer(
            _ => Console.WriteLine($"heartbeat stage=export-hanchan elapsed={watch.Elapsed} matches={Volatile.Read(ref completedMatches)}/{options.HanchanMatches} hands={Volatile.Read(ref completedHands)}"),
            null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

        // These private round stores retain the authority receipts until the sidecar is built.
        string runtimeRoot = Path.Combine(Path.GetTempPath(), "mahjong-hanchan-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var exporter = DatasetExporter.CreateExclusive(new DatasetExportOptions
            {
                OutputDirectory = options.OutputDirectory,
                RulesetVersion = "v5-riichi-standard-1",
                RulesetVersionNumber = options.RulesetVersion,
                ShardMaxSamples = options.ShardMaxSamples,
                TrainRatio = options.TrainRatio,
                ValRatio = options.ValRatio,
                TestRatio = options.TestRatio,
                AiCheatsEnabled = false,
                ExportMode = HanchanExportMode,
                RequirePpoSidecar = true,
                SeatMetadata = Enumerable.Range(0, 4).Select(seat => (object)new
                {
                    seat,
                    profile_id = profiles[seat],
                    cheat_enabled = false,
                    character_id = options.CharacterIds[seat],
                    model_id = UsesModelProfile(profiles[seat]) ? model.Info.ModelId : null,
                    onnx_sha256 = UsesModelProfile(profiles[seat]) ? model.Info.OnnxSha256 : null,
                    ppo_sampling = UsesModelProfile(profiles[seat]),
                }).ToArray(),
            });

            var episodes = new List<object>();
            var matches = new List<object>();
            // Run matches in order so the RNG ordinal is contiguous across all hands.
            for (int index = 1; index <= options.HanchanMatches; index++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                ulong seed = unchecked(options.Seed + (ulong)index * 0x9E3779B97F4A7C15UL);
                string baseSeed = "0x" + seed.ToString("X16", CultureInfo.InvariantCulture);
                string group = "hanchan-" + baseSeed;
                string matchId = "hc-" + index.ToString("D4", CultureInfo.InvariantCulture);
                var environment = new DeterministicEnvironment(PairedRunPlan.DeriveShuffleSeed(seed));
                ulong[] seatSeeds = Enumerable.Range(0, 4).Select(seat => PairedRunPlan.DeriveSeatStrategySeed(seed, seat)).ToArray();
                string[] seatSeedHex = seatSeeds.Select(value => "0x" + value.ToString("X16", CultureInfo.InvariantCulture)).ToArray();
                var optionsForMatch = new LocalMatchHostOptions
                {
                    MatchId = matchId,
                    SaveDirectory = runtimeRoot,
                    RulesetVersion = options.RulesetVersion,
                    Environment = environment.Create(),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    CharacterIds = options.CharacterIds,
                    Rules = new MatchRuleConfig(MatchLength.Hanchan),
                    DeclareAgariYameAtFinalRound = true,
                    Ai = new LocalAiOptions
                    {
                        Seed = PairedRunPlan.DeriveStrategyBaseSeed(seed),
                        SeatProfiles = Enumerable.Range(0, 4).Select(seat => BuildSeatProfile(
                            profiles[seat], seatSeeds[seat], 0, 0, true, model.Info)).ToArray(),
                    },
                    AiDatasetAuthorizedSeats = authorizedSeats,
                };
                await using var match = await LocalMatchCoordinator.OpenAsync(optionsForMatch, cancellation.Token).ConfigureAwait(false);
                var hands = new List<object>();
                LocalMatchSnapshot snapshot = match.Snapshot;
                while (!snapshot.Finished)
                {
                    if (hands.Count >= MaxRolloutHandsPerMatch)
                    {
                        throw new InvalidOperationException($"{matchId} exceeded {MaxRolloutHandsPerMatch} hands without settlement.");
                    }

                    using var roundTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                    roundTimeout.CancelAfter(options.EffectiveRoundTimeout);
                    CancellationToken roundToken = roundTimeout.Token;
                    int sampleOrdinal = completedHands + 1;
                    ulong sampleSeed = OnnxPpoSamplingInferenceSession.DeriveRoundSamplingSeed(options.PpoSampleSeed!.Value, sampleOrdinal);
                    var sampling = new OnnxPpoSamplingInferenceSession(model.Session, sampleSeed);
                    var collector = new DatasetEpisodeCollector();
                    optionsForMatch.Ai.ModelSession = sampling;
                    optionsForMatch.AiDatasetObserver = collector;
                    LocalMatchSnapshot initial = snapshot;
                    LocalMatchRound round = await match.OpenRoundAsync(roundToken).ConfigureAwait(false);
                    var session = new TableSession(round.Channel, new InMemoryOutboxStore());
                    await session.OpenAsync(new TableSessionOpenRequest(round.Ticket, "hanchan-rollout"), roundToken).ConfigureAwait(false);

                    using var drainCancellation = CancellationTokenSource.CreateLinkedTokenSource(roundToken);
                    Task drain = DrainHanchanSessionAsync(session, drainCancellation.Token);
                    LocalRoundSummary summary;
                    try
                    {
                        string saveDirectory = Path.Combine(runtimeRoot, matchId, "r" + round.Ordinal.ToString(CultureInfo.InvariantCulture));
                        Task<LocalRoundSummary> finish = WaitForTerminalAsync(saveDirectory, roundToken);
                        if (await Task.WhenAny(finish, drain).ConfigureAwait(false) == drain)
                        {
                            await drain.ConfigureAwait(false);
                            roundToken.ThrowIfCancellationRequested();
                            throw new InvalidOperationException("The hanchan round channel closed before settlement.");
                        }

                        summary = await finish.ConfigureAwait(false);
                        if (!summary.Finished || summary.RoundId != round.RoundId || !summary.WallConserved ||
                            summary.WallAssignedCount != 136 || summary.ConservationErrors.Count != 0 ||
                            summary.FinalScores.Count != 4 || summary.RemainingRiichiSticks < 0 ||
                            summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000L != 100_000L)
                        {
                            throw new InvalidOperationException($"Hanchan hand {round.RoundId} failed authority conservation checks.");
                        }

                        LocalTableRecoveryCapture recovery = await LocalTableHost.CaptureRecoveryAsync(saveDirectory, roundToken).ConfigureAwait(false);
                        episodes.Add(BuildPpoSidecarEpisode(round.RoundId, group, round.RoomId, 0, sampleOrdinal,
                            baseSeed, sampling, recovery, collector, authorizedSeats));
                    }
                    finally
                    {
                        drainCancellation.Cancel();
                        await drain.ConfigureAwait(false);
                    }

                    snapshot = await match.CompleteRoundAsync(roundToken).ConfigureAwait(false);
                    await session.CloseAsync("HANCHAN_HAND_COMPLETE", CancellationToken.None).ConfigureAwait(false);
                    exporter.AddEpisode(round.RoundId, group, "real-localhost-hanchan", matchId, 0,
                        "hanchan", baseSeed, seatSeedHex, summary, true, collector, authorizedSeats);
                    hands.Add(new
                    {
                        episode_id = round.RoundId,
                        ordinal = round.Ordinal,
                        starting_scores = initial.Scores,
                        starting_riichi_sticks = initial.RiichiSticks,
                        final_scores = summary.FinalScores,
                        remaining_riichi_sticks = summary.RemainingRiichiSticks,
                    });
                    Interlocked.Increment(ref completedHands);
                }

                if (snapshot.Rankings.Count != 4 || snapshot.Records.Count != hands.Count)
                {
                    throw new InvalidOperationException($"Hanchan {matchId} has incomplete match results.");
                }

                matches.Add(new
                {
                    match_id = matchId,
                    group_id = group,
                    finish_reason = snapshot.FinishReason,
                    final_scores = snapshot.FinalScores,
                    rankings = snapshot.Rankings.OrderBy(entry => entry.Rank).Select(entry => new { entry.Rank, entry.Seat, entry.Score }).ToArray(),
                    hands,
                });
                Interlocked.Increment(ref completedMatches);
                Console.WriteLine($"ppo_hanchan_done match={matchId} hands={hands.Count} finish={snapshot.FinishReason}");
            }

            DatasetPublishResult published = exporter.CommitAndPublish(cancellation.Token,
                sha => BuildPpoSidecarBytes(sha, model.Info, options.PpoSampleSeed!.Value, "", false, 1, profiles, episodes, matches));
            PrintDatasetPublishSummary(HanchanExportMode, published);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"ERROR: hanchan rollout was not published: {exception}");
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            if (Directory.Exists(runtimeRoot))
            {
                try { Directory.Delete(runtimeRoot, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task DrainHanchanSessionAsync(TableSession session, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await session.PumpOnceAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }
}
