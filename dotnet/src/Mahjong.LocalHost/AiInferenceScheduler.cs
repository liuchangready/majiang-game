using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>
    /// Optional monotonic clock wait hook for deterministic tests. Controllable test clocks
    /// can implement this interface so soft-budget timers wake immediately when the test
    /// advances monotonic time, without wall-clock sleeps or polling races.
    /// </summary>
    public interface IMonotonicClockWaiter : ITableClock
    {
        Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken);
    }

    public sealed class AiInferenceSchedulerOptions
    {
        public int MaxConcurrentWorkers { get; set; } = 2;

        public double MaxSoftBudgetMs { get; set; } = 30.0;

        public long MinRemainingMsForInference { get; set; } = 15L;

        /// <summary>
        /// Calibrated reserve subtracted from remaining deadline time when computing soft budget:
        /// <c>min(30ms, remainingMs * 0.6, remainingMs - submitReserveMs)</c>.
        /// Calibrated from M2-03 real LocalTableDriver encode + queue + pre-admission durable sidecar + revalidate
        /// benchmarks (P50 ~11.9-19.1ms, P95 ~17.6-17.8ms under NTFS FlushToDisk; default 22.0ms).
        /// </summary>
        public double SubmitReserveMs { get; set; } = 22.0;

        /// <summary>
        /// Maximum monotonic milliseconds to wait for a busy worker slot before falling back.
        /// Set to <c>0</c> for immediate non-blocking fallback when all worker slots are occupied.
        /// </summary>
        public long SlotAcquireWaitMs { get; set; } = 2L;

        public int ConsecutiveSoftTimeoutsToBreak { get; set; } = 3;

        public int ShutdownWaitTimeoutMs { get; set; } = 250;

        public AiTensorContractVersion ExpectedContractVersion { get; set; } = AiTensorContractVersion.Current;

        public void Validate()
        {
            if (MaxConcurrentWorkers < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(MaxConcurrentWorkers),
                    MaxConcurrentWorkers,
                    "MaxConcurrentWorkers must be at least 1.");
            }

            if (double.IsNaN(MaxSoftBudgetMs) || double.IsInfinity(MaxSoftBudgetMs) || MaxSoftBudgetMs <= 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(MaxSoftBudgetMs),
                    MaxSoftBudgetMs,
                    "MaxSoftBudgetMs must be positive.");
            }

            if (MinRemainingMsForInference < 0L)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(MinRemainingMsForInference),
                    MinRemainingMsForInference,
                    "MinRemainingMsForInference cannot be negative.");
            }

            if (double.IsNaN(SubmitReserveMs) || double.IsInfinity(SubmitReserveMs) || SubmitReserveMs < 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(SubmitReserveMs),
                    SubmitReserveMs,
                    "SubmitReserveMs cannot be negative.");
            }

            if (SlotAcquireWaitMs < 0L)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(SlotAcquireWaitMs),
                    SlotAcquireWaitMs,
                    "SlotAcquireWaitMs cannot be negative.");
            }

            if (ConsecutiveSoftTimeoutsToBreak < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(ConsecutiveSoftTimeoutsToBreak),
                    ConsecutiveSoftTimeoutsToBreak,
                    "ConsecutiveSoftTimeoutsToBreak must be at least 1.");
            }

            if (ShutdownWaitTimeoutMs < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(ShutdownWaitTimeoutMs),
                    ShutdownWaitTimeoutMs,
                    "ShutdownWaitTimeoutMs cannot be negative.");
            }
        }

        internal AiInferenceSchedulerOptions Clone()
        {
            return new AiInferenceSchedulerOptions
            {
                MaxConcurrentWorkers = MaxConcurrentWorkers,
                MaxSoftBudgetMs = MaxSoftBudgetMs,
                MinRemainingMsForInference = MinRemainingMsForInference,
                SubmitReserveMs = SubmitReserveMs,
                SlotAcquireWaitMs = SlotAcquireWaitMs,
                ConsecutiveSoftTimeoutsToBreak = ConsecutiveSoftTimeoutsToBreak,
                ShutdownWaitTimeoutMs = ShutdownWaitTimeoutMs,
                ExpectedContractVersion = ExpectedContractVersion
            };
        }
    }

    public enum AiInferenceSlotState : byte
    {
        Available = 0,
        InUse = 1,
        CancelledPendingExit = 2
    }

    public sealed class AiInferenceSlot
    {
        internal AiInferenceSlot(int slotIndex)
        {
            SlotIndex = slotIndex;
            Buffers = new AiEncodedBuffers();
        }

        public int SlotIndex { get; }

        public AiEncodedBuffers Buffers { get; }

        public AiInferenceSlotState State { get; internal set; }

        internal IModelInferenceCancelHandle? ActiveCancelHandle { get; set; }

        internal AiInferenceScheduler.WorkerCancelCoordinator? ActiveCoordinator { get; set; }

        internal AiWindowBinding? ActiveBinding { get; set; }

        internal long LeaseId { get; set; }
    }

    public sealed class AiInferenceMetricsSnapshot
    {
        internal AiInferenceMetricsSnapshot(
            long totalRequests,
            long modelSucceededCount,
            long encodingFallbackCount,
            long budgetSkippedCount,
            long remainingBelowMinimumCount,
            long nonPositiveBudgetCount,
            long circuitBreakerOpenSkipCount,
            long slotUnavailableCount,
            long authoritativeDeadlineReachedCount,
            long softTimeoutCount,
            long backendErrorFallbackCount,
            long backendCancelledCount,
            long invalidOutputFallbackCount,
            long lateResultDiscardedCount,
            long invalidatedResultDiscardedCount,
            long staleWindowRejectedCount,
            long reconciledOriginalRequestCount,
            long circuitBreakerTripsCount,
            long shutdownTimedOutWorkersCount,
            int maxConcurrentWorkers,
            int peakConcurrentWorkers,
            int availableSlotCount,
            int inUseSlotCount,
            int cancelledPendingExitSlotCount,
            double lastEncodeMs,
            double lastInferenceMs,
            double lastRevalidateMs,
            double lastSubmitMs,
            double maxEncodeMs,
            double maxRevalidateMs,
            double maxSubmitMs,
            double lastPreSubmitPersistMs = 0.0,
            double maxPreSubmitPersistMs = 0.0,
            double lastPostSubmitPersistMs = 0.0,
            double maxPostSubmitPersistMs = 0.0)
        {
            TotalRequests = totalRequests;
            ModelSucceededCount = modelSucceededCount;
            EncodingFallbackCount = encodingFallbackCount;
            BudgetSkippedCount = budgetSkippedCount;
            RemainingBelowMinimumCount = remainingBelowMinimumCount;
            NonPositiveBudgetCount = nonPositiveBudgetCount;
            CircuitBreakerOpenSkipCount = circuitBreakerOpenSkipCount;
            SlotUnavailableCount = slotUnavailableCount;
            AuthoritativeDeadlineReachedCount = authoritativeDeadlineReachedCount;
            SoftTimeoutCount = softTimeoutCount;
            BackendErrorFallbackCount = backendErrorFallbackCount;
            BackendCancelledCount = backendCancelledCount;
            InvalidOutputFallbackCount = invalidOutputFallbackCount;
            LateResultDiscardedCount = lateResultDiscardedCount;
            InvalidatedResultDiscardedCount = invalidatedResultDiscardedCount;
            StaleWindowRejectedCount = staleWindowRejectedCount;
            ReconciledOriginalRequestCount = reconciledOriginalRequestCount;
            CircuitBreakerTripsCount = circuitBreakerTripsCount;
            ShutdownTimedOutWorkersCount = shutdownTimedOutWorkersCount;
            MaxConcurrentWorkers = maxConcurrentWorkers;
            PeakConcurrentWorkers = peakConcurrentWorkers;
            AvailableSlotCount = availableSlotCount;
            InUseSlotCount = inUseSlotCount;
            CancelledPendingExitSlotCount = cancelledPendingExitSlotCount;
            LastEncodeMs = lastEncodeMs;
            LastInferenceMs = lastInferenceMs;
            LastRevalidateMs = lastRevalidateMs;
            LastSubmitMs = lastSubmitMs;
            MaxEncodeMs = maxEncodeMs;
            MaxRevalidateMs = maxRevalidateMs;
            MaxSubmitMs = maxSubmitMs;
            LastPreSubmitPersistMs = lastPreSubmitPersistMs;
            MaxPreSubmitPersistMs = maxPreSubmitPersistMs;
            LastPostSubmitPersistMs = lastPostSubmitPersistMs;
            MaxPostSubmitPersistMs = maxPostSubmitPersistMs;
        }

        public long TotalRequests { get; }
        public long ModelSucceededCount { get; }
        public long EncodingFallbackCount { get; }
        public long BudgetSkippedCount { get; }
        public long RemainingBelowMinimumCount { get; }
        public long NonPositiveBudgetCount { get; }
        public long CircuitBreakerOpenSkipCount { get; }
        public long SlotUnavailableCount { get; }
        public long AuthoritativeDeadlineReachedCount { get; }
        public long SoftTimeoutCount { get; }
        public long BackendErrorFallbackCount { get; }
        public long BackendCancelledCount { get; }
        public long InvalidOutputFallbackCount { get; }
        public long LateResultDiscardedCount { get; }
        public long InvalidatedResultDiscardedCount { get; }
        public long StaleWindowRejectedCount { get; }
        public long ReconciledOriginalRequestCount { get; }
        public long CircuitBreakerTripsCount { get; }
        public long ShutdownTimedOutWorkersCount { get; }
        public int MaxConcurrentWorkers { get; }
        public int PeakConcurrentWorkers { get; }
        public int AvailableSlotCount { get; }
        public int InUseSlotCount { get; }
        public int CancelledPendingExitSlotCount { get; }
        public double LastEncodeMs { get; }
        public double LastInferenceMs { get; }
        public double LastRevalidateMs { get; }
        public double LastSubmitMs { get; }
        public double MaxEncodeMs { get; }
        public double MaxRevalidateMs { get; }
        public double MaxSubmitMs { get; }
        public double LastPreSubmitPersistMs { get; }
        public double MaxPreSubmitPersistMs { get; }
        public double LastPostSubmitPersistMs { get; }
        public double MaxPostSubmitPersistMs { get; }
    }

    public enum AiScheduledDecisionKind : byte
    {
        ModelSelected = 0,
        Fallback = 1,
        AuthoritativeDeadlineReached = 2,
        Invalidated = 3
    }

    public sealed class AiScheduledOrdinaryOutcome
    {
        private AiScheduledOrdinaryOutcome(
            AiScheduledDecisionKind kind,
            LegalActionOption? option,
            string reasonCode,
            string detail,
            bool isFallback,
            int? selectedSlot = null,
            float? behaviorLogProb = null,
            float? valueEstimate = null,
            AiEncodedInputsSnapshot? capturedInputs = null,
            double encodeMs = 0.0,
            double inferenceRunMs = 0.0,
            double decodeAndResolveMs = 0.0)
        {
            Kind = kind;
            Option = option;
            ReasonCode = reasonCode ?? string.Empty;
            Detail = detail ?? string.Empty;
            IsFallback = isFallback;
            SelectedSlot = selectedSlot;
            BehaviorLogProb = behaviorLogProb;
            ValueEstimate = valueEstimate;
            CapturedInputs = capturedInputs;
            EncodeMs = encodeMs;
            InferenceRunMs = inferenceRunMs;
            DecodeAndResolveMs = decodeAndResolveMs;
        }

        public AiScheduledDecisionKind Kind { get; }

        public LegalActionOption? Option { get; }

        public string ReasonCode { get; }

        public string Detail { get; }

        public bool IsFallback { get; }

        public int? SelectedSlot { get; }

        public float? BehaviorLogProb { get; }

        public float? ValueEstimate { get; }

        public double EncodeMs { get; }

        public double InferenceRunMs { get; }

        public double DecodeAndResolveMs { get; }

        internal AiEncodedInputsSnapshot? CapturedInputs { get; }

        internal AiScheduledOrdinaryOutcome WithTimings(double encodeMs, double inferenceRunMs, double decodeAndResolveMs) =>
            new AiScheduledOrdinaryOutcome(
                Kind,
                Option,
                ReasonCode,
                Detail,
                IsFallback,
                SelectedSlot,
                BehaviorLogProb,
                ValueEstimate,
                CapturedInputs,
                encodeMs,
                inferenceRunMs,
                decodeAndResolveMs);

        public static AiScheduledOrdinaryOutcome ModelSelected(
            LegalActionOption option,
            int? selectedSlot = null,
            float? behaviorLogProb = null,
            float? valueEstimate = null,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledOrdinaryOutcome(
                AiScheduledDecisionKind.ModelSelected,
                option,
                string.Empty,
                string.Empty,
                false,
                selectedSlot,
                behaviorLogProb,
                valueEstimate,
                capturedInputs);

        public static AiScheduledOrdinaryOutcome Fallback(
            LegalActionOption option,
            string reasonCode,
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledOrdinaryOutcome(
                AiScheduledDecisionKind.Fallback,
                option,
                reasonCode,
                detail,
                true,
                capturedInputs: capturedInputs);

        public static AiScheduledOrdinaryOutcome DeadlineReached(
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledOrdinaryOutcome(
                AiScheduledDecisionKind.AuthoritativeDeadlineReached,
                null,
                "DEADLINE_EXPIRED",
                detail,
                false,
                capturedInputs: capturedInputs);

        public static AiScheduledOrdinaryOutcome Invalidated(
            string reasonCode,
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledOrdinaryOutcome(
                AiScheduledDecisionKind.Invalidated,
                null,
                reasonCode,
                detail,
                false,
                capturedInputs: capturedInputs);
    }

    public sealed class AiScheduledCheatOutcome
    {
        private AiScheduledCheatOutcome(
            AiScheduledDecisionKind kind,
            AiCheatOption? option,
            string reasonCode,
            string detail,
            bool isFallback,
            bool isSafeDefault,
            int? selectedSlot = null,
            float? behaviorLogProb = null,
            float? valueEstimate = null,
            AiEncodedInputsSnapshot? capturedInputs = null)
        {
            Kind = kind;
            Option = option;
            ReasonCode = reasonCode ?? string.Empty;
            Detail = detail ?? string.Empty;
            IsFallback = isFallback;
            IsSafeDefault = isSafeDefault;
            SelectedSlot = selectedSlot;
            BehaviorLogProb = behaviorLogProb;
            ValueEstimate = valueEstimate;
            CapturedInputs = capturedInputs;
        }

        public AiScheduledDecisionKind Kind { get; }

        /// <summary>Null means slot 0 skip on optional activation; non-null is the verbatim selected option.</summary>
        public AiCheatOption? Option { get; }

        public string ReasonCode { get; }

        public string Detail { get; }

        public bool IsFallback { get; }

        public bool IsSafeDefault { get; }

        public int? SelectedSlot { get; }

        public float? BehaviorLogProb { get; }

        public float? ValueEstimate { get; }

        internal AiEncodedInputsSnapshot? CapturedInputs { get; }

        public static AiScheduledCheatOutcome ModelSelected(
            AiCheatOption? option,
            int? selectedSlot = null,
            float? behaviorLogProb = null,
            float? valueEstimate = null,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledCheatOutcome(
                AiScheduledDecisionKind.ModelSelected,
                option,
                string.Empty,
                string.Empty,
                false,
                false,
                selectedSlot,
                behaviorLogProb,
                valueEstimate,
                capturedInputs);

        public static AiScheduledCheatOutcome FallbackSkip(
            string reasonCode,
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledCheatOutcome(
                AiScheduledDecisionKind.Fallback,
                null,
                reasonCode,
                detail,
                true,
                false,
                capturedInputs: capturedInputs);

        public static AiScheduledCheatOutcome FallbackSafeDefault(
            AiCheatOption safeOption,
            string reasonCode,
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledCheatOutcome(
                AiScheduledDecisionKind.Fallback,
                safeOption,
                reasonCode,
                detail,
                true,
                true,
                capturedInputs: capturedInputs);

        public static AiScheduledCheatOutcome DeadlineReached(
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledCheatOutcome(
                AiScheduledDecisionKind.AuthoritativeDeadlineReached,
                null,
                "DEADLINE_EXPIRED",
                detail,
                false,
                false,
                capturedInputs: capturedInputs);

        public static AiScheduledCheatOutcome Invalidated(
            string reasonCode,
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null) =>
            new AiScheduledCheatOutcome(
                AiScheduledDecisionKind.Invalidated,
                null,
                reasonCode,
                detail,
                false,
                false,
                capturedInputs: capturedInputs);
    }

    /// <summary>
    /// Bounded asynchronous inference scheduler for <c>Mahjong.LocalHost</c>.
    /// Owns a fixed pool of <see cref="AiInferenceSlot"/>s (<c>&lt;= MaxConcurrentWorkers</c>),
    /// enforces per-window soft budgets on the host monotonic clock, tracks per-seat/per-round
    /// 3-strike circuit breaking, isolates cancellation signaling from backend exit via
    /// <see cref="AiInferenceSlotState.CancelledPendingExit"/>, and discards late/invalidated
    /// outputs with zero table or ledger side effects.
    /// </summary>
    public sealed class AiInferenceScheduler : IDisposable
    {
        private readonly object _gate = new object();
        private readonly IModelInferenceSession _session;
        private readonly ITableClock _clock;
        private readonly AiInferenceSchedulerOptions _options;
        private readonly AiInferenceSlot[] _slots;
        private readonly LinkedList<TaskCompletionSource<bool>> _slotWaiters = new LinkedList<TaskCompletionSource<bool>>();
        private readonly SeatBreakerState[] _breakers = new SeatBreakerState[4];
        private readonly Dictionary<int, InFlightWindow> _inFlightBySeat = new Dictionary<int, InFlightWindow>();
        private readonly HashSet<string> _evaluatedWindows = new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<string> _evaluatedOrder = new Queue<string>();
        private readonly Dictionary<long, TaskCompletionSource<bool>> _activeWorkerTcs =
            new Dictionary<long, TaskCompletionSource<bool>>();

        private long _nextLeaseId;
        private int _peakConcurrentWorkers;
        private bool _disposed;

        // Counters and calibration timings (all protected by _gate).
        private long _totalRequests;
        private long _modelSucceededCount;
        private long _encodingFallbackCount;
        private long _budgetSkippedCount;
        private long _remainingBelowMinimumCount;
        private long _nonPositiveBudgetCount;
        private long _circuitBreakerOpenSkipCount;
        private long _slotUnavailableCount;
        private long _authoritativeDeadlineReachedCount;
        private long _softTimeoutCount;
        private long _backendErrorFallbackCount;
        private long _backendCancelledCount;
        private long _invalidOutputFallbackCount;
        private long _lateResultDiscardedCount;
        private long _invalidatedResultDiscardedCount;
        private long _staleWindowRejectedCount;
        private long _reconciledOriginalRequestCount;
        private long _circuitBreakerTripsCount;
        private long _shutdownTimedOutWorkersCount;

        private double _lastEncodeMs;
        private double _lastInferenceMs;
        private double _lastRevalidateMs;
        private double _lastSubmitMs;
        private double _maxEncodeMs;
        private double _maxRevalidateMs;
        private double _maxSubmitMs;
        private double _lastPreSubmitPersistMs;
        private double _maxPreSubmitPersistMs;
        private double _lastPostSubmitPersistMs;
        private double _maxPostSubmitPersistMs;

        private sealed class SeatBreakerState
        {
            public string RoundId { get; set; } = string.Empty;
            public int ConsecutiveSoftTimeouts { get; set; }
            public bool IsOpen { get; set; }
        }

        private sealed class InFlightWindow
        {
            public InFlightWindow(AiWindowBinding binding, CancellationTokenSource invalidationCts)
            {
                Binding = binding;
                InvalidationCts = invalidationCts;
            }

            public AiWindowBinding Binding { get; }
            public CancellationTokenSource InvalidationCts { get; }
            public string InvalidatedReason { get; set; } = string.Empty;
        }

        public AiInferenceScheduler(
            IModelInferenceSession session,
            ITableClock clock,
            AiInferenceSchedulerOptions? options = null)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _options = (options ?? new AiInferenceSchedulerOptions()).Clone();
            _options.Validate();

            _slots = new AiInferenceSlot[_options.MaxConcurrentWorkers];
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new AiInferenceSlot(i);
            }

            for (int seat = 0; seat < 4; seat++)
            {
                _breakers[seat] = new SeatBreakerState();
            }
        }

        public AiInferenceSchedulerOptions Options => _options;

        public IReadOnlyList<AiInferenceSlot> SlotsForTest => _slots;

        internal int PendingSlotWaiterCountForTest
        {
            get
            {
                lock (_gate)
                {
                    return _slotWaiters.Count;
                }
            }
        }

        internal int ActiveWorkerCountForTest
        {
            get
            {
                lock (_gate)
                {
                    return _activeWorkerTcs.Count;
                }
            }
        }

        public bool IsCircuitOpenForSeat(int seat, string roundId)
        {
            if (seat < 0 || seat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(seat));
            }

            lock (_gate)
            {
                SeatBreakerState breaker = _breakers[seat];
                if (!string.Equals(breaker.RoundId, roundId ?? string.Empty, StringComparison.Ordinal))
                {
                    return false;
                }

                return breaker.IsOpen;
            }
        }

        public AiInferenceMetricsSnapshot GetMetrics()
        {
            lock (_gate)
            {
                int avail = 0;
                int inUse = 0;
                int pendingExit = 0;
                for (int i = 0; i < _slots.Length; i++)
                {
                    switch (_slots[i].State)
                    {
                        case AiInferenceSlotState.Available:
                            avail++;
                            break;
                        case AiInferenceSlotState.InUse:
                            inUse++;
                            break;
                        case AiInferenceSlotState.CancelledPendingExit:
                            pendingExit++;
                            break;
                    }
                }

                return new AiInferenceMetricsSnapshot(
                    _totalRequests,
                    _modelSucceededCount,
                    _encodingFallbackCount,
                    _budgetSkippedCount,
                    _remainingBelowMinimumCount,
                    _nonPositiveBudgetCount,
                    _circuitBreakerOpenSkipCount,
                    _slotUnavailableCount,
                    _authoritativeDeadlineReachedCount,
                    _softTimeoutCount,
                    _backendErrorFallbackCount,
                    _backendCancelledCount,
                    _invalidOutputFallbackCount,
                    _lateResultDiscardedCount,
                    _invalidatedResultDiscardedCount,
                    _staleWindowRejectedCount,
                    _reconciledOriginalRequestCount,
                    _circuitBreakerTripsCount,
                    _shutdownTimedOutWorkersCount,
                    _options.MaxConcurrentWorkers,
                    _peakConcurrentWorkers,
                    avail,
                    inUse,
                    pendingExit,
                    _lastEncodeMs,
                    _lastInferenceMs,
                    _lastRevalidateMs,
                    _lastSubmitMs,
                    _maxEncodeMs,
                    _maxRevalidateMs,
                    _maxSubmitMs,
                    _lastPreSubmitPersistMs,
                    _maxPreSubmitPersistMs,
                    _lastPostSubmitPersistMs,
                    _maxPostSubmitPersistMs);
            }
        }

        public bool TryBeginWindowEvaluation(string windowKey)
        {
            if (string.IsNullOrEmpty(windowKey))
            {
                return false;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }

                if (!_evaluatedWindows.Add(windowKey))
                {
                    return false;
                }

                _evaluatedOrder.Enqueue(windowKey);
                while (_evaluatedOrder.Count > 2048)
                {
                    string oldest = _evaluatedOrder.Dequeue();
                    _evaluatedWindows.Remove(oldest);
                }

                return true;
            }
        }

        public void InvalidateSeat(int seat, string reasonCode = "SEAT_INVALIDATED")
        {
            InFlightWindow? active = null;
            List<WorkerCancelCoordinator> coordinators = new List<WorkerCancelCoordinator>();
            lock (_gate)
            {
                if (_inFlightBySeat.TryGetValue(seat, out active))
                {
                    active.InvalidatedReason = reasonCode;
                    _inFlightBySeat.Remove(seat);
                }

                for (int i = 0; i < _slots.Length; i++)
                {
                    AiInferenceSlot slot = _slots[i];
                    if (slot.ActiveBinding != null &&
                        slot.ActiveBinding.Seat == seat &&
                        slot.ActiveCoordinator != null)
                    {
                        if (slot.State == AiInferenceSlotState.InUse)
                        {
                            slot.State = AiInferenceSlotState.CancelledPendingExit;
                        }

                        coordinators.Add(slot.ActiveCoordinator);
                    }
                }
            }

            if (active != null)
            {
                TryCancelCts(active.InvalidationCts);
            }

            for (int i = 0; i < coordinators.Count; i++)
            {
                coordinators[i].BeginDetachedTermination();
            }
        }

        public bool InvalidateSeatIfStale(
            int seat,
            string? expectedRoundId,
            long? minControlEpoch,
            ulong? minOwnerEpoch,
            long? minRecoveryGeneration,
            ulong? minStateVersion,
            string reasonCode = "SEAT_WINDOW_STALE")
        {
            InFlightWindow? active = null;
            List<WorkerCancelCoordinator> coordinators = new List<WorkerCancelCoordinator>();
            lock (_gate)
            {
                if (_inFlightBySeat.TryGetValue(seat, out InFlightWindow? candidate) &&
                    IsBindingStale(candidate.Binding, expectedRoundId, minControlEpoch, minOwnerEpoch, minRecoveryGeneration, minStateVersion))
                {
                    active = candidate;
                    active.InvalidatedReason = reasonCode;
                    _inFlightBySeat.Remove(seat);
                }

                for (int i = 0; i < _slots.Length; i++)
                {
                    AiInferenceSlot slot = _slots[i];
                    if (slot.ActiveBinding != null &&
                        slot.ActiveBinding.Seat == seat &&
                        slot.ActiveCoordinator != null &&
                        IsBindingStale(slot.ActiveBinding, expectedRoundId, minControlEpoch, minOwnerEpoch, minRecoveryGeneration, minStateVersion))
                    {
                        if (slot.State == AiInferenceSlotState.InUse)
                        {
                            slot.State = AiInferenceSlotState.CancelledPendingExit;
                        }

                        coordinators.Add(slot.ActiveCoordinator);
                    }
                }
            }

            if (active != null)
            {
                TryCancelCts(active.InvalidationCts);
            }

            for (int i = 0; i < coordinators.Count; i++)
            {
                coordinators[i].BeginDetachedTermination();
            }

            return active != null || coordinators.Count > 0;
        }

        public int InvalidateAllIfStale(
            string? expectedRoundId,
            long? minRecoveryGeneration,
            ulong? minStateVersion,
            string reasonCode = "TABLE_STATE_ADVANCED")
        {
            List<InFlightWindow> toCancel = new List<InFlightWindow>();
            List<WorkerCancelCoordinator> coordinators = new List<WorkerCancelCoordinator>();
            lock (_gate)
            {
                List<int> staleSeats = new List<int>();
                foreach (KeyValuePair<int, InFlightWindow> pair in _inFlightBySeat)
                {
                    if (IsBindingStale(pair.Value.Binding, expectedRoundId, null, null, minRecoveryGeneration, minStateVersion))
                    {
                        pair.Value.InvalidatedReason = reasonCode;
                        toCancel.Add(pair.Value);
                        staleSeats.Add(pair.Key);
                    }
                }

                for (int i = 0; i < staleSeats.Count; i++)
                {
                    _inFlightBySeat.Remove(staleSeats[i]);
                }

                for (int i = 0; i < _slots.Length; i++)
                {
                    AiInferenceSlot slot = _slots[i];
                    if (slot.ActiveBinding != null &&
                        slot.ActiveCoordinator != null &&
                        IsBindingStale(slot.ActiveBinding, expectedRoundId, null, null, minRecoveryGeneration, minStateVersion))
                    {
                        if (slot.State == AiInferenceSlotState.InUse)
                        {
                            slot.State = AiInferenceSlotState.CancelledPendingExit;
                        }

                        coordinators.Add(slot.ActiveCoordinator);
                    }
                }
            }

            for (int i = 0; i < toCancel.Count; i++)
            {
                TryCancelCts(toCancel[i].InvalidationCts);
            }

            for (int i = 0; i < coordinators.Count; i++)
            {
                coordinators[i].BeginDetachedTermination();
            }

            return toCancel.Count;
        }

        public void InvalidateAll(string? newRoundId = null, string reasonCode = "ROUND_OR_TABLE_INVALIDATED")
        {
            List<InFlightWindow> toCancel;
            List<WorkerCancelCoordinator> coordinators = new List<WorkerCancelCoordinator>();
            lock (_gate)
            {
                toCancel = new List<InFlightWindow>(_inFlightBySeat.Values);
                foreach (InFlightWindow win in toCancel)
                {
                    win.InvalidatedReason = reasonCode;
                }

                _inFlightBySeat.Clear();

                for (int i = 0; i < _slots.Length; i++)
                {
                    if (_slots[i].ActiveCoordinator != null)
                    {
                        if (_slots[i].State == AiInferenceSlotState.InUse)
                        {
                            _slots[i].State = AiInferenceSlotState.CancelledPendingExit;
                        }

                        coordinators.Add(_slots[i].ActiveCoordinator!);
                    }
                }

                if (!string.IsNullOrEmpty(newRoundId))
                {
                    for (int seat = 0; seat < 4; seat++)
                    {
                        SeatBreakerState breaker = _breakers[seat];
                        if (!string.Equals(breaker.RoundId, newRoundId, StringComparison.Ordinal))
                        {
                            breaker.RoundId = newRoundId!;
                            breaker.ConsecutiveSoftTimeouts = 0;
                            breaker.IsOpen = false;
                        }
                    }
                }
            }

            for (int i = 0; i < toCancel.Count; i++)
            {
                TryCancelCts(toCancel[i].InvalidationCts);
            }

            for (int i = 0; i < coordinators.Count; i++)
            {
                coordinators[i].BeginDetachedTermination();
            }
        }

        private static bool IsBindingStale(
            AiWindowBinding binding,
            string? expectedRoundId,
            long? minControlEpoch,
            ulong? minOwnerEpoch,
            long? minRecoveryGeneration,
            ulong? minStateVersion)
        {
            if (!string.IsNullOrEmpty(expectedRoundId) &&
                !string.Equals(binding.RoundId, expectedRoundId, StringComparison.Ordinal))
            {
                return true;
            }

            if (minRecoveryGeneration.HasValue &&
                binding.RecoveryGeneration < minRecoveryGeneration.Value)
            {
                return true;
            }

            if (minControlEpoch.HasValue &&
                binding.ControlEpoch < minControlEpoch.Value)
            {
                return true;
            }

            if (minOwnerEpoch.HasValue &&
                binding.OwnerEpoch.Value < minOwnerEpoch.Value)
            {
                return true;
            }

            if (minStateVersion.HasValue &&
                binding.StateVersion.Value < minStateVersion.Value)
            {
                return true;
            }

            return false;
        }

        public void RecordRevalidateTiming(double elapsedMs)
        {
            lock (_gate)
            {
                _lastRevalidateMs = elapsedMs;
                if (elapsedMs > _maxRevalidateMs)
                {
                    _maxRevalidateMs = elapsedMs;
                }
            }
        }

        public void RecordSubmitTiming(double elapsedMs)
        {
            lock (_gate)
            {
                _lastSubmitMs = elapsedMs;
                if (elapsedMs > _maxSubmitMs)
                {
                    _maxSubmitMs = elapsedMs;
                }
            }
        }

        public void RecordPreSubmitPersistTiming(double elapsedMs)
        {
            lock (_gate)
            {
                _lastPreSubmitPersistMs = elapsedMs;
                if (elapsedMs > _maxPreSubmitPersistMs)
                {
                    _maxPreSubmitPersistMs = elapsedMs;
                }
            }
        }

        public void RecordPostSubmitPersistTiming(double elapsedMs)
        {
            lock (_gate)
            {
                _lastPostSubmitPersistMs = elapsedMs;
                if (elapsedMs > _maxPostSubmitPersistMs)
                {
                    _maxPostSubmitPersistMs = elapsedMs;
                }
            }
        }

        public void RecordStaleWindowRejected()
        {
            lock (_gate)
            {
                _staleWindowRejectedCount++;
            }
        }

        public void RecordReconciledOriginalRequest()
        {
            lock (_gate)
            {
                _reconciledOriginalRequestCount++;
            }
        }

        public async Task<AiScheduledOrdinaryOutcome> EvaluateOrdinaryAsync(
            TableAiObservationResult captured,
            AiWindowBinding binding,
            CharacterAiProfile profile,
            Func<AiObservation, LegalActionOption> fallbackSelector,
            CancellationToken cancellationToken,
            bool captureEncodedInputs = false)
        {
            if (captured == null) throw new ArgumentNullException(nameof(captured));
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (fallbackSelector == null) throw new ArgumentNullException(nameof(fallbackSelector));

            AiObservation observation = captured.Observation ??
                throw new ArgumentException("Captured observation cannot be null.", nameof(captured));

            long evaluationStartNow = _clock.MonotonicMillis;
            lock (_gate)
            {
                _totalRequests++;
                EnsureRoundBreakerSyncedLocked(binding.Seat, binding.RoundId);
            }

            // Pre-flight checks: authoritative deadline (highest precedence), circuit breaker, <15ms remaining, non-positive soft budget.
            PreFlightOutcome pre = CheckInitialPreFlight(binding, evaluationStartNow);
            if (TryMapOrdinaryPreFlightFailure(pre, observation, fallbackSelector, out AiScheduledOrdinaryOutcome? preOutcome))
            {
                return preOutcome!;
            }

            // Check profile model version before slot acquisition if explicitly pinned.
            if (!IsModelVersionCompatible(profile.ModelVersion, _session.ModelVersion))
            {
                lock (_gate)
                {
                    _encodingFallbackCount++;
                }

                LegalActionOption fb = fallbackSelector(observation);
                return AiScheduledOrdinaryOutcome.Fallback(
                    fb,
                    "MODEL_VERSION_MISMATCH",
                    "Seat profile ModelVersion '" + profile.ModelVersion + "' does not match session '" + _session.ModelVersion + "'.");
            }

            var invalidationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var inFlight = new InFlightWindow(binding, invalidationCts);
            RegisterInFlight(binding.Seat, inFlight);

            AiInferenceSlot? slot = null;
            long leaseId = 0;
            try
            {
                long maxSlotWaitMs = Math.Min(_options.SlotAcquireWaitMs, pre.SoftBudgetMillis);
                long slotTargetMonotonicMs = Math.Min(pre.SoftDeadlineMillis, checked(evaluationStartNow + maxSlotWaitMs));
                (slot, leaseId) = await AcquireSlotAsync(binding, slotTargetMonotonicMs, invalidationCts.Token).ConfigureAwait(false);
                if (slot == null)
                {
                    if (invalidationCts.IsCancellationRequested)
                    {
                        return AiScheduledOrdinaryOutcome.Invalidated(
                            ResolveInvalidatedReason(inFlight),
                            "Window invalidated while waiting for worker slot.");
                    }

                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledOrdinaryOutcome.DeadlineReached("Authoritative deadline reached while waiting for worker slot.");
                    }

                    lock (_gate)
                    {
                        _budgetSkippedCount++;
                        _slotUnavailableCount++;
                    }

                    LegalActionOption fb = fallbackSelector(observation);
                    return AiScheduledOrdinaryOutcome.Fallback(fb, "NO_WORKER_SLOT", "All worker slots were occupied.");
                }

                // Re-check remaining budget after acquiring slot; can ONLY tighten initial soft deadline, never extend.
                PreFlightOutcome postSlot = TightenPostSlotDeadline(binding, pre, _clock.MonotonicMillis);
                if (postSlot.Action != PreFlightAction.Proceed)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                    slot = null;
                    return MapOrdinaryPreFlightFailure(postSlot, observation, fallbackSelector);
                }

                // Encode inside owned slot buffers using M2-02 production encoder.
                long encStart = Stopwatch.GetTimestamp();
                AiFeatureEncodingResult encodeResult = AiFeatureEncoder.EncodeOrdinary(
                    observation,
                    slot.Buffers.AsInputSpans(),
                    captured.EncodingContext,
                    profile.Style,
                    _session.ContractVersion);
                double encodeMs = ElapsedMillis(encStart);
                RecordEncodeTiming(encodeMs);

                if (encodeResult.SkipModelInference)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                    slot = null;
                    lock (_gate)
                    {
                        _encodingFallbackCount++;
                    }

                    LegalActionOption fb = fallbackSelector(observation);
                    return AiScheduledOrdinaryOutcome.Fallback(
                        fb,
                        encodeResult.ReasonCode,
                        "Encoder requested staged ordinary fallback: " + encodeResult.ReasonCode).WithTimings(encodeMs, 0.0, 0.0);
                }

                AiEncodedInputsSnapshot? capturedInputs = captureEncodedInputs
                    ? AiEncodedInputsSnapshot.CloneFrom(slot.Buffers)
                    : null;

                // Run bounded inference outside actor.
                long infCallStart = Stopwatch.GetTimestamp();
                InferenceRunResult run = await ExecuteBoundedInferenceAsync(
                    slot,
                    leaseId,
                    binding,
                    postSlot.SoftDeadlineMillis,
                    postSlot.HasDeadline,
                    inFlight).ConfigureAwait(false);
                double inferenceRunMs = ElapsedMillis(infCallStart);

                // Note: If run.SlotOwnershipTransferredToLateExit == true, slot is now CancelledPendingExit
                // and MUST NOT be released or cleared here!
                if (run.SlotOwnershipTransferredToLateExit)
                {
                    slot = null;
                }

                if (run.Status == RunOutcomeStatus.Invalidated)
                {
                    return AiScheduledOrdinaryOutcome.Invalidated(run.ReasonCode, run.Detail, capturedInputs)
                        .WithTimings(encodeMs, inferenceRunMs, 0.0);
                }

                if (run.Status == RunOutcomeStatus.AuthoritativeDeadline)
                {
                    if (slot != null)
                    {
                        ReleaseSlotImmediate(slot, leaseId);
                        slot = null;
                    }

                    ResetSoftTimeoutStreak(binding.Seat, binding.RoundId);
                    return AiScheduledOrdinaryOutcome.DeadlineReached(run.Detail, capturedInputs)
                        .WithTimings(encodeMs, inferenceRunMs, 0.0);
                }

                if (run.Status == RunOutcomeStatus.SoftTimeout)
                {
                    RecordSoftTimeout(binding.Seat, binding.RoundId);
                    if (slot != null)
                    {
                        ReleaseSlotImmediate(slot, leaseId);
                        slot = null;
                    }

                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledOrdinaryOutcome.DeadlineReached("Authoritative deadline reached at soft timeout.", capturedInputs)
                            .WithTimings(encodeMs, inferenceRunMs, 0.0);
                    }

                    LegalActionOption fb = fallbackSelector(observation);
                    return AiScheduledOrdinaryOutcome.Fallback(fb, "SOFT_TIMEOUT", run.Detail, capturedInputs)
                        .WithTimings(encodeMs, inferenceRunMs, 0.0);
                }

                if (run.Status == RunOutcomeStatus.Error || run.Status == RunOutcomeStatus.Cancelled)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                    slot = null;
                    ResetSoftTimeoutStreak(binding.Seat, binding.RoundId);
                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledOrdinaryOutcome.DeadlineReached("Authoritative deadline reached after backend failure.", capturedInputs)
                            .WithTimings(encodeMs, inferenceRunMs, 0.0);
                    }

                    LegalActionOption fb = fallbackSelector(observation);
                    return AiScheduledOrdinaryOutcome.Fallback(fb, run.ReasonCode, run.Detail, capturedInputs)
                        .WithTimings(encodeMs, inferenceRunMs, 0.0);
                }

                // Decode logits BEFORE releasing slot!
                long decodeStart = Stopwatch.GetTimestamp();
                bool decoded = AiLogitDecoder.TrySelectOrdinaryIndex(
                    slot!.Buffers.OrdinaryLogits,
                    slot.Buffers.LegalActionMask,
                    run.Outcome.SelectedSlot,
                    out int selectedIndex,
                    out string decodeError);

                LegalActionOption? resolved = null;
                if (decoded &&
                    !AiFeatureEncoder.TryResolveOrdinaryCandidate(
                        observation,
                        slot.Buffers.LegalActionMask,
                        selectedIndex,
                        out resolved))
                {
                    decoded = false;
                    decodeError = "ORDINARY_CANDIDATE_RESOLVE_FAILED";
                }

                float? behaviorLogProb = null;
                float? valueEstimate = null;
                if (decoded &&
                    !TryValidatePpoTelemetry(
                        run.Outcome,
                        out behaviorLogProb,
                        out valueEstimate,
                        out string ppoError))
                {
                    decoded = false;
                    decodeError = ppoError;
                }
                double decodeMs = ElapsedMillis(decodeStart);

                ReleaseSlotImmediate(slot, leaseId);
                slot = null;

                // Any non-timeout model completion resets consecutive soft-timeout streak.
                ResetSoftTimeoutStreak(binding.Seat, binding.RoundId);

                if (!decoded || resolved == null)
                {
                    lock (_gate)
                    {
                        _invalidOutputFallbackCount++;
                    }

                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledOrdinaryOutcome.DeadlineReached("Authoritative deadline reached on invalid model output.", capturedInputs)
                            .WithTimings(encodeMs, inferenceRunMs, decodeMs);
                    }

                    LegalActionOption fb = fallbackSelector(observation);
                    return AiScheduledOrdinaryOutcome.Fallback(
                        fb,
                        decodeError,
                        "Model ordinary output failed contract validation: " + decodeError,
                        capturedInputs).WithTimings(encodeMs, inferenceRunMs, decodeMs);
                }

                if (IsPastAuthoritativeDeadline(binding))
                {
                    lock (_gate)
                    {
                        _authoritativeDeadlineReachedCount++;
                        _lateResultDiscardedCount++;
                    }

                    return AiScheduledOrdinaryOutcome.DeadlineReached("Authoritative deadline reached before model submission.", capturedInputs)
                        .WithTimings(encodeMs, inferenceRunMs, decodeMs);
                }

                if (_clock.MonotonicMillis >= postSlot.SoftDeadlineMillis)
                {
                    RecordSoftTimeout(binding.Seat, binding.RoundId);
                    lock (_gate)
                    {
                        _softTimeoutCount++;
                        _lateResultDiscardedCount++;
                    }

                    LegalActionOption fb = fallbackSelector(observation);
                    return AiScheduledOrdinaryOutcome.Fallback(fb, "SOFT_TIMEOUT", "Soft budget elapsed before model result could be delivered.", capturedInputs)
                        .WithTimings(encodeMs, inferenceRunMs, decodeMs);
                }

                lock (_gate)
                {
                    _modelSucceededCount++;
                }

                return AiScheduledOrdinaryOutcome.ModelSelected(
                    resolved,
                    selectedIndex,
                    behaviorLogProb,
                    valueEstimate,
                    capturedInputs).WithTimings(encodeMs, inferenceRunMs, decodeMs);
            }
            finally
            {
                UnregisterInFlight(binding.Seat, inFlight);
                if (slot != null)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                }

                invalidationCts.Dispose();
            }
        }

        public Task<AiScheduledCheatOutcome> EvaluateCheatAsync(
            TableAiCheatOpportunity captured,
            AiWindowBinding binding,
            CharacterAiProfile profile,
            AiCheatPolicy effectivePolicy,
            CancellationToken cancellationToken,
            bool captureEncodedInputs = false)
        {
            if (captured == null) throw new ArgumentNullException(nameof(captured));
            return EvaluateCheatAsync(
                captured.View,
                captured.VisibleContext,
                captured.SpentThisRound,
                captured.EncodingContext,
                binding,
                profile,
                effectivePolicy,
                cancellationToken,
                captureEncodedInputs);
        }

        public async Task<AiScheduledCheatOutcome> EvaluateCheatAsync(
            AiCheatOpportunity view,
            ScoredCheatVisibleContext? visibleContext,
            int spentThisRound,
            AiEncodingTableContext? encodingContext,
            AiWindowBinding binding,
            CharacterAiProfile profile,
            AiCheatPolicy effectivePolicy,
            CancellationToken cancellationToken,
            bool captureEncodedInputs = false)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (effectivePolicy == null) throw new ArgumentNullException(nameof(effectivePolicy));

            AiCheatOption? safeDefaultOption = FindSafeDefaultOption(view.Options);
            long evaluationStartNow = _clock.MonotonicMillis;

            lock (_gate)
            {
                _totalRequests++;
                EnsureRoundBreakerSyncedLocked(binding.Seat, binding.RoundId);
            }

            PreFlightOutcome pre = CheckInitialPreFlight(binding, evaluationStartNow);
            if (TryMapCheatPreFlightFailure(pre, view, safeDefaultOption, out AiScheduledCheatOutcome? preOutcome))
            {
                return preOutcome!;
            }

            if (!IsModelVersionCompatible(profile.ModelVersion, _session.ModelVersion))
            {
                lock (_gate)
                {
                    _encodingFallbackCount++;
                }

                return BuildCheatFallback(
                    view,
                    safeDefaultOption,
                    "MODEL_VERSION_MISMATCH",
                    "Seat profile ModelVersion '" + profile.ModelVersion + "' does not match session '" + _session.ModelVersion + "'.");
            }

            var invalidationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var inFlight = new InFlightWindow(binding, invalidationCts);
            RegisterInFlight(binding.Seat, inFlight);

            AiInferenceSlot? slot = null;
            long leaseId = 0;
            try
            {
                long maxSlotWaitMs = Math.Min(_options.SlotAcquireWaitMs, pre.SoftBudgetMillis);
                long slotTargetMonotonicMs = Math.Min(pre.SoftDeadlineMillis, checked(evaluationStartNow + maxSlotWaitMs));
                (slot, leaseId) = await AcquireSlotAsync(binding, slotTargetMonotonicMs, invalidationCts.Token).ConfigureAwait(false);
                if (slot == null)
                {
                    if (invalidationCts.IsCancellationRequested)
                    {
                        return AiScheduledCheatOutcome.Invalidated(
                            ResolveInvalidatedReason(inFlight),
                            "Cheat window invalidated while waiting for worker slot.");
                    }

                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledCheatOutcome.DeadlineReached("Authoritative deadline reached while waiting for worker slot.");
                    }

                    lock (_gate)
                    {
                        _budgetSkippedCount++;
                        _slotUnavailableCount++;
                    }

                    return BuildCheatFallback(view, safeDefaultOption, "NO_WORKER_SLOT", "All worker slots were occupied.");
                }

                PreFlightOutcome postSlot = TightenPostSlotDeadline(binding, pre, _clock.MonotonicMillis);
                if (postSlot.Action != PreFlightAction.Proceed)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                    slot = null;
                    return MapCheatPreFlightFailure(postSlot, view, safeDefaultOption);
                }

                long encStart = Stopwatch.GetTimestamp();
                AiFeatureEncodingResult encodeResult = AiFeatureEncoder.EncodeCheat(
                    view,
                    visibleContext,
                    spentThisRound,
                    slot.Buffers.AsInputSpans(),
                    encodingContext,
                    effectivePolicy,
                    profile.Style,
                    _session.ContractVersion);
                double encodeMs = ElapsedMillis(encStart);
                RecordEncodeTiming(encodeMs);

                if (encodeResult.SkipModelInference)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                    slot = null;
                    lock (_gate)
                    {
                        _encodingFallbackCount++;
                    }

                    return BuildCheatFallback(
                        view,
                        safeDefaultOption,
                        encodeResult.ReasonCode,
                        "Encoder requested staged cheat fallback: " + encodeResult.ReasonCode);
                }

                AiEncodedInputsSnapshot? capturedInputs = captureEncodedInputs
                    ? AiEncodedInputsSnapshot.CloneFrom(slot.Buffers)
                    : null;

                InferenceRunResult run = await ExecuteBoundedInferenceAsync(
                    slot,
                    leaseId,
                    binding,
                    postSlot.SoftDeadlineMillis,
                    postSlot.HasDeadline,
                    inFlight).ConfigureAwait(false);

                if (run.SlotOwnershipTransferredToLateExit)
                {
                    slot = null;
                }

                if (run.Status == RunOutcomeStatus.Invalidated)
                {
                    return AiScheduledCheatOutcome.Invalidated(run.ReasonCode, run.Detail, capturedInputs);
                }

                if (run.Status == RunOutcomeStatus.AuthoritativeDeadline)
                {
                    if (slot != null)
                    {
                        ReleaseSlotImmediate(slot, leaseId);
                        slot = null;
                    }

                    ResetSoftTimeoutStreak(binding.Seat, binding.RoundId);
                    return AiScheduledCheatOutcome.DeadlineReached(run.Detail, capturedInputs);
                }

                if (run.Status == RunOutcomeStatus.SoftTimeout)
                {
                    RecordSoftTimeout(binding.Seat, binding.RoundId);
                    if (slot != null)
                    {
                        ReleaseSlotImmediate(slot, leaseId);
                        slot = null;
                    }

                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledCheatOutcome.DeadlineReached("Authoritative deadline reached at cheat soft timeout.", capturedInputs);
                    }

                    return BuildCheatFallback(view, safeDefaultOption, "SOFT_TIMEOUT", run.Detail, capturedInputs);
                }

                if (run.Status == RunOutcomeStatus.Error || run.Status == RunOutcomeStatus.Cancelled)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                    slot = null;
                    ResetSoftTimeoutStreak(binding.Seat, binding.RoundId);
                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledCheatOutcome.DeadlineReached("Authoritative deadline reached after cheat backend failure.", capturedInputs);
                    }

                    return BuildCheatFallback(view, safeDefaultOption, run.ReasonCode, run.Detail, capturedInputs);
                }

                bool decoded = AiLogitDecoder.TrySelectCheatSlot(
                    slot!.Buffers.CheatLogits,
                    slot.Buffers.CheatOptionMask,
                    run.Outcome.SelectedSlot,
                    out int selectedSlot,
                    out string decodeError);

                AiCheatOption? chosenOption = null;
                if (decoded &&
                    !AiFeatureEncoder.TryResolveCheatCandidate(
                        view,
                        slot.Buffers.CheatOptionMask,
                        selectedSlot,
                        out chosenOption))
                {
                    decoded = false;
                    decodeError = "CHEAT_CANDIDATE_RESOLVE_FAILED";
                }

                float? behaviorLogProb = null;
                float? valueEstimate = null;
                if (decoded &&
                    !TryValidatePpoTelemetry(
                        run.Outcome,
                        out behaviorLogProb,
                        out valueEstimate,
                        out string ppoError))
                {
                    decoded = false;
                    decodeError = ppoError;
                }

                ReleaseSlotImmediate(slot, leaseId);
                slot = null;
                ResetSoftTimeoutStreak(binding.Seat, binding.RoundId);

                if (!decoded)
                {
                    lock (_gate)
                    {
                        _invalidOutputFallbackCount++;
                    }

                    if (IsPastAuthoritativeDeadline(binding))
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return AiScheduledCheatOutcome.DeadlineReached("Authoritative deadline reached on invalid cheat model output.", capturedInputs);
                    }

                    return BuildCheatFallback(
                        view,
                        safeDefaultOption,
                        decodeError,
                        "Model cheat output failed contract validation: " + decodeError,
                        capturedInputs);
                }

                if (IsPastAuthoritativeDeadline(binding))
                {
                    lock (_gate)
                    {
                        _authoritativeDeadlineReachedCount++;
                        _lateResultDiscardedCount++;
                    }

                    return AiScheduledCheatOutcome.DeadlineReached("Authoritative deadline reached before cheat submission.", capturedInputs);
                }

                if (_clock.MonotonicMillis >= postSlot.SoftDeadlineMillis)
                {
                    RecordSoftTimeout(binding.Seat, binding.RoundId);
                    lock (_gate)
                    {
                        _softTimeoutCount++;
                        _lateResultDiscardedCount++;
                    }

                    return BuildCheatFallback(
                        view,
                        safeDefaultOption,
                        "SOFT_TIMEOUT",
                        "Soft budget elapsed before cheat model result could be delivered.",
                        capturedInputs);
                }

                lock (_gate)
                {
                    _modelSucceededCount++;
                }

                return AiScheduledCheatOutcome.ModelSelected(
                    chosenOption,
                    selectedSlot,
                    behaviorLogProb,
                    valueEstimate,
                    capturedInputs);
            }
            finally
            {
                UnregisterInFlight(binding.Seat, inFlight);
                if (slot != null)
                {
                    ReleaseSlotImmediate(slot, leaseId);
                }

                invalidationCts.Dispose();
            }
        }

        public async Task ShutdownAsync()
        {
            List<InFlightWindow> inFlight;
            List<WorkerCancelCoordinator> coordinators;
            Task[] activeWorkers;

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                PrepareShutdownLocked(out inFlight, out coordinators, out activeWorkers);
            }

            SignalShutdownDetached(inFlight, coordinators);

            if (activeWorkers.Length > 0 && _options.ShutdownWaitTimeoutMs > 0)
            {
                Task allExited = Task.WhenAll(activeWorkers);
                Task timeoutTask = Task.Delay(_options.ShutdownWaitTimeoutMs);
                Task winner = await Task.WhenAny(allExited, timeoutTask).ConfigureAwait(false);
                if (winner != allExited)
                {
                    int stillPending = CountIncompleteTasks(activeWorkers);
                    if (stillPending > 0)
                    {
                        lock (_gate)
                        {
                            _shutdownTimedOutWorkersCount += stillPending;
                        }
                    }
                }
            }
            else if (activeWorkers.Length > 0)
            {
                int stillPending = CountIncompleteTasks(activeWorkers);
                if (stillPending > 0)
                {
                    lock (_gate)
                    {
                        _shutdownTimedOutWorkersCount += stillPending;
                    }
                }
            }
        }

        public void Dispose()
        {
            List<InFlightWindow> inFlight;
            List<WorkerCancelCoordinator> coordinators;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                PrepareShutdownLocked(out inFlight, out coordinators, out _);
            }

            SignalShutdownDetached(inFlight, coordinators);
        }

        private void PrepareShutdownLocked(
            out List<InFlightWindow> inFlight,
            out List<WorkerCancelCoordinator> coordinators,
            out Task[] activeWorkers)
        {
            inFlight = new List<InFlightWindow>(_inFlightBySeat.Values);
            for (int i = 0; i < inFlight.Count; i++)
            {
                inFlight[i].InvalidatedReason = "ROOM_SHUTDOWN";
            }

            _inFlightBySeat.Clear();

            coordinators = new List<WorkerCancelCoordinator>();
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].ActiveCoordinator != null)
                {
                    coordinators.Add(_slots[i].ActiveCoordinator!);
                }
            }

            while (_slotWaiters.First != null)
            {
                LinkedListNode<TaskCompletionSource<bool>> node = _slotWaiters.First;
                _slotWaiters.RemoveFirst();
                node.Value.TrySetResult(false);
            }

            if (_activeWorkerTcs.Count > 0)
            {
                activeWorkers = new Task[_activeWorkerTcs.Count];
                int idx = 0;
                foreach (TaskCompletionSource<bool> tcs in _activeWorkerTcs.Values)
                {
                    activeWorkers[idx++] = tcs.Task;
                }
            }
            else
            {
                activeWorkers = Array.Empty<Task>();
            }
        }

        private static void SignalShutdownDetached(
            List<InFlightWindow> inFlight,
            List<WorkerCancelCoordinator> coordinators)
        {
            for (int i = 0; i < inFlight.Count; i++)
            {
                TryCancelCts(inFlight[i].InvalidationCts);
            }

            for (int i = 0; i < coordinators.Count; i++)
            {
                coordinators[i].BeginDetachedTermination();
            }
        }

        private static int CountIncompleteTasks(Task[] tasks)
        {
            int count = 0;
            for (int i = 0; i < tasks.Length; i++)
            {
                if (!tasks[i].IsCompleted)
                {
                    count++;
                }
            }

            return count;
        }

        private static AiScheduledOrdinaryOutcome MapOrdinaryPreFlightFailure(
            PreFlightOutcome pre,
            AiObservation observation,
            Func<AiObservation, LegalActionOption> fallbackSelector)
        {
            if (pre.Action == PreFlightAction.AuthoritativeDeadline)
            {
                return AiScheduledOrdinaryOutcome.DeadlineReached(pre.Detail);
            }

            if (pre.Action == PreFlightAction.Invalidated)
            {
                return AiScheduledOrdinaryOutcome.Invalidated(pre.ReasonCode, pre.Detail);
            }

            return AiScheduledOrdinaryOutcome.Fallback(fallbackSelector(observation), pre.ReasonCode, pre.Detail);
        }

        private static bool TryMapOrdinaryPreFlightFailure(
            PreFlightOutcome pre,
            AiObservation observation,
            Func<AiObservation, LegalActionOption> fallbackSelector,
            out AiScheduledOrdinaryOutcome? outcome)
        {
            if (pre.Action == PreFlightAction.Proceed)
            {
                outcome = null;
                return false;
            }

            outcome = MapOrdinaryPreFlightFailure(pre, observation, fallbackSelector);
            return true;
        }

        private static AiScheduledCheatOutcome MapCheatPreFlightFailure(
            PreFlightOutcome pre,
            AiCheatOpportunity view,
            AiCheatOption? safeDefaultOption)
        {
            if (pre.Action == PreFlightAction.AuthoritativeDeadline)
            {
                return AiScheduledCheatOutcome.DeadlineReached(pre.Detail);
            }

            if (pre.Action == PreFlightAction.Invalidated)
            {
                return AiScheduledCheatOutcome.Invalidated(pre.ReasonCode, pre.Detail);
            }

            return BuildCheatFallback(view, safeDefaultOption, pre.ReasonCode, pre.Detail);
        }

        private static bool TryMapCheatPreFlightFailure(
            PreFlightOutcome pre,
            AiCheatOpportunity view,
            AiCheatOption? safeDefaultOption,
            out AiScheduledCheatOutcome? outcome)
        {
            if (pre.Action == PreFlightAction.Proceed)
            {
                outcome = null;
                return false;
            }

            outcome = MapCheatPreFlightFailure(pre, view, safeDefaultOption);
            return true;
        }

        private enum PreFlightAction : byte
        {
            Proceed = 0,
            Fallback = 1,
            AuthoritativeDeadline = 2,
            Invalidated = 3
        }

        private readonly struct PreFlightOutcome
        {
            public PreFlightOutcome(
                PreFlightAction action,
                bool hasDeadline,
                long softBudgetMillis,
                long softDeadlineMillis,
                string reasonCode,
                string detail)
            {
                Action = action;
                HasDeadline = hasDeadline;
                SoftBudgetMillis = softBudgetMillis;
                SoftDeadlineMillis = softDeadlineMillis;
                ReasonCode = reasonCode;
                Detail = detail;
            }

            public PreFlightAction Action { get; }
            public bool HasDeadline { get; }
            public long SoftBudgetMillis { get; }
            public long SoftDeadlineMillis { get; }
            public string ReasonCode { get; }
            public string Detail { get; }
        }

        private PreFlightOutcome CheckInitialPreFlight(AiWindowBinding binding, long now)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return new PreFlightOutcome(
                        PreFlightAction.Invalidated,
                        binding.EffectiveDeadlineMillis.HasValue,
                        0L,
                        0L,
                        "SCHEDULER_DISPOSED",
                        "Scheduler is shutting down.");
                }
            }

            // Authoritative deadline takes precedence over circuit breaker and fallback checks.
            if (binding.EffectiveDeadlineMillis.HasValue)
            {
                long remainingMs = binding.EffectiveDeadlineMillis.Value - now;
                if (remainingMs <= 0L)
                {
                    lock (_gate)
                    {
                        _authoritativeDeadlineReachedCount++;
                    }

                    return new PreFlightOutcome(
                        PreFlightAction.AuthoritativeDeadline,
                        true,
                        0L,
                        0L,
                        "DEADLINE_EXPIRED",
                        "Authoritative deadline already reached (remainingMs=" + remainingMs + ").");
                }
            }

            lock (_gate)
            {
                SeatBreakerState breaker = _breakers[binding.Seat];
                if (string.Equals(breaker.RoundId, binding.RoundId, StringComparison.Ordinal) && breaker.IsOpen)
                {
                    _budgetSkippedCount++;
                    _circuitBreakerOpenSkipCount++;
                    return new PreFlightOutcome(
                        PreFlightAction.Fallback,
                        binding.EffectiveDeadlineMillis.HasValue,
                        0L,
                        0L,
                        "CIRCUIT_BREAKER_OPEN",
                        "Per-seat circuit breaker is open for this round after consecutive soft timeouts.");
                }
            }

            return ComputeSoftBudgetOutcome(binding, now, upperSoftDeadlineMillis: null);
        }

        private PreFlightOutcome TightenPostSlotDeadline(AiWindowBinding binding, PreFlightOutcome initial, long now)
        {
            PreFlightOutcome check = CheckInitialPreFlight(binding, now);
            if (check.Action != PreFlightAction.Proceed)
            {
                return check;
            }

            long frozenSoftDeadline = Math.Min(initial.SoftDeadlineMillis, check.SoftDeadlineMillis);
            long remainingFrozenBudget = frozenSoftDeadline - now;
            if (remainingFrozenBudget <= 0L)
            {
                lock (_gate)
                {
                    _budgetSkippedCount++;
                    _nonPositiveBudgetCount++;
                }

                return new PreFlightOutcome(
                    PreFlightAction.Fallback,
                    initial.HasDeadline,
                    0L,
                    frozenSoftDeadline,
                    "NON_POSITIVE_SOFT_BUDGET",
                    "Initial window soft budget already elapsed before inference start.");
            }

            return new PreFlightOutcome(
                PreFlightAction.Proceed,
                initial.HasDeadline,
                remainingFrozenBudget,
                frozenSoftDeadline,
                string.Empty,
                string.Empty);
        }

        private PreFlightOutcome ComputeSoftBudgetOutcome(
            AiWindowBinding binding,
            long now,
            long? upperSoftDeadlineMillis)
        {
            if (!binding.EffectiveDeadlineMillis.HasValue)
            {
                long cap = (long)Math.Floor(_options.MaxSoftBudgetMs);
                if (cap <= 0L)
                {
                    lock (_gate)
                    {
                        _budgetSkippedCount++;
                        _nonPositiveBudgetCount++;
                    }

                    return new PreFlightOutcome(
                        PreFlightAction.Fallback,
                        false,
                        0L,
                        0L,
                        "NON_POSITIVE_SOFT_BUDGET",
                        "Computed soft budget is non-positive.");
                }

                long softDeadline = checked(now + cap);
                if (upperSoftDeadlineMillis.HasValue && upperSoftDeadlineMillis.Value < softDeadline)
                {
                    softDeadline = upperSoftDeadlineMillis.Value;
                }

                long remainingSoft = softDeadline - now;
                if (remainingSoft <= 0L)
                {
                    lock (_gate)
                    {
                        _budgetSkippedCount++;
                        _nonPositiveBudgetCount++;
                    }

                    return new PreFlightOutcome(
                        PreFlightAction.Fallback,
                        hasDeadline: false,
                        softBudgetMillis: 0L,
                        softDeadlineMillis: softDeadline,
                        "NON_POSITIVE_SOFT_BUDGET",
                        "Host soft budget already expired (now=" + now + ", softDeadline=" + softDeadline + ").");
                }

                return new PreFlightOutcome(
                    PreFlightAction.Proceed,
                    hasDeadline: false,
                    softBudgetMillis: remainingSoft,
                    softDeadlineMillis: softDeadline,
                    string.Empty,
                    string.Empty);
            }

            long remainingMs = binding.EffectiveDeadlineMillis.Value - now;
            if (remainingMs <= 0L)
            {
                lock (_gate)
                {
                    _authoritativeDeadlineReachedCount++;
                }

                return new PreFlightOutcome(
                    PreFlightAction.AuthoritativeDeadline,
                    true,
                    0L,
                    0L,
                    "DEADLINE_EXPIRED",
                    "Authoritative deadline already reached (remainingMs=" + remainingMs + ").");
            }

            if (remainingMs < _options.MinRemainingMsForInference)
            {
                lock (_gate)
                {
                    _budgetSkippedCount++;
                    _remainingBelowMinimumCount++;
                }

                return new PreFlightOutcome(
                    PreFlightAction.Fallback,
                    true,
                    0L,
                    0L,
                    "REMAINING_BELOW_MINIMUM",
                    "Remaining deadline " + remainingMs + "ms is below " + _options.MinRemainingMsForInference + "ms.");
            }

            double rawSoftBudget = Math.Min(
                _options.MaxSoftBudgetMs,
                Math.Min(remainingMs * 0.6, remainingMs - _options.SubmitReserveMs));
            long softBudgetMillis = (long)Math.Floor(rawSoftBudget);
            if (rawSoftBudget <= 0.0 || softBudgetMillis <= 0L)
            {
                lock (_gate)
                {
                    _budgetSkippedCount++;
                    _nonPositiveBudgetCount++;
                }

                return new PreFlightOutcome(
                    PreFlightAction.Fallback,
                    true,
                    0L,
                    0L,
                    "NON_POSITIVE_SOFT_BUDGET",
                    "Soft budget " + rawSoftBudget.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                    "ms is non-positive (remainingMs=" + remainingMs + ", submitReserveMs=" + _options.SubmitReserveMs + ").");
            }

            long computedSoftDeadline = checked(now + softBudgetMillis);
            if (upperSoftDeadlineMillis.HasValue && upperSoftDeadlineMillis.Value < computedSoftDeadline)
            {
                computedSoftDeadline = upperSoftDeadlineMillis.Value;
            }

            return new PreFlightOutcome(
                PreFlightAction.Proceed,
                hasDeadline: true,
                softBudgetMillis: Math.Max(0L, computedSoftDeadline - now),
                softDeadlineMillis: computedSoftDeadline,
                string.Empty,
                string.Empty);
        }

        private async Task<(AiInferenceSlot? Slot, long LeaseId)> AcquireSlotAsync(
            AiWindowBinding binding,
            long targetMonotonicMs,
            CancellationToken cancellationToken)
        {
            if (TryAcquireSlotImmediate(binding, out AiInferenceSlot? immediate, out long immediateLease))
            {
                return (immediate, immediateLease);
            }

            if (_clock.MonotonicMillis >= targetMonotonicMs)
            {
                return (null, 0L);
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                TaskCompletionSource<bool> waiter;
                LinkedListNode<TaskCompletionSource<bool>> waiterNode;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return (null, 0L);
                    }

                    if (TryAcquireSlotLocked(binding, out AiInferenceSlot? acquired, out long lease))
                    {
                        return (acquired, lease);
                    }

                    waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiterNode = _slotWaiters.AddLast(waiter);
                }

                try
                {
                    using var waitTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    Task timerTask = WaitUntilMonotonicAsync(targetMonotonicMs, waitTimeoutCts.Token);
                    Task completed = await Task.WhenAny(waiter.Task, timerTask).ConfigureAwait(false);
                    TryCancelCts(waitTimeoutCts);

                    if (completed != waiter.Task)
                    {
                        waiter.TrySetResult(false);
                        return (null, 0L);
                    }

                    if (!waiter.Task.Result)
                    {
                        return (null, 0L);
                    }

                    if (TryAcquireSlotImmediate(binding, out AiInferenceSlot? slotAfterWait, out long leaseAfterWait))
                    {
                        return (slotAfterWait, leaseAfterWait);
                    }

                    if (_clock.MonotonicMillis >= targetMonotonicMs)
                    {
                        return (null, 0L);
                    }
                }
                finally
                {
                    lock (_gate)
                    {
                        if (waiterNode.List == _slotWaiters)
                        {
                            _slotWaiters.Remove(waiterNode);
                        }
                    }

                    waiter.TrySetResult(false);
                }
            }

            return (null, 0L);
        }

        private bool TryAcquireSlotImmediate(AiWindowBinding binding, out AiInferenceSlot? slot, out long leaseId)
        {
            lock (_gate)
            {
                return TryAcquireSlotLocked(binding, out slot, out leaseId);
            }
        }

        private bool TryAcquireSlotLocked(AiWindowBinding binding, out AiInferenceSlot? slot, out long leaseId)
        {
            slot = null;
            leaseId = 0L;
            if (_disposed)
            {
                return false;
            }

            for (int i = 0; i < _slots.Length; i++)
            {
                AiInferenceSlot candidate = _slots[i];
                if (candidate.State == AiInferenceSlotState.Available)
                {
                    candidate.State = AiInferenceSlotState.InUse;
                    candidate.ActiveBinding = binding;
                    candidate.ActiveCancelHandle = null;
                    candidate.LeaseId = ++_nextLeaseId;
                    slot = candidate;
                    leaseId = candidate.LeaseId;

                    int busy = 0;
                    for (int j = 0; j < _slots.Length; j++)
                    {
                        if (_slots[j].State != AiInferenceSlotState.Available)
                        {
                            busy++;
                        }
                    }

                    if (busy > _peakConcurrentWorkers)
                    {
                        _peakConcurrentWorkers = busy;
                    }

                    return true;
                }
            }

            return false;
        }

        internal sealed class WorkerCancelCoordinator
        {
            private readonly object _lock = new object();
            private readonly CancellationTokenSource _callCts;
            private readonly TaskCompletionSource<bool> _cleanupReadyTcs =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private IModelInferenceCancelHandle? _cancelHandle;
            private int _activeReferences = 1; // Held by the worker lifecycle.
            private bool _terminationRequested;
            private bool _ctsCancelDispatched;
            private bool _handleTerminateDispatched;
            private bool _workerExited;
            private bool _disposed;

            public WorkerCancelCoordinator(CancellationTokenSource callCts)
            {
                _callCts = callCts;
            }

            public Task CleanupReadyTask => _cleanupReadyTcs.Task;

            public bool IsTerminationRequested
            {
                get
                {
                    lock (_lock)
                    {
                        return _terminationRequested;
                    }
                }
            }

            public bool AttachHandle(IModelInferenceCancelHandle handle)
            {
                bool immediateDispose = false;
                bool dispatchHandleTerminate = false;
                bool activeBeforeTermination = true;

                lock (_lock)
                {
                    if (_disposed || _workerExited)
                    {
                        immediateDispose = true;
                        activeBeforeTermination = false;
                    }
                    else
                    {
                        _cancelHandle = handle;
                        if (_terminationRequested)
                        {
                            activeBeforeTermination = false;
                            if (!_handleTerminateDispatched)
                            {
                                _handleTerminateDispatched = true;
                                _activeReferences++;
                                dispatchHandleTerminate = true;
                            }
                        }
                    }
                }

                if (immediateDispose)
                {
                    DisposeHandleSafe(handle);
                    return false;
                }

                if (dispatchHandleTerminate)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(
                        static state =>
                        {
                            var tuple = ((WorkerCancelCoordinator Coord, IModelInferenceCancelHandle Handle))state!;
                            tuple.Coord.RunHandleTerminateAndRelease(tuple.Handle);
                        },
                        (this, handle));
                }

                return activeBeforeTermination;
            }

            public void BeginDetachedTermination()
            {
                bool dispatchCts = false;
                IModelInferenceCancelHandle? handleToTerminate = null;

                lock (_lock)
                {
                    if (_disposed || _workerExited)
                    {
                        return;
                    }

                    _terminationRequested = true;
                    if (!_ctsCancelDispatched)
                    {
                        _ctsCancelDispatched = true;
                        _activeReferences++;
                        dispatchCts = true;
                    }

                    if (_cancelHandle != null && !_handleTerminateDispatched)
                    {
                        _handleTerminateDispatched = true;
                        _activeReferences++;
                        handleToTerminate = _cancelHandle;
                    }
                }

                if (dispatchCts)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(
                        static state => ((WorkerCancelCoordinator)state!).RunCtsCancelAndRelease(),
                        this);
                }

                if (handleToTerminate != null)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(
                        static state =>
                        {
                            var tuple = ((WorkerCancelCoordinator Coord, IModelInferenceCancelHandle Handle))state!;
                            tuple.Coord.RunHandleTerminateAndRelease(tuple.Handle);
                        },
                        (this, handleToTerminate));
                }
            }

            public void MarkWorkerExitedAndRelease()
            {
                lock (_lock)
                {
                    if (_workerExited)
                    {
                        return;
                    }

                    _workerExited = true;
                }

                ReleaseReference();
            }

            private void RunCtsCancelAndRelease()
            {
                try
                {
                    bool exited;
                    lock (_lock)
                    {
                        exited = _workerExited;
                    }

                    if (!exited)
                    {
                        try
                        {
                            _callCts.Cancel();
                        }
                        catch
                        {
                        }
                    }
                }
                finally
                {
                    ReleaseReference();
                }
            }

            private void RunHandleTerminateAndRelease(IModelInferenceCancelHandle handle)
            {
                try
                {
                    bool disposed;
                    lock (_lock)
                    {
                        disposed = _disposed;
                    }

                    if (!disposed)
                    {
                        try
                        {
                            handle.RequestTerminate();
                        }
                        catch
                        {
                        }
                    }
                }
                finally
                {
                    ReleaseReference();
                }
            }

            private void ReleaseReference()
            {
                IModelInferenceCancelHandle? handleToDispose = null;
                bool shouldDispose = false;

                lock (_lock)
                {
                    _activeReferences--;
                    if (_activeReferences == 0 && !_disposed)
                    {
                        _disposed = true;
                        handleToDispose = _cancelHandle;
                        shouldDispose = true;
                    }
                }

                if (shouldDispose)
                {
                    DisposeHandleSafe(handleToDispose);
                    try
                    {
                        _callCts.Dispose();
                    }
                    catch
                    {
                    }

                    _cleanupReadyTcs.TrySetResult(true);
                }
            }
        }

        private void ReleaseSlotImmediate(AiInferenceSlot? slot, long leaseId)
        {
            if (slot == null)
            {
                return;
            }

            TaskCompletionSource<bool>? waiterToWake = null;
            TaskCompletionSource<bool>? workerLifecycleTcs = null;
            WorkerCancelCoordinator? pendingCoordinator = null;
            lock (_gate)
            {
                if (slot.LeaseId != leaseId || slot.State != AiInferenceSlotState.InUse)
                {
                    return;
                }

                WorkerCancelCoordinator? coordinator = slot.ActiveCoordinator;
                if (coordinator != null && !coordinator.CleanupReadyTask.IsCompleted)
                {
                    slot.State = AiInferenceSlotState.CancelledPendingExit;
                    pendingCoordinator = coordinator;
                    _activeWorkerTcs.TryGetValue(leaseId, out workerLifecycleTcs);
                }
                else
                {
                    waiterToWake = ClearAndReleaseSlotLocked(slot, leaseId, out workerLifecycleTcs);
                }
            }

            if (pendingCoordinator != null)
            {
                _ = ObserveCoordinatorCleanupAndReleaseSlotAsync(
                    slot,
                    leaseId,
                    pendingCoordinator,
                    workerLifecycleTcs);
                return;
            }

            workerLifecycleTcs?.TrySetResult(true);
            waiterToWake?.TrySetResult(true);
        }

        private async Task ObserveCoordinatorCleanupAndReleaseSlotAsync(
            AiInferenceSlot slot,
            long leaseId,
            WorkerCancelCoordinator coordinator,
            TaskCompletionSource<bool>? workerLifecycleTcs)
        {
            try
            {
                await coordinator.CleanupReadyTask.ConfigureAwait(false);
            }
            catch
            {
            }

            TaskCompletionSource<bool>? waiterToWake = null;
            lock (_gate)
            {
                if (slot.LeaseId == leaseId)
                {
                    waiterToWake = ClearAndReleaseSlotLocked(slot, leaseId, out TaskCompletionSource<bool>? trackedTcs);
                    workerLifecycleTcs ??= trackedTcs;
                }
            }

            workerLifecycleTcs?.TrySetResult(true);
            waiterToWake?.TrySetResult(true);
        }

        private TaskCompletionSource<bool>? ClearAndReleaseSlotLocked(
            AiInferenceSlot slot,
            long leaseId,
            out TaskCompletionSource<bool>? workerLifecycleTcs)
        {
            slot.ActiveCoordinator = null;
            slot.ActiveCancelHandle = null;
            slot.ActiveBinding = null;
            slot.Buffers.ClearInputs();
            slot.Buffers.ClearOutputs();
            slot.State = AiInferenceSlotState.Available;
            if (_activeWorkerTcs.TryGetValue(leaseId, out workerLifecycleTcs))
            {
                _activeWorkerTcs.Remove(leaseId);
            }

            return DequeueLiveWaiterLocked();
        }

        private TaskCompletionSource<bool>? DequeueLiveWaiterLocked()
        {
            while (_slotWaiters.First != null)
            {
                LinkedListNode<TaskCompletionSource<bool>> node = _slotWaiters.First;
                _slotWaiters.RemoveFirst();
                if (!node.Value.Task.IsCompleted)
                {
                    return node.Value;
                }
            }

            return null;
        }

        private enum RunOutcomeStatus : byte
        {
            Succeeded = 0,
            SoftTimeout = 1,
            Cancelled = 2,
            Error = 3,
            Invalidated = 4,
            AuthoritativeDeadline = 5
        }

        private readonly struct InferenceRunResult
        {
            public InferenceRunResult(
                RunOutcomeStatus status,
                ModelInferenceOutcome outcome,
                string reasonCode,
                string detail,
                bool slotOwnershipTransferredToLateExit)
            {
                Status = status;
                Outcome = outcome;
                ReasonCode = reasonCode;
                Detail = detail;
                SlotOwnershipTransferredToLateExit = slotOwnershipTransferredToLateExit;
            }

            public RunOutcomeStatus Status { get; }
            public ModelInferenceOutcome Outcome { get; }
            public string ReasonCode { get; }
            public string Detail { get; }
            public bool SlotOwnershipTransferredToLateExit { get; }
        }

        private async Task<InferenceRunResult> ExecuteBoundedInferenceAsync(
            AiInferenceSlot slot,
            long leaseId,
            AiWindowBinding binding,
            long softDeadlineMillis,
            bool hasDeadline,
            InFlightWindow inFlight)
        {
            var callCts = new CancellationTokenSource();
            var coordinator = new WorkerCancelCoordinator(callCts);
            var workerLifecycleTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_gate)
            {
                if (_disposed ||
                    slot.LeaseId != leaseId ||
                    slot.State != AiInferenceSlotState.InUse ||
                    inFlight.InvalidationCts.IsCancellationRequested)
                {
                    try
                    {
                        callCts.Dispose();
                    }
                    catch
                    {
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.Invalidated,
                        ModelInferenceOutcome.Cancelled("WINDOW_INVALIDATED"),
                        ResolveInvalidatedReason(inFlight),
                        "Slot or window invalidated before inference launch.",
                        slotOwnershipTransferredToLateExit: false);
                }

                long launchNow = _clock.MonotonicMillis;
                if (hasDeadline &&
                    binding.EffectiveDeadlineMillis.HasValue &&
                    launchNow >= binding.EffectiveDeadlineMillis.Value)
                {
                    try
                    {
                        callCts.Dispose();
                    }
                    catch
                    {
                    }

                    _authoritativeDeadlineReachedCount++;
                    return new InferenceRunResult(
                        RunOutcomeStatus.AuthoritativeDeadline,
                        ModelInferenceOutcome.Cancelled("DEADLINE_EXPIRED"),
                        "DEADLINE_EXPIRED",
                        "Authoritative deadline reached before worker launch.",
                        slotOwnershipTransferredToLateExit: false);
                }

                if (launchNow >= softDeadlineMillis)
                {
                    try
                    {
                        callCts.Dispose();
                    }
                    catch
                    {
                    }

                    _softTimeoutCount++;
                    return new InferenceRunResult(
                        RunOutcomeStatus.SoftTimeout,
                        ModelInferenceOutcome.Cancelled("SOFT_TIMEOUT"),
                        "SOFT_TIMEOUT",
                        "Soft budget expired before worker launch.",
                        slotOwnershipTransferredToLateExit: false);
                }

                slot.ActiveCancelHandle = null;
                slot.ActiveCoordinator = coordinator;
                _activeWorkerTcs[leaseId] = workerLifecycleTcs;
            }

            long infStart = Stopwatch.GetTimestamp();
            Task<ModelInferenceOutcome> inferenceTask;
            try
            {
                inferenceTask = Task.Run(() => InvokeBackendWorkerAsync(
                    slot,
                    leaseId,
                    binding,
                    softDeadlineMillis,
                    hasDeadline,
                    callCts,
                    coordinator,
                    inFlight));
            }
            catch (Exception exception)
            {
                coordinator.MarkWorkerExitedAndRelease();
                lock (_gate)
                {
                    if (slot.LeaseId == leaseId)
                    {
                        slot.ActiveCancelHandle = null;
                        slot.ActiveCoordinator = null;
                    }

                    _activeWorkerTcs.Remove(leaseId);
                    _backendErrorFallbackCount++;
                }

                workerLifecycleTcs.TrySetResult(true);
                return new InferenceRunResult(
                    RunOutcomeStatus.Error,
                    ModelInferenceOutcome.Failed("INFERENCE_DISPATCH_FAILED"),
                    "INFERENCE_DISPATCH_FAILED",
                    exception.GetType().Name + ": " + exception.Message,
                    slotOwnershipTransferredToLateExit: false);
            }

            using var timerCts = CancellationTokenSource.CreateLinkedTokenSource(inFlight.InvalidationCts.Token);
            Task softBudgetTask = WaitUntilMonotonicAsync(softDeadlineMillis, timerCts.Token);
            Task invalidationTask = WaitForCancellationAsync(inFlight.InvalidationCts.Token);

            Task completed = await Task.WhenAny(inferenceTask, softBudgetTask, invalidationTask).ConfigureAwait(false);
            long finishNow = _clock.MonotonicMillis;
            double elapsedMs = ElapsedMillis(infStart);
            RecordInferenceTiming(elapsedMs);
            TryCancelCts(timerCts);

            if (completed == inferenceTask && !inFlight.InvalidationCts.IsCancellationRequested)
            {
                if (inferenceTask.IsCanceled)
                {
                    lock (_gate)
                    {
                        _backendCancelledCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.Cancelled,
                        ModelInferenceOutcome.Cancelled(),
                        "INFERENCE_CANCELLED",
                        "Model inference task was cancelled.",
                        slotOwnershipTransferredToLateExit: false);
                }

                if (inferenceTask.IsFaulted)
                {
                    Exception ex = inferenceTask.Exception?.GetBaseException() ?? new Exception("Unknown inference fault.");
                    if (ex is OperationCanceledException)
                    {
                        lock (_gate)
                        {
                            _backendCancelledCount++;
                        }

                        return new InferenceRunResult(
                            RunOutcomeStatus.Cancelled,
                            ModelInferenceOutcome.Cancelled(),
                            "INFERENCE_CANCELLED",
                            ex.Message,
                            slotOwnershipTransferredToLateExit: false);
                    }

                    lock (_gate)
                    {
                        _backendErrorFallbackCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.Error,
                        ModelInferenceOutcome.Failed("INFERENCE_EXCEPTION"),
                        "INFERENCE_EXCEPTION",
                        ex.GetType().Name + ": " + ex.Message,
                        slotOwnershipTransferredToLateExit: false);
                }

                ModelInferenceOutcome outcome = inferenceTask.Result;
                if (outcome.Status == ModelInferenceStatus.Cancelled &&
                    string.Equals(outcome.ReasonCode, "SOFT_TIMEOUT_PRE_START", StringComparison.Ordinal))
                {
                    if (hasDeadline &&
                        binding.EffectiveDeadlineMillis.HasValue &&
                        finishNow >= binding.EffectiveDeadlineMillis.Value)
                    {
                        lock (_gate)
                        {
                            _authoritativeDeadlineReachedCount++;
                        }

                        return new InferenceRunResult(
                            RunOutcomeStatus.AuthoritativeDeadline,
                            outcome,
                            "DEADLINE_EXPIRED",
                            "Authoritative deadline reached before backend RunAsync started.",
                            slotOwnershipTransferredToLateExit: false);
                    }

                    lock (_gate)
                    {
                        _softTimeoutCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.SoftTimeout,
                        outcome,
                        "SOFT_TIMEOUT",
                        "Soft budget expired during handle initialization before RunAsync started.",
                        slotOwnershipTransferredToLateExit: false);
                }

                if (outcome.Status == ModelInferenceStatus.Cancelled)
                {
                    lock (_gate)
                    {
                        _backendCancelledCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.Cancelled,
                        outcome,
                        outcome.ReasonCode,
                        "Backend returned Cancelled.",
                        slotOwnershipTransferredToLateExit: false);
                }

                if (outcome.Status == ModelInferenceStatus.Failed)
                {
                    lock (_gate)
                    {
                        _backendErrorFallbackCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.Error,
                        outcome,
                        outcome.ReasonCode,
                        "Backend returned Failed: " + outcome.ReasonCode,
                        slotOwnershipTransferredToLateExit: false);
                }

                // Authoritative deadline wins over model success and over soft-timeout fallback.
                if (hasDeadline && finishNow >= binding.EffectiveDeadlineMillis!.Value)
                {
                    lock (_gate)
                    {
                        _authoritativeDeadlineReachedCount++;
                        _lateResultDiscardedCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.AuthoritativeDeadline,
                        outcome,
                        "DEADLINE_EXPIRED",
                        "Authoritative deadline reached as inference finished.",
                        slotOwnershipTransferredToLateExit: false);
                }

                // Enforce the frozen window monotonic soft deadline regardless of timer task wakeup order.
                if (finishNow >= softDeadlineMillis)
                {
                    lock (_gate)
                    {
                        _softTimeoutCount++;
                        _lateResultDiscardedCount++;
                    }

                    return new InferenceRunResult(
                        RunOutcomeStatus.SoftTimeout,
                        outcome,
                        "SOFT_TIMEOUT",
                        "Soft budget expired before inference completion (finishNow=" + finishNow + ", softDeadline=" + softDeadlineMillis + ").",
                        slotOwnershipTransferredToLateExit: false);
                }

                return new InferenceRunResult(
                    RunOutcomeStatus.Succeeded,
                    outcome,
                    string.Empty,
                    string.Empty,
                    slotOwnershipTransferredToLateExit: false);
            }

            // Soft timeout OR invalidation won the race while inferenceTask may still be running!
            // CRITICAL: Transition slot to CancelledPendingExit, DO NOT clear or reuse buffers,
            // DO NOT dispose cancelHandle yet. Signal termination asynchronously and wait on worker exit + cleanup!
            bool isInvalidation = inFlight.InvalidationCts.IsCancellationRequested || completed == invalidationTask;
            TransitionToCancelledPendingExitAndObserveExit(
                slot,
                leaseId,
                coordinator,
                workerLifecycleTcs,
                inferenceTask,
                isInvalidation);

            if (isInvalidation)
            {
                return new InferenceRunResult(
                    RunOutcomeStatus.Invalidated,
                    ModelInferenceOutcome.Cancelled("WINDOW_INVALIDATED"),
                    ResolveInvalidatedReason(inFlight),
                    "In-flight inference invalidated before completion.",
                    slotOwnershipTransferredToLateExit: true);
            }

            if (hasDeadline && finishNow >= binding.EffectiveDeadlineMillis!.Value)
            {
                lock (_gate)
                {
                    _authoritativeDeadlineReachedCount++;
                }

                return new InferenceRunResult(
                    RunOutcomeStatus.AuthoritativeDeadline,
                    ModelInferenceOutcome.Cancelled("DEADLINE_EXPIRED"),
                    "DEADLINE_EXPIRED",
                    "Authoritative deadline reached before inference exit.",
                    slotOwnershipTransferredToLateExit: true);
            }

            lock (_gate)
            {
                _softTimeoutCount++;
            }

            return new InferenceRunResult(
                RunOutcomeStatus.SoftTimeout,
                ModelInferenceOutcome.Cancelled("SOFT_TIMEOUT"),
                "SOFT_TIMEOUT",
                "Soft budget expired (" + elapsedMs.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "ms).",
                slotOwnershipTransferredToLateExit: true);
        }

        private async Task<ModelInferenceOutcome> InvokeBackendWorkerAsync(
            AiInferenceSlot slot,
            long leaseId,
            AiWindowBinding binding,
            long softDeadlineMillis,
            bool hasDeadline,
            CancellationTokenSource callCts,
            WorkerCancelCoordinator coordinator,
            InFlightWindow inFlight)
        {
            try
            {
                bool skipCall;
                lock (_gate)
                {
                    skipCall = _disposed || slot.LeaseId != leaseId || slot.State != AiInferenceSlotState.InUse;
                }

                if (skipCall ||
                    coordinator.IsTerminationRequested ||
                    inFlight.InvalidationCts.IsCancellationRequested ||
                    IsPastAuthoritativeDeadline(binding))
                {
                    return ModelInferenceOutcome.Cancelled("WINDOW_INVALIDATED_PRE_START");
                }

                if (_clock.MonotonicMillis >= softDeadlineMillis)
                {
                    return ModelInferenceOutcome.Cancelled("SOFT_TIMEOUT_PRE_START");
                }

                IModelInferenceCancelHandle createdHandle;
                try
                {
                    createdHandle = _session.CreateCancelHandle() ?? new ManagedModelInferenceCancelHandle();
                }
                catch
                {
                    if (coordinator.IsTerminationRequested || inFlight.InvalidationCts.IsCancellationRequested)
                    {
                        return ModelInferenceOutcome.Cancelled("WINDOW_INVALIDATED_HANDLE_CREATE");
                    }

                    if (_clock.MonotonicMillis >= softDeadlineMillis)
                    {
                        return ModelInferenceOutcome.Cancelled("SOFT_TIMEOUT_PRE_START");
                    }

                    return ModelInferenceOutcome.Failed("CANCEL_HANDLE_CREATE_FAILED");
                }

                bool stillActive = coordinator.AttachHandle(createdHandle);
                lock (_gate)
                {
                    if (!_disposed && slot.LeaseId == leaseId)
                    {
                        slot.ActiveCancelHandle = createdHandle;
                    }

                    skipCall = _disposed || slot.LeaseId != leaseId || slot.State != AiInferenceSlotState.InUse;
                }

                if (!stillActive ||
                    skipCall ||
                    coordinator.IsTerminationRequested ||
                    inFlight.InvalidationCts.IsCancellationRequested ||
                    IsPastAuthoritativeDeadline(binding))
                {
                    return ModelInferenceOutcome.Cancelled("WINDOW_INVALIDATED_PRE_START");
                }

                if (_clock.MonotonicMillis >= softDeadlineMillis)
                {
                    return ModelInferenceOutcome.Cancelled("SOFT_TIMEOUT_PRE_START");
                }

                return await _session.RunAsync(slot.Buffers, createdHandle, callCts.Token).ConfigureAwait(false);
            }
            finally
            {
                coordinator.MarkWorkerExitedAndRelease();
            }
        }

        private void TransitionToCancelledPendingExitAndObserveExit(
            AiInferenceSlot slot,
            long leaseId,
            WorkerCancelCoordinator coordinator,
            TaskCompletionSource<bool> workerLifecycleTcs,
            Task<ModelInferenceOutcome> inferenceTask,
            bool isInvalidation)
        {
            lock (_gate)
            {
                if (slot.LeaseId == leaseId && slot.State == AiInferenceSlotState.InUse)
                {
                    slot.State = AiInferenceSlotState.CancelledPendingExit;
                }
            }

            coordinator.BeginDetachedTermination();
            _ = ObserveCancelledPendingExitAsync(
                slot,
                leaseId,
                coordinator,
                workerLifecycleTcs,
                inferenceTask,
                isInvalidation);
        }

        private async Task ObserveCancelledPendingExitAsync(
            AiInferenceSlot slot,
            long leaseId,
            WorkerCancelCoordinator coordinator,
            TaskCompletionSource<bool> workerLifecycleTcs,
            Task<ModelInferenceOutcome> inferenceTask,
            bool isInvalidation)
        {
            try
            {
                await inferenceTask.ConfigureAwait(false);
            }
            catch
            {
                // Observe any exception/cancellation cleanly so there is never an UnobservedTaskException.
            }

            try
            {
                await coordinator.CleanupReadyTask.ConfigureAwait(false);
            }
            catch
            {
            }

            // Only AFTER both the underlying backend call has exited AND termination handoff/dispose completed:
            // clear buffers, transition CancelledPendingExit -> Available, complete worker tracking, wake waiters.
            TaskCompletionSource<bool>? waiterToWake = null;
            lock (_gate)
            {
                if (isInvalidation)
                {
                    _invalidatedResultDiscardedCount++;
                }
                else
                {
                    _lateResultDiscardedCount++;
                }

                if (slot.LeaseId == leaseId)
                {
                    waiterToWake = ClearAndReleaseSlotLocked(slot, leaseId, out TaskCompletionSource<bool>? trackedTcs);
                    workerLifecycleTcs = trackedTcs ?? workerLifecycleTcs;
                }
                else if (_activeWorkerTcs.Remove(leaseId, out TaskCompletionSource<bool>? removed))
                {
                    workerLifecycleTcs = removed;
                }
            }

            workerLifecycleTcs.TrySetResult(true);
            waiterToWake?.TrySetResult(true);
        }

        private async Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
        {
            if (_clock.MonotonicMillis >= targetMonotonicMillis)
            {
                return;
            }

            if (_clock is IMonotonicClockWaiter waiter)
            {
                await waiter.WaitUntilMonotonicAsync(targetMonotonicMillis, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (_clock is SystemTableClock)
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    long remaining = targetMonotonicMillis - _clock.MonotonicMillis;
                    if (remaining <= 0L)
                    {
                        return;
                    }

                    int delay = (int)Math.Min(int.MaxValue, remaining);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                if (_clock.MonotonicMillis >= targetMonotonicMillis)
                {
                    return;
                }

                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        private static Task WaitForCancellationAsync(CancellationToken token)
        {
            if (token.IsCancellationRequested)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration reg = token.Register(() => tcs.TrySetResult(true));
            return AwaitAndDisposeRegAsync(tcs.Task, reg);
        }

        private static async Task AwaitAndDisposeRegAsync(Task task, CancellationTokenRegistration reg)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            finally
            {
                reg.Dispose();
            }
        }

        private void RegisterInFlight(int seat, InFlightWindow window)
        {
            InFlightWindow? previous = null;
            lock (_gate)
            {
                if (_inFlightBySeat.TryGetValue(seat, out previous))
                {
                    previous.InvalidatedReason = "SUPERSEDED_BY_NEW_WINDOW";
                }

                _inFlightBySeat[seat] = window;
            }

            if (previous != null)
            {
                TryCancelCts(previous.InvalidationCts);
            }
        }

        private void UnregisterInFlight(int seat, InFlightWindow window)
        {
            lock (_gate)
            {
                if (_inFlightBySeat.TryGetValue(seat, out InFlightWindow? current) && ReferenceEquals(current, window))
                {
                    _inFlightBySeat.Remove(seat);
                }
            }
        }

        private void EnsureRoundBreakerSyncedLocked(int seat, string roundId)
        {
            SeatBreakerState breaker = _breakers[seat];
            if (!string.Equals(breaker.RoundId, roundId, StringComparison.Ordinal))
            {
                breaker.RoundId = roundId;
                breaker.ConsecutiveSoftTimeouts = 0;
                breaker.IsOpen = false;
            }
        }

        private void RecordSoftTimeout(int seat, string roundId)
        {
            lock (_gate)
            {
                SeatBreakerState breaker = _breakers[seat];
                EnsureRoundBreakerSyncedLocked(seat, roundId);
                breaker.ConsecutiveSoftTimeouts++;
                if (!breaker.IsOpen && breaker.ConsecutiveSoftTimeouts >= _options.ConsecutiveSoftTimeoutsToBreak)
                {
                    breaker.IsOpen = true;
                    _circuitBreakerTripsCount++;
                }
            }
        }

        private void ResetSoftTimeoutStreak(int seat, string roundId)
        {
            lock (_gate)
            {
                SeatBreakerState breaker = _breakers[seat];
                EnsureRoundBreakerSyncedLocked(seat, roundId);
                if (!breaker.IsOpen)
                {
                    breaker.ConsecutiveSoftTimeouts = 0;
                }
            }
        }

        private bool IsPastAuthoritativeDeadline(AiWindowBinding binding)
        {
            return binding.EffectiveDeadlineMillis.HasValue &&
                   _clock.MonotonicMillis >= binding.EffectiveDeadlineMillis.Value;
        }

        private static bool IsModelVersionCompatible(string? profileModelVersion, string sessionModelVersion)
        {
            if (string.IsNullOrWhiteSpace(profileModelVersion))
            {
                return true;
            }

            return string.Equals(profileModelVersion, sessionModelVersion, StringComparison.Ordinal);
        }

        private static AiCheatOption? FindSafeDefaultOption(IReadOnlyList<AiCheatOption> options)
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i].IsSafeDefault)
                {
                    return options[i];
                }
            }

            return null;
        }

        private static bool TryValidatePpoTelemetry(
            ModelInferenceOutcome outcome,
            out float? behaviorLogProb,
            out float? valueEstimate,
            out string error)
        {
            behaviorLogProb = null;
            valueEstimate = null;
            error = string.Empty;

            if (outcome.BehaviorLogProb.HasValue)
            {
                float lp = outcome.BehaviorLogProb.Value;
                if (float.IsNaN(lp) || float.IsInfinity(lp) || lp > 1e-5f)
                {
                    error = "INVALID_PPO_SAMPLING_OUTPUT";
                    return false;
                }

                behaviorLogProb = lp > 0.0f ? 0.0f : lp;
            }

            if (outcome.ValueEstimate.HasValue)
            {
                float val = outcome.ValueEstimate.Value;
                if (float.IsNaN(val) || float.IsInfinity(val))
                {
                    error = "INVALID_PPO_SAMPLING_OUTPUT";
                    return false;
                }

                valueEstimate = val;
            }

            return true;
        }

        private static AiScheduledCheatOutcome BuildCheatFallback(
            AiCheatOpportunity view,
            AiCheatOption? safeDefaultOption,
            string reasonCode,
            string detail,
            AiEncodedInputsSnapshot? capturedInputs = null)
        {
            if (view.IsOfferChoice && safeDefaultOption != null)
            {
                return AiScheduledCheatOutcome.FallbackSafeDefault(safeDefaultOption, reasonCode, detail, capturedInputs);
            }

            return AiScheduledCheatOutcome.FallbackSkip(reasonCode, detail, capturedInputs);
        }

        private static string ResolveInvalidatedReason(InFlightWindow window) =>
            string.IsNullOrEmpty(window.InvalidatedReason) ? "WINDOW_INVALIDATED" : window.InvalidatedReason;

        private void RecordEncodeTiming(double ms)
        {
            lock (_gate)
            {
                _lastEncodeMs = ms;
                if (ms > _maxEncodeMs)
                {
                    _maxEncodeMs = ms;
                }
            }
        }

        private void RecordInferenceTiming(double ms)
        {
            lock (_gate)
            {
                _lastInferenceMs = ms;
            }
        }

        private static double ElapsedMillis(long startTimestamp) =>
            (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

        private static void TryCancelCts(CancellationTokenSource cts)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static void DisposeHandleSafe(IModelInferenceCancelHandle? handle)
        {
            if (handle == null)
            {
                return;
            }

            try
            {
                handle.Dispose();
            }
            catch
            {
            }
        }
    }
}
