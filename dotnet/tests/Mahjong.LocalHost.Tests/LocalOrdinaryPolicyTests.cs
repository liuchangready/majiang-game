using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.Contracts;
using Mahjong.LocalHost;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalOrdinaryPolicyTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Local1300UsesOneRunnerAndAppliesOnlyValidatedDecisions(bool badScores)
        {
            await using var harness = new P41Harness();
            var runner = new ModelStub(badScores);
            int sessions = 0;
            var observer = new Observer();
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ProfileId = LocalAiProfiles.Basic,
                Local1300RunnerFactory = () => { Interlocked.Increment(ref sessions); return runner; }
            };
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            bound.CancelAfter(TimeSpan.FromSeconds(15));
            await using (var room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token))
            {
                while (observer.Records.Count(r => r.ReasonCode == "ORDINARY_MODEL_APPLIED" ||
                    r.ReasonCode == "ORDINARY_FALLBACK_APPLIED") < 2)
                    await Task.Delay(10, bound.Token);
                Assert.Equal(1, sessions);
                Assert.True(runner.Calls >= 2);
                Assert.Contains(observer.Records, r => r.ReasonCode ==
                    (badScores ? "ORDINARY_FALLBACK_APPLIED" : "ORDINARY_MODEL_APPLIED"));
                Assert.DoesNotContain(observer.Records, r => r.ReasonCode ==
                    (badScores ? "ORDINARY_MODEL_APPLIED" : "ORDINARY_POLICY_FALLBACK"));
            }
            await runner.Disposed.Task.WaitAsync(bound.Token);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Local1300ResumesFromPersistedNoninitialCheckpoint(bool fourSecondTurns)
        {
            await using var harness = new P41Harness();
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            bound.CancelAfter(TimeSpan.FromSeconds(20));
            var observer = new Observer();
            var first = new ModelStub(false) { PauseAt = 6 };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.UseFourSecondTurns = fourSecondTurns;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, Local1300RunnerFactory = () => first };
            await using (var room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token))
            {
                await first.Paused.Task.WaitAsync(bound.Token);
                var saved = await room.AuthorityForTest!.ActorForTest.SaveCheckpointAsync(bound.Token);
                Assert.Equal(TableOperationStatus.Configured, saved.Status);
                Assert.True(saved.EvaluatedStateVersion.Value > 0);
            }
            await first.Disposed.Task.WaitAsync(bound.Token);
            var resumed = new ModelStub(false);
            var second = new Observer();
            harness.Options.Ai.Local1300RunnerFactory = () => resumed;
            harness.Options.AiDecisionObserver = second;
            await using (var room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token))
            {
                while (!second.Records.Any(r => r.ReasonCode == "ORDINARY_MODEL_APPLIED" ||
                    r.ReasonCode == "ORDINARY_POLICY_FALLBACK"))
                    await Task.Delay(10, bound.Token);
                Assert.DoesNotContain(second.Records, r => r.ReasonCode == "ORDINARY_POLICY_FALLBACK");
                Assert.Contains(second.Records, r => r.ReasonCode == "ORDINARY_MODEL_APPLIED" && r.StateVersion > 0);
                Assert.True(resumed.Calls > 0);
            }
            await resumed.Disposed.Task.WaitAsync(bound.Token);
        }

        private sealed class ModelStub : IModelRunner, IDisposable
        {
            private readonly bool _badScores;
            public ModelStub(bool badScores) { _badScores = badScores; }
            public int Calls;
            public int PauseAt;
            public readonly TaskCompletionSource<bool> Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<bool> Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public string ModelSha256 => Local1300V4Encoder.ModelSha256;
            public void Run(ReadOnlySpan<float> obs, ReadOnlySpan<bool> mask, Span<float> scores, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Increment(ref Calls) == PauseAt)
                {
                    Paused.TrySetResult(true);
                    token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                    token.ThrowIfCancellationRequested();
                }
                for (int i = 0; i < scores.Length; i++)
                    scores[i] = !mask[i] ? float.NegativeInfinity : _badScores ? float.NaN : -i;
            }
            public void Dispose() => Disposed.SetResult(true);
        }

        [Theory]
        [InlineData(2000)]
        [InlineData(4000)]
        public async Task ComputerDiscardWaitsConfiguredDelayIncludingInferenceWhileDriverKeepsTicking(int delayMs)
        {
            const int inferenceMs = 1200;
            await using var harness = new P41Harness();
            var policy = new TwoDecisionPolicy();
            var observer = new Observer();
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.UseFourSecondTurns = true;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { OrdinaryPolicy = policy, DiscardDelay = TimeSpan.FromMilliseconds(delayMs) };
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            bound.CancelAfter(TimeSpan.FromSeconds(15));
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token);
            try
            {
                AiObservation original = await policy.First.Task.WaitAsync(bound.Token);
                var runtime = room.AuthorityForTest!;
                var driver = runtime.DriverForTest;
                harness.Clock.MonotonicMillis += inferenceMs;
                policy.ReleaseFirst.TrySetResult(true);
                await driver.WaitForIterationAfterForTest(driver.CompletedIterationsForTest, bound.Token);
                harness.Clock.MonotonicMillis += delayMs - inferenceMs - 1;
                await driver.WaitForIterationAfterForTest(driver.CompletedIterationsForTest + 1, bound.Token);
                Assert.Equal(original.DecisionId, runtime.ActorForTest.GetPendingDecisionId(original.Seat));
                Assert.False(policy.Second.Task.IsCompleted);
                Assert.DoesNotContain(observer.Records, r => r.ReasonCode == "ORDINARY_MODEL_APPLIED");
                harness.Clock.MonotonicMillis++;
                await policy.Second.Task.WaitAsync(bound.Token);
                Assert.Single(observer.Records, r => r.ReasonCode == "ORDINARY_MODEL_APPLIED" &&
                    r.StateVersion == original.StateVersion && r.Detail == "Accepted:Discard");
            }
            finally { policy.ReleaseFirst.TrySetResult(true); policy.ReleaseSecond.TrySetResult(true); }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(4000)]
        public async Task StaleResultCannotSubmitSameTileAfterAuthorityChangesWithoutMovingTiles(int delayMs)
        {
            await using var harness = new P41Harness();
            var policy = new TwoDecisionPolicy();
            var observer = new Observer();
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                DiscardDelay = TimeSpan.FromMilliseconds(delayMs),
                OrdinaryPolicyTimeout = TimeSpan.FromSeconds(30) };
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            bound.CancelAfter(TimeSpan.FromSeconds(30));
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token);
            try
            {
                AiObservation original = await policy.First.Task.WaitAsync(bound.Token);
                LocalTableRuntime runtime = room.AuthorityForTest!;
                if (delayMs > 0)
                {
                    policy.ReleaseFirst.TrySetResult(true);
                    var driver = runtime.DriverForTest;
                    await driver.WaitForIterationAfterForTest(driver.CompletedIterationsForTest, bound.Token);
                    harness.Clock.MonotonicMillis += 2500;
                }
                RoundStateMachine before = runtime.ActorForTest.GetRoundStateForHost();
                LegalActionOption oldChoice = original.LegalActions.First(x => x.Kind == LegalActionKind.Discard);
                Assert.True(oldChoice.Tile.HasValue);
                ulong now = (ulong)harness.Clock.UtcNowMs;
                TableScopeRecord scope = runtime.StoreForTest.IssueScope("local-" + harness.Options.RoomId + "-seat" + original.Seat,
                    TableScopeRole.Player, harness.Options.RoomId, now, now + 60000, "stale-mark-scope");
                var cheat = new RoundCheatCommand(original.RoundId, original.Seat, RoundCheatAction.SubmitTileMark,
                    "stale-mark", RoundCheatPayload.TileMark("stale-mark-group", original.MyHandTileIds.Take(3).ToArray()));
                var envelope = new TableCheatCommandEnvelope(cheat, new RequestId("stale-mark"),
                    new StateVersion((ulong)original.StateVersion), new OwnerEpoch(1), new ControlEpoch((ulong)original.ControlEpoch),
                    new DecisionId(original.DecisionId), runtime.ActorForTest.RecoveryGeneration, scope.ScopeId,
                    "STALE_MARK_TEST", TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("stale-mark")));
                TableOperationResult mark = await runtime.ActorForTest.SubmitCheatAsync(envelope, bound.Token);
                Assert.Equal(TableOperationStatus.Accepted, mark.Status);
                RoundStateMachine afterMark = runtime.ActorForTest.GetRoundStateForHost();
                Assert.Equal(before.Tiles.StateHash, afterMark.Tiles.StateHash);
                Assert.True(afterMark.Version > before.Version);
                policy.ReleaseFirst.TrySetResult(true);
                AiObservation successor = await policy.Second.Task.WaitAsync(bound.Token);
                Assert.Equal(original.RoundId, successor.RoundId);
                Assert.Equal(original.Seat, successor.Seat);
                Assert.True(successor.StateVersion > original.StateVersion);
                Assert.Contains(successor.LegalActions, x => x.Kind == oldChoice.Kind && x.Tile == oldChoice.Tile);
                Assert.Contains(observer.Records, x => x.ReasonCode == "ORDINARY_POLICY_STALE" && x.StateVersion == original.StateVersion);
                Assert.DoesNotContain(observer.Records, x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.StateVersion == original.StateVersion);
                Assert.Equal(afterMark.Tiles.StateHash, runtime.ActorForTest.GetRoundStateForHost().Tiles.StateHash);
                if (delayMs > 0)
                    harness.Clock.MonotonicMillis += original.DecisionId == successor.DecisionId ? 1500 : delayMs;
                policy.ReleaseSecond.TrySetResult(true);
                while (!observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" && x.StateVersion == successor.StateVersion))
                    await Task.Delay(10, bound.Token);
            }
            finally { policy.ReleaseFirst.TrySetResult(true); policy.ReleaseSecond.TrySetResult(true); }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(4000)]
        public async Task SelectedNonFirstPonUsesExactPhysicalTilesIncludingRedFive(int delayMs)
        {
            await using var harness = new P41Harness();
            var policy = new PonPolicy();
            var observer = new Observer();
            harness.Options.InitialRound = BuildPonWindow();
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                DiscardDelay = TimeSpan.FromMilliseconds(delayMs),
                OrdinaryPolicyTimeout = TimeSpan.FromSeconds(30) };
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            bound.CancelAfter(TimeSpan.FromSeconds(30));
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token);
            try
            {
                AiObservation capture = await policy.First.Task.WaitAsync(bound.Token);
                LegalActionOption[] pons = capture.LegalActions.Where(x => x.Kind == LegalActionKind.Pon).ToArray();
                Assert.Equal(3, pons.Length);
                LegalActionOption chosen = pons.First(x => x.Tiles.Any(t => t.IsRedFive));
                Assert.NotEqual(pons[0].OptionId, chosen.OptionId);
                await policy.Second.Task.WaitAsync(bound.Token);
                RoundStateMachine committed = room.AuthorityForTest!.ActorForTest.GetRoundStateForHost();
                RoundMeld meld = Assert.Single(committed.Melds, m => m.Seat == capture.Seat && m.Kind == RoundMeldKind.Pon);
                Assert.Equal(chosen.Tiles.Select(t => t.Value).OrderBy(x => x), meld.Tiles.Select(t => t.Value).OrderBy(x => x));
                Assert.Contains(meld.Tiles, t => t.IsRedFive);
                Assert.Contains(observer.Records, x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" &&
                    x.RoundId == capture.RoundId && x.StateVersion == capture.StateVersion && x.Seat == capture.Seat);
                Assert.True(TilePositionMap.Validate(committed.Tiles).IsValid);
                Assert.Equal(136, TilePositionMap.Validate(committed.Tiles).AssignedCount);
            }
            finally { policy.Release.TrySetResult(true); }
        }

        private static RoundStateMachine BuildPonWindow()
        {
            var placements = new TilePlacement[136];
            var used = new bool[136];
            void Place(TileId tile, TilePosition position)
            {
                if (used[tile.Value]) throw new InvalidOperationException("Duplicate fixture tile.");
                used[tile.Value] = true;
                placements[tile.Value] = new TilePlacement(tile, position);
            }
            TileId target = TileId.FromTypeIndex(4, 0);
            Place(target, TilePosition.Hand(0, 13));
            for (int copy = 1; copy <= 3; copy++) Place(TileId.FromTypeIndex(4, copy), TilePosition.Hand(1, copy - 1));
            for (int seat = 0; seat < 4; seat++)
                for (int slot = seat == 1 ? 3 : 0; slot < 13; slot++)
                    Place(new TileId(Array.FindIndex(used, x => !x)), TilePosition.Hand(seat, slot));
            int dora = -1;
            for (int slot = 0; slot < 14; slot++)
            {
                int tile = Array.FindIndex(used, x => !x);
                Place(new TileId(tile), TilePosition.DeadWall(slot));
                if (slot == 4) dora = tile;
            }
            int wall = 0;
            for (int tile = 0; tile < 136; tile++)
                if (!used[tile]) Place(new TileId(tile), TilePosition.Wall(wall++));
            TilePositionMap map = TilePositionMap.FromPlacements(placements, 0, wall, 0,
                doraIndicators: new[] { new TileId(dora) },
                drawnTile: new DrawnTileEvidence(target, 0, DrawSource.Wall));
            RoundStateMachine initial = RoundStateMachine.CreateDealt(
                new RoundSpec("policy-pon-red", 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0),
                map, RoundPhase.CheatWindow);
            RoundTransition discard = initial.Execute(RoundCommand.Discard(initial.RoundId, 0, target, new[] { 1 }));
            Assert.True(discard.IsAccepted, discard.Error?.ToString());
            return discard.State!;
        }

        [Fact]
        public async Task ExpiredCapturedDecisionDoesNotSubmitItsLatePolicyResult()
        {
            await using var harness = new P41Harness();
            var policy = new HeldPolicy();
            var observer = new Observer();
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy,
                OrdinaryPolicyTimeout = TimeSpan.FromSeconds(30) };
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            bound.CancelAfter(TimeSpan.FromSeconds(30));
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token);
            try
            {
                AiObservation captured = await policy.Entered.Task.WaitAsync(bound.Token);
                TableActor actor = room.AuthorityForTest!.ActorForTest;
                long advance = captured.DecisionDeadlineMillis - harness.Clock.MonotonicMillis + 1;
                harness.Clock.MonotonicMillis += advance;
                harness.Clock.UtcNowMs += advance;
                TableTickResult expired = await actor.TickAsync(TableTickRequest.Empty, bound.Token);
                Assert.Equal(TableOperationStatus.Accepted, expired.Status);
                Assert.True(expired.FinalStateVersion.Value > (ulong)captured.StateVersion);
                policy.Release.TrySetResult(true);
                while (!observer.Records.Any(x => x.ReasonCode == "ORDINARY_POLICY_STALE"))
                    await Task.Delay(10, bound.Token);
                Assert.DoesNotContain(observer.Records, x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" &&
                    x.RoundId == captured.RoundId && x.StateVersion == captured.StateVersion && x.Seat == captured.Seat);
                while (!observer.Records.Any(x => x.ReasonCode == "ORDINARY_MODEL_APPLIED" &&
                    x.StateVersion > captured.StateVersion))
                    await Task.Delay(10, bound.Token);
            }
            finally { policy.Release.TrySetResult(true); }
        }

        [Theory]
        [InlineData("valid")]
        [InlineData("invalid")]
        [InlineData("timeout")]
        [InlineData("cancelled")]
        [InlineData("eof")]
        [InlineData("forced")]
        [InlineData("worker-input")]
        [InlineData("worker-secret")]
        public async Task PolicyReceivesSeatScopedObservationAndFailuresFallBack(string behavior)
        {
            var policy = new ProbePolicy(behavior);
            var observer = new Observer();
            string root = Path.Combine(P41Harness.FindRepositoryRoot(), "build", "ordinary-policy-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var options = new LocalTableHostOptions
                {
                    SaveDirectory = root,
                    RoomId = "ordinary-policy-test",
                    RulesetVersion = 1,
                    OwnerInstanceId = "ordinary-policy-test",
                    LeaseDuration = TimeSpan.FromMinutes(5),
                    Environment = new LocalHostEnvironment { NextInt = bound => (int)(0x5DEECE66DUL % (ulong)bound) },
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    AiDecisionObserver = observer,
                    Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = policy, AllowCheats = false,
                        OrdinaryPolicyTimeout = TimeSpan.FromMilliseconds(100) },
                };
                LocalRoundSummary summary;
                await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, timeout.Token))
                {
                    do
                    {
                        await Task.Delay(25, timeout.Token);
                        summary = await LocalTableHost.GetRoundSummaryAsync(root, timeout.Token);
                    }
                    while (!summary.Finished);
                }
                Assert.True(policy.Calls > 0);
                Assert.All(policy.Observations, observation =>
                {
                    Assert.InRange(observation.Seat, 0, 3);
                    Assert.NotEmpty(observation.MyHandTileIds);
                    Assert.NotEmpty(observation.LegalActions);
                    Assert.All(observation.LegalActions, action => Assert.Equal(observation.Seat, action.Seat));
                });
                Assert.True(summary.WallConserved, string.Join("; ", summary.ConservationErrors));
                Assert.Equal(136, summary.WallAssignedCount);
                Assert.Equal(100000, summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000);
                var fallback = observer.Records.Where(x => x.ReasonCode == "ORDINARY_POLICY_FALLBACK").ToArray();
                if (behavior != "valid" && behavior != "forced") Assert.NotEmpty(fallback);
                else Assert.Empty(fallback);
                if (behavior == "invalid") Assert.Contains(fallback, x => x.Detail == "INVALID_RESULT");
                if (behavior == "timeout") Assert.Contains(fallback, x => x.Detail == "TIMEOUT");
                if (behavior == "cancelled") Assert.Contains(fallback, x => x.Detail == "CANCELLED");
                if (behavior == "eof") Assert.Contains(fallback, x => x.Detail == "WORKER_EOF");
                if (behavior == "worker-input") Assert.Contains(fallback, x => x.Detail == "HAND_MISMATCH");
                if (behavior == "worker-secret") Assert.Contains(fallback, x => x.Detail == "WORKER_PROTOCOL_ERROR");
                Assert.DoesNotContain(observer.Records, x => x.Detail.Contains("private-test-payload"));
                if (behavior == "valid") Assert.Contains(observer.Records, x => x.ReasonCode == "ORDINARY_MODEL_APPLIED");
                if (behavior == "forced")
                {
                    Assert.Contains(observer.Records, x => x.ReasonCode == "ORDINARY_FORCED_APPLIED");
                    Assert.DoesNotContain(observer.Records, x => x.ReasonCode == "ORDINARY_MODEL_INFERRED" || x.ReasonCode == "ORDINARY_MODEL_APPLIED");
                }
                Assert.DoesNotContain(observer.Records, x => x.ReasonCode == "ORDINARY_POLICY_STALE");
            }
            finally
            {
                try { Directory.Delete(root, recursive: true); }
                catch (IOException) { }
            }
        }

        private sealed class ProbePolicy : ILocalOrdinaryPolicy
        {
            private readonly string _behavior;
            private int _calls;
            public ConcurrentQueue<AiObservation> Observations { get; } = new ConcurrentQueue<AiObservation>();
            public ProbePolicy(string behavior) { _behavior = behavior; }
            public int Calls => Volatile.Read(ref _calls);
            public Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? seatRequest, string? seatRequestError, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Observations.Enqueue(observation);
                int call = Interlocked.Increment(ref _calls);
                if (_behavior == "timeout" && call == 1) return LateAnswerAsync();
                if (_behavior == "cancelled" && call == 1) return Task.FromCanceled<LocalOrdinaryPolicyResult>(new CancellationToken(true));
                if (_behavior == "eof" && call == 1) return Task.FromException<LocalOrdinaryPolicyResult>(new EndOfStreamException("private-test-payload"));
                if (_behavior == "worker-input" && call == 1) return Task.FromException<LocalOrdinaryPolicyResult>(new LocalMortalWorkerException("hand_mismatch"));
                if (_behavior == "worker-secret" && call == 1) return Task.FromException<LocalOrdinaryPolicyResult>(new LocalMortalWorkerException("private-test-payload"));
                return Task.FromResult(new LocalOrdinaryPolicyResult(_behavior == "invalid" ? observation.LegalActions.Count : 0, _behavior != "forced"));
            }

            private static async Task<LocalOrdinaryPolicyResult> LateAnswerAsync()
            {
                await Task.Delay(500);
                return new LocalOrdinaryPolicyResult(0, true);
            }
        }

        private sealed class HeldPolicy : ILocalOrdinaryPolicy
        {
            private int _calls;
            public TaskCompletionSource<AiObservation> Entered { get; } = new TaskCompletionSource<AiObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Release { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public async Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? seatRequest, string? seatRequestError, CancellationToken cancellationToken)
            {
                if (Interlocked.Increment(ref _calls) == 1)
                {
                    Entered.TrySetResult(observation);
                    await Release.Task.WaitAsync(cancellationToken);
                }
                return new LocalOrdinaryPolicyResult(0, true);
            }
        }

        private sealed class PonPolicy : ILocalOrdinaryPolicy
        {
            private int _calls;
            public TaskCompletionSource<AiObservation> First { get; } = new TaskCompletionSource<AiObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Second { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Release { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public async Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? seatRequest, string? seatRequestError, CancellationToken cancellationToken)
            {
                if (Interlocked.Increment(ref _calls) == 1)
                {
                    First.TrySetResult(observation);
                    for (int i = 0; i < observation.LegalActions.Count; i++)
                        if (observation.LegalActions[i].Kind == LegalActionKind.Pon && observation.LegalActions[i].Tiles.Any(t => t.IsRedFive))
                            return new LocalOrdinaryPolicyResult(i, true);
                    return new LocalOrdinaryPolicyResult(-1, true);
                }
                Second.TrySetResult(true);
                await Release.Task.WaitAsync(cancellationToken);
                return new LocalOrdinaryPolicyResult(0, true);
            }
        }

        private sealed class TwoDecisionPolicy : ILocalOrdinaryPolicy
        {
            private int _calls;
            public TaskCompletionSource<AiObservation> First { get; } = new TaskCompletionSource<AiObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<AiObservation> Second { get; } = new TaskCompletionSource<AiObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> ReleaseFirst { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> ReleaseSecond { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public async Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? seatRequest, string? seatRequestError, CancellationToken cancellationToken)
            {
                int index = 0;
                for (int i = 0; i < observation.LegalActions.Count; i++)
                    if (observation.LegalActions[i].Kind == LegalActionKind.Discard) { index = i; break; }
                int call = Interlocked.Increment(ref _calls);
                if (call == 1) { First.TrySetResult(observation); await ReleaseFirst.Task.WaitAsync(cancellationToken); }
                if (call == 2) { Second.TrySetResult(observation); await ReleaseSecond.Task.WaitAsync(cancellationToken); }
                return new LocalOrdinaryPolicyResult(index, true);
            }
        }

        private sealed class Observer : ILocalAiDecisionObserver
        {
            public ConcurrentQueue<LocalAiDecisionRecord> Records { get; } = new ConcurrentQueue<LocalAiDecisionRecord>();
            public void OnDecision(LocalAiDecisionRecord record) => Records.Enqueue(record);
        }
    }
}
