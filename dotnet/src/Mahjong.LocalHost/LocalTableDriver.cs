using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Rules;
using Mahjong.TableRuntime;
using Mahjong.Ai;

namespace Mahjong.LocalHost
{
    /// <summary>
    /// Local AI/deadline driver. All reasoning happens outside the actor over the immutable
    /// per-seat observation; only a completed decision is admitted back for re-validation.
    /// Draws are direct authoritative commands because a draw has no choice.
    /// </summary>
    internal sealed class LocalTableDriver
    {
        private readonly TableActor _actor;
        private readonly LocalTableHostOptions _options;
        private readonly LocalTableStore _store;
        private readonly RequestScopeId[] _scopes;
        private readonly Func<bool> _isActive;
        private readonly bool[] _temporaryFuriten;
        private readonly bool[] _riichiFuriten;
        private readonly Func<int, bool>? _canOpenHumanDecision;
        private readonly SeatAiBinding[] _seatBindings = new SeatAiBinding[4];
        private readonly SeatAiBinding[] _takeoverBindings = new SeatAiBinding[4];
        private readonly bool[] _fallbackLogged = new bool[4];
        private readonly bool[] _takeoverFallbackLogged = new bool[4];
        private readonly ILocalAiDecisionObserver? _aiObserver;
        private readonly ILocalAiTimingObserver? _timingObserver;
        private readonly ILocalAiDatasetObserver? _datasetObserver;
        private readonly bool[] _datasetAuthorizedSeats = new bool[4];
        private readonly AiEncodedBuffers? _datasetEncodeBuffers;
        private readonly string? _datasetModelVersion;
        private readonly ITableClock _clock;
        private readonly AiInferenceScheduler? _scheduler;
        private readonly Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding> _pendingBySeat =
            new Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding>();
        private readonly Dictionary<(int Seat, AiEncodingWindowKind Kind), FrozenAiSubmission> _frozenRetryBySeat =
            new Dictionary<(int Seat, AiEncodingWindowKind Kind), FrozenAiSubmission>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly long[] _controlEpochs = new long[4];
        private bool _controlEpochsInitialized;
        private string _lastRoundId = string.Empty;
        private long _lastRecoveryGeneration;
        private readonly bool[] _aiSeats = new bool[4];
        private readonly bool[] _takeoverSeats = new bool[4];
        private readonly string[] _lastDecisionKeys = new string[4];
        private readonly string[] _lastCheatSkipKeys = new string[4];
        private readonly object _iterationGateForTest = new object();
        private TaskCompletionSource<long> _iterationCompletedForTest = NewIterationSignal();
        private long _completedIterationsForTest;
        private long _requestCounter;
        private Task? _task;
        private string _lastLoopErrorForTest = string.Empty;
        private int _lastSeatForTest = -1;
        private string _lastPhaseForTest = string.Empty;
        private int _lastCandidateCountForTest = -1;
        private bool _lastAiForTest;
        private string _lastOpenResultForTest = string.Empty;

        /// <summary>Test-only gate after an AI decision is chosen and before it is submitted.</summary>
        internal Func<int, Mahjong.Ai.AiObservation, Task>? BeforeAiSubmitForTest { get; set; }

        /// <summary>Test-only gate after an AI cheat window is captured and before strategy scoring/submission runs.</summary>
        internal Func<int, TableAiCheatOpportunity, CancellationToken, Task>? BeforeAiCheatScoreOrSubmitForTest { get; set; }

        /// <summary>Test-only gate after pre-submit sidecar/revalidation and immediately before frozen actor submission.</summary>
        internal Func<AiWindowBinding, Task>? BeforeFrozenSubmitForTest { get; set; }

        /// <summary>Opt-in evidence hook for a real AI choice, before its normal authority submission.</summary>
        internal Action<int, Mahjong.Ai.AiObservation, LegalActionOption>? AiDecisionChosenForTest { get; set; }

        /// <summary>Test-only callback with the authoritative result of a captured AI submission.</summary>
        internal Action<int, Mahjong.Ai.AiObservation, TableOperationResult>? AiSubmitCompletedForTest { get; set; }

        /// <summary>Test-only callback with the authoritative result of a captured AI cheat submission.</summary>
        internal Action<int, AiCheatOpportunity, TableOperationResult>? AiCheatSubmitCompletedForTest { get; set; }

        /// <summary>Test-only wall-clock duration (ms) of the latest scheduler EvaluateOrdinaryAsync / EvaluateCheatAsync call.</summary>
        internal double LastEvalWallMsForTest { get; private set; }

        /// <summary>Test-only strategy override for driving exact legal candidate choices through LocalTableDriver.</summary>
        internal IAiStrategy? StrategyForTest { get; set; }

        /// <summary>Test-only accessor for the host-issued request scope bound to a seat.</summary>
        internal RequestScopeId ScopeForSeatForTest(int seat) => _scopes[seat];

        /// <summary>Test-only accessor for the bounded asynchronous inference scheduler.</summary>
        internal AiInferenceScheduler? InferenceSchedulerForTest => _scheduler;

        internal RequestScopeId GetAiScopeForTest(int seat) => _scopes[seat];

        /// <summary>Registers an unresolved pending AI request binding so the driver reconciles it before retrying.</summary>
        internal void RegisterPendingAiBindingForReconciliationForTest(AiWindowBinding binding)
        {
            if (binding == null)
            {
                throw new ArgumentNullException(nameof(binding));
            }

            SetPendingBinding(binding.Seat, binding.WindowKind, binding);
        }

        public LocalTableDriver(
            TableActor actor,
            LocalTableHostOptions options,
            LocalTableStore store,
            RequestScopeId[] scopes,
            Func<bool> isActive,
            bool[] temporaryFuriten,
            bool[] riichiFuriten,
            Func<int, bool>? canOpenHumanDecision = null,
            ITableClock? clock = null)
        {
            _actor = actor;
            _options = options;
            _store = store;
            _scopes = scopes;
            _isActive = isActive;
            _temporaryFuriten = temporaryFuriten;
            _riichiFuriten = riichiFuriten;
            _canOpenHumanDecision = canOpenHumanDecision;
            _clock = clock ?? SystemTableClock.Instance;
            LocalAiOptions ai = options.Ai ?? new LocalAiOptions();
            _aiObserver = options.AiDecisionObserver;
            _timingObserver = options.AiTimingObserver;
            _datasetObserver = options.AiDatasetObserver;
            _datasetModelVersion = ai.ModelSession?.ModelVersion;
            if (_datasetObserver != null)
            {
                _datasetEncodeBuffers = new AiEncodedBuffers();
                for (int seatIdx = 0; seatIdx < 4; seatIdx++)
                {
                    _datasetAuthorizedSeats[seatIdx] = options.AiDatasetAuthorizedSeats == null ||
                                                       options.AiDatasetAuthorizedSeats[seatIdx];
                }
            }
            _scheduler = ai.ModelSession != null
                ? new AiInferenceScheduler(ai.ModelSession, _clock, ai.InferenceScheduler)
                : null;
            _lastRecoveryGeneration = actor.RecoveryGeneration;
            CharacterAiProfile[] seatProfiles = ai.ResolveSeatProfiles();
            string fallbackStrategyId = ai.ResolveFallbackProfileId();
            for (int i = 0; i < 4; i++)
            {
                CharacterAiProfile seatProfile = seatProfiles[i];
                _seatBindings[i] = BuildSeatBinding(
                    seatProfile,
                    ai.Seed,
                    fallbackStrategyId,
                    ai.ModelSession != null,
                    ai.DegradedFallbackReason,
                    seedSalt: i);

                CharacterAiProfile takeoverProfile;
                if (ai.TakeoverProfile != null)
                {
                    takeoverProfile = ai.TakeoverProfile;
                }
                else
                {
                    bool allowTakeoverSpend = seatProfile.CheatPolicy.Enabled &&
                                              seatProfile.CheatPolicy.TakeoverMaySpend;
                    ulong takeoverSeed = LocalAiOptions.DeriveSeatSeed(seatProfile.Seed ?? ai.Seed, i + 4);
                    AiCheatPolicy takeoverPolicy = allowTakeoverSpend
                        ? seatProfile.CheatPolicy
                        : new AiCheatPolicy(
                            enabled: false,
                            maxSpendPerRound: seatProfile.CheatPolicy.MaxSpendPerRound,
                            reservePoints: seatProfile.CheatPolicy.ReservePoints,
                            riskTolerance: seatProfile.CheatPolicy.RiskTolerance,
                            candidateLimit: seatProfile.CheatPolicy.CandidateLimit,
                            takeoverMaySpend: false,
                            capabilityToggles: seatProfile.CheatPolicy.CapabilityToggles);
                    // Preserve the seat's configured ordinary strategy (e.g. legacy-heuristic or baseline-basic)
                    // when no explicit TakeoverProfile is supplied, while enforcing non-spending takeover defaults
                    // and an isolated takeover seed.
                    takeoverProfile = new CharacterAiProfile(
                        seatProfile.ProfileId,
                        seatProfile.StrategyId,
                        seatProfile.Style,
                        takeoverPolicy,
                        seatProfile.ModelVersion,
                        seatProfile.FallbackStrategyId,
                        takeoverSeed);
                }

                _takeoverBindings[i] = BuildSeatBinding(
                    takeoverProfile,
                    ai.Seed,
                    fallbackStrategyId,
                    ai.ModelSession != null,
                    ai.DegradedFallbackReason,
                    seedSalt: i + 4);
                _lastDecisionKeys[i] = string.Empty;
                _lastCheatSkipKeys[i] = string.Empty;
            }

            IReadOnlyList<AiWindowBinding> persistedPending = _store.LoadAiPendingBindings();
            for (int i = 0; i < persistedPending.Count; i++)
            {
                AiWindowBinding restored = persistedPending[i];
                _pendingBySeat[(restored.Seat, restored.WindowKind)] = restored;
            }

            if (_scheduler != null)
            {
                _actor.AiWindowInvalidated += OnActorWindowInvalidated;
            }
        }

        internal string DescribeSeatBindingsForTest()
        {
            var parts = new string[4];
            for (int seat = 0; seat < 4; seat++)
            {
                SeatAiBinding b = _seatBindings[seat];
                SeatAiBinding t = _takeoverBindings[seat];
                parts[seat] = "s" + seat +
                    ":profile=" + b.Profile.ProfileId +
                    ",strategy=" + b.EffectiveStrategyId +
                    ",degraded=" + b.IsDegradedFallback +
                    ",cheats=" + b.EffectiveCheatPolicy.Enabled +
                    ",takeoverStrategy=" + t.EffectiveStrategyId +
                    ",takeoverSpend=" + t.EffectiveCheatPolicy.TakeoverMaySpend;
            }

            return string.Join(";", parts);
        }

        internal LocalAiSeatBindingSnapshot[] GetSeatBindingSnapshots()
        {
            var snapshots = new LocalAiSeatBindingSnapshot[4];
            for (int seat = 0; seat < 4; seat++)
            {
                SeatAiBinding b = _seatBindings[seat];
                snapshots[seat] = new LocalAiSeatBindingSnapshot(
                    seat: seat,
                    profileId: b.Profile.ProfileId,
                    requestedStrategyId: b.Profile.StrategyId ?? string.Empty,
                    effectiveStrategyId: b.EffectiveStrategyId,
                    modelVersion: b.Profile.ModelVersion ?? string.Empty,
                    fallbackStrategyId: b.Profile.FallbackStrategyId ?? string.Empty,
                    usesModelInference: b.UsesModelInference,
                    isDegradedFallback: b.IsDegradedFallback,
                    fallbackReason: b.FallbackReason,
                    cheatsEnabled: b.EffectiveCheatPolicy.Enabled);
            }

            return snapshots;
        }

        private SeatAiBinding GetActiveBinding(int seat) =>
            _takeoverSeats[seat] ? _takeoverBindings[seat] : _seatBindings[seat];

        private static SeatAiBinding BuildSeatBinding(
            CharacterAiProfile profile,
            ulong baseSeed,
            string hostFallbackStrategyId,
            bool hasModelSession,
            string? degradedFallbackReason,
            int seedSalt)
        {
            ulong seatSeed = profile.Seed ?? LocalAiOptions.DeriveSeatSeed(baseSeed, seedSalt);
            string? requestedStrategy = profile.StrategyId;
            bool strategyKnown = !string.IsNullOrWhiteSpace(requestedStrategy) &&
                                 AiProfileIds.IsBuiltIn(requestedStrategy);
            bool isModelStrategy = string.Equals(requestedStrategy, LocalAiProfiles.ModelInference, StringComparison.Ordinal);

            if (isModelStrategy)
            {
                string fallbackId = !string.IsNullOrWhiteSpace(profile.FallbackStrategyId) &&
                                    (string.Equals(profile.FallbackStrategyId, LocalAiProfiles.Basic, StringComparison.Ordinal) ||
                                     string.Equals(profile.FallbackStrategyId, LocalAiProfiles.LegacyHeuristic, StringComparison.Ordinal))
                    ? profile.FallbackStrategyId!
                    : hostFallbackStrategyId;
                IAiStrategy? fallbackOrdinary = string.Equals(fallbackId, LocalAiProfiles.LegacyHeuristic, StringComparison.Ordinal)
                    ? null
                    : new BasicAiStrategy();

                if (!hasModelSession)
                {
                    var disabledPolicy = new AiCheatPolicy(
                        enabled: false,
                        maxSpendPerRound: profile.CheatPolicy.MaxSpendPerRound,
                        reservePoints: profile.CheatPolicy.ReservePoints,
                        riskTolerance: profile.CheatPolicy.RiskTolerance,
                        candidateLimit: profile.CheatPolicy.CandidateLimit,
                        takeoverMaySpend: false,
                        capabilityToggles: profile.CheatPolicy.CapabilityToggles);
                    return new SeatAiBinding(
                        profile,
                        fallbackOrdinary,
                        randomCheatStrategy: null,
                        scoredCheatStrategy: null,
                        disabledPolicy,
                        fallbackId,
                        isDegradedFallback: true,
                        fallbackReason: string.IsNullOrWhiteSpace(degradedFallbackReason) ? "MODEL_SESSION_UNAVAILABLE" : degradedFallbackReason!,
                        usesModelInference: false);
                }

                return new SeatAiBinding(
                    profile,
                    fallbackOrdinary,
                    randomCheatStrategy: null,
                    scoredCheatStrategy: null,
                    profile.CheatPolicy,
                    LocalAiProfiles.ModelInference,
                    isDegradedFallback: false,
                    fallbackReason: string.Empty,
                    usesModelInference: true);
            }

            bool modelCompatible = AiProfileIds.IsCompatibleHeuristicModelVersion(profile.ModelVersion);

            if (!strategyKnown || !modelCompatible)
            {
                string fallbackId = !string.IsNullOrWhiteSpace(profile.FallbackStrategyId) &&
                                    (string.Equals(profile.FallbackStrategyId, LocalAiProfiles.Basic, StringComparison.Ordinal) ||
                                     string.Equals(profile.FallbackStrategyId, LocalAiProfiles.LegacyHeuristic, StringComparison.Ordinal))
                    ? profile.FallbackStrategyId!
                    : hostFallbackStrategyId;
                IAiStrategy? fallbackOrdinary = string.Equals(fallbackId, LocalAiProfiles.LegacyHeuristic, StringComparison.Ordinal)
                    ? null
                    : new BasicAiStrategy();
                var disabledPolicy = new AiCheatPolicy(
                    enabled: false,
                    maxSpendPerRound: profile.CheatPolicy.MaxSpendPerRound,
                    reservePoints: profile.CheatPolicy.ReservePoints,
                    riskTolerance: profile.CheatPolicy.RiskTolerance,
                    candidateLimit: profile.CheatPolicy.CandidateLimit,
                    takeoverMaySpend: false,
                    capabilityToggles: profile.CheatPolicy.CapabilityToggles);
                string reason = !strategyKnown ? "STRATEGY_UNAVAILABLE" : "MODEL_VERSION_INCOMPATIBLE";
                return new SeatAiBinding(
                    profile,
                    fallbackOrdinary,
                    randomCheatStrategy: null,
                    scoredCheatStrategy: null,
                    disabledPolicy,
                    fallbackId,
                    isDegradedFallback: true,
                    fallbackReason: reason,
                    usesModelInference: false);
            }

            if (string.Equals(requestedStrategy, LocalAiProfiles.ScoredCheatBasic, StringComparison.Ordinal))
            {
                var scored = new ScoredCheatBasicAiStrategy(profile);
                return new SeatAiBinding(
                    profile,
                    scored,
                    randomCheatStrategy: null,
                    scoredCheatStrategy: scored,
                    profile.CheatPolicy,
                    LocalAiProfiles.ScoredCheatBasic,
                    isDegradedFallback: false,
                    fallbackReason: string.Empty,
                    usesModelInference: false);
            }

            if (string.Equals(requestedStrategy, LocalAiProfiles.RandomCheatBasic, StringComparison.Ordinal))
            {
                var randomStrategy = new RandomCheatBasicAiStrategy(
                    new SeededAiRandom(seatSeed),
                    profile.CheatPolicy);
                return new SeatAiBinding(
                    profile,
                    randomStrategy,
                    randomCheatStrategy: randomStrategy,
                    scoredCheatStrategy: null,
                    profile.CheatPolicy,
                    LocalAiProfiles.RandomCheatBasic,
                    isDegradedFallback: false,
                    fallbackReason: string.Empty,
                    usesModelInference: false);
            }

            if (string.Equals(requestedStrategy, LocalAiProfiles.Basic, StringComparison.Ordinal))
            {
                return new SeatAiBinding(
                    profile,
                    new BasicAiStrategy(),
                    randomCheatStrategy: null,
                    scoredCheatStrategy: null,
                    profile.CheatPolicy,
                    LocalAiProfiles.Basic,
                    isDegradedFallback: false,
                    fallbackReason: string.Empty,
                    usesModelInference: false);
            }

            return new SeatAiBinding(
                profile,
                ordinaryStrategy: null,
                randomCheatStrategy: null,
                scoredCheatStrategy: null,
                profile.CheatPolicy,
                LocalAiProfiles.LegacyHeuristic,
                isDegradedFallback: false,
                fallbackReason: string.Empty,
                usesModelInference: false);
        }

        private sealed class SeatAiBinding
        {
            public SeatAiBinding(
                CharacterAiProfile profile,
                IAiStrategy? ordinaryStrategy,
                RandomCheatBasicAiStrategy? randomCheatStrategy,
                ScoredCheatBasicAiStrategy? scoredCheatStrategy,
                AiCheatPolicy effectiveCheatPolicy,
                string effectiveStrategyId,
                bool isDegradedFallback,
                string fallbackReason,
                bool usesModelInference)
            {
                Profile = profile;
                OrdinaryStrategy = ordinaryStrategy;
                RandomCheatStrategy = randomCheatStrategy;
                ScoredCheatStrategy = scoredCheatStrategy;
                EffectiveCheatPolicy = effectiveCheatPolicy;
                EffectiveStrategyId = effectiveStrategyId;
                IsDegradedFallback = isDegradedFallback;
                FallbackReason = fallbackReason;
                UsesModelInference = usesModelInference;
            }

            public CharacterAiProfile Profile { get; }
            public IAiStrategy? OrdinaryStrategy { get; }
            public RandomCheatBasicAiStrategy? RandomCheatStrategy { get; }
            public ScoredCheatBasicAiStrategy? ScoredCheatStrategy { get; }
            public AiCheatPolicy EffectiveCheatPolicy { get; }
            public string EffectiveStrategyId { get; }
            public bool IsDegradedFallback { get; }
            public string FallbackReason { get; }
            public bool UsesModelInference { get; }
            public bool HasCheatStrategy => UsesModelInference || RandomCheatStrategy != null || ScoredCheatStrategy != null;

            public void RestoreRoundSpend(string roundId, int seat, int spentPoints)
            {
                RandomCheatStrategy?.RestoreRoundSpend(roundId, seat, spentPoints);
                ScoredCheatStrategy?.RestoreRoundSpend(roundId, seat, spentPoints);
            }
        }

        public void Start()
        {
            if (_task != null)
            {
                return;
            }

            _task = Task.Run(DriveAsync);
        }

        public bool IsRunning => _task != null && !_task.IsCompleted;

        internal long CompletedIterationsForTest
        {
            get
            {
                lock (_iterationGateForTest)
                {
                    return _completedIterationsForTest;
                }
            }
        }

        internal Task<bool> WaitForIterationAfterForTest(long completedIterations, CancellationToken cancellationToken)
        {
            Task<long> changed;
            lock (_iterationGateForTest)
            {
                if (_completedIterationsForTest > completedIterations)
                {
                    return Task.FromResult(true);
                }

                changed = _iterationCompletedForTest.Task;
            }

            return WaitForIterationAsync(changed, cancellationToken);
        }

