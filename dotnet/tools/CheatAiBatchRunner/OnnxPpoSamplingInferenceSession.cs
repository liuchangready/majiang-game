using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal sealed record PpoSamplingCallTrace(
    int CallIndex,
    int? RngDrawIndex,
    double? RngUnitDraw,
    int ValidCount,
    int? SampledSlot,
    float? BehaviorLogProb,
    float? ValueEstimate,
    string FaultInjected,
    string OutcomeStatus,
    string ReasonCode);

internal sealed class PpoControllableMonotonicClock : IMonotonicClockWaiter
{
    private readonly object _gate = new();
    private readonly List<(long Target, TaskCompletionSource<bool> Tcs)> _waiters = new();
    private long _monotonicMillis;
    private long _utcMillis = 1_700_000_000_000L;

    public PpoControllableMonotonicClock(long initialMonotonicMillis = 1_000L)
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

        var due = new List<TaskCompletionSource<bool>>();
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

/// <summary>
/// Opt-in PPO sampling wrapper around an <see cref="IModelInferenceSession"/> (normally
/// <see cref="OnnxRuntimeModelInferenceSession"/>).
/// Computes masked softmax probabilities over valid ordinary candidates (<c>legal_action_mask == 1.0f</c>),
/// draws a deterministic sample using an explicit independent seed, and returns both the sampled
/// action slot and exact <c>behavior_log_prob</c> / <c>value_estimate</c> for authoritative submission.
/// </summary>
internal sealed class OnnxPpoSamplingInferenceSession : IModelInferenceSession
{
    private readonly IModelInferenceSession _inner;
    private readonly object _gate = new();
    private readonly int? _faultAtCallIndex;
    private readonly string _faultKind;
    private readonly PpoControllableMonotonicClock? _clock;
    private readonly List<PpoSamplingCallTrace> _traces = new();
    private ulong _rngState;
    private int _callCount;
    private int _rngDrawCount;
    private int _faultsTriggered;

    public OnnxPpoSamplingInferenceSession(
        IModelInferenceSession inner,
        ulong samplingSeed,
        int? faultAtCallIndex = null,
        string? faultKind = null,
        PpoControllableMonotonicClock? clock = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        SamplingSeed = samplingSeed;
        _rngState = samplingSeed ^ 0x9E3779B97F4A7C15UL;
        _faultAtCallIndex = faultAtCallIndex;
        _faultKind = faultKind ?? string.Empty;
        _clock = clock;
    }

    public ulong SamplingSeed { get; }
    public string ModelVersion => _inner.ModelVersion;
    public AiTensorContractVersion ContractVersion => _inner.ContractVersion;
    public int CallCount { get { lock (_gate) return _callCount; } }
    public int FaultsTriggered { get { lock (_gate) return _faultsTriggered; } }

    public PpoSamplingCallTrace[] SnapshotTraces()
    {
        lock (_gate)
        {
            return _traces.ToArray();
        }
    }

    public IModelInferenceCancelHandle CreateCancelHandle() => _inner.CreateCancelHandle();

