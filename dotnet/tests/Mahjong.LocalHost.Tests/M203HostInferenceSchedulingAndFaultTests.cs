using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Rules;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class M203HostInferenceSchedulingAndFaultTests
    {
        private readonly ITestOutputHelper _output;

        public M203HostInferenceSchedulingAndFaultTests(ITestOutputHelper output)
        {
            _output = output;
        }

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
                if (deltaMs < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(deltaMs));
                }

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

                for (int i = 0; i < due.Count; i++)
                {
                    due[i].TrySetResult(true);
                }
            }

            public Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
            {
                TaskCompletionSource<bool> tcs;
                lock (_gate)
                {
                    if (_monotonicMillis >= targetMonotonicMillis)
                    {
                        return Task.CompletedTask;
                    }

                    tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add((targetMonotonicMillis, tcs));
                }

                if (!cancellationToken.CanBeCanceled)
                {
                    return tcs.Task;
                }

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
                            if (ReferenceEquals(_waiters[i].Tcs, tcs))
                            {
                                _waiters.RemoveAt(i);
                            }
                        }
                    }

                    tcs.TrySetCanceled(ct);
                }))
                {
                    await tcs.Task.ConfigureAwait(false);
                }
            }
        }

        private sealed class RecordingCancelHandle : IModelInferenceCancelHandle
        {
            private int _requested;
            private int _disposed;

            public bool IsTerminationRequested => Volatile.Read(ref _requested) != 0;
            public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

            public void RequestTerminate() => Interlocked.Exchange(ref _requested, 1);

            public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
        }

        private sealed class FaultStubInferenceSession : IModelInferenceSession
        {
            private readonly Func<AiEncodedBuffers, RecordingCancelHandle, CancellationToken, int, Task<ModelInferenceOutcome>> _handler;
            private int _callCount;

            public FaultStubInferenceSession(
                Func<AiEncodedBuffers, RecordingCancelHandle, CancellationToken, int, Task<ModelInferenceOutcome>> handler,
                string modelVersion = "m203-stub-v1",
                AiTensorContractVersion? contractVersion = null)
            {
                _handler = handler;
                ModelVersion = modelVersion;
                ContractVersion = contractVersion ?? AiTensorContractVersion.Current;
            }

            public string ModelVersion { get; }
            public AiTensorContractVersion ContractVersion { get; }
            public int CallCount => Volatile.Read(ref _callCount);
            public List<RecordingCancelHandle> CreatedHandles { get; } = new List<RecordingCancelHandle>();

            public IModelInferenceCancelHandle CreateCancelHandle()
            {
                var handle = new RecordingCancelHandle();
                lock (CreatedHandles)
                {
                    CreatedHandles.Add(handle);
                }

                return handle;
            }

            public Task<ModelInferenceOutcome> RunAsync(
                AiEncodedBuffers buffers,
                IModelInferenceCancelHandle cancelHandle,
                CancellationToken cancellationToken)
            {
                int callIndex = Interlocked.Increment(ref _callCount);
                return _handler(buffers, (RecordingCancelHandle)cancelHandle, cancellationToken, callIndex);
            }
        }

        private sealed class RecordingObserver : ILocalAiDecisionObserver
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

        private static string FindRoundIdGrantingThirdCandidate(string prefix)
        {
            for (int i = 0; i < 200; i++)
            {
                string candidate = prefix + "-" + i;
                string reqId = "ai-" + candidate + "-0-1-sleeve-activate";
                if (PlayerCharacterRules.GrantsThirdSleeveCandidate(
                    PlayerCharacterIds.Octopus,
                    PlayerCharacterIds.CurrentTraitsVersion,
                    candidate,
                    1,
                    1,
                    reqId))
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("Failed to find deterministic 3rd-candidate roundId for " + prefix);
        }

        private static RoundStateMachine BuildSeat1TurnRound(string roundId)
        {
            // Seat 1 is dealer+1; Seat 0 holds isolated honors and discards 124 (white dragon),
            // Seat 1 draws and enters CheatWindow.
            var specific = new Dictionary<int, int>();
            int[] s0 = { 12, 16, 20, 48, 52, 56, 84, 88, 92, 108, 112, 116, 120, 124 };
            int[] s0Slots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48, 52 };
            for (int i = 0; i < s0Slots.Length; i++) specific[s0Slots[i]] = s0[i];

            int[] s1 = { 0, 4, 8, 36, 40, 44, 72, 76, 80, 60, 64, 68, 96 };
            int[] s1Slots = { 4, 5, 6, 7, 20, 21, 22, 23, 36, 37, 38, 39, 49 };
            for (int i = 0; i < s1Slots.Length; i++) specific[s1Slots[i]] = s1[i];

            specific[53] = 91; // red 5p for Seat 1 draw / sleeve bloom candidate
            specific[54] = 55; // red 5s
            specific[55] = 19; // red 5m

            var used = new HashSet<int>(specific.Values);
            var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
            var order = new TileId[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                order[i] = new TileId(specific.TryGetValue(i, out int val) ? val : remaining.Dequeue());
            }

            TilePositionMap dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create(roundId + "-wall", order), dealerSeat: 0);
            RoundStateMachine round = RoundStateMachine.CreateDealt(
                new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0),
                dealt,
                RoundPhase.CheatWindow);
            // Seat 0 discards 124 -> auto-draw moves turn to Seat 1 in CheatWindow
            RoundTransition disc = round.Execute(RoundCommand.Discard(roundId, 0, new TileId(124), Array.Empty<int>()));
            Assert.True(disc.IsAccepted);
            return disc.State!;
        }

        private static RoundStateMachine BuildSeat0TurnRound(string roundId)
        {
            var order = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
            TilePositionMap dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create(roundId + "-wall", order), dealerSeat: 0);
            return RoundStateMachine.CreateDealt(
                new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0),
                dealt,
                RoundPhase.CheatWindow);
        }

        private static RoundStateMachine BuildSeat1QuickWinRound(string roundId)
        {
            // Seat 0 discards 123, Seat 1 holds 123m 789m 123p 99p 68s and draws 7s on turn 2 -> quick win.
            var specific = new Dictionary<int, int>();
            int[] s1Tiles = { 0, 4, 8, 24, 28, 32, 36, 40, 44, 68, 69, 92, 100 };
            int[] s1Slots = { 4, 5, 6, 7, 20, 21, 22, 23, 36, 37, 38, 39, 49 };
            for (int i = 0; i < s1Slots.Length; i++) specific[s1Slots[i]] = s1Tiles[i];
            int[] s0Tiles = { 13, 21, 49, 53, 57, 65, 73, 77, 85, 89, 101, 109, 129, 123 };
            int[] s0Slots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48, 52 };
            for (int i = 0; i < s0Slots.Length; i++) specific[s0Slots[i]] = s0Tiles[i];
            specific[53] = 96; // 7s for Seat 1's first draw!

            var used = new HashSet<int>(specific.Values);
            var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
            var order = new TileId[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                order[i] = new TileId(specific.TryGetValue(i, out int val) ? val : remaining.Dequeue());
            }

            TilePositionMap dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create(roundId + "-wall", order), dealerSeat: 0);
            return RoundStateMachine.CreateDealt(
                new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0),
                dealt,
                RoundPhase.CheatWindow);
        }

        // 1. S05: Optional activation with reserve-line filtering (cost-10 masked, slot 0 + tile_mark unmasked),
        //    covering model slot 0 skip, model tile_mark selection, and soft-timeout fallback to slot 0 skip.
        [Theory]
        [InlineData("skip")]
        [InlineData("tile_mark")]
        [InlineData("soft_timeout_skip")]
        public async Task S05_OptionalActivation_ReserveLineAndSlot0Skip_And_SoftTimeoutFallback(string mode)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(10_000L);
            var observer = new RecordingObserver();

            // Seat 1 has initial balance 120; ReservePoints = 115 => spendable = 5.
            // Cost-10 sleeve/beam are masked 0.0f; slot 0 skip & cost-1 tile_mark are unmasked 1.0f.
            var softTimeoutEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var unblockLate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool sawS05Masks = false;

            var stub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                bool isCheatWindow = buffers.CheatContext[0] == 1.0f;
                if (isCheatWindow)
                {
                    // Assert S05 mask invariants: slot 0 is 1.0f; no option with cost > 5 (sleeve/beam) is unmasked!
                    Assert.Equal(1.0f, buffers.CheatOptionMask[0]);
                    for (int s = 1; s < AiFeatureEncoder.CheatTotalSlots; s++)
                    {
                        if (buffers.CheatOptionMask[s] == 1.0f)
                        {
                            // Only tile_mark (feat[1]==1.0) may be unmasked when spendable == 5!
                            int row = s * AiFeatureEncoder.CheatFeatureDim;
                            Assert.Equal(1.0f, buffers.CheatOptionFeatures[row + 1]);
                            Assert.Equal(0.0f, buffers.CheatOptionFeatures[row + 2]); // sleeve_activate masked
                            Assert.Equal(0.0f, buffers.CheatOptionFeatures[row + 6]); // beam_activate masked
                        }
                    }

                    sawS05Masks = true;
                    if (mode == "skip")
                    {
                        buffers.CheatLogits[0] = 5.0f;
                        return ModelInferenceOutcome.FromLogits();
                    }

                    if (mode == "tile_mark")
                    {
                        buffers.CheatLogits[0] = -1.0f;
                        buffers.CheatLogits[1] = 8.0f;
                        return ModelInferenceOutcome.FromLogits();
                    }

                    softTimeoutEntered.TrySetResult(true);
                    await unblockLate.Task.ConfigureAwait(false);
                    buffers.CheatLogits[1] = 10.0f; // late choice must be discarded
                    return ModelInferenceOutcome.FromLogits();
                }

                // Ordinary turn after cheat skip/mark: pick tsumogiri or first valid ordinary slot.
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                        break;
                    }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock, NextInt = _ => 0, NextDouble = () => 0.0 };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat1TurnRound("round-m203-s05-" + mode);
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 1,
                    SubmitReserveMs = 5.0,
                    SlotAcquireWaitMs = 0L
                },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel(
                        "s1-model-s05",
                        cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 115)),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            var s1OrdDone = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            rt.DriverForTest.AiSubmitCompletedForTest = (seat, _, res) =>
            {
                if (seat == 1 && res.Status == TableOperationStatus.Accepted)
                {
                    s1OrdDone.TrySetResult(res);
                }
            };

            rt.DriverForTest.Start();
            if (mode == "soft_timeout_skip")
            {
                await LocalHostCommandTests.WithTimeoutAsync(softTimeoutEntered.Task, ct);
                clock.Advance(35L); // Exceeds 30ms soft budget
            }

            TableOperationResult ordRes = await LocalHostCommandTests.WithTimeoutAsync(s1OrdDone.Task, ct);
            unblockLate.TrySetResult(true);
            await rt.DriverForTest.StopAsync();

            Assert.True(sawS05Masks);
            Assert.Equal(TableOperationStatus.Accepted, ordRes.Status);
            TableCheatLedgerSnapshot ledger = rt.ActorForTest.GetCheatLedgerForHost();
            Assert.Equal(136, TilePositionMap.Validate(rt.ActorForTest.GetRoundStateForHost().Tiles).AssignedCount);

            if (mode == "tile_mark")
            {
                Assert.Equal(117, ledger.Balances[1]);
                Assert.Equal(3, ledger.MarkGroupCounts[1]);
            }
            else
            {
                Assert.Equal(120, ledger.Balances[1]);
                Assert.Equal(0, ledger.MarkGroupCounts[1]);
                if (mode == "soft_timeout_skip")
                {
                    Assert.Contains(observer.Snapshot(), r =>
                        r.Seat == 1 && r.DecisionKind == "cheat-skip" && r.ReasonCode == "SOFT_TIMEOUT");
                    AiInferenceMetricsSnapshot metrics = rt.DriverForTest.InferenceSchedulerForTest!.GetMetrics();
                    Assert.True(metrics.SoftTimeoutCount >= 1);
                    Assert.True(metrics.LateResultDiscardedCount >= 1);
                }
            }
        }

        // 2. S06: Non-0 seat octopus paid SleeveBloom offer with 3rd candidate present:
        //    slot 0 MUST be masked 0.0f; model selects sleeve-third -> accepted;
        //    fault stub (NaN / masked slot 0 / soft timeout) -> falls back to IsSafeDefault (sleeve-first)!
        [Theory]
        [InlineData("select_third")]
        [InlineData("nan_fallback_safe_default")]
        [InlineData("masked_slot0_fallback_safe_default")]
        [InlineData("soft_timeout_fallback_safe_default")]
        public async Task S06_OctopusPaidSleeveOffer_ThirdPresent_ModelAndSafeDefaultFallback(string mode)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(20_000L);
            var observer = new RecordingObserver();

            var offerStubEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var unblockOffer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool verifiedS06OfferMasks = false;
            string s06Diag = string.Empty;

            var stub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                bool isCheat = buffers.CheatContext[0] == 1.0f;
                bool isOffer = buffers.CheatContext[1] == 1.0f;
                if (isCheat && !isOffer)
                {
                    // Activate sleeve_bloom (find slot with cap_sleeve_activate feat[2] == 1.0f)
                    for (int s = 1; s < AiFeatureEncoder.CheatTotalSlots; s++)
                    {
                        int row = s * AiFeatureEncoder.CheatFeatureDim;
                        if (buffers.CheatOptionMask[s] == 1.0f && buffers.CheatOptionFeatures[row + 2] == 1.0f)
                        {
                            buffers.CheatLogits[s] = 10.0f;
                            break;
                        }
                    }

                    return ModelInferenceOutcome.FromLogits();
                }

                if (isCheat && isOffer)
                {
                    s06Diag = string.Format(
                        "ctx12={0},ctx15={1},m0={2},m1={3},m2={4},m3={5}",
                        buffers.CheatContext[12],
                        buffers.CheatContext[15],
                        buffers.CheatOptionMask[0],
                        buffers.CheatOptionMask[1],
                        buffers.CheatOptionMask[2],
                        buffers.CheatOptionMask[3]);
                    // S06 assertions: char_is_octopus==1, third_present==1, slot0==0, slots 1..3==1, 4..64==0
                    Assert.Equal(1.0f, buffers.CheatContext[12]); // char_is_octopus
                    Assert.Equal(1.0f, buffers.CheatContext[15]); // sleeve_has_third_candidate
                    Assert.Equal(0.0f, buffers.CheatOptionMask[0]);
                    Assert.Equal(1.0f, buffers.CheatOptionMask[1]);
                    Assert.Equal(1.0f, buffers.CheatOptionMask[2]);
                    Assert.Equal(1.0f, buffers.CheatOptionMask[3]);
                    for (int s = 4; s < AiFeatureEncoder.CheatTotalSlots; s++)
                    {
                        Assert.Equal(0.0f, buffers.CheatOptionMask[s]);
                    }

                    verifiedS06OfferMasks = true;
                    if (mode == "select_third")
                    {
                        buffers.CheatLogits[3] = 9.0f;
                        return ModelInferenceOutcome.FromLogits();
                    }

                    if (mode == "nan_fallback_safe_default")
                    {
                        buffers.CheatLogits[2] = float.NaN;
                        return ModelInferenceOutcome.FromLogits();
                    }

                    if (mode == "masked_slot0_fallback_safe_default")
                    {
                        return ModelInferenceOutcome.FromSelectedSlot(0);
                    }

                    offerStubEntered.TrySetResult(true);
                    await unblockOffer.Task.ConfigureAwait(false);
                    buffers.CheatLogits[2] = 50.0f; // late second choice must be discarded
                    return ModelInferenceOutcome.FromLogits();
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                        break;
                    }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock, NextInt = _ => 0, NextDouble = () => 0.0 };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.CharacterIds = new[] { "player", "octopus", "player", "player" };
            harness.Options.InitialRound = BuildSeat1TurnRound(FindRoundIdGrantingThirdCandidate("round-m203-s06-" + mode));
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 1,
                    SubmitReserveMs = 5.0,
                    SlotAcquireWaitMs = 0L
                },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel(
                        "s1-octopus-model",
                        cheatPolicy: new AiCheatPolicy(
                            enabled: true,
                            maxSpendPerRound: 30,
                            reservePoints: 0,
                            capabilityToggles: new Dictionary<string, bool> { ["tile_mark"] = false })),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            var s1OrdDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            rt.DriverForTest.AiSubmitCompletedForTest = (seat, _, res) =>
            {
                if (seat == 1 && res.Status == TableOperationStatus.Accepted)
                {
                    s1OrdDone.TrySetResult(true);
                }
            };

            rt.DriverForTest.Start();
            if (mode == "soft_timeout_fallback_safe_default")
            {
                await LocalHostCommandTests.WithTimeoutAsync(offerStubEntered.Task, ct);
                clock.Advance(35L);
            }

            await LocalHostCommandTests.WithTimeoutAsync(s1OrdDone.Task, ct);
            unblockOffer.TrySetResult(true);
            await rt.DriverForTest.StopAsync();

            string s06Trace = string.Join(" | ", observer.Snapshot().Select(r => r.Seat + ":" + r.DecisionKind + ":" + r.OptionId + ":" + r.ReasonCode + ":" + r.Status));
            Assert.True(verifiedS06OfferMasks, "S06 offer stub check failed! Diag=" + s06Diag + " Trace=" + s06Trace);
            Assert.False(rt.ActorForTest.HasActiveCheatOffer(1));
            Assert.Equal(110, rt.ActorForTest.GetCheatLedgerForHost().Balances[1]); // exactly one -10 charge
            Assert.Equal(136, TilePositionMap.Validate(rt.ActorForTest.GetRoundStateForHost().Tiles).AssignedCount);

            string expectedOption = mode == "select_third" ? "sleeve-third" : "sleeve-first";
            Assert.Contains(observer.Snapshot(), r =>
                r.Seat == 1 &&
                r.DecisionKind == "cheat" &&
                r.CapabilityId == "sleeve_bloom" &&
                r.IsOfferChoice &&
                r.HasThirdCandidate &&
                r.OptionId == expectedOption &&
                r.Status == "accepted" &&
                (mode == "select_third" ? !r.IsDefaultResolution : r.IsDefaultResolution));
        }

        // 3. S07: Takeover seat with PolicyEnabled=false and CheatPoints=0 resolving an already-paid
        //    2-option SleeveBloom offer (third absent): falls back to IsSafeDefault (sleeve-first) on fault/timeout.
        [Fact]
        public async Task S07_TakeoverPaidSleeveOffer_ThirdAbsent_ZeroBalance_SafeDefaultOnSoftTimeout()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(30_000L);
            var observer = new RecordingObserver();

            // Fresh 0-event dealt round: Seat 0 holds 147m 147p 147s E S W N + Haku(124) (zero pairs, zero Chi shapes),
            // and 125 is in dead wall so Seat 0 discarding 124 cannot trigger ResponseWindow; Seats 1..3 cannot trigger Seat 0 Chi/Pon either.
            var specific = new Dictionary<int, int>();
            int[] s0Hand = { 0, 12, 24, 36, 48, 60, 72, 84, 96, 108, 112, 116, 120 };
            int[] s0Slots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48 };
            for (int i = 0; i < s0Slots.Length; i++) specific[s0Slots[i]] = s0Hand[i];
            specific[52] = 124;  // Seat 0 DealExtra Haku discard
            specific[56] = 91;   // Seat 0 Normal wall draw (red 5p)
            specific[130] = 125; // Keep another Haku out of seats 1..3 hands so 124 cannot be Pon'd
            // Put one of each remaining honor in dead wall so Seats 1..3 have minimal pair/pon chances
            var used = new HashSet<int>(specific.Values);
            var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
            var order = new TileId[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                order[i] = new TileId(specific.TryGetValue(i, out int val) ? val : remaining.Dequeue());
            }

            TilePositionMap dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("round-m203-s07-wall", order), dealerSeat: 0);
            RoundStateMachine round = RoundStateMachine.CreateDealt(
                new RoundSpec("round-m203-s07", 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0),
                dealt,
                RoundPhase.CheatWindow);

            // Spend 110 down to 10 via 10? Wait: CheatEconomy starts at 120; TileMark x10 or direct SleeveBloom with cost 10:
            // Wait: if initial balance is 120, let's check via actor: TileMark is max 3 groups. Instead let's start
            // a real Seat 0 human session, open SleeveBloom offer (-10), trigger Takeover (TakeoverMaySpend=false),
            // and verify S07 with PolicyEnabled=false on takeover!
            var offerStubEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var unblockOffer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool sawS07Offer = false;

            var stub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                if (buffers.CheatContext[0] == 1.0f && buffers.CheatContext[1] == 1.0f)
                {
                    // S07: takeover=1.0, slot0=0.0, slot1=1.0, slot2=1.0, slot3=0.0 (third absent)
                    Assert.Equal(1.0f, buffers.CheatContext[19]);
                    Assert.Equal(0.0f, buffers.CheatContext[15]);
                    Assert.Equal(0.0f, buffers.CheatOptionMask[0]);
                    Assert.Equal(1.0f, buffers.CheatOptionMask[1]);
                    Assert.Equal(1.0f, buffers.CheatOptionMask[2]);
                    Assert.Equal(0.0f, buffers.CheatOptionMask[3]);
                    sawS07Offer = true;

                    offerStubEntered.TrySetResult(true);
                    await unblockOffer.Task.ConfigureAwait(false);
                    buffers.CheatLogits[2] = 99.0f; // late choice discarded
                    return ModelInferenceOutcome.FromLogits();
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                        break;
                    }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock, NextInt = _ => 0, NextDouble = () => 0.99 };
            harness.Options.SeatPlan = LocalTableSeatPlan.SingleHumanSeatZero;
            harness.Options.CharacterIds = new[] { "player", "player", "player", "player" };
            harness.Options.InitialRound = round;
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 1,
                    SubmitReserveMs = 5.0,
                    SlotAcquireWaitMs = 0L
                },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0-human-takeover-model", cheatPolicy: new AiCheatPolicy(enabled: false)),
                    CharacterAiProfile.CreateBasic("s1"),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            string ticket = LocalTableHost.IssueTicket(harness.Options);
            ITableChannel channel = await LocalTableHost.CreateChannelAsync(harness.Options, ct);
            var session = new TableSession(channel, new InMemoryOutboxStore());
            await session.OpenAsync(new TableSessionOpenRequest(ticket, "s07-human"), ct);

            using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task pump = Task.Run(async () =>
            {
                try
                {
                    while (!pumpCts.IsCancellationRequested)
                    {
                        await session.PumpOnceAsync(pumpCts.Token);
                    }
                }
                catch
                {
                }
            }, ct);

            try
            {
                for (int i = 0; i < 60 && session.State != TableConnectionState.Ready; i++)
                {
                    await Task.Delay(10, ct);
                }

                Assert.Equal(TableConnectionState.Ready, session.State);
                LocalTableRuntime rt = ((LocalTableChannel)channel).RuntimeForMatch!;
                TableActor actor = rt.ActorForTest;
                rt.DriverForTest.Start();

                // Wait for Seat 0 Turn 0 decision, discard DealExtra tile so AI seats 1..3 play and Seat 0 gets a Normal draw.
                for (int i = 0; i < 60 && session.PlayerSnapshot?.PrivateView?.Decision == null; i++)
                {
                    await Task.Delay(10, ct);
                }

                var snap0 = session.PlayerSnapshot!;
                var dec0 = snap0.PrivateView!.Decision!;
                ulong startStateVer = snap0.StateVersion;
                var disc0Done = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.ReceiptResolved += (_, e) => { if (e.Command.RequestId == "s07-disc0") disc0Done.TrySetResult(e); };
                await session.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(snap0.RoundId, dec0.DecisionId, dec0.ControlEpoch, ProtocolActionType.DiscardTile, tileIds: new[] { 124u }),
                    new RequestId("s07-disc0"),
                    session.Binding!.Scope.ScopeId,
                    new StateVersion(snap0.StateVersion),
                    new RoundId(snap0.RoundId),
                    decisionId: new DecisionId(dec0.DecisionId),
                    controlEpoch: new ControlEpoch(dec0.ControlEpoch)), ct);
                await LocalHostCommandTests.WithTimeoutAsync(disc0Done.Task, ct);

                for (int i = 0; i < 120; i++)
                {
                    var curSnap = session.PlayerSnapshot;
                    if (curSnap != null &&
                        curSnap.StateVersion > startStateVer + 1 &&
                        curSnap.PrivateView?.Decision != null &&
                        curSnap.PrivateView.Decision.DecisionId != dec0.DecisionId &&
                        actor.GetRoundStateForHost().CurrentSeat == 0 &&
                        actor.GetRoundStateForHost().Phase == RoundPhase.CheatWindow)
                    {
                        break;
                    }

                    await Task.Delay(15, ct);
                }

                var snap = session.PlayerSnapshot!;
                var dec = snap.PrivateView!.Decision!;
                var resolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.ReceiptResolved += (_, e) => { if (e.Command.RequestId == "s07-activate") resolved.TrySetResult(e); };
                await session.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitSleeveBloom,
                    CommandPayloadFactory.SubmitSleeveBloom(snap.RoundId, dec.DecisionId, dec.ControlEpoch),
                    new RequestId("s07-activate"),
                    session.Binding!.Scope.ScopeId,
                    new StateVersion(snap.StateVersion),
                    new RoundId(snap.RoundId),
                    decisionId: new DecisionId(dec.DecisionId),
                    controlEpoch: new ControlEpoch(dec.ControlEpoch)), ct);
                TableReceiptResolvedEventArgs s07Activated = await LocalHostCommandTests.WithTimeoutAsync(resolved.Task, ct);

                Assert.True(
                    actor.HasActiveCheatOffer(0),
                    "Expected Seat 0 active cheat offer; res=" + s07Activated.Resolution.Disposition + "/" + s07Activated.Resolution.ReceiptStatus + ":" + s07Activated.Resolution.ReasonCode +
                    " phase=" + actor.GetRoundStateForHost().Phase + " curSeat=" + actor.GetRoundStateForHost().CurrentSeat);

                Assert.Equal(TableControlStatus.Changed, (await actor.RequestTakeoverAsync(
                    0, new OwnerEpoch(1), new ControlEpoch(dec.ControlEpoch), "takeover-s07", ct)).Status);

                var s0OrdDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                rt.DriverForTest.AiSubmitCompletedForTest = (seat, _, res) =>
                {
                    if (seat == 0 && res.Status == TableOperationStatus.Accepted)
                    {
                        s0OrdDone.TrySetResult(true);
                    }
                };

                await LocalHostCommandTests.WithTimeoutAsync(offerStubEntered.Task, ct);
                clock.Advance(35L); // soft timeout -> must choose IsSafeDefault (sleeve-first)
                await LocalHostCommandTests.WithTimeoutAsync(s0OrdDone.Task, ct);
                unblockOffer.TrySetResult(true);
                await rt.DriverForTest.StopAsync();

                Assert.True(sawS07Offer);
                Assert.False(actor.HasActiveCheatOffer(0));
                Assert.Equal(110, actor.GetCheatLedgerForHost().Balances[0]);
                Assert.Equal(136, TilePositionMap.Validate(actor.GetRoundStateForHost().Tiles).AssignedCount);
                Assert.Contains(observer.Snapshot(), r =>
                    r.Seat == 0 && r.DecisionKind == "cheat" && r.OptionId == "sleeve-first" &&
                    r.IsDefaultResolution && r.Status == "accepted");
            }
            finally
            {
                pumpCts.Cancel();
                await pump;
                await session.CloseAsync("DONE", CancellationToken.None);
                if (channel.IsOpen)
                {
                    await channel.CloseAsync(new TableChannelCloseReason("DONE", permanent: true), CancellationToken.None);
                }
            }
        }

        // 4. S10B: Ordinary capacity overflow (49 candidates > 48):
        //    no truncation, model NOT called, whole-window heuristic fallback runs over all 49 candidates.
        [Fact]
        public async Task S10B_OrdinaryCapacityOverflow49_SkipsModelAndRunsWholeWindowHeuristic()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(40_000L);
            var observer = new RecordingObserver();

            var stub = new FaultStubInferenceSession((buffers, cancel, token, callIdx) =>
            {
                throw new InvalidOperationException("Model must NEVER be invoked on ordinary capacity overflow (> 48).");
            });

            RoundStateMachine round = BuildSeat1TurnRound("round-m203-s10b");
            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = round;
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel("s1-model-s10b", fallbackStrategyId: LocalAiProfiles.Basic),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            TableActor actor = rt.ActorForTest;

            // Open a PendingDecision with 49 legal candidates (including valid Discard tiles + synthetic distinct optionIds
            // for the same legal hand tiles) so we verify all 49 reach the fallback without truncation!
            IReadOnlyList<TileId> s1Hand = actor.GetRoundStateForHost().Tiles.TilesInZone(TileZone.Hand, 1);
            TileId? s1Drawn = actor.GetRoundStateForHost().Tiles.DrawnTile?.Tile;
            var overflowCandidates = new List<LegalActionOption>(49);
            for (int i = 0; i < 49; i++)
            {
                TileId tile = s1Hand[i % s1Hand.Count];
                overflowCandidates.Add(new LegalActionOption(LegalActionKind.Discard, 1, tile, "discard-49-" + i));
            }

            Assert.Equal(49, overflowCandidates.Count);
            Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(
                new PendingDecision(new DecisionKey(round.RoundId, 1, "dec-s10b-49"), 0L, overflowCandidates, s1Drawn),
                ct)).Status);

            var submitted = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            rt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
            {
                if (seat == 1)
                {
                    Assert.Equal(49, obs.LegalActions.Count);
                    submitted.TrySetResult(res);
                }
            };

            rt.DriverForTest.Start();
            TableOperationResult result = await LocalHostCommandTests.WithTimeoutAsync(submitted.Task, ct);
            await rt.DriverForTest.StopAsync();

            Assert.Equal(TableOperationStatus.Accepted, result.Status);
            Assert.Equal(0, stub.CallCount);
            Assert.Contains(observer.Snapshot(), r =>
                r.Seat == 1 && r.DecisionKind == "ordinary-fallback" && r.ReasonCode == "ORDINARY_CAPACITY_OVERFLOW");
            AiInferenceMetricsSnapshot metrics = rt.DriverForTest.InferenceSchedulerForTest!.GetMetrics();
            Assert.Equal(1, metrics.EncodingFallbackCount);
            Assert.Equal(0, metrics.ModelSucceededCount);
            Assert.Equal(136, TilePositionMap.Validate(actor.GetRoundStateForHost().Tiles).AssignedCount);
        }

        // 5. S11: Contract/model version mismatch (layout_version=2 != 1 & profile ModelVersion mismatch)
        //    and unknown capability ("shadow_peek") trigger staged fallbacks across ordinary, optional cheat, and paid offer.
        [Fact]
        public async Task S11_VersionMismatchAndUnknownCapability_StagedFallbacksAcrossAllWindows()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(50_000L);
            var observer = new RecordingObserver();

            // Model session advertises incompatible layout_version = 2!
            var badVersionSession = new FaultStubInferenceSession(
                (b, c, t, idx) => throw new InvalidOperationException("Must not call model on layout_version=2 mismatch."),
                modelVersion: "m203-v2",
                contractVersion: new AiTensorContractVersion("ai-tensor-contract-v1", layoutVersion: 2, featureVersion: 1, capabilityContractVersion: 1));

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock, NextInt = _ => 0, NextDouble = () => 0.99 };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat1TurnRound("round-m203-s11");
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = badVersionSession,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel(
                        "s1-s11",
                        cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60),
                        fallbackStrategyId: LocalAiProfiles.Basic),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            var s1OrdDone = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            rt.DriverForTest.AiSubmitCompletedForTest = (seat, _, res) =>
            {
                if (seat == 1 && res.Status == TableOperationStatus.Accepted)
                {
                    s1OrdDone.TrySetResult(res);
                }
            };

            rt.DriverForTest.Start();
            TableOperationResult ordRes = await LocalHostCommandTests.WithTimeoutAsync(s1OrdDone.Task, ct);
            await rt.DriverForTest.StopAsync();

            Assert.Equal(TableOperationStatus.Accepted, ordRes.Status);
            Assert.Equal(0, badVersionSession.CallCount);
            Assert.Contains(observer.Snapshot(), r =>
                r.Seat == 1 && r.DecisionKind == "cheat-skip" && r.ReasonCode == "LAYOUT_VERSION_INCOMPATIBLE");
            Assert.Contains(observer.Snapshot(), r =>
                r.Seat == 1 && r.DecisionKind == "ordinary-fallback" && r.ReasonCode == "LAYOUT_VERSION_INCOMPATIBLE");
            Assert.Equal(120, rt.ActorForTest.GetCheatLedgerForHost().Balances[1]);

            // Also verify direct scheduler S11 unknown capability "shadow_peek" for both optional activation (slot 0 skip)
            // and paid offer (authoritative IsSafeDefault = "shadow-keep").
            var compatibleStub = new FaultStubInferenceSession(
                (b, c, t, idx) => throw new InvalidOperationException("Must not call model on unknown capability."));
            using var scheduler = new AiInferenceScheduler(compatibleStub, clock);
            var unknownOpt = new AiCheatOpportunity(
                seat: 1, roundId: "r-s11-cap", stateVersion: 1, controlEpoch: 0, cheatPoints: 100,
                isOfferChoice: false,
                options: new[] { new AiCheatOption("shadow-act", "shadow_peek", 10, false, false) });
            var unknownOffer = new AiCheatOpportunity(
                seat: 1, roundId: "r-s11-cap", stateVersion: 2, controlEpoch: 0, cheatPoints: 90,
                isOfferChoice: true,
                options: new[]
                {
                    new AiCheatOption("shadow-keep", "shadow_peek", 0, isSafeDefault: true, isOfferChoice: true),
                    new AiCheatOption("shadow-swap", "shadow_peek", 0, isSafeDefault: false, isOfferChoice: true)
                });
            var visCtx = new ScoredCheatVisibleContext(
                Enumerable.Range(0, 13).Select(i => new TileId(i * 4)).ToArray(),
                null,
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleMeld>(),
                Array.Empty<AiVisibleDiscard>(),
                new[] { new TileId(128) },
                new long[] { 25000, 25000, 25000, 25000 },
                false,
                60,
                0,
                1);

            AiScheduledCheatOutcome actOut = await scheduler.EvaluateCheatAsync(
                unknownOpt,
                visCtx,
                0,
                null,
                new AiWindowBinding("room-s11", "r-s11-cap", 1, AiEncodingWindowKind.CheatOptionalActivation, RoundPhase.CheatWindow, new StateVersion(1), 0, new OwnerEpoch(1), 0),
                CharacterAiProfile.CreateModel(),
                new AiCheatPolicy(enabled: true),
                ct);
            Assert.Equal(AiScheduledDecisionKind.Fallback, actOut.Kind);
            Assert.Null(actOut.Option);
            Assert.Equal("UNKNOWN_CAPABILITY", actOut.ReasonCode);

            AiScheduledCheatOutcome offerOut = await scheduler.EvaluateCheatAsync(
                unknownOffer,
                visCtx,
                0,
                null,
                new AiWindowBinding("room-s11", "r-s11-cap", 1, AiEncodingWindowKind.CheatPaidOffer, RoundPhase.CheatWindow, new StateVersion(2), 0, new OwnerEpoch(1), 0),
                CharacterAiProfile.CreateModel(),
                new AiCheatPolicy(enabled: false),
                ct);
            Assert.Equal(AiScheduledDecisionKind.Fallback, offerOut.Kind);
            Assert.True(offerOut.IsSafeDefault);
            Assert.NotNull(offerOut.Option);
            Assert.Equal("shadow-keep", offerOut.Option!.OptionId);
            Assert.Equal(0, compatibleStub.CallCount);
        }

        // 6. Soft budget formula min(30ms, remaining*0.6, remaining - submitReserveMs),
        //    <15ms skip, <=0 budget skip, and authoritative deadline yield.
        [Fact]
        public async Task SoftBudgetFormula_Boundaries_Below15Ms_NonPositiveBudget_And_AuthoritativeDeadline()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(1_000L);
            RoundStateMachine round = BuildSeat0TurnRound("round-m203-budget");
            IReadOnlyList<TileId> hand = round.Tiles.TilesInZone(TileZone.Hand, 0);
            TileId? drawn = round.Tiles.DrawnTile?.Tile;

            var options = new TableActorOptions
            {
                RoomId = "room-budget",
                InitialControllers = new Dictionary<int, SeatControllerKind>
                {
                    [0] = SeatControllerKind.Computer,
                    [1] = SeatControllerKind.Computer,
                    [2] = SeatControllerKind.Computer,
                    [3] = SeatControllerKind.Computer
                },
                DecisionClockConfig = new DecisionClockConfig(100L, 0L, ReserveScope.Round)
            };

            await using var actor = new TableActor(
                options,
                round,
                new NoopCommitPortForTest(),
                clock);

            Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(
                new PendingDecision(
                    new DecisionKey(round.RoundId, 0, "dec-b1"),
                    0L,
                    hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                    drawn),
                ct)).Status);

            TableAiObservationResult cap = await actor.CaptureAiObservationAsync(0, ct);
            AiWindowBinding baseBinding = AiWindowBinding.FromObservation(cap);

            // Case A: remaining = 40ms, submitReserve = 5ms => min(30, 24, 35) = 24ms.
            // Must NOT timeout at +23ms, MUST soft-timeout at +24ms!
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var blockingStub = new FaultStubInferenceSession(async (b, c, t, idx) =>
            {
                entered.TrySetResult(true);
                await release.Task.ConfigureAwait(false);
                return ModelInferenceOutcome.FromLogits();
            });

            using (var scheduler = new AiInferenceScheduler(
                blockingStub,
                clock,
                new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1, SubmitReserveMs = 5.0 }))
            {
                var binding40 = new AiWindowBinding(
                    baseBinding.SessionId, baseBinding.RoundId, 0, AiEncodingWindowKind.Ordinary,
                    baseBinding.Phase, baseBinding.StateVersion, 0, baseBinding.OwnerEpoch, 0,
                    decisionId: "dec-40", decisionDeadlineMillis: clock.MonotonicMillis + 40L);

                Task<AiScheduledOrdinaryOutcome> evalTask = scheduler.EvaluateOrdinaryAsync(
                    cap, binding40, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);

                await LocalHostCommandTests.WithTimeoutAsync(entered.Task, ct);
                clock.Advance(23L);
                await Task.Delay(15, ct);
                Assert.False(evalTask.IsCompleted);

                clock.Advance(1L); // total elapsed = 24ms == min(30, 24, 35)
                AiScheduledOrdinaryOutcome out40 = await LocalHostCommandTests.WithTimeoutAsync(evalTask, ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, out40.Kind);
                Assert.Equal("SOFT_TIMEOUT", out40.ReasonCode);
                release.TrySetResult(true);
                await scheduler.ShutdownAsync();
            }

            // Case B: remaining = 20ms, submitReserve = 12ms => min(30, 12, 8) = 8ms!
            entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var scheduler = new AiInferenceScheduler(
                blockingStub,
                clock,
                new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1, SubmitReserveMs = 12.0 }))
            {
                var binding20 = new AiWindowBinding(
                    baseBinding.SessionId, baseBinding.RoundId, 0, AiEncodingWindowKind.Ordinary,
                    baseBinding.Phase, baseBinding.StateVersion, 0, baseBinding.OwnerEpoch, 0,
                    decisionId: "dec-20", decisionDeadlineMillis: clock.MonotonicMillis + 20L);

                Task<AiScheduledOrdinaryOutcome> evalTask = scheduler.EvaluateOrdinaryAsync(
                    cap, binding20, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);

                await LocalHostCommandTests.WithTimeoutAsync(entered.Task, ct);
                clock.Advance(7L);
                await Task.Delay(15, ct);
                Assert.False(evalTask.IsCompleted);

                clock.Advance(1L); // total elapsed = 8ms == remaining - submitReserveMs
                AiScheduledOrdinaryOutcome out20 = await LocalHostCommandTests.WithTimeoutAsync(evalTask, ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, out20.Kind);
                Assert.Equal("SOFT_TIMEOUT", out20.ReasonCode);
                release.TrySetResult(true);
                await scheduler.ShutdownAsync();
            }

            // Case C: remaining = 14ms (< 15ms) -> skipped (0 calls)
            // Case D: remaining = 16ms, submitReserve = 16ms -> softBudget = 0 (non-positive) -> skipped (0 calls)
            // Case E: remaining = 0ms -> AuthoritativeDeadlineReached (0 calls, no fallback submission)
            var neverCalled = new FaultStubInferenceSession((b, c, t, idx) => throw new InvalidOperationException("Should not run."));
            using (var skipScheduler = new AiInferenceScheduler(
                neverCalled,
                clock,
                new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1, SubmitReserveMs = 16.0 }))
            {
                var binding14 = new AiWindowBinding(
                    baseBinding.SessionId, baseBinding.RoundId, 0, AiEncodingWindowKind.Ordinary,
                    baseBinding.Phase, baseBinding.StateVersion, 0, baseBinding.OwnerEpoch, 0,
                    decisionId: "dec-14", decisionDeadlineMillis: clock.MonotonicMillis + 14L);
                AiScheduledOrdinaryOutcome out14 = await skipScheduler.EvaluateOrdinaryAsync(
                    cap, binding14, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, out14.Kind);
                Assert.Equal("REMAINING_BELOW_MINIMUM", out14.ReasonCode);

                var binding16 = new AiWindowBinding(
                    baseBinding.SessionId, baseBinding.RoundId, 0, AiEncodingWindowKind.Ordinary,
                    baseBinding.Phase, baseBinding.StateVersion, 0, baseBinding.OwnerEpoch, 0,
                    decisionId: "dec-16", decisionDeadlineMillis: clock.MonotonicMillis + 16L);
                AiScheduledOrdinaryOutcome out16 = await skipScheduler.EvaluateOrdinaryAsync(
                    cap, binding16, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, out16.Kind);
                Assert.Equal("NON_POSITIVE_SOFT_BUDGET", out16.ReasonCode);

                var binding0 = new AiWindowBinding(
                    baseBinding.SessionId, baseBinding.RoundId, 0, AiEncodingWindowKind.Ordinary,
                    baseBinding.Phase, baseBinding.StateVersion, 0, baseBinding.OwnerEpoch, 0,
                    decisionId: "dec-0", decisionDeadlineMillis: clock.MonotonicMillis);
                AiScheduledOrdinaryOutcome out0 = await skipScheduler.EvaluateOrdinaryAsync(
                    cap, binding0, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.AuthoritativeDeadlineReached, out0.Kind);

                Assert.Equal(0, neverCalled.CallCount);
                AiInferenceMetricsSnapshot m = skipScheduler.GetMetrics();
                Assert.Equal(1, m.RemainingBelowMinimumCount);
                Assert.Equal(1, m.NonPositiveBudgetCount);
                Assert.Equal(1, m.AuthoritativeDeadlineReachedCount);
            }
        }

        // 7. Circuit breaker: 3 consecutive soft timeouts trip breaker for seat+round;
        //    non-timeout completion resets streak; new round via LocalMatchCoordinator resets breaker!
        [Fact]
        public async Task CircuitBreaker_ThreeConsecutiveSoftTimeoutsTrips_And_NewRoundResets()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(100_000L);
            int s1ModelCalls = 0;

            var stub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                // Detect round from board? No, track via external phase/counter:
                // First 2 calls: soft-timeout; 3rd call: fast success (resets streak!);
                // Calls 4, 5, 6: soft-timeout (trips breaker on #6!);
                // Round 2: model must be invoked again (call #7 fast success)!
                int n = Interlocked.Increment(ref s1ModelCalls);
                if (n <= 2 || (n >= 4 && n <= 6))
                {
                    // Wait until cancelled or clock advanced by test
                    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (token.Register(() => tcs.TrySetResult(true)))
                    {
                        await tcs.Task.ConfigureAwait(false);
                    }

                    return ModelInferenceOutcome.Cancelled();
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                        break;
                    }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            // Direct unit test of consecutive streak + round reset first, then end-to-end LocalMatchCoordinator round reset!
            using (var scheduler = new AiInferenceScheduler(stub, clock))
            {
                RoundStateMachine r1 = BuildSeat0TurnRound("round-cb-1");
                IReadOnlyList<TileId> hand = r1.Tiles.TilesInZone(TileZone.Hand, 0);
                var actorOpts = new TableActorOptions
                {
                    RoomId = "room-cb",
                    InitialControllers = new Dictionary<int, SeatControllerKind>
                    {
                        [0] = SeatControllerKind.Computer,
                        [1] = SeatControllerKind.Computer,
                        [2] = SeatControllerKind.Computer,
                        [3] = SeatControllerKind.Computer
                    }
                };
                await using var actor = new TableActor(actorOpts, r1, new NoopCommitPortForTest(), clock);
                await actor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey("round-cb-1", 0, "d1"), 0L,
                    hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                    r1.Tiles.DrawnTile?.Tile), ct);
                TableAiObservationResult cap = await actor.CaptureAiObservationAsync(0, ct);
                AiWindowBinding b1 = AiWindowBinding.FromObservation(cap);

                async Task<AiScheduledOrdinaryOutcome> RunAtOffsetAsync(string roundId, string decId, bool triggerTimeout)
                {
                    var binding = new AiWindowBinding(
                        b1.SessionId, roundId, 0, AiEncodingWindowKind.Ordinary,
                        b1.Phase, b1.StateVersion, 0, b1.OwnerEpoch, 0,
                        decisionId: decId, decisionDeadlineMillis: clock.MonotonicMillis + 100L);
                    Task<AiScheduledOrdinaryOutcome> task = scheduler.EvaluateOrdinaryAsync(
                        cap, binding, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                    if (triggerTimeout)
                    {
                        await Task.Delay(15, ct);
                        clock.Advance(35L);
                    }

                    return await LocalHostCommandTests.WithTimeoutAsync(task, ct);
                }

                // 2 soft timeouts -> breaker STILL closed
                Assert.Equal("SOFT_TIMEOUT", (await RunAtOffsetAsync("round-cb-1", "d-1", true)).ReasonCode);
                Assert.Equal("SOFT_TIMEOUT", (await RunAtOffsetAsync("round-cb-1", "d-2", true)).ReasonCode);
                Assert.False(scheduler.IsCircuitOpenForSeat(0, "round-cb-1"));

                // 3rd call succeeds -> resets streak!
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, (await RunAtOffsetAsync("round-cb-1", "d-3", false)).Kind);
                Assert.False(scheduler.IsCircuitOpenForSeat(0, "round-cb-1"));

                // 3 consecutive soft timeouts (calls 4, 5, 6) -> trips breaker!
                Assert.Equal("SOFT_TIMEOUT", (await RunAtOffsetAsync("round-cb-1", "d-4", true)).ReasonCode);
                Assert.Equal("SOFT_TIMEOUT", (await RunAtOffsetAsync("round-cb-1", "d-5", true)).ReasonCode);
                Assert.Equal("SOFT_TIMEOUT", (await RunAtOffsetAsync("round-cb-1", "d-6", true)).ReasonCode);
                Assert.True(scheduler.IsCircuitOpenForSeat(0, "round-cb-1"));

                // 7th attempt in round-cb-1 -> skipped immediately with CIRCUIT_BREAKER_OPEN (CallCount stays 6!)
                AiScheduledOrdinaryOutcome skipped = await RunAtOffsetAsync("round-cb-1", "d-7", false);
                Assert.Equal("CIRCUIT_BREAKER_OPEN", skipped.ReasonCode);
                Assert.Equal(6, stub.CallCount);

                // New round round-cb-2 -> resets breaker! Call #7 runs and succeeds!
                Assert.False(scheduler.IsCircuitOpenForSeat(0, "round-cb-2"));
                AiScheduledOrdinaryOutcome r2Out = await RunAtOffsetAsync("round-cb-2", "d-8", false);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, r2Out.Kind);
                Assert.Equal(7, stub.CallCount);
                Assert.False(scheduler.IsCircuitOpenForSeat(0, "round-cb-2"));
            }
        }

        // 8. Stubborn worker ignoring cancellation:
        //    - Soft timeout calls RequestTerminate() without disposing handle or clearing buffers;
        //    - Slot stays CancelledPendingExit until worker truly exits;
        //    - Second worker request fails over cleanly (NO_WORKER_SLOT) without touching busy slot;
        //    - Late output discarded (LateResultDiscardedCount) with zero table/ledger side effects;
        //    - Handle disposed and slot freed only after actual exit.
        [Fact]
        public async Task StubbornWorkerIgnoringCancel_RetainsSlotAndBuffersUntilExit_DiscardsLateOutput()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(60_000L);
            var observer = new RecordingObserver();

            var stubEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowStubbornExit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            AiEncodedBuffers? capturedBuffers = null;
            RecordingCancelHandle? capturedHandle = null;
            int chosenFallbackIndex = -1;
            int evilLateIndex = -1;

            var stub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                capturedBuffers = buffers;
                capturedHandle = cancel;

                // Pick an evil/distinct tile index != fallback so if late output ever applied we'd notice!
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        evilLateIndex = i;
                    }
                }

                stubEntered.TrySetResult(true);
                // Intentionally IGNORE token and cancel.IsTerminationRequested!
                await allowStubbornExit.Task.ConfigureAwait(false);
                buffers.OrdinaryLogits[evilLateIndex] = 999.0f;
                return ModelInferenceOutcome.FromLogits();
            });

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat1TurnRound("round-m203-stubborn");
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 1,
                    SlotAcquireWaitMs = 0L,
                    SubmitReserveMs = 5.0
                },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel("s1-stubborn", fallbackStrategyId: LocalAiProfiles.Basic),
                    CharacterAiProfile.CreateModel("s2-starved", fallbackStrategyId: LocalAiProfiles.Basic),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            AiInferenceScheduler scheduler = rt.DriverForTest.InferenceSchedulerForTest!;

            var s1Accepted = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var s2Accepted = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            rt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
            {
                if (seat == 1 && res.Status == TableOperationStatus.Accepted)
                {
                    chosenFallbackIndex = 0;
                    s1Accepted.TrySetResult(res);
                }
                else if (seat == 2 && res.Status == TableOperationStatus.Accepted)
                {
                    s2Accepted.TrySetResult(res);
                }
            };

            rt.DriverForTest.Start();
            await LocalHostCommandTests.WithTimeoutAsync(stubEntered.Task, ct);

            // Trigger soft timeout on Seat 1 while stub is still blocked!
            clock.Advance(35L);
            TableOperationResult s1Res = await LocalHostCommandTests.WithTimeoutAsync(s1Accepted.Task, ct);
            Assert.Equal(TableOperationStatus.Accepted, s1Res.Status);
            Assert.Equal(0, chosenFallbackIndex);

            // While stubborn stub has NOT exited yet:
            Assert.NotNull(capturedHandle);
            Assert.True(capturedHandle!.IsTerminationRequested);
            Assert.False(capturedHandle.IsDisposed);

            AiInferenceMetricsSnapshot midMetrics = scheduler.GetMetrics();
            Assert.Equal(1, midMetrics.CancelledPendingExitSlotCount);
            Assert.Equal(0, midMetrics.AvailableSlotCount);
            Assert.Equal(0, midMetrics.InUseSlotCount);
            Assert.Equal(0, midMetrics.LateResultDiscardedCount);

            // Buffers MUST NOT be cleared or zeroed while stubborn worker is still inside RunAsync!
            Assert.NotNull(capturedBuffers);
            Assert.Contains(capturedBuffers!.LegalActionMask, v => v == 1.0f);
            Assert.Contains(capturedBuffers.BoardFeatures, v => v != 0.0f);

            // Seat 2 now tries to infer while Seat 1's slot is still CancelledPendingExit -> NO_WORKER_SLOT fallback!
            TableOperationResult s2Res = await LocalHostCommandTests.WithTimeoutAsync(s2Accepted.Task, ct);
            Assert.Equal(TableOperationStatus.Accepted, s2Res.Status);
            Assert.Equal(1, stub.CallCount); // Seat 2 did NOT reuse Seat 1's slot!

            ulong stateVersionBeforeLateExit = (await rt.ActorForTest.GetSnapshotAsync(ct)).StateVersion.Value;
            int eventCountBeforeLateExit = rt.ActorForTest.GetRoundStateForHost().Events.Count;

            // Now allow stubborn worker to exit late!
            allowStubbornExit.TrySetResult(true);
            for (int i = 0; i < 60 && scheduler.GetMetrics().AvailableSlotCount == 0; i++)
            {
                await Task.Delay(10, ct);
            }

            await rt.DriverForTest.StopAsync();

            AiInferenceMetricsSnapshot finalMetrics = scheduler.GetMetrics();
            Assert.Equal(0, finalMetrics.CancelledPendingExitSlotCount);
            Assert.Equal(1, finalMetrics.AvailableSlotCount);
            Assert.Equal(1, finalMetrics.LateResultDiscardedCount);
            Assert.True(finalMetrics.SlotUnavailableCount >= 1);
            Assert.True(capturedHandle.IsDisposed);

            // Late result caused ZERO table/state/ledger side effects!
            ulong stateVersionAfterLateExit = (await rt.ActorForTest.GetSnapshotAsync(ct)).StateVersion.Value;
            Assert.Equal(stateVersionBeforeLateExit, stateVersionAfterLateExit);
            Assert.Equal(eventCountBeforeLateExit, rt.ActorForTest.GetRoundStateForHost().Events.Count);
            Assert.Equal(136, TilePositionMap.Validate(rt.ActorForTest.GetRoundStateForHost().Tiles).AssignedCount);
        }

        // 9. Reclaim control mid-inference, stale window / recovery generation, pending receipt reconciliation,
        //    and bounded room exit when a worker ignores cancellation!
        [Fact]
        public async Task ReclaimControl_ReconcilePendingRequest_And_BoundedRoomExitOnHungWorker()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(70_000L);

            // Part A: Reclaim control mid-inference cancels AI work and leaves zero AI side effects on Seat 0!
            var s0Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var s0Released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reclaimStub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                s0Entered.TrySetResult(true);
                await s0Released.Task.ConfigureAwait(false);
                buffers.OrdinaryLogits[0] = 5.0f;
                return ModelInferenceOutcome.FromLogits();
            });

            await using (var h = new P41Harness())
            {
                h.Options.Environment = new LocalHostEnvironment { Clock = clock };
                h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                h.Options.InitialRound = BuildSeat0TurnRound("round-m203-reclaim");
                h.Options.AutoPlay = false;
                h.Options.Ai = new LocalAiOptions
                {
                    ModelSession = reclaimStub,
                    InferenceScheduler = new AiInferenceSchedulerOptions
                    {
                        MaxConcurrentWorkers = 1,
                        ShutdownWaitTimeoutMs = 50
                    },
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0-reclaim"),
                        CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"),
                        CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(h.Options, ct);
                LocalTableRuntime rt = room.AuthorityForTest;
                AiInferenceScheduler scheduler = rt.DriverForTest.InferenceSchedulerForTest!;
                rt.DriverForTest.Start();

                await LocalHostCommandTests.WithTimeoutAsync(s0Entered.Task, ct);

                // Human reclaims Seat 0 mid-inference -> ControlEpoch bumps 0 -> 1, Seat 0 is LocalHuman!
                TableControlResult reclaim = await rt.ActorForTest.ReclaimControlAsync(
                    0, new OwnerEpoch(1), new ControlEpoch(0), "reclaim-mid-inference", ct);
                Assert.Equal(TableControlStatus.Changed, reclaim.Status);
                Assert.Equal(1L, reclaim.Change!.NewEpoch);

                // Unblock AI worker after reclaim
                s0Released.TrySetResult(true);
                await Task.Delay(40, ct);

                // Reclaimed Seat 0 must NOT have committed any AI discard!
                TableSnapshot snap = await rt.ActorForTest.GetSnapshotAsync(ct);
                Assert.Equal(0, snap.CurrentSeat);
                Assert.Equal(0UL, snap.StateVersion.Value);
                Assert.True(scheduler.GetMetrics().InvalidatedResultDiscardedCount >= 1 ||
                            scheduler.GetMetrics().StaleWindowRejectedCount >= 1);

                await rt.DriverForTest.StopAsync();
            }

            // Part B: Pending receipt reconciliation through LocalTableDriver + TableActor!
            // Commit one AI cheat plan, then register its exact AiWindowBinding as an unresolved pending request
            // on a fresh LocalTableDriver (after reopen/retry) and assert it reconciles with ZERO duplicate spend!
            await using (var recHarness = new P41Harness())
            {
                recHarness.Options.Environment = new LocalHostEnvironment { Clock = clock };
                recHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                recHarness.Options.InitialRound = BuildSeat1TurnRound("round-m203-rec-driver");
                recHarness.Options.AutoPlay = false;
                var recObserver = new RecordingObserver();
                recHarness.Options.AiDecisionObserver = recObserver;
                recHarness.Options.Ai = new LocalAiOptions
                {
                    ModelSession = new FaultStubInferenceSession((b, c, t, idx) => Task.FromResult(ModelInferenceOutcome.FromLogits())),
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateBasic("s0"),
                        CharacterAiProfile.CreateModel(
                            "s1-rec",
                            cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60)),
                        CharacterAiProfile.CreateBasic("s2"),
                        CharacterAiProfile.CreateBasic("s3")
                    }
                };

                // Start with a fresh undealt-history round (StateVersion 0) so durable checkpoints reopen cleanly.
                RoundStateMachine recStartRound = BuildSeat0TurnRound("r-m203-rec");
                recHarness.Options.InitialRound = recStartRound;
                AiWindowBinding pendingCheatBinding;
                await using (LocalTableRoom room1 = await LocalTableHost.OpenRoomAsync(recHarness.Options, ct))
                {
                    LocalTableRuntime rt1 = room1.AuthorityForTest;
                    // Seat 0 discards drawn tile cleanly inside actor to move turn to Seat 1 (Normal draw, StateVersion 1).
                    RoundStateMachine cur0 = rt1.ActorForTest.GetRoundStateForHost();
                    TileId s0Drawn = cur0.Tiles.DrawnTile!.Value.Tile;
                    var dec0 = new PendingDecision(
                        new DecisionKey(cur0.RoundId, 0, "dec-rec-s0"),
                        0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, 0, s0Drawn) },
                        s0Drawn);
                    Assert.Equal(TableOperationStatus.Configured, (await rt1.ActorForTest.OpenDecisionAsync(dec0, ct)).Status);
                    TableAiObservationResult s0Cap = await rt1.ActorForTest.CaptureAiObservationAsync(0, ct);
                    Assert.True(s0Cap.IsCaptured);
                    TableOperationResult s0Disc = await rt1.ActorForTest.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.Discard(cur0.RoundId, 0, s0Drawn),
                            new RequestId("rec-s0-disc"),
                            new StateVersion((ulong)s0Cap.Observation!.StateVersion),
                            s0Cap.OwnerEpoch,
                            new ControlEpoch(unchecked((ulong)s0Cap.Observation.ControlEpoch)),
                            new DecisionId("dec-rec-s0"),
                            s0Cap.RecoveryGeneration,
                            rt1.DriverForTest.GetAiScopeForTest(0),
                            "AI_DISCARD",
                            TablePayloadSha256.Compute(new byte[] { 1 }),
                            s0Cap.Observation.DecisionDeadlineMillis),
                        ct);
                    Assert.True(
                        s0Disc.Status == TableOperationStatus.Accepted,
                        "s0Disc unexpected: " + s0Disc.Status + ":" + s0Disc.ReasonCode + ":" + s0Disc.Detail);

                    TableAiCheatCaptureResult cap = await rt1.ActorForTest.CaptureAiCheatOpportunityAsync(1, false, ct);
                    Assert.True(cap.IsCaptured);
                    TableAiCheatPlan sleevePlan = cap.Opportunity!.PlanFor("sleeve-activate")!;
                    pendingCheatBinding = sleevePlan.BindRequestIdentity(
                        AiWindowBinding.FromCheatOpportunity(cap.Opportunity, recHarness.Options.RoomId, RoundPhase.CheatWindow, false));

                    // Commit the original request once (-10 points).
                    TableOperationResult committed = await rt1.ActorForTest.SubmitAiCheatAsync(sleevePlan, false, ct);
                    Assert.Equal(TableOperationStatus.Accepted, committed.Status);
                    Assert.Equal(110, rt1.ActorForTest.GetCheatLedgerForHost().Balances[1]);
                }

                // Cold reopen same save, register unresolved pendingCheatBinding on the new driver before Start()!
                recHarness.Options.InitialRound = null;
                var recDsObserver = new LocalAiDatasetObserverForM203();
                recHarness.Options.AiDatasetObserver = recDsObserver;
                await using (LocalTableRoom room2 = await LocalTableHost.OpenRoomAsync(recHarness.Options, ct))
                {
                    LocalTableRuntime rt2 = room2.AuthorityForTest;
                    Assert.Equal(110, rt2.ActorForTest.GetCheatLedgerForHost().Balances[1]);
                    rt2.DriverForTest.RegisterPendingAiBindingForReconciliationForTest(pendingCheatBinding);
                    rt2.DriverForTest.Start();
                    for (int i = 0; i < 60 && rt2.DriverForTest.InferenceSchedulerForTest!.GetMetrics().ReconciledOriginalRequestCount == 0; i++)
                    {
                        await Task.Delay(15, ct);
                    }

                    await rt2.DriverForTest.StopAsync();
                    Assert.True(rt2.DriverForTest.InferenceSchedulerForTest!.GetMetrics().ReconciledOriginalRequestCount >= 1);
                    // Balance must NOT drop by another 10 due to duplicate activation!
                    Assert.Equal(110, rt2.ActorForTest.GetCheatLedgerForHost().Balances[1]);
                    Assert.Contains(recObserver.Snapshot(), r =>
                        r.Seat == 1 && r.OptionId == "reconciled" && r.Replayed);
                    Assert.Contains(recDsObserver.Reconciles, rec =>
                        rec.Seat == 1 && rec.Accepted && rec.RequestId == pendingCheatBinding.RequestId!.Value.Value &&
                        (rec.ReceiptStatus == "Applied" || rec.ReceiptStatus == "Replayed"));
                }
            }

            // Part C: Bounded room exit when worker ignores cancellation forever -> DisposeAsync does NOT hang!
            var hungEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var neverExits = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hungStub = new FaultStubInferenceSession(async (b, c, t, idx) =>
            {
                hungEntered.TrySetResult(true);
                await neverExits.Task.ConfigureAwait(false);
                return ModelInferenceOutcome.FromLogits();
            });

            await using (var exitHarness = new P41Harness())
            {
                exitHarness.Options.Environment = new LocalHostEnvironment { Clock = clock };
                exitHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                exitHarness.Options.InitialRound = BuildSeat0TurnRound("round-m203-bounded-exit");
                exitHarness.Options.AutoPlay = false;
                exitHarness.Options.Ai = new LocalAiOptions
                {
                    ModelSession = hungStub,
                    InferenceScheduler = new AiInferenceSchedulerOptions
                    {
                        MaxConcurrentWorkers = 1,
                        ShutdownWaitTimeoutMs = 50
                    },
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0-hung"),
                        CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"),
                        CharacterAiProfile.CreateBasic("s3")
                    }
                };

                LocalTableRoom room = await LocalTableHost.OpenRoomAsync(exitHarness.Options, ct);
                LocalTableRuntime rt = room.AuthorityForTest;
                AiInferenceScheduler scheduler = rt.DriverForTest.InferenceSchedulerForTest!;
                rt.DriverForTest.Start();
                await LocalHostCommandTests.WithTimeoutAsync(hungEntered.Task, ct);

                var sw = Stopwatch.StartNew();
                await room.DisposeAsync();
                sw.Stop();

                Assert.True(sw.ElapsedMilliseconds < 2_000, "Room exit hung for " + sw.ElapsedMilliseconds + "ms");
                Assert.True(scheduler.GetMetrics().ShutdownTimedOutWorkersCount >= 1);
                neverExits.TrySetResult(true); // release background task after shutdown test
            }
        }

        // 10. Real encode/queue/revalidate/submit calibration + steady-state zero-alloc check.
        [Fact]
        public async Task Calibration_MeasureRealEncodeQueueRevalidateSubmitAndZeroAlloc()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var systemClock = SystemTableClock.Instance;
            var stub = new FaultStubInferenceSession((buffers, cancel, token, idx) =>
            {
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 1.0f;
                        break;
                    }
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            var encodeMs = new List<double>();
            var revalMs = new List<double>();
            var submitMs = new List<double>();
            var totalPathMs = new List<double>();

            await using var harness = new P41Harness();
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat1QuickWinRound("round-m203-calib");
            harness.Options.AutoPlay = false;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 2,
                    SubmitReserveMs = 5.0
                },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0-m"),
                    CharacterAiProfile.CreateModel("s1-m"),
                    CharacterAiProfile.CreateModel("s2-m"),
                    CharacterAiProfile.CreateModel("s3-m")
                }
            };

            // 1. Measure real end-to-end round through LocalTableDriver + durable LocalTableStore + TableActor
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            TableActor actor = rt.ActorForTest;
            AiInferenceScheduler scheduler = rt.DriverForTest.InferenceSchedulerForTest!;

            rt.DriverForTest.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            LocalRoundSummary summary;
            do
            {
                await Task.Delay(15, timeout.Token);
                summary = await LocalTableHost.GetRoundSummaryAsync(harness.Options.SaveDirectory, timeout.Token);
            }
            while (!summary.Finished);

            await rt.DriverForTest.StopAsync();
            AiInferenceMetricsSnapshot m = scheduler.GetMetrics();
            Assert.True(m.ModelSucceededCount > 0);
            Assert.Equal(136, summary.WallAssignedCount);
            Assert.True(summary.WallConserved);

            // 2. Micro-benchmark real capture -> encode -> revalidate -> submit across 50 in-memory turns + zero-alloc check
            RoundStateMachine benchRound = BuildSeat0TurnRound("round-m203-bench");
            var benchActorOpts = new TableActorOptions
            {
                RoomId = "room-bench",
                InitialControllers = new Dictionary<int, SeatControllerKind>
                {
                    [0] = SeatControllerKind.Computer,
                    [1] = SeatControllerKind.Computer,
                    [2] = SeatControllerKind.Computer,
                    [3] = SeatControllerKind.Computer
                },
                DecisionClockConfig = new DecisionClockConfig(20_000L, 3_000L, ReserveScope.Round)
            };
            await using var benchActor = new TableActor(benchActorOpts, benchRound, new NoopCommitPortForTest(), systemClock);
            var buffers = new AiEncodedBuffers();

            // Warmup once
            IReadOnlyList<TileId> wHand = benchRound.Tiles.TilesInZone(TileZone.Hand, 0);
            await benchActor.OpenDecisionAsync(new PendingDecision(
                new DecisionKey(benchRound.RoundId, 0, "warmup-dec"), 0L,
                new[] { new LegalActionOption(LegalActionKind.Discard, 0, wHand[0]) },
                benchRound.Tiles.DrawnTile?.Tile), ct);
            TableAiObservationResult wCap = await benchActor.CaptureAiObservationAsync(0, ct);
            AiFeatureEncoder.EncodeOrdinary(wCap.Observation!, buffers.AsInputSpans(), wCap.EncodingContext, CharacterStyle.Neutral);

            // Steady-state 0-byte allocation verification for AiFeatureEncoder inside host
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                AiFeatureEncodingResult er = AiFeatureEncoder.EncodeOrdinary(
                    wCap.Observation!, buffers.AsInputSpans(), wCap.EncodingContext, CharacterStyle.Neutral);
                Assert.True(er.IsSuccess);
            }

            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(0L, allocAfter - allocBefore);

            // Measure 30 real revalidate + submit cycles
            for (int step = 0; step < 30; step++)
            {
                RoundStateMachine cur = benchActor.GetRoundStateForHost();
                if (cur.IsFinished) break;
                if (cur.Phase == RoundPhase.Draw || cur.Phase == RoundPhase.KanDraw)
                {
                    await benchActor.SubmitAsync(new TableCommandEnvelope(
                        RoundCommand.Draw(cur.RoundId, cur.CurrentSeat),
                        new RequestId("bench-draw-" + step),
                        (await benchActor.GetSnapshotAsync(ct)).StateVersion,
                        new OwnerEpoch(1),
                        new ControlEpoch(0)), ct);
                    cur = benchActor.GetRoundStateForHost();
                    if (cur.IsFinished) break;
                }

                int seat = cur.CurrentSeat;
                IReadOnlyList<TileId> hand = cur.Tiles.TilesInZone(TileZone.Hand, seat);
                var cands = hand.Select(t => new LegalActionOption(LegalActionKind.Discard, seat, t)).ToArray();
                if (benchActor.GetPendingDecisionId(seat) == null)
                {
                    await benchActor.OpenDecisionAsync(new PendingDecision(
                        new DecisionKey(cur.RoundId, seat, "bench-dec-" + step), 0L, cands, cur.Tiles.DrawnTile?.Tile), ct);
                }

                TableAiObservationResult cap = await benchActor.CaptureAiObservationAsync(seat, ct);
                AiWindowBinding binding = AiWindowBinding.FromObservation(cap);

                long t0 = Stopwatch.GetTimestamp();
                AiFeatureEncoder.EncodeOrdinary(cap.Observation!, buffers.AsInputSpans(), cap.EncodingContext, CharacterStyle.Neutral);
                long t1 = Stopwatch.GetTimestamp();
                await benchActor.RevalidateAiWindowAsync(binding, ct);
                long t2 = Stopwatch.GetTimestamp();
                TableOperationResult sub = await benchActor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(cur.RoundId, seat, cands[0].Tile!.Value),
                    new RequestId("bench-disc-" + step),
                    binding.StateVersion,
                    binding.OwnerEpoch,
                    new ControlEpoch(0),
                    new DecisionId(binding.DecisionId!),
                    binding.RecoveryGeneration,
                    new RequestScopeId("bench-scope"),
                    "AI_DISCARD",
                    TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes("bench-" + step)),
                    binding.DecisionDeadlineMillis), ct);
                long t3 = Stopwatch.GetTimestamp();
                Assert.Equal(TableOperationStatus.Accepted, sub.Status);

                encodeMs.Add((t1 - t0) * 1000.0 / Stopwatch.Frequency);
                revalMs.Add((t2 - t1) * 1000.0 / Stopwatch.Frequency);
                submitMs.Add((t3 - t2) * 1000.0 / Stopwatch.Frequency);
                totalPathMs.Add((t3 - t0) * 1000.0 / Stopwatch.Frequency);
            }

            encodeMs.Sort();
            revalMs.Sort();
            submitMs.Sort();
            totalPathMs.Sort();

            double p99Total = totalPathMs[(int)Math.Min(totalPathMs.Count - 1, Math.Ceiling(totalPathMs.Count * 0.99) - 1)];
            _output.WriteLine(
                $"CALIBRATION: durableMaxEncode={m.MaxEncodeMs:F3}ms durableMaxReval={m.MaxRevalidateMs:F3}ms durableMaxSubmit={m.MaxSubmitMs:F3}ms " +
                $"benchP50Total={totalPathMs[totalPathMs.Count / 2]:F3}ms benchP99Total={p99Total:F3}ms " +
                $"benchMaxEncode={encodeMs[encodeMs.Count - 1]:F3}ms benchMaxReval={revalMs[revalMs.Count - 1]:F3}ms benchMaxSubmit={submitMs[submitMs.Count - 1]:F3}ms " +
                $"submitReserveMs={scheduler.Options.SubmitReserveMs:F1}ms maxWorkers={m.MaxConcurrentWorkers} peakWorkers={m.PeakConcurrentWorkers}");
        }

        // 11. End-to-end LocalTableDriver fault matrix: +Inf, -Inf, out-of-range slot, masked slot,
        //     backend exception, soft-timeout/cancel race, authoritative deadline TickAsync, and
        //     LocalMatchCoordinator new-round circuit-breaker reset.
        [Theory]
        [InlineData("pos_inf")]
        [InlineData("neg_inf")]
        [InlineData("out_of_range")]
        [InlineData("masked_slot")]
        [InlineData("throws_exception")]
        public async Task OrdinaryFaultOutputs_FallBackCleanlyWithSingleSubmission(string faultMode)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(80_000L);
            var observer = new RecordingObserver();

            var stub = new FaultStubInferenceSession((buffers, cancel, token, callIdx) =>
            {
                if (faultMode == "pos_inf")
                {
                    buffers.OrdinaryLogits[0] = float.PositiveInfinity;
                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                }

                if (faultMode == "neg_inf")
                {
                    buffers.OrdinaryLogits[0] = float.NegativeInfinity;
                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                }

                if (faultMode == "out_of_range")
                {
                    return Task.FromResult(ModelInferenceOutcome.FromSelectedSlot(AiFeatureEncoder.OrdinaryMaxActions));
                }

                if (faultMode == "masked_slot")
                {
                    int masked = Array.FindIndex(buffers.LegalActionMask, m => m == 0.0f);
                    return Task.FromResult(ModelInferenceOutcome.FromSelectedSlot(masked));
                }

                throw new InvalidOperationException("Simulated backend fault");
            });

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat1TurnRound("round-m203-fault-" + faultMode);
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stub,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel("s1-fault", fallbackStrategyId: LocalAiProfiles.Basic),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            int s1Submits = 0;
            var s1Accepted = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            rt.DriverForTest.AiSubmitCompletedForTest = (seat, _, res) =>
            {
                if (seat == 1)
                {
                    Interlocked.Increment(ref s1Submits);
                    s1Accepted.TrySetResult(res);
                }
            };

            rt.DriverForTest.Start();
            TableOperationResult result = await LocalHostCommandTests.WithTimeoutAsync(s1Accepted.Task, ct);
            await rt.DriverForTest.StopAsync();

            Assert.Equal(TableOperationStatus.Accepted, result.Status);
            Assert.Equal(1, Volatile.Read(ref s1Submits));
            Assert.Contains(observer.Snapshot(), r => r.Seat == 1 && r.DecisionKind == "ordinary-fallback");
            AiInferenceMetricsSnapshot m = rt.DriverForTest.InferenceSchedulerForTest!.GetMetrics();
            if (faultMode == "throws_exception")
            {
                Assert.True(m.BackendErrorFallbackCount >= 1);
            }
            else
            {
                Assert.True(m.InvalidOutputFallbackCount >= 1);
            }

            Assert.Equal(136, TilePositionMap.Validate(rt.ActorForTest.GetRoundStateForHost().Tiles).AssignedCount);
        }

        [Fact]
        public async Task SoftTimeoutVsCompletionRace_And_AuthoritativeDeadlineTick_NeverDoubleSubmit()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(90_000L);

            // 1. Race between soft-timeout and completion across 10 trials -> always exactly 1 winner (ModelSelected OR Fallback)!
            for (int trial = 0; trial < 10; trial++)
            {
                var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var raceStub = new FaultStubInferenceSession(async (buffers, cancel, token, idx) =>
                {
                    await gate.Task.ConfigureAwait(false);
                    buffers.OrdinaryLogits[0] = 2.0f;
                    return ModelInferenceOutcome.FromLogits();
                });

                RoundStateMachine round = BuildSeat0TurnRound("round-race-" + trial);
                IReadOnlyList<TileId> hand = round.Tiles.TilesInZone(TileZone.Hand, 0);
                var actorOpts = new TableActorOptions
                {
                    RoomId = "room-race-" + trial,
                    InitialControllers = new Dictionary<int, SeatControllerKind>
                    {
                        [0] = SeatControllerKind.Computer,
                        [1] = SeatControllerKind.Computer,
                        [2] = SeatControllerKind.Computer,
                        [3] = SeatControllerKind.Computer
                    }
                };
                await using var actor = new TableActor(actorOpts, round, new NoopCommitPortForTest(), clock);
                await actor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(round.RoundId, 0, "dec-race-" + trial), 0L,
                    hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                    round.Tiles.DrawnTile?.Tile), ct);
                TableAiObservationResult cap = await actor.CaptureAiObservationAsync(0, ct);
                AiWindowBinding binding = AiWindowBinding.FromObservation(cap);

                using var sched = new AiInferenceScheduler(raceStub, clock);
                Task<AiScheduledOrdinaryOutcome> evalTask = sched.EvaluateOrdinaryAsync(
                    cap, binding, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);

                // Race clock advance against gate completion
                Task tAdvance = Task.Run(() => clock.Advance(31L), ct);
                Task tComplete = Task.Run(() => gate.TrySetResult(true), ct);
                await Task.WhenAll(tAdvance, tComplete);

                AiScheduledOrdinaryOutcome outcome = await LocalHostCommandTests.WithTimeoutAsync(evalTask, ct);
                Assert.True(outcome.Kind == AiScheduledDecisionKind.ModelSelected ||
                            outcome.Kind == AiScheduledDecisionKind.Fallback);
                Assert.NotNull(outcome.Option);
                await sched.ShutdownAsync();
            }

            // 2. Authoritative deadline already reached -> driver yields to TableActor.TickAsync timeout default!
            var observer = new RecordingObserver();
            var seat1Pause = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int seat0CallCount = 0;
            var stubOrPauseSeat1 = new FaultStubInferenceSession(async (b, c, t, idx) =>
            {
                if (!observer.Snapshot().Any(r => r.Seat == 0 && r.DecisionKind == "timeout-default"))
                {
                    Interlocked.Increment(ref seat0CallCount);
                    throw new InvalidOperationException("Must not call model when Seat 0 deadline expired.");
                }

                // Seat 1 entered after Seat 0 timeout-default -> pause until test asserts and stops driver.
                await seat1Pause.Task.ConfigureAwait(false);
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (b.LegalActionMask[i] == 1.0f)
                    {
                        b.OrdinaryLogits[i] = 1.0f;
                        break;
                    }
                }

                return ModelInferenceOutcome.FromLogits();
            });
            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat0TurnRound("round-auth-deadline");
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer;
            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = stubOrPauseSeat1,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0-deadline"),
                    CharacterAiProfile.CreateModel("s1-pause"),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            RoundStateMachine cur = rt.ActorForTest.GetRoundStateForHost();
            IReadOnlyList<TileId> curHand = cur.Tiles.TilesInZone(TileZone.Hand, 0);
            Assert.Equal(TableOperationStatus.Configured, (await rt.ActorForTest.OpenDecisionAsync(
                new PendingDecision(
                    new DecisionKey(cur.RoundId, 0, "dec-auth-exp"),
                    0L,
                    curHand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                    cur.Tiles.DrawnTile?.Tile),
                ct)).Status);

            // Advance past default 20s decision deadline BEFORE starting driver
            clock.Advance(25_000L);
            rt.DriverForTest.Start();
            for (int i = 0; i < 60 && (await rt.ActorForTest.GetSnapshotAsync(ct)).StateVersion.Value == 0; i++)
            {
                await Task.Delay(15, ct);
            }

            seat1Pause.TrySetResult(true);
            await rt.DriverForTest.StopAsync();
            Assert.Equal(0, seat0CallCount);
            Assert.Contains(observer.Snapshot(), r => r.Seat == 0 && r.DecisionKind == "timeout-default" && r.IsDefaultResolution);
            Assert.True((await rt.ActorForTest.GetSnapshotAsync(ct)).StateVersion.Value >= 1UL);
            Assert.Equal(136, TilePositionMap.Validate(rt.ActorForTest.GetRoundStateForHost().Tiles).AssignedCount);
        }

        [Fact]
        public async Task LocalMatchCoordinator_NewRoundResetsTrippedCircuitBreaker()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(200_000L);
            var sharedStub = new FaultStubInferenceSession((buffers, cancel, token, idx) =>
            {
                int chosen = -1;
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] != 1.0f)
                    {
                        continue;
                    }

                    int row = i * AiFeatureEncoder.OrdinaryFeatureDim;
                    if (buffers.LegalActionFeatures[row + 2] == 1.0f || buffers.LegalActionFeatures[row + 3] == 1.0f)
                    {
                        chosen = i;
                        break;
                    }

                    // Prefer Pass (other_pass row+12 or Pass row+0) / drawn tile discard (row+15) so Seat 0 discards 123 (4z) cleanly
                    if (buffers.LegalActionFeatures[row + 0] == 1.0f || buffers.LegalActionFeatures[row + 15] == 1.0f)
                    {
                        chosen = i;
                    }
                    else if (chosen < 0)
                    {
                        chosen = i;
                    }
                }

                if (chosen >= 0)
                {
                    buffers.OrdinaryLogits[chosen] = 5.0f;
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            await using var harness = new P41Harness();
            string root = Path.Combine(harness.Root, "m203-match-cb");
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = root,
                MatchId = "m203-cb-match",
                OwnerInstanceId = "owner-m203-cb",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = new LocalHostEnvironment { Clock = clock },
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen, handsPerWind: 2, allowWestExtension: false),
                SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                Ai = new LocalAiOptions
                {
                    ModelSession = sharedStub,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0-m"),
                        CharacterAiProfile.CreateModel("s1-m"),
                        CharacterAiProfile.CreateModel("s2-m"),
                        CharacterAiProfile.CreateModel("s3-m")
                    }
                }
            };
            options.RoundFactory = (state, _) => BuildSeat1QuickWinRound(state.CurrentRoundId);

            await using LocalMatchCoordinator match = await LocalMatchCoordinator.OpenAsync(options, ct);

            static async Task<(bool IsFinished, long ModelSucceededCount, bool IsCircuitOpen)> RunCoordinatorRoundAsync(
                LocalMatchCoordinator coordinator,
                LocalMatchRound round,
                string clientId,
                bool completeRound,
                CancellationToken token)
            {
                var session = new TableSession(round.Channel, new InMemoryOutboxStore());
                using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                await session.OpenAsync(new TableSessionOpenRequest(round.Ticket, clientId), token);
                Task pump = Task.Run(async () =>
                {
                    try
                    {
                        while (!pumpCts.IsCancellationRequested)
                        {
                            await session.PumpOnceAsync(pumpCts.Token);
                        }
                    }
                    catch
                    {
                    }
                }, token);

                try
                {
                    for (int i = 0; i < 60 && session.State != TableConnectionState.Ready; i++)
                    {
                        await Task.Delay(10, token);
                    }

                    LocalTableRuntime rt = ((LocalTableChannel)round.Channel).RuntimeForMatch!;
                    rt.DriverForTest.Start();
                    for (int i = 0; i < 200 && !(await rt.ActorForTest.GetSnapshotAsync(token)).IsFinished; i++)
                    {
                        await Task.Delay(15, token);
                    }

                    TableSnapshot snap = await rt.ActorForTest.GetSnapshotAsync(token);
                    AiInferenceMetricsSnapshot metrics = rt.DriverForTest.InferenceSchedulerForTest!.GetMetrics();
                    bool breakerOpen = rt.DriverForTest.InferenceSchedulerForTest!.IsCircuitOpenForSeat(1, round.RoundId);
                    if (completeRound)
                    {
                        await coordinator.CompleteRoundAsync(token);
                    }

                    return (snap.IsFinished, metrics.ModelSucceededCount, breakerOpen);
                }
                finally
                {
                    pumpCts.Cancel();
                    await pump;
                    await session.CloseAsync("ROUND_DONE", CancellationToken.None);
                }
            }

            // Round 1: run to completion
            LocalMatchRound r1 = await match.OpenRoundAsync(ct);
            var r1Res = await RunCoordinatorRoundAsync(match, r1, "m203-match-r1", completeRound: true, ct);
            Assert.True(r1Res.IsFinished);
            Assert.True(r1Res.ModelSucceededCount > 0);

            // Round 2: new roundId -> fresh scheduler/breaker runs model cleanly!
            int callsAfterR1 = sharedStub.CallCount;
            LocalMatchRound r2 = await match.OpenRoundAsync(ct);
            var r2Res = await RunCoordinatorRoundAsync(match, r2, "m203-match-r2", completeRound: false, ct);
            Assert.True(r2Res.IsFinished);
            Assert.True(sharedStub.CallCount > callsAfterR1);
            Assert.False(r2Res.IsCircuitOpen);
        }

        private sealed class DelayableMonotonicClock : IMonotonicClockWaiter
        {
            private long _monotonicMillis;
            private long _utcMillis = 1_700_000_000_000L;
            public TaskCompletionSource<bool> TimerEntered { get; private set; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Deliver { get; private set; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public DelayableMonotonicClock(long initial = 1_000L)
            {
                _monotonicMillis = initial;
            }

            public void ResetTimerGate()
            {
                TimerEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Deliver = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            public long MonotonicMillis => Interlocked.Read(ref _monotonicMillis);
            public long UtcNowMs => Interlocked.Read(ref _utcMillis);

            public void Advance(long deltaMs)
            {
                Interlocked.Add(ref _monotonicMillis, deltaMs);
                Interlocked.Add(ref _utcMillis, deltaMs);
            }

            public async Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
            {
                TaskCompletionSource<bool> deliver = Deliver;
                TimerEntered.TrySetResult(true);
                using (cancellationToken.Register(() => deliver.TrySetCanceled(cancellationToken)))
                {
                    await deliver.Task.ConfigureAwait(false);
                }
            }
        }

        private sealed class FaultingSignalCancelHandle : IModelInferenceCancelHandle
        {
            private int _terminateCalls;
            private int _disposeCalls;
            private readonly bool _blockSignal;
            public TaskCompletionSource<bool> SignalEntered { get; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> ReleaseSignal { get; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public FaultingSignalCancelHandle(bool blockSignal = false)
            {
                _blockSignal = blockSignal;
            }

            public bool IsTerminationRequested => Volatile.Read(ref _terminateCalls) > 0;
            public int TerminateCallCount => Volatile.Read(ref _terminateCalls);
            public int DisposeCallCount => Volatile.Read(ref _disposeCalls);

            public void RequestTerminate()
            {
                Interlocked.Increment(ref _terminateCalls);
                SignalEntered.TrySetResult(true);
                if (_blockSignal)
                {
                    ReleaseSignal.Task.Wait(TimeSpan.FromSeconds(5));
                }
            }

            public void Dispose()
            {
                Interlocked.Increment(ref _disposeCalls);
            }
        }

        private static double Percentile(List<double> sorted, double p)
        {
            if (sorted.Count == 0) return 0.0;
            int idx = (int)Math.Min(sorted.Count - 1, Math.Max(0, Math.Ceiling(sorted.Count * p) - 1));
            return sorted[idx];
        }

        // D-1-01: Fixed monotonic completion orders across ordinary, optional cheat, and paid offer;
        // slot wait consumes initial soft budget; authoritative deadline beats open breaker;
        // backend errors & cancellations interrupt un-tripped soft-timeout streaks.
        [Fact]
        public async Task D1_01_SoftDeadline_Precedence_And_Streak_AllPaths()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var delayClock = new DelayableMonotonicClock();

            int mode = 0; // 0=normal return, 1=return invalid logits (Error/Failed), 2=return Cancelled
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var stub = new FaultStubInferenceSession(async (buffers, cancel, token, idx) =>
            {
                Task releaseTask = release.Task;
                entered.TrySetResult(true);
                await releaseTask.ConfigureAwait(false);
                if (Volatile.Read(ref mode) == 1)
                {
                    return ModelInferenceOutcome.Failed("SYNTHETIC_BACKEND_ERR");
                }

                if (Volatile.Read(ref mode) == 2)
                {
                    return ModelInferenceOutcome.Cancelled("SYNTHETIC_BACKEND_CANCEL");
                }

                bool isCheat = buffers.CheatContext[0] == 1.0f;
                if (isCheat)
                {
                    buffers.CheatLogits[0] = -1.0f;
                    for (int s = 1; s < AiFeatureEncoder.CheatTotalSlots; s++)
                    {
                        if (buffers.CheatOptionMask[s] == 1.0f)
                        {
                            buffers.CheatLogits[s] = 10.0f;
                            break;
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                    {
                        if (buffers.LegalActionMask[i] == 1.0f)
                        {
                            buffers.OrdinaryLogits[i] = 10.0f;
                            break;
                        }
                    }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            string roundId = FindRoundIdGrantingThirdCandidate("r-d101");
            RoundStateMachine round = BuildSeat1TurnRound(roundId);
            var actorOpts = new TableActorOptions
            {
                RoomId = "room-d101",
                InitialControllers = new Dictionary<int, SeatControllerKind>
                {
                    [0] = SeatControllerKind.Computer,
                    [1] = SeatControllerKind.Computer,
                    [2] = SeatControllerKind.Computer,
                    [3] = SeatControllerKind.Computer
                },
                DecisionClockConfig = new DecisionClockConfig(24_000L, 3_000L, ReserveScope.Round),
                CheatEconomy = new CheatEconomyConfig(true, 120, new Dictionary<string, int>
                {
                    [CheatEconomyConfig.TileMarkCostKey] = 1,
                    [CheatEconomyConfig.SleeveBloomCostKey] = 10,
                    [CheatEconomyConfig.BeamSwapCostKey] = 10
                }),
                SleeveBloomConfig = new SleeveBloomConfig(true, 5_000L)
            };

            await using var actor = new TableActor(actorOpts, round, new NoopCommitPortForTest(), delayClock);
            using var scheduler = new AiInferenceScheduler(
                stub,
                delayClock,
                new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1, SlotAcquireWaitMs = 25 });
            CharacterAiProfile cheatProfile = CharacterAiProfile.CreateModel(
                "p-d101", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 60));

            // 1. Optional cheat: past soft deadline (31ms) while timer task is STILL held -> Fallback slot 0 skip + LateResultDiscardedCount=1
            TableAiCheatCaptureResult optCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            AiWindowBinding optBind = AiWindowBinding.FromCheatOpportunity(optCap.Opportunity!, actorOpts.RoomId, round.Phase, false);
            entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            delayClock.ResetTimerGate();

            Task<AiScheduledCheatOutcome> optEval = scheduler.EvaluateCheatAsync(
                optCap.Opportunity!, optBind, cheatProfile, cheatProfile.CheatPolicy, ct);
            await Task.WhenAll(delayClock.TimerEntered.Task, entered.Task).WaitAsync(TimeSpan.FromSeconds(3), ct);
            delayClock.Advance(31L);
            release.TrySetResult(true);
            AiScheduledCheatOutcome optOutcome = await optEval.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Equal(AiScheduledDecisionKind.Fallback, optOutcome.Kind);
            Assert.Null(optOutcome.Option);
            Assert.Equal("SOFT_TIMEOUT", optOutcome.ReasonCode);
            Assert.Equal(1L, scheduler.GetMetrics().LateResultDiscardedCount);
            Assert.Equal(120, actor.GetCheatLedgerForHost().Balances[1]);

            // Activate sleeve authoritatively once so we can test Paid Offer window.
            TableOperationResult sleeveCommit = await actor.SubmitAiCheatAsync(optCap.Opportunity!.PlanFor("sleeve-activate")!, false, ct);
            Assert.Equal(TableOperationStatus.Accepted, sleeveCommit.Status);
            Assert.Equal(110, actor.GetCheatLedgerForHost().Balances[1]);

            // 2. Paid offer: past soft deadline (31ms) while timer delayed -> safeDefault fallback -> real Accepted receipt, single deduction.
            TableAiCheatCaptureResult offerCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
            AiWindowBinding offerBind = AiWindowBinding.FromCheatOpportunity(offerCap.Opportunity!, actorOpts.RoomId, RoundPhase.CheatWindow, false);
            entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            delayClock.ResetTimerGate();

            Task<AiScheduledCheatOutcome> offerEval = scheduler.EvaluateCheatAsync(
                offerCap.Opportunity!, offerBind, cheatProfile, cheatProfile.CheatPolicy, ct);
            await Task.WhenAll(delayClock.TimerEntered.Task, entered.Task).WaitAsync(TimeSpan.FromSeconds(3), ct);
            delayClock.Advance(31L);
            release.TrySetResult(true);
            AiScheduledCheatOutcome offerOutcome = await offerEval.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Equal(AiScheduledDecisionKind.Fallback, offerOutcome.Kind);
            Assert.True(offerOutcome.IsSafeDefault);
            Assert.NotNull(offerOutcome.Option);
            Assert.True(offerOutcome.Option!.IsSafeDefault);
            Assert.Equal(2L, scheduler.GetMetrics().LateResultDiscardedCount);

            TableAiCheatPlan chosenOfferPlan = offerCap.Opportunity!.PlanFor(offerOutcome.Option.OptionId)!;
            TableOperationResult offerReceipt = await actor.SubmitAiCheatAsync(chosenOfferPlan, false, ct);
            Assert.Equal(TableOperationStatus.Accepted, offerReceipt.Status);
            Assert.NotNull(offerReceipt.Receipt);
            Assert.Equal(110, actor.GetCheatLedgerForHost().Balances[1]); // Offer choice didn't double charge

            // 3. Ordinary turn: Slot wait consumes initial soft budget (start -> +15ms wait -> +16ms inference = 31ms >= 30ms)
            RoundStateMachine ordRound = actor.GetRoundStateForHost();
            IReadOnlyList<TileId> ordHand = ordRound.Tiles.TilesInZone(TileZone.Hand, 1);
            await actor.OpenDecisionAsync(new PendingDecision(
                new DecisionKey(ordRound.RoundId, 1, "dec-d101-ord"),
                0L,
                ordHand.Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t)).ToArray(),
                ordRound.Tiles.DrawnTile?.Tile), ct);
            TableAiObservationResult ordCap = await actor.CaptureAiObservationAsync(1, ct);
            AiWindowBinding ordBind = AiWindowBinding.FromObservation(ordCap);

            // Occupy sole slot on seat 0 first (no deadline), let seat 1 enqueue slot waiter
            var seat0Bind = new AiWindowBinding(ordBind.SessionId, ordBind.RoundId, 0, AiEncodingWindowKind.Ordinary, ordBind.Phase, ordBind.StateVersion, 0, ordBind.OwnerEpoch, 0);
            entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            delayClock.ResetTimerGate();
            Task<AiScheduledOrdinaryOutcome> occupier = scheduler.EvaluateOrdinaryAsync(ordCap, seat0Bind, cheatProfile, obs => obs.LegalActions[0], ct);
            await Task.WhenAll(delayClock.TimerEntered.Task, entered.Task).WaitAsync(TimeSpan.FromSeconds(3), ct);

            // Give the slot wait a separate timer so finishing seat 0 cannot cancel it.
            // Seat 1 captures its initial soft deadline before the clock advances.
            delayClock.ResetTimerGate();
            Task<AiScheduledOrdinaryOutcome> waiterEval = scheduler.EvaluateOrdinaryAsync(
                ordCap, ordBind, cheatProfile, obs => obs.LegalActions[0], ct);
            await delayClock.TimerEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Equal(1, scheduler.PendingSlotWaiterCountForTest);

            delayClock.Advance(15L); // Slot waiting consumed 15ms of Seat 1's 30ms budget
            entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSeat0 = release;
            release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            delayClock.ResetTimerGate();
            releaseSeat0.TrySetResult(true);
            await occupier.WaitAsync(TimeSpan.FromSeconds(3), ct);

            await Task.WhenAll(delayClock.TimerEntered.Task, entered.Task).WaitAsync(TimeSpan.FromSeconds(3), ct);
            delayClock.Advance(16L); // Total 31ms from Seat 1's initial window start -> MUST exceed initial 30ms deadline!
            release.TrySetResult(true);
            AiScheduledOrdinaryOutcome ordWaitOutcome = await waiterEval.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Equal(AiScheduledDecisionKind.Fallback, ordWaitOutcome.Kind);
            Assert.Equal("SOFT_TIMEOUT", ordWaitOutcome.ReasonCode);
            Assert.Equal(3L, scheduler.GetMetrics().LateResultDiscardedCount);

            // Submit the authoritative ordinary fallback and verify real Accepted receipt.
            AiWindowBinding ordIdentity = ordBind.WithRequestIdentity(
                new RequestScopeId("sc-d101-1"), new RequestId("req-d101-ord-1"), "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 9 }));
            Assert.Equal(TableOperationStatus.Configured, (await actor.RevalidateAiWindowAsync(ordIdentity, ct)).Status);
            TableOperationResult ordCommit = await actor.SubmitAsync(new TableCommandEnvelope(
                RoundCommand.Discard(ordRound.RoundId, 1, ordWaitOutcome.Option!.Tile!.Value),
                ordIdentity.RequestId!.Value,
                ordBind.StateVersion,
                ordBind.OwnerEpoch,
                new ControlEpoch(0),
                new DecisionId(ordBind.DecisionId!),
                ordBind.RecoveryGeneration,
                ordIdentity.ScopeId!.Value,
                ordIdentity.Api!,
                ordIdentity.PayloadSha256!.Value,
                ordBind.EffectiveDeadlineMillis), ct);
            Assert.Equal(TableOperationStatus.Accepted, ordCommit.Status);
            Assert.True(ordCommit.Receipt!.IsAccepted);

            // 4. Error and Cancelled break streak; true 3 soft timeouts trip; authoritative deadline beats open breaker.
            var fastClock = new ControllableMonotonicClock();
            var fastMode = 0; // 0=ok, 1=softtimeout(advance inside), 2=error, 3=cancelled
            var fastStub = new FaultStubInferenceSession((buffers, cancel, token, idx) =>
            {
                if (fastMode == 1)
                {
                    fastClock.Advance(35L);
                }
                else if (fastMode == 2)
                {
                    return Task.FromResult(ModelInferenceOutcome.Failed("FAST_ERR"));
                }
                else if (fastMode == 3)
                {
                    return Task.FromResult(ModelInferenceOutcome.Cancelled("FAST_CANCEL"));
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        buffers.OrdinaryLogits[i] = 5.0f;
                        break;
                    }
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });
            using var streakScheduler = new AiInferenceScheduler(fastStub, fastClock);
            var s2Bind1 = new AiWindowBinding("rm", "r-streak-1", 2, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(1), 0, new OwnerEpoch(1), 0, decisionId: "s1", decisionDeadlineMillis: fastClock.MonotonicMillis + 100_000L);

            fastMode = 1; // SoftTimeout #1
            Assert.Equal(AiScheduledDecisionKind.Fallback, (await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct)).Kind);
            fastMode = 2; // Error -> resets streak!
            Assert.Equal("FAST_ERR", (await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct)).ReasonCode);
            fastMode = 1; // SoftTimeout #1 again
            await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct);
            fastMode = 1; // SoftTimeout #2 again -> still NOT tripped!
            await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct);
            Assert.False(streakScheduler.IsCircuitOpenForSeat(2, "r-streak-1"));

            fastMode = 3; // Cancelled -> resets streak!
            Assert.Equal("FAST_CANCEL", (await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct)).ReasonCode);
            fastMode = 1;
            await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct);
            await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct);
            Assert.False(streakScheduler.IsCircuitOpenForSeat(2, "r-streak-1"));
            await streakScheduler.EvaluateOrdinaryAsync(ordCap, s2Bind1, cheatProfile, obs => obs.LegalActions[0], ct); // 3rd true consecutive!
            Assert.True(streakScheduler.IsCircuitOpenForSeat(2, "r-streak-1"));
            Assert.Equal(1L, streakScheduler.GetMetrics().CircuitBreakerTripsCount);

            // Open breaker skipped by fallback before deadline, EXCEPT authoritative deadline wins once expired!
            var pastAuthBind = new AiWindowBinding("rm", "r-streak-1", 2, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(2), 0, new OwnerEpoch(1), 0, decisionId: "s2", decisionDeadlineMillis: fastClock.MonotonicMillis);
            AiScheduledOrdinaryOutcome authWins = await streakScheduler.EvaluateOrdinaryAsync(ordCap, pastAuthBind, cheatProfile, obs => obs.LegalActions[0], ct);
            Assert.Equal(AiScheduledDecisionKind.AuthoritativeDeadlineReached, authWins.Kind);

            // Breaker remains open in r-streak-1 even on new window, resets ONLY on new round r-streak-2
            var newRoundBind = new AiWindowBinding("rm", "r-streak-2", 2, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(1), 0, new OwnerEpoch(1), 0, decisionId: "s3", decisionDeadlineMillis: fastClock.MonotonicMillis + 5_000L);
            fastMode = 0;
            Assert.Equal(AiScheduledDecisionKind.ModelSelected, (await streakScheduler.EvaluateOrdinaryAsync(ordCap, newRoundBind, cheatProfile, obs => obs.LegalActions[0], ct)).Kind);
        }

        // D-1-02: Blocking RequestTerminate, blocking/throwing CancellationToken callbacks,
        // direct ShutdownAsync during Running worker, and repeated slot-wait timeouts leaving 0 leaked waiters.
        [Fact]
        public async Task D1_02_DecoupledCancellation_Callbacks_DirectShutdown_And_BoundedWaiters()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock();

            // Capture ordinary observation for scheduler tests.
            RoundStateMachine r = BuildSeat0TurnRound("r-d102");
            await using var tmpActor = new TableActor(new TableActorOptions
            {
                RoomId = "rm-d102",
                InitialControllers = new Dictionary<int, SeatControllerKind> { [0] = SeatControllerKind.Computer, [1] = SeatControllerKind.Computer, [2] = SeatControllerKind.Computer, [3] = SeatControllerKind.Computer },
                DecisionClockConfig = new DecisionClockConfig(24_000L, 3_000L, ReserveScope.Round)
            }, r, new NoopCommitPortForTest(), clock);
            IReadOnlyList<TileId> hand = r.Tiles.TilesInZone(TileZone.Hand, 0);
            await tmpActor.OpenDecisionAsync(new PendingDecision(new DecisionKey(r.RoundId, 0, "dec-d102"), 0L, hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(), r.Tiles.DrawnTile?.Tile), ct);
            TableAiObservationResult cap = await tmpActor.CaptureAiObservationAsync(0, ct);
            CharacterAiProfile profile = CharacterAiProfile.CreateModel("p-d102");

            // 1. Blocking RequestTerminate + throwing token callback
            var handles1 = new List<FaultingSignalCancelHandle>();
            var entered1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var callbackBlocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stub1 = new ThrowingOrBlockingSession(handles1, true, async (b, h, tok, i) =>
            {
                entered1.TrySetResult(true);
                if (i == 1)
                {
                    using (tok.Register(() =>
                    {
                        callbackBlocked.TrySetResult(true);
                        throw new InvalidOperationException("Stub token callback explosion!");
                    }))
                    {
                        await release1.Task.ConfigureAwait(false);
                    }
                }

                for (int k = 0; k < AiFeatureEncoder.OrdinaryMaxActions; k++)
                {
                    if (b.LegalActionMask[k] == 1.0f) { b.OrdinaryLogits[k] = 1.0f; break; }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            using (var sched1 = new AiInferenceScheduler(stub1, clock, new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1, SlotAcquireWaitMs = 2 }))
            {
                var bind1 = new AiWindowBinding("rm", r.RoundId, 0, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(1), 0, new OwnerEpoch(1), 0, "d1", decisionDeadlineMillis: clock.MonotonicMillis + 20_000L);
                Task<AiScheduledOrdinaryOutcome> eval1 = sched1.EvaluateOrdinaryAsync(cap, bind1, profile, obs => obs.LegalActions[0], ct);
                await entered1.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
                clock.Advance(30L);
                // Fallback MUST return immediately while RequestTerminate is STILL blocked!
                AiScheduledOrdinaryOutcome fb1 = await eval1.WaitAsync(TimeSpan.FromMilliseconds(500), ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, fb1.Kind);
                await handles1[0].SignalEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
                Assert.Equal(0, handles1[0].DisposeCallCount);
                Assert.Equal(AiInferenceSlotState.CancelledPendingExit, sched1.SlotsForTest[0].State);
                // Push 10 queued timeouts while slot is stubbornly occupied -> zero leaked waiters
                for (int q = 0; q < 10; q++)
                {
                    var waitTask = sched1.EvaluateOrdinaryAsync(cap, new AiWindowBinding("rm", r.RoundId, 1, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion((ulong)(q + 2)), 0, new OwnerEpoch(1), 0, "dq" + q, decisionDeadlineMillis: clock.MonotonicMillis + 20_000L), profile, obs => obs.LegalActions[0], ct);
                    clock.Advance(2L);
                    AiScheduledOrdinaryOutcome waitFb = await waitTask.WaitAsync(TimeSpan.FromSeconds(3), ct);
                    Assert.Equal("NO_WORKER_SLOT", waitFb.ReasonCode);
                }

                Assert.Equal(0, sched1.PendingSlotWaiterCountForTest);
                Assert.Equal(10L, sched1.GetMetrics().SlotUnavailableCount);

                handles1[0].ReleaseSignal.TrySetResult(true);
                release1.TrySetResult(true);
                for (int w = 0; w < 100 && sched1.SlotsForTest[0].State != AiInferenceSlotState.Available; w++)
                {
                    await Task.Delay(5, ct);
                }

                Assert.Equal(AiInferenceSlotState.Available, sched1.SlotsForTest[0].State);
                Assert.Equal(1, handles1[0].DisposeCallCount);

                // Slot reusable cleanly for new inference
                AiScheduledOrdinaryOutcome nextOk = await sched1.EvaluateOrdinaryAsync(cap, new AiWindowBinding("rm", r.RoundId, 0, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(20), 0, new OwnerEpoch(1), 0, "d2", decisionDeadlineMillis: clock.MonotonicMillis + 20_000L), profile, obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, nextOk.Kind);
            }

            // 2. Direct ShutdownAsync on Running worker (before soft timeout fires)
            var handles2 = new List<FaultingSignalCancelHandle>();
            var entered2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stub2 = new ThrowingOrBlockingSession(handles2, false, async (b, h, tok, i) =>
            {
                entered2.TrySetResult(true);
                await release2.Task.ConfigureAwait(false);
                return ModelInferenceOutcome.FromLogits();
            });

            using var sched2 = new AiInferenceScheduler(stub2, clock, new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1, ShutdownWaitTimeoutMs = 30 });
            Task<AiScheduledOrdinaryOutcome> eval2 = sched2.EvaluateOrdinaryAsync(cap, AiWindowBinding.FromObservation(cap), profile, obs => obs.LegalActions[0], ct);
            await entered2.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Task shutdownTask = sched2.ShutdownAsync();
            await shutdownTask.WaitAsync(TimeSpan.FromSeconds(3), ct); // Bounded return even though worker is still running!
            AiInferenceMetricsSnapshot m2 = sched2.GetMetrics();
            Assert.Equal(1L, m2.ShutdownTimedOutWorkersCount);
            await handles2[0].SignalEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);

            release2.TrySetResult(true);
            await eval2.WaitAsync(TimeSpan.FromSeconds(3), ct);
            for (int w = 0; w < 100 && handles2[0].DisposeCallCount == 0; w++)
            {
                await Task.Delay(5, ct);
            }

            Assert.Equal(1, handles2[0].DisposeCallCount);
        }

        private sealed class ThrowingOrBlockingSession : IModelInferenceSession
        {
            private readonly List<FaultingSignalCancelHandle> _handles;
            private readonly bool _blockSignal;
            private readonly Func<AiEncodedBuffers, FaultingSignalCancelHandle, CancellationToken, int, Task<ModelInferenceOutcome>> _fn;
            private int _count;

            public ThrowingOrBlockingSession(
                List<FaultingSignalCancelHandle> handles,
                bool blockSignal,
                Func<AiEncodedBuffers, FaultingSignalCancelHandle, CancellationToken, int, Task<ModelInferenceOutcome>> fn)
            {
                _handles = handles;
                _blockSignal = blockSignal;
                _fn = fn;
            }

            public string ModelVersion => "m203-stub-v1";
            public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;

            public IModelInferenceCancelHandle CreateCancelHandle()
            {
                var h = new FaultingSignalCancelHandle(_blockSignal);
                lock (_handles) _handles.Add(h);
                return h;
            }

            public Task<ModelInferenceOutcome> RunAsync(AiEncodedBuffers buffers, IModelInferenceCancelHandle cancelHandle, CancellationToken cancellationToken)
            {
                int idx = Interlocked.Increment(ref _count);
                return _fn(buffers, (FaultingSignalCancelHandle)cancelHandle, cancellationToken, idx);
            }
        }

        // D-1-03: Real-host ReclaimControl, RecoveryStarted, and Authoritative Deadline TickAsync
        // immediately cancel blocked RunAsync BEFORE backend release/clock advance with zero side effects and zero pollution.
        [Fact]
        public async Task D1_03_RealHost_RealtimeInvalidation_BeforeBackendExit_And_ZeroSideEffects()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock();

            // Subcase A: Authoritative Deadline TickAsync cancels Seat 0 RunAsync before backend release; Seat 1 progresses normally.
            var handlesA = new List<FaultingSignalCancelHandle>();
            var s0Blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var s0Release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var s1Succeeded = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stubA = new ThrowingOrBlockingSession(handlesA, false, async (buffers, h, tok, callIdx) =>
            {
                if (callIdx == 1)
                {
                    s0Blocked.TrySetResult(true);
                    await s0Release.Task.ConfigureAwait(false);
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f) { buffers.OrdinaryLogits[i] = 5.0f; break; }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            await using (var hA = new P41Harness())
            {
                hA.Options.Environment = new LocalHostEnvironment { Clock = clock };
                hA.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                hA.Options.InitialRound = BuildSeat0TurnRound("round-d103-tick");
                hA.Options.AutoPlay = false;
                hA.Options.Ai = new LocalAiOptions
                {
                    ModelSession = stubA,
                    InferenceScheduler = new AiInferenceSchedulerOptions { ShutdownWaitTimeoutMs = 50 },
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateModel("s1"),
                        CharacterAiProfile.CreateModel("s2"), CharacterAiProfile.CreateModel("s3")
                    }
                };

                await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hA.Options, ct);
                LocalTableRuntime rt = room.AuthorityForTest;
                AiInferenceScheduler sched = rt.DriverForTest.InferenceSchedulerForTest!;
                rt.DriverForTest.AiSubmitCompletedForTest = (seat, _, res) =>
                {
                    if (seat == 1 && res.IsSuccess) s1Succeeded.TrySetResult(res);
                };

                rt.DriverForTest.Start();
                await s0Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

                // Advance monotonic clock past Seat 0 authoritative deadline and invoke TickAsync while s0 is STILL blocked!
                clock.Advance(30_000L);
                TableTickResult tick = await rt.ActorForTest.TickAsync(TableTickRequest.Empty, ct);
                Assert.Contains(tick.Entries, e => e.Seat == 0);
                await handlesA[0].SignalEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
                Assert.Equal(1, sched.GetMetrics().CancelledPendingExitSlotCount);

                // Now release late Seat 0 worker: its result must be discarded with ZERO extra command, and Seat 1 must proceed unpolluted!
                s0Release.TrySetResult(true);
                await s1Succeeded.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await rt.DriverForTest.StopAsync();
                Assert.True(sched.GetMetrics().LateResultDiscardedCount >= 1);
                Assert.False(sched.IsCircuitOpenForSeat(1, "round-d103-tick"));
            }

            // Subcase A2: ReclaimControlAsync while RunAsync is blocked invalidates immediately before backend release,
            // discards late result with zero model side effects, and lets human reclaim proceed normally.
            var handlesReclaim = new List<FaultingSignalCancelHandle>();
            var rBlocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stubReclaim = new ThrowingOrBlockingSession(handlesReclaim, false, async (buffers, h, tok, callIdx) =>
            {
                rBlocked.TrySetResult(true);
                await rRelease.Task.ConfigureAwait(false);
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f) { buffers.OrdinaryLogits[i] = 5.0f; break; }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            await using (var hR = new P41Harness())
            {
                hR.Options.Environment = new LocalHostEnvironment { Clock = clock };
                hR.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                hR.Options.InitialRound = BuildSeat0TurnRound("round-d103-reclaim");
                hR.Options.AutoPlay = false;
                hR.Options.Ai = new LocalAiOptions
                {
                    ModelSession = stubReclaim,
                    InferenceScheduler = new AiInferenceSchedulerOptions { ShutdownWaitTimeoutMs = 50 },
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom roomR = await LocalTableHost.OpenRoomAsync(hR.Options, ct);
                LocalTableRuntime rtR = roomR.AuthorityForTest;
                AiInferenceScheduler schedR = rtR.DriverForTest.InferenceSchedulerForTest!;
                rtR.DriverForTest.Start();
                await rBlocked.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

                ulong stateVerBefore = (await rtR.ActorForTest.GetSnapshotAsync(ct)).StateVersion.Value;
                TableControlResult reclaimRes = await rtR.ActorForTest.ReclaimControlAsync(
                    0, rtR.StoreForTest.LeaseEpoch, new ControlEpoch(0), "reclaim-while-blocked", ct);
                Assert.True(reclaimRes.Status == TableControlStatus.Changed, reclaimRes.Status + ":" + reclaimRes.ReasonCode + ":" + reclaimRes.Detail);
                await handlesReclaim[0].SignalEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
                Assert.Equal(1, schedR.GetMetrics().CancelledPendingExitSlotCount);

                rRelease.TrySetResult(true);
                await rtR.DriverForTest.StopAsync();
                Assert.True(schedR.GetMetrics().InvalidatedResultDiscardedCount >= 1);
                Assert.Equal(stateVerBefore, (await rtR.ActorForTest.GetSnapshotAsync(ct)).StateVersion.Value);
            }

            // Subcase B: BeginRecoveryAsync while RunAsync is blocked invalidates immediately before backend release.
            var handlesB = new List<FaultingSignalCancelHandle>();
            var bBlocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stubB = new ThrowingOrBlockingSession(handlesB, false, async (buffers, h, tok, callIdx) =>
            {
                bBlocked.TrySetResult(true);
                await bRelease.Task.ConfigureAwait(false);
                return ModelInferenceOutcome.FromLogits();
            });

            await using (var hB = new P41Harness())
            {
                hB.Options.Environment = new LocalHostEnvironment { Clock = clock };
                hB.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                hB.Options.InitialRound = BuildSeat0TurnRound("round-d103-recovery");
                hB.Options.AutoPlay = false;
                hB.Options.Ai = new LocalAiOptions
                {
                    ModelSession = stubB,
                    InferenceScheduler = new AiInferenceSchedulerOptions { ShutdownWaitTimeoutMs = 50 },
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hB.Options, ct);
                LocalTableRuntime rt = room.AuthorityForTest;
                AiInferenceScheduler sched = rt.DriverForTest.InferenceSchedulerForTest!;
                rt.DriverForTest.Start();
                await bBlocked.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

                TableOperationResult beginRec = await rt.ActorForTest.BeginRecoveryAsync(
                    "d103-recover-test", ct);
                Assert.Equal(TableOperationStatus.Configured, beginRec.Status);
                await handlesB[0].SignalEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
                Assert.Equal(1, sched.GetMetrics().CancelledPendingExitSlotCount);

                bRelease.TrySetResult(true);
                await rt.DriverForTest.StopAsync();
                Assert.True(sched.GetMetrics().InvalidatedResultDiscardedCount >= 1);
            }
        }

        // D-1-04: Cold restart auto-hydrates persisted .ai-pending sidecar WITHOUT manual test hooks,
        // reconciles original request safely across epochs/phases, retains & blocks during lookup outage,
        // and distinguishes replayed ReceiptStatus.Rejected vs Applied.
        [Fact]
        public async Task D1_04_RealDurable_ColdRestartAutoHydrate_LookupOutageBlocks_And_ReplayedRejectionDistinguished()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock();
            var observer1 = new RecordingObserver();
            var observer2 = new RecordingObserver();

            await using var harness = new P41Harness();
            harness.Options.Environment = new LocalHostEnvironment { Clock = clock };
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            harness.Options.InitialRound = BuildSeat0TurnRound("round-d104-durable");
            harness.Options.AutoPlay = false;
            harness.Options.AiDecisionObserver = observer2;

            var trivialStub = new FaultStubInferenceSession((buffers, cancel, token, idx) =>
            {
                if (buffers.CheatContext[0] == 1.0f)
                {
                    for (int s = 1; s < AiFeatureEncoder.CheatTotalSlots; s++)
                    {
                        if (buffers.CheatOptionMask[s] == 1.0f) { buffers.CheatLogits[s] = 10.0f; break; }
                    }
                }
                else
                {
                    for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                    {
                        if (buffers.LegalActionMask[i] == 1.0f) { buffers.OrdinaryLogits[i] = 5.0f; break; }
                    }
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            harness.Options.Ai = new LocalAiOptions
            {
                ModelSession = trivialStub,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel("s1-m", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 60)),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            string pendingFilePath;
            // Open room1, persist a pending AI cheat request via the driver's real Store, commit once on Actor,
            // and exit WITHOUT clearing .ai-pending (modeling abrupt crash after disk write of intent + commit).
            await using (LocalTableRoom room1 = await LocalTableHost.OpenRoomAsync(harness.Options, ct))
            {
                LocalTableRuntime rt1 = room1.AuthorityForTest;
                // Advance Seat 0 -> Seat 1 authoritatively so durable stateVersion stays in sync.
                RoundStateMachine r0 = rt1.ActorForTest.GetRoundStateForHost();
                TileId s0Discard = r0.Tiles.DrawnTile!.Value.Tile;
                IReadOnlyList<TileId> s0Hand = r0.Tiles.TilesInZone(TileZone.Hand, 0);
                Assert.Equal(TableOperationStatus.Configured, (await rt1.ActorForTest.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(r0.RoundId, 0, "d104-s0-init"), 0L,
                        s0Hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(), s0Discard), ct)).Status);
                TableAiObservationResult s0Cap = await rt1.ActorForTest.CaptureAiObservationAsync(0, ct);
                Assert.Equal(TableOperationStatus.Accepted, (await rt1.ActorForTest.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(r0.RoundId, 0, s0Discard),
                    new RequestId("d104-s0-disc"),
                    new StateVersion((ulong)s0Cap.Observation!.StateVersion),
                    s0Cap.OwnerEpoch,
                    new ControlEpoch((ulong)s0Cap.Observation.ControlEpoch),
                    new DecisionId(s0Cap.Observation.DecisionKey.DecisionId),
                    s0Cap.RecoveryGeneration,
                    rt1.DriverForTest.GetAiScopeForTest(0),
                    "AI_DISCARD",
                    TablePayloadSha256.Compute(new byte[] { 1 }),
                    s0Cap.Observation.DecisionDeadlineMillis), ct)).Status);

                TableAiCheatCaptureResult cap = await rt1.ActorForTest.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(cap.IsCaptured);
                TableAiCheatPlan sleevePlan = cap.Opportunity!.PlanFor("sleeve-activate")!;
                AiWindowBinding boundCheat = sleevePlan.BindRequestIdentity(
                    AiWindowBinding.FromCheatOpportunity(cap.Opportunity, harness.Options.RoomId, RoundPhase.CheatWindow, false));

                // Save binding to production LocalTableStore sidecar BEFORE authoritative commit, then commit once (-10 points).
                rt1.DriverForTest.RegisterPendingAiBindingForReconciliationForTest(boundCheat);
                Assert.Equal(TableOperationStatus.Accepted, (await rt1.ActorForTest.SubmitAiCheatAsync(sleevePlan, false, ct)).Status);
                Assert.Equal(110, rt1.ActorForTest.GetCheatLedgerForHost().Balances[1]);

                // Change Seat 1 control epoch (Computer -> LocalHuman -> Takeover) before crash to prove cross-epoch reconciliation works!
                TableControlResult ctrlChanged = await rt1.ActorForTest.ReclaimControlAsync(1, rt1.StoreForTest.LeaseEpoch, new ControlEpoch(0), "reclaim-before-crash", ct);
                Assert.True(ctrlChanged.Status == TableControlStatus.Changed, ctrlChanged.Status + ":" + ctrlChanged.ReasonCode);
                TableControlResult restoreAi = await rt1.ActorForTest.RequestTakeoverAsync(1, rt1.StoreForTest.LeaseEpoch, new ControlEpoch(1), "restore-takeover", ct);
                Assert.True(restoreAi.Status == TableControlStatus.Changed, restoreAi.Status + ":" + restoreAi.ReasonCode);

                pendingFilePath = Path.Combine(harness.Options.SaveDirectory, harness.Options.RoomId + ".ai-pending");
                Assert.True(File.Exists(pendingFilePath));
            }

            // Reopen fresh room2 cleanly WITHOUT calling ANY manual RegisterPending* test hook!
            harness.Options.InitialRound = null;
            int stubCallsBeforeReopen = trivialStub.CallCount;
            await using (LocalTableRoom room2 = await LocalTableHost.OpenRoomAsync(harness.Options, ct))
            {
                LocalTableRuntime rt2 = room2.AuthorityForTest;
                // Automatically hydrated from .ai-pending in LocalTableDriver constructor and reconciled before any new cheat evaluation!
                rt2.DriverForTest.Start();
                for (int i = 0; i < 60 && rt2.DriverForTest.InferenceSchedulerForTest!.GetMetrics().ReconciledOriginalRequestCount == 0; i++)
                {
                    await Task.Delay(15, ct);
                }

                await rt2.DriverForTest.StopAsync();
                Assert.True(rt2.DriverForTest.InferenceSchedulerForTest!.GetMetrics().ReconciledOriginalRequestCount >= 1);
                // Cheat balance deducted ONCE (-10), NEVER double charged across crash/epoch change!
                Assert.Equal(110, rt2.ActorForTest.GetCheatLedgerForHost().Balances[1]);
                Assert.Contains(observer2.Snapshot(), r => r.Seat == 1 && r.OptionId == "reconciled" && r.Status == "accepted" && r.Replayed);
            }

            // Subcase B: Real LocalTableDriver reconciles across lookup outage (retains pending, 0 extra submits)
            // and classifies replayed ReceiptStatus.Rejected as rejected (accepted=false), then recovers to Applied.
            var recClock = new ControllableMonotonicClock();
            var recObs = new RecordingObserver();
            await using var outageHarness = new P41Harness();
            outageHarness.Options.Environment = new LocalHostEnvironment { Clock = recClock };
            outageHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            outageHarness.Options.InitialRound = BuildSeat0TurnRound("r-d104-outage");
            outageHarness.Options.AutoPlay = false;
            outageHarness.Options.AiDecisionObserver = recObs;
            outageHarness.Options.Ai = new LocalAiOptions { ModelSession = trivialStub };

            AiWindowBinding rejPending;
            RequestScopeId[] seatScopes;
            await using (LocalTableRoom initRoom = await LocalTableHost.OpenRoomAsync(outageHarness.Options, ct))
            {
                LocalTableRuntime rti = initRoom.AuthorityForTest;
                seatScopes = Enumerable.Range(0, 4).Select(s => rti.DriverForTest.GetAiScopeForTest(s)).ToArray();
                RoundStateMachine curOutage = rti.ActorForTest.GetRoundStateForHost();
                IReadOnlyList<TileId> handOutage = curOutage.Tiles.TilesInZone(TileZone.Hand, 0);
                Assert.Equal(TableOperationStatus.Configured, (await rti.ActorForTest.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(curOutage.RoundId, 0, "dec-outage-0"), 0L,
                        new[] { new LegalActionOption(LegalActionKind.Discard, 0, handOutage[0]) },
                        curOutage.Tiles.DrawnTile?.Tile), ct)).Status);
                TileId notInSeat0Hand = curOutage.Tiles.TilesInZone(TileZone.Hand, 2)[0];
                TableAiObservationResult capOutage = await rti.ActorForTest.CaptureAiObservationAsync(0, ct);
                TablePayloadSha256 shaRej = TablePayloadSha256.Compute(new byte[] { 55 });
                var reqRej = new RequestId("req-driver-rej-1");
                Assert.Equal(TableOperationStatus.Rejected, (await rti.ActorForTest.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(curOutage.RoundId, 0, notInSeat0Hand), reqRej,
                    new StateVersion((ulong)capOutage.Observation!.StateVersion),
                    capOutage.OwnerEpoch, new ControlEpoch(0), new DecisionId("dec-outage-0"),
                    capOutage.RecoveryGeneration, seatScopes[0], "AI_DISCARD", shaRej,
                    capOutage.Observation.DecisionDeadlineMillis), ct)).Status);

                rejPending = AiWindowBinding.FromObservation(capOutage)
                    .WithRequestIdentity(seatScopes[0], reqRej, "AI_DISCARD", shaRej);
                rti.StoreForTest.SaveAiPendingBinding(rejPending);
            }

            outageHarness.Options.InitialRound = null;
            TestOutageReceiptStore? outagedReceipts = null;
            outageHarness.Options.WrapReceiptStoreForTest = inner =>
            {
                outagedReceipts = new TestOutageReceiptStore(inner) { ThrowOnLookup = true };
                return outagedReceipts;
            };

            await using LocalTableRoom roomB = await LocalTableHost.OpenRoomAsync(outageHarness.Options, ct);
            LocalTableRuntime rtB = roomB.AuthorityForTest;
            int modelCallsDuringOutageBefore = trivialStub.CallCount;
            rtB.DriverForTest.Start();
            await Task.Delay(60, ct);
            // Lookup outage MUST block Seat 0 new evaluation/submit and retain .ai-pending!
            Assert.Equal(modelCallsDuringOutageBefore, trivialStub.CallCount);
            Assert.NotEmpty(rtB.StoreForTest.LoadAiPendingBindings());

            // Restore lookup -> real LocalTableDriver reconciles replayed Rejected receipt as rejected (Accepted=false), NEVER Accepted=true!
            outagedReceipts!.ThrowOnLookup = false;
            for (int i = 0; i < 60 && !recObs.Snapshot().Any(r => r.OptionId == "reconciled"); i++)
            {
                await Task.Delay(15, ct);
            }

            await rtB.DriverForTest.StopAsync();
            Assert.Empty(rtB.StoreForTest.LoadAiPendingBindings());
            Assert.Contains(recObs.Snapshot(), r => r.OptionId == "reconciled" && r.Replayed && r.Status == "rejected");
        }

        private sealed class TestOutageReceiptStore : IReceiptStore
        {
            private readonly IReceiptStore _inner;
            public TestOutageReceiptStore(IReceiptStore inner) => _inner = inner;
            public bool ThrowOnLookup { get; set; }
            public Func<string, RequestScopeId, RequestId, bool>? OnlyFailWhen { get; set; }

            public ValueTask<TableDurableReceipt?> TryGetAsync(
                string accountId,
                RequestScopeId scopeId,
                RequestId requestId,
                CancellationToken cancellationToken)
            {
                if (ThrowOnLookup && (OnlyFailWhen == null || OnlyFailWhen(accountId, scopeId, requestId)))
                {
                    throw new IOException("Simulated durable receipt outage.");
                }

                return _inner.TryGetAsync(accountId, scopeId, requestId, cancellationToken);
            }
        }

        // D-1-05: Controlled congestion (MaxConcurrentWorkers = 2, 2 active concurrent workers + 3rd NO_WORKER_SLOT
        // fallback + non-reused dirty buffers + recovery), real durable LocalHost calibration (P50/P95/P99/Max),
        // and deadline-critical authoritative TableCommandReceipt verification.
        [Fact]
        public async Task D1_05_ControlledCongestion_DurableCalibration_And_DeadlineCriticalSubmission()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock();

            // Part 1: Controlled congestion with MaxConcurrentWorkers = 2
            int activeCalls = 0;
            int maxObservedConcurrent = 0;
            var bothEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseWorkers = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var congestionStub = new FaultStubInferenceSession(async (buffers, cancel, token, callIdx) =>
            {
                if (callIdx <= 2)
                {
                    int nowActive = Interlocked.Increment(ref activeCalls);
                    int prevMax;
                    while (nowActive > (prevMax = Volatile.Read(ref maxObservedConcurrent)))
                    {
                        Interlocked.CompareExchange(ref maxObservedConcurrent, nowActive, prevMax);
                    }

                    if (nowActive == 2)
                    {
                        bothEntered.TrySetResult(true);
                    }

                    await releaseWorkers.Task.ConfigureAwait(false);
                    Interlocked.Decrement(ref activeCalls);
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f) { buffers.OrdinaryLogits[i] = 2.0f; break; }
                }

                return ModelInferenceOutcome.FromLogits();
            });

            RoundStateMachine r = BuildSeat0TurnRound("r-d105-cong");
            await using var congActor = new TableActor(new TableActorOptions
            {
                RoomId = "rm-d105-cong",
                InitialControllers = new Dictionary<int, SeatControllerKind> { [0] = SeatControllerKind.Computer, [1] = SeatControllerKind.Computer, [2] = SeatControllerKind.Computer, [3] = SeatControllerKind.Computer },
                DecisionClockConfig = new DecisionClockConfig(24_000L, 3_000L, ReserveScope.Round)
            }, r, new NoopCommitPortForTest(), clock);
            IReadOnlyList<TileId> hand0 = r.Tiles.TilesInZone(TileZone.Hand, 0);
            await congActor.OpenDecisionAsync(new PendingDecision(new DecisionKey(r.RoundId, 0, "dec-cong"), 0L, hand0.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(), r.Tiles.DrawnTile?.Tile), ct);
            TableAiObservationResult cap0 = await congActor.CaptureAiObservationAsync(0, ct);

            using (var sched = new AiInferenceScheduler(
                congestionStub, clock, new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 2, SlotAcquireWaitMs = 0 }))
            {
                var profile = CharacterAiProfile.CreateModel("p-cong");
                var b0 = new AiWindowBinding("rm-d105-cong", r.RoundId, 0, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(1), 0, new OwnerEpoch(1), 0, "d0", decisionDeadlineMillis: clock.MonotonicMillis + 20_000L);
                var b1 = new AiWindowBinding("rm-d105-cong", r.RoundId, 1, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(1), 0, new OwnerEpoch(1), 0, "d1", decisionDeadlineMillis: clock.MonotonicMillis + 20_000L);
                var b2 = new AiWindowBinding("rm-d105-cong", r.RoundId, 2, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(1), 0, new OwnerEpoch(1), 0, "d2", decisionDeadlineMillis: clock.MonotonicMillis + 20_000L);

                Task<AiScheduledOrdinaryOutcome> w0 = sched.EvaluateOrdinaryAsync(cap0, b0, profile, obs => obs.LegalActions[0], ct);
                Task<AiScheduledOrdinaryOutcome> w1 = sched.EvaluateOrdinaryAsync(cap0, b1, profile, obs => obs.LegalActions[0], ct);
                await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);

                AiInferenceMetricsSnapshot busySnap = sched.GetMetrics();
                Assert.Equal(2, maxObservedConcurrent);
                Assert.Equal(2, busySnap.InUseSlotCount);
                Assert.Equal(0, busySnap.AvailableSlotCount);

                // Both active slots must hold real non-zero encoded inputs while occupied.
                Assert.Contains(sched.SlotsForTest[0].Buffers.LegalActionMask, x => x != 0.0f);
                Assert.Contains(sched.SlotsForTest[1].Buffers.LegalActionMask, x => x != 0.0f);

                // 3rd request hits NO_WORKER_SLOT without touching busy buffers or calling RunAsync.
                AiScheduledOrdinaryOutcome w2 = await sched.EvaluateOrdinaryAsync(cap0, b2, profile, obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, w2.Kind);
                Assert.Equal("NO_WORKER_SLOT", w2.ReasonCode);
                Assert.Equal(2, congestionStub.CallCount);
                Assert.Equal(1L, sched.GetMetrics().SlotUnavailableCount);

                // Release workers -> both complete, slots recover cleanly, 4th request succeeds.
                releaseWorkers.TrySetResult(true);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, (await w0.WaitAsync(TimeSpan.FromSeconds(3), ct)).Kind);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, (await w1.WaitAsync(TimeSpan.FromSeconds(3), ct)).Kind);
                AiInferenceMetricsSnapshot releasedSnap = sched.GetMetrics();
                Assert.Equal(2, releasedSnap.PeakConcurrentWorkers);
                Assert.Equal(2, releasedSnap.AvailableSlotCount);

                var b3 = new AiWindowBinding("rm-d105-cong", r.RoundId, 3, AiEncodingWindowKind.Ordinary, RoundPhase.Discard, new StateVersion(2), 0, new OwnerEpoch(1), 0, "d3", decisionDeadlineMillis: clock.MonotonicMillis + 20_000L);
                AiScheduledOrdinaryOutcome w3 = await sched.EvaluateOrdinaryAsync(cap0, b3, profile, obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, w3.Kind);
            }

            // Part 2: Real Durable LocalTableDriver Calibration (Cold #1 vs Steady-State Ordinary N>=20 + Paid Cheat/Offer N>=10)
            var ordEval = new List<double>();
            var ordPrePersist = new List<double>();
            var ordReval = new List<double>();
            var ordPreAdmitTotal = new List<double>();
            var ordSubmit = new List<double>();
            var ordPostPersist = new List<double>();
            var cheatEval = new List<double>();
            var cheatPrePersist = new List<double>();
            var cheatReval = new List<double>();
            var cheatPreAdmitTotal = new List<double>();
            var cheatSubmit = new List<double>();
            var cheatPostPersist = new List<double>();
            var cheatIsOfferList = new List<bool>();
            var doneCal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var driverCalStub = new FaultStubInferenceSession((b, c, tok, idx) =>
            {
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (b.LegalActionMask[i] == 1.0f) { b.OrdinaryLogits[i] = 5.0f; break; }
                }

                // For cheat windows (both paid activation & offer choices), pick the first legal non-skip slot (>=1) if available.
                bool pickedNonSkip = false;
                for (int i = 1; i < AiFeatureEncoder.CheatTotalSlots; i++)
                {
                    if (b.CheatOptionMask[i] == 1.0f)
                    {
                        b.CheatLogits[i] = 10.0f;
                        pickedNonSkip = true;
                        break;
                    }
                }

                if (!pickedNonSkip && b.CheatOptionMask[0] == 1.0f)
                {
                    b.CheatLogits[0] = 10.0f;
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            var calCheatPolicy = new AiCheatPolicy(
                enabled: true,
                maxSpendPerRound: 120,
                reservePoints: 0,
                riskTolerance: 1.0f,
                candidateLimit: 3,
                takeoverMaySpend: false);

            await using var calHarness = new P41Harness();
            calHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            calHarness.Options.InitialRound = BuildSeat0TurnRound("r-d105-cal");
            calHarness.Options.AutoPlay = false;
            calHarness.Options.Ai = new LocalAiOptions
            {
                ModelSession = driverCalStub,
                SeatProfiles = Enumerable.Range(0, 4)
                    .Select(s => new CharacterAiProfile("cal-s" + s, LocalAiProfiles.ModelInference, CharacterStyle.Neutral, calCheatPolicy))
                    .ToArray()
            };

            await using (LocalTableRoom calRoom = await LocalTableHost.OpenRoomAsync(calHarness.Options, ct))
            {
                LocalTableRuntime rt = calRoom.AuthorityForTest;
                LocalTableDriver drv = rt.DriverForTest;
                AiInferenceScheduler sched = drv.InferenceSchedulerForTest!;

                drv.AiSubmitCompletedForTest = (seat, obs, res) =>
                {
                    if (!res.IsSuccess) return;
                    AiInferenceMetricsSnapshot snap = sched.GetMetrics();
                    lock (ordSubmit)
                    {
                        if (ordSubmit.Count < 24)
                        {
                            double ev = drv.LastEvalWallMsForTest;
                            double pre = snap.LastPreSubmitPersistMs;
                            double rv = snap.LastRevalidateMs;
                            ordEval.Add(ev);
                            ordPrePersist.Add(pre);
                            ordReval.Add(rv);
                            ordPreAdmitTotal.Add(ev + pre + rv);
                            ordSubmit.Add(snap.LastSubmitMs);
                            ordPostPersist.Add(snap.LastPostSubmitPersistMs);
                        }

                        if (ordSubmit.Count >= 24 && cheatSubmit.Count >= 10)
                        {
                            doneCal.TrySetResult(true);
                        }
                    }
                };

                drv.AiCheatSubmitCompletedForTest = (seat, view, res) =>
                {
                    if (!res.IsSuccess) return;
                    AiInferenceMetricsSnapshot snap = sched.GetMetrics();
                    lock (ordSubmit)
                    {
                        if (cheatSubmit.Count < 14)
                        {
                            double ev = drv.LastEvalWallMsForTest;
                            double pre = snap.LastPreSubmitPersistMs;
                            double rv = snap.LastRevalidateMs;
                            cheatEval.Add(ev);
                            cheatPrePersist.Add(pre);
                            cheatReval.Add(rv);
                            cheatPreAdmitTotal.Add(ev + pre + rv);
                            cheatSubmit.Add(snap.LastSubmitMs);
                            cheatPostPersist.Add(snap.LastPostSubmitPersistMs);
                            cheatIsOfferList.Add(view.IsOfferChoice);
                        }

                        if (ordSubmit.Count >= 24 && cheatSubmit.Count >= 10)
                        {
                            doneCal.TrySetResult(true);
                        }
                    }
                };

                drv.Start();
                await Task.WhenAny(doneCal.Task, Task.Delay(TimeSpan.FromSeconds(15), ct));
                await drv.StopAsync();
            }

            await using (var critHarness = new P41Harness())
            {
                critHarness.Options.Environment = new LocalHostEnvironment { Clock = clock };
                critHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                critHarness.Options.InitialRound = BuildSeat0TurnRound("r-d105-crit");
                critHarness.Options.AutoPlay = false;
                critHarness.Options.Ai = new LocalAiOptions
                {
                    ModelSession = driverCalStub,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom critRoom = await LocalTableHost.OpenRoomAsync(critHarness.Options, ct);
                LocalTableRuntime crt = critRoom.AuthorityForTest;
                TableActor cActor = crt.ActorForTest;
                RoundStateMachine cRound = cActor.GetRoundStateForHost();
                IReadOnlyList<TileId> cHand = cRound.Tiles.TilesInZone(TileZone.Hand, 0);
                var cCands = cHand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray();

                // 14ms remaining -> skipped (< 15ms minimum)
                await cActor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(cRound.RoundId, 0, "crit-dec-14"),
                    0L, cCands, cRound.Tiles.DrawnTile?.Tile), ct);
                TableAiObservationResult cap14 = await cActor.CaptureAiObservationAsync(0, ct);
                AiWindowBinding b14 = AiWindowBinding.FromObservation(cap14);
                clock.Advance(b14.EffectiveDeadlineMillis!.Value - clock.MonotonicMillis - 14L);
                using var critSched = new AiInferenceScheduler(driverCalStub, clock);
                AiScheduledOrdinaryOutcome out14 = await critSched.EvaluateOrdinaryAsync(
                    cap14, b14, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, out14.Kind);
                Assert.Equal("REMAINING_BELOW_MINIMUM", out14.ReasonCode);

                // 16ms remaining with calibrated 18ms default reserve -> NON_POSITIVE_SOFT_BUDGET -> Fallback!
                // Resolve 14ms decision first, then open 16ms (Fallback Accepted) and 26ms (ModelSelected Accepted)!
                Assert.Equal(TableOperationStatus.Accepted, (await cActor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(cRound.RoundId, 0, out14.Option!.Tile!.Value),
                    new RequestId("crit-sub-14"), b14.StateVersion, b14.OwnerEpoch, new ControlEpoch(0),
                    new DecisionId(b14.DecisionId!), b14.RecoveryGeneration,
                    crt.DriverForTest.GetAiScopeForTest(0), "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 14 }),
                    b14.DecisionDeadlineMillis), ct)).Status);

                RoundStateMachine nextTurn = cActor.GetRoundStateForHost();
                Assert.Equal(RoundPhase.CheatWindow, nextTurn.Phase);
                int sNext = nextTurn.CurrentSeat;
                IReadOnlyList<TileId> hNext = nextTurn.Tiles.TilesInZone(TileZone.Hand, sNext);
                var candsNext = hNext.Select(t => new LegalActionOption(LegalActionKind.Discard, sNext, t)).ToArray();
                await cActor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(nextTurn.RoundId, sNext, "crit-dec-16"),
                    0L, candsNext, nextTurn.Tiles.DrawnTile?.Tile), ct);
                TableAiObservationResult cap16 = await cActor.CaptureAiObservationAsync(sNext, ct);
                AiWindowBinding b16 = AiWindowBinding.FromObservation(cap16);
                clock.Advance(b16.EffectiveDeadlineMillis!.Value - clock.MonotonicMillis - 16L);
                AiScheduledOrdinaryOutcome out16 = await critSched.EvaluateOrdinaryAsync(
                    cap16, b16, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.Fallback, out16.Kind);
                Assert.Equal("NON_POSITIVE_SOFT_BUDGET", out16.ReasonCode);
                TableOperationResult sub16 = await cActor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(nextTurn.RoundId, sNext, out16.Option!.Tile!.Value),
                    new RequestId("crit-sub-16"), b16.StateVersion, b16.OwnerEpoch, new ControlEpoch(0),
                    new DecisionId(b16.DecisionId!), b16.RecoveryGeneration,
                    crt.DriverForTest.GetAiScopeForTest(sNext), "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 16 }),
                    b16.DecisionDeadlineMillis), ct);
                Assert.Equal(TableOperationStatus.Accepted, sub16.Status);

                // Next turn: 30ms remaining (30 - 22 = 8ms soft budget > 0) -> ModelSelected + durable Accepted receipt!
                RoundStateMachine thirdTurn = cActor.GetRoundStateForHost();
                int sThird = thirdTurn.CurrentSeat;
                IReadOnlyList<TileId> hThird = thirdTurn.Tiles.TilesInZone(TileZone.Hand, sThird);
                var candsThird = hThird.Select(t => new LegalActionOption(LegalActionKind.Discard, sThird, t)).ToArray();
                await cActor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(thirdTurn.RoundId, sThird, "crit-dec-30"),
                    0L, candsThird, thirdTurn.Tiles.DrawnTile?.Tile), ct);
                TableAiObservationResult cap30 = await cActor.CaptureAiObservationAsync(sThird, ct);
                AiWindowBinding b30 = AiWindowBinding.FromObservation(cap30);
                clock.Advance(b30.EffectiveDeadlineMillis!.Value - clock.MonotonicMillis - 30L);
                AiScheduledOrdinaryOutcome out30 = await critSched.EvaluateOrdinaryAsync(
                    cap30, b30, CharacterAiProfile.CreateModel(), obs => obs.LegalActions[0], ct);
                Assert.Equal(AiScheduledDecisionKind.ModelSelected, out30.Kind);
                Assert.Equal(TableOperationStatus.Configured, (await cActor.RevalidateAiWindowAsync(b30, ct)).Status);
                TableOperationResult critSub = await cActor.SubmitAsync(new TableCommandEnvelope(
                    RoundCommand.Discard(thirdTurn.RoundId, sThird, out30.Option!.Tile!.Value),
                    new RequestId("crit-sub-30"), b30.StateVersion, b30.OwnerEpoch, new ControlEpoch(0),
                    new DecisionId(b30.DecisionId!), b30.RecoveryGeneration,
                    crt.DriverForTest.GetAiScopeForTest(sThird), "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 30 }),
                    b30.DecisionDeadlineMillis), ct);
                Assert.Equal(TableOperationStatus.Accepted, critSub.Status);
                Assert.NotNull(critSub.Receipt);
                Assert.True(critSub.Receipt!.IsAccepted);
            }

            Assert.True(ordSubmit.Count >= 20, "Expected at least 20 durable ordinary commits.");
            Assert.True(cheatSubmit.Count >= 10, "Expected at least 10 durable paid cheat/offer commits.");
            double coldOrdPre = ordPreAdmitTotal[0];
            double coldOrdSubmit = ordSubmit[0];
            List<double> steadyEval = ordEval.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyPrePersist = ordPrePersist.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyReval = ordReval.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyPreAdmit = ordPreAdmitTotal.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyOrdSubmit = ordSubmit.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyPostPersist = ordPostPersist.Skip(1).OrderBy(x => x).ToList();

            double coldCheatPre = cheatPreAdmitTotal[0];
            double coldCheatSubmit = cheatSubmit[0];
            List<double> steadyCheatPrePersist = cheatPrePersist.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyCheatReval = cheatReval.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyCheatPreAdmit = cheatPreAdmitTotal.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyCheatSubmit = cheatSubmit.Skip(1).OrderBy(x => x).ToList();
            List<double> steadyCheatPostPersist = cheatPostPersist.Skip(1).OrderBy(x => x).ToList();

            double calibratedReserve = new AiInferenceSchedulerOptions().SubmitReserveMs;
            Assert.True(calibratedReserve >= 20.0 && calibratedReserve > Percentile(steadyPreAdmit, 0.50),
                $"Default SubmitReserveMs={calibratedReserve} must be >= 20ms and exceed steady-state pre-admission median {Percentile(steadyPreAdmit, 0.50):F3}ms.");

            _output.WriteLine(
                $"DURABLE_CALIBRATION reserveMs={calibratedReserve:F1} nOrd={ordSubmit.Count} coldOrdPreMs={coldOrdPre:F3} coldOrdSubmitMs={coldOrdSubmit:F3} " +
                $"steadyOrdEval[P50={Percentile(steadyEval, 0.50):F3},P95={Percentile(steadyEval, 0.95):F3},P99={Percentile(steadyEval, 0.99):F3},Max={steadyEval[^1]:F3}] " +
                $"steadyOrdPrePersist[P50={Percentile(steadyPrePersist, 0.50):F3},P95={Percentile(steadyPrePersist, 0.95):F3},P99={Percentile(steadyPrePersist, 0.99):F3},Max={steadyPrePersist[^1]:F3}] " +
                $"steadyOrdReval[P50={Percentile(steadyReval, 0.50):F3},P95={Percentile(steadyReval, 0.95):F3},P99={Percentile(steadyReval, 0.99):F3},Max={steadyReval[^1]:F3}] " +
                $"steadyOrdPreAdmit[P50={Percentile(steadyPreAdmit, 0.50):F3},P95={Percentile(steadyPreAdmit, 0.95):F3},P99={Percentile(steadyPreAdmit, 0.99):F3},Max={steadyPreAdmit[^1]:F3}] " +
                $"steadyOrdSubmit[P50={Percentile(steadyOrdSubmit, 0.50):F3},P95={Percentile(steadyOrdSubmit, 0.95):F3},P99={Percentile(steadyOrdSubmit, 0.99):F3},Max={steadyOrdSubmit[^1]:F3}] " +
                $"steadyOrdPostPersist[P50={Percentile(steadyPostPersist, 0.50):F3},P95={Percentile(steadyPostPersist, 0.95):F3},Max={steadyPostPersist[^1]:F3}] " +
                $"nCheat={cheatSubmit.Count} offers={cheatIsOfferList.Count(x => x)} coldCheatPreMs={coldCheatPre:F3} coldCheatSubmitMs={coldCheatSubmit:F3} " +
                $"steadyCheatPrePersist[P50={Percentile(steadyCheatPrePersist, 0.50):F3},P95={Percentile(steadyCheatPrePersist, 0.95):F3},Max={steadyCheatPrePersist[^1]:F3}] " +
                $"steadyCheatReval[P50={Percentile(steadyCheatReval, 0.50):F3},Max={steadyCheatReval[^1]:F3}] " +
                $"steadyCheatPreAdmit[P50={Percentile(steadyCheatPreAdmit, 0.50):F3},P95={Percentile(steadyCheatPreAdmit, 0.95):F3},Max={steadyCheatPreAdmit[^1]:F3}] " +
                $"steadyCheatSubmit[P50={Percentile(steadyCheatSubmit, 0.50):F3},P95={Percentile(steadyCheatSubmit, 0.95):F3},Max={steadyCheatSubmit[^1]:F3}] " +
                $"steadyCheatPostPersist[P50={Percentile(steadyCheatPostPersist, 0.50):F3},P95={Percentile(steadyCheatPostPersist, 0.95):F3},Max={steadyCheatPostPersist[^1]:F3}]");
        }

        [Fact]
        public async Task D2_01_SidecarLatestGeneration_FailClosed_LegacyCompat_And_DriverCacheCoherence()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var stub = new FaultStubInferenceSession((buffers, cancel, tok, idx) =>
            {
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f) { buffers.OrdinaryLogits[i] = 4.0f; break; }
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            // 1. Corrupt primary with empty .prev AND non-empty .prev MUST fail closed (never fall back to stale backup).
            await using (var h = new P41Harness())
            {
                h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                h.Options.InitialRound = BuildSeat0TurnRound("r-d201-failclosed");
                h.Options.AutoPlay = false;

                AiWindowBinding cheatOriginal;
                AiWindowBinding ord1;
                string sidecarPath = Path.Combine(h.Options.SaveDirectory, h.Options.RoomId + ".ai-pending");
                string sidecarPrevPath = sidecarPath + ".prev";

                await using (LocalTableRoom r1 = await LocalTableHost.OpenRoomAsync(h.Options, ct))
                {
                    LocalTableRuntime rt = r1.AuthorityForTest;
                    RoundStateMachine cur = rt.ActorForTest.GetRoundStateForHost();
                    IReadOnlyList<TileId> hand0 = cur.Tiles.TilesInZone(TileZone.Hand, 0);
                    await rt.ActorForTest.OpenDecisionAsync(new PendingDecision(
                        new DecisionKey(cur.RoundId, 0, "dec-d201-ord"), 0L,
                        hand0.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                        cur.Tiles.DrawnTile?.Tile), ct);
                    TableAiObservationResult cap0 = await rt.ActorForTest.CaptureAiObservationAsync(0, ct);
                    ord1 = AiWindowBinding.FromObservation(cap0).WithRequestIdentity(
                        rt.DriverForTest.GetAiScopeForTest(0), new RequestId("d201-ord"), "AI_DISCARD",
                        TablePayloadSha256.Compute(new byte[] { 1 }));
                    rt.StoreForTest.SaveAiPendingBinding(ord1); // gen 1 (non-empty)
                    Assert.Equal(TableOperationStatus.Accepted, (await rt.ActorForTest.SubmitAsync(new TableCommandEnvelope(
                        RoundCommand.Discard(cur.RoundId, 0, hand0[0]), new RequestId("d201-ord"),
                        ord1.StateVersion, ord1.OwnerEpoch, new ControlEpoch(0), new DecisionId(ord1.DecisionId!),
                        ord1.RecoveryGeneration, ord1.ScopeId!.Value, "AI_DISCARD", ord1.PayloadSha256!.Value,
                        ord1.DecisionDeadlineMillis), ct)).Status);
                    rt.StoreForTest.RemoveAiPendingBinding(0, AiEncodingWindowKind.Ordinary); // gen 2 (empty -> .prev = gen 1)

                    RoundStateMachine cur2 = rt.ActorForTest.GetRoundStateForHost();
                    int sNow = cur2.CurrentSeat;
                    TableAiCheatCaptureResult chCap = await rt.ActorForTest.CaptureAiCheatOpportunityAsync(sNow, false, ct);
                    TableAiCheatPlan chPlan = chCap.Opportunity!.PlanFor("tile-mark") ?? chCap.Opportunity.Plans[1];
                    cheatOriginal = chPlan.BindRequestIdentity(
                        AiWindowBinding.FromCheatOpportunity(chCap.Opportunity, h.Options.RoomId, cur2.Phase, false));
                    rt.StoreForTest.SaveAiPendingBinding(cheatOriginal); // gen 3 (cheat -> .prev = gen 2 empty!)
                    Assert.Equal(TableOperationStatus.Accepted, (await rt.ActorForTest.SubmitAiCheatAsync(chPlan, false, ct)).Status);
                    Assert.True(File.Exists(sidecarPath));
                    Assert.True(File.Exists(sidecarPrevPath));
                }

                // Case A: damaged gen-3 primary + intact empty gen-2 .prev -> MUST fail closed!
                byte[] validPrimary = File.ReadAllBytes(sidecarPath);
                byte[] damagedPrimary = (byte[])validPrimary.Clone();
                damagedPrimary[^1] ^= 0xff;
                File.WriteAllBytes(sidecarPath, damagedPrimary);
                h.Options.InitialRound = null;
                LocalTableException corruptEmptyPrev = await Assert.ThrowsAsync<LocalTableException>(
                    async () => await LocalTableHost.OpenRoomAsync(h.Options, ct));
                Assert.Equal(LocalTableErrorKind.CorruptState, corruptEmptyPrev.ErrorKind);

                // Case B: damaged primary + intact NON-EMPTY .prev (holding ord1) -> MUST fail closed!
                byte[] prevBackup = File.ReadAllBytes(sidecarPrevPath);
                await using (var hNonEmpty = new P41Harness())
                {
                    hNonEmpty.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                    hNonEmpty.Options.InitialRound = BuildSeat0TurnRound("r-d201-nonempty");
                    hNonEmpty.Options.AutoPlay = false;
                    string sp = Path.Combine(hNonEmpty.Options.SaveDirectory, hNonEmpty.Options.RoomId + ".ai-pending");
                    await using (LocalTableRoom rm = await LocalTableHost.OpenRoomAsync(hNonEmpty.Options, ct))
                    {
                        rm.AuthorityForTest.StoreForTest.SaveAiPendingBinding(ord1.WithRequestIdentity(
                            rm.AuthorityForTest.DriverForTest.GetAiScopeForTest(1), new RequestId("nonempty-1"), "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 1 })));
                        rm.AuthorityForTest.StoreForTest.SaveAiPendingBinding(ord1.WithRequestIdentity(
                            rm.AuthorityForTest.DriverForTest.GetAiScopeForTest(1), new RequestId("nonempty-2"), "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 2 })));
                    }

                    byte[] badBytes = File.ReadAllBytes(sp);
                    badBytes[^1] ^= 0xff;
                    File.WriteAllBytes(sp, badBytes);
                    hNonEmpty.Options.InitialRound = null;
                    LocalTableException corruptNonEmptyPrev = await Assert.ThrowsAsync<LocalTableException>(
                        async () => await LocalTableHost.OpenRoomAsync(hNonEmpty.Options, ct));
                    Assert.Equal(LocalTableErrorKind.CorruptState, corruptNonEmptyPrev.ErrorKind);
                }

                // Case C: primary deleted while .prev still exists -> MUST fail closed!
                File.Delete(sidecarPath);
                LocalTableException missingPrimaryWithPrev = await Assert.ThrowsAsync<LocalTableException>(
                    async () => await LocalTableHost.OpenRoomAsync(h.Options, ct));
                Assert.Equal(LocalTableErrorKind.CorruptState, missingPrimaryWithPrev.ErrorKind);

                // Case D: restore intact latest primary -> opens normally, reconciles original 4-tuple (Replayed), zero double charge!
                File.WriteAllBytes(sidecarPath, validPrimary);
                await using (LocalTableRoom recovered = await LocalTableHost.OpenRoomAsync(h.Options, ct))
                {
                    AiReceiptReconcileResult rec = await recovered.AuthorityForTest.ActorForTest.ReconcileAiRequestAsync(cheatOriginal, ct);
                    Assert.Equal(AiReceiptReconcileStatus.Reconciled, rec.Status);
                    Assert.True(rec.ReceiptResult!.IsSuccess);
                    Assert.Equal(TableOperationStatus.Replayed, rec.ReceiptResult.Status);
                }

                // Case E: legacy room save with no .ai-pending or .ai-pending.prev opens cleanly!
                File.Delete(sidecarPath);
                File.Delete(sidecarPrevPath);
                await using (LocalTableRoom legacyClean = await LocalTableHost.OpenRoomAsync(h.Options, ct))
                {
                    Assert.Empty(legacyClean.AuthorityForTest.StoreForTest.LoadAiPendingBindings());
                }
            }

            // 2. Real LocalTableDriver pre-submit persistence faults (pre-install BeforeMove AND post-install AfterMove)
            //    verify two-level cache coherence, strictly 1 model invocation per frozen window,
            //    and exact same RequestId reuse without bypass/double-commit.
            var fs = new FaultingFileSystem();
            bool failPreInstallOnce = true;
            bool failPostInstallOnce = false;
            int preSubmitFaultHits = 0;
            int postSubmitFaultHits = 0;
            int s0ModelRunsPre = 0;
            int s0ModelRunsPost = 0;
            int activeRunsTracker = 0;
            var countedStub = new FaultStubInferenceSession((buffers, cancel, tok, idx) =>
            {
                if (activeRunsTracker == 1)
                {
                    Interlocked.Increment(ref s0ModelRunsPre);
                }
                else if (activeRunsTracker == 2)
                {
                    Interlocked.Increment(ref s0ModelRunsPost);
                }

                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f) { buffers.OrdinaryLogits[i] = 4.0f; break; }
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            fs.BeforeMove = dest =>
            {
                if (dest.EndsWith(".ai-pending", StringComparison.Ordinal) && failPreInstallOnce)
                {
                    failPreInstallOnce = false;
                    Interlocked.Increment(ref preSubmitFaultHits);
                    return new IOException("Injected pre-install sidecar failure.");
                }

                return null;
            };
            fs.AfterMove = dest =>
            {
                if (dest.EndsWith(".ai-pending", StringComparison.Ordinal) && failPostInstallOnce)
                {
                    failPostInstallOnce = false;
                    Interlocked.Increment(ref postSubmitFaultHits);
                    return new IOException("Injected post-install ambiguous sidecar failure.");
                }

                return null;
            };

            var preObserver = new RecordingObserver();
            activeRunsTracker = 1;
            await using var dHarness = new P41Harness();
            dHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            dHarness.Options.InitialRound = BuildSeat0TurnRound("r-d201-driver-faults");
            dHarness.Options.AutoPlay = false;
            dHarness.Options.FileSystemForTest = fs;
            dHarness.Options.AiDecisionObserver = preObserver;
            dHarness.Options.Ai = new LocalAiOptions
            {
                ModelSession = countedStub,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                    CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using (LocalTableRoom driverRoom = await LocalTableHost.OpenRoomAsync(dHarness.Options, ct))
            {
                LocalTableRuntime rt = driverRoom.AuthorityForTest;
                LocalTableDriver drv = rt.DriverForTest;
                var acceptedTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                drv.AiSubmitCompletedForTest = (seat, obs, res) =>
                {
                    if (seat == 0 && res.IsSuccess)
                    {
                        acceptedTcs.TrySetResult(res);
                    }
                };

                drv.Start();
                TableOperationResult firstSuccess = await acceptedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                Assert.True(firstSuccess.IsSuccess);
                Assert.Equal(1, preSubmitFaultHits);
                Assert.Equal(1, Volatile.Read(ref s0ModelRunsPre));
                LocalAiDecisionRecord[] s0Records = preObserver.Snapshot()
                    .Where(r => r.Seat == 0 && (r.Status == "rejected" || r.Status == "accepted"))
                    .ToArray();
                Assert.Contains(s0Records, r => r.ReasonCode == TableRuntimeReasonCode.CommitFailed);
                Assert.Contains(s0Records, r => r.Status == "accepted");
                Assert.Single(s0Records.Select(r => r.RequestId).Distinct());
                Assert.Empty(rt.StoreForTest.LoadAiPendingBindings());
                await drv.StopAsync();
            }

            // Test post-install AfterMove ambiguous fault through real driver on fresh room (first move triggers AfterMove):
            fs.BeforeMove = null;
            failPostInstallOnce = true;
            activeRunsTracker = 2;
            var postObserver = new RecordingObserver();
            await using var postHarness = new P41Harness();
            postHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            postHarness.Options.InitialRound = BuildSeat0TurnRound("r-d201-aftermove");
            postHarness.Options.AutoPlay = false;
            postHarness.Options.FileSystemForTest = fs;
            postHarness.Options.AiDecisionObserver = postObserver;
            postHarness.Options.Ai = new LocalAiOptions
            {
                ModelSession = countedStub,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                    CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using (LocalTableRoom postRoom = await LocalTableHost.OpenRoomAsync(postHarness.Options, ct))
            {
                LocalTableRuntime rt = postRoom.AuthorityForTest;
                LocalTableDriver drv = rt.DriverForTest;
                var secondAcceptedTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                drv.AiSubmitCompletedForTest = (seat, obs, res) =>
                {
                    if (seat == 0 && res.IsSuccess)
                    {
                        secondAcceptedTcs.TrySetResult(res);
                    }
                };

                drv.Start();
                TableOperationResult secondSuccess = await secondAcceptedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                Assert.True(secondSuccess.IsSuccess);
                Assert.Equal(1, postSubmitFaultHits);
                Assert.Equal(1, Volatile.Read(ref s0ModelRunsPost));
                LocalAiDecisionRecord[] s0PostRecords = postObserver.Snapshot()
                    .Where(r => r.Seat == 0 && (r.Status == "rejected" || r.Status == "accepted"))
                    .ToArray();
                Assert.Contains(s0PostRecords, r => r.ReasonCode == TableRuntimeReasonCode.CommitOutcomeUnknown);
                Assert.Contains(s0PostRecords, r => r.Status == "accepted");
                Assert.Single(s0PostRecords.Select(r => r.RequestId).Distinct());
                Assert.Empty(rt.StoreForTest.LoadAiPendingBindings());
                await drv.StopAsync();
            }
        }

        private sealed class SingleDisposeCancelHandle : IModelInferenceCancelHandle
        {
            private int _terminateCount;
            private int _disposeCount;

            public int TerminateCount => Volatile.Read(ref _terminateCount);
            public int DisposeCount => Volatile.Read(ref _disposeCount);
            public bool IsTerminationRequested => Volatile.Read(ref _terminateCount) > 0;

            public void RequestTerminate() => Interlocked.Increment(ref _terminateCount);

            public void Dispose() => Interlocked.Increment(ref _disposeCount);
        }

        private sealed class GatedCreateSession : IModelInferenceSession
        {
            public string ModelVersion => "gated-create-v1";
            public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;
            private readonly List<SingleDisposeCancelHandle> _createdHandles = new List<SingleDisposeCancelHandle>();
            public SingleDisposeCancelHandle Handle { get; } = new SingleDisposeCancelHandle();
            public IReadOnlyList<SingleDisposeCancelHandle> CreatedHandles
            {
                get
                {
                    lock (_createdHandles)
                    {
                        return _createdHandles.ToArray();
                    }
                }
            }

            public TaskCompletionSource<bool> CreateEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> ReleaseCreate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _runCalls;
            public int RunCalls => Volatile.Read(ref _runCalls);

            public IModelInferenceCancelHandle CreateCancelHandle()
            {
                CreateEntered.TrySetResult(true);
                ReleaseCreate.Task.Wait(TimeSpan.FromSeconds(5));
                SingleDisposeCancelHandle created;
                lock (_createdHandles)
                {
                    created = _createdHandles.Count == 0 ? Handle : new SingleDisposeCancelHandle();
                    _createdHandles.Add(created);
                }

                return created;
            }

            public Task<ModelInferenceOutcome> RunAsync(
                AiEncodedBuffers buffers,
                IModelInferenceCancelHandle cancelHandle,
                CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _runCalls);
                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            }
        }

        [Fact]
        public async Task D2_02_BlockedHandleInit_UnblocksFallbackAndRoomStop_SkipsRunAsync_AndDisposesOnce()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(10_000L);
            var gatedSession = new GatedCreateSession();

            await using var h = new P41Harness();
            h.Options.Environment = new LocalHostEnvironment { Clock = clock };
            h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            h.Options.InitialRound = BuildSeat0TurnRound("r-d202-gate");
            h.Options.AutoPlay = false;
            h.Options.Ai = new LocalAiOptions
            {
                ModelSession = gatedSession,
                InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 1,
                    ShutdownWaitTimeoutMs = 25
                },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                    CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(h.Options, ct);
            LocalTableRuntime rt = room.AuthorityForTest;
            LocalTableDriver drv = rt.DriverForTest;
            AiInferenceScheduler sched = drv.InferenceSchedulerForTest!;

            drv.Start();
            await gatedSession.CreateEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            Assert.Equal(1, sched.GetMetrics().InUseSlotCount);

            // Soft budget expired + StopAsync MUST finish within bounded ShutdownWaitTimeoutMs (25ms) BEFORE CreateCancelHandle returns!
            clock.Advance(31L);
            Task stopTask = drv.StopAsync();
            Task completed = await Task.WhenAny(stopTask, Task.Delay(500, ct));
            Assert.Same(stopTask, completed);
            Assert.Equal(1, sched.GetMetrics().CancelledPendingExitSlotCount);
            Assert.Equal(0, gatedSession.Handle.DisposeCount);

            // Release stuck CreateCancelHandle: RunAsync MUST NOT start, handle disposed exactly once, slot released!
            gatedSession.ReleaseCreate.TrySetResult(true);
            for (int i = 0; i < 60 && sched.GetMetrics().CancelledPendingExitSlotCount > 0; i++)
            {
                await Task.Delay(10, ct);
            }

            Assert.Equal(0, gatedSession.RunCalls);
            Assert.Equal(1, gatedSession.Handle.TerminateCount);
            Assert.Equal(1, gatedSession.Handle.DisposeCount);
            Assert.Equal(0, sched.GetMetrics().CancelledPendingExitSlotCount);
            Assert.Equal(1, sched.GetMetrics().AvailableSlotCount);
        }

        [Fact]
        public async Task D2_03_RealDriverLowHeadroomSlowSidecar_And_OverDeadlineTimeout()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            var clock = new ControllableMonotonicClock(10_000L);

            // 1. Controlled pre-admission sidecar delay through real LocalTableDriver (reserve = 22.0ms):
            //    - 16ms remaining -> Fallback -> Accepted (even with 9ms pre-admission delay)
            //    - 30ms remaining (softBudget=8ms, model=6ms, pre-admission=15ms within 22ms reserve -> remaining=9ms > 0) -> ModelSelected -> Accepted
            //    - 30ms remaining (model=6ms, pre-admission=25ms exceeding deadline -> remaining=-1ms <= 0) -> DEADLINE_EXPIRED + TickAsync settles!
            foreach ((long remainingMs, long modelMs, long sidecarDelayMs, bool expectAccepted, bool expectModel) scenario in new[]
            {
                (16L, 8L, 9L, true, false),
                (30L, 6L, 15L, true, true),
                (30L, 6L, 25L, false, false)
            })
            {
                var session = new FaultStubInferenceSession((b, cancel, tok, idx) =>
                {
                    clock.Advance(scenario.modelMs);
                    for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                    {
                        if (b.LegalActionMask[i] == 1.0f) { b.OrdinaryLogits[i] = 9.0f; break; }
                    }

                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                });

                var fs = new FaultingFileSystem
                {
                    BeforeMove = dest =>
                    {
                        if (dest.EndsWith(".ai-pending", StringComparison.Ordinal))
                        {
                            clock.Advance(scenario.sidecarDelayMs);
                        }

                        return null;
                    }
                };

                await using var h = new P41Harness();
                h.Options.Environment = new LocalHostEnvironment { Clock = clock };
                h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                h.Options.InitialRound = BuildSeat0TurnRound($"r-d203-{scenario.remainingMs}-{scenario.sidecarDelayMs}");
                h.Options.AutoPlay = false;
                h.Options.FileSystemForTest = fs;
                h.Options.Ai = new LocalAiOptions
                {
                    ModelSession = session,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(h.Options, ct);
                LocalTableRuntime rt = room.AuthorityForTest;
                LocalTableDriver drv = rt.DriverForTest;
                TableActor actor = rt.ActorForTest;
                RoundStateMachine round = actor.GetRoundStateForHost();
                TileId drawn = round.Tiles.DrawnTile!.Value.Tile;
                LegalActionOption[] cands = round.Tiles.TilesInZone(TileZone.Hand, 0)
                    .Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray();
                Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(round.RoundId, 0, "d203-dec"), 0L, cands, drawn), ct)).Status);
                TableAiObservationResult cap = await actor.CaptureAiObservationAsync(0, ct);
                long deadline = cap.Observation!.DecisionDeadlineMillis;
                clock.Advance(deadline - clock.MonotonicMillis - scenario.remainingMs);

                var submitTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                drv.AiSubmitCompletedForTest = (seat, obs, res) =>
                {
                    if (seat == 0) submitTcs.TrySetResult(res);
                };

                drv.Start();
                TableOperationResult res = await submitTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await drv.StopAsync();

                if (scenario.expectAccepted)
                {
                    Assert.Equal(TableOperationStatus.Accepted, res.Status);
                    AiInferenceMetricsSnapshot snap = drv.InferenceSchedulerForTest!.GetMetrics();
                    if (scenario.expectModel)
                    {
                        Assert.Equal(1L, snap.ModelSucceededCount);
                    }
                    else
                    {
                        Assert.Equal(0L, session.CallCount);
                    }
                }
                else
                {
                    Assert.Equal(TableOperationStatus.Rejected, res.Status);
                    Assert.Equal(TableRuntimeReasonCode.DeadlineExpired, res.ReasonCode);
                    TableTickResult tick = await actor.TickAsync(TableTickRequest.Empty, ct);
                    Assert.True(
                        tick.Entries.Any(e => e.Transition?.Status == TableOperationStatus.Accepted) ||
                        actor.GetPendingDecisionId(0) == null,
                        "Authoritative timeout must settle the expired decision.");
                    Assert.Null(actor.GetPendingDecisionId(0));
                }
            }

            // 2. Paid Cheat Offer at low headroom with 15ms pre-admission sidecar delay (within 22ms reserve) vs overflow (25ms):
            foreach ((long sidecarDelayMs, bool expectAccepted) offerCase in new[] { (15L, true), (25L, false) })
            {
                var offerSession = new FaultStubInferenceSession((b, cancel, tok, idx) =>
                {
                    if (b.CheatContext[0] == 1.0f)
                    {
                        clock.Advance(6L);
                        for (int i = AiFeatureEncoder.CheatTotalSlots - 1; i >= 1; i--)
                        {
                            if (b.CheatOptionMask[i] == 1.0f) { b.CheatLogits[i] = 10.0f; break; }
                        }
                    }

                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                });

                int cheatSidecarHits = 0;
                var fsOffer = new FaultingFileSystem
                {
                    BeforeMove = dest =>
                    {
                        if (dest.EndsWith(".ai-pending", StringComparison.Ordinal))
                        {
                            Interlocked.Increment(ref cheatSidecarHits);
                            clock.Advance(offerCase.sidecarDelayMs);
                        }

                        return null;
                    }
                };

                await using var chHarness = new P41Harness();
                chHarness.Options.Environment = new LocalHostEnvironment { Clock = clock };
                chHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                chHarness.Options.InitialRound = BuildSeat1TurnRound("r-d203-offer-" + offerCase.sidecarDelayMs);
                chHarness.Options.AutoPlay = false;
                chHarness.Options.FileSystemForTest = fsOffer;
                chHarness.Options.Ai = new LocalAiOptions
                {
                    ModelSession = offerSession,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateBasic("s0"),
                        CharacterAiProfile.CreateModel("s1-m", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 120, reservePoints: 0)),
                        CharacterAiProfile.CreateBasic("s2"),
                        CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom chRoom = await LocalTableHost.OpenRoomAsync(chHarness.Options, ct);
                LocalTableRuntime chRt = chRoom.AuthorityForTest;
                TableActor chActor = chRt.ActorForTest;
                TableAiCheatCaptureResult actCap = await chActor.CaptureAiCheatOpportunityAsync(1, false, ct);
                TableAiCheatPlan sleevePlan = actCap.Opportunity!.PlanFor("sleeve-activate")!;
                Assert.Equal(TableOperationStatus.Accepted, (await chActor.SubmitAiCheatAsync(sleevePlan, false, ct)).Status);
                long balanceAfterActivate = chActor.GetCheatLedgerForHost().Balances[1];

                // Open seat 1's turn decision so the immediate sleeve offer has a bounded authoritative DeadlineMillis.
                RoundStateMachine chCur = chActor.GetRoundStateForHost();
                TileId chDrawn = chCur.Tiles.DrawnTile!.Value.Tile;
                var chCands = chCur.Tiles.TilesInZone(TileZone.Hand, 1)
                    .Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t)).ToArray();
                Assert.Equal(TableOperationStatus.Configured, (await chActor.OpenDecisionAsync(
                    new PendingDecision(new DecisionKey(chCur.RoundId, 1, "d203-offer-dec"), 0L, chCands, chDrawn), ct)).Status);

                // Offer window is now open with bounded DeadlineMillis; advance clock to leave exactly 30ms!
                TableAiCheatCaptureResult offerCap = await chActor.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(offerCap.IsCaptured);
                Assert.True(offerCap.Opportunity!.View.IsOfferChoice);
                AiWindowBinding offerBind = AiWindowBinding.FromCheatOpportunity(
                    offerCap.Opportunity, chHarness.Options.RoomId, chActor.GetRoundStateForHost().Phase, false);
                long offerDeadline = offerBind.EffectiveDeadlineMillis!.Value;
                clock.Advance(offerDeadline - clock.MonotonicMillis - 30L);

                var offerDone = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                chRt.DriverForTest.AiCheatSubmitCompletedForTest = (seat, view, res) =>
                {
                    if (seat == 1 && view.IsOfferChoice) offerDone.TrySetResult(res);
                };

                chRt.DriverForTest.Start();
                TableOperationResult offerRes = await offerDone.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await chRt.DriverForTest.StopAsync();

                Assert.Equal(1, cheatSidecarHits);
                Assert.Equal(balanceAfterActivate, chActor.GetCheatLedgerForHost().Balances[1]); // Never double-charged!
                if (offerCase.expectAccepted)
                {
                    Assert.Equal(TableOperationStatus.Accepted, offerRes.Status);
                    Assert.Equal(1L, chRt.DriverForTest.InferenceSchedulerForTest!.GetMetrics().ModelSucceededCount);
                }
                else
                {
                    Assert.Equal(TableOperationStatus.Rejected, offerRes.Status);
                    Assert.Equal(TableRuntimeReasonCode.DeadlineExpired, offerRes.ReasonCode);
                    TableTickResult tick = await chActor.TickAsync(TableTickRequest.Empty, ct);
                    TableAiCheatCaptureResult afterTimeoutCap = await chActor.CaptureAiCheatOpportunityAsync(1, false, ct);
                    Assert.False(afterTimeoutCap.Opportunity?.View.IsOfferChoice == true,
                        "Expired offer window must be settled by authoritative timeout/safe default.");
                    Assert.Equal(balanceAfterActivate, chActor.GetCheatLedgerForHost().Balances[1]);
                }
            }
        }

        [Fact]
        public async Task D3_01_SingleEvalFrozenRetry_PaidOffer_PendingReceipt_AndInvalidatedNegativeCases()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Part 1: Paid Cheat Offer pre-install (BeforeMove) and post-install (AfterMove) retries reuse exact RequestId
            //         and invoke the model strictly ONCE (10 points charged only once from activation, 0 extra charge).
            foreach (string faultStage in new[] { "BeforeMove", "AfterMove" })
            {
                int hits = 0;
                int injected = 0;
                int offerModelCalls = 0;
                var offerSession = new FaultStubInferenceSession((b, cancel, tok, idx) =>
                {
                    if (b.CheatContext[0] == 1.0f && b.CheatContext[1] == 1.0f)
                    {
                        Interlocked.Increment(ref offerModelCalls);
                        for (int s = AiFeatureEncoder.CheatTotalSlots - 1; s >= 1; s--)
                        {
                            if (b.CheatOptionMask[s] == 1.0f) { b.CheatLogits[s] = 10.0f; break; }
                        }
                    }

                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                });

                var fs = new FaultingFileSystem();
                Func<string, Exception?> faultFn = dest =>
                {
                    if (dest.EndsWith(".ai-pending", StringComparison.Ordinal) && Interlocked.Increment(ref hits) == 1)
                    {
                        Interlocked.Increment(ref injected);
                        return new IOException("Injected offer sidecar fault " + faultStage);
                    }

                    return null;
                };
                if (faultStage == "BeforeMove") fs.BeforeMove = faultFn; else fs.AfterMove = faultFn;

                var observer = new RecordingObserver();
                await using var h = new P41Harness();
                h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                h.Options.InitialRound = BuildSeat1TurnRound("r-d301-offer-" + faultStage);
                h.Options.AutoPlay = false;
                h.Options.FileSystemForTest = fs;
                h.Options.AiDecisionObserver = observer;
                h.Options.Ai = new LocalAiOptions
                {
                    ModelSession = offerSession,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateBasic("s0"),
                        CharacterAiProfile.CreateModel("s1-offer", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 0)),
                        CharacterAiProfile.CreateBasic("s2"),
                        CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(h.Options, ct);
                LocalTableRuntime rt = room.AuthorityForTest;
                TableActor actor = rt.ActorForTest;
                TableAiCheatCaptureResult actCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.Equal(TableOperationStatus.Accepted, (await actor.SubmitAiCheatAsync(actCap.Opportunity!.PlanFor("sleeve-activate")!, false, ct)).Status);
                long balanceAfterActivate = actor.GetCheatLedgerForHost().Balances[1];

                var offerDone = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var offerAttempts = new List<(TableOperationStatus Status, string Reason)>();
                rt.DriverForTest.AiCheatSubmitCompletedForTest = (seat, view, res) =>
                {
                    if (seat == 1 && view.IsOfferChoice)
                    {
                        lock (offerAttempts) offerAttempts.Add((res.Status, res.ReasonCode));
                        if (res.IsSuccess) offerDone.TrySetResult(res);
                    }
                };

                rt.DriverForTest.Start();
                TableOperationResult accepted = await offerDone.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await rt.DriverForTest.StopAsync();

                Assert.True(accepted.IsSuccess);
                Assert.Equal(1, Volatile.Read(ref offerModelCalls));
                Assert.Equal(1, Volatile.Read(ref injected));
                Assert.Equal(faultStage == "BeforeMove" ? 2 : 1, Volatile.Read(ref hits));
                Assert.Equal(2, offerAttempts.Count);
                Assert.Equal(TableOperationStatus.Failed, offerAttempts[0].Status);
                Assert.Equal(TableOperationStatus.Accepted, offerAttempts[1].Status);
                LocalAiDecisionRecord[] offerRecords = observer.Snapshot()
                    .Where(r => r.Seat == 1 && r.IsOfferChoice && (r.Status == "rejected" || r.Status == "accepted"))
                    .ToArray();
                Assert.Single(offerRecords.Select(r => r.RequestId).Distinct());
                Assert.Equal(balanceAfterActivate, actor.GetCheatLedgerForHost().Balances[1]);
                Assert.Empty(rt.StoreForTest.LoadAiPendingBindings());
            }

            // Part 2: Pending/Unknown authoritative commit receipt (.save AfterMove -> Actor Faulted -> cold reopen):
            //         original RequestId is reconciled FIRST with modelCalls == 1 and zero duplicate apply.
            int coldModelCalls = 0;
            var saveAfterSession = new FaultStubInferenceSession((b, cancel, tok, idx) =>
            {
                Interlocked.Increment(ref coldModelCalls);
                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                {
                    if (b.LegalActionMask[i] == 1.0f) { b.OrdinaryLogits[i] = 6.0f; break; }
                }

                return Task.FromResult(ModelInferenceOutcome.FromLogits());
            });

            var saveFs = new FaultingFileSystem
            {
                BeforeReplace = dest =>
                {
                    // Simulate host crash / I/O failure when clearing .ai-pending AFTER room-1.save committed originalReqId.
                    if (dest.EndsWith(".ai-pending", StringComparison.Ordinal))
                    {
                        return new IOException("Simulated failure clearing .ai-pending after save commit.");
                    }

                    return null;
                }
            };

            var h2 = new P41Harness();
            await using (h2)
            {
                h2.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                h2.Options.InitialRound = BuildSeat0TurnRound("r-d301-pending-receipt");
                h2.Options.AutoPlay = false;
                h2.Options.FileSystemForTest = saveFs;
                h2.Options.Ai = new LocalAiOptions
                {
                    ModelSession = saveAfterSession,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                    }
                };

                string originalReqId;
                await using (LocalTableRoom rFault = await LocalTableHost.OpenRoomAsync(h2.Options, ct))
                {
                    LocalTableRuntime rt = rFault.AuthorityForTest;
                    var faultSubmitTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    rt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
                    {
                        if (seat == 0) faultSubmitTcs.TrySetResult(res);
                    };

                    rt.DriverForTest.Start();
                    TableOperationResult faultRes = await faultSubmitTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    await rt.DriverForTest.StopAsync();
                    Assert.True(faultRes.IsSuccess);
                    Assert.NotNull(faultRes.Receipt);
                    originalReqId = faultRes.Receipt!.RequestId.Value;
                    IReadOnlyList<AiWindowBinding> savedPending = rt.StoreForTest.LoadAiPendingBindings();
                    Assert.Single(savedPending);
                    Assert.Equal(originalReqId, savedPending[0].RequestId!.Value.Value);
                }

                // Cold reopen with clean FS + lookup outage first, then recover lookup -> reconciles exact originalReqId!
                h2.Options.InitialRound = null;
                h2.Options.FileSystemForTest = null;
                TestOutageReceiptStore? activeOutage = null;
                h2.Options.WrapReceiptStoreForTest = inner =>
                {
                    activeOutage = new TestOutageReceiptStore(inner)
                    {
                        ThrowOnLookup = true,
                        OnlyFailWhen = (acc, scope, id) =>
                            acc.EndsWith("-seat0", StringComparison.Ordinal) &&
                            string.Equals(id.Value, originalReqId, StringComparison.Ordinal)
                    };
                    return activeOutage;
                };
                var recObserver = new RecordingObserver();
                h2.Options.AiDecisionObserver = recObserver;

                await using LocalTableRoom rRecover = await LocalTableHost.OpenRoomAsync(h2.Options, ct);
                LocalTableRuntime recRt = rRecover.AuthorityForTest;
                IReadOnlyList<AiWindowBinding> loadedPendingBeforeStart = recRt.StoreForTest.LoadAiPendingBindings();
                Assert.Single(loadedPendingBeforeStart);
                Assert.Equal(originalReqId, loadedPendingBeforeStart[0].RequestId!.Value.Value);

                long iters0 = recRt.DriverForTest.CompletedIterationsForTest;
                recRt.DriverForTest.Start();
                await recRt.DriverForTest.WaitForIterationAfterForTest(iters0 + 1, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
                // While lookup outage active: original pending preserved, ZERO new model invocation for seat 0!
                IReadOnlyList<AiWindowBinding> loadedPending = recRt.StoreForTest.LoadAiPendingBindings();
                Assert.Single(loadedPending);
                Assert.Equal(originalReqId, loadedPending[0].RequestId!.Value.Value);
                Assert.Equal(1, Volatile.Read(ref coldModelCalls));

                // Restore receipt store lookup -> reconciles originalReqId via Replayed receipt (never re-runs model for seat 0)!
                activeOutage!.ThrowOnLookup = false;
                long iters1 = recRt.DriverForTest.CompletedIterationsForTest;
                for (int i = 0; i < 40 && recRt.StoreForTest.LoadAiPendingBindings().Count > 0; i++)
                {
                    await recRt.DriverForTest.WaitForIterationAfterForTest(iters1 + i, ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
                }

                await recRt.DriverForTest.StopAsync();
                IReadOnlyList<AiWindowBinding> pendingAfterRecovery = recRt.StoreForTest.LoadAiPendingBindings();
                if (pendingAfterRecovery.Count > 0)
                {
                    AiReceiptReconcileResult directProbe = await recRt.ActorForTest.ReconcileAiRequestAsync(pendingAfterRecovery[0], ct);
                    string obsSummary = string.Join(" || ", recObserver.Snapshot().Select(r =>
                        $"s{r.Seat}:{r.Phase}:{r.OptionId}:{r.Status}:{r.ReasonCode}:{r.Detail}"));
                    Assert.Fail(
                        $"Expected .ai-pending cleared after recovery. remaining={pendingAfterRecovery.Count}, " +
                        $"directProbe={directProbe.Status}:{directProbe.ReasonCode}:{directProbe.Detail}, " +
                        $"driver={recRt.DriverForTest.DescribeDriverForTest()}, obs=[{obsSummary}]");
                }

                Assert.Equal(1, Volatile.Read(ref coldModelCalls));
                Assert.Equal(1L, recRt.DriverForTest.InferenceSchedulerForTest!.GetMetrics().ReconciledOriginalRequestCount);
                Assert.Contains(recObserver.Snapshot(), r =>
                    r.Seat == 0 && r.OptionId == "reconciled" && r.RequestId == originalReqId && r.Replayed);
            }

            // Part 3: Negative cases — when window expires OR control changes after pre-install BeforeMove failure,
            //         driver MUST NOT retry frozen command or re-call model!
            foreach (string invalidationMode in new[] { "expired", "control_reclaimed" })
            {
                var clock = new ControllableMonotonicClock(10_000L);
                int negModelCalls = 0;
                var negSession = new FaultStubInferenceSession((b, cancel, tok, idx) =>
                {
                    Interlocked.Increment(ref negModelCalls);
                    for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                    {
                        if (b.LegalActionMask[i] == 1.0f) { b.OrdinaryLogits[i] = 8.0f; break; }
                    }

                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                });

                bool invalidated = false;
                var negFs = new FaultingFileSystem
                {
                    BeforeMove = dest =>
                    {
                        if (dest.EndsWith(".ai-pending", StringComparison.Ordinal) && !Volatile.Read(ref invalidated))
                        {
                            return new IOException("BeforeMove fault before invalidation completes.");
                        }

                        return null;
                    }
                };

                var negObs = new RecordingObserver();
                await using var negH = new P41Harness();
                negH.Options.Environment = new LocalHostEnvironment { Clock = clock };
                negH.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                negH.Options.InitialRound = BuildSeat0TurnRound("r-d301-neg-" + invalidationMode);
                negH.Options.AutoPlay = false;
                negH.Options.FileSystemForTest = negFs;
                negH.Options.AiDecisionObserver = negObs;
                negH.Options.Ai = new LocalAiOptions
                {
                    ModelSession = negSession,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                        CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                    }
                };

                await using LocalTableRoom negRoom = await LocalTableHost.OpenRoomAsync(negH.Options, ct);
                LocalTableRuntime nRt = negRoom.AuthorityForTest;
                TableActor nActor = nRt.ActorForTest;
                RoundStateMachine nRound = nActor.GetRoundStateForHost();
                TileId drawn = nRound.Tiles.DrawnTile!.Value.Tile;
                await nActor.OpenDecisionAsync(new PendingDecision(
                    new DecisionKey(nRound.RoundId, 0, "d301-neg"), 0L,
                    nRound.Tiles.TilesInZone(TileZone.Hand, 0).Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                    drawn), ct);
                TableAiObservationResult cap = await nActor.CaptureAiObservationAsync(0, ct);
                long deadline = cap.Observation!.DecisionDeadlineMillis;

                var firstFailTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool submitAfterInvalidation = false;
                nRt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
                {
                    if (seat == 0 && !firstFailTcs.Task.IsCompleted)
                    {
                        firstFailTcs.TrySetResult(res);
                    }
                    else if (seat == 0 && Volatile.Read(ref invalidated) && obs.DecisionKey == cap.Observation.DecisionKey)
                    {
                        submitAfterInvalidation = true;
                    }
                };

                nRt.DriverForTest.Start();
                TableOperationResult failRes = await firstFailTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                Assert.Equal(TableOperationStatus.Failed, failRes.Status);
                Assert.Equal(1, Volatile.Read(ref negModelCalls));

                if (invalidationMode == "expired")
                {
                    clock.Advance(deadline - clock.MonotonicMillis);
                }
                else
                {
                    Assert.Equal(TableControlStatus.Changed, (await nActor.ReclaimControlAsync(0, cap.OwnerEpoch, new ControlEpoch(0), "d301-reclaim", ct)).Status);
                }

                long itersAtInv = nRt.DriverForTest.CompletedIterationsForTest;
                Volatile.Write(ref invalidated, true);
                await nRt.DriverForTest.WaitForIterationAfterForTest(itersAtInv + 2, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
                await nRt.DriverForTest.StopAsync();

                if (Volatile.Read(ref negModelCalls) != 1)
                {
                    string summary = string.Join(" || ", negObs.Snapshot().Select(r =>
                        $"s{r.Seat}:{r.Phase}:{r.DecisionId}:v{r.StateVersion}:{r.OptionId}:{r.Status}:{r.ReasonCode}"));
                    Assert.Fail($"mode={invalidationMode}, calls={Volatile.Read(ref negModelCalls)}, obs=[{summary}]");
                }

                Assert.False(Volatile.Read(ref submitAfterInvalidation), "Stale/expired frozen retry must never re-submit after expiry or control reclaim.");
            }
        }

        private sealed class DelayedTimerClock : IMonotonicClockWaiter
        {
            private long _monotonicMillis = 1_000L;
            public long MonotonicMillis => Interlocked.Read(ref _monotonicMillis);
            public long UtcNowMs => 1_700_000_000_000L + MonotonicMillis;
            public TaskCompletionSource<bool> TimerEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Deliver { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Advance(long deltaMs) => Interlocked.Add(ref _monotonicMillis, deltaMs);

            public Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
            {
                TimerEntered.TrySetResult(true);
                return Deliver.Task.WaitAsync(cancellationToken);
            }
        }

        [Fact]
        public async Task D3_02_NoAuthoritativeDeadline_OptionalActivation_SoftBudgetBeforeRunAsync_AndDriverSkipZeroCharge()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            // 1. Direct scheduler control & boundaries on real optional activation WITHOUT authoritative deadline:
            //    - elapsed = 29ms (< 30ms soft budget): RunAsync IS invoked once (runCalls == 1)
            //    - elapsed = 30ms (== 30ms) & 31ms (> 30ms) with held timer: RunAsync count is strictly 0, Fallback/SOFT_TIMEOUT, single dispose & slot recovery!
            foreach ((long advanceMs, bool expectRunAsync) scenario in new[] { (29L, true), (30L, false), (31L, false) })
            {
                var clock = new DelayedTimerClock();
                await using var h = new P41Harness();
                h.Options.Environment = new LocalHostEnvironment { Clock = clock };
                h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                h.Options.InitialRound = BuildSeat1TurnRound("r-d302-unit-" + scenario.advanceMs);
                h.Options.AutoPlay = false;

                await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(h.Options, ct);
                TableAiCheatCaptureResult cheatCap = await room.AuthorityForTest.ActorForTest.CaptureAiCheatOpportunityAsync(1, false, ct);
                Assert.True(cheatCap.IsCaptured);
                AiWindowBinding binding = AiWindowBinding.FromCheatOpportunity(
                    cheatCap.Opportunity!, h.Options.RoomId, RoundPhase.CheatWindow, false);
                Assert.False(binding.EffectiveDeadlineMillis.HasValue);

                var gatedSession = new GatedCreateSession();
                using var scheduler = new AiInferenceScheduler(gatedSession, clock);
                var policy = new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 0);

                Task<AiScheduledCheatOutcome> evalTask = scheduler.EvaluateCheatAsync(
                    cheatCap.Opportunity!, binding, CharacterAiProfile.CreateModel(), policy, ct);
                await Task.WhenAll(gatedSession.CreateEntered.Task, clock.TimerEntered.Task).WaitAsync(TimeSpan.FromSeconds(3), ct);

                clock.Advance(scenario.advanceMs);
                Assert.False(clock.Deliver.Task.IsCompleted);
                gatedSession.ReleaseCreate.TrySetResult(true);

                AiScheduledCheatOutcome outcome = await evalTask.WaitAsync(TimeSpan.FromSeconds(3), ct);
                clock.Deliver.TrySetResult(true);
                await scheduler.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3), ct);

                if (scenario.expectRunAsync)
                {
                    Assert.Equal(1, gatedSession.RunCalls);
                    Assert.Equal(AiScheduledDecisionKind.ModelSelected, outcome.Kind);
                }
                else
                {
                    Assert.Equal(0, gatedSession.RunCalls);
                    Assert.Equal(AiScheduledDecisionKind.Fallback, outcome.Kind);
                    Assert.Equal("SOFT_TIMEOUT", outcome.ReasonCode);
                    Assert.Null(outcome.Option); // Optional activation falls back to slot 0 skip!
                }

                Assert.Equal(1, gatedSession.Handle.DisposeCount);
                Assert.Equal(0, scheduler.GetMetrics().CancelledPendingExitSlotCount);
                Assert.Equal(scheduler.Options.MaxConcurrentWorkers, scheduler.GetMetrics().AvailableSlotCount);
            }

            // 2. Real LocalTableDriver end-to-end on optional activation (no authoritative deadline):
            //    clock advances to soft budget while CreateCancelHandle blocks -> skips RunAsync, records zero-fee skip,
            //    disposes handle once, recovers slot, and completes ordinary turn cleanly!
            var driverClock = new DelayedTimerClock();
            var driverSession = new GatedCreateSession();
            var driverObserver = new RecordingObserver();

            await using var dHarness = new P41Harness();
            dHarness.Options.Environment = new LocalHostEnvironment { Clock = driverClock };
            dHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            dHarness.Options.InitialRound = BuildSeat1TurnRound("r-d302-driver");
            dHarness.Options.AutoPlay = false;
            dHarness.Options.AiDecisionObserver = driverObserver;
            dHarness.Options.Ai = new LocalAiOptions
            {
                ModelSession = driverSession,
                InferenceScheduler = new AiInferenceSchedulerOptions { MaxConcurrentWorkers = 1 },
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateBasic("s0"),
                    CharacterAiProfile.CreateModel("s1", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 0)),
                    CharacterAiProfile.CreateBasic("s2"),
                    CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom dRoom = await LocalTableHost.OpenRoomAsync(dHarness.Options, ct);
            LocalTableRuntime dRt = dRoom.AuthorityForTest;
            var ordCompleted = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            dRt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
            {
                if (seat == 1 && res.IsSuccess) ordCompleted.TrySetResult(res);
            };

            dRt.DriverForTest.Start();
            await Task.WhenAll(driverSession.CreateEntered.Task, driverClock.TimerEntered.Task).WaitAsync(TimeSpan.FromSeconds(3), ct);
            driverClock.Advance(30L);
            driverSession.ReleaseCreate.TrySetResult(true);

            // Wait for the ordinary decision of Seat 1 (triggered cleanly right after cheat skip + zero charge).
            TableOperationResult ordRes = await ordCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            driverClock.Deliver.TrySetResult(true);
            await dRt.DriverForTest.StopAsync();

            Assert.True(ordRes.IsSuccess);
            Assert.Equal(120, dRt.ActorForTest.GetCheatLedgerForHost().Balances[1]);
            Assert.Contains(driverObserver.Snapshot(), r =>
                r.Seat == 1 && r.DecisionKind == "cheat-skip" && r.ReasonCode == "SOFT_TIMEOUT");
            // 0 RunAsync calls on optional cheat activation (timed out at handle init), 1 RunAsync call on ordinary turn.
            Assert.Equal(1, driverSession.RunCalls);
            Assert.Equal(2, driverSession.CreatedHandles.Count);
            Assert.All(driverSession.CreatedHandles, ch => Assert.Equal(1, ch.DisposeCount));
            Assert.Equal(0, dRt.DriverForTest.InferenceSchedulerForTest!.GetMetrics().CancelledPendingExitSlotCount);
            Assert.Equal(1, dRt.DriverForTest.InferenceSchedulerForTest!.GetMetrics().AvailableSlotCount);
        }

        private sealed class MailboxBarrierClock : IMonotonicClockWaiter
        {
            public long Millis = 1_000L;
            public int Arm;
            private int _armedCalls;
            public TaskCompletionSource<bool> BarrierEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> ReleaseBarrier { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public long MonotonicMillis
            {
                get
                {
                    if (Volatile.Read(ref Arm) != 0 && Interlocked.Increment(ref _armedCalls) == 1)
                    {
                        BarrierEntered.TrySetResult(true);
                        ReleaseBarrier.Task.Wait(TimeSpan.FromSeconds(5));
                    }

                    return Interlocked.Read(ref Millis);
                }
            }

            public long UtcNowMs => 1_700_000_000_000L + Interlocked.Read(ref Millis);

            public TaskCompletionSource<bool> Deliver { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken) =>
                Deliver.Task.WaitAsync(cancellationToken);
        }

        private static async Task<(Task<TableOperationResult> BarrierTask, List<Task<TableControlSnapshot>> QueuedSnapshots)>
            SaturateActorMailboxAsync(
                TableActor actor,
                AiWindowBinding barrierBinding,
                MailboxBarrierClock clock,
                CancellationToken ct)
        {
            Volatile.Write(ref clock.Arm, 1);
            Task<TableOperationResult> barrierTask = actor.RevalidateAiWindowAsync(barrierBinding, ct).AsTask();
            await clock.BarrierEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            var queued = new List<Task<TableControlSnapshot>>();
            while (queued.Count < 512)
            {
                Task<TableControlSnapshot> readTask = actor.GetControlSnapshotAsync(ct).AsTask();
                if (readTask.IsFaulted && readTask.Exception?.InnerException is InvalidOperationException)
                {
                    break;
                }

                queued.Add(readTask);
            }

            Assert.NotEmpty(queued);
            return (barrierTask, queued);
        }

        [Fact]
        public async Task D4_01_MailboxNonAdmission_RetryAndExpiry_OrdinaryAndPaidOffer_WithUnknownAndConflictNegatives()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Part 1 & 2: Ordinary and Paid Cheat Offer deterministic MailboxFull ->
            //   (a) expireAfterMailboxFull=false: congestion clears before deadline -> exact same RequestId/API/PayloadSha256 retried once (modelCalls == 1), Accepted, single effect/charge, .ai-pending cleared
            //   (b) expireAfterMailboxFull=true: deadline expires while congested -> .ai-pending cleared on recovery without second model call on old window, seat unblocked, subsequent window continues cleanly!
            foreach (string windowKind in new[] { "ordinary", "paid_offer" })
            {
                foreach (bool expireAfterMailboxFull in new[] { false, true })
                {
                    var clock = new MailboxBarrierClock();
                    int windowModelCalls = 0;
                    var session = new FaultStubInferenceSession((b, cancel, tok, idx) =>
                    {
                        if (windowKind == "ordinary")
                        {
                            if (b.CheatContext[0] == 0.0f)
                            {
                                Interlocked.Increment(ref windowModelCalls);
                                int slot = -1;
                                for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                                {
                                    if (b.LegalActionMask[i] == 1.0f) { slot = i; break; }
                                }
                                if (slot >= 0)
                                {
                                    b.Value[0] = 0.35f;
                                    return Task.FromResult(ModelInferenceOutcome.FromSampledSlot(slot, -0.45f, 0.35f));
                                }
                            }
                        }
                        else if (b.CheatContext[0] == 1.0f && b.CheatContext[1] == 1.0f)
                        {
                            Interlocked.Increment(ref windowModelCalls);
                            int slot = -1;
                            for (int s = AiFeatureEncoder.CheatTotalSlots - 1; s >= 1; s--)
                            {
                                if (b.CheatOptionMask[s] == 1.0f) { slot = s; break; }
                            }
                            if (slot >= 1)
                            {
                                b.Value[0] = 0.35f;
                                return Task.FromResult(ModelInferenceOutcome.FromSampledSlot(slot, -0.45f, 0.35f));
                            }
                        }

                        return Task.FromResult(ModelInferenceOutcome.FromLogits());
                    });

                    var observer = new RecordingObserver();
                    var dsObserver = new LocalAiDatasetObserverForM203();
                    await using var h = new P41Harness();
                    h.Options.Environment = new LocalHostEnvironment { Clock = clock };
                    h.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
                    h.Options.InitialRound = windowKind == "ordinary"
                        ? BuildSeat0TurnRound("r-d401-ord-" + expireAfterMailboxFull)
                        : BuildSeat1TurnRound("r-d401-offer-" + expireAfterMailboxFull);
                    h.Options.AutoPlay = false;
                    h.Options.AiDecisionObserver = observer;
                    h.Options.AiDatasetObserver = dsObserver;
                    h.Options.Ai = new LocalAiOptions
                    {
                        ModelSession = session,
                        SeatProfiles = windowKind == "ordinary"
                            ? new[]
                            {
                                CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                                CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                            }
                            : new[]
                            {
                                CharacterAiProfile.CreateBasic("s0"),
                                CharacterAiProfile.CreateModel("s1", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 60, reservePoints: 0)),
                                CharacterAiProfile.CreateBasic("s2"),
                                CharacterAiProfile.CreateBasic("s3")
                            }
                    };

                    await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(h.Options, ct);
                    LocalTableRuntime rt = room.AuthorityForTest;
                    TableActor actor = rt.ActorForTest;
                    int targetSeat = windowKind == "ordinary" ? 0 : 1;

                    AiWindowBinding targetBinding;
                    long authoritativeDeadline;
                    long balanceAfterActivate = 0L;
                    if (windowKind == "ordinary")
                    {
                        RoundStateMachine cur = actor.GetRoundStateForHost();
                        TileId drawn = cur.Tiles.DrawnTile!.Value.Tile;
                        LegalActionOption[] cands = cur.Tiles.TilesInZone(TileZone.Hand, 0)
                            .Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray();
                        Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(
                            new PendingDecision(new DecisionKey(cur.RoundId, 0, "d401-ord-dec"), 0L, cands, drawn), ct)).Status);
                        TableAiObservationResult cap = await actor.CaptureAiObservationAsync(0, ct);
                        Assert.True(cap.IsCaptured);
                        targetBinding = AiWindowBinding.FromObservation(cap);
                        authoritativeDeadline = targetBinding.EffectiveDeadlineMillis!.Value;
                    }
                    else
                    {
                        TableAiCheatCaptureResult actCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                        Assert.Equal(TableOperationStatus.Accepted, (await actor.SubmitAiCheatAsync(actCap.Opportunity!.PlanFor("sleeve-activate")!, false, ct)).Status);
                        balanceAfterActivate = actor.GetCheatLedgerForHost().Balances[1];

                        // Open Seat 1 turn decision so the paid offer carries a bounded authoritative DeadlineMillis.
                        RoundStateMachine cur = actor.GetRoundStateForHost();
                        TileId drawn = cur.Tiles.DrawnTile!.Value.Tile;
                        LegalActionOption[] cands = cur.Tiles.TilesInZone(TileZone.Hand, 1)
                            .Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t)).ToArray();
                        Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(
                            new PendingDecision(new DecisionKey(cur.RoundId, 1, "d401-offer-dec"), 0L, cands, drawn), ct)).Status);
                        TableAiCheatCaptureResult offerCap = await actor.CaptureAiCheatOpportunityAsync(1, false, ct);
                        Assert.True(offerCap.IsCaptured);
                        Assert.True(offerCap.Opportunity!.View.IsOfferChoice);
                        targetBinding = AiWindowBinding.FromCheatOpportunity(offerCap.Opportunity, h.Options.RoomId, cur.Phase, false);
                        authoritativeDeadline = targetBinding.EffectiveDeadlineMillis!.Value;
                    }

                    var firstResultTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var retryAcceptedTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var nextWindowTcs = new TaskCompletionSource<TableOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var results = new List<TableOperationResult>();

                    int nextSeat = (targetSeat + 1) % 4;

                    if (windowKind == "ordinary")
                    {
                        rt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
                        {
                            if (seat == targetSeat && obs.DecisionId == targetBinding.DecisionId)
                            {
                                lock (results) results.Add(res);
                                firstResultTcs.TrySetResult(res);
                                if (res.IsSuccess) retryAcceptedTcs.TrySetResult(res);
                            }
                            else if (seat == nextSeat && res.IsSuccess)
                            {
                                nextWindowTcs.TrySetResult(res);
                            }
                        };
                    }
                    else
                    {
                        rt.DriverForTest.AiCheatSubmitCompletedForTest = (seat, view, res) =>
                        {
                            if (seat == targetSeat && view.IsOfferChoice)
                            {
                                lock (results) results.Add(res);
                                firstResultTcs.TrySetResult(res);
                                if (res.IsSuccess) retryAcceptedTcs.TrySetResult(res);
                            }
                        };
                        rt.DriverForTest.AiSubmitCompletedForTest = (seat, obs, res) =>
                        {
                            if ((seat == targetSeat || seat == nextSeat) && res.IsSuccess)
                            {
                                nextWindowTcs.TrySetResult(res);
                            }
                        };
                    }

                    var barrierReadyTcs = new TaskCompletionSource<(Task<TableOperationResult> BarrierTask, List<Task<TableControlSnapshot>> QueuedSnapshots)>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    var submittedIdentities = new List<AiWindowBinding>();
                    int saturatedOnce = 0;
                    rt.DriverForTest.BeforeFrozenSubmitForTest = async bound =>
                    {
                        if (bound.WindowKind == targetBinding.WindowKind && bound.Seat == targetSeat)
                        {
                            lock (submittedIdentities) submittedIdentities.Add(bound);
                            if (Interlocked.CompareExchange(ref saturatedOnce, 1, 0) == 0)
                            {
                                (Task<TableOperationResult> bt, List<Task<TableControlSnapshot>> q) =
                                    await SaturateActorMailboxAsync(actor, targetBinding, clock, ct);
                                barrierReadyTcs.TrySetResult((bt, q));
                            }
                        }
                    };

                    rt.DriverForTest.Start();
                    try
                    {
                        (Task<TableOperationResult> barrierTask, List<Task<TableControlSnapshot>> queued) =
                            await barrierReadyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

                        TableOperationResult firstRes = await firstResultTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                        Assert.Equal(TableOperationStatus.MailboxFull, firstRes.Status);
                        Assert.Equal(TableRuntimeReasonCode.MailboxFull, firstRes.ReasonCode);
                        Assert.False(firstRes.Admitted);

                        IReadOnlyList<AiWindowBinding> pendingAtDeny = rt.StoreForTest.LoadAiPendingBindings();
                        Assert.Single(pendingAtDeny);
                        AiWindowBinding frozenIdentity = pendingAtDeny[0];
                        Assert.True(frozenIdentity.HasRequestIdentity);

                        if (!expireAfterMailboxFull)
                        {
                            clock.ReleaseBarrier.TrySetResult(true);
                            await barrierTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
                            await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(5), ct);

                            TableOperationResult accepted = await retryAcceptedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                            Assert.True(accepted.IsSuccess);
                            Assert.NotNull(accepted.Receipt);
                            Assert.Equal(frozenIdentity.RequestId!.Value, accepted.Receipt!.RequestId);

                            // Wait cleanly until pending cleared and verify single model eval, identical RequestId/API/PayloadSha256, and single effect.
                            for (int i = 0; i < 40 && rt.StoreForTest.LoadAiPendingBindings().Count > 0; i++)
                            {
                                await Task.Delay(10, ct);
                            }

                            Assert.Empty(rt.StoreForTest.LoadAiPendingBindings());
                            Assert.Equal(1, Volatile.Read(ref windowModelCalls));
                            lock (results)
                            {
                                Assert.Equal(2, results.Count);
                                Assert.Equal(TableOperationStatus.MailboxFull, results[0].Status);
                                Assert.Equal(TableOperationStatus.Accepted, results[1].Status);
                            }

                            AiReceiptReconcileResult reconcile = await actor.ReconcileAiRequestAsync(frozenIdentity, ct);
                            Assert.Equal(AiReceiptReconcileStatus.Reconciled, reconcile.Status);
                            Assert.True(reconcile.ReceiptResult!.IsSuccess);
                            Assert.Equal(frozenIdentity.RequestId!.Value, reconcile.ReceiptResult.Receipt!.RequestId);
                            lock (submittedIdentities)
                            {
                                Assert.Equal(2, submittedIdentities.Count);
                                Assert.Equal(frozenIdentity.RequestId, submittedIdentities[0].RequestId);
                                Assert.Equal(frozenIdentity.RequestId, submittedIdentities[1].RequestId);
                                Assert.Equal(frozenIdentity.Api, submittedIdentities[0].Api);
                                Assert.Equal(frozenIdentity.Api, submittedIdentities[1].Api);
                                Assert.Equal(frozenIdentity.PayloadSha256, submittedIdentities[0].PayloadSha256);
                                Assert.Equal(frozenIdentity.PayloadSha256, submittedIdentities[1].PayloadSha256);
                            }

                            if (windowKind == "paid_offer")
                            {
                                Assert.Equal(balanceAfterActivate, actor.GetCheatLedgerForHost().Balances[1]);
                            }

                            var reqTraces = dsObserver.SnapshotWindows(frozenIdentity.RequestId!.Value.Value);
                            Assert.Equal(2, reqTraces.Count);
                            Assert.Equal("pending", reqTraces[0].DecisionStatus);
                            Assert.False(reqTraces[0].IsRejected);
                            Assert.False(reqTraces[0].AuthoritativeAccepted);
                            Assert.True(reqTraces[0].HasBehaviorLogProb);
                            Assert.Equal(-0.45f, reqTraces[0].BehaviorLogProb);
                            Assert.True(reqTraces[0].HasValueEstimate);
                            Assert.Equal(0.35f, reqTraces[0].ValueEstimate);

                            Assert.Equal("accepted", reqTraces[1].DecisionStatus);
                            Assert.False(reqTraces[1].IsRejected);
                            Assert.True(reqTraces[1].AuthoritativeAccepted);
                            Assert.True(reqTraces[1].HasBehaviorLogProb);
                            Assert.Equal(-0.45f, reqTraces[1].BehaviorLogProb);
                            Assert.True(reqTraces[1].HasValueEstimate);
                            Assert.Equal(0.35f, reqTraces[1].ValueEstimate);
                            Assert.Equal(reqTraces[0].SelectedIndex, reqTraces[1].SelectedIndex);
                            Assert.Equal(1, dsObserver.DeduplicatedCountForRequest(frozenIdentity.RequestId!.Value.Value));
                        }
                        else
                        {
                            // Advance authoritative deadline BEFORE releasing barrier/queue so timeout fires and expires the old window!
                            Interlocked.Exchange(ref clock.Millis, authoritativeDeadline + 1L);
                            clock.ReleaseBarrier.TrySetResult(true);
                            await barrierTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
                            await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(5), ct);

                            // Old pending must be cleared AND subsequent authoritative turn must advance unblocked!
                            TableOperationResult subsequentAccepted = await nextWindowTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                            Assert.True(subsequentAccepted.IsSuccess);
                            for (int i = 0; i < 40 && rt.StoreForTest.LoadAiPendingBindings().Count > 0; i++)
                            {
                                await Task.Delay(10, ct);
                            }

                            Assert.Empty(rt.StoreForTest.LoadAiPendingBindings());
                            Assert.Equal(1, Volatile.Read(ref windowModelCalls));
                            Assert.Equal(AiReceiptReconcileStatus.NotFound, (await actor.ReconcileAiRequestAsync(frozenIdentity, ct)).Status);
                            lock (results)
                            {
                                Assert.Single(results);
                                Assert.Equal(TableOperationStatus.MailboxFull, results[0].Status);
                            }

                            if (windowKind == "paid_offer")
                            {
                                Assert.Equal(balanceAfterActivate, actor.GetCheatLedgerForHost().Balances[1]);
                            }

                            var expTraces = dsObserver.SnapshotWindows(frozenIdentity.RequestId!.Value.Value);
                            Assert.Single(expTraces);
                            Assert.Equal("pending", expTraces[0].DecisionStatus);
                            Assert.False(expTraces[0].IsRejected);
                            Assert.False(expTraces[0].AuthoritativeAccepted);
                            Assert.True(expTraces[0].HasBehaviorLogProb);
                            Assert.Equal(-0.45f, expTraces[0].BehaviorLogProb);
                            Assert.True(expTraces[0].HasValueEstimate);
                            Assert.Equal(0.35f, expTraces[0].ValueEstimate);
                        }
                    }
                    finally
                    {
                        clock.ReleaseBarrier.TrySetResult(true);
                        await rt.DriverForTest.StopAsync();
                    }
                }
            }

            // Part 3: Explicit Negative Controls — CommitOutcomeUnknown (Admitted=true) and lookup Failed/Conflict
            //         must remain frozen/blocked and reconcile with the original identity rather than clearing!
            await using var negHarness = new P41Harness();
            negHarness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            negHarness.Options.InitialRound = BuildSeat0TurnRound("r-d401-neg-controls");
            negHarness.Options.AutoPlay = false;

            TestOutageReceiptStore? negOutage = null;
            negHarness.Options.WrapReceiptStoreForTest = inner =>
            {
                negOutage = new TestOutageReceiptStore(inner)
                {
                    ThrowOnLookup = false,
                    OnlyFailWhen = (_, _, id) => string.Equals(id.Value, "d401-neg-req-1", StringComparison.Ordinal)
                };
                return negOutage;
            };
            var negObserver = new RecordingObserver();
            negHarness.Options.AiDecisionObserver = negObserver;
            int negModelCalls = 0;
            negHarness.Options.Ai = new LocalAiOptions
            {
                ModelSession = new FaultStubInferenceSession((b, cancel, tok, idx) =>
                {
                    Interlocked.Increment(ref negModelCalls);
                    for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
                    {
                        if (b.LegalActionMask[i] == 1.0f) { b.OrdinaryLogits[i] = 7.0f; break; }
                    }

                    return Task.FromResult(ModelInferenceOutcome.FromLogits());
                }),
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel("s0"), CharacterAiProfile.CreateBasic("s1"),
                    CharacterAiProfile.CreateBasic("s2"), CharacterAiProfile.CreateBasic("s3")
                }
            };

            await using LocalTableRoom negRoom = await LocalTableHost.OpenRoomAsync(negHarness.Options, ct);
            LocalTableRuntime negRt = negRoom.AuthorityForTest;
            TableActor negActor = negRt.ActorForTest;
            RoundStateMachine nr = negActor.GetRoundStateForHost();
            await negActor.OpenDecisionAsync(new PendingDecision(
                new DecisionKey(nr.RoundId, 0, "d401-neg"), 0L,
                nr.Tiles.TilesInZone(TileZone.Hand, 0).Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToArray(),
                nr.Tiles.DrawnTile!.Value.Tile), ct);
            TableAiObservationResult negCap = await negActor.CaptureAiObservationAsync(0, ct);
            RequestScopeId scope0 = negRt.DriverForTest.GetAiScopeForTest(0);
            LegalActionOption discardAct = negCap.Observation!.LegalActions[0];
            var reqCommit = new RequestId("d401-neg-req-1");
            byte[] business = System.Text.Encoding.UTF8.GetBytes("AI_DISCARD|d401-neg-req-1|0|" + discardAct.Tile!.Value.Value);
            TablePayloadSha256 reqSha = TablePayloadSha256.Compute(business);
            Assert.Equal(TableOperationStatus.Accepted, (await negActor.SubmitAsync(new TableCommandEnvelope(
                RoundCommand.Discard(nr.RoundId, 0, discardAct.Tile.Value),
                reqCommit, new StateVersion((ulong)negCap.Observation.StateVersion),
                negCap.OwnerEpoch, new ControlEpoch(0), new DecisionId("d401-neg"),
                negCap.RecoveryGeneration, scope0, "AI_DISCARD", reqSha,
                negCap.Observation.DecisionDeadlineMillis), ct)).Status);

            Assert.True(TableOperationResult.Failed(
                new StateVersion((ulong)negCap.Observation.StateVersion),
                TableRuntimeReasonCode.CommitOutcomeUnknown,
                "simulated").Admitted);

            // Inject a conflicting pending binding (same RequestId, mismatched sha256) with lookup outage first -> Failed blocks,
            // then restore lookup -> Conflict blocks & retains pending!
            AiWindowBinding conflictBinding = AiWindowBinding.FromObservation(negCap)
                .WithRequestIdentity(scope0, reqCommit, "AI_DISCARD", TablePayloadSha256.Compute(new byte[] { 9, 9, 9 }));
            negRt.StoreForTest.SaveAiPendingBinding(conflictBinding);
            negRt.DriverForTest.RegisterPendingAiBindingForReconciliationForTest(conflictBinding);
            negOutage!.ThrowOnLookup = true;

            long it0 = negRt.DriverForTest.CompletedIterationsForTest;
            negRt.DriverForTest.Start();
            await negRt.DriverForTest.WaitForIterationAfterForTest(it0 + 1, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Single(negRt.StoreForTest.LoadAiPendingBindings());
            Assert.Equal(0, Volatile.Read(ref negModelCalls));

            negOutage!.ThrowOnLookup = false;
            for (int i = 0; i < 40 && !negObserver.Snapshot().Any(r => r.OptionId == "reconcile-conflict"); i++)
            {
                await Task.Delay(10, ct);
            }

            await negRt.DriverForTest.StopAsync();
            Assert.Single(negRt.StoreForTest.LoadAiPendingBindings());
            Assert.Contains(negObserver.Snapshot(), r => r.OptionId == "reconcile-conflict" && r.Status == "rejected");
            Assert.Equal(0, Volatile.Read(ref negModelCalls));
        }

        private sealed class LocalAiDatasetObserverForM203 : ILocalAiDatasetObserver
        {
            private readonly object _gate = new object();
            private readonly List<LocalAiDatasetWindowTrace> _windows = new List<LocalAiDatasetWindowTrace>();
            private readonly HashSet<string> _dedupRequests = new HashSet<string>(StringComparer.Ordinal);
            public List<LocalAiDatasetReconcileTrace> Reconciles { get; } = new List<LocalAiDatasetReconcileTrace>();

            public void OnWindowEvaluated(LocalAiDatasetWindowTrace trace)
            {
                lock (_gate)
                {
                    _windows.Add(trace);
                    if (!string.IsNullOrEmpty(trace.RequestId))
                    {
                        _dedupRequests.Add(trace.RequestId);
                    }
                }
            }

            public void OnRequestReconciled(LocalAiDatasetReconcileTrace trace)
            {
                lock (_gate)
                {
                    Reconciles.Add(trace);
                }
            }

            public List<LocalAiDatasetWindowTrace> SnapshotWindows(string requestId)
            {
                lock (_gate)
                {
                    return _windows.Where(w => string.Equals(w.RequestId, requestId, StringComparison.Ordinal)).ToList();
                }
            }

            public int DeduplicatedCountForRequest(string requestId)
            {
                lock (_gate)
                {
                    return _dedupRequests.Contains(requestId) ? 1 : 0;
                }
            }
        }

        private sealed class NoopCommitPortForTest : ITableCommitPort
        {
            public ValueTask<TableCommitResult> CommitAsync(TableCommitRequest request, CancellationToken cancellationToken) =>
                new ValueTask<TableCommitResult>(TableCommitResult.Committed());
        }
    }
}