        public string DescribeDriverForTest()
        {
            return "running=" + IsRunning +
                   ";lastError=" + (_lastLoopErrorForTest.Length == 0 ? "-" : _lastLoopErrorForTest) +
                   ";lastSeat=" + _lastSeatForTest +
                   ";lastPhase=" + (_lastPhaseForTest.Length == 0 ? "-" : _lastPhaseForTest) +
                   ";lastAi=" + _lastAiForTest +
                   ";lastCandidateCount=" + _lastCandidateCountForTest +
                   ";lastOpen=" + (_lastOpenResultForTest.Length == 0 ? "-" : _lastOpenResultForTest) +
                   ";tempFuriten=" + string.Join(",", _temporaryFuriten.Select(value => value ? "1" : "0")) +
                   ";riichiFuriten=" + string.Join(",", _riichiFuriten.Select(value => value ? "1" : "0")) +
                   ";keys=" + string.Join(
                       "|",
                       _lastDecisionKeys.Select((value, seat) => seat + ":" + (value ?? "-")));
        }

        public async Task StopAsync()
        {
            _actor.AiWindowInvalidated -= OnActorWindowInvalidated;
            _scheduler?.InvalidateAll(reasonCode: "ROOM_EXIT");
            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            Task? task = _task;
            if (task != null)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                }
            }