    public async Task<ModelInferenceOutcome> RunAsync(
        AiEncodedBuffers buffers,
        IModelInferenceCancelHandle cancelHandle,
        CancellationToken cancellationToken)
    {
        int callIdx;
        lock (_gate)
        {
            callIdx = ++_callCount;
        }

        if (_faultAtCallIndex.HasValue && callIdx == _faultAtCallIndex.Value && !string.IsNullOrEmpty(_faultKind))
        {
            switch (_faultKind)
            {
                case "soft_timeout":
                {
                    if (_clock == null)
                    {
                        throw new InvalidOperationException("Controllable clock required for soft_timeout injection.");
                    }

                    lock (_gate)
                    {
                        _faultsTriggered++;
                    }

                    _clock.Advance(35L);
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!cancelHandle.IsTerminationRequested && DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(1, CancellationToken.None).ConfigureAwait(false);
                    }

                    // Complete late with real ORT so AiInferenceScheduler exercises late discard + fallback.
                    ModelInferenceOutcome lateOutcome = await _inner.RunAsync(
                        buffers, new OnnxRuntimeCancelHandle(), CancellationToken.None).ConfigureAwait(false);
                    RecordTrace(callIdx, null, null, 0, null, null, null, "soft_timeout", lateOutcome.Status.ToString(), "SOFT_TIMEOUT");
                    return lateOutcome;
                }
                case "auth_timeout":
                {
                    if (_clock == null)
                    {
                        throw new InvalidOperationException("Controllable clock required for auth_timeout injection.");
                    }

                    lock (_gate)
                    {
                        _faultsTriggered++;
                    }

                    _clock.Advance(25_000L);
                    RecordTrace(callIdx, null, null, 0, null, null, null, "auth_timeout", ModelInferenceStatus.Cancelled.ToString(), "ONNX_TERMINATED");
                    return ModelInferenceOutcome.Cancelled("ONNX_TERMINATED");
                }
                case "backend_fault":
                {
                    lock (_gate)
                    {
                        _faultsTriggered++;
                    }

                    RecordTrace(callIdx, null, null, 0, null, null, null, "backend_fault", ModelInferenceStatus.Failed.ToString(), "INJECTED_PPO_BACKEND_FAULT");
                    return ModelInferenceOutcome.Failed("INJECTED_PPO_BACKEND_FAULT");
                }
                case "nan_output":
                {
                    ModelInferenceOutcome innerErrRes = await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
                    if (innerErrRes.Status == ModelInferenceStatus.Succeeded)
                    {
                        lock (_gate)
                        {
                            _faultsTriggered++;
                        }

                        buffers.OrdinaryLogits[0] = float.NaN;
                        RecordTrace(callIdx, null, null, 0, null, null, null, "nan_output", innerErrRes.Status.ToString(), "INJECTED_NAN_OUTPUT");
                    }
                    else
                    {
                        RecordTrace(callIdx, null, null, 0, null, null, null, string.Empty, innerErrRes.Status.ToString(), innerErrRes.ReasonCode);
                    }

                    return innerErrRes;
                }
            }
        }

        ModelInferenceOutcome innerRes = await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
        if (innerRes.Status != ModelInferenceStatus.Succeeded)
        {
            RecordTrace(callIdx, null, null, 0, null, null, null, string.Empty, innerRes.Status.ToString(), innerRes.ReasonCode);
            return innerRes;
        }

        if (!TrySampleMaskedOrdinary(
                buffers.OrdinaryLogits,
                buffers.LegalActionMask,
                buffers.Value,
                out int sampledSlot,
                out float behaviorLogProb,
                out float valueEstimate,
                out int validCount,
                out int rngDrawIdx,
                out double rngUnitDraw,
                out string errorCode))
        {
            RecordTrace(callIdx, null, null, validCount, null, null, null, string.Empty, ModelInferenceStatus.Failed.ToString(), errorCode);
            return ModelInferenceOutcome.Failed(errorCode);
        }

        if (_faultAtCallIndex.HasValue && callIdx == _faultAtCallIndex.Value && _faultKind == "missing_telemetry")
        {
            lock (_gate)
            {
                _faultsTriggered++;
            }

            RecordTrace(
                callIdx,
                rngDrawIdx,
                rngUnitDraw,
                validCount,
                sampledSlot,
                null,
                null,
                "missing_telemetry",
                ModelInferenceStatus.Succeeded.ToString(),
                "INJECTED_MISSING_PPO_TELEMETRY");
            return ModelInferenceOutcome.FromSelectedSlot(sampledSlot);
        }

        RecordTrace(
            callIdx,
            rngDrawIdx,
            rngUnitDraw,
            validCount,
            sampledSlot,
            behaviorLogProb,
            valueEstimate,
            string.Empty,
            ModelInferenceStatus.Succeeded.ToString(),
            string.Empty);
        return ModelInferenceOutcome.FromSampledSlot(sampledSlot, behaviorLogProb, valueEstimate);
    }

