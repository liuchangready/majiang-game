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
    }
}
