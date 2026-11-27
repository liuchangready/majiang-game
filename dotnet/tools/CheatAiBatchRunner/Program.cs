using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal static class Program
{
    private const string DefaultProfile = LocalAiProfiles.RandomCheatBasic;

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

        var options = RunnerOptions.Parse(args);
        if (options == null)
        {
            Console.Error.WriteLine(
                "usage: CheatAiBatchRunner --rounds N [--seed N] [--output DIR] " +
                "[--round-timeout-seconds N] [--overall-timeout-minutes N] [--seat-profiles P1,P2,...] " +
                "or --plan-pairs N [--seed N] [--candidate-profile ID] [--control-profile ID] [--output DIR]");
            return 2;
        }

        if (options.PlanPairs > 0)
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
            string planPath = result.planPath;
            string pairedManifestPath = result.pairedManifestPath;
            Console.WriteLine("NOT_RUN: paired plan generated; execution unavailable at current host boundary.");
            Console.WriteLine("requestedPairs=" + statistics.RequestedPairs + " plannedPairs=" + plan.Pairs.Length +
                " simulatedRounds=0 completePairs=" + statistics.CompletePairs +
                " failedPairs=" + statistics.FailedPairs + " timeoutPairs=" + statistics.TimedOutPairs +
                " notRunPairs=" + statistics.NotRunPairs + " partialPairs=" + statistics.PartialPairs + " mean=" +
                (statistics.MeanDifference?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") +
                " ci=[" + (statistics.Lower95?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") +
                "," + (statistics.Upper95?.ToString("R", CultureInfo.InvariantCulture) ?? "unavailable") + "]");
            Console.WriteLine("paired_plan=" + planPath);
            Console.WriteLine("manifest=" + pairedManifestPath);
            return 3;
        }

        if (options.SeatProfiles.Count > 0)
        {
            string[] unavailable = options.SeatProfiles
                .Where(profile => !LocalAiProfiles.IsKnown(profile))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (unavailable.Length > 0)
            {
                Console.Error.WriteLine("NOT_RUN: unavailable profile(s): " + string.Join(",", unavailable) +
                    ". Only legacy-heuristic, baseline-basic, and baseline-basic-random-cheat are currently executable; scored profiles await M1-04.");
                return 3;
            }

            Console.Error.WriteLine("NOT_RUN: --seat-profiles=[" + string.Join(",", options.SeatProfiles) +
                "]; current LocalTableHost has one global AI profile and cannot assign profiles by seat. " +
                "No rounds were started. Required contract: per-seat AI profile/seed mapping and decision-to-authority-receipt correlation.");
            return 3;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        string decisionsPath = Path.Combine(options.OutputDirectory, "decisions.jsonl");
        string roundsDirectory = Path.Combine(options.OutputDirectory, "rounds");
        Directory.CreateDirectory(roundsDirectory);
        string runPath = Path.Combine(options.OutputDirectory, "run.json");

        var stopwatch = Stopwatch.StartNew();
        var results = new List<RoundRecord>();
        int completed = 0;
        int failed = 0;
        string firstFailure = string.Empty;
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMinutes(options.OverallTimeoutMinutes));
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
                    var environment = new DeterministicEnvironment(roundSeed);
                    var hostOptions = new LocalTableHostOptions
                    {
                        SaveDirectory = roundDirectory,
                        RoomId = roomId,
                        RulesetVersion = 1,
                        OwnerInstanceId = "cheat-ai-runner",
                        LeaseDuration = TimeSpan.FromMinutes(10),
                        AutoFlushInterval = TimeSpan.FromMilliseconds(250),
                        Environment = environment.Create(),
                        SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                        Ai = new LocalAiOptions
                        {
                            ProfileId = DefaultProfile,
                            Seed = roundSeed,
                            AllowCheats = true,
                            MaxSpendPerRound = 60,
                            ReservePoints = 0,
                        },
                        AiDecisionObserver = recorder,
                    };

                    await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(
                        hostOptions,
                        cancellation.Token).ConfigureAwait(false))
                    {
                        using var roundTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                            cancellation.Token);
                        roundTimeout.CancelAfter(TimeSpan.FromSeconds(options.RoundTimeoutSeconds));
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
            ProfileId = DefaultProfile,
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
            AssertPairedEvidenceRejected("wall conservation assertion", SetLeg(completePlan, 0, 0, "candidate", leg =>
                leg with { Rounds = new[] { leg.Rounds[0] with { WallConserved = false } } }));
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
            Console.WriteLine("PASS paired evidence tool fixtures: complete=2 failed=1 timeout=1 notRun=2; exact mean/95% CI; partial=1 complete/7 not-run; mixed=1 complete/1 timeout/1 failed/5 not-run with timeout first failure; profile identity mutations rejected; missing leg/round, wrong seat/rotation/seed, duplicate evidence, non-terminal, tile/point conservation errors and empty failure detail rejected; n<2 unavailable; df1/3/10 criticals; deterministic four-seat NOT_RUN plan");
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
        // Deterministic tool-only evidence fixture; this is never emitted as a real game result.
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
                .Append("  ")
                .Append(relative)
                .Append('\n');
        }

        File.WriteAllText(manifestPath, builder.ToString(), new UTF8Encoding(false));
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

    private sealed class RunnerOptions
    {
        public int Rounds { get; private set; } = 100;
        public ulong Seed { get; private set; } = 20261111UL;
        public string OutputDirectory { get; private set; } = string.Empty;
        public int RoundTimeoutSeconds { get; private set; } = 180;
        public int OverallTimeoutMinutes { get; private set; } = 120;
        public List<string> SeatProfiles { get; } = new();
        public int PlanPairs { get; private set; }
        public string CandidateProfile { get; private set; } = "candidate";
        public string ControlProfile { get; private set; } = "control";
        private bool HasRoundsOption { get; set; }
        private bool HasSeatProfilesOption { get; set; }
        private bool HasCandidateProfileOption { get; set; }
        private bool HasControlProfileOption { get; set; }
        private bool HasRoundTimeoutOption { get; set; }
        private bool HasOverallTimeoutOption { get; set; }

        public static RunnerOptions? Parse(string[] args)
        {
            var options = new RunnerOptions();
            var seenOptions = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                string name = args[i];
                if (!seenOptions.Add(name)) return null;
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return null;
                }

                string value = args[++i];
                switch (name)
                {
                    case "--rounds":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rounds) || rounds < 1)
                        {
                            return null;
                        }

                        options.Rounds = rounds;
                        options.HasRoundsOption = true;
                        break;
                    case "--seed":
                        if (!ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed))
                        {
                            return null;
                        }

                        options.Seed = seed;
                        break;
                    case "--output":
                        options.OutputDirectory = Path.GetFullPath(value);
                        break;
                    case "--seat-profiles":
                        string[] profiles = value.Split(',', StringSplitOptions.None)
                            .Select(profile => profile.Trim()).ToArray();
                        if (profiles.Length < 2 || profiles.Length > 4 || profiles.Any(string.IsNullOrWhiteSpace))
                        {
                            return null;
                        }

                        options.SeatProfiles.AddRange(profiles);
                        options.HasSeatProfilesOption = true;
                        break;
                    case "--plan-pairs":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int planPairs) || planPairs < 1)
                        {
                            return null;
                        }
                        options.PlanPairs = planPairs;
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
                    case "--round-timeout-seconds":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roundTimeout) || roundTimeout < 1)
                        {
                            return null;
                        }

                        options.RoundTimeoutSeconds = roundTimeout;
                        options.HasRoundTimeoutOption = true;
                        break;
                    case "--overall-timeout-minutes":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int overallTimeout) || overallTimeout < 1)
                        {
                            return null;
                        }

                        options.OverallTimeoutMinutes = overallTimeout;
                        options.HasOverallTimeoutOption = true;
                        break;
                    default:
                        return null;
                }
            }

            if (options.PlanPairs > 0 &&
                (options.HasRoundsOption || options.HasSeatProfilesOption ||
                 options.HasRoundTimeoutOption || options.HasOverallTimeoutOption))
            {
                return null;
            }
            if (options.PlanPairs == 0 &&
                (options.HasCandidateProfileOption || options.HasControlProfileOption))
                return null;

            if (string.IsNullOrEmpty(options.OutputDirectory))
            {
                options.OutputDirectory = Path.Combine(
                    Directory.GetCurrentDirectory(),
                    "build",
                    "cheat-ai-100",
                    Guid.NewGuid().ToString("N"));
            }

            return options;
        }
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
    }
}
