using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalLiteL1HostIntegrationTests
    {
        private sealed class RecordingTimingObserver : ILocalAiTimingObserver
        {
            private readonly object _gate = new object();
            private readonly List<LocalAiWindowTimingRecord> _records = new List<LocalAiWindowTimingRecord>();

            public void OnWindowTimed(LocalAiWindowTimingRecord record)
            {
                lock (_gate)
                {
                    _records.Add(record);
                }
            }

            public LocalAiWindowTimingRecord[] Snapshot()
            {
                lock (_gate)
                {
                    return _records.ToArray();
                }
            }
        }

        private sealed class RecordingDecisionObserver : ILocalAiDecisionObserver
        {
            private readonly object _gate = new object();
            private readonly List<LocalAiDecisionRecord> _records = new List<LocalAiDecisionRecord>();

            public void OnDecision(LocalAiDecisionRecord record)
            {
                lock (_gate)
                {
                    _records.Add(record);
                }
            }

            public LocalAiDecisionRecord[] Snapshot()
            {
                lock (_gate)
                {
                    return _records.ToArray();
                }
            }
        }

        private sealed class FirstLegalSlotSession : IModelInferenceSession
        {
            public FirstLegalSlotSession(string modelVersion = "test-l1-v1")
            {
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
                Array.Fill(buffers.OrdinaryLogits, -1000.0f);
                Array.Fill(buffers.CheatLogits, -1000.0f);
                int chosen = -1;
                for (int i = 0; i < buffers.LegalActionMask.Length; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                        if (chosen < 0)
                        {
                            chosen = i;
                        }
                    }
                }

                buffers.Value[0] = 0.0f;
                return Task.FromResult(chosen >= 0
                    ? ModelInferenceOutcome.FromLogits()
                    : ModelInferenceOutcome.Failed("NO_LEGAL_ORDINARY_ACTION"));
            }
        }

        [Fact]
        public async Task SeededEnvironmentAndTimingObserver_RecordCompleteModelRoundAndConserveTilesAndPoints()
        {
            string dir = Path.Combine(Path.GetTempPath(), "l1-host-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var timingObserver = new RecordingTimingObserver();
                var decisionObserver = new RecordingDecisionObserver();
                var options = new LocalTableHostOptions
                {
                    SaveDirectory = dir,
                    RoomId = "l1-test-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "l1-test-owner",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                    Environment = LocalHostEnvironment.CreateSeeded(20261206UL),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        ProfileId = LocalAiProfiles.ModelInference,
                        ModelVersion = "test-l1-v1",
                        FallbackProfileId = LocalAiProfiles.Basic,
                        AllowCheats = false,
                        Seed = 20261206UL,
                        ModelSession = new FirstLegalSlotSession("test-l1-v1"),
                        InferenceScheduler = new AiInferenceSchedulerOptions
                        {
                            MaxConcurrentWorkers = 1,
                            MaxSoftBudgetMs = 30.0,
                            MinRemainingMsForInference = 15L,
                            SubmitReserveMs = 20.0
                        }
                    },
                    AiDecisionObserver = decisionObserver,
                    AiTimingObserver = timingObserver
                };

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                LocalRoundSummary? summary = null;
                LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, cts.Token);
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        try
                        {
                            summary = await LocalTableHost.GetRoundSummaryAsync(dir, cts.Token);
                            if (summary.Finished)
                            {
                                break;
                            }
                        }
                        catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
                        {
                        }

                        await Task.Delay(15, cts.Token);
                    }

                    IReadOnlyList<LocalAiSeatBindingSnapshot> bindings = room.GetAiSeatBindings();
                    Assert.Equal(4, bindings.Count);
                    Assert.All(bindings, b =>
                    {
                        Assert.True(b.UsesModelInference);
                        Assert.False(b.IsDegradedFallback);
                        Assert.False(b.CheatsEnabled);
                        Assert.Equal(LocalAiProfiles.ModelInference, b.EffectiveStrategyId);
                    });
                }
                finally
                {
                    await room.DisposeAsync();
                }

                Assert.NotNull(summary);
                Assert.True(summary!.Finished);
                Assert.True(summary.WallConserved);
                Assert.Equal(136, summary.WallAssignedCount);
                Assert.Empty(summary.CheatUsage);
                long totalPoints = summary.FinalScores.Sum() + (summary.RemainingRiichiSticks * 1000L);
                Assert.Equal(100_000L, totalPoints);
                Assert.DoesNotContain("20261206", summary.RoundId, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(20261206UL.ToString("x", System.Globalization.CultureInfo.InvariantCulture), summary.RoundId, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("seeded-", summary.RoundId, StringComparison.OrdinalIgnoreCase);

                LocalHostEnvironment envA = LocalHostEnvironment.CreateSeeded(2026120609UL);
                LocalHostEnvironment envB = LocalHostEnvironment.CreateSeeded(2026120609UL);
                Assert.Null(envA.NewId);
                Assert.Null(envB.NewId);
                Assert.Equal(envA.NextInt!(10000), envB.NextInt!(10000));
                Assert.Equal(envA.NextDouble!(), envB.NextDouble!());

                LocalHostEnvironment envOneA = LocalHostEnvironment.CreateSeeded(1UL);
                LocalHostEnvironment envOneB = LocalHostEnvironment.CreateSeeded(1UL);
                Assert.Null(envOneA.NewId);
                Assert.Null(envOneB.NewId);
                Assert.Equal(envOneA.NextInt!(10000), envOneB.NextInt!(10000));
                string opaqueA = Guid.NewGuid().ToString("N");
                string opaqueB = Guid.NewGuid().ToString("N");
                Assert.NotEqual(opaqueA, opaqueB);

                LocalAiWindowTimingRecord[] timings = timingObserver.Snapshot();
                Assert.NotEmpty(timings);
                Assert.Contains(timings, t => t.PolicyKind == "model" && t.AuthoritativeAccepted);
                Assert.All(timings, t =>
                {
                    Assert.True(t.TableActorCaptureMs >= 0.0);
                    Assert.True(t.FrozenToSelectedCandidateMs >= 0.0);
                    Assert.True(t.TotalWindowWallMs >= 0.0);
                });
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task MissingModelSession_DegradesToBasicWithExplicitReasonAndNoCheats()
        {
            string dir = Path.Combine(Path.GetTempPath(), "l1-degrade-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var timingObserver = new RecordingTimingObserver();
                var decisionObserver = new RecordingDecisionObserver();
                var options = new LocalTableHostOptions
                {
                    SaveDirectory = dir,
                    RoomId = "l1-degrade-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "l1-degrade-owner",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                    Environment = LocalHostEnvironment.CreateSeeded(20261206UL),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        ProfileId = LocalAiProfiles.ModelInference,
                        ModelVersion = "mahjong-l1-bc-short-v1",
                        FallbackProfileId = LocalAiProfiles.Basic,
                        DegradedFallbackReason = "ONNX_HASH_MISMATCH",
                        AllowCheats = false,
                        Seed = 20261206UL,
                        ModelSession = null
                    },
                    AiDecisionObserver = decisionObserver,
                    AiTimingObserver = timingObserver
                };

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                LocalRoundSummary? summary = null;
                LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, cts.Token);
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        try
                        {
                            summary = await LocalTableHost.GetRoundSummaryAsync(dir, cts.Token);
                            if (summary.Finished)
                            {
                                break;
                            }
                        }
                        catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
                        {
                        }

                        await Task.Delay(15, cts.Token);
                    }

                    IReadOnlyList<LocalAiSeatBindingSnapshot> bindings = room.GetAiSeatBindings();
                    Assert.Equal(4, bindings.Count);
                    Assert.All(bindings, b =>
                    {
                        Assert.False(b.UsesModelInference);
                        Assert.True(b.IsDegradedFallback);
                        Assert.False(b.CheatsEnabled);
                        Assert.Equal(LocalAiProfiles.Basic, b.EffectiveStrategyId);
                        Assert.Equal("ONNX_HASH_MISMATCH", b.FallbackReason);
                    });
                    Assert.Null(room.GetAiInferenceMetrics());
                }
                finally
                {
                    await room.DisposeAsync();
                }

                Assert.NotNull(summary);
                Assert.True(summary!.Finished);
                Assert.True(summary.WallConserved);
                Assert.Equal(136, summary.WallAssignedCount);
                Assert.Equal(100_000L, summary.FinalScores.Sum() + (summary.RemainingRiichiSticks * 1000L));
                Assert.Contains(decisionObserver.Snapshot(), d => d.DecisionKind == "strategy-fallback" && d.ReasonCode == "ONNX_HASH_MISMATCH");
                Assert.All(timingObserver.Snapshot(), t => Assert.Equal("degraded_basic", t.PolicyKind));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        private sealed class BlockedOnFirstCallSession : IModelInferenceSession
        {
            private readonly ManualResetEventSlim _enteredFirstRun = new ManualResetEventSlim(false);
            private readonly ManualResetEventSlim _allowFirstExit = new ManualResetEventSlim(false);
            private int _calls;
            private int _terminations;

            public string ModelVersion => "test-blocked-v1";
            public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;
            public int TerminationsRequested => Volatile.Read(ref _terminations);
            public Task<ModelInferenceOutcome>? FirstRunTask { get; private set; }

            public bool WaitUntilBlocked(TimeSpan timeout) => _enteredFirstRun.Wait(timeout);
            public void ReleaseBlockedRun() => _allowFirstExit.Set();

            public IModelInferenceCancelHandle CreateCancelHandle() => new TrackedCancelHandle(this);

            public Task<ModelInferenceOutcome> RunAsync(
                AiEncodedBuffers buffers,
                IModelInferenceCancelHandle cancelHandle,
                CancellationToken cancellationToken)
            {
                int call = Interlocked.Increment(ref _calls);
                if (call == 1)
                {
                    Task<ModelInferenceOutcome> t = Task.Run(() =>
                    {
                        _enteredFirstRun.Set();
                        _allowFirstExit.Wait(TimeSpan.FromSeconds(15));
                        if (cancelHandle.IsTerminationRequested || cancellationToken.IsCancellationRequested)
                        {
                            return ModelInferenceOutcome.Cancelled("LATE_CANCELLED");
                        }

                        FillFirstLegal(buffers);
                        return ModelInferenceOutcome.FromLogits();
                    }, CancellationToken.None);
                    FirstRunTask = t;
                    return t;
                }

                FillFirstLegal(buffers);
                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            }

            private static void FillFirstLegal(AiEncodedBuffers buffers)
            {
                Array.Fill(buffers.OrdinaryLogits, -1000.0f);
                Array.Fill(buffers.CheatLogits, -1000.0f);
                for (int i = 0; i < buffers.LegalActionMask.Length; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                    }
                }
                buffers.Value[0] = 0.0f;
            }

            private sealed class TrackedCancelHandle : IModelInferenceCancelHandle
            {
                private readonly BlockedOnFirstCallSession _owner;
                private int _terminated;
                public TrackedCancelHandle(BlockedOnFirstCallSession owner) => _owner = owner;
                public bool IsTerminationRequested => Volatile.Read(ref _terminated) != 0;
                public void RequestTerminate()
                {
                    if (Interlocked.Exchange(ref _terminated, 1) == 0)
                    {
                        Interlocked.Increment(ref _owner._terminations);
                    }
                }
                public void Dispose() { }
            }
        }

        [Fact]
        public async Task BlockedInferenceSession_SoftTimeoutAndBoundedDispose_BlocksLateCommitAndOpensNextRoomCleanly()
        {
            string dir1 = Path.Combine(Path.GetTempPath(), "l1-blocked-r1-" + Guid.NewGuid().ToString("N"));
            string dir2 = Path.Combine(Path.GetTempPath(), "l1-blocked-r2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir1);
            Directory.CreateDirectory(dir2);
            try
            {
                var blockedSession = new BlockedOnFirstCallSession();
                var timingObserver = new RecordingTimingObserver();
                var options1 = new LocalTableHostOptions
                {
                    SaveDirectory = dir1,
                    RoomId = "l1-blocked-room-1",
                    RulesetVersion = 1,
                    OwnerInstanceId = "l1-blocked-owner-1",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                    Environment = LocalHostEnvironment.CreateSeeded(2026120701UL),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        ProfileId = LocalAiProfiles.ModelInference,
                        ModelVersion = "test-blocked-v1",
                        FallbackProfileId = LocalAiProfiles.Basic,
                        AllowCheats = false,
                        Seed = 2026120701UL,
                        ModelSession = blockedSession,
                        InferenceScheduler = new AiInferenceSchedulerOptions
                        {
                            MaxConcurrentWorkers = 1,
                            MaxSoftBudgetMs = 20.0,
                            MinRemainingMsForInference = 10L,
                            SubmitReserveMs = 20.0,
                            ShutdownWaitTimeoutMs = 150
                        }
                    },
                    AiTimingObserver = timingObserver
                };

                using var cts1 = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                LocalTableRoom room1 = await LocalTableHost.OpenRoomAsync(options1, cts1.Token);
                try
                {
                    Assert.True(blockedSession.WaitUntilBlocked(TimeSpan.FromSeconds(10)), "Expected blocked inference call #1.");
                    var spinDeadline = DateTime.UtcNow.AddSeconds(5);
                    while (!timingObserver.Snapshot().Any(t => t.IsSoftTimeout && t.IsFallback) && DateTime.UtcNow < spinDeadline)
                    {
                        await Task.Delay(20, cts1.Token);
                    }

                    Assert.Contains(timingObserver.Snapshot(), t => t.IsSoftTimeout && t.IsFallback && t.ReasonCode == "SOFT_TIMEOUT");
                }
                finally
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await room1.DisposeAsync();
                    sw.Stop();
                    Assert.True(sw.ElapsedMilliseconds < 1500, $"Bounded DisposeAsync exceeded budget: {sw.ElapsedMilliseconds} ms");
                }

                // Release blocked native-like call AFTER room1 DisposeAsync has already finished.
                blockedSession.ReleaseBlockedRun();
                Assert.NotNull(blockedSession.FirstRunTask);
                ModelInferenceOutcome lateOutcome = await blockedSession.FirstRunTask!;
                Assert.True(blockedSession.TerminationsRequested >= 1);
                Assert.Equal(ModelInferenceStatus.Cancelled, lateOutcome.Status);

                // Ensure no late model submission appeared on the closed room timing log.
                LocalAiWindowTimingRecord[] r1Timings = timingObserver.Snapshot();
                Assert.DoesNotContain(r1Timings, t => t.PolicyKind == "model" && t.AuthoritativeAccepted);

                // Reopen a fresh round cleanly.
                var r2Timing = new RecordingTimingObserver();
                var options2 = new LocalTableHostOptions
                {
                    SaveDirectory = dir2,
                    RoomId = "l1-blocked-room-2",
                    RulesetVersion = 1,
                    OwnerInstanceId = "l1-blocked-owner-2",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                    Environment = LocalHostEnvironment.CreateSeeded(2026120702UL),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        ProfileId = LocalAiProfiles.ModelInference,
                        ModelVersion = "test-l1-v1",
                        FallbackProfileId = LocalAiProfiles.Basic,
                        AllowCheats = false,
                        Seed = 2026120702UL,
                        ModelSession = new FirstLegalSlotSession("test-l1-v1"),
                        InferenceScheduler = new AiInferenceSchedulerOptions
                        {
                            MaxConcurrentWorkers = 1,
                            MaxSoftBudgetMs = 30.0,
                            MinRemainingMsForInference = 15L,
                            SubmitReserveMs = 20.0
                        }
                    },
                    AiTimingObserver = r2Timing
                };

                using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                LocalRoundSummary? summary2 = null;
                LocalTableRoom room2 = await LocalTableHost.OpenRoomAsync(options2, cts2.Token);
                try
                {
                    while (!cts2.IsCancellationRequested)
                    {
                        try
                        {
                            summary2 = await LocalTableHost.GetRoundSummaryAsync(dir2, cts2.Token);
                            if (summary2.Finished) break;
                        }
                        catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable) { }
                        await Task.Delay(15, cts2.Token);
                    }
                }
                finally
                {
                    await room2.DisposeAsync();
                }

                Assert.NotNull(summary2);
                Assert.True(summary2!.Finished);
                Assert.True(summary2.WallConserved);
                Assert.Equal(136, summary2.WallAssignedCount);
                Assert.Equal(100_000L, summary2.FinalScores.Sum() + (summary2.RemainingRiichiSticks * 1000L));
            }
            finally
            {
                try { Directory.Delete(dir1, recursive: true); } catch { }
                try { Directory.Delete(dir2, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TimingObserver_RecordsEffectiveDeadlineMillisAndMonotonicMarginsConsistency()
        {
            string dir = Path.Combine(Path.GetTempPath(), "l1-deadline-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var timingObserver = new RecordingTimingObserver();
                var options = new LocalTableHostOptions
                {
                    SaveDirectory = dir,
                    RoomId = "l1-deadline-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "l1-deadline-owner",
                    LeaseDuration = TimeSpan.FromMinutes(2),
                    AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                    Environment = LocalHostEnvironment.CreateSeeded(2026120703UL),
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                    Ai = new LocalAiOptions
                    {
                        ProfileId = LocalAiProfiles.ModelInference,
                        ModelVersion = "test-l1-v1",
                        FallbackProfileId = LocalAiProfiles.Basic,
                        AllowCheats = false,
                        Seed = 2026120703UL,
                        ModelSession = new FirstLegalSlotSession("test-l1-v1"),
                        InferenceScheduler = new AiInferenceSchedulerOptions
                        {
                            MaxConcurrentWorkers = 1,
                            MaxSoftBudgetMs = 30.0,
                            MinRemainingMsForInference = 15L,
                            SubmitReserveMs = 20.0
                        }
                    },
                    AiTimingObserver = timingObserver
                };

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                LocalRoundSummary? summary = null;
                LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, cts.Token);
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        try
                        {
                            summary = await LocalTableHost.GetRoundSummaryAsync(dir, cts.Token);
                            if (summary.Finished) break;
                        }
                        catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable) { }
                        await Task.Delay(15, cts.Token);
                    }
                }
                finally
                {
                    await room.DisposeAsync();
                }

                Assert.NotNull(summary);
                Assert.True(summary!.Finished);
                LocalAiWindowTimingRecord[] timings = timingObserver.Snapshot();
                Assert.NotEmpty(timings);
                Assert.All(timings, t =>
                {
                    Assert.Equal(t.SubmitStartClockMs.HasValue, t.SubmittedToActor);
                    if (t.HasEffectiveDeadline)
                    {
                        Assert.True(t.EffectiveDeadlineMillis.HasValue);
                        if (t.AuthoritativeAccepted)
                        {
                            Assert.True(t.SubmittedToActor);
                            Assert.True(t.SubmitStartClockMs.HasValue);
                            Assert.True(t.SubmitCompleteClockMs.HasValue);
                            Assert.Equal(t.EffectiveDeadlineMillis!.Value - t.SubmitStartClockMs!.Value, t.CommitDeadlineMarginMs!.Value);
                            Assert.Equal(t.EffectiveDeadlineMillis.Value - t.SubmitCompleteClockMs!.Value, t.AcceptDeadlineMarginMs!.Value);
                            Assert.True(t.SubmitCompleteClockMs.Value >= t.SubmitStartClockMs.Value);
                            Assert.True(t.AcceptDeadlineMarginMs.Value <= t.CommitDeadlineMarginMs.Value);
                        }
                    }
                    else
                    {
                        Assert.False(t.EffectiveDeadlineMillis.HasValue);
                        Assert.False(t.CommitDeadlineMarginMs.HasValue);
                        Assert.False(t.AcceptDeadlineMarginMs.HasValue);
                    }
                });
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}