    private void RecordTrace(
        int callIdx,
        int? rngDrawIdx,
        double? rngUnitDraw,
        int validCount,
        int? sampledSlot,
        float? behaviorLogProb,
        float? valueEstimate,
        string faultInjected,
        string outcomeStatus,
        string reasonCode)
    {
        lock (_gate)
        {
            _traces.Add(new PpoSamplingCallTrace(
                callIdx,
                rngDrawIdx,
                rngUnitDraw,
                validCount,
                sampledSlot,
                behaviorLogProb,
                valueEstimate,
                faultInjected,
                outcomeStatus,
                reasonCode));
        }
    }

    private bool TrySampleMaskedOrdinary(
        ReadOnlySpan<float> logits,
        ReadOnlySpan<float> mask,
        ReadOnlySpan<float> value,
        out int sampledSlot,
        out float behaviorLogProb,
        out float valueEstimate,
        out int validCount,
        out int rngDrawIndex,
        out double rngUnitDraw,
        out string errorCode)
    {
        sampledSlot = -1;
        behaviorLogProb = 0.0f;
        valueEstimate = 0.0f;
        validCount = 0;
        rngDrawIndex = 0;
        rngUnitDraw = 0.0;
        errorCode = string.Empty;

        if (logits.Length != AiFeatureEncoder.OrdinaryMaxActions ||
            mask.Length != AiFeatureEncoder.OrdinaryMaxActions ||
            value.Length < 1)
        {
            errorCode = "INVALID_OUTPUT_SHAPE";
            return false;
        }

        float v0 = value[0];
        if (!float.IsFinite(v0))
        {
            errorCode = "NON_FINITE_VALUE_OUTPUT";
            return false;
        }

        double maxLogit = double.NegativeInfinity;
        Span<int> validSlots = stackalloc int[AiFeatureEncoder.OrdinaryMaxActions];

        for (int i = 0; i < AiFeatureEncoder.OrdinaryMaxActions; i++)
        {
            float logit = logits[i];
            if (!float.IsFinite(logit))
            {
                errorCode = "NON_FINITE_MODEL_OUTPUT";
                return false;
            }

            float m = mask[i];
            if (m != 0.0f && m != 1.0f)
            {
                errorCode = "INVALID_MASK_VALUE";
                return false;
            }

            if (m == 1.0f)
            {
                validSlots[validCount++] = i;
                if (logit > maxLogit)
                {
                    maxLogit = logit;
                }
            }
        }

        if (validCount == 0)
        {
            errorCode = "NO_VALID_MASK_SLOT";
            return false;
        }

        double sumExp = 0.0;
        for (int k = 0; k < validCount; k++)
        {
            int slot = validSlots[k];
            sumExp += Math.Exp((double)logits[slot] - maxLogit);
        }

        if (!double.IsFinite(sumExp) || sumExp <= 0.0)
        {
            errorCode = "NON_FINITE_SOFTMAX";
            return false;
        }

        double logZ = maxLogit + Math.Log(sumExp);
        (rngDrawIndex, rngUnitDraw) = NextUnitDouble();

        int chosenIdx = validSlots[validCount - 1];
        double cum = 0.0;
        for (int k = 0; k < validCount; k++)
        {
            int slot = validSlots[k];
            cum += Math.Exp((double)logits[slot] - logZ);
            if (rngUnitDraw < cum)
            {
                chosenIdx = slot;
                break;
            }
        }

        double lpDouble = (double)logits[chosenIdx] - logZ;
        float lp = (float)lpDouble;
        if (!float.IsFinite(lp))
        {
            errorCode = "NON_FINITE_LOG_PROB";
            return false;
        }

        if (lp > 0.0f && lp <= 1e-6f)
        {
            lp = 0.0f;
        }

        sampledSlot = chosenIdx;
        behaviorLogProb = lp;
        valueEstimate = v0;
        return true;
    }