            if (_scheduler != null)
            {
                await _scheduler.ShutdownAsync().ConfigureAwait(false);
            }
        }

        private async Task DriveAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                if (!_isActive())
                {
                    try
                    {
                        await Task.Delay(20, _stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    CompleteIterationForTest();
                    continue;
                }

                try
                {
                    TableSnapshot snapshot = await _actor.GetSnapshotAsync(_stop.Token).ConfigureAwait(false);
                    if (snapshot.IsFinished ||
                        snapshot.Lifecycle == TableActorLifecycle.Closed ||
                        snapshot.Lifecycle == TableActorLifecycle.Faulted)
                    {
                        return;
                    }

                    TableTickResult tickResult = await _actor.TickAsync(TableTickRequest.Empty, _stop.Token).ConfigureAwait(false);
                    ObserveTickTimeouts(tickResult, snapshot);
                    if (tickResult.Entries.Count == 0)
                    {
                        await DriveOneAsync(snapshot).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (LocalTableException exception) when (exception.ErrorKind == LocalTableErrorKind.CorruptState)
                {
                    _lastLoopErrorForTest = exception.GetType().Name + ":" + exception.Message;
                    return;
                }
                catch (Exception exception)
                {
                    _lastLoopErrorForTest = exception.GetType().Name + ":" + exception.Message;
                }

                CompleteIterationForTest();

                try
                {
                    await Task.Delay(15, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private static TaskCompletionSource<long> NewIterationSignal() =>
            new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);

        private static async Task<bool> WaitForIterationAsync(Task<long> changed, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => canceled.TrySetResult(true)))
            {
                Task completed = await Task.WhenAny(changed, canceled.Task).ConfigureAwait(false);
                if (completed != changed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            await changed.ConfigureAwait(false);
            return true;
        }

        private void CompleteIterationForTest()
        {
            TaskCompletionSource<long> completed;
            long count;
            lock (_iterationGateForTest)
            {
                count = ++_completedIterationsForTest;
                completed = _iterationCompletedForTest;
                _iterationCompletedForTest = NewIterationSignal();
            }

            completed.TrySetResult(count);
        }

        private async Task DriveOneAsync(TableSnapshot snapshot)
        {
            long currentRecoveryGen = _actor.RecoveryGeneration;
            if (!string.Equals(_lastRoundId, snapshot.RoundId, StringComparison.Ordinal))
            {
                _lastRoundId = snapshot.RoundId;
                _scheduler?.InvalidateAll(snapshot.RoundId, "ROUND_CHANGED");
            }
            else if (_lastRecoveryGeneration != currentRecoveryGen)
            {
                _lastRecoveryGeneration = currentRecoveryGen;
                _scheduler?.InvalidateAll(reasonCode: "RECOVERY_GENERATION_CHANGED");
            }

            _lastRecoveryGeneration = currentRecoveryGen;

            TableControlSnapshot control = await _actor.GetControlSnapshotAsync(_stop.Token).ConfigureAwait(false);
            for (int i = 0; i < 4; i++)
            {
                bool nowAi = control.Seats[i].Kind == SeatControllerKind.Computer ||
                             control.Seats[i].Kind == SeatControllerKind.Takeover;
                if (_controlEpochsInitialized &&
                    (control.Seats[i].ControlEpoch != _controlEpochs[i] || !nowAi))
                {
                    _scheduler?.InvalidateSeat(i, "CONTROL_CHANGED");
                }

                _controlEpochs[i] = control.Seats[i].ControlEpoch;
                _takeoverSeats[i] = control.Seats[i].Kind == SeatControllerKind.Takeover;
                _aiSeats[i] = nowAi;
            }

            _controlEpochsInitialized = true;

            bool[] blockedSeats = new bool[4];
            if (await ReconcileAnyPendingSeatsBeforeActionAsync(snapshot, blockedSeats).ConfigureAwait(false))
            {
                return;
            }

            // Authorized cheat candidates are captured and submitted inside the actor's serial
            // queue. At most one cheat action is admitted per driver iteration so an offer and
            // the following ordinary action remain separate, observable decisions.
            RoundStateMachine? currentRoundForCheat = null;
            for (int i = 0; i < 4; i++)
            {
                if (!_aiSeats[i] || blockedSeats[i])
                {
                    continue;
                }

                bool isTakeover = _takeoverSeats[i];
                SeatAiBinding binding = GetActiveBinding(i);
                if (binding.IsDegradedFallback)
                {
                    bool[] loggedFlags = isTakeover ? _takeoverFallbackLogged : _fallbackLogged;
                    if (!loggedFlags[i])
                    {
                        loggedFlags[i] = true;
                        Observe(
                            snapshot,
                            i,
                            "strategy-fallback",
                            binding.Profile.StrategyId ?? string.Empty,
                            "mahjong",
                            "fallback",
                            binding.FallbackReason,
                            "Degraded profile '" + binding.Profile.ProfileId + "' to '" + binding.EffectiveStrategyId + "'.",
                            binding.Profile.ProfileId,
                            binding.EffectiveStrategyId);
                    }
                }

                bool cheatsEnabled = !binding.IsDegradedFallback &&
                                     binding.HasCheatStrategy &&
                                     binding.EffectiveCheatPolicy.Enabled;
                bool hasPaidOffer = _actor.HasActiveCheatOffer(i);
                if (!cheatsEnabled && !hasPaidOffer)
                {
                    continue;
                }

                if (snapshot.Phase == RoundPhase.CheatWindow && i == snapshot.CurrentSeat)
                {
                    currentRoundForCheat ??= _actor.GetRoundStateForHost();
                    if (currentRoundForCheat.Spec.ConfirmsDraw(i) &&
                        currentRoundForCheat.IsRiichi(i) &&
                        _actor.GetConfirmedSleeveOfferForHost(i) != null)
                    {
                        continue;
                    }
                }

                // A reconstructed driver must continue each seat's current round budget from
                // the authoritative ledger inside TryAiCheatAsync's atomic capture.
                bool takeoverMaySpend = isTakeover &&
                    !binding.IsDegradedFallback &&
                    binding.EffectiveCheatPolicy.Enabled &&
                    binding.EffectiveCheatPolicy.TakeoverMaySpend;
                if (await TryAiCheatAsync(i, snapshot, binding, takeoverMaySpend).ConfigureAwait(false))
                {
                    return;
                }
            }

            int seat = snapshot.CurrentSeat;
            if (blockedSeats[seat] && snapshot.Phase != RoundPhase.ResponseWindow && snapshot.Phase != RoundPhase.ChankanWindow)
            {
                return;
            }

            _lastSeatForTest = seat;
            _lastPhaseForTest = snapshot.Phase.ToString();
            _lastAiForTest = _aiSeats[seat];
            _lastCandidateCountForTest = -1;
            switch (snapshot.Phase)
            {
                case RoundPhase.Draw:
                case RoundPhase.KanDraw:
                    RoundStateMachine drawRound = _actor.GetRoundStateForHost();
                    if (drawRound.Tiles.WallRemaining == 0 && (_aiSeats[seat] || drawRound.Spec.ConfirmsDraw(seat)))
                    {
                        await SubmitExhaustiveDrawAsync(snapshot, seat).ConfigureAwait(false);
                    }
                    else if (_aiSeats[seat])
                    {
                        await SubmitDrawAsync(snapshot, seat).ConfigureAwait(false);
                    }
                    else if (drawRound.Spec.ConfirmsDraw(seat) && (_canOpenHumanDecision?.Invoke(seat) ?? true))
                    {
                        await OpenDecisionAsync(snapshot, seat, new[] { new LegalActionOption(LegalActionKind.Draw, seat) }, null)
                            .ConfigureAwait(false);
                    }

                    break;

                case RoundPhase.CheatWindow:
                case RoundPhase.Discard:
                {
                    RoundStateMachine round = _actor.GetRoundStateForHost();
                    if (await ResolveRiichiSleeveAsync(snapshot, round, seat).ConfigureAwait(false)) break;

                    if (!_aiSeats[seat] && _actor.HasActiveCheatOffer(seat))
                    {
                        break;
                    }

                    if (round.IsFinished)
                    {
                        return;
                    }

                    if (_actor.GetPendingDecisionId(seat) != null)
                    {
                        if (_aiSeats[seat])
                        {
                            await CompleteAiDecisionAsync(seat).ConfigureAwait(false);
                        }

                        break;
                    }

                    if (!_aiSeats[seat] && _canOpenHumanDecision != null && !_canOpenHumanDecision(seat)) break;

                    IReadOnlyList<LegalActionOption> candidates = LocalCandidateProvider.DeriveTurnCandidates(
                        round,
                        seat,
                        _temporaryFuriten,
                        _riichiFuriten);
                    _lastCandidateCountForTest = candidates.Count;

                    if (candidates.Count == 0)
                    {
                        // Domain facts yield no candidates; do not invent fallback Discard.
                        return;
                    }

                    TileId? drawnTile = round.Tiles.DrawnTile?.Seat == seat ? round.Tiles.DrawnTile?.Tile : null;
                    bool opened = await OpenDecisionAsync(snapshot, seat, candidates, drawnTile).ConfigureAwait(false);
                    if (opened && _aiSeats[seat])
                    {
                        await CompleteAiDecisionAsync(seat).ConfigureAwait(false);
                    }

                    break;
                }

                case RoundPhase.ResponseWindow:
                case RoundPhase.ChankanWindow:
                {
                    RoundStateMachine round = _actor.GetRoundStateForHost();
                    RoundResponseWindow? window = round.Window;
                    if (window == null)
                    {
                        break;
                    }

                    for (int i = 0; i < window.EligibleSeats.Count; i++)
                    {
                        int responseSeat = window.EligibleSeats[i];
                        if (window.HasResponded(responseSeat) || blockedSeats[responseSeat])
                        {
                            continue;
                        }

                        if (_actor.GetPendingDecisionId(responseSeat) != null)
                        {
                            if (_aiSeats[responseSeat])
                            {
                                await CompleteAiDecisionAsync(responseSeat).ConfigureAwait(false);
                            }

                            continue;
                        }

                        if (!_aiSeats[responseSeat] && _canOpenHumanDecision != null && !_canOpenHumanDecision(responseSeat)) continue;

                        IReadOnlyList<LegalActionOption> responseCandidates = LocalCandidateProvider.DeriveResponseCandidates(
                            round,
                            responseSeat,
                            window,
                            _temporaryFuriten,
                            _riichiFuriten);

                        if (responseCandidates.Count == 0)
                        {
                            // Domain facts yield no candidate; do not invent fallback Pass.
                            continue;
                        }

                        bool openedResponse = await OpenDecisionAsync(
                            snapshot,
                            responseSeat,
                            responseCandidates,
                            null).ConfigureAwait(false);

                        if (openedResponse && _aiSeats[responseSeat])
                        {
                            await CompleteAiDecisionAsync(responseSeat).ConfigureAwait(false);
                        }
                    }

                    break;
                }
            }
        }

        private async Task SubmitDrawAsync(TableSnapshot snapshot, int seat)
        {
            RoundCommand command = RoundCommand.Draw(snapshot.RoundId, seat);
            TableOperationResult result = await SubmitAsync(snapshot, seat, command, "AI_DRAW").ConfigureAwait(false);
            if (result.Status == TableOperationStatus.Rejected &&
                result.Detail != null &&
                result.Detail.IndexOf("WallExhausted", StringComparison.Ordinal) >= 0)
            {
                await SubmitExhaustiveDrawAsync(snapshot, seat).ConfigureAwait(false);
            }
        }

        private async Task<bool> ResolveRiichiSleeveAsync(TableSnapshot snapshot, RoundStateMachine round, int seat)
        {
            if (round.Phase != RoundPhase.CheatWindow || !round.Spec.ConfirmsDraw(seat) || !round.IsRiichi(seat))
                return false;

            SleeveBloomOffer? offer = _actor.GetConfirmedSleeveOfferForHost(seat);
            if (offer != null)
            {
                SleeveBloomKeep? keep = _actor.GetAutomaticRiichiSleeveChoiceForHost(seat);
                if (!keep.HasValue) return false;

                string requestId = "local-auto-sleeve-" + snapshot.StateVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var command = new RoundCheatCommand(round.RoundId, seat, RoundCheatAction.SubmitSleeveBloomChoice,
                    requestId, RoundCheatPayload.SleeveBloomChoice(offer.OfferId, keep.Value));
                var request = new TableCheatCommandEnvelope(command, new RequestId(requestId), snapshot.StateVersion,
                    _store.LeaseEpoch, new ControlEpoch(unchecked((ulong)ControlEpoch(snapshot, seat))), null,
                    _actor.RecoveryGeneration, _scopes[seat], "AUTO_SLEEVE_CHOICE",
                    TablePayloadSha256.Compute(System.Text.Encoding.UTF8.GetBytes(offer.OfferId + "|" + keep.Value)));
                await _actor.SubmitCheatAsync(request, _stop.Token).ConfigureAwait(false);
                return true;
            }

            if (round.Events.Count == 0 || round.Events[round.Events.Count - 1].Type != RoundEventType.CheatApplied ||
                round.Events[round.Events.Count - 1].Detail != "SubmitSleeveBloomChoice:OK")
                return false;

            IReadOnlyList<LegalActionOption> candidates = LocalCandidateProvider.DeriveTurnCandidates(
                round, seat, _temporaryFuriten, _riichiFuriten);
            if (candidates.Any(option => option.Kind == LegalActionKind.Tsumo))
            {
                TableOperationResult result = await SubmitSettlementAsync(snapshot, seat, TableSettlementAction.Tsumo, null).ConfigureAwait(false);
                _lastOpenResultForTest = result.Status + ":" + result.ReasonCode + ":" + result.Detail;
                return true;
            }

            if (candidates.Any(option => option.Kind == LegalActionKind.Kan) || !round.Tiles.DrawnTile.HasValue)
                return false;

            TileId discard = round.Tiles.DrawnTile.Value.Tile;
            IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForDiscard(
                round, seat, discard, _temporaryFuriten, _riichiFuriten);
            await SubmitAsync(snapshot, seat, RoundCommand.Discard(round.RoundId, seat, discard, eligible),
                "AUTO_SLEEVE_TSUMOGIRI").ConfigureAwait(false);
            return true;
        }

        private async Task<bool> OpenDecisionAsync(
            TableSnapshot snapshot,
            int seat,
            IReadOnlyList<LegalActionOption> candidates,
            TileId? drawnTile)
        {
            if (candidates.Count == 0)
            {
                return false;
            }

            if (_actor.GetPendingDecisionId(seat) != null)
            {
                _lastDecisionKeys[seat] = seat.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                                          snapshot.StateVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                                          snapshot.Phase.ToString();
                return true;
            }

            string key = seat.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                         snapshot.StateVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                         snapshot.Phase.ToString();
            if (string.Equals(_lastDecisionKeys[seat], key, StringComparison.Ordinal))
            {
                return false;
            }

            string prefix = _aiSeats[seat] ? "local-ai-" : "local-human-";
            string decisionId = prefix +
                                snapshot.StateVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" +
                                seat.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" +
                                snapshot.Phase.ToString() + "-" +
                                Guid.NewGuid().ToString("N");
            var pending = new PendingDecision(
                new DecisionKey(snapshot.RoundId, seat, decisionId),
                ControlEpoch(snapshot, seat),
                candidates,
                drawnTile);
            TableOperationResult opened = await _actor.OpenDecisionAsync(pending, _stop.Token).ConfigureAwait(false);
            _lastOpenResultForTest = opened.Status + ":" + opened.ReasonCode;
            if (opened.Status != TableOperationStatus.Configured)
            {
                return false;
            }

            _lastDecisionKeys[seat] = key;
            return true;
        }

        private async Task<bool> TryAiCheatAsync(
            int seat,
            TableSnapshot snapshot,
            SeatAiBinding binding,
            bool allowTakeoverPaidCheats)
        {
            TableAiCheatCaptureResult captured = await _actor
                .CaptureAiCheatOpportunityAsync(seat, allowTakeoverPaidCheats, _stop.Token)
                .ConfigureAwait(false);
            if (!captured.IsCaptured || captured.Opportunity == null)
            {
                return false;
            }

            if (BeforeAiCheatScoreOrSubmitForTest != null)
            {
                await BeforeAiCheatScoreOrSubmitForTest(seat, captured.Opportunity, _stop.Token).ConfigureAwait(false);
            }

            AiCheatOpportunity view = captured.Opportunity.View;
            if (view.Options.Count == 0)
            {
                return false;
            }

            string legalCapabilities = SummarizeCheatCapabilities(view.Options);
            string safeDefaultOptionId = FindSafeDefaultOptionId(view.Options);
            bool hasThirdCandidate = view.SleeveThirdTileId.HasValue;

            // Rehydrate this seat's round budget from the same frozen mailbox capture
            // so budget checks and visible scoring facts share one consistent authority state.
            binding.RestoreRoundSpend(view.RoundId, seat, captured.Opportunity.SpentThisRound);

            bool canRunCheatStrategy = !binding.IsDegradedFallback &&
                                       binding.HasCheatStrategy &&
                                       (view.IsOfferChoice || binding.EffectiveCheatPolicy.Enabled);
            if (!view.IsOfferChoice && !canRunCheatStrategy)
            {
                ObserveCheatSkipOnce(
                    snapshot,
                    seat,
                    view,
                    captured.Opportunity.SpentThisRound,
                    binding,
                    legalCapabilities,
                    safeDefaultOptionId,
                    hasThirdCandidate,
                    "CHEAT_DISABLED",
                    "Seat policy or strategy disabled optional paid cheat activation.");
                return false;
            }

            AiWindowBinding windowBinding = AiWindowBinding.FromCheatOpportunity(
                captured.Opportunity,
                snapshot.RoomId,
                snapshot.Phase,
                allowTakeoverPaidCheats);

            (bool blockedOrHandled, bool reconciledAccepted, FrozenAiSubmission? retryCheatFrozen) = await ReconcileSeatPendingForCheatAsync(
                seat,
                windowBinding,
                snapshot,
                binding,
                legalCapabilities,
                safeDefaultOptionId,
                hasThirdCandidate,
                captured.Opportunity.SpentThisRound,
                view).ConfigureAwait(false);
            if (blockedOrHandled)
            {
                return reconciledAccepted;
            }

            retryCheatFrozen ??= PeekFrozenRetry(seat, windowBinding.WindowKind);
            if (retryCheatFrozen != null)
            {
                if (!MatchesFrozenWindow(retryCheatFrozen.BoundIdentity, windowBinding) ||
                    IsWindowPastAuthoritativeDeadline(windowBinding))
                {
                    ClearFrozenAndPending(seat, windowBinding.WindowKind, retryCheatFrozen);
                    return false;
                }

                if (retryCheatFrozen.MayHaveReachedActor)
                {
                    return false;
                }

                return await ExecuteFrozenCheatSubmissionAsync(retryCheatFrozen, snapshot, view).ConfigureAwait(false);
            }

            string? optionId = null;
            bool usedSafeDefaultFallback = false;
            string skipOrFallbackReason = "STRATEGY_SKIPPED";
            string skipOrFallbackDetail = "Strategy skipped optional paid cheat activation.";
            bool captureDataset = IsDatasetSeatAuthorized(seat);
            bool datasetIsFallback = binding.IsDegradedFallback;
            bool datasetIsSoftTimeout = false;
            string datasetFallbackReason = binding.FallbackReason;
            int? datasetModelSlot = null;
            float? datasetBehaviorLogProb = null;
            float? datasetValueEstimate = null;
            AiEncodedInputsSnapshot? datasetInputs = null;
            bool datasetInputsOverflow = false;

            if (canRunCheatStrategy && binding.UsesModelInference && _scheduler != null)
            {
                if (!_scheduler.TryBeginWindowEvaluation(windowBinding.WindowKey))
                {
                    return false;
                }

                long evalStart = Stopwatch.GetTimestamp();
                AiScheduledCheatOutcome outcome = await _scheduler.EvaluateCheatAsync(
                    captured.Opportunity,
                    windowBinding,
                    binding.Profile,
                    binding.EffectiveCheatPolicy,
                    _stop.Token,
                    captureDataset).ConfigureAwait(false);
                LastEvalWallMsForTest = (Stopwatch.GetTimestamp() - evalStart) * 1000.0 / Stopwatch.Frequency;
                datasetInputs = outcome.CapturedInputs;

                if (outcome.Kind == AiScheduledDecisionKind.AuthoritativeDeadlineReached ||
                    outcome.Kind == AiScheduledDecisionKind.Invalidated)
                {
                    if (captureDataset)
                    {
                        bool authTimeout = outcome.Kind == AiScheduledDecisionKind.AuthoritativeDeadlineReached;
                        if (datasetInputs == null)
                        {
                            (datasetInputs, datasetInputsOverflow, _) = EncodeCheatDatasetSnapshot(
                                view,
                                captured.Opportunity.VisibleContext,
                                captured.Opportunity.SpentThisRound,
                                captured.Opportunity.EncodingContext,
                                binding.EffectiveCheatPolicy,
                                binding.Profile.Style);
                        }

                        EmitDatasetWindowTrace(
                            roomId: snapshot.RoomId,
                            roundId: view.RoundId,
                            seat: seat,
                            phase: snapshot.Phase.ToString(),
                            windowKind: windowBinding.WindowKind,
                            actionHead: "cheat",
                            stateVersion: view.StateVersion,
                            authoritativeStateVersionAfter: null,
                            eventSeq: null,
                            controlEpoch: view.ControlEpoch,
                            recoveryGeneration: view.RecoveryGeneration,
                            decisionId: view.DecisionId ?? string.Empty,
                            offerId: view.OfferId ?? string.Empty,
                            windowId: view.WindowId ?? string.Empty,
                            requestId: string.Empty,
                            windowKey: windowBinding.WindowKey,
                            binding: binding,
                            observedProfileId: binding.Profile.ProfileId,
                            observedStrategyId: binding.EffectiveStrategyId,
                            legalOptionCount: view.Options.Count,
                            selectedIndex: -1,
                            selectedOptionId: string.Empty,
                            selectedCapabilityId: string.Empty,
                            optionCost: 0,
                            decisionStatus: authTimeout ? "authoritative_timeout" : "invalidated",
                            authoritativeAccepted: false,
                            receiptStatus: authTimeout ? "AuthoritativeTimeout" : "Invalidated",
                            replayed: false,
                            reasonCode: outcome.ReasonCode,
                            fallbackReasonCode: outcome.ReasonCode,
                            isFallback: authTimeout,
                            isSoftTimeout: false,
                            isAuthoritativeTimeout: authTimeout,
                            isRejected: false,
                            isCapacityOverflow: datasetInputsOverflow,
                            behaviorLogProb: null,
                            valueEstimate: null,
                            inputs: datasetInputs);
                    }

                    return false;
                }

                if (outcome.Option == null)
                {
                    ObserveCheatSkipOnce(
                        snapshot,
                        seat,
                        view,
                        captured.Opportunity.SpentThisRound,
                        binding,
                        legalCapabilities,
                        safeDefaultOptionId,
                        hasThirdCandidate,
                        outcome.IsFallback ? outcome.ReasonCode : "MODEL_SKIPPED",
                        outcome.IsFallback ? outcome.Detail : "Model selected slot 0 skip for optional cheat activation.");
                    if (captureDataset)
                    {
                        bool softTimeout = outcome.IsFallback && string.Equals(outcome.ReasonCode, "SOFT_TIMEOUT", StringComparison.Ordinal);
                        if (datasetInputs == null)
                        {
                            (datasetInputs, datasetInputsOverflow, _) = EncodeCheatDatasetSnapshot(
                                view,
                                captured.Opportunity.VisibleContext,
                                captured.Opportunity.SpentThisRound,
                                captured.Opportunity.EncodingContext,
                                binding.EffectiveCheatPolicy,
                                binding.Profile.Style);
                        }

                        EmitDatasetWindowTrace(
                            roomId: snapshot.RoomId,
                            roundId: view.RoundId,
                            seat: seat,
                            phase: snapshot.Phase.ToString(),
                            windowKind: windowBinding.WindowKind,
                            actionHead: "cheat",
                            stateVersion: view.StateVersion,
                            authoritativeStateVersionAfter: null,
                            eventSeq: null,
                            controlEpoch: view.ControlEpoch,
                            recoveryGeneration: view.RecoveryGeneration,
                            decisionId: view.DecisionId ?? string.Empty,
                            offerId: view.OfferId ?? string.Empty,
                            windowId: view.WindowId ?? string.Empty,
                            requestId: string.Empty,
                            windowKey: windowBinding.WindowKey,
                            binding: binding,
                            observedProfileId: binding.Profile.ProfileId,
                            observedStrategyId: binding.EffectiveStrategyId,
                            legalOptionCount: view.Options.Count,
                            selectedIndex: outcome.SelectedSlot ?? 0,
                            selectedOptionId: "none",
                            selectedCapabilityId: "none",
                            optionCost: 0,
                            decisionStatus: softTimeout ? "soft_timeout" : (outcome.IsFallback || datasetInputsOverflow ? "fallback" : "optional_skip"),
                            authoritativeAccepted: false,
                            receiptStatus: outcome.IsFallback ? "Fallback" : "SkippedNoSubmission",
                            replayed: false,
                            reasonCode: outcome.IsFallback ? outcome.ReasonCode : "MODEL_SKIPPED",
                            fallbackReasonCode: outcome.IsFallback ? outcome.ReasonCode : string.Empty,
                            isFallback: outcome.IsFallback || binding.IsDegradedFallback || datasetInputsOverflow,
                            isSoftTimeout: softTimeout,
                            isAuthoritativeTimeout: false,
                            isRejected: false,
                            isCapacityOverflow: datasetInputsOverflow,
                            behaviorLogProb: outcome.IsFallback ? null : outcome.BehaviorLogProb,
                            valueEstimate: outcome.IsFallback ? null : outcome.ValueEstimate,
                            inputs: datasetInputs);
                    }

                    return false;
                }

                optionId = outcome.Option.OptionId;
                usedSafeDefaultFallback = outcome.IsSafeDefault;
                if (outcome.IsFallback)
                {
                    datasetIsFallback = true;
                    datasetIsSoftTimeout = string.Equals(outcome.ReasonCode, "SOFT_TIMEOUT", StringComparison.Ordinal);
                    datasetFallbackReason = outcome.ReasonCode;
                    skipOrFallbackReason = outcome.ReasonCode;
                    skipOrFallbackDetail = outcome.Detail;
                }
                else
                {
                    datasetModelSlot = outcome.SelectedSlot;
                    datasetBehaviorLogProb = outcome.BehaviorLogProb;
                    datasetValueEstimate = outcome.ValueEstimate;
                }
            }
            else
            {
                if (canRunCheatStrategy)
                {
                    if (binding.ScoredCheatStrategy != null)
                    {
                        optionId = binding.ScoredCheatStrategy.ChooseCheat(view, captured.Opportunity.VisibleContext);
                    }
                    else if (binding.RandomCheatStrategy != null)
                    {
                        optionId = binding.RandomCheatStrategy.ChooseCheat(view);
                    }
                }

                if (optionId == null && view.IsOfferChoice && !string.IsNullOrEmpty(safeDefaultOptionId))
                {
                    optionId = safeDefaultOptionId;
                    usedSafeDefaultFallback = true;
                    datasetIsFallback = true;
                    datasetFallbackReason = string.IsNullOrEmpty(datasetFallbackReason) ? "PAID_OFFER_SAFE_DEFAULT" : datasetFallbackReason;
                }
            }

            if (captureDataset && datasetInputs == null)
            {
                string encErr;
                (datasetInputs, datasetInputsOverflow, encErr) = EncodeCheatDatasetSnapshot(
                    view,
                    captured.Opportunity.VisibleContext,
                    captured.Opportunity.SpentThisRound,
                    captured.Opportunity.EncodingContext,
                    binding.EffectiveCheatPolicy,
                    binding.Profile.Style);
                if (datasetInputsOverflow)
                {
                    datasetIsFallback = true;
                    datasetFallbackReason = string.IsNullOrEmpty(datasetFallbackReason) ? encErr : datasetFallbackReason;
                }
            }

            if (optionId == null)
            {
                ObserveCheatSkipOnce(
                    snapshot,
                    seat,
                    view,
                    captured.Opportunity.SpentThisRound,
                    binding,
                    legalCapabilities,
                    safeDefaultOptionId,
                    hasThirdCandidate,
                    skipOrFallbackReason,
                    skipOrFallbackDetail);
                if (captureDataset)
                {
                    EmitDatasetWindowTrace(
                        roomId: snapshot.RoomId,
                        roundId: view.RoundId,
                        seat: seat,
                        phase: snapshot.Phase.ToString(),
                        windowKind: windowBinding.WindowKind,
                        actionHead: "cheat",
                        stateVersion: view.StateVersion,
                        authoritativeStateVersionAfter: null,
                        eventSeq: null,
                        controlEpoch: view.ControlEpoch,
                        recoveryGeneration: view.RecoveryGeneration,
                        decisionId: view.DecisionId ?? string.Empty,
                        offerId: view.OfferId ?? string.Empty,
                        windowId: view.WindowId ?? string.Empty,
                        requestId: string.Empty,
                        windowKey: windowBinding.WindowKey,
                        binding: binding,
                        observedProfileId: binding.Profile.ProfileId,
                        observedStrategyId: binding.EffectiveStrategyId,
                        legalOptionCount: view.Options.Count,
                        selectedIndex: datasetInputsOverflow ? -1 : 0,
                        selectedOptionId: "none",
                        selectedCapabilityId: "none",
                        optionCost: 0,
                        decisionStatus: datasetIsSoftTimeout ? "soft_timeout" : (datasetIsFallback ? "fallback" : "optional_skip"),
                        authoritativeAccepted: false,
                        receiptStatus: datasetIsFallback ? "Fallback" : "SkippedNoSubmission",
                        replayed: false,
                        reasonCode: skipOrFallbackReason,
                        fallbackReasonCode: datasetFallbackReason,
                        isFallback: datasetIsFallback,
                        isSoftTimeout: datasetIsSoftTimeout,
                        isAuthoritativeTimeout: false,
                        isRejected: false,
                        isCapacityOverflow: datasetInputsOverflow,
                        behaviorLogProb: null,
                        valueEstimate: null,
                        inputs: datasetInputs);
                }

                return false;
            }

            TableAiCheatPlan? plan = captured.Opportunity.PlanFor(optionId);
            if (plan == null && view.IsOfferChoice && !string.IsNullOrEmpty(safeDefaultOptionId))
            {
                plan = captured.Opportunity.PlanFor(safeDefaultOptionId);
                usedSafeDefaultFallback = true;
                datasetIsFallback = true;
                datasetFallbackReason = string.IsNullOrEmpty(datasetFallbackReason) ? "OPTION_NOT_FOUND_SAFE_DEFAULT" : datasetFallbackReason;
            }

            if (plan == null)
            {
                Observe(
                    snapshot,
                    seat,
                    "cheat-fallback",
                    optionId,
                    string.Empty,
                    "rejected",
                    "OPTION_NOT_FOUND",
                    "The selected option is not in the captured plan list.",
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    controlEpoch: view.ControlEpoch,
                    recoveryGeneration: view.RecoveryGeneration,
                    decisionId: view.DecisionId ?? string.Empty,
                    offerId: view.OfferId ?? string.Empty,
                    windowId: view.WindowId ?? string.Empty,
                    isOfferChoice: view.IsOfferChoice,
                    hasThirdCandidate: hasThirdCandidate,
                    safeDefaultOptionId: safeDefaultOptionId,
                    legalOptionCount: view.Options.Count,
                    legalCapabilities: legalCapabilities,
                    cheatPointsBefore: view.CheatPoints,
                    spentThisRoundBefore: captured.Opportunity.SpentThisRound,
                    receiptStatus: "OptionNotFound");
                if (captureDataset)
                {
                    EmitDatasetWindowTrace(
                        roomId: snapshot.RoomId,
                        roundId: view.RoundId,
                        seat: seat,
                        phase: snapshot.Phase.ToString(),
                        windowKind: windowBinding.WindowKind,
                        actionHead: "cheat",
                        stateVersion: view.StateVersion,
                        authoritativeStateVersionAfter: null,
                        eventSeq: null,
                        controlEpoch: view.ControlEpoch,
                        recoveryGeneration: view.RecoveryGeneration,
                        decisionId: view.DecisionId ?? string.Empty,
                        offerId: view.OfferId ?? string.Empty,
                        windowId: view.WindowId ?? string.Empty,
                        requestId: string.Empty,
                        windowKey: windowBinding.WindowKey,
                        binding: binding,
                        observedProfileId: binding.Profile.ProfileId,
                        observedStrategyId: binding.EffectiveStrategyId,
                        legalOptionCount: view.Options.Count,
                        selectedIndex: -1,
                        selectedOptionId: optionId,
                        selectedCapabilityId: string.Empty,
                        optionCost: 0,
                        decisionStatus: "rejected",
                        authoritativeAccepted: false,
                        receiptStatus: "OptionNotFound",
                        replayed: false,
                        reasonCode: "OPTION_NOT_FOUND",
                        fallbackReasonCode: datasetFallbackReason,
                        isFallback: true,
                        isSoftTimeout: datasetIsSoftTimeout,
                        isAuthoritativeTimeout: false,
                        isRejected: true,
                        isCapacityOverflow: datasetInputsOverflow,
                        behaviorLogProb: null,
                        valueEstimate: null,
                        inputs: datasetInputs);
                }

                return false;
            }

            int cheatSelectedSlot = datasetModelSlot ?? FindCheatSlotIndex(view.Options, plan.Option.OptionId);
            if (datasetInputsOverflow || cheatSelectedSlot > AiFeatureEncoder.CheatMaxRealOptions)
            {
                cheatSelectedSlot = -1;
            }

            DatasetFrozenTraceContext? cheatDatasetContext = captureDataset
                ? new DatasetFrozenTraceContext(
                    binding,
                    datasetInputs,
                    datasetInputsOverflow,
                    cheatSelectedSlot,
                    datasetIsFallback,
                    datasetIsSoftTimeout,
                    datasetFallbackReason,
                    datasetBehaviorLogProb,
                    datasetValueEstimate)
                : null;

            _lastCheatSkipKeys[seat] = string.Empty;
            if (binding.UsesModelInference && _scheduler != null)
            {
                AiWindowBinding boundCheat = plan.BindRequestIdentity(windowBinding);
                var frozenCheat = new FrozenAiSubmission(
                    boundCheat,
                    binding,
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    view.RecoveryGeneration,
                    legalCapabilities,
                    cheatPlan: plan,
                    allowTakeoverPaidCheats: allowTakeoverPaidCheats,
                    cheatOpportunity: view,
                    spentThisRoundBefore: captured.Opportunity.SpentThisRound,
                    safeDefaultOptionId: safeDefaultOptionId,
                    hasThirdCandidate: hasThirdCandidate,
                    usedSafeDefaultFallback: usedSafeDefaultFallback,
                    datasetContext: cheatDatasetContext);
                SaveFrozenRetry(frozenCheat);
                return await ExecuteFrozenCheatSubmissionAsync(frozenCheat, snapshot, view).ConfigureAwait(false);
            }

            TableOperationResult nonModelResult = await _actor
                .SubmitAiCheatAsync(plan, allowTakeoverPaidCheats, _stop.Token)
                .ConfigureAwait(false);
            bool nonModelAccepted = nonModelResult.IsSuccess;
            AiCheatSubmitCompletedForTest?.Invoke(seat, view, nonModelResult);
            Observe(
                view.RoundId,
                seat,
                snapshot.Phase,
                (ulong)view.StateVersion,
                nonModelAccepted ? "cheat" : "cheat-fallback",
                plan.Option.OptionId,
                plan.Option.CapabilityId,
                nonModelAccepted ? "accepted" : "rejected",
                nonModelResult.ReasonCode,
                nonModelResult.Detail ?? string.Empty,
                binding.Profile.ProfileId,
                binding.EffectiveStrategyId,
                controlEpoch: view.ControlEpoch,
                recoveryGeneration: view.RecoveryGeneration,
                decisionId: view.DecisionId ?? string.Empty,
                requestId: plan.RequestId,
                offerId: view.OfferId ?? string.Empty,
                windowId: view.WindowId ?? string.Empty,
                isOfferChoice: view.IsOfferChoice,
                hasThirdCandidate: hasThirdCandidate,
                safeDefaultOptionId: safeDefaultOptionId,
                legalOptionCount: view.Options.Count,
                legalCapabilities: legalCapabilities,
                cheatPointsBefore: view.CheatPoints,
                spentThisRoundBefore: captured.Opportunity.SpentThisRound,
                optionCost: plan.Option.Cost,
                authoritativeStateVersionAfter: checked((long)(nonModelResult.CommandVersion?.Value ?? nonModelResult.EvaluatedStateVersion.Value)),
                eventSeq: nonModelResult.LastEventSeq.HasValue ? checked((long)nonModelResult.LastEventSeq.Value.Value) : (long?)null,
                receiptStatus: nonModelResult.Receipt?.Status.ToString() ?? nonModelResult.Status.ToString(),
                replayed: nonModelResult.Replayed,
                isDefaultResolution: usedSafeDefaultFallback);
            if (cheatDatasetContext != null)
            {
                EmitCheatSubmissionDatasetTrace(
                    snapshot.RoomId,
                    snapshot.Phase.ToString(),
                    windowBinding.WindowKind,
                    windowBinding.WindowKey,
                    view,
                    plan,
                    nonModelResult,
                    plan.RequestId,
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    cheatDatasetContext);
            }

            return nonModelAccepted;
        }

        private async Task<bool> ExecuteFrozenCheatSubmissionAsync(
            FrozenAiSubmission frozen,
            TableSnapshot snapshot,
            AiCheatOpportunity view)
        {
            AiWindowBinding boundCheat = frozen.BoundIdentity;
            TableAiCheatPlan plan = frozen.CheatPlan!;
            int seat = boundCheat.Seat;

            TableOperationResult? preflightFailure = await PersistPendingAndRevalidateAsync(boundCheat).ConfigureAwait(false);
            if (preflightFailure != null)
            {
                bool definitivePreflight = IsDefinitiveOutcome(preflightFailure.Status);
                if (definitivePreflight)
                {
                    ClearFrozenAndPending(seat, boundCheat.WindowKind, frozen);
                }

                Observe(
                    view.RoundId,
                    seat,
                    snapshot.Phase,
                    (ulong)view.StateVersion,
                    "cheat-fallback",
                    plan.Option.OptionId,
                    plan.Option.CapabilityId,
                    "rejected",
                    preflightFailure.ReasonCode,
                    preflightFailure.Detail ?? string.Empty,
                    frozen.ObservedProfileId,
                    frozen.ObservedStrategyId,
                    controlEpoch: view.ControlEpoch,
                    recoveryGeneration: view.RecoveryGeneration,
                    decisionId: view.DecisionId ?? string.Empty,
                    requestId: plan.RequestId,
                    offerId: view.OfferId ?? string.Empty,
                    windowId: view.WindowId ?? string.Empty,
                    isOfferChoice: view.IsOfferChoice,
                    hasThirdCandidate: frozen.HasThirdCandidate,
                    safeDefaultOptionId: frozen.SafeDefaultOptionId,
                    legalOptionCount: view.Options.Count,
                    legalCapabilities: frozen.LegalKindsOrCapabilities,
                    cheatPointsBefore: view.CheatPoints,
                    spentThisRoundBefore: frozen.SpentThisRoundBefore,
                    optionCost: plan.Option.Cost,
                    receiptStatus: preflightFailure.Status.ToString(),
                    isDefaultResolution: frozen.UsedSafeDefaultFallback);
                AiCheatSubmitCompletedForTest?.Invoke(seat, view, preflightFailure);
                if (frozen.DatasetContext != null)
                {
                    EmitCheatSubmissionDatasetTrace(
                        snapshot.RoomId,
                        snapshot.Phase.ToString(),
                        boundCheat.WindowKind,
                        boundCheat.WindowKey,
                        view,
                        plan,
                        preflightFailure,
                        plan.RequestId,
                        frozen.ObservedProfileId,
                        frozen.ObservedStrategyId,
                        frozen.DatasetContext);
                }

                return !definitivePreflight;
            }

            (TableOperationResult result, bool definitiveResult) = await SubmitFrozenToActorAsync(
                    boundCheat,
                    frozen,
                    token => _actor.SubmitAiCheatAsync(plan, frozen.AllowTakeoverPaidCheats, token).AsTask())
                .ConfigureAwait(false);

            bool accepted = result.IsSuccess;
            AiCheatSubmitCompletedForTest?.Invoke(seat, view, result);
            Observe(
                view.RoundId,
                seat,
                snapshot.Phase,
                (ulong)view.StateVersion,
                accepted ? "cheat" : "cheat-fallback",
                plan.Option.OptionId,
                plan.Option.CapabilityId,
                accepted ? "accepted" : "rejected",
                result.ReasonCode,
                result.Detail ?? string.Empty,
                frozen.ObservedProfileId,
                frozen.ObservedStrategyId,
                controlEpoch: view.ControlEpoch,
                recoveryGeneration: view.RecoveryGeneration,
                decisionId: view.DecisionId ?? string.Empty,
                requestId: result.Receipt?.RequestId.Value ?? plan.RequestId,
                offerId: view.OfferId ?? string.Empty,
                windowId: view.WindowId ?? string.Empty,
                isOfferChoice: view.IsOfferChoice,
                hasThirdCandidate: frozen.HasThirdCandidate,
                safeDefaultOptionId: frozen.SafeDefaultOptionId,
                legalOptionCount: view.Options.Count,
                legalCapabilities: frozen.LegalKindsOrCapabilities,
                cheatPointsBefore: view.CheatPoints,
                spentThisRoundBefore: frozen.SpentThisRoundBefore,
                optionCost: plan.Option.Cost,
                authoritativeStateVersionAfter: checked((long)(result.CommandVersion?.Value ?? result.EvaluatedStateVersion.Value)),
                eventSeq: result.LastEventSeq.HasValue ? checked((long)result.LastEventSeq.Value.Value) : (long?)null,
                receiptStatus: result.Receipt?.Status.ToString() ?? result.Status.ToString(),
                replayed: result.Replayed,
                isDefaultResolution: frozen.UsedSafeDefaultFallback);
            if (frozen.DatasetContext != null)
            {
                EmitCheatSubmissionDatasetTrace(
                    snapshot.RoomId,
                    snapshot.Phase.ToString(),
                    boundCheat.WindowKind,
                    boundCheat.WindowKey,
                    view,
                    plan,
                    result,
                    result.Receipt?.RequestId.Value ?? plan.RequestId,
                    frozen.ObservedProfileId,
                    frozen.ObservedStrategyId,
                    frozen.DatasetContext);
            }

            return accepted || !definitiveResult;
        }

        private void ObserveCheatSkipOnce(
            TableSnapshot snapshot,
            int seat,
            AiCheatOpportunity view,
            int spentThisRound,
            SeatAiBinding binding,
            string legalCapabilities,
            string safeDefaultOptionId,
            bool hasThirdCandidate,
            string reasonCode,
            string detail)
        {
            string skipKey = view.RoundId + "/" +
                             view.StateVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                             snapshot.Phase.ToString() + "/" +
                             (view.IsOfferChoice ? "offer" : "act");
            if (string.Equals(_lastCheatSkipKeys[seat], skipKey, StringComparison.Ordinal))
            {
                return;
            }

            _lastCheatSkipKeys[seat] = skipKey;
            Observe(
                view.RoundId,
                seat,
                snapshot.Phase,
                (ulong)view.StateVersion,
                "cheat-skip",
                "none",
                "none",
                "skipped",
                reasonCode,
                detail,
                binding.Profile.ProfileId,
                binding.EffectiveStrategyId,
                controlEpoch: view.ControlEpoch,
                recoveryGeneration: view.RecoveryGeneration,
                decisionId: view.DecisionId ?? string.Empty,
                offerId: view.OfferId ?? string.Empty,
                windowId: view.WindowId ?? string.Empty,
                isOfferChoice: view.IsOfferChoice,
                hasThirdCandidate: hasThirdCandidate,
                safeDefaultOptionId: safeDefaultOptionId,
                legalOptionCount: view.Options.Count,
                legalCapabilities: legalCapabilities,
                cheatPointsBefore: view.CheatPoints,
                spentThisRoundBefore: spentThisRound,
                optionCost: 0,
                receiptStatus: "Skipped");
        }

        private void ObserveTickTimeouts(TableTickResult tickResult, TableSnapshot snapshot)
        {
            if ((_aiObserver == null && _datasetObserver == null) || tickResult.Entries.Count == 0)
            {
                return;
            }

            for (int i = 0; i < tickResult.Entries.Count; i++)
            {
                TableTickEntry entry = tickResult.Entries[i];
                if (entry.Kind != TickEntryKind.Timeout || entry.Transition == null)
                {
                    continue;
                }

                TableOperationResult transition = entry.Transition;
                if (!transition.IsSuccess && transition.Receipt == null)
                {
                    continue;
                }

                int seat = entry.Seat;
                SeatAiBinding? binding = seat is >= 0 and <= 3 ? GetActiveBinding(seat) : null;
                Observe(
                    snapshot.RoundId,
                    seat,
                    snapshot.Phase,
                    transition.EvaluatedStateVersion.Value,
                    "timeout-default",
                    entry.Action?.OptionId ?? "timeout-default",
                    entry.Action == null ? "cheat_offer" : "mahjong",
                    transition.IsSuccess ? "accepted" : "rejected",
                    transition.ReasonCode,
                    entry.Detail,
                    binding?.Profile.ProfileId ?? string.Empty,
                    binding?.EffectiveStrategyId ?? string.Empty,
                    controlEpoch: seat is >= 0 and <= 3 ? _controlEpochs[seat] : 0L,
                    recoveryGeneration: _actor.RecoveryGeneration,
                    decisionId: entry.DecisionId,
                    requestId: transition.Receipt?.RequestId.Value ?? string.Empty,
                    authoritativeStateVersionAfter: checked((long)(transition.CommandVersion?.Value ?? transition.EvaluatedStateVersion.Value)),
                    eventSeq: transition.LastEventSeq.HasValue ? checked((long)transition.LastEventSeq.Value.Value) : (long?)null,
                    receiptStatus: transition.Receipt?.Status.ToString() ?? transition.Status.ToString(),
                    replayed: transition.Replayed,
                    isDefaultResolution: true);

                if (IsDatasetSeatAuthorized(seat))
                {
                    bool isCheatOfferTimeout = entry.Action == null;
                    EmitDatasetWindowTrace(
                        roomId: snapshot.RoomId,
                        roundId: snapshot.RoundId,
                        seat: seat,
                        phase: snapshot.Phase.ToString(),
                        windowKind: isCheatOfferTimeout ? AiEncodingWindowKind.CheatPaidOffer : AiEncodingWindowKind.Ordinary,
                        actionHead: isCheatOfferTimeout ? "cheat" : "ordinary",
                        stateVersion: checked((long)transition.EvaluatedStateVersion.Value),
                        authoritativeStateVersionAfter: checked((long)(transition.CommandVersion?.Value ?? transition.EvaluatedStateVersion.Value)),
                        eventSeq: transition.LastEventSeq.HasValue ? checked((long)transition.LastEventSeq.Value.Value) : (long?)null,
                        controlEpoch: _controlEpochs[seat],
                        recoveryGeneration: _actor.RecoveryGeneration,
                        decisionId: entry.DecisionId,
                        offerId: string.Empty,
                        windowId: string.Empty,
                        requestId: transition.Receipt?.RequestId.Value ?? string.Empty,
                        windowKey: string.Empty,
                        binding: binding,
                        observedProfileId: binding?.Profile.ProfileId ?? string.Empty,
                        observedStrategyId: binding?.EffectiveStrategyId ?? string.Empty,
                        legalOptionCount: 0,
                        selectedIndex: -1,
                        selectedOptionId: entry.Action?.OptionId ?? "timeout-default",
                        selectedCapabilityId: isCheatOfferTimeout ? "cheat_offer" : "mahjong",
                        optionCost: 0,
                        decisionStatus: "authoritative_timeout",
                        authoritativeAccepted: false,
                        receiptStatus: transition.Receipt?.Status.ToString() ?? transition.Status.ToString(),
                        replayed: transition.Replayed,
                        reasonCode: transition.ReasonCode,
                        fallbackReasonCode: "AUTHORITATIVE_TIMEOUT",
                        isFallback: true,
                        isSoftTimeout: false,
                        isAuthoritativeTimeout: true,
                        isRejected: false,
                        isCapacityOverflow: false,
                        behaviorLogProb: null,
                        valueEstimate: null,
                        inputs: null);
                }
            }
        }

        private static string SummarizeCheatCapabilities(IReadOnlyList<AiCheatOption> options)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < options.Count; i++)
            {
                string cap = options[i].CapabilityId;
                counts.TryGetValue(cap, out int current);
                counts[cap] = current + 1;
            }

            return string.Join(
                ",",
                counts.Select(kvp => kvp.Key + ":" + kvp.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        private static string FindSafeDefaultOptionId(IReadOnlyList<AiCheatOption> options)
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i].IsSafeDefault)
                {
                    return options[i].OptionId;
                }
            }

            return string.Empty;
        }

        private static string SummarizeOrdinaryCapabilities(IReadOnlyList<LegalActionOption> candidates)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < candidates.Count; i++)
            {
                string kind = candidates[i].Kind.ToString();
                counts.TryGetValue(kind, out int current);
                counts[kind] = current + 1;
            }

            return string.Join(
                ",",
                counts.Select(kvp => kvp.Key + ":" + kvp.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        private void Observe(
            TableSnapshot snapshot,
            int seat,
            string kind,
            string optionId,
            string capabilityId,
            string status,
            string reasonCode,
            string detail,
            string profileId = "",
            string strategyId = "",
            long controlEpoch = 0L,
            long recoveryGeneration = 0L,
            string decisionId = "",
            string requestId = "",
            string offerId = "",
            string windowId = "",
            bool isOfferChoice = false,
            bool hasThirdCandidate = false,
            string safeDefaultOptionId = "",
            int legalOptionCount = 0,
            string legalCapabilities = "",
            int? cheatPointsBefore = null,
            int? spentThisRoundBefore = null,
            int? optionCost = null,
            long? authoritativeStateVersionAfter = null,
            long? eventSeq = null,
            string receiptStatus = "",
            bool replayed = false,
            bool isDefaultResolution = false)
        {
            Observe(
                snapshot.RoundId,
                seat,
                snapshot.Phase,
                snapshot.StateVersion.Value,
                kind,
                optionId,
                capabilityId,
                status,
                reasonCode,
                detail,
                profileId,
                strategyId,
                controlEpoch,
                recoveryGeneration,
                decisionId,
                requestId,
                offerId,
                windowId,
                isOfferChoice,
                hasThirdCandidate,
                safeDefaultOptionId,
                legalOptionCount,
                legalCapabilities,
                cheatPointsBefore,
                spentThisRoundBefore,
                optionCost,
                authoritativeStateVersionAfter,
                eventSeq,
                receiptStatus,
                replayed,
                isDefaultResolution);
        }

        private void Observe(
            string roundId,
            int seat,
            RoundPhase phase,
            ulong stateVersion,
            string kind,
            string optionId,
            string capabilityId,
            string status,
            string reasonCode,
            string detail,
            string profileId = "",
            string strategyId = "",
            long controlEpoch = 0L,
            long recoveryGeneration = 0L,
            string decisionId = "",
            string requestId = "",
            string offerId = "",
            string windowId = "",
            bool isOfferChoice = false,
            bool hasThirdCandidate = false,
            string safeDefaultOptionId = "",
            int legalOptionCount = 0,
            string legalCapabilities = "",
            int? cheatPointsBefore = null,
            int? spentThisRoundBefore = null,
            int? optionCost = null,
            long? authoritativeStateVersionAfter = null,
            long? eventSeq = null,
            string receiptStatus = "",
            bool replayed = false,
            bool isDefaultResolution = false)
        {
            if (_aiObserver == null)
            {
                return;
            }

            _aiObserver.OnDecision(new LocalAiDecisionRecord(
                roundId,
                seat,
                phase.ToString(),
                kind,
                optionId,
                capabilityId,
                status,
                reasonCode ?? string.Empty,
                detail ?? string.Empty,
                checked((long)stateVersion),
                profileId,
                strategyId,
                controlEpoch,
                recoveryGeneration,
                decisionId,
                requestId,
                offerId,
                windowId,
                isOfferChoice,
                hasThirdCandidate,
                safeDefaultOptionId,
                legalOptionCount,
                legalCapabilities,
                cheatPointsBefore,
                spentThisRoundBefore,
                optionCost,
                authoritativeStateVersionAfter,
                eventSeq,
                receiptStatus,
                replayed,
                isDefaultResolution));
        }

        private async Task CompleteAiDecisionAsync(int seat)
        {
            long windowStart = Stopwatch.GetTimestamp();
            TableAiObservationResult captured = await _actor.CaptureAiObservationAsync(seat, _stop.Token)
                .ConfigureAwait(false);
            double captureMs = (Stopwatch.GetTimestamp() - windowStart) * 1000.0 / Stopwatch.Frequency;
            if (!captured.IsCaptured || captured.Observation == null)
            {
                return;
            }

            long frozenStart = Stopwatch.GetTimestamp();
            Mahjong.Ai.AiObservation observation = captured.Observation;
            string legalKinds = SummarizeOrdinaryCapabilities(observation.LegalActions);
            LegalActionOption? chosen = null;

            SeatAiBinding binding = GetActiveBinding(seat);
            string observedProfileId = binding.Profile.ProfileId;
            string observedStrategyId = StrategyForTest?.AlgorithmId ?? binding.EffectiveStrategyId;
            AiWindowBinding ordinaryBinding = AiWindowBinding.FromObservation(captured);
            WindowTimingCapture? timingCapture = _timingObserver != null
                ? new WindowTimingCapture(
                    windowStart,
                    captureMs,
                    observedProfileId,
                    observedStrategyId,
                    ordinaryBinding.EffectiveDeadlineMillis)
                : null;
            bool captureDataset = IsDatasetSeatAuthorized(seat);
            bool datasetIsFallback = binding.IsDegradedFallback;
            bool datasetIsSoftTimeout = false;
            string datasetFallbackReason = binding.FallbackReason;
            int? datasetModelSlot = null;
            float? datasetBehaviorLogProb = null;
            float? datasetValueEstimate = null;
            AiEncodedInputsSnapshot? datasetInputs = null;
            bool datasetInputsOverflow = false;
            string ordinaryWindowKey = ordinaryBinding.WindowKey;

            AiWindowBinding? modelWindowBinding = null;
            if (StrategyForTest == null && binding.UsesModelInference && _scheduler != null)
            {
                modelWindowBinding = ordinaryBinding;
                (bool blockedOrHandled, FrozenAiSubmission? retryOrdinaryFrozen) = await ReconcileSeatPendingForOrdinaryAsync(
                    seat,
                    modelWindowBinding,
                    observation,
                    captured.RecoveryGeneration,
                    binding,
                    legalKinds).ConfigureAwait(false);
                if (blockedOrHandled)
                {
                    _lastDecisionKeys[seat] = string.Empty;
                    return;
                }

                retryOrdinaryFrozen ??= PeekFrozenRetry(seat, modelWindowBinding.WindowKind);
                if (retryOrdinaryFrozen != null)
                {
                    if (!MatchesFrozenWindow(retryOrdinaryFrozen.BoundIdentity, modelWindowBinding) ||
                        IsWindowPastAuthoritativeDeadline(modelWindowBinding))
                    {
                        ClearFrozenAndPending(seat, modelWindowBinding.WindowKind, retryOrdinaryFrozen);
                        _lastDecisionKeys[seat] = string.Empty;
                        return;
                    }

                    if (retryOrdinaryFrozen.MayHaveReachedActor)
                    {
                        _lastDecisionKeys[seat] = string.Empty;
                        return;
                    }

                    await ExecuteFrozenOrdinarySubmissionAsync(retryOrdinaryFrozen, observation).ConfigureAwait(false);
                    _lastDecisionKeys[seat] = string.Empty;
                    return;
                }

                if (!_scheduler.TryBeginWindowEvaluation(modelWindowBinding.WindowKey))
                {
                    return;
                }

                long evalStart = Stopwatch.GetTimestamp();
                AiScheduledOrdinaryOutcome scheduledOutcome = await _scheduler.EvaluateOrdinaryAsync(
                    captured,
                    modelWindowBinding,
                    binding.Profile,
                    obs => SelectFallbackOrdinaryAction(obs, binding, observedProfileId, observedStrategyId, captured.RecoveryGeneration, legalKinds)!,
                    _stop.Token,
                    captureDataset).ConfigureAwait(false);
                double evalMs = (Stopwatch.GetTimestamp() - evalStart) * 1000.0 / Stopwatch.Frequency;
                LastEvalWallMsForTest = evalMs;
                if (timingCapture != null)
                {
                    timingCapture.SchedulerEvaluateMs = evalMs;
                    timingCapture.EncodeMs = scheduledOutcome.EncodeMs;
                    timingCapture.InferenceRunMs = scheduledOutcome.InferenceRunMs;
                    timingCapture.DecodeMs = scheduledOutcome.DecodeAndResolveMs;
                }
                datasetInputs = scheduledOutcome.CapturedInputs;

                if (scheduledOutcome.Kind == AiScheduledDecisionKind.AuthoritativeDeadlineReached ||
                    scheduledOutcome.Kind == AiScheduledDecisionKind.Invalidated)
                {
                    bool authTimeout = scheduledOutcome.Kind == AiScheduledDecisionKind.AuthoritativeDeadlineReached;
                    if (timingCapture != null)
                    {
                        timingCapture.FrozenToCandidateMs = (Stopwatch.GetTimestamp() - frozenStart) * 1000.0 / Stopwatch.Frequency;
                        timingCapture.PolicyKind = authTimeout ? "authoritative_timeout" : "invalidated";
                        timingCapture.IsFallback = authTimeout;
                        timingCapture.IsAuthoritativeTimeout = authTimeout;
                        timingCapture.ReasonCode = scheduledOutcome.ReasonCode;
                        EmitWindowTiming(observation, timingCapture, null, string.Empty);
                    }
                    if (captureDataset)
                    {
                        if (datasetInputs == null)
                        {
                            (datasetInputs, datasetInputsOverflow, _) = EncodeOrdinaryDatasetSnapshot(
                                observation,
                                captured.EncodingContext,
                                binding.Profile.Style);
                        }

                        EmitDatasetWindowTrace(
                            roomId: observation.SessionId,
                            roundId: observation.RoundId,
                            seat: seat,
                            phase: observation.Phase.ToString(),
                            windowKind: AiEncodingWindowKind.Ordinary,
                            actionHead: "ordinary",
                            stateVersion: observation.StateVersion,
                            authoritativeStateVersionAfter: null,
                            eventSeq: null,
                            controlEpoch: observation.ControlEpoch,
                            recoveryGeneration: captured.RecoveryGeneration,
                            decisionId: observation.DecisionKey.DecisionId,
                            offerId: string.Empty,
                            windowId: string.Empty,
                            requestId: string.Empty,
                            windowKey: modelWindowBinding.WindowKey,
                            binding: binding,
                            observedProfileId: observedProfileId,
                            observedStrategyId: observedStrategyId,
                            legalOptionCount: observation.LegalActions.Count,
                            selectedIndex: -1,
                            selectedOptionId: string.Empty,
                            selectedCapabilityId: string.Empty,
                            optionCost: 0,
                            decisionStatus: authTimeout ? "authoritative_timeout" : "invalidated",
                            authoritativeAccepted: false,
                            receiptStatus: authTimeout ? "AuthoritativeTimeout" : "Invalidated",
                            replayed: false,
                            reasonCode: scheduledOutcome.ReasonCode,
                            fallbackReasonCode: scheduledOutcome.ReasonCode,
                            isFallback: authTimeout,
                            isSoftTimeout: false,
                            isAuthoritativeTimeout: authTimeout,
                            isRejected: false,
                            isCapacityOverflow: datasetInputsOverflow,
                            behaviorLogProb: null,
                            valueEstimate: null,
                            inputs: datasetInputs);
                    }

                    _lastDecisionKeys[seat] = string.Empty;
                    return;
                }

                chosen = scheduledOutcome.Option;
                if (timingCapture != null)
                {
                    timingCapture.FrozenToCandidateMs = (Stopwatch.GetTimestamp() - frozenStart) * 1000.0 / Stopwatch.Frequency;
                    timingCapture.IsFallback = scheduledOutcome.IsFallback;
                    timingCapture.IsSoftTimeout = scheduledOutcome.IsFallback && string.Equals(scheduledOutcome.ReasonCode, "SOFT_TIMEOUT", StringComparison.Ordinal);
                    timingCapture.PolicyKind = scheduledOutcome.IsFallback ? "fallback" : "model";
                    timingCapture.ReasonCode = scheduledOutcome.ReasonCode;
                }
                if (scheduledOutcome.IsFallback)
                {
                    datasetIsFallback = true;
                    datasetIsSoftTimeout = string.Equals(scheduledOutcome.ReasonCode, "SOFT_TIMEOUT", StringComparison.Ordinal);
                    datasetFallbackReason = scheduledOutcome.ReasonCode;
                    Observe(
                        observation.RoundId,
                        seat,
                        observation.Phase,
                        (ulong)observation.StateVersion,
                        "ordinary-fallback",
                        chosen?.OptionId ?? string.Empty,
                        "mahjong",
                        "fallback",
                        scheduledOutcome.ReasonCode,
                        scheduledOutcome.Detail,
                        observedProfileId,
                        observedStrategyId,
                        controlEpoch: observation.ControlEpoch,
                        recoveryGeneration: captured.RecoveryGeneration,
                        decisionId: observation.DecisionKey.DecisionId,
                        legalOptionCount: observation.LegalActions.Count,
                        legalCapabilities: legalKinds,
                        receiptStatus: "Fallback",
                        isDefaultResolution: true);
                }
                else
                {
                    datasetModelSlot = scheduledOutcome.SelectedSlot;
                    datasetBehaviorLogProb = scheduledOutcome.BehaviorLogProb;
                    datasetValueEstimate = scheduledOutcome.ValueEstimate;
                }
            }
            else
            {
                chosen = SelectFallbackOrdinaryAction(
                    observation,
                    binding,
                    observedProfileId,
                    observedStrategyId,
                    captured.RecoveryGeneration,
                    legalKinds,
                    StrategyForTest,
                    reason =>
                    {
                        datasetIsFallback = true;
                        datasetFallbackReason = reason;
                    });
                if (timingCapture != null)
                {
                    timingCapture.FrozenToCandidateMs = (Stopwatch.GetTimestamp() - frozenStart) * 1000.0 / Stopwatch.Frequency;
                    timingCapture.IsFallback = binding.IsDegradedFallback || datasetIsFallback;
                    timingCapture.PolicyKind = binding.IsDegradedFallback ? "degraded_basic" : "basic";
                    timingCapture.ReasonCode = datasetFallbackReason;
                }
            }

            if (chosen == null)
            {
                return;
            }

            if (captureDataset && datasetInputs == null)
            {
                string encErr;
                (datasetInputs, datasetInputsOverflow, encErr) = EncodeOrdinaryDatasetSnapshot(
                    observation,
                    captured.EncodingContext,
                    binding.Profile.Style);
                if (datasetInputsOverflow)
                {
                    datasetIsFallback = true;
                    datasetFallbackReason = string.IsNullOrEmpty(datasetFallbackReason) ? encErr : datasetFallbackReason;
                }
            }

            int ordinarySelectedIndex = datasetModelSlot ?? FindOrdinaryOptionIndex(observation.LegalActions, chosen);
            if (datasetInputsOverflow || ordinarySelectedIndex >= AiFeatureEncoder.OrdinaryMaxActions)
            {
                ordinarySelectedIndex = -1;
            }

            DatasetFrozenTraceContext? ordinaryDatasetContext = captureDataset
                ? new DatasetFrozenTraceContext(
                    binding,
                    datasetInputs,
                    datasetInputsOverflow,
                    ordinarySelectedIndex,
                    datasetIsFallback,
                    datasetIsSoftTimeout,
                    datasetFallbackReason,
                    datasetBehaviorLogProb,
                    datasetValueEstimate)
                : null;

            var intent = new Mahjong.Ai.CommandIntent(observation, chosen, "local-ai", 1);
            _ = new Mahjong.Ai.AiDecision(observation, intent, 1.0d);

            AiDecisionChosenForTest?.Invoke(seat, observation, chosen);
            Observe(
                observation.RoundId,
                seat,
                observation.Phase,
                (ulong)observation.StateVersion,
                "ordinary",
                chosen.OptionId ?? chosen.Kind.ToString(),
                "mahjong",
                "selected",
                string.Empty,
                string.Empty,
                observedProfileId,
                observedStrategyId,
                controlEpoch: observation.ControlEpoch,
                recoveryGeneration: captured.RecoveryGeneration,
                decisionId: observation.DecisionKey.DecisionId,
                legalOptionCount: observation.LegalActions.Count,
                legalCapabilities: legalKinds);

            if (BeforeAiSubmitForTest != null)
            {
                await BeforeAiSubmitForTest(seat, observation).ConfigureAwait(false);
            }

            RoundStateMachine round = _actor.GetRoundStateForHost();
            string roundId = observation.RoundId;
            RoundCommand? command = null;
            TableOperationResult? submitResult = null;
            string submittedRequestId = string.Empty;
            switch (chosen.Kind)
            {
                case LegalActionKind.Discard when chosen.Tile.HasValue:
                {
                    IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForDiscard(
                        round,
                        seat,
                        chosen.Tile.Value,
                        _temporaryFuriten,
                        _riichiFuriten);
                    command = RoundCommand.Discard(roundId, seat, chosen.Tile.Value, eligible);
                    break;
                }
                case LegalActionKind.Riichi when chosen.Tile.HasValue:
                {
                    IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForDiscard(
                        round,
                        seat,
                        chosen.Tile.Value,
                        _temporaryFuriten,
                        _riichiFuriten);
                    command = RoundCommand.Riichi(roundId, seat, chosen.Tile.Value, eligible);
                    break;
                }
                case LegalActionKind.Pass:
                    command = RoundCommand.Pass(roundId, seat);
                    break;
                case LegalActionKind.Draw:
                    command = RoundCommand.Draw(roundId, seat);
                    break;
                case LegalActionKind.Chi when chosen.Tiles.Count == 3:
                    command = RoundCommand.Chi(roundId, seat, chosen.Tiles[0], chosen.Tiles[1], chosen.Tiles[2]);
                    break;
                case LegalActionKind.Pon when chosen.Tiles.Count == 3:
                    command = RoundCommand.Pon(roundId, seat, chosen.Tiles[0], chosen.Tiles[1], chosen.Tiles[2]);
                    break;
                case LegalActionKind.Kan when chosen.OptionId != null &&
                    chosen.OptionId.StartsWith("closed-kan", StringComparison.Ordinal) &&
                    chosen.Tiles.Count == 4:
                    command = RoundCommand.ClosedKan(
                        roundId, seat, chosen.Tiles[0], chosen.Tiles[1], chosen.Tiles[2], chosen.Tiles[3]);
                    break;
                case LegalActionKind.Kan when chosen.OptionId != null &&
                    chosen.OptionId.StartsWith("open-kan", StringComparison.Ordinal) &&
                    chosen.Tiles.Count == 4:
                    command = RoundCommand.OpenKan(
                        roundId, seat, chosen.Tiles[0], chosen.Tiles[1], chosen.Tiles[2], chosen.Tiles[3]);
                    break;
                case LegalActionKind.Kan when chosen.OptionId != null &&
                    chosen.OptionId.StartsWith("added-kan", StringComparison.Ordinal) &&
                    chosen.Tile.HasValue:
                {
                    IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForAddedKan(
                        round,
                        seat,
                        chosen.Tile.Value,
                        _temporaryFuriten,
                        _riichiFuriten);
                    command = RoundCommand.AddedKan(roundId, seat, chosen.Tile.Value, eligible);
                    break;
                }
                case LegalActionKind.Tsumo:
                    if (modelWindowBinding != null)
                    {
                        await FreezeAndExecuteSettlementAsync(
                            captured, modelWindowBinding, binding, observedProfileId, observedStrategyId, legalKinds, chosen,
                            TableSettlementAction.Tsumo, abortiveReason: null, ordinaryDatasetContext, timingCapture).ConfigureAwait(false);
                        _lastDecisionKeys[seat] = string.Empty;
                        return;
                    }

                    (submitResult, submittedRequestId) = await SubmitCapturedSettlementWithIdAsync(
                            captured, TableSettlementAction.Tsumo, abortiveReason: null, null, timingCapture)
                        .ConfigureAwait(false);
                    break;
                case LegalActionKind.Ron:
                    if (modelWindowBinding != null)
                    {
                        await FreezeAndExecuteSettlementAsync(
                            captured, modelWindowBinding, binding, observedProfileId, observedStrategyId, legalKinds, chosen,
                            TableSettlementAction.Ron, abortiveReason: null, ordinaryDatasetContext, timingCapture).ConfigureAwait(false);
                        _lastDecisionKeys[seat] = string.Empty;
                        return;
                    }

                    (submitResult, submittedRequestId) = await SubmitCapturedSettlementWithIdAsync(
                            captured, TableSettlementAction.Ron, abortiveReason: null, null, timingCapture)
                        .ConfigureAwait(false);
                    break;
                case LegalActionKind.Other when observation.BasicContext != null &&
                    observation.BasicContext.TryGetFacts(chosen, out BasicCandidateFacts otherFacts) &&
                    otherFacts.AbortiveDraw == BasicAbortiveDrawKind.NineTerminals:
                    if (modelWindowBinding != null)
                    {
                        await FreezeAndExecuteSettlementAsync(
                            captured, modelWindowBinding, binding, observedProfileId, observedStrategyId, legalKinds, chosen,
                            TableSettlementAction.AbortiveDraw, SettlementAbortiveDrawReason.NineTerminals, ordinaryDatasetContext, timingCapture).ConfigureAwait(false);
                        _lastDecisionKeys[seat] = string.Empty;
                        return;
                    }

                    (submitResult, submittedRequestId) = await SubmitCapturedSettlementWithIdAsync(
                            captured,
                            TableSettlementAction.AbortiveDraw,
                            SettlementAbortiveDrawReason.NineTerminals,
                            null,
                            timingCapture)
                        .ConfigureAwait(false);
                    break;
            }

            if (command != null)
            {
                if (modelWindowBinding != null)
                {
                    FrozenAiSubmission frozenOrd = BuildFrozenOrdinaryCommandSubmission(
                        captured,
                        command,
                        CapturedCommandApi(chosen),
                        modelWindowBinding,
                        binding,
                        observedProfileId,
                        observedStrategyId,
                        legalKinds,
                        chosen,
                        ordinaryDatasetContext,
                        timingCapture);
                    SaveFrozenRetry(frozenOrd);
                    await ExecuteFrozenOrdinarySubmissionAsync(frozenOrd, observation).ConfigureAwait(false);
                    _lastDecisionKeys[seat] = string.Empty;
                    return;
                }

                (submitResult, submittedRequestId) = await SubmitCapturedAiCommandWithIdAsync(
                        captured,
                        command,
                        CapturedCommandApi(chosen),
                        null,
                        timingCapture)
                    .ConfigureAwait(false);
            }

            if (submitResult != null)
            {
                if (timingCapture != null)
                {
                    EmitWindowTiming(observation, timingCapture, submitResult, submitResult.Receipt?.RequestId.Value ?? submittedRequestId);
                }
                AiSubmitCompletedForTest?.Invoke(seat, observation, submitResult);
                bool accepted = submitResult.IsSuccess;
                Observe(
                    observation.RoundId,
                    seat,
                    observation.Phase,
                    (ulong)observation.StateVersion,
                    accepted ? "ordinary" : "ordinary-rejected",
                    chosen.OptionId ?? chosen.Kind.ToString(),
                    "mahjong",
                    accepted ? "accepted" : "rejected",
                    submitResult.ReasonCode,
                    submitResult.Detail ?? string.Empty,
                    observedProfileId,
                    observedStrategyId,
                    controlEpoch: observation.ControlEpoch,
                    recoveryGeneration: captured.RecoveryGeneration,
                    decisionId: observation.DecisionKey.DecisionId,
                    requestId: submitResult.Receipt?.RequestId.Value ?? submittedRequestId,
                    legalOptionCount: observation.LegalActions.Count,
                    legalCapabilities: legalKinds,
                    authoritativeStateVersionAfter: checked((long)(submitResult.CommandVersion?.Value ?? submitResult.EvaluatedStateVersion.Value)),
                    eventSeq: submitResult.LastEventSeq.HasValue ? checked((long)submitResult.LastEventSeq.Value.Value) : (long?)null,
                    receiptStatus: submitResult.Receipt?.Status.ToString() ?? submitResult.Status.ToString(),
                    replayed: submitResult.Replayed);
                if (ordinaryDatasetContext != null)
                {
                    EmitOrdinarySubmissionDatasetTrace(
                        observation,
                        captured.RecoveryGeneration,
                        ordinaryWindowKey,
                        chosen,
                        submitResult,
                        submitResult.Receipt?.RequestId.Value ?? submittedRequestId,
                        observedProfileId,
                        observedStrategyId,
                        ordinaryDatasetContext);
                }
            }

            _lastDecisionKeys[seat] = string.Empty;
        }

        private static string CapturedCommandApi(LegalActionOption chosen)
        {
            switch (chosen.Kind)
            {
                case LegalActionKind.Discard:
                    return "AI_DISCARD";
                case LegalActionKind.Riichi:
                    return "AI_RIICHI";
                case LegalActionKind.Pass:
                    return "AI_PASS";
                case LegalActionKind.Draw:
                    return "AI_DRAW";
                case LegalActionKind.Chi:
                    return "AI_CHI";
                case LegalActionKind.Pon:
                    return "AI_PON";
                case LegalActionKind.Kan when chosen.OptionId != null &&
                    chosen.OptionId.StartsWith("closed-kan", StringComparison.Ordinal):
                    return "AI_CLOSED_KAN";
                case LegalActionKind.Kan when chosen.OptionId != null &&
                    chosen.OptionId.StartsWith("open-kan", StringComparison.Ordinal):
                    return "AI_OPEN_KAN";
                case LegalActionKind.Kan when chosen.OptionId != null &&
                    chosen.OptionId.StartsWith("added-kan", StringComparison.Ordinal):
                    return "AI_ADDED_KAN";
                default:
                    return "AI_" + chosen.Kind.ToString().ToUpperInvariant();
            }
        }

        private static TableCommandEnvelope BuildCapturedAiCommandEnvelope(
            TableAiObservationResult captured,
            RoundCommand command,
            string api,
            RequestScopeId scopeId,
            long requestNumber,
            out RequestId reqId,
            out TablePayloadSha256 payloadSha)
        {
            Mahjong.Ai.AiObservation observation = captured.Observation!;
            var decisionId = new DecisionId(observation.DecisionKey.DecisionId);
            string requestId = "local-ai-" + requestNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            byte[] business = System.Text.Encoding.UTF8.GetBytes(
                api + "|" + requestId + "|" + observation.RoundId + "|" + observation.StateVersion +
                "|" + observation.Seat + "|" + command.Action + "|" +
                (command.Tile?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-") + "|" +
                (command.MeldTiles == null || command.MeldTiles.Count == 0
                    ? "-"
                    : string.Join(",", command.MeldTiles.Select(t => t.Value))));
            payloadSha = TablePayloadSha256.Compute(business);
            reqId = new RequestId(requestId);
            return new TableCommandEnvelope(
                command,
                reqId,
                new StateVersion((ulong)observation.StateVersion),
                captured.OwnerEpoch,
                new ControlEpoch(unchecked((ulong)observation.ControlEpoch)),
                decisionId,
                captured.RecoveryGeneration,
                scopeId,
                api,
                payloadSha,
                observation.DecisionDeadlineMillis);
        }

        private static TableSettlementRequest BuildCapturedSettlementRequest(
            TableAiObservationResult captured,
            TableSettlementAction action,
            SettlementAbortiveDrawReason? abortiveReason,
            RequestScopeId scopeId,
            long requestNumber,
            out RequestId reqId,
            out string api,
            out TablePayloadSha256 payloadSha)
        {
            Mahjong.Ai.AiObservation observation = captured.Observation!;
            var decisionId = new DecisionId(observation.DecisionKey.DecisionId);
            string requestId = "local-ai-settle-" + requestNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            api = action == TableSettlementAction.Tsumo
                ? "AI_TSUMO"
                : action == TableSettlementAction.Ron
                    ? "AI_RON"
                    : "AI_ABORTIVE_DRAW";
            byte[] business = System.Text.Encoding.UTF8.GetBytes(
                api + "|" + requestId + "|" + observation.RoundId + "|" + observation.StateVersion +
                "|" + observation.Seat + "|" + (abortiveReason?.ToString() ?? "-"));
            payloadSha = TablePayloadSha256.Compute(business);
            reqId = new RequestId(requestId);
            return new TableSettlementRequest(
                new TableSettlementIntent(observation.RoundId, action, observation.Seat, abortiveReason),
                reqId,
                new StateVersion((ulong)observation.StateVersion),
                captured.OwnerEpoch,
                new ControlEpoch(unchecked((ulong)observation.ControlEpoch)),
                decisionId,
                captured.RecoveryGeneration,
                scopeId,
                api,
                payloadSha,
                observation.DecisionDeadlineMillis);
        }

        private FrozenAiSubmission BuildFrozenOrdinaryCommandSubmission(
            TableAiObservationResult captured,
            RoundCommand command,
            string api,
            AiWindowBinding windowBinding,
            SeatAiBinding seatBinding,
            string observedProfileId,
            string observedStrategyId,
            string legalKinds,
            LegalActionOption chosen,
            DatasetFrozenTraceContext? datasetContext = null,
            WindowTimingCapture? timingCapture = null)
        {
            Mahjong.Ai.AiObservation observation = captured.Observation!;
            TableCommandEnvelope envelope = BuildCapturedAiCommandEnvelope(
                captured,
                command,
                api,
                _scopes[observation.Seat],
                Interlocked.Increment(ref _requestCounter),
                out RequestId reqId,
                out TablePayloadSha256 payloadSha);
            AiWindowBinding bound = windowBinding.WithRequestIdentity(_scopes[observation.Seat], reqId, api, payloadSha);
            return new FrozenAiSubmission(
                bound,
                seatBinding,
                observedProfileId,
                observedStrategyId,
                captured.RecoveryGeneration,
                legalKinds,
                commandEnvelope: envelope,
                ordinaryOption: chosen,
                ordinaryObservation: observation,
                datasetContext: datasetContext,
                timingCapture: timingCapture);
        }

        private Task FreezeAndExecuteSettlementAsync(
            TableAiObservationResult captured,
            AiWindowBinding windowBinding,
            SeatAiBinding seatBinding,
            string observedProfileId,
            string observedStrategyId,
            string legalKinds,
            LegalActionOption chosen,
            TableSettlementAction action,
            SettlementAbortiveDrawReason? abortiveReason,
            DatasetFrozenTraceContext? datasetContext = null,
            WindowTimingCapture? timingCapture = null)
        {
            Mahjong.Ai.AiObservation observation = captured.Observation!;
            TableSettlementRequest request = BuildCapturedSettlementRequest(
                captured,
                action,
                abortiveReason,
                _scopes[observation.Seat],
                Interlocked.Increment(ref _requestCounter),
                out RequestId reqId,
                out string api,
                out TablePayloadSha256 payloadSha);
            AiWindowBinding bound = windowBinding.WithRequestIdentity(_scopes[observation.Seat], reqId, api, payloadSha);
            var frozen = new FrozenAiSubmission(
                bound,
                seatBinding,
                observedProfileId,
                observedStrategyId,
                captured.RecoveryGeneration,
                legalKinds,
                settlementRequest: request,
                ordinaryOption: chosen,
                ordinaryObservation: observation,
                datasetContext: datasetContext,
                timingCapture: timingCapture);
            SaveFrozenRetry(frozen);
            return ExecuteFrozenOrdinarySubmissionAsync(frozen, observation);
        }

        private async Task ExecuteFrozenOrdinarySubmissionAsync(
            FrozenAiSubmission frozen,
            Mahjong.Ai.AiObservation currentObservation)
        {
            AiWindowBinding bound = frozen.BoundIdentity;
            int seat = bound.Seat;
            string submittedRequestId = bound.RequestId?.Value ?? string.Empty;
            LegalActionOption chosen = frozen.OrdinaryOption!;

            TableOperationResult submitResult;
            TableOperationResult? preflightFailure = await PersistPendingAndRevalidateAsync(bound, frozen.TimingCapture).ConfigureAwait(false);
            if (preflightFailure != null)
            {
                if (IsDefinitiveOutcome(preflightFailure.Status))
                {
                    ClearFrozenAndPending(seat, bound.WindowKind, frozen, frozen.TimingCapture);
                }

                submitResult = preflightFailure;
            }
            else
            {
                (submitResult, _) = await SubmitFrozenToActorAsync(
                        bound,
                        frozen,
                        token => (frozen.SettlementRequest != null
                            ? _actor.SubmitSettlementAsync(frozen.SettlementRequest, token)
                            : _actor.SubmitAsync(frozen.CommandEnvelope!, token)).AsTask())
                    .ConfigureAwait(false);
            }

            if (frozen.TimingCapture != null)
            {
                EmitWindowTiming(currentObservation, frozen.TimingCapture, submitResult, submitResult.Receipt?.RequestId.Value ?? submittedRequestId);
            }

            AiSubmitCompletedForTest?.Invoke(seat, currentObservation, submitResult);
            bool accepted = submitResult.IsSuccess;
            Observe(
                currentObservation.RoundId,
                seat,
                currentObservation.Phase,
                (ulong)currentObservation.StateVersion,
                accepted ? "ordinary" : "ordinary-rejected",
                chosen.OptionId ?? chosen.Kind.ToString(),
                "mahjong",
                accepted ? "accepted" : "rejected",
                submitResult.ReasonCode,
                submitResult.Detail ?? string.Empty,
                frozen.ObservedProfileId,
                frozen.ObservedStrategyId,
                controlEpoch: currentObservation.ControlEpoch,
                recoveryGeneration: frozen.RecoveryGeneration,
                decisionId: currentObservation.DecisionKey.DecisionId,
                requestId: submitResult.Receipt?.RequestId.Value ?? submittedRequestId,
                legalOptionCount: currentObservation.LegalActions.Count,
                legalCapabilities: frozen.LegalKindsOrCapabilities,
                authoritativeStateVersionAfter: checked((long)(submitResult.CommandVersion?.Value ?? submitResult.EvaluatedStateVersion.Value)),
                eventSeq: submitResult.LastEventSeq.HasValue ? checked((long)submitResult.LastEventSeq.Value.Value) : (long?)null,
                receiptStatus: submitResult.Receipt?.Status.ToString() ?? submitResult.Status.ToString(),
                replayed: submitResult.Replayed);
            if (frozen.DatasetContext != null)
            {
                LocalAiDatasetActionEvidence actionEvidence = BuildAuthorizedOrdinaryActionEvidence(frozen, currentObservation);
                EmitOrdinarySubmissionDatasetTrace(
                    currentObservation,
                    frozen.RecoveryGeneration,
                    bound.WindowKey,
                    chosen,
                    submitResult,
                    submitResult.Receipt?.RequestId.Value ?? submittedRequestId,
                    frozen.ObservedProfileId,
                    frozen.ObservedStrategyId,
                    frozen.DatasetContext,
                    actionEvidence);
            }
        }

        private async Task<(TableOperationResult Result, string RequestId)> SubmitCapturedAiCommandWithIdAsync(
            TableAiObservationResult captured,
            RoundCommand command,
            string api,
            AiWindowBinding? windowBinding = null,
            WindowTimingCapture? timingCapture = null)
        {
            Mahjong.Ai.AiObservation observation = captured.Observation!;
            TableCommandEnvelope envelope = BuildCapturedAiCommandEnvelope(
                captured,
                command,
                api,
                _scopes[observation.Seat],
                Interlocked.Increment(ref _requestCounter),
                out RequestId reqId,
                out TablePayloadSha256 payloadSha);
            string requestId = reqId.Value;

            AiWindowBinding? bound = null;
            if (windowBinding != null)
            {
                bound = windowBinding.WithRequestIdentity(_scopes[observation.Seat], reqId, api, payloadSha);
                TableOperationResult? preflightFailure = await PersistPendingAndRevalidateAsync(bound, timingCapture).ConfigureAwait(false);
                if (preflightFailure != null)
                {
                    return (preflightFailure, requestId);
                }
            }

            long submitStartClockMs = _clock.MonotonicMillis;
            long submitStart = Stopwatch.GetTimestamp();
            TableOperationResult result = await _actor.SubmitAsync(envelope, _stop.Token).ConfigureAwait(false);
            long submitCompleteClockMs = _clock.MonotonicMillis;
            double submitMs = (Stopwatch.GetTimestamp() - submitStart) * 1000.0 / Stopwatch.Frequency;
            if (timingCapture != null)
            {
                timingCapture.SubmitStartClockMs = submitStartClockMs;
                timingCapture.SubmitCompleteClockMs = submitCompleteClockMs;
                timingCapture.SubmitMs = submitMs;
            }
            if (bound != null)
            {
                _scheduler?.RecordSubmitTiming(submitMs);
                if (IsDefinitiveOutcome(result.Status))
                {
                    TryClearPendingBinding(observation.Seat, bound.WindowKind, timingCapture);
                }
            }

            return (result, requestId);
        }

        private async Task<(TableOperationResult Result, string RequestId)> SubmitCapturedSettlementWithIdAsync(
            TableAiObservationResult captured,
            TableSettlementAction action,
            SettlementAbortiveDrawReason? abortiveReason = null,
            AiWindowBinding? windowBinding = null,
            WindowTimingCapture? timingCapture = null)
        {
            Mahjong.Ai.AiObservation observation = captured.Observation!;
            TableSettlementRequest request = BuildCapturedSettlementRequest(
                captured,
                action,
                abortiveReason,
                _scopes[observation.Seat],
                Interlocked.Increment(ref _requestCounter),
                out RequestId reqId,
                out string api,
                out TablePayloadSha256 payloadSha);
            string requestId = reqId.Value;

            AiWindowBinding? bound = null;
            if (windowBinding != null)
            {
                bound = windowBinding.WithRequestIdentity(_scopes[observation.Seat], reqId, api, payloadSha);
                TableOperationResult? preflightFailure = await PersistPendingAndRevalidateAsync(bound, timingCapture).ConfigureAwait(false);
                if (preflightFailure != null)
                {
                    return (preflightFailure, requestId);
                }
            }

            long submitStartClockMs = _clock.MonotonicMillis;
            long submitStart = Stopwatch.GetTimestamp();
            TableOperationResult result = await _actor.SubmitSettlementAsync(request, _stop.Token).ConfigureAwait(false);
            long submitCompleteClockMs = _clock.MonotonicMillis;
            double submitMs = (Stopwatch.GetTimestamp() - submitStart) * 1000.0 / Stopwatch.Frequency;
            if (timingCapture != null)
            {
                timingCapture.SubmitStartClockMs = submitStartClockMs;
                timingCapture.SubmitCompleteClockMs = submitCompleteClockMs;
                timingCapture.SubmitMs = submitMs;
            }
            if (bound != null)
            {
                _scheduler?.RecordSubmitTiming(submitMs);
                if (IsDefinitiveOutcome(result.Status))
                {
                    TryClearPendingBinding(observation.Seat, bound.WindowKind, timingCapture);
                }
            }

            return (result, requestId);
        }

        private LegalActionOption? SelectFallbackOrdinaryAction(
            Mahjong.Ai.AiObservation observation,
            SeatAiBinding binding,
            string observedProfileId,
            string observedStrategyId,
            long recoveryGeneration,
            string legalKinds,
            IAiStrategy? strategyOverride = null,
            Action<string>? onFallback = null)
        {
            LegalActionOption? chosen = null;
            IAiStrategy? strategy = strategyOverride ?? binding.OrdinaryStrategy;
            if (strategy != null)
            {
                try
                {
                    chosen = strategy.Decide(observation, _stop.Token).Action;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    onFallback?.Invoke("BASIC_STRATEGY_FALLBACK");
                    Observe(
                        observation.RoundId,
                        observation.Seat,
                        observation.Phase,
                        (ulong)observation.StateVersion,
                        "ordinary-fallback",
                        string.Empty,
                        "mahjong",
                        "fallback",
                        "BASIC_STRATEGY_FALLBACK",
                        exception.GetType().Name + ": " + exception.Message,
                        observedProfileId,
                        observedStrategyId,
                        controlEpoch: observation.ControlEpoch,
                        recoveryGeneration: recoveryGeneration,
                        decisionId: observation.DecisionKey.DecisionId,
                        legalOptionCount: observation.LegalActions.Count,
                        legalCapabilities: legalKinds,
                        receiptStatus: "Fallback");
                }
            }

            for (int i = 0; chosen == null && i < observation.LegalActions.Count; i++)
            {
                LegalActionOption option = observation.LegalActions[i];
                if (option.Kind == LegalActionKind.Ron || option.Kind == LegalActionKind.Tsumo)
                {
                    chosen = option;
                    break;
                }
            }

            if (chosen == null)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    LegalActionOption option = observation.LegalActions[i];
                    if (option.Kind == LegalActionKind.Kan &&
                        option.OptionId != null &&
                        option.OptionId.StartsWith("added-kan", StringComparison.Ordinal))
                    {
                        chosen = option;
                        break;
                    }
                }
            }

            if (chosen == null)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    LegalActionOption option = observation.LegalActions[i];
                    if (option.Kind == LegalActionKind.Pon)
                    {
                        chosen = option;
                        break;
                    }
                }
            }

            if (chosen == null && observation.MyDrawnTileId.HasValue)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    LegalActionOption option = observation.LegalActions[i];
                    if (option.Kind == LegalActionKind.Discard &&
                        option.Tile.HasValue &&
                        option.Tile.Value == observation.MyDrawnTileId.Value)
                    {
                        chosen = option;
                        break;
                    }
                }
            }

            if (chosen == null)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    LegalActionOption option = observation.LegalActions[i];
                    if (option.Kind == LegalActionKind.Discard)
                    {
                        chosen = option;
                        break;
                    }
                }
            }

            if (chosen == null)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    LegalActionOption option = observation.LegalActions[i];
                    if (option.Kind == LegalActionKind.Pass)
                    {
                        chosen = option;
                        break;
                    }
                }
            }

            if (chosen == null && observation.LegalActions.Count > 0)
            {
                chosen = observation.LegalActions[0];
            }

            return chosen;
        }

        private void OnActorWindowInvalidated(TableAiWindowInvalidation notification)
        {
            PruneStaleFrozenRetriesOnInvalidation(notification);

            if (_scheduler == null)
            {
                return;
            }

            switch (notification.Kind)
            {
                case TableAiInvalidationKind.ControlChanged:
                    if (notification.Seat.HasValue)
                    {
                        _scheduler.InvalidateSeatIfStale(
                            notification.Seat.Value,
                            notification.RoundId,
                            notification.ControlEpoch,
                            null,
                            notification.RecoveryGeneration,
                            notification.StateVersion.Value,
                            notification.Reason);
                    }
                    break;

                case TableAiInvalidationKind.StateAdvanced:
                    _scheduler.InvalidateAllIfStale(
                        notification.RoundId,
                        notification.RecoveryGeneration,
                        notification.StateVersion.Value,
                        notification.Reason);
                    break;

                case TableAiInvalidationKind.RecoveryCompleted:
                    _scheduler.InvalidateAll(
                        newRoundId: string.IsNullOrEmpty(notification.RoundId) ? null : notification.RoundId,
                        reasonCode: notification.Reason);
                    break;

                case TableAiInvalidationKind.RecoveryStarted:
                case TableAiInvalidationKind.LeaseLost:
                case TableAiInvalidationKind.Faulted:
                case TableAiInvalidationKind.Closed:
                    _scheduler.InvalidateAll(newRoundId: null, reasonCode: notification.Reason);
                    break;
            }
        }

        private async Task<bool> ReconcileAnyPendingSeatsBeforeActionAsync(TableSnapshot snapshot, bool[] blockedSeats)
        {
            bool hasAny;
            lock (_pendingBySeat)
            {
                hasAny = _pendingBySeat.Count > 0;
            }

            if (!hasAny)
            {
                return false;
            }

            bool anyAccepted = false;
            for (int seat = 0; seat < 4; seat++)
            {
                SeatAiBinding binding = GetActiveBinding(seat);
                (bool blocked, bool accepted, _) = await ReconcileAllPendingForSeatCoreAsync(
                    seat,
                    currentWindow: null,
                    (pending, rec, isAccepted) => Observe(
                        pending.RoundId,
                        seat,
                        snapshot.Phase,
                        (ulong)pending.StateVersion.Value,
                        pending.WindowKind != AiEncodingWindowKind.Ordinary
                            ? (isAccepted ? "cheat" : "cheat-fallback")
                            : (isAccepted ? "ordinary" : "ordinary-rejected"),
                        "reconciled",
                        pending.WindowKind != AiEncodingWindowKind.Ordinary ? "cheat" : "mahjong",
                        isAccepted ? "accepted" : "rejected",
                        rec.ReceiptResult?.ReasonCode ?? rec.ReasonCode,
                        rec.Detail,
                        binding.Profile.ProfileId,
                        binding.EffectiveStrategyId,
                        controlEpoch: pending.ControlEpoch,
                        recoveryGeneration: pending.RecoveryGeneration,
                        decisionId: pending.DecisionId ?? string.Empty,
                        requestId: pending.RequestId?.Value ?? string.Empty,
                        offerId: pending.OfferId ?? string.Empty,
                        windowId: pending.WindowId ?? string.Empty,
                        authoritativeStateVersionAfter: checked((long)(rec.ReceiptResult!.CommandVersion?.Value ?? rec.ReceiptResult.EvaluatedStateVersion.Value)),
                        eventSeq: rec.ReceiptResult.LastEventSeq.HasValue ? checked((long)rec.ReceiptResult.LastEventSeq.Value.Value) : (long?)null,
                        receiptStatus: rec.ReceiptResult.Receipt?.Status.ToString() ?? rec.ReceiptResult.Status.ToString(),
                        replayed: true),
                    (pending, rec) => Observe(
                        pending.RoundId,
                        seat,
                        snapshot.Phase,
                        (ulong)pending.StateVersion.Value,
                        pending.WindowKind != AiEncodingWindowKind.Ordinary ? "cheat-fallback" : "ordinary-rejected",
                        "reconcile-conflict",
                        pending.WindowKind != AiEncodingWindowKind.Ordinary ? "cheat" : "mahjong",
                        "rejected",
                        rec.ReasonCode,
                        rec.Detail,
                        binding.Profile.ProfileId,
                        binding.EffectiveStrategyId,
                        controlEpoch: pending.ControlEpoch,
                        recoveryGeneration: pending.RecoveryGeneration,
                        requestId: pending.RequestId?.Value ?? string.Empty,
                        receiptStatus: "Conflict"),
                    currentSnapshot: (snapshot.RoundId, snapshot.StateVersion)).ConfigureAwait(false);
                if (blocked)
                {
                    blockedSeats[seat] = true;
                }

                if (accepted)
                {
                    anyAccepted = true;
                }
            }

            return anyAccepted;
        }

        private async Task<(bool BlockedOrHandled, bool Accepted, FrozenAiSubmission? RetryFrozen)> ReconcileSeatPendingForCheatAsync(
            int seat,
            AiWindowBinding currentWindow,
            TableSnapshot snapshot,
            SeatAiBinding binding,
            string legalCapabilities,
            string safeDefaultOptionId,
            bool hasThirdCandidate,
            int spentThisRound,
            AiCheatOpportunity view)
        {
            (bool blocked, bool accepted, FrozenAiSubmission? retryFrozen) = await ReconcileAllPendingForSeatCoreAsync(
                seat,
                currentWindow,
                (pending, rec, isAccepted) => Observe(
                    pending.RoundId,
                    seat,
                    snapshot.Phase,
                    (ulong)pending.StateVersion.Value,
                    isAccepted ? "cheat" : "cheat-fallback",
                    "reconciled",
                    "cheat",
                    isAccepted ? "accepted" : "rejected",
                    rec.ReceiptResult?.ReasonCode ?? rec.ReasonCode,
                    rec.Detail,
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    controlEpoch: pending.ControlEpoch,
                    recoveryGeneration: pending.RecoveryGeneration,
                    decisionId: pending.DecisionId ?? string.Empty,
                    requestId: pending.RequestId?.Value ?? string.Empty,
                    offerId: pending.OfferId ?? string.Empty,
                    windowId: pending.WindowId ?? string.Empty,
                    isOfferChoice: view.IsOfferChoice,
                    hasThirdCandidate: hasThirdCandidate,
                    safeDefaultOptionId: safeDefaultOptionId,
                    legalOptionCount: view.Options.Count,
                    legalCapabilities: legalCapabilities,
                    cheatPointsBefore: view.CheatPoints,
                    spentThisRoundBefore: spentThisRound,
                    authoritativeStateVersionAfter: checked((long)(rec.ReceiptResult!.CommandVersion?.Value ?? rec.ReceiptResult.EvaluatedStateVersion.Value)),
                    eventSeq: rec.ReceiptResult.LastEventSeq.HasValue ? checked((long)rec.ReceiptResult.LastEventSeq.Value.Value) : (long?)null,
                    receiptStatus: rec.ReceiptResult.Receipt?.Status.ToString() ?? rec.ReceiptResult.Status.ToString(),
                    replayed: true),
                (pending, rec) => Observe(
                    pending.RoundId,
                    seat,
                    snapshot.Phase,
                    (ulong)pending.StateVersion.Value,
                    "cheat-fallback",
                    "reconcile-conflict",
                    "cheat",
                    "rejected",
                    rec.ReasonCode,
                    rec.Detail,
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    controlEpoch: pending.ControlEpoch,
                    recoveryGeneration: pending.RecoveryGeneration,
                    requestId: pending.RequestId?.Value ?? string.Empty,
                    receiptStatus: "Conflict")).ConfigureAwait(false);

            if (blocked)
            {
                return (true, false, null);
            }

            if (accepted)
            {
                return (true, true, null);
            }

            return (false, false, retryFrozen);
        }

        private async Task<(bool BlockedOrHandled, FrozenAiSubmission? RetryFrozen)> ReconcileSeatPendingForOrdinaryAsync(
            int seat,
            AiWindowBinding currentWindow,
            Mahjong.Ai.AiObservation observation,
            long recoveryGeneration,
            SeatAiBinding binding,
            string legalKinds)
        {
            (bool blocked, bool accepted, FrozenAiSubmission? retryFrozen) = await ReconcileAllPendingForSeatCoreAsync(
                seat,
                currentWindow,
                (pending, rec, isAccepted) => Observe(
                    pending.RoundId,
                    seat,
                    observation.Phase,
                    (ulong)pending.StateVersion.Value,
                    isAccepted ? "ordinary" : "ordinary-rejected",
                    "reconciled",
                    "mahjong",
                    isAccepted ? "accepted" : "rejected",
                    rec.ReceiptResult?.ReasonCode ?? rec.ReasonCode,
                    rec.Detail,
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    controlEpoch: pending.ControlEpoch,
                    recoveryGeneration: recoveryGeneration,
                    decisionId: pending.DecisionId ?? string.Empty,
                    requestId: pending.RequestId?.Value ?? string.Empty,
                    legalOptionCount: observation.LegalActions.Count,
                    legalCapabilities: legalKinds,
                    authoritativeStateVersionAfter: checked((long)(rec.ReceiptResult!.CommandVersion?.Value ?? rec.ReceiptResult.EvaluatedStateVersion.Value)),
                    eventSeq: rec.ReceiptResult.LastEventSeq.HasValue ? checked((long)rec.ReceiptResult.LastEventSeq.Value.Value) : (long?)null,
                    receiptStatus: rec.ReceiptResult.Receipt?.Status.ToString() ?? rec.ReceiptResult.Status.ToString(),
                    replayed: true),
                (pending, rec) => Observe(
                    pending.RoundId,
                    seat,
                    observation.Phase,
                    (ulong)pending.StateVersion.Value,
                    "ordinary-rejected",
                    "reconcile-conflict",
                    "mahjong",
                    "rejected",
                    rec.ReasonCode,
                    rec.Detail,
                    binding.Profile.ProfileId,
                    binding.EffectiveStrategyId,
                    controlEpoch: pending.ControlEpoch,
                    recoveryGeneration: recoveryGeneration,
                    requestId: pending.RequestId?.Value ?? string.Empty,
                    receiptStatus: "Conflict")).ConfigureAwait(false);

            return (blocked || accepted, retryFrozen);
        }

        private async Task<(bool Blocked, bool Accepted, FrozenAiSubmission? RetryFrozen)> ReconcileAllPendingForSeatCoreAsync(
            int seat,
            AiWindowBinding? currentWindow,
            Action<AiWindowBinding, AiReceiptReconcileResult, bool> observeReconciled,
            Action<AiWindowBinding, AiReceiptReconcileResult> observeConflict,
            (string RoundId, StateVersion StateVersion)? currentSnapshot = null)
        {
            List<AiWindowBinding>? pendingList = SnapshotPendingBindingsForSeat(seat);
            if (pendingList == null || pendingList.Count == 0)
            {
                return (false, false, null);
            }

            bool blocked = false;
            bool anyAccepted = false;
            FrozenAiSubmission? retryFrozen = null;
            for (int i = 0; i < pendingList.Count; i++)
            {
                AiWindowBinding pending = pendingList[i];
                if (!pending.HasRequestIdentity)
                {
                    TryClearPendingBinding(pending.Seat, pending.WindowKind);
                    ClearFrozenRetryIfMatching(pending.Seat, pending.WindowKind, pending.RequestId);
                    continue;
                }

                AiReceiptReconcileResult rec = await _actor
                    .ReconcileAiRequestAsync(pending, _stop.Token)
                    .ConfigureAwait(false);
                if (rec.Status == AiReceiptReconcileStatus.NotFound)
                {
                    FrozenAiSubmission? frozen = PeekFrozenRetry(pending.Seat, pending.WindowKind);
                    if (frozen != null && frozen.BoundIdentity.RequestId == pending.RequestId)
                    {
                        if (frozen.MayHaveReachedActor)
                        {
                            blocked = true;
                            continue;
                        }

                        if (IsWindowPastAuthoritativeDeadline(frozen.BoundIdentity) ||
                            (currentSnapshot.HasValue &&
                             (!string.Equals(frozen.BoundIdentity.RoundId, currentSnapshot.Value.RoundId, StringComparison.Ordinal) ||
                              frozen.BoundIdentity.StateVersion.Value < currentSnapshot.Value.StateVersion.Value)))
                        {
                            ClearFrozenAndPending(pending.Seat, pending.WindowKind, frozen);
                            continue;
                        }

                        if (currentWindow == null)
                        {
                            // Pre-action reconciliation sweep: preserve pending & frozen retry until the window handler checks currentWindow.
                            continue;
                        }

                        if (MatchesFrozenWindow(frozen.BoundIdentity, currentWindow) &&
                            !IsWindowPastAuthoritativeDeadline(currentWindow))
                        {
                            if (pending.WindowKind == currentWindow.WindowKind)
                            {
                                retryFrozen ??= frozen;
                            }

                            continue;
                        }

                        ClearFrozenAndPending(pending.Seat, pending.WindowKind, frozen);
                        continue;
                    }

                    TryClearPendingBinding(pending.Seat, pending.WindowKind);
                    continue;
                }

                if (rec.Status == AiReceiptReconcileStatus.Reconciled && rec.ReceiptResult != null)
                {
                    _scheduler?.RecordReconciledOriginalRequest();
                    ClearFrozenRetryIfMatching(pending.Seat, pending.WindowKind, pending.RequestId);
                    TryClearPendingBinding(pending.Seat, pending.WindowKind);
                    bool accepted = rec.ReceiptResult.IsSuccess;
                    observeReconciled(pending, rec, accepted);
                    if (IsDatasetSeatAuthorized(pending.Seat))
                    {
                        _datasetObserver!.OnRequestReconciled(new LocalAiDatasetReconcileTrace(
                            pending.SessionId,
                            pending.RoundId,
                            pending.Seat,
                            pending.WindowKind,
                            pending.WindowKey,
                            pending.RequestId?.Value ?? string.Empty,
                            accepted,
                            rec.ReceiptResult.Receipt?.Status.ToString() ?? rec.ReceiptResult.Status.ToString(),
                            rec.ReceiptResult.ReasonCode ?? rec.ReasonCode,
                            checked((long)(rec.ReceiptResult.CommandVersion?.Value ?? rec.ReceiptResult.EvaluatedStateVersion.Value)),
                            rec.ReceiptResult.LastEventSeq.HasValue ? checked((long)rec.ReceiptResult.LastEventSeq.Value.Value) : (long?)null));
                    }

                    if (accepted)
                    {
                        anyAccepted = true;
                    }

                    continue;
                }

                if (rec.Status == AiReceiptReconcileStatus.Conflict)
                {
                    // Retain the pending binding so conflicting/tampered state continues to block duplicate submission.
                    observeConflict(pending, rec);
                    blocked = true;
                    continue;
                }

                if (rec.Status == AiReceiptReconcileStatus.Failed)
                {
                    // Lookup unavailable: preserve original pending binding and block new evaluations/submissions for this seat.
                    blocked = true;
                }
            }

            return (blocked, anyAccepted, retryFrozen);
        }

        private void SaveFrozenRetry(FrozenAiSubmission frozen)
        {
            lock (_pendingBySeat)
            {
                _frozenRetryBySeat[(frozen.BoundIdentity.Seat, frozen.BoundIdentity.WindowKind)] = frozen;
            }
        }

        private FrozenAiSubmission? PeekFrozenRetry(int seat, AiEncodingWindowKind kind)
        {
            lock (_pendingBySeat)
            {
                return _frozenRetryBySeat.TryGetValue((seat, kind), out FrozenAiSubmission? frozen) ? frozen : null;
            }
        }

        private async Task<(TableOperationResult Result, bool Definitive)> SubmitFrozenToActorAsync(
            AiWindowBinding bound,
            FrozenAiSubmission frozen,
            Func<CancellationToken, Task<TableOperationResult>> submitAction)
        {
            if (BeforeFrozenSubmitForTest != null)
            {
                await BeforeFrozenSubmitForTest(bound).ConfigureAwait(false);
            }

            SetFrozenReachedActor(bound.Seat, bound.WindowKind, frozen, reached: true);
            long submitStartClockMs = _clock.MonotonicMillis;
            long submitStart = Stopwatch.GetTimestamp();
            TableOperationResult result = await submitAction(_stop.Token).ConfigureAwait(false);
            long submitCompleteClockMs = _clock.MonotonicMillis;
            double submitMs = (Stopwatch.GetTimestamp() - submitStart) * 1000.0 / Stopwatch.Frequency;
            if (frozen.TimingCapture != null)
            {
                frozen.TimingCapture.SubmitStartClockMs = submitStartClockMs;
                frozen.TimingCapture.SubmitCompleteClockMs = submitCompleteClockMs;
                frozen.TimingCapture.SubmitMs = submitMs;
            }
            _scheduler?.RecordSubmitTiming(submitMs);
            bool definitive = CompleteFrozenSubmissionAttempt(bound.Seat, bound.WindowKind, frozen, result, frozen.TimingCapture);
            return (result, definitive);
        }

        /// <summary>
        /// Reconciles post-submit state for one frozen submission: definitive outcomes clear the pending
        /// binding; typed non-admission (<see cref="TableOperationResult.Admitted"/> is false) proves
        /// nothing entered the actor mailbox so <c>MayHaveReachedActor</c> returns to false; uncertain
        /// admitted failures keep the conservative lock for receipt reconciliation.
        /// </summary>
        private bool CompleteFrozenSubmissionAttempt(
            int seat,
            AiEncodingWindowKind kind,
            FrozenAiSubmission expected,
            TableOperationResult result,
            WindowTimingCapture? timingCapture = null)
        {
            if (IsDefinitiveOutcome(result.Status))
            {
                ClearFrozenAndPending(seat, kind, expected, timingCapture);
                return true;
            }

            if (!result.Admitted)
            {
                SetFrozenReachedActor(seat, kind, expected, reached: false);
            }

            return false;
        }

        private void SetFrozenReachedActor(int seat, AiEncodingWindowKind kind, FrozenAiSubmission expected, bool reached)
        {
            lock (_pendingBySeat)
            {
                if (_frozenRetryBySeat.TryGetValue((seat, kind), out FrozenAiSubmission? current) &&
                    ReferenceEquals(current, expected))
                {
                    current.MayHaveReachedActor = reached;
                }
            }
        }

        private void ClearFrozenRetryIfMatching(int seat, AiEncodingWindowKind kind, RequestId? requestId)
        {
            lock (_pendingBySeat)
            {
                if (_frozenRetryBySeat.TryGetValue((seat, kind), out FrozenAiSubmission? existing) &&
                    existing.BoundIdentity.RequestId == requestId)
                {
                    _frozenRetryBySeat.Remove((seat, kind));
                }
            }
        }

        private void ClearFrozenAndPending(int seat, AiEncodingWindowKind kind, FrozenAiSubmission expected, WindowTimingCapture? timingCapture = null)
        {
            lock (_pendingBySeat)
            {
                if (_frozenRetryBySeat.TryGetValue((seat, kind), out FrozenAiSubmission? current) &&
                    ReferenceEquals(current, expected))
                {
                    _frozenRetryBySeat.Remove((seat, kind));
                }
            }

            TryClearPendingBinding(seat, kind, timingCapture);
        }

        private void PruneStaleFrozenRetriesOnInvalidation(TableAiWindowInvalidation notification)
        {
            lock (_pendingBySeat)
            {
                if (_frozenRetryBySeat.Count == 0)
                {
                    return;
                }

                List<(int Seat, AiEncodingWindowKind Kind)>? toRemove = null;
                foreach (KeyValuePair<(int Seat, AiEncodingWindowKind Kind), FrozenAiSubmission> pair in _frozenRetryBySeat)
                {
                    FrozenAiSubmission frozen = pair.Value;
                    if (frozen.MayHaveReachedActor)
                    {
                        continue;
                    }

                    bool stale = notification.Kind switch
                    {
                        TableAiInvalidationKind.ControlChanged =>
                            !notification.Seat.HasValue ||
                            (pair.Key.Seat == notification.Seat.Value &&
                             (!string.Equals(frozen.BoundIdentity.RoundId, notification.RoundId, StringComparison.Ordinal) ||
                              frozen.BoundIdentity.ControlEpoch != notification.ControlEpoch ||
                              frozen.BoundIdentity.RecoveryGeneration != notification.RecoveryGeneration ||
                              frozen.BoundIdentity.StateVersion.Value < notification.StateVersion.Value)),
                        TableAiInvalidationKind.StateAdvanced =>
                            !string.Equals(frozen.BoundIdentity.RoundId, notification.RoundId, StringComparison.Ordinal) ||
                            frozen.BoundIdentity.RecoveryGeneration != notification.RecoveryGeneration ||
                            frozen.BoundIdentity.StateVersion.Value < notification.StateVersion.Value,
                        _ => true
                    };

                    if (stale)
                    {
                        toRemove ??= new List<(int, AiEncodingWindowKind)>(2);
                        toRemove.Add(pair.Key);
                    }
                }

                if (toRemove != null)
                {
                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        _frozenRetryBySeat.Remove(toRemove[i]);
                    }
                }
            }
        }

        private static bool MatchesFrozenWindow(AiWindowBinding frozen, AiWindowBinding current)
        {
            return string.Equals(frozen.SessionId, current.SessionId, StringComparison.Ordinal) &&
                   string.Equals(frozen.RoundId, current.RoundId, StringComparison.Ordinal) &&
                   frozen.Seat == current.Seat &&
                   frozen.WindowKind == current.WindowKind &&
                   frozen.Phase == current.Phase &&
                   frozen.StateVersion == current.StateVersion &&
                   frozen.ControlEpoch == current.ControlEpoch &&
                   frozen.OwnerEpoch == current.OwnerEpoch &&
                   frozen.RecoveryGeneration == current.RecoveryGeneration &&
                   string.Equals(frozen.DecisionId, current.DecisionId, StringComparison.Ordinal) &&
                   string.Equals(frozen.OfferId, current.OfferId, StringComparison.Ordinal) &&
                   string.Equals(frozen.WindowId, current.WindowId, StringComparison.Ordinal);
        }

        private bool IsWindowPastAuthoritativeDeadline(AiWindowBinding window) =>
            window.EffectiveDeadlineMillis.HasValue &&
            _clock.MonotonicMillis >= window.EffectiveDeadlineMillis.Value;

        private sealed class FrozenAiSubmission
        {
            public FrozenAiSubmission(
                AiWindowBinding boundIdentity,
                SeatAiBinding seatBinding,
                string observedProfileId,
                string observedStrategyId,
                long recoveryGeneration,
                string legalKindsOrCapabilities,
                TableCommandEnvelope? commandEnvelope = null,
                LegalActionOption? ordinaryOption = null,
                Mahjong.Ai.AiObservation? ordinaryObservation = null,
                TableSettlementRequest? settlementRequest = null,
                TableAiCheatPlan? cheatPlan = null,
                bool allowTakeoverPaidCheats = false,
                AiCheatOpportunity? cheatOpportunity = null,
                int spentThisRoundBefore = 0,
                string safeDefaultOptionId = "",
                bool hasThirdCandidate = false,
                bool usedSafeDefaultFallback = false,
                DatasetFrozenTraceContext? datasetContext = null,
                WindowTimingCapture? timingCapture = null)
            {
                BoundIdentity = boundIdentity;
                SeatBinding = seatBinding;
                ObservedProfileId = observedProfileId;
                ObservedStrategyId = observedStrategyId;
                RecoveryGeneration = recoveryGeneration;
                LegalKindsOrCapabilities = legalKindsOrCapabilities;
                CommandEnvelope = commandEnvelope;
                OrdinaryOption = ordinaryOption;
                OrdinaryObservation = ordinaryObservation;
                SettlementRequest = settlementRequest;
                CheatPlan = cheatPlan;
                AllowTakeoverPaidCheats = allowTakeoverPaidCheats;
                CheatOpportunity = cheatOpportunity;
                SpentThisRoundBefore = spentThisRoundBefore;
                SafeDefaultOptionId = safeDefaultOptionId;
                HasThirdCandidate = hasThirdCandidate;
                UsedSafeDefaultFallback = usedSafeDefaultFallback;
                DatasetContext = datasetContext;
                TimingCapture = timingCapture;
            }

            public AiWindowBinding BoundIdentity { get; }
            public SeatAiBinding SeatBinding { get; }
            public string ObservedProfileId { get; }
            public string ObservedStrategyId { get; }
            public long RecoveryGeneration { get; }
            public string LegalKindsOrCapabilities { get; }
            public TableCommandEnvelope? CommandEnvelope { get; }
            public LegalActionOption? OrdinaryOption { get; }
            public Mahjong.Ai.AiObservation? OrdinaryObservation { get; }
            public TableSettlementRequest? SettlementRequest { get; }
            public TableAiCheatPlan? CheatPlan { get; }
            public bool AllowTakeoverPaidCheats { get; }
            public AiCheatOpportunity? CheatOpportunity { get; }
            public int SpentThisRoundBefore { get; }
            public string SafeDefaultOptionId { get; }
            public bool HasThirdCandidate { get; }
            public bool UsedSafeDefaultFallback { get; }
            public DatasetFrozenTraceContext? DatasetContext { get; }
            public WindowTimingCapture? TimingCapture { get; }
            public bool MayHaveReachedActor { get; set; }
        }

        private sealed class WindowTimingCapture
        {
            public WindowTimingCapture(
                long windowStartTimestamp,
                double captureMs,
                string observedProfileId,
                string observedStrategyId,
                long? effectiveDeadlineMillis = null)
            {
                WindowStartTimestamp = windowStartTimestamp;
                CaptureMs = captureMs;
                ObservedProfileId = observedProfileId;
                ObservedStrategyId = observedStrategyId;
                HasEffectiveDeadline = effectiveDeadlineMillis.HasValue;
                EffectiveDeadlineMillis = effectiveDeadlineMillis;
            }

            public long WindowStartTimestamp { get; }
            public double CaptureMs { get; }
            public string ObservedProfileId { get; }
            public string ObservedStrategyId { get; }
            public bool HasEffectiveDeadline { get; }
            public long? EffectiveDeadlineMillis { get; }
            public long? SubmitStartClockMs { get; set; }
            public long? SubmitCompleteClockMs { get; set; }
            public string PolicyKind { get; set; } = string.Empty;
            public bool IsFallback { get; set; }
            public bool IsSoftTimeout { get; set; }
            public bool IsAuthoritativeTimeout { get; set; }
            public string ReasonCode { get; set; } = string.Empty;
            public double FrozenToCandidateMs { get; set; }
            public double SchedulerEvaluateMs { get; set; }
            public double EncodeMs { get; set; }
            public double InferenceRunMs { get; set; }
            public double DecodeMs { get; set; }
            public double PreSubmitPersistMs { get; set; }
            public double RevalidateMs { get; set; }
            public double SubmitMs { get; set; }
            public double PostSubmitPersistMs { get; set; }
        }

        private void EmitWindowTiming(
            Mahjong.Ai.AiObservation observation,
            WindowTimingCapture timing,
            TableOperationResult? submitResult,
            string requestId)
        {
            if (_timingObserver == null)
            {
                return;
            }

            double totalWallMs = (Stopwatch.GetTimestamp() - timing.WindowStartTimestamp) * 1000.0 / Stopwatch.Frequency;
            bool accepted = submitResult != null && submitResult.IsSuccess;
            string receiptStatus = submitResult != null
                ? (submitResult.Receipt?.Status.ToString() ?? submitResult.Status.ToString())
                : (timing.IsAuthoritativeTimeout ? "AuthoritativeTimeout" : "Invalidated");
            string reason = !string.IsNullOrEmpty(timing.ReasonCode)
                ? timing.ReasonCode
                : (submitResult?.ReasonCode ?? string.Empty);

            long? commitDeadlineMarginMs = timing.HasEffectiveDeadline &&
                                           timing.EffectiveDeadlineMillis.HasValue &&
                                           timing.SubmitStartClockMs.HasValue
                ? timing.EffectiveDeadlineMillis.Value - timing.SubmitStartClockMs.Value
                : (long?)null;
            long? acceptDeadlineMarginMs = timing.HasEffectiveDeadline &&
                                           timing.EffectiveDeadlineMillis.HasValue &&
                                           timing.SubmitCompleteClockMs.HasValue
                ? timing.EffectiveDeadlineMillis.Value - timing.SubmitCompleteClockMs.Value
                : (long?)null;

            bool submittedToActor = timing.SubmitStartClockMs.HasValue;
            _timingObserver.OnWindowTimed(new LocalAiWindowTimingRecord(
                observation.RoundId,
                observation.Seat,
                observation.Phase.ToString(),
                observation.StateVersion,
                observation.DecisionKey.DecisionId,
                requestId,
                timing.ObservedProfileId,
                timing.ObservedStrategyId,
                timing.PolicyKind,
                timing.IsFallback,
                timing.IsSoftTimeout,
                timing.IsAuthoritativeTimeout,
                reason,
                accepted,
                receiptStatus,
                timing.CaptureMs,
                timing.FrozenToCandidateMs,
                timing.SchedulerEvaluateMs,
                timing.EncodeMs,
                timing.InferenceRunMs,
                timing.DecodeMs,
                timing.PreSubmitPersistMs,
                timing.RevalidateMs,
                timing.SubmitMs,
                timing.PostSubmitPersistMs,
                totalWallMs,
                timing.HasEffectiveDeadline,
                timing.EffectiveDeadlineMillis,
                timing.SubmitStartClockMs,
                timing.SubmitCompleteClockMs,
                commitDeadlineMarginMs,
                acceptDeadlineMarginMs,
                submittedToActor));
        }

        private sealed class DatasetFrozenTraceContext
        {
            public DatasetFrozenTraceContext(
                SeatAiBinding binding,
                AiEncodedInputsSnapshot? inputs,
                bool isCapacityOverflow,
                int selectedIndex,
                bool isFallback,
                bool isSoftTimeout,
                string fallbackReasonCode,
                float? behaviorLogProb,
                float? valueEstimate)
            {
                Binding = binding;
                Inputs = inputs;
                IsCapacityOverflow = isCapacityOverflow;
                SelectedIndex = selectedIndex;
                IsFallback = isFallback;
                IsSoftTimeout = isSoftTimeout;
                FallbackReasonCode = fallbackReasonCode ?? string.Empty;
                BehaviorLogProb = behaviorLogProb;
                ValueEstimate = valueEstimate;
            }

            public SeatAiBinding Binding { get; }
            public AiEncodedInputsSnapshot? Inputs { get; }
            public bool IsCapacityOverflow { get; }
            public int SelectedIndex { get; }
            public bool IsFallback { get; }
            public bool IsSoftTimeout { get; }
            public string FallbackReasonCode { get; }
            public float? BehaviorLogProb { get; }
            public float? ValueEstimate { get; }
        }

        private bool IsDatasetSeatAuthorized(int seat) =>
            _datasetObserver != null && seat is >= 0 and <= 3 && _datasetAuthorizedSeats[seat];

        private (AiEncodedInputsSnapshot? Snapshot, bool IsOverflow, string ErrorReason) EncodeOrdinaryDatasetSnapshot(
            Mahjong.Ai.AiObservation observation,
            AiEncodingTableContext? encodingContext,
            CharacterStyle style)
        {
            if (_datasetEncodeBuffers == null)
            {
                return (null, false, "NO_BUFFERS");
            }

            AiFeatureEncodingResult result = AiFeatureEncoder.EncodeOrdinary(
                observation,
                _datasetEncodeBuffers.AsInputSpans(),
                encodingContext,
                style);
            if (!result.IsSuccess)
            {
                return (null, string.Equals(result.ReasonCode, "ORDINARY_CAPACITY_OVERFLOW", StringComparison.Ordinal), result.ReasonCode);
            }

            return (AiEncodedInputsSnapshot.CloneFrom(_datasetEncodeBuffers), false, string.Empty);
        }

        private (AiEncodedInputsSnapshot? Snapshot, bool IsOverflow, string ErrorReason) EncodeCheatDatasetSnapshot(
            AiCheatOpportunity view,
            ScoredCheatVisibleContext? visibleContext,
            int spentThisRound,
            AiEncodingTableContext? encodingContext,
            AiCheatPolicy policy,
            CharacterStyle style)
        {
            if (_datasetEncodeBuffers == null)
            {
                return (null, false, "NO_BUFFERS");
            }

            AiFeatureEncodingResult result = AiFeatureEncoder.EncodeCheat(
                view,
                visibleContext,
                spentThisRound,
                _datasetEncodeBuffers.AsInputSpans(),
                encodingContext,
                policy,
                style);
            if (!result.IsSuccess)
            {
                return (null, string.Equals(result.ReasonCode, "CHEAT_CAPACITY_OVERFLOW", StringComparison.Ordinal), result.ReasonCode);
            }

            return (AiEncodedInputsSnapshot.CloneFrom(_datasetEncodeBuffers), false, string.Empty);
        }

        private static int FindOrdinaryOptionIndex(IReadOnlyList<LegalActionOption> actions, LegalActionOption? chosen)
        {
            if (chosen == null)
            {
                return -1;
            }

            for (int i = 0; i < actions.Count; i++)
            {
                if (ReferenceEquals(actions[i], chosen))
                {
                    return i;
                }
            }

            for (int i = 0; i < actions.Count; i++)
            {
                if (string.Equals(actions[i].OptionId, chosen.OptionId, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        private static int FindCheatSlotIndex(IReadOnlyList<AiCheatOption> options, string? optionId)
        {
            if (optionId == null)
            {
                return 0;
            }

            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].OptionId, optionId, StringComparison.Ordinal))
                {
                    return i + 1;
                }
            }

            return -1;
        }

        private string ResolveTeacherOrModelVersion(SeatAiBinding? binding)
        {
            if (binding == null)
            {
                return string.Empty;
            }

            if (binding.UsesModelInference)
            {
                return _datasetModelVersion ?? binding.Profile.ModelVersion ?? "model-unknown";
            }

            string ver = string.IsNullOrWhiteSpace(binding.Profile.ModelVersion)
                ? AiProfileIds.SupportedHeuristicModelVersion
                : binding.Profile.ModelVersion!;
            return binding.EffectiveStrategyId + "@" + ver;
        }

        private static LocalAiDatasetActionEvidence BuildAuthorizedOrdinaryActionEvidence(
            FrozenAiSubmission frozen,
            Mahjong.Ai.AiObservation observation)
        {
            var candidates = new LocalAiDatasetCandidateAction[observation.LegalActions.Count];
            for (int i = 0; i < observation.LegalActions.Count; i++)
            {
                LegalActionOption opt = observation.LegalActions[i];
                string? kanKind = null;
                string? abortiveDraw = null;
                if (observation.BasicContext != null &&
                    observation.BasicContext.TryGetFacts(opt, out BasicCandidateFacts facts))
                {
                    kanKind = facts.KanKind?.ToString();
                    abortiveDraw = facts.AbortiveDraw?.ToString();
                }

                int[] tileIds = opt.Tiles.Count == 0
                    ? Array.Empty<int>()
                    : opt.Tiles.Select(t => t.Value).ToArray();
                candidates[i] = new LocalAiDatasetCandidateAction(
                    slot: i,
                    kind: opt.Kind.ToString(),
                    optionId: opt.OptionId ?? opt.Kind.ToString(),
                    tileId: opt.Tile?.Value,
                    tileIds: tileIds,
                    kanKind: kanKind,
                    abortiveDraw: abortiveDraw);
            }

            AiWindowBinding bound = frozen.BoundIdentity;
            if (frozen.CommandEnvelope != null)
            {
                RoundCommand cmd = frozen.CommandEnvelope.Command;
                int[] meldTiles = cmd.MeldTiles == null || cmd.MeldTiles.Count == 0
                    ? Array.Empty<int>()
                    : cmd.MeldTiles.Select(t => t.Value).ToArray();
                return new LocalAiDatasetActionEvidence(
                    frozenLegalActions: candidates,
                    commandApi: bound.Api ?? string.Empty,
                    commandAction: cmd.Action.ToString(),
                    commandTileId: cmd.Tile?.Value,
                    commandMeldTileIds: meldTiles,
                    payloadSha256: frozen.CommandEnvelope.PayloadSha256?.ToHex() ?? bound.PayloadSha256?.ToHex() ?? string.Empty);
            }

            if (frozen.SettlementRequest != null)
            {
                TableSettlementIntent intent = frozen.SettlementRequest.Intent;
                return new LocalAiDatasetActionEvidence(
                    frozenLegalActions: candidates,
                    commandApi: bound.Api ?? string.Empty,
                    commandAction: intent.Action.ToString(),
                    commandTileId: null,
                    commandMeldTileIds: Array.Empty<int>(),
                    payloadSha256: bound.PayloadSha256?.ToHex() ?? string.Empty,
                    abortiveDrawReason: intent.AbortiveReason?.ToString());
            }

            return new LocalAiDatasetActionEvidence(
                frozenLegalActions: candidates,
                commandApi: bound.Api ?? string.Empty,
                commandAction: string.Empty,
                commandTileId: null,
                commandMeldTileIds: Array.Empty<int>(),
                payloadSha256: bound.PayloadSha256?.ToHex() ?? string.Empty);
        }

        private void EmitOrdinarySubmissionDatasetTrace(
            Mahjong.Ai.AiObservation observation,
            long recoveryGeneration,
            string windowKey,
            LegalActionOption chosen,
            TableOperationResult submitResult,
            string requestId,
            string observedProfileId,
            string observedStrategyId,
            DatasetFrozenTraceContext ctx,
            LocalAiDatasetActionEvidence? actionEvidence = null)
        {
            bool accepted = submitResult.IsSuccess;
            bool definitive = IsDefinitiveOutcome(submitResult.Status);
            bool rejected = !accepted && definitive;
            bool pending = !accepted && !definitive;
            string decisionStatus = ctx.IsSoftTimeout
                ? "soft_timeout"
                : (ctx.IsCapacityOverflow
                    ? "capacity_overflow_fallback"
                    : (ctx.IsFallback ? "fallback" : (accepted ? "accepted" : (definitive ? "rejected" : "pending"))));
            float? preservedLogProb = ((accepted || pending) && !ctx.IsFallback) ? ctx.BehaviorLogProb : null;
            float? preservedValue = ((accepted || pending) && !ctx.IsFallback) ? ctx.ValueEstimate : null;
            EmitDatasetWindowTrace(
                roomId: observation.SessionId,
                roundId: observation.RoundId,
                seat: observation.Seat,
                phase: observation.Phase.ToString(),
                windowKind: AiEncodingWindowKind.Ordinary,
                actionHead: "ordinary",
                stateVersion: observation.StateVersion,
                authoritativeStateVersionAfter: checked((long)(submitResult.CommandVersion?.Value ?? submitResult.EvaluatedStateVersion.Value)),
                eventSeq: submitResult.LastEventSeq.HasValue ? checked((long)submitResult.LastEventSeq.Value.Value) : (long?)null,
                controlEpoch: observation.ControlEpoch,
                recoveryGeneration: recoveryGeneration,
                decisionId: observation.DecisionKey.DecisionId,
                offerId: string.Empty,
                windowId: string.Empty,
                requestId: requestId,
                windowKey: windowKey,
                binding: ctx.Binding,
                observedProfileId: observedProfileId,
                observedStrategyId: observedStrategyId,
                legalOptionCount: observation.LegalActions.Count,
                selectedIndex: ctx.SelectedIndex,
                selectedOptionId: chosen.OptionId ?? chosen.Kind.ToString(),
                selectedCapabilityId: "mahjong",
                optionCost: 0,
                decisionStatus: decisionStatus,
                authoritativeAccepted: accepted,
                receiptStatus: submitResult.Receipt?.Status.ToString() ?? submitResult.Status.ToString(),
                replayed: submitResult.Replayed,
                reasonCode: submitResult.ReasonCode ?? string.Empty,
                fallbackReasonCode: ctx.FallbackReasonCode,
                isFallback: ctx.IsFallback,
                isSoftTimeout: ctx.IsSoftTimeout,
                isAuthoritativeTimeout: false,
                isRejected: rejected,
                isCapacityOverflow: ctx.IsCapacityOverflow,
                behaviorLogProb: preservedLogProb,
                valueEstimate: preservedValue,
                inputs: ctx.Inputs,
                actionEvidence: actionEvidence);
        }

        private void EmitCheatSubmissionDatasetTrace(
            string roomId,
            string phase,
            AiEncodingWindowKind windowKind,
            string windowKey,
            AiCheatOpportunity view,
            TableAiCheatPlan plan,
            TableOperationResult result,
            string requestId,
            string observedProfileId,
            string observedStrategyId,
            DatasetFrozenTraceContext ctx)
        {
            bool accepted = result.IsSuccess;
            bool definitive = IsDefinitiveOutcome(result.Status);
            bool rejected = !accepted && definitive;
            bool pending = !accepted && !definitive;
            string decisionStatus = ctx.IsSoftTimeout
                ? "soft_timeout"
                : (ctx.IsCapacityOverflow
                    ? "capacity_overflow_fallback"
                    : (ctx.IsFallback ? "fallback" : (accepted ? "accepted" : (definitive ? "rejected" : "pending"))));
            float? preservedLogProb = ((accepted || pending) && !ctx.IsFallback) ? ctx.BehaviorLogProb : null;
            float? preservedValue = ((accepted || pending) && !ctx.IsFallback) ? ctx.ValueEstimate : null;
            EmitDatasetWindowTrace(
                roomId: roomId,
                roundId: view.RoundId,
                seat: view.Seat,
                phase: phase,
                windowKind: windowKind,
                actionHead: "cheat",
                stateVersion: view.StateVersion,
                authoritativeStateVersionAfter: checked((long)(result.CommandVersion?.Value ?? result.EvaluatedStateVersion.Value)),
                eventSeq: result.LastEventSeq.HasValue ? checked((long)result.LastEventSeq.Value.Value) : (long?)null,
                controlEpoch: view.ControlEpoch,
                recoveryGeneration: view.RecoveryGeneration,
                decisionId: view.DecisionId ?? string.Empty,
                offerId: view.OfferId ?? string.Empty,
                windowId: view.WindowId ?? string.Empty,
                requestId: requestId,
                windowKey: windowKey,
                binding: ctx.Binding,
                observedProfileId: observedProfileId,
                observedStrategyId: observedStrategyId,
                legalOptionCount: view.Options.Count,
                selectedIndex: ctx.SelectedIndex,
                selectedOptionId: plan.Option.OptionId,
                selectedCapabilityId: plan.Option.CapabilityId,
                optionCost: plan.Option.Cost,
                decisionStatus: decisionStatus,
                authoritativeAccepted: accepted,
                receiptStatus: result.Receipt?.Status.ToString() ?? result.Status.ToString(),
                replayed: result.Replayed,
                reasonCode: result.ReasonCode ?? string.Empty,
                fallbackReasonCode: ctx.FallbackReasonCode,
                isFallback: ctx.IsFallback,
                isSoftTimeout: ctx.IsSoftTimeout,
                isAuthoritativeTimeout: false,
                isRejected: rejected,
                isCapacityOverflow: ctx.IsCapacityOverflow,
                behaviorLogProb: preservedLogProb,
                valueEstimate: preservedValue,
                inputs: ctx.Inputs);
        }

        private void EmitDatasetWindowTrace(
            string roomId,
            string roundId,
            int seat,
            string phase,
            AiEncodingWindowKind windowKind,
            string actionHead,
            long stateVersion,
            long? authoritativeStateVersionAfter,
            long? eventSeq,
            long controlEpoch,
            long recoveryGeneration,
            string decisionId,
            string offerId,
            string windowId,
            string requestId,
            string windowKey,
            SeatAiBinding? binding,
            string observedProfileId,
            string observedStrategyId,
            int legalOptionCount,
            int selectedIndex,
            string selectedOptionId,
            string selectedCapabilityId,
            int optionCost,
            string decisionStatus,
            bool authoritativeAccepted,
            string receiptStatus,
            bool replayed,
            string reasonCode,
            string fallbackReasonCode,
            bool isFallback,
            bool isSoftTimeout,
            bool isAuthoritativeTimeout,
            bool isRejected,
            bool isCapacityOverflow,
            float? behaviorLogProb,
            float? valueEstimate,
            AiEncodedInputsSnapshot? inputs,
            LocalAiDatasetActionEvidence? actionEvidence = null)
        {
            if (_datasetObserver == null)
            {
                return;
            }

            string policyKind = (isFallback || isSoftTimeout || isAuthoritativeTimeout)
                ? "fallback"
                : (binding != null && binding.UsesModelInference ? "model" : "teacher");
            string version = ResolveTeacherOrModelVersion(binding);
            _datasetObserver.OnWindowEvaluated(new LocalAiDatasetWindowTrace(
                roomId: roomId,
                roundId: roundId,
                seat: seat,
                phase: phase,
                windowKind: windowKind,
                actionHead: actionHead,
                stateVersion: stateVersion,
                authoritativeStateVersionAfter: authoritativeStateVersionAfter,
                eventSeq: eventSeq,
                controlEpoch: controlEpoch,
                recoveryGeneration: recoveryGeneration,
                decisionId: decisionId,
                offerId: offerId,
                windowId: windowId,
                requestId: requestId,
                windowKey: windowKey,
                profileId: observedProfileId,
                strategyId: observedStrategyId,
                policyKind: policyKind,
                teacherOrModelVersion: version,
                legalOptionCount: legalOptionCount,
                selectedIndex: selectedIndex,
                selectedOptionId: selectedOptionId,
                selectedCapabilityId: selectedCapabilityId,
                optionCost: optionCost,
                decisionStatus: decisionStatus,
                authoritativeAccepted: authoritativeAccepted,
                receiptStatus: receiptStatus,
                replayed: replayed,
                reasonCode: reasonCode,
                fallbackReasonCode: fallbackReasonCode,
                isFallback: isFallback,
                isSoftTimeout: isSoftTimeout,
                isAuthoritativeTimeout: isAuthoritativeTimeout,
                isRejected: isRejected,
                isCapacityOverflow: isCapacityOverflow,
                hasBehaviorLogProb: behaviorLogProb.HasValue,
                behaviorLogProb: behaviorLogProb ?? 0.0f,
                hasValueEstimate: valueEstimate.HasValue,
                valueEstimate: valueEstimate ?? 0.0f,
                encodedInputsValid: inputs != null,
                inputs: inputs,
                actionEvidence: actionEvidence));
        }

        private List<AiWindowBinding>? SnapshotPendingBindingsForSeat(int seat)
        {
            lock (_pendingBySeat)
            {
                if (_pendingBySeat.Count == 0)
                {
                    return null;
                }

                List<AiWindowBinding>? list = null;
                foreach (KeyValuePair<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding> pair in _pendingBySeat)
                {
                    if (pair.Key.Seat == seat)
                    {
                        list ??= new List<AiWindowBinding>(2);
                        list.Add(pair.Value);
                    }
                }

                return list;
            }
        }

        private async Task<TableOperationResult?> PersistPendingAndRevalidateAsync(AiWindowBinding bound, WindowTimingCapture? timingCapture = null)
        {
            long persistStart = Stopwatch.GetTimestamp();
            try
            {
                SetPendingBinding(bound.Seat, bound.WindowKind, bound);
            }
            catch (LocalTableException exception) when (exception.ErrorKind == LocalTableErrorKind.CorruptState)
            {
                throw;
            }
            catch (Exception exception)
            {
                double failPersistMs = (Stopwatch.GetTimestamp() - persistStart) * 1000.0 / Stopwatch.Frequency;
                if (timingCapture != null) timingCapture.PreSubmitPersistMs = failPersistMs;
                _scheduler?.RecordPreSubmitPersistTiming(failPersistMs);
                bool ambiguousPostInstall = exception.Message.Contains("outcome ambiguous", StringComparison.Ordinal);
                return TableOperationResult.Failed(
                    bound.StateVersion,
                    ambiguousPostInstall ? TableRuntimeReasonCode.CommitOutcomeUnknown : TableRuntimeReasonCode.CommitFailed,
                    "AI pending sidecar persistence failed before actor admission: " + exception.Message);
            }

            double prePersistMs = (Stopwatch.GetTimestamp() - persistStart) * 1000.0 / Stopwatch.Frequency;
            if (timingCapture != null) timingCapture.PreSubmitPersistMs = prePersistMs;
            _scheduler?.RecordPreSubmitPersistTiming(prePersistMs);

            long revalStart = Stopwatch.GetTimestamp();
            TableOperationResult reval = await _actor
                .RevalidateAiWindowAsync(bound, _stop.Token)
                .ConfigureAwait(false);
            double revalMs = (Stopwatch.GetTimestamp() - revalStart) * 1000.0 / Stopwatch.Frequency;
            if (timingCapture != null) timingCapture.RevalidateMs = revalMs;
            _scheduler?.RecordRevalidateTiming(revalMs);
            if (reval.Status != TableOperationStatus.Configured)
            {
                _scheduler?.RecordStaleWindowRejected();
                if (IsDefinitiveOutcome(reval.Status))
                {
                    TryClearPendingBinding(bound.Seat, bound.WindowKind, timingCapture);
                }

                return reval;
            }

            return null;
        }

        private void SetPendingBinding(int seat, AiEncodingWindowKind kind, AiWindowBinding binding)
        {
            lock (_pendingBySeat)
            {
                try
                {
                    _store.SaveAiPendingBinding(binding);
                    _pendingBySeat[(seat, kind)] = binding;
                }
                catch
                {
                    SyncPendingFromStoreLocked();
                    throw;
                }
            }
        }

        private void ClearPendingBinding(int seat, AiEncodingWindowKind kind)
        {
            lock (_pendingBySeat)
            {
                if (!_pendingBySeat.ContainsKey((seat, kind)))
                {
                    return;
                }

                try
                {
                    _store.RemoveAiPendingBinding(seat, kind);
                    _pendingBySeat.Remove((seat, kind));
                }
                catch
                {
                    SyncPendingFromStoreLocked();
                    throw;
                }
            }
        }

        private void TryClearPendingBinding(int seat, AiEncodingWindowKind kind, WindowTimingCapture? timingCapture = null)
        {
            long clearStart = Stopwatch.GetTimestamp();
            try
            {
                ClearPendingBinding(seat, kind);
            }
            catch (LocalTableException exception) when (exception.ErrorKind == LocalTableErrorKind.CorruptState)
            {
                throw;
            }
            catch (Exception exception)
            {
                _lastLoopErrorForTest = exception.GetType().Name + ":" + exception.Message;
            }
            finally
            {
                double postPersistMs = (Stopwatch.GetTimestamp() - clearStart) * 1000.0 / Stopwatch.Frequency;
                if (timingCapture != null) timingCapture.PostSubmitPersistMs = postPersistMs;
                _scheduler?.RecordPostSubmitPersistTiming(postPersistMs);
            }
        }

        private void SyncPendingFromStoreLocked()
        {
            IReadOnlyList<AiWindowBinding> storeBindings = _store.LoadAiPendingBindings();
            _pendingBySeat.Clear();
            for (int i = 0; i < storeBindings.Count; i++)
            {
                AiWindowBinding restored = storeBindings[i];
                _pendingBySeat[(restored.Seat, restored.WindowKind)] = restored;
            }
        }

        private static bool IsDefinitiveOutcome(TableOperationStatus status) =>
            status == TableOperationStatus.Accepted ||
            status == TableOperationStatus.Replayed ||
            status == TableOperationStatus.Rejected ||
            status == TableOperationStatus.Conflict;

        private async Task SubmitExhaustiveDrawAsync(TableSnapshot snapshot, int seat)
        {
            string requestId = "local-ai-settle-" +
                               Interlocked.Increment(ref _requestCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
            byte[] business = System.Text.Encoding.UTF8.GetBytes(
                "AI_EXHAUSTIVE_DRAW|" + requestId + "|" + snapshot.RoundId + "|" + snapshot.StateVersion.Value);
            var intent = new TableSettlementIntent(
                snapshot.RoundId,
                TableSettlementAction.ExhaustiveDraw,
                seat);
            var request = new TableSettlementRequest(
                intent,
                new RequestId(requestId),
                snapshot.StateVersion,
                _store.LeaseEpoch,
                new ControlEpoch(unchecked((ulong)ControlEpoch(snapshot, seat))),
                null,
                _actor.RecoveryGeneration,
                _scopes[seat],
                "AI_EXHAUSTIVE_DRAW",
                TablePayloadSha256.Compute(business));
            TableOperationResult result = await _actor.SubmitSettlementAsync(request, _stop.Token).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                _lastOpenResultForTest = "exhaust:" + result.Status + ":" + result.ReasonCode + ":" + result.Detail;
            }
        }

        private async Task<TableOperationResult> SubmitSettlementAsync(
            TableSnapshot snapshot,
            int seat,
            TableSettlementAction settlementAction,
            DecisionId? decisionId)
        {
            string requestId = "local-ai-settle-" +
                               Interlocked.Increment(ref _requestCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string api = settlementAction == TableSettlementAction.Tsumo ? "AI_TSUMO" : "AI_RON";
            byte[] business = System.Text.Encoding.UTF8.GetBytes(
                api + "|" + requestId + "|" + snapshot.RoundId + "|" + snapshot.StateVersion.Value);
            var intent = new TableSettlementIntent(
                snapshot.RoundId,
                settlementAction,
                seat);
            var request = new TableSettlementRequest(
                intent,
                new RequestId(requestId),
                snapshot.StateVersion,
                _store.LeaseEpoch,
                new ControlEpoch(unchecked((ulong)ControlEpoch(snapshot, seat))),
                decisionId,
                _actor.RecoveryGeneration,
                _scopes[seat],
                api,
                TablePayloadSha256.Compute(business));
            TableOperationResult result = await _actor.SubmitSettlementAsync(request, _stop.Token).ConfigureAwait(false);
            return result;
        }

        private async Task<TableOperationResult> SubmitAsync(
            TableSnapshot snapshot,
            int seat,
            RoundCommand command,
            string api,
            DecisionId? decisionId = null)
        {
            string requestId = "local-ai-" +
                               Interlocked.Increment(ref _requestCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
            byte[] business = System.Text.Encoding.UTF8.GetBytes(
                api + "|" + requestId + "|" + snapshot.RoundId + "|" + snapshot.StateVersion.Value +
                "|" + seat + "|" + command.Action);
            var envelope = new TableCommandEnvelope(
                command,
                new RequestId(requestId),
                snapshot.StateVersion,
                _store.LeaseEpoch,
                new ControlEpoch(unchecked((ulong)ControlEpoch(snapshot, seat))),
                decisionId,
                _actor.RecoveryGeneration,
                _scopes[seat],
                api,
                TablePayloadSha256.Compute(business));
            TableOperationResult result = await _actor.SubmitAsync(envelope, _stop.Token).ConfigureAwait(false);
            return result;
        }

        private long ControlEpoch(TableSnapshot snapshot, int seat)
        {
            return _controlEpochs[seat];
        }
    }
}
