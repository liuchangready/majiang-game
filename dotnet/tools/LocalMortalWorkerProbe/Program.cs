using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.LocalHost;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Contracts;
using Mahjong.TableRuntime;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--game")
            return await RunGames(args[1], args[2], args[3], int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture));
        if (args.Length == 5 && args[0] == "--game-one")
            return await RunGames(args[1], args[2], args[3], 1, int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture));
        if (args.Length == 4 && args[0] == "--resume")
            return await RunResume(args[1], args[2], args[3]);
        if (args.Length == 4 && args[0] == "--compact-resume")
            return await RunResume(args[1], args[2], args[3], true);
        if (args.Length == 4 && args[0] == "--compact-pon")
            return await RunResume(args[1], args[2], args[3], true, true);
        if (args.Length == 4 && args[0] == "--compact-kan")
            return await RunResume(args[1], args[2], args[3], true, false, true);
        if (args.Length == 4 && args[0] == "--mark")
            return await RunMark(args[1], args[2], args[3]);
        if (args.Length == 5 && args[0] == "--fault")
            return await RunFault(args[1], args[2], args[3], args[4]);
        if (args.Length == 4 && args[0] == "--stale")
            return await RunStale(args[1], args[2], args[3]);
        if (args.Length == 4 && args[0] == "--privacy")
            return await RunPrivacy(args[1], args[2], args[3]);
        if (args.Length == 4 && args[0] == "--privacy-offturn")
            return await RunPrivacyOffTurn(args[1], args[2], args[3]);
        if (args.Length == 5 && args[0] == "--compare")
            return await RunCompare(args[1], args[2], args[3], args[4]);
        if (args.Length == 5 && args[0] == "--compare-negative")
            return await RunCompare(args[1], args[2], args[3], args[4], true);
        if (args.Length != 3) { Console.Error.WriteLine("usage: <python> <worker.py> <model.onnx>"); return 2; }
        string[] hand = { "1m", "2m", "3m", "4m", "5m", "6m", "7m", "8m", "9m", "1p", "2p", "3p", "E" };
        int[] own = Enumerable.Repeat(1, 12).Concat(Enumerable.Repeat(0, 15)).Concat(new[] { 1, 1 }).Concat(Enumerable.Repeat(0, 5)).ToArray();
        string[] hidden = Enumerable.Repeat("?", 13).ToArray();
        object[] events = {
            new { type = "start_kyoku", bakaze = "E", dora_marker = "C", kyoku = 1, honba = 0, kyotaku = 0, oya = 0,
                scores = new[] { 25000, 25000, 25000, 25000 }, tehais = new[] { hand, hidden, hidden, hidden } },
            new { type = "tsumo", actor = 0, pai = "S" }
        };
        var request = new { seat = 0, events, own, red = new[] { false, false, false },
            options = own.Select((count, index) => new { count, index }).Where(x => x.count > 0)
                .Select(x => new { primary = x.index, secondary = -1, index = x.index }).ToArray() };
        string json = JsonSerializer.Serialize(request);
        using var worker = new LocalMortalWorker(args[0], args[1], args[2]);
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int? pid = null;
        for (int i = 0; i < 2; i++)
        {
            var timer = Stopwatch.StartNew();
            LocalMortalWorkerResult result = await worker.ChooseAsync(json, bound.Token);
            timer.Stop();
            if (!result.Inferred || result.Index < 0 || result.Index >= own.Length || own[result.Index] == 0)
                throw new InvalidOperationException("The worker did not infer a legal candidate.");
            if (pid.HasValue && pid != worker.OwnedProcessIdForTest)
                throw new InvalidOperationException("The worker process was unexpectedly replaced.");
            pid = worker.OwnedProcessIdForTest;
            Console.WriteLine("inference=" + (i + 1) + " elapsed_ms=" + timer.Elapsed.TotalMilliseconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
        }
        Console.WriteLine("model_sha256=" + LocalMortalWorker.ModelSha256 + " same_worker=true inferences=2");
        return 0;
    }

    private static async Task<int> RunGames(string python, string script, string model, int count, int start = 0)
    {
        for (int game = start; game < start + count; game++)
        {
            string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var observer = new Observer();
            var policy = new LocalMortalOrdinaryPolicy(python, script, model);
            LocalTableRuntime? liveRuntime = null;
            int rinshanObserved = 0, doraObserved = 0, traceErrors = 0;
            policy.ObserveRequestForTest = (observation, request) =>
            {
                try
                {
                    RoundStateMachine? authority = liveRuntime?.ActorForTest.GetRoundStateForHost();
                    if (authority == null || authority.Version != observation.StateVersion || authority.RoundId != observation.RoundId) return;
                    using JsonDocument json = JsonDocument.Parse(request);
                    JsonElement events = json.RootElement.GetProperty("events");
                    string[] displayedDora = new[] { events[0].GetProperty("dora_marker").GetString() }
                        .Concat(events.EnumerateArray().Where(x => x.GetProperty("type").GetString() == "dora")
                            .Select(x => x.GetProperty("dora_marker").GetString())).ToArray()!;
                    if (authority.Tiles.DoraIndicators.Count > 1)
                    {
                        Interlocked.Increment(ref doraObserved);
                        if (!displayedDora.SequenceEqual(authority.Tiles.DoraIndicators.Select(VisibleTileName))) Interlocked.Increment(ref traceErrors);
                    }
                    RoundEvent? rinshan = authority.Events.LastOrDefault(x => x.Type == RoundEventType.RinshanDrawn);
                    if (rinshan != null && rinshan.Seat == observation.Seat && observation.MyDrawnTileId == rinshan.Tile)
                    {
                        Interlocked.Increment(ref rinshanObserved);
                        RoundEvent? previousKan = authority.Events.LastOrDefault(x => x.Type == RoundEventType.KanDeclared && x.Ordinal < rinshan.Ordinal);
                        JsonElement[] projected = events.EnumerateArray().ToArray();
                        int draw = Array.FindLastIndex(projected, x => x.GetProperty("type").GetString() == "tsumo" && x.GetProperty("actor").GetInt32() == observation.Seat);
                        int kan = Array.FindLastIndex(projected, x => new[] { "ankan", "daiminkan", "kakan" }.Contains(x.GetProperty("type").GetString()));
                        if (previousKan == null || kan < 0 || draw <= kan || !rinshan.Tile.HasValue ||
                            projected[draw].GetProperty("pai").GetString() != VisibleTileName(rinshan.Tile.Value))
                            Interlocked.Increment(ref traceErrors);
                        foreach (RoundEvent dora in authority.Events.Where(x => x.Type == RoundEventType.DoraRevealed &&
                            x.Ordinal > (previousKan?.Ordinal ?? int.MaxValue) && x.Tile.HasValue && x.Tile.Value != authority.Tiles.DoraIndicators[0]))
                        {
                            int revealed = Array.FindLastIndex(projected, x => x.GetProperty("type").GetString() == "dora" &&
                                x.GetProperty("dora_marker").GetString() == VisibleTileName(dora.Tile!.Value));
                            if (revealed < 0 || (dora.Ordinal < rinshan.Ordinal && revealed >= draw) ||
                                (dora.Ordinal > rinshan.Ordinal && revealed <= draw)) Interlocked.Increment(ref traceErrors);
                        }
                    }
                }
                catch (Exception) { Interlocked.Increment(ref traceErrors); }
            };
            ulong randomState = 0x123456789abcdefUL + (ulong)game;
            var options = new LocalTableHostOptions
            {
                SaveDirectory = root, RoomId = "model-game-" + game, RulesetVersion = 1,
                OwnerInstanceId = "model-game-probe", LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = new LocalHostEnvironment { NextInt = bound =>
                {
                    randomState = unchecked(randomState * 6364136223846793005UL + 1442695040888963407UL);
                    return (int)((randomState >> 33) % (ulong)bound);
                } },
                SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
                Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy, AllowCheats = false }
            };
            if (game > 0)
                options.InitialRound = new LocalSnapshotFacts(options.Environment, options.Environment.ResolveClock()).CreateRound(
                    options, "model-game-" + game + "-south", 1, 2, 2, 2,
                    new long[] { 31000, 22000, 24000, 22000 }, 1);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            try
            {
                LocalRoundSummary summary;
                await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, deadline.Token))
                {
                    liveRuntime = room.AuthorityForTest;
                    var heartbeat = Stopwatch.StartNew();
                    do
                    {
                        await Task.Delay(25, deadline.Token);
                        summary = await LocalTableHost.GetRoundSummaryAsync(root, deadline.Token);
                        if (heartbeat.Elapsed >= TimeSpan.FromSeconds(30))
                        {
                            Console.WriteLine("HEARTBEAT game=" + game + " applied=" + observer.Records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED"));
                            heartbeat.Restart();
                        }
                    } while (!summary.Finished);
                }
                var records = observer.Records.ToArray();
                int[] applied = Enumerable.Range(0, 4).Select(seat => records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.Seat == seat)).ToArray();
                int calls = records.Count(x => x.ReasonCode == "ORDINARY_MODEL_INFERRED");
                long modelCalls = records.Where(x => x.ReasonCode == "ORDINARY_MODEL_CALLS").Sum(x => long.Parse(x.Detail, System.Globalization.CultureInfo.InvariantCulture));
                var fallbacks = records.Where(x => x.ReasonCode == "ORDINARY_POLICY_FALLBACK").GroupBy(x => x.Detail).Select(x => x.Key + ":" + x.Count());
                var actions = records.Where(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED").GroupBy(x => x.Detail).Select(x => x.Key + ":" + x.Count());
                long[] latencies = records.Where(x => x.ReasonCode == "ORDINARY_MODEL_INFERRED").Select(x => long.Parse(x.Detail, System.Globalization.CultureInfo.InvariantCulture)).OrderBy(x => x).ToArray();
                Console.WriteLine("game=" + game + " inferred_decisions=" + calls + " model_calls=" + modelCalls + " applied_by_seat=" + string.Join(",", applied) +
                    " fallback=" + string.Join(",", fallbacks) + " wall=" + summary.WallAssignedCount +
                    " conserved=" + summary.WallConserved + " points=" + (summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000) +
                    " outcome=" + summary.OutcomeCode + " rinshan_requests=" + rinshanObserved + " dora_requests=" + doraObserved + " trace_errors=" + traceErrors +
                    " actions=" + string.Join(",", actions) + " p50_ms=" + (latencies.Length == 0 ? -1 : latencies[latencies.Length / 2]) +
                    " max_ms=" + (latencies.Length == 0 ? -1 : latencies[latencies.Length - 1]));
                if (!summary.WallConserved || summary.WallAssignedCount != 136 ||
                    summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000 != 100000 || applied.Any(x => x == 0) || traceErrors != 0) return 1;
            }
            finally
            {
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                string target = Path.GetFullPath(root);
                if (target.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal))
                    Directory.Delete(target, true);
            }
        }
        return 0;
    }

    private static async Task<int> RunResume(string python, string script, string model, bool compact = false, bool afterPon = false, bool afterKan = false)
    {
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ulong randomState = 0x123456789abcdefUL + (afterKan ? 12UL : afterPon ? 1UL : 0UL);
        var environment = new LocalHostEnvironment { NextInt = bound =>
        {
            randomState = unchecked(randomState * 6364136223846793005UL + 1442695040888963407UL);
            return (int)((randomState >> 33) % (ulong)bound);
        } };
        var observer = new Observer();
        var firstPolicy = new LocalMortalOrdinaryPolicy(python, script, model);
        var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pauseCount = 0;
        if (compact) firstPolicy.AfterChoiceForTest = async (observation, choice, token) =>
        {
            if (observer.Records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED") >= 8 &&
                (!afterPon || observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.Detail.EndsWith(":Pon", StringComparison.Ordinal))) &&
                (!afterKan || observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.Detail.EndsWith(":Kan", StringComparison.Ordinal))) &&
                Interlocked.Exchange(ref pauseCount, 1) == 0)
            {
                paused.TrySetResult(true);
                await release.Task.WaitAsync(token);
            }
        };
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-resume", RulesetVersion = 1,
            OwnerInstanceId = "model-resume-probe", LeaseDuration = TimeSpan.FromMinutes(5), Environment = environment,
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = firstPolicy } };
        if (afterPon || afterKan)
            options.InitialRound = new LocalSnapshotFacts(environment, environment.ResolveClock()).CreateRound(
                options, "model-resume-south", 1, 2, 2, 2, new long[] { 31000, 22000, 24000, 22000 }, 1);
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            await using (LocalTableRoom first = await LocalTableHost.OpenRoomAsync(options, bound.Token))
            {
                while (observer.Records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED") < 8)
                    await Task.Delay(10, bound.Token);
                if (compact)
                {
                    await paused.Task.WaitAsync(bound.Token);
                    TableOperationResult saved = await first.AuthorityForTest!.ActorForTest.SaveCheckpointAsync(bound.Token);
                    if (saved.Status != TableOperationStatus.Configured || saved.EvaluatedStateVersion.Value == 0)
                        throw new InvalidOperationException("Noninitial checkpoint was not saved: " + saved.ReasonCode);
                    TableCheckpoint savedCheckpoint = await first.AuthorityForTest.StoreForTest.LoadCheckpointAsync(options.RoomId, bound.Token)
                        ?? throw new InvalidOperationException("Saved checkpoint missing from authority store.");
                    if (savedCheckpoint.StateVersion != saved.EvaluatedStateVersion)
                        throw new InvalidOperationException("Stored checkpoint does not match the checkpoint operation.");
                }
            }
            int before = observer.Records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED");
            int recordsBeforeResume = observer.Records.Count;
            ulong compactVersion = 0;
            if (compact)
            {
                LocalSave disk = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(Path.Combine(root, options.RoomId + ".save")));
                TableCheckpoint diskCheckpoint = LocalSaveCodec.DecodeCheckpoint(disk.BaseCheckpointBlob);
                compactVersion = diskCheckpoint.StateVersion.Value;
                if (disk.FileFormatVersion != 2 || compactVersion == 0 ||
                    disk.MortalOpeningRoundId != RoundRecoveryCodec.Decode(diskCheckpoint.StatePayload).Spec.RoundId ||
                    !disk.MortalOpeningDealerDraw.HasValue)
                    throw new InvalidOperationException("Persisted compressed checkpoint or opening identity is invalid.");
            }
            options.Ai.OrdinaryPolicy = new LocalMortalOrdinaryPolicy(python, script, model);
            LocalRoundSummary summary;
            await using (LocalTableRoom restored = await LocalTableHost.OpenRoomAsync(options, bound.Token))
            {
                do
                {
                    await Task.Delay(25, bound.Token);
                    summary = await LocalTableHost.GetRoundSummaryAsync(root, bound.Token);
                } while (!summary.Finished);
            }
            int after = observer.Records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED") - before;
            LocalAiDecisionRecord[] resumed = observer.Records.ToArray().Skip(recordsBeforeResume).ToArray();
            LocalAiDecisionRecord? firstPolicyResult = resumed.FirstOrDefault(x => x.ReasonCode == "ORDINARY_MODEL_INFERRED" ||
                x.ReasonCode == "ORDINARY_FORCED_SELECTED" || x.ReasonCode == "ORDINARY_POLICY_FALLBACK");
            bool firstInferredAndApplied = firstPolicyResult != null && firstPolicyResult.ReasonCode == "ORDINARY_MODEL_INFERRED" &&
                resumed.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.Seat == firstPolicyResult.Seat &&
                    x.StateVersion == firstPolicyResult.StateVersion && x.RoundId == firstPolicyResult.RoundId);
            string fallback = string.Join(",", observer.Records.Where(x => x.ReasonCode == "ORDINARY_POLICY_FALLBACK").GroupBy(x => x.Detail).Select(x => x.Key + ":" + x.Count()));
            Console.WriteLine("resume compact=" + compact + " after_pon=" + afterPon + " after_kan=" + afterKan + " checkpoint_version=" + compactVersion + " first_inferred_applied=" + firstInferredAndApplied +
                " applied_before=" + before + " applied_after=" + after + " fallback=" + fallback +
                " wall=" + summary.WallAssignedCount + " conserved=" + summary.WallConserved +
                " points=" + (summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000));
            return after > 0 && (!compact || (string.IsNullOrEmpty(fallback) && firstInferredAndApplied)) && summary.WallConserved && summary.WallAssignedCount == 136 &&
                summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000 == 100000 ? 0 : 1;
        }
        finally
        {
            release.TrySetResult(true);
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal))
                Directory.Delete(target, true);
        }
    }

    private static async Task<int> RunCompare(string referencePython, string candidatePython, string script, string model, bool corruptFingerprint = false)
    {
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var observer = new Observer();
        const string referenceEncoder = "db86fc6ebfeef3acda6b1819887ba705e50e9b63dc0f0c883f761affeab8d0bc";
        var policy = new LocalMortalOrdinaryPolicy(referencePython, script, model, referenceEncoder);
        using var candidate = new LocalMortalWorker(candidatePython, script, model);
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        using var referenceFeatures = new FingerprintWorker(referencePython);
        using var candidateFeatures = new FingerprintWorker(candidatePython, corruptFingerprint);
        var requests = new ConcurrentDictionary<string, string>();
        int compared = 0, featureMismatches = 0, actionMismatches = 0, errors = 0;
        var errorKinds = new ConcurrentQueue<string>();
        string Key(AiObservation x) => x.RoundId + "|" + x.Seat + "|" + x.StateVersion + "|" + x.DecisionId;
        policy.ObserveRequestForTest = (observation, request) => requests[Key(observation)] = request;
        policy.AfterChoiceForTest = async (observation, result, token) =>
        {
            if (!requests.TryRemove(Key(observation), out string? request)) { Interlocked.Increment(ref errors); return; }
            try
            {
                string left = await referenceFeatures.ComputeAsync(request, token);
                string right = await candidateFeatures.ComputeAsync(request, token);
                using JsonDocument check = JsonDocument.Parse(left);
                if (check.RootElement.GetProperty("status").GetString() != "ok") { errorKinds.Enqueue("FINGERPRINT_ERROR"); Interlocked.Increment(ref errors); return; }
                if (left != right) Interlocked.Increment(ref featureMismatches);
                LocalMortalWorkerResult other = await candidate.ChooseAsync(request, token);
                if (result.OptionIndex != other.Index || result.InferenceCalls != other.InferenceCalls) Interlocked.Increment(ref actionMismatches);
                Interlocked.Increment(ref compared);
            }
            catch (Exception error) when (!token.IsCancellationRequested) { errorKinds.Enqueue(error.GetType().Name); Interlocked.Increment(ref errors); }
        };
        ulong randomState = 0x123456789abcdefUL + 12;
        var environment = new LocalHostEnvironment { NextInt = max => { randomState = unchecked(randomState * 6364136223846793005UL + 1442695040888963407UL); return (int)((randomState >> 33) % (ulong)max); } };
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-compare", RulesetVersion = 1,
            OwnerInstanceId = "model-compare-probe", LeaseDuration = TimeSpan.FromMinutes(5), Environment = environment,
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy, OrdinaryPolicyTimeout = TimeSpan.FromSeconds(20) } };
        options.InitialRound = new LocalSnapshotFacts(environment, environment.ResolveClock()).CreateRound(
            options, "model-compare-south", 1, 2, 2, 2, new long[] { 31000, 22000, 24000, 22000 }, 1);
        try
        {
            LocalRoundSummary summary;
            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, bound.Token))
            {
                var clock = Stopwatch.StartNew();
                do
                {
                    await Task.Delay(25, bound.Token);
                    summary = await LocalTableHost.GetRoundSummaryAsync(root, bound.Token);
                    if (clock.Elapsed >= TimeSpan.FromSeconds(30)) { Console.WriteLine("HEARTBEAT compare_count=" + compared); clock.Restart(); }
                } while (!summary.Finished);
            }
            int applied = observer.Records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED");
            int fallbacks = observer.Records.Count(x => x.ReasonCode == "ORDINARY_POLICY_FALLBACK");
            Console.WriteLine("compare requests=" + compared + " feature_mismatches=" + featureMismatches + " action_mismatches=" + actionMismatches +
                " errors=" + errors + " model_applied=" + applied + " fallback=" + fallbacks + " wall=" + summary.WallAssignedCount +
                " conserved=" + summary.WallConserved + " points=" + (summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000) +
                " error_types=" + string.Join(",", errorKinds.GroupBy(x => x).Select(x => x.Key + ":" + x.Count())));
            return compared > 0 && applied > 0 && featureMismatches == 0 && actionMismatches == 0 && errors == 0 && fallbacks == 0 &&
                summary.WallConserved && summary.WallAssignedCount == 136 && summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000 == 100000 ? 0 : 1;
        }
        finally
        {
            string target = Path.GetFullPath(root);
            if (target.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal)) Directory.Delete(target, true);
        }
    }

    private sealed class FingerprintWorker : IDisposable
    {
        private readonly Process _process;
        internal FingerprintWorker(string python, bool corruptFingerprint = false)
        {
            string helper = Path.GetFullPath("tools/local-ai1300/encoder_fingerprint.py");
            var start = new ProcessStartInfo { FileName = Path.GetFullPath(python), WorkingDirectory = Path.GetDirectoryName(helper)!,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-B"); start.ArgumentList.Add(helper);
            if (corruptFingerprint) start.ArgumentList.Add("--test-corrupt");
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            _process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start fingerprint process.");
            _ = _process.StandardError.ReadToEndAsync();
        }
        private bool _ready;
        internal async Task<string> ComputeAsync(string request, CancellationToken token)
        {
            if (!_ready)
            {
                string? ready = await _process.StandardOutput.ReadLineAsync(token);
                if (ready != "{\"status\":\"ready\"}") throw new InvalidOperationException("Fingerprint process did not start.");
                _ready = true;
            }
            await _process.StandardInput.WriteLineAsync(request.AsMemory(), token);
            await _process.StandardInput.FlushAsync(token);
            return await _process.StandardOutput.ReadLineAsync(token) ?? throw new EndOfStreamException("Fingerprint process ended.");
        }
        public void Dispose()
        {
            try { _process.StandardInput.Close(); if (!_process.WaitForExit(3000)) { _process.Kill(); _process.WaitForExit(); } }
            catch (InvalidOperationException) { }
            _process.Dispose();
        }
    }

    private static async Task<int> RunPrivacyOffTurn(string python, string script, string model)
    {
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var policy = new LocalMortalOrdinaryPolicy(python, script, model);
        var seen = new ConcurrentDictionary<int, AiObservation>();
        var requests = new ConcurrentDictionary<int, string>();
        var failures = new ConcurrentQueue<string>();
        var selected = new TaskCompletionSource<AiObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        policy.ObserveRequestForTest = (observation, request) =>
        {
            if (!ValidateSeatRequest(observation, request)) failures.Enqueue("VISIBILITY");
            seen[observation.Seat] = observation;
            requests[observation.Seat] = request;
        };
        policy.AfterChoiceForTest = async (observation, result, token) =>
        {
            if (result.Inferred && observation.Seat == 1 && observation.MyDrawnTileId.HasValue && selected.TrySetResult(observation))
                await release.Task.WaitAsync(token);
        };
        ulong randomState = 0x123456789abcdefUL;
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-offturn-privacy", RulesetVersion = 1,
            OwnerInstanceId = "model-offturn-privacy-probe", LeaseDuration = TimeSpan.FromMinutes(5),
            Environment = new LocalHostEnvironment { NextInt = max => { randomState = unchecked(randomState * 6364136223846793005UL + 1442695040888963407UL); return (int)((randomState >> 33) % (ulong)max); } },
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy, OrdinaryPolicyTimeout = TimeSpan.FromSeconds(30) } };
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, bound.Token);
            AiObservation responder = await selected.Task.WaitAsync(bound.Token);
            LocalTableRuntime runtime = room.AuthorityForTest!;
            RoundStateMachine round = runtime.ActorForTest.GetRoundStateForHost();
            RoundEvent discard = round.Events.Last(x => x.Type == RoundEventType.TileDiscarded);
            int owner = discard.Seat;
            if (owner == responder.Seat || !seen.TryGetValue(owner, out AiObservation? ownerObservation) ||
                !requests.TryGetValue(responder.Seat, out string? before) || !failures.IsEmpty)
                throw new InvalidOperationException("Expected distinct owner and responder with validated requests.");
            var field = typeof(TableActor).GetField("_cheat", BindingFlags.Instance | BindingFlags.NonPublic);
            var state = field?.GetValue(runtime.ActorForTest) as CheatState;
            string? window = state?.SleeveBloom.WindowIdFor(owner);
            if (window == null) throw new InvalidOperationException("Off-turn window unavailable.");
            ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            TableScopeRecord scope = runtime.StoreForTest.IssueScope("local-" + options.RoomId + "-seat" + owner,
                TableScopeRole.Player, options.RoomId, now, now + 60000, "privacy-offturn-scope");
            var command = new RoundCheatCommand(responder.RoundId, owner, RoundCheatAction.SubmitSleeveBloomOffTurn,
                "private-offturn-request", RoundCheatPayload.OffTurn(window));
            var envelope = new TableCheatCommandEnvelope(command, new RequestId("private-offturn-request"),
                new StateVersion((ulong)responder.StateVersion), new OwnerEpoch(1), new ControlEpoch((ulong)ownerObservation.ControlEpoch),
                null, runtime.ActorForTest.RecoveryGeneration, scope.ScopeId, "PRIVACY_OFFTURN_TEST",
                TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("privacy-offturn-test")));
            TableOperationResult offerResult = await runtime.ActorForTest.SubmitCheatAsync(envelope, bound.Token);
            if (offerResult.Status != TableOperationStatus.Accepted) throw new InvalidOperationException("Off-turn offer rejected: " + offerResult.ReasonCode);
            state = field?.GetValue(runtime.ActorForTest) as CheatState;
            SleeveBloomOffer? offer = state?.SleeveBloom.OffTurnOfferFor(owner);
            if (offer == null || offer.Seat == responder.Seat) throw new InvalidOperationException("Private off-turn offer unavailable.");
            TableAiObservationResult after = await runtime.ActorForTest.CaptureAiObservationAsync(responder.Seat, bound.Token);
            if (!after.IsCaptured || after.Observation == null || after.SeatRequest == null ||
                !ValidateSeatRequest(after.Observation, after.SeatRequest) || before != after.SeatRequest ||
                after.SeatRequest.Contains(offer.OfferId, StringComparison.Ordinal) || !failures.IsEmpty)
                throw new InvalidOperationException("Private off-turn offer reached opponent request.");
            LocalMortalWorkerResult inference = await policy.WorkerForTest.ChooseAsync(after.SeatRequest, bound.Token);
            if (!inference.Inferred || inference.Index < 0 || inference.Index >= after.Observation.LegalActions.Count)
                throw new InvalidOperationException("Opponent offer-window inference failed.");
            Console.WriteLine("privacy_offturn distinct_seats=true owner_request_before=true opponent_actor_capture=true private_offer_pending=true opponent_worker_inferred=true request_unchanged=true failures=0");
            return 0;
        }
        finally
        {
            release.TrySetResult(true);
            string target = Path.GetFullPath(root);
            if (target.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal)) Directory.Delete(target, true);
        }
    }

    private static async Task<int> RunPrivacy(string python, string script, string model)
    {
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var policy = new LocalMortalOrdinaryPolicy(python, script, model);
        var requests = new ConcurrentDictionary<int, string>();
        var failures = new ConcurrentQueue<string>();
        var selected = new TaskCompletionSource<AiObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selectedAfterSwap = new TaskCompletionSource<(AiObservation, LocalOrdinaryPolicyResult)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int choiceCommitted = 0;
        var observer = new Observer();
        policy.ObserveRequestForTest = (observation, request) =>
        {
            if (!ValidateSeatRequest(observation, request)) failures.Enqueue("VISIBILITY");
            requests[observation.Seat] = request;
        };
        policy.AfterChoiceForTest = async (observation, result, token) =>
        {
            if (observation.Seat == 1 && observation.MyDrawnTileId.HasValue && result.Inferred && selected.TrySetResult(observation))
                await release.Task.WaitAsync(token);
            else if (observation.Seat == 1 && result.Inferred && Volatile.Read(ref choiceCommitted) == 1)
                selectedAfterSwap.TrySetResult((observation, result));
        };
        ulong randomState = 0x123456789abcdefUL;
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-privacy", RulesetVersion = 1,
            OwnerInstanceId = "model-privacy-probe", LeaseDuration = TimeSpan.FromMinutes(5),
            Environment = new LocalHostEnvironment { NextInt = max => { randomState = unchecked(randomState * 6364136223846793005UL + 1442695040888963407UL); return (int)((randomState >> 33) % (ulong)max); } },
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
            AiDecisionObserver = observer,
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy, OrdinaryPolicyTimeout = TimeSpan.FromSeconds(30) } };
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, bound.Token);
            AiObservation captured = await selected.Task.WaitAsync(bound.Token);
            if (!requests.TryGetValue(0, out string? seat0) || !requests.TryGetValue(1, out string? before) || !failures.IsEmpty)
                throw new InvalidOperationException("Seat requests were not independently validated.");
            LocalTableRuntime runtime = room.AuthorityForTest!;
            ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            TableScopeRecord scope = runtime.StoreForTest.IssueScope("local-" + options.RoomId + "-seat1",
                TableScopeRole.Player, options.RoomId, now, now + 60000, "privacy-offer-scope");
            var cheat = new RoundCheatCommand(captured.RoundId, 1, RoundCheatAction.SubmitSleeveBloom,
                "private-offer-request", RoundCheatPayload.SleeveBloom());
            var envelope = new TableCheatCommandEnvelope(cheat, new RequestId("private-offer-request"),
                new StateVersion((ulong)captured.StateVersion), new OwnerEpoch(1), new ControlEpoch((ulong)captured.ControlEpoch),
                new DecisionId(captured.DecisionId), runtime.ActorForTest.RecoveryGeneration, scope.ScopeId,
                "PRIVACY_OFFER_TEST", TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("privacy-offer-test")));
            TableOperationResult offer = await runtime.ActorForTest.SubmitCheatAsync(envelope, bound.Token);
            if (offer.Status != TableOperationStatus.Accepted) throw new InvalidOperationException("Authority rejected offer: " + offer.ReasonCode);
            TableAiObservationResult after = await runtime.ActorForTest.CaptureAiObservationAsync(1, bound.Token);
            if (!after.IsCaptured || after.Observation == null || after.SeatRequest == null ||
                !ValidateSeatRequest(after.Observation, after.SeatRequest) || before != after.SeatRequest ||
                after.SeatRequest.Contains("private-offer-request", StringComparison.Ordinal))
                throw new InvalidOperationException("Offer changed or exposed the seat-filtered worker request.");
            LocalMortalWorkerResult real = await policy.WorkerForTest.ChooseAsync(after.SeatRequest, bound.Token);
            if (!real.Inferred || real.Index < 0 || real.Index >= after.Observation.LegalActions.Count || !failures.IsEmpty)
                throw new InvalidOperationException("Worker did not infer a legal offer-era candidate.");
            var cheatField = typeof(TableActor).GetField("_cheat", BindingFlags.Instance | BindingFlags.NonPublic);
            var privateState = cheatField?.GetValue(runtime.ActorForTest) as CheatState;
            SleeveBloomOffer? pendingOffer = privateState?.SleeveBloom.ImmediateOffer;
            if (pendingOffer == null || pendingOffer.Seat != 1 || pendingOffer.FirstTile == pendingOffer.SecondTile)
                throw new InvalidOperationException("Expected authority-owned private sleeve offer is unavailable.");
            var choice = new RoundCheatCommand(captured.RoundId, 1, RoundCheatAction.SubmitSleeveBloomChoice,
                "private-swap-choice", RoundCheatPayload.SleeveBloomChoice(pendingOffer.OfferId, SleeveBloomKeep.Second));
            var choiceEnvelope = new TableCheatCommandEnvelope(choice, new RequestId("private-swap-choice"),
                new StateVersion((ulong)after.Observation.StateVersion), new OwnerEpoch(1), new ControlEpoch((ulong)after.Observation.ControlEpoch),
                new DecisionId(after.Observation.DecisionId), runtime.ActorForTest.RecoveryGeneration, scope.ScopeId,
                "PRIVACY_SWAP_TEST", TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("privacy-swap-test")));
            TableOperationResult choiceResult = await runtime.ActorForTest.SubmitCheatAsync(choiceEnvelope, bound.Token);
            if (choiceResult.Status != TableOperationStatus.Accepted) throw new InvalidOperationException("Authority rejected choice: " + choiceResult.ReasonCode);
            Volatile.Write(ref choiceCommitted, 1);
            release.TrySetResult(true);
            var (afterSwap, afterSwapResult) = await selectedAfterSwap.Task.WaitAsync(bound.Token);
            if (afterSwap.MyDrawnTileId != pendingOffer.SecondTile || !afterSwapResult.Inferred ||
                !requests.TryGetValue(1, out string? afterSwapRequest) || afterSwapRequest.Contains(pendingOffer.OfferId, StringComparison.Ordinal) ||
                !ValidateSeatRequest(afterSwap, afterSwapRequest) || !failures.IsEmpty)
                throw new InvalidOperationException("Replacement was not represented safely to its owner.");
            while (!observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.Seat == 1 && x.StateVersion == afterSwap.StateVersion))
                await Task.Delay(10, bound.Token);
            Console.WriteLine("privacy actor_seats=2 real_worker=true private_offer_accepted=true request_unchanged=true opponent_hidden=true live_swap_inferred_applied=true failures=0");
            return 0;
        }
        finally
        {
            release.TrySetResult(true);
            string target = Path.GetFullPath(root);
            if (target.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal)) Directory.Delete(target, true);
        }
    }

    private static bool ValidateSeatRequest(AiObservation observation, string request)
    {
        try
        {
            using JsonDocument json = JsonDocument.Parse(request);
            JsonElement root = json.RootElement;
            if (root.EnumerateObject().Select(p => p.Name).OrderBy(x => x).SequenceEqual(new[] { "events", "options", "own", "red", "seat" }) == false ||
                root.GetProperty("seat").GetInt32() != observation.Seat || HasForbiddenField(root)) return false;
            JsonElement events = root.GetProperty("events");
            JsonElement hands = events[0].GetProperty("tehais");
            for (int seat = 0; seat < 4; seat++)
            {
                if (hands[seat].GetArrayLength() != 13) return false;
                foreach (JsonElement tile in hands[seat].EnumerateArray())
                    if ((tile.GetString() == "?") != (seat != observation.Seat)) return false;
            }
            foreach (JsonElement ev in events.EnumerateArray())
                if (ev.GetProperty("type").GetString() == "tsumo" &&
                    (ev.GetProperty("pai").GetString() == "?") != (ev.GetProperty("actor").GetInt32() != observation.Seat)) return false;
            if (observation.MyDrawnTileId.HasValue)
            {
                JsonElement lastOwnDraw = events.EnumerateArray().Last(x => x.GetProperty("type").GetString() == "tsumo" &&
                    x.GetProperty("actor").GetInt32() == observation.Seat);
                if (lastOwnDraw.GetProperty("pai").GetString() != VisibleTileName(observation.MyDrawnTileId.Value)) return false;
            }
            int[] counts = new int[34];
            bool[] red = new bool[3];
            foreach (TileId tile in observation.MyHandTileIds)
            {
                int type = tile.Suit == TileSuit.Sou ? tile.TypeIndex + 9 : tile.Suit == TileSuit.Pin ? tile.TypeIndex - 9 : tile.TypeIndex;
                counts[type]++;
                if (tile.IsRedFive) red[type / 9] = true;
            }
            return counts.SequenceEqual(root.GetProperty("own").EnumerateArray().Select(x => x.GetInt32())) &&
                red.SequenceEqual(root.GetProperty("red").EnumerateArray().Select(x => x.GetBoolean()));
        }
        catch (Exception) { return false; }
    }

    private static bool HasForbiddenField(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty field in value.EnumerateObject())
            {
                string name = field.Name.ToLowerInvariant();
                if (name.Contains("wall") || name.Contains("seed") || name.Contains("offer") ||
                    name.Contains("ledger") || name.Contains("balance") || name.Contains("private") ||
                    name.Contains("candidate")) return true;
                if (HasForbiddenField(field.Value)) return true;
            }
        if (value.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in value.EnumerateArray()) if (HasForbiddenField(item)) return true;
        return false;
    }

    private static string VisibleTileName(TileId tile)
    {
        int type = tile.Suit == TileSuit.Sou ? tile.TypeIndex + 9 : tile.Suit == TileSuit.Pin ? tile.TypeIndex - 9 : tile.TypeIndex;
        return tile.IsHonor ? new[] { "E", "S", "W", "N", "P", "F", "C" }[type - 27] :
            tile.Rank + "mps"[type / 9].ToString() + (tile.IsRedFive ? "r" : "");
    }

    private static async Task<int> RunStale(string python, string script, string model)
    {
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var observer = new Observer();
        var policy = new LocalMortalOrdinaryPolicy(python, script, model);
        var first = new TaskCompletionSource<(AiObservation, LocalOrdinaryPolicyResult)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<(AiObservation, LocalOrdinaryPolicyResult)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int choiceCount = 0;
        policy.AfterChoiceForTest = async (observation, result, token) =>
        {
            int n = Interlocked.Increment(ref choiceCount);
            if (n == 1) { first.TrySetResult((observation, result)); await releaseFirst.Task.WaitAsync(token); }
            if (n == 2) { second.TrySetResult((observation, result)); await releaseSecond.Task.WaitAsync(token); }
        };
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-stale", RulesetVersion = 1,
            OwnerInstanceId = "model-stale-probe", LeaseDuration = TimeSpan.FromMinutes(5), AutoPlay = false,
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                OrdinaryPolicyTimeout = TimeSpan.FromSeconds(30) } };
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, bound.Token);
            LocalTableRuntime runtime = room.AuthorityForTest!;
            runtime.DriverForTest.Start();
            var (old, oldResult) = await first.Task.WaitAsync(bound.Token);
            LegalActionOption oldChoice = old.LegalActions[oldResult.OptionIndex];
            if (!oldResult.Inferred || oldChoice.Kind != LegalActionKind.Discard || !oldChoice.Tile.HasValue)
                throw new InvalidOperationException("Initial worker choice was not an inferred discard.");
            RoundStateMachine before = runtime.ActorForTest.GetRoundStateForHost();
            ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            TableScopeRecord scope = runtime.StoreForTest.IssueScope("local-" + options.RoomId + "-seat" + old.Seat,
                TableScopeRole.Player, options.RoomId, now, now + 60000, "model-stale-scope");
            var cheat = new RoundCheatCommand(old.RoundId, old.Seat, RoundCheatAction.SubmitTileMark,
                "model-stale-mark", RoundCheatPayload.TileMark("private-stale-mark", old.MyHandTileIds.Take(4).ToArray()));
            var envelope = new TableCheatCommandEnvelope(cheat, new RequestId("model-stale-mark"),
                new StateVersion((ulong)old.StateVersion), new OwnerEpoch(1), new ControlEpoch((ulong)old.ControlEpoch),
                new DecisionId(old.DecisionId), runtime.ActorForTest.RecoveryGeneration, scope.ScopeId,
                "MODEL_STALE_TEST", TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("model-stale-mark")));
            TableOperationResult accepted = await runtime.ActorForTest.SubmitCheatAsync(envelope, bound.Token);
            if (accepted.Status != TableOperationStatus.Accepted) throw new InvalidOperationException("Mark was not accepted: " + accepted.ReasonCode);
            RoundStateMachine marked = runtime.ActorForTest.GetRoundStateForHost();
            if (marked.Tiles.StateHash != before.Tiles.StateHash || marked.Version <= before.Version)
                throw new InvalidOperationException("Mark failed to advance version without moving tiles.");
            releaseFirst.TrySetResult(true);
            var (next, nextResult) = await second.Task.WaitAsync(bound.Token);
            bool sameTileLegal = next.Seat == old.Seat && next.StateVersion > old.StateVersion &&
                next.LegalActions.Any(x => x.Kind == oldChoice.Kind && x.Tile == oldChoice.Tile);
            bool stale = observer.Records.Any(x => x.ReasonCode == "ORDINARY_POLICY_STALE" && x.StateVersion == old.StateVersion);
            bool staleApplied = observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.StateVersion == old.StateVersion);
            bool unchanged = runtime.ActorForTest.GetRoundStateForHost().Tiles.StateHash == marked.Tiles.StateHash;
            if (!sameTileLegal || !stale || staleApplied || !unchanged || !nextResult.Inferred)
                throw new InvalidOperationException("Stale model result altered the successor decision.");
            releaseSecond.TrySetResult(true);
            while (!observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.StateVersion == next.StateVersion))
                await Task.Delay(10, bound.Token);
            RoundStateMachine later = runtime.ActorForTest.GetRoundStateForHost();
            bool conserved = TilePositionMap.Validate(later.Tiles).IsValid && TilePositionMap.Validate(later.Tiles).AssignedCount == 136;
            Console.WriteLine("stale real_inference=true same_tile_legal=" + sameTileLegal + " stale_observed=" + stale +
                " stale_applied=" + staleApplied + " successor_applied=true unchanged_before_successor=" + unchanged +
                " wall=136 conserved=" + conserved);
            return conserved ? 0 : 1;
        }
        finally
        {
            releaseFirst.TrySetResult(true); releaseSecond.TrySetResult(true);
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal))
                Directory.Delete(target, true);
        }
    }

    private static async Task<int> RunFault(string python, string script, string model, string mode)
    {
        if (mode != "eof" && mode != "timeout") throw new ArgumentException("Expected eof or timeout.");
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var observer = new Observer();
        var policy = new LocalMortalOrdinaryPolicy(python, script, model);
        int failedPid = 0;
        int hookCount = 0;
        policy.WorkerForTest.AfterSendForTest = async (process, token) =>
        {
            if (Interlocked.Increment(ref hookCount) != 1) return;
            failedPid = process.Id;
            if (mode == "eof")
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
            else await Task.Delay(Timeout.Infinite, token);
        };
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-fault-" + mode,
            RulesetVersion = 1, OwnerInstanceId = "model-fault-probe", LeaseDuration = TimeSpan.FromMinutes(5),
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                OrdinaryPolicyTimeout = TimeSpan.FromSeconds(3) } };
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            LocalRoundSummary summary;
            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, bound.Token))
            {
                do
                {
                    await Task.Delay(25, bound.Token);
                    summary = await LocalTableHost.GetRoundSummaryAsync(root, bound.Token);
                } while (!summary.Finished);
            }
            var records = observer.Records.ToArray();
            string expected = mode == "eof" ? "WORKER_EOF" : "TIMEOUT";
            var failure = records.FirstOrDefault(x => x.ReasonCode == "ORDINARY_POLICY_FALLBACK" && x.Detail == expected);
            int later = failure == null ? 0 : records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.StateVersion > failure.StateVersion);
            bool firstAppliedAsModel = failure != null && records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" &&
                x.StateVersion == failure.StateVersion && x.Seat == failure.Seat);
            bool fallbackApplied = failure != null && records.Any(x => x.ReasonCode == "ORDINARY_FALLBACK_APPLIED" &&
                x.StateVersion == failure.StateVersion && x.Seat == failure.Seat && x.Detail.StartsWith("Accepted:", StringComparison.Ordinal));
            bool reaped;
            try { using var p = Process.GetProcessById(failedPid); reaped = p.HasExited; }
            catch (ArgumentException) { reaped = true; }
            Console.WriteLine("fault=" + mode + " reason=" + (failure?.Detail ?? "MISSING") +
                " failed_version=" + (failure?.StateVersion ?? -1) + " later_model_applied=" + later +
                " fallback_applied=" + fallbackApplied + " failed_model_applied=" + firstAppliedAsModel + " owned_process_reaped=" + reaped +
                " wall=" + summary.WallAssignedCount + " conserved=" + summary.WallConserved +
                " points=" + (summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000));
            return failure != null && later > 0 && fallbackApplied && !firstAppliedAsModel && failedPid > 0 && reaped &&
                summary.WallConserved && summary.WallAssignedCount == 136 &&
                summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000 == 100000 ? 0 : 1;
        }
        finally
        {
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal))
                Directory.Delete(target, true);
        }
    }

    private static async Task<int> RunMark(string python, string script, string model)
    {
        string root = Path.Combine(Path.GetTempPath(), "local-ai1300-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var observer = new Observer();
        var options = new LocalTableHostOptions { SaveDirectory = root, RoomId = "model-mark", RulesetVersion = 1,
            OwnerInstanceId = "model-mark-probe", LeaseDuration = TimeSpan.FromMinutes(5), AutoPlay = false,
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
            Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = new LocalMortalOrdinaryPolicy(python, script, model) } };
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            LocalRoundSummary summary;
            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, bound.Token))
            {
                LocalTableRuntime runtime = room.AuthorityForTest!;
                RoundStateMachine round = runtime.ActorForTest.GetRoundStateForHost();
                ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                TableScopeRecord scope = runtime.StoreForTest.IssueScope("local-" + options.RoomId + "-seat0",
                    TableScopeRole.Player, options.RoomId, now, now + 60000, "model-mark-scope");
                var cheat = new RoundCheatCommand(round.RoundId, 0, RoundCheatAction.SubmitTileMark, "model-mark-request",
                    RoundCheatPayload.TileMark("private-mark-test", round.Tiles.TilesInZone(TileZone.Hand, 0).Take(4).ToArray()));
                var envelope = new TableCheatCommandEnvelope(cheat, new RequestId("model-mark-request"), new StateVersion(0),
                    new OwnerEpoch(1), new ControlEpoch(0), null, runtime.ActorForTest.RecoveryGeneration, scope.ScopeId,
                    "MODEL_MARK_TEST", TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("model-mark-test")));
                TableOperationResult accepted = await runtime.ActorForTest.SubmitCheatAsync(envelope, bound.Token);
                if (accepted.Status != TableOperationStatus.Accepted || !accepted.Events.Any(x => x.Type == RoundEventType.CheatApplied))
                    throw new InvalidOperationException("Tile mark was not accepted by the authority: " + accepted.ReasonCode);
                runtime.DriverForTest.Start();
                do
                {
                    await Task.Delay(25, bound.Token);
                    summary = await LocalTableHost.GetRoundSummaryAsync(root, bound.Token);
                } while (!summary.Finished);
            }
            var records = observer.Records.ToArray();
            int applied = records.Count(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED");
            int fallback = records.Count(x => x.ReasonCode == "ORDINARY_POLICY_FALLBACK");
            Console.WriteLine("mark accepted=true model_applied=" + applied + " fallback=" + fallback +
                " wall=" + summary.WallAssignedCount + " conserved=" + summary.WallConserved +
                " points=" + (summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000));
            return applied > 0 && fallback == 0 && summary.WallConserved && summary.WallAssignedCount == 136 &&
                summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000 == 100000 ? 0 : 1;
        }
        finally
        {
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(target).StartsWith("local-ai1300-integration-", StringComparison.Ordinal))
                Directory.Delete(target, true);
        }
    }

    private sealed class Observer : ILocalAiDecisionObserver
    {
        internal ConcurrentQueue<LocalAiDecisionRecord> Records { get; } = new ConcurrentQueue<LocalAiDecisionRecord>();
        public void OnDecision(LocalAiDecisionRecord record) => Records.Enqueue(record);
    }
}