    private (int DrawIndex, double Value) NextUnitDouble()
    {
        ulong z;
        int drawIdx;
        lock (_gate)
        {
            _rngState += 0x9E3779B97F4A7C15UL;
            z = _rngState;
            drawIdx = ++_rngDrawCount;
        }

        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (drawIdx, (z >> 11) * (1.0 / (1UL << 53)));
    }

    internal static ulong DeriveRoundSamplingSeed(ulong masterSampleSeed, int roundIndex)
    {
        ulong z = masterSampleSeed ^ ((ulong)roundIndex * 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private sealed class StubInnerSession : IModelInferenceSession
    {
        private readonly Func<AiEncodedBuffers, ModelInferenceOutcome> _fn;
        public StubInnerSession(Func<AiEncodedBuffers, ModelInferenceOutcome> fn) => _fn = fn;
        public string ModelVersion => "stub-ppo-v1";
        public AiTensorContractVersion ContractVersion => AiTensorContractVersion.Current;
        public IModelInferenceCancelHandle CreateCancelHandle() => new ManagedModelInferenceCancelHandle();
        public Task<ModelInferenceOutcome> RunAsync(AiEncodedBuffers buffers, IModelInferenceCancelHandle cancelHandle, CancellationToken cancellationToken) =>
            Task.FromResult(_fn(buffers));
    }

    internal static async Task<int> RunSelfTestAsync()
    {
        var bufs = new AiEncodedBuffers();
        bufs.LegalActionMask[0] = 1.0f;
        bufs.LegalActionMask[1] = 1.0f;
        bufs.OrdinaryLogits[0] = 0.25f;
        bufs.OrdinaryLogits[1] = 0.75f;
        bufs.Value[0] = 0.1f;

        // 1. Single missing_telemetry injection must count FaultsTriggered == 1 (never 2).
        var okInner = new StubInnerSession(_ => ModelInferenceOutcome.FromLogits());
        var sess1 = new OnnxPpoSamplingInferenceSession(okInner, 12345UL, faultAtCallIndex: 2, faultKind: "missing_telemetry");
        using (IModelInferenceCancelHandle h1 = sess1.CreateCancelHandle())
        {
            ModelInferenceOutcome r1 = await sess1.RunAsync(bufs, h1, CancellationToken.None).ConfigureAwait(false);
            ModelInferenceOutcome r2 = await sess1.RunAsync(bufs, h1, CancellationToken.None).ConfigureAwait(false);
            if (!r1.BehaviorLogProb.HasValue || !r1.ValueEstimate.HasValue ||
                r2.BehaviorLogProb.HasValue || r2.ValueEstimate.HasValue || !r2.SelectedSlot.HasValue ||
                sess1.FaultsTriggered != 1)
            {
                Console.Error.WriteLine($"FAIL ppo sampling self-test: missing_telemetry FaultsTriggered={sess1.FaultsTriggered}");
                return 1;
            }
        }

        // 2. Backend failure on fault call must NOT report missing_telemetry or nan_output as triggered (FaultsTriggered == 0).
        foreach (string kind in new[] { "missing_telemetry", "nan_output" })
        {
            var failInner = new StubInnerSession(_ => ModelInferenceOutcome.Failed("INNER_BACKEND_FAIL"));
            var sessFail = new OnnxPpoSamplingInferenceSession(failInner, 12345UL, faultAtCallIndex: 1, faultKind: kind);
            using IModelInferenceCancelHandle hf = sessFail.CreateCancelHandle();
            ModelInferenceOutcome rf = await sessFail.RunAsync(bufs, hf, CancellationToken.None).ConfigureAwait(false);
            if (rf.Status != ModelInferenceStatus.Failed || sessFail.FaultsTriggered != 0)
            {
                Console.Error.WriteLine($"FAIL ppo sampling self-test: {kind} pre-injection failure triggered={sessFail.FaultsTriggered}");
                return 1;
            }
        }

        Console.WriteLine("PASS ppo sampling self-test: missing_telemetry_single_count=1 pre_injection_fail_count=0");
        return 0;
    }
}
