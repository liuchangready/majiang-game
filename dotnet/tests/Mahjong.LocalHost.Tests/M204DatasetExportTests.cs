using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class M204DatasetExportTests
    {
        private sealed class ControllableMonotonicClock : IMonotonicClockWaiter
        {
            private readonly object _gate = new object();
            private readonly List<(long Target, TaskCompletionSource<bool> Tcs)> _waiters =
                new List<(long Target, TaskCompletionSource<bool> Tcs)>();
            private long _monotonicMillis;
            private long _utcMillis = 1_700_000_000_000L;

            public ControllableMonotonicClock(long initialMonotonicMillis = 1_000L)
            {
                _monotonicMillis = initialMonotonicMillis;
            }

            public long MonotonicMillis
            {
                get { lock (_gate) return _monotonicMillis; }
            }

            public long UtcNowMs
            {
                get { lock (_gate) return _utcMillis; }
            }

            public void Advance(long deltaMs)
            {
                if (deltaMs < 0) throw new ArgumentOutOfRangeException(nameof(deltaMs));
                List<TaskCompletionSource<bool>> due = new List<TaskCompletionSource<bool>>();
                lock (_gate)
                {
                    _monotonicMillis += deltaMs;
                    _utcMillis += deltaMs;
                    for (int i = _waiters.Count - 1; i >= 0; i--)
                    {
                        if (_monotonicMillis >= _waiters[i].Target)
                        {
                            due.Add(_waiters[i].Tcs);
                            _waiters.RemoveAt(i);
                        }
                    }
                }
                for (int i = 0; i < due.Count; i++) due[i].TrySetResult(true);
            }

            public Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
            {
                TaskCompletionSource<bool> tcs;
                lock (_gate)
                {
                    if (_monotonicMillis >= targetMonotonicMillis) return Task.CompletedTask;
                    tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add((targetMonotonicMillis, tcs));
                }
                if (!cancellationToken.CanBeCanceled) return tcs.Task;
                return WaitWithCancelAsync(tcs, cancellationToken);
            }

            private async Task WaitWithCancelAsync(TaskCompletionSource<bool> tcs, CancellationToken ct)
            {
                using (ct.Register(() =>
                {
                    lock (_gate)
                    {
                        for (int i = _waiters.Count - 1; i >= 0; i--)
                        {
                            if (ReferenceEquals(_waiters[i].Tcs, tcs)) _waiters.RemoveAt(i);
                        }
                    }
                    tcs.TrySetCanceled(ct);
                }))
                {
                    await tcs.Task.ConfigureAwait(false);
                }
            }
        }

        private sealed class RecordingDatasetObserver : ILocalAiDatasetObserver
        {
            private readonly object _gate = new object();
            private readonly Action<LocalAiDatasetWindowTrace>? _onWindow;

            public RecordingDatasetObserver(Action<LocalAiDatasetWindowTrace>? onWindow = null) => _onWindow = onWindow;

            public List<LocalAiDatasetWindowTrace> Windows { get; } = new List<LocalAiDatasetWindowTrace>();
            public List<LocalAiDatasetReconcileTrace> Reconciles { get; } = new List<LocalAiDatasetReconcileTrace>();

            public void OnWindowEvaluated(LocalAiDatasetWindowTrace trace)
            {
                lock (_gate) Windows.Add(trace);
                _onWindow?.Invoke(trace);
            }

            public void OnRequestReconciled(LocalAiDatasetReconcileTrace trace)
            {
                lock (_gate) Reconciles.Add(trace);
            }
        }

        private sealed class FixedDeterministicEnv
        {
            private ulong _state;
            private int _id;

            public FixedDeterministicEnv(ulong seed) => _state = seed;

            public LocalHostEnvironment Create()
            {
                return new LocalHostEnvironment
                {
                    NextInt = bound => (int)(NextU64() % (ulong)bound),
                    NextDouble = () => NextU64() / (double)ulong.MaxValue,
                    NewId = () => "m204-test-" + Interlocked.Increment(ref _id),
                };
            }

            private ulong NextU64()
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        private sealed class StubModelSession : IModelInferenceSession
        {
            private readonly Func<AiEncodedBuffers, IModelInferenceCancelHandle, CancellationToken, Task<ModelInferenceOutcome>> _run;

            public StubModelSession(Func<AiEncodedBuffers, ModelInferenceOutcome> run, string modelVersion = "ppo-test-v1")
                : this((b, _, _) => Task.FromResult(run(b)), modelVersion)
            {
            }

            public StubModelSession(
                Func<AiEncodedBuffers, IModelInferenceCancelHandle, CancellationToken, Task<ModelInferenceOutcome>> run,
                string modelVersion = "ppo-test-v1")
            {
                _run = run;
                ModelVersion = modelVersion;
            }

            public string ModelVersion { get; }
            public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;
            public IModelInferenceCancelHandle CreateCancelHandle() => new ManagedModelInferenceCancelHandle();

            public Task<ModelInferenceOutcome> RunAsync(
                AiEncodedBuffers buffers,
                IModelInferenceCancelHandle cancelHandle,
                CancellationToken cancellationToken)
            {
                return _run(buffers, cancelHandle, cancellationToken);
            }
        }

        [Fact]
        public async Task RealLocalHost_AuthorizedSeatsOnly_CapturesValidFrozenInputsAndReceipts()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "m204-auth-seats-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var observer = new RecordingDatasetObserver();
                var seatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic(seed: 11UL),
                    CharacterAiProfile.CreateBasic(seed: 22UL),
                    CharacterAiProfile.CreateScoredBasic(
                        cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 30, reservePoints: 10),
                        seed: 33UL),
                    CharacterAiProfile.CreateBasic(seed: 44UL),
                };

                var options = new LocalTableHostOptions
                {
                    SaveDirectory = tempDir,
                    RoomId = "m204-auth-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "m204-test",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(150),
                    Environment = new FixedDeterministicEnv(20261201UL).Create(),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    CharacterIds = new[]
                    {
                        PlayerCharacterIds.Player,
                        PlayerCharacterIds.Player,
                        PlayerCharacterIds.Octopus,
                        PlayerCharacterIds.Player,
                    },
                    Ai = new LocalAiOptions
                    {
                        Seed = 999UL,
                        SeatProfiles = seatProfiles,
                    },
                    AiDatasetObserver = observer,
                    AiDatasetAuthorizedSeats = new[] { true, false, true, false },
                };

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                LocalRoundSummary? summary = null;
                await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, cts.Token))
                {
                    while (!cts.IsCancellationRequested)
                    {
                        try
                        {
                            summary = await LocalTableHost.GetRoundSummaryAsync(tempDir, cts.Token);
                            if (summary.Finished) break;
                        }
                        catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
                        {
                        }
                        await Task.Delay(25, cts.Token);
                    }
                }

                Assert.NotNull(summary);
                Assert.True(summary!.Finished);
                Assert.True(summary.WallConserved);
                Assert.Equal(136, summary.WallAssignedCount);

                Assert.NotEmpty(observer.Windows);
                Assert.All(observer.Windows, w => Assert.True(w.Seat == 0 || w.Seat == 2));
                Assert.Contains(observer.Windows, w => w.Seat == 0 && w.ActionHead == "ordinary" && w.AuthoritativeAccepted);
                Assert.Contains(observer.Windows, w => w.Seat == 2 && w.ActionHead == "ordinary" && w.AuthoritativeAccepted);

                foreach (LocalAiDatasetWindowTrace w in observer.Windows)
                {
                    Assert.True(w.EncodedInputsValid);
                    Assert.NotNull(w.Inputs);
                    Assert.Equal("teacher", w.PolicyKind);
                    Assert.False(w.HasBehaviorLogProb);
                    Assert.False(w.HasValueEstimate);
                    if (w.ActionHead == "ordinary" && w.AuthoritativeAccepted)
                    {
                        Assert.InRange(w.SelectedIndex, 0, AiFeatureEncoder.OrdinaryMaxActions - 1);
                        Assert.Equal(1.0f, w.Inputs!.LegalActionMask[w.SelectedIndex]);
                        Assert.False(string.IsNullOrEmpty(w.RequestId));
                        Assert.True(w.EventSeq.HasValue);
                        Assert.True(w.AuthoritativeStateVersionAfter.HasValue);
                    }
                    else if (w.ActionHead == "cheat")
                    {
                        Assert.InRange(w.SelectedIndex, 0, AiFeatureEncoder.CheatTotalSlots - 1);
                        Assert.Equal(1.0f, w.Inputs!.CheatOptionMask[w.SelectedIndex]);
                    }
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task Scheduler_PpoSamplingValidation_RejectsNonFiniteOrPositiveLogProb_AndClearsOnFallback()
        {
            var clock = new ControllableMonotonicClock(1_000L);
            var obs = CreateSampleOrdinaryObservation(clock.MonotonicMillis + 60_000L);
            var captured = new TableAiObservationResult(
                TableAiObservationStatus.Captured,
                string.Empty,
                string.Empty,
                admitted: true,
                obs);
            var binding = AiWindowBinding.FromObservation(captured);
            var profile = new CharacterAiProfile(
                "ppo-seat",
                LocalAiProfiles.ModelInference,
                CharacterStyle.Neutral,
                new AiCheatPolicy(enabled: false),
                modelVersion: "ppo-test-v1");

            // 1. Valid sampled slot propagates BehaviorLogProb & ValueEstimate + CapturedInputs.
            var validSession = new StubModelSession(buf =>
            {
                int slot = Array.IndexOf(buf.LegalActionMask, 1.0f);
                return ModelInferenceOutcome.FromSampledSlot(slot, -0.6931472f, 0.125f);
            });
            using (var sched = new AiInferenceScheduler(validSession, clock))
            {
                AiScheduledOrdinaryOutcome res = await sched.EvaluateOrdinaryAsync(
                    captured,
                    binding,
                    profile,
                    o => o.LegalActions[0],
                    CancellationToken.None,
                    captureEncodedInputs: true);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, res.Kind);
                Assert.False(res.IsFallback);
                Assert.Equal(0, res.SelectedSlot);
                Assert.Equal(-0.6931472f, res.BehaviorLogProb);
                Assert.Equal(0.125f, res.ValueEstimate);
                Assert.NotNull(res.CapturedInputs);
            }

            // 2. Positive / NaN BehaviorLogProb -> triggers fallback with null BehaviorLogProb & ValueEstimate!
            foreach (float badLogProb in new[] { 0.5f, float.NaN, float.PositiveInfinity })
            {
                var badSession = new StubModelSession(buf =>
                {
                    int slot = Array.IndexOf(buf.LegalActionMask, 1.0f);
                    return ModelInferenceOutcome.FromSampledSlot(slot, badLogProb, 0.25f);
                });
                using var sched = new AiInferenceScheduler(badSession, clock);
                AiScheduledOrdinaryOutcome res = await sched.EvaluateOrdinaryAsync(
                    captured,
                    binding,
                    profile,
                    o => o.LegalActions[0],
                    CancellationToken.None,
                    captureEncodedInputs: true);
                Assert.Equal(AiScheduledDecisionKind.Fallback, res.Kind);
                Assert.True(res.IsFallback);
                Assert.Equal("INVALID_PPO_SAMPLING_OUTPUT", res.ReasonCode);
                Assert.Null(res.SelectedSlot);
                Assert.Null(res.BehaviorLogProb);
                Assert.Null(res.ValueEstimate);
                Assert.NotNull(res.CapturedInputs);
            }

            // 3. Missing PPO telemetry (FromSelectedSlot) -> BehaviorLogProb & ValueEstimate stay null.
            var noPpoSession = new StubModelSession(buf =>
            {
                int slot = Array.IndexOf(buf.LegalActionMask, 1.0f);
                return ModelInferenceOutcome.FromSelectedSlot(slot);
            });
            using (var sched = new AiInferenceScheduler(noPpoSession, clock))
            {
                AiScheduledOrdinaryOutcome res = await sched.EvaluateOrdinaryAsync(
                    captured,
                    binding,
                    profile,
                    o => o.LegalActions[0],
                    CancellationToken.None,
                    captureEncodedInputs: true);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, res.Kind);
                Assert.Null(res.BehaviorLogProb);
                Assert.Null(res.ValueEstimate);
            }
        }

        [Fact]
        public void LocalTableHostOptions_RejectsInvalidAuthorizedSeatsLength()
        {
            var opts = new LocalTableHostOptions
            {
                SaveDirectory = Path.GetTempPath(),
                RoomId = "m204-invalid-auth",
                AiDatasetAuthorizedSeats = new[] { true, false },
            };
            LocalTableException ex = Assert.Throws<LocalTableException>(() => opts.Validate());
            Assert.Equal(LocalTableErrorKind.InvalidOptions, ex.ErrorKind);
        }

        [Fact]
        public async Task SoftTimeoutFallback_ThenAuthoritativelyRejected_RealLocalHost_PreservesMultiFaultDiagnostics()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "m204-soft-rej-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var clock = new ControllableMonotonicClock(1_000L);
                var enteredRun = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var rejectedSubmitted = new TaskCompletionSource<LocalAiDatasetWindowTrace>(TaskCreationOptions.RunContinuationsAsynchronously);
                var observer = new RecordingDatasetObserver(w =>
                {
                    if (w.Seat == 0 && w.IsSoftTimeout && w.IsFallback && w.IsRejected)
                    {
                        rejectedSubmitted.TrySetResult(w);
                    }
                });

                var env = new FixedDeterministicEnv(77UL).Create();
                env.Clock = clock;

                var order = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
                TilePositionMap dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("m204-soft-rej-wall", order), dealerSeat: 0);
                RoundStateMachine initialRound = RoundStateMachine.CreateDealt(
                    new RoundSpec("m204-soft-rej", 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0),
                    dealt,
                    RoundPhase.Discard);

                var options = new LocalTableHostOptions
                {
                    SaveDirectory = tempDir,
                    RoomId = "m204-soft-rej-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "m204-test",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(500),
                    AutoPlay = false,
                    InitialRound = initialRound,
                    Environment = env,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        ModelSession = new StubModelSession(async (buf, cancel, tok) =>
                        {
                            enteredRun.TrySetResult(true);
                            using var stopCancel = CancellationTokenSource.CreateLinkedTokenSource(tok);
                            stopCancel.CancelAfter(TimeSpan.FromSeconds(5));
                            var waitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                            using (stopCancel.Token.Register(() => waitTcs.TrySetResult(false)))
                            {
                                await waitTcs.Task.ConfigureAwait(false);
                            }
                            return ModelInferenceOutcome.Failed("CANCELLED");
                        }),
                        SeatProfiles = new[]
                        {
                            CharacterAiProfile.CreateModel("s0-soft-rej"),
                            CharacterAiProfile.CreateBasic("s1"),
                            CharacterAiProfile.CreateBasic("s2"),
                            CharacterAiProfile.CreateBasic("s3"),
                        },
                        InferenceScheduler = new AiInferenceSchedulerOptions
                        {
                            MaxConcurrentWorkers = 1,
                            MaxSoftBudgetMs = 30.0,
                            MinRemainingMsForInference = 15,
                            SubmitReserveMs = 20.0,
                        },
                    },
                    AiDatasetObserver = observer,
                };

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                CancellationToken ct = timeoutCts.Token;
                await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, ct))
                {
                    LocalTableRuntime rt = room.AuthorityForTest;
                    TableActor actor = rt.ActorForTest;
                    RoundStateMachine round = actor.GetRoundStateForHost();
                    TileId drawn = round.Tiles.DrawnTile!.Value.Tile;
                    LegalActionOption[] legal = round.Tiles.TilesInZone(TileZone.Hand, 0)
                        .Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t))
                        .ToArray();
                    Assert.Equal(
                        TableOperationStatus.Configured,
                        (await actor.OpenDecisionAsync(
                            new PendingDecision(new DecisionKey(round.RoundId, 0, "m204-dec-soft-rej"), 0L, legal, drawn),
                            ct)).Status);

                    int expiredOnce = 0;
                    rt.DriverForTest.BeforeFrozenSubmitForTest = async bound =>
                    {
                        if (bound.Seat == 0 && Interlocked.CompareExchange(ref expiredOnce, 1, 0) == 0)
                        {
                            clock.Advance(25_000L);
                            await actor.TickAsync(TableTickRequest.Empty, ct).ConfigureAwait(false);
                        }
                    };

                    rt.DriverForTest.Start();
                    try
                    {
                        await enteredRun.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                        clock.Advance(50L);

                        LocalAiDatasetWindowTrace multiFault = await rejectedSubmitted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                        Assert.True(multiFault.IsSoftTimeout);
                        Assert.True(multiFault.IsFallback);
                        Assert.True(multiFault.IsRejected);
                        Assert.False(multiFault.AuthoritativeAccepted);
                        Assert.Equal("soft_timeout", multiFault.DecisionStatus);
                        Assert.False(multiFault.HasBehaviorLogProb);
                        Assert.False(multiFault.HasValueEstimate);
                        Assert.True(multiFault.EncodedInputsValid);
                        Assert.NotNull(multiFault.Inputs);
                    }
                    finally
                    {
                        clock.Advance(10_000L);
                        await rt.DriverForTest.StopAsync();
                    }
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task PpoModelSampling_AuthoritativeRejection_ClearsTelemetryAndPreservesConservation()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "m204-ppo-rej-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var clock = new ControllableMonotonicClock(1_000L);
                var rejectedTcs = new TaskCompletionSource<LocalAiDatasetWindowTrace>(TaskCreationOptions.RunContinuationsAsynchronously);
                var observer = new RecordingDatasetObserver(w =>
                {
                    if (w.Seat == 0 && w.IsRejected)
                    {
                        rejectedTcs.TrySetResult(w);
                    }
                });

                var env = new FixedDeterministicEnv(20261207UL).Create();
                env.Clock = clock;

                var seatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0-ppo-rej", seed: 101UL),
                    CharacterAiProfile.CreateBasic("s1", seed: 202UL),
                    CharacterAiProfile.CreateBasic("s2", seed: 303UL),
                    CharacterAiProfile.CreateBasic("s3", seed: 404UL),
                };

                var options = new LocalTableHostOptions
                {
                    SaveDirectory = tempDir,
                    RoomId = "m204-ppo-rej-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "m204-test",
                    LeaseDuration = TimeSpan.FromMinutes(10),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(250),
                    Environment = env,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        Seed = 777UL,
                        ModelSession = new StubModelSession(buf =>
                        {
                            int validCount = 0;
                            int firstValid = -1;
                            for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                            {
                                if (buf.LegalActionMask[i] == 1.0f)
                                {
                                    if (firstValid < 0) firstValid = i;
                                    validCount++;
                                }
                            }
                            float lp = -MathF.Log(Math.Max(1, validCount));
                            buf.Value[0] = 0.05f;
                            return ModelInferenceOutcome.FromSampledSlot(firstValid, lp, 0.05f);
                        }),
                        SeatProfiles = seatProfiles,
                    },
                    AiDatasetObserver = observer,
                    AiDatasetAuthorizedSeats = new[] { true, false, false, false },
                };

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
                CancellationToken ct = timeoutCts.Token;
                LocalRoundSummary? summary = null;
                await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, ct))
                {
                    LocalTableRuntime rt = room.AuthorityForTest;
                    TableActor actor = rt.ActorForTest;
                    int submitSeq = 0;
                    rt.DriverForTest.BeforeFrozenSubmitForTest = async bound =>
                    {
                        if (bound.Seat == 0 && Interlocked.Increment(ref submitSeq) == 3)
                        {
                            clock.Advance(25_000L);
                            await actor.TickAsync(TableTickRequest.Empty, ct).ConfigureAwait(false);
                        }
                    };

                    while (!ct.IsCancellationRequested)
                    {
                        try
                        {
                            summary = await LocalTableHost.GetRoundSummaryAsync(tempDir, ct);
                            if (summary.Finished) break;
                        }
                        catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
                        {
                        }
                        await Task.Delay(25, ct);
                    }
                }

                Assert.NotNull(summary);
                Assert.True(summary!.Finished);
                Assert.True(summary.WallConserved);
                Assert.Equal(136, summary.WallAssignedCount);
                Assert.Equal(100_000L, summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000L);

                LocalAiDatasetWindowTrace rej = await rejectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                Assert.True(rej.IsRejected);
                Assert.False(rej.AuthoritativeAccepted);
                Assert.Equal("rejected", rej.DecisionStatus);
                Assert.False(rej.HasBehaviorLogProb);
                Assert.False(rej.HasValueEstimate);

                List<LocalAiDatasetWindowTrace> acceptedPpo = observer.Windows
                    .Where(w => w.Seat == 0 && w.AuthoritativeAccepted && w.HasBehaviorLogProb)
                    .ToList();
                Assert.True(acceptedPpo.Count >= 2);
                foreach (LocalAiDatasetWindowTrace w in acceptedPpo)
                {
                    Assert.NotNull(w.ActionEvidence);
                    Assert.True(w.ActionEvidence!.FrozenLegalActions.Count > w.SelectedIndex);
                    Assert.False(string.IsNullOrEmpty(w.ActionEvidence.PayloadSha256));
                    Assert.False(string.IsNullOrEmpty(w.ActionEvidence.CommandApi));
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static AiObservation CreateSampleOrdinaryObservation(long decisionDeadlineMillis = 61_000L)
        {
            var hand = new[]
            {
                new TileId(0), new TileId(1), new TileId(2), new TileId(4),
                new TileId(8), new TileId(12), new TileId(16), new TileId(20),
                new TileId(24), new TileId(36), new TileId(40), new TileId(44),
                new TileId(72), new TileId(76),
            };
            var action = new LegalActionOption(LegalActionKind.Discard, 0, hand[13], "discard-76", new[] { hand[13] });
            var basic = new BasicAiContext(0, false, null, Array.Empty<BasicCandidateFacts>());
            return new AiObservation(
                "sess-m204-test",
                new DecisionKey("round-m204-test", 0, "dec-1"),
                1L,
                1L,
                decisionDeadlineMillis,
                RoundPhase.Discard,
                0,
                1,
                0,
                0,
                0,
                69,
                hand,
                hand[13],
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleDiscard>(),
                new[] { new TileId(128) },
                new[] { 25000L, 25000L, 25000L, 25000L },
                new[] { action },
                basic);
        }
    }
}
