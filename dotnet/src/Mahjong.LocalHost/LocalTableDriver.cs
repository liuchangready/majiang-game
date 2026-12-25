using System;
using System.Collections.Generic;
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
        private readonly IAiStrategy? _aiStrategy;
        private readonly Local1300Policy? _modelPolicy;
        private readonly RandomCheatBasicAiStrategy? _cheatStrategy;
        private readonly ILocalAiDecisionObserver? _aiObserver;
        private readonly ITableClock _clock;
        private string? _pacedDecisionId;
        private long _discardDue;
        private (AiObservation Observation, LegalActionOption Action, bool ByPolicy, bool Inferred,
            bool Failed)? _delayedDiscard;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly long[] _controlEpochs = new long[4];
        private readonly bool[] _aiSeats = new bool[4];
        private readonly bool[] _takeoverSeats = new bool[4];
        private readonly string[] _lastDecisionKeys = new string[4];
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

        /// <summary>Opt-in evidence hook for a real AI choice, before its normal authority submission.</summary>
        internal Action<int, Mahjong.Ai.AiObservation, LegalActionOption>? AiDecisionChosenForTest { get; set; }

        public LocalTableDriver(
            TableActor actor,
            LocalTableHostOptions options,
            LocalTableStore store,
            RequestScopeId[] scopes,
            Func<bool> isActive,
            bool[] temporaryFuriten,
            bool[] riichiFuriten,
            Func<int, bool>? canOpenHumanDecision = null)
        {
            _actor = actor;
            _options = options;
            _clock = (options.Environment ?? LocalHostEnvironment.System).ResolveClock();
            _store = store;
            _scopes = scopes;
            _isActive = isActive;
            _temporaryFuriten = temporaryFuriten;
            _riichiFuriten = riichiFuriten;
            _canOpenHumanDecision = canOpenHumanDecision;
            LocalAiOptions ai = options.Ai ?? new LocalAiOptions();
            _aiObserver = options.AiDecisionObserver;
            if (ai.Local1300RunnerFactory != null)
                _modelPolicy = new Local1300Policy(ai.Local1300RunnerFactory);
            if (string.Equals(ai.ProfileId, LocalAiProfiles.RandomCheatBasic, StringComparison.Ordinal))
            {
                var policy = new AiCheatPolicy(
                    enabled: ai.AllowCheats,
                    maxSpendPerRound: ai.MaxSpendPerRound,
                    reservePoints: ai.ReservePoints,
                    takeoverMaySpend: ai.TakeoverMaySpend);
                _cheatStrategy = new RandomCheatBasicAiStrategy(new SeededAiRandom(ai.Seed), policy);
                _aiStrategy = _cheatStrategy;
            }
            else if (string.Equals(ai.ProfileId, LocalAiProfiles.Basic, StringComparison.Ordinal))
            {
                _aiStrategy = new BasicAiStrategy();
            }

            for (int i = 0; i < 4; i++)
            {
                _lastDecisionKeys[i] = string.Empty;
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
            _modelPolicy?.Dispose();
            if (_options.Ai.OrdinaryPolicy is ILocalRequestPolicy requestPolicy)
                requestPolicy.Dispose();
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

                    await _actor.TickAsync(TableTickRequest.Empty, _stop.Token).ConfigureAwait(false);
                    await DriveOneAsync(snapshot).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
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
            TableControlSnapshot control = await _actor.GetControlSnapshotAsync(_stop.Token).ConfigureAwait(false);
            for (int i = 0; i < 4; i++)
            {
                _controlEpochs[i] = control.Seats[i].ControlEpoch;
                _takeoverSeats[i] = control.Seats[i].Kind == SeatControllerKind.Takeover;
                _aiSeats[i] = control.Seats[i].Kind == SeatControllerKind.Computer ||
                              _takeoverSeats[i];
            }

            if (snapshot.Phase == RoundPhase.Draw && _actor.GetRoundStateForHost().IsFourWindsPending)
            {
                await SubmitDrawSettlementAsync(snapshot, snapshot.CurrentSeat, SettlementAbortiveDrawReason.FourWinds)
                    .ConfigureAwait(false);
                return;
            }

            if (snapshot.Phase == RoundPhase.Draw && _actor.GetRoundStateForHost().IsFourKansPending)
            {
                await SubmitDrawSettlementAsync(snapshot, snapshot.CurrentSeat, SettlementAbortiveDrawReason.FourKans)
                    .ConfigureAwait(false);
                return;
            }

            // Authorized cheat candidates are captured and submitted inside the actor's serial
            // queue. At most one cheat action is admitted per driver iteration so an offer and
            // the following ordinary action remain separate, observable decisions.
            if (_cheatStrategy != null && _cheatStrategy.CheatPolicy.Enabled)
            {
                for (int i = 0; i < 4; i++)
                {
                    if (!_aiSeats[i])
                    {
                        continue;
                    }

                    // A reconstructed driver must continue the current round's budget from
                    // the authoritative ledger, not from an empty in-memory counter.
                    _cheatStrategy.RestoreRoundSpend(
                        snapshot.RoundId,
                        i,
                        _actor.GetAiCheatSpentThisRound(i));
                    bool takeoverMaySpend = _takeoverSeats[i] &&
                        _cheatStrategy.CheatPolicy.TakeoverMaySpend;
                    if (await TryAiCheatAsync(i, snapshot, takeoverMaySpend).ConfigureAwait(false))
                    {
                        return;
                    }
                }
            }

            int seat = snapshot.CurrentSeat;
            // Keep ticking the authority while a computer is thinking. A new decision,
            // control transfer or intervening state change invalidates the saved answer.
            if (_delayedDiscard is { } delayed)
            {
                AiObservation original = delayed.Observation;
                if (original.Seat == seat && original.RoundId == snapshot.RoundId &&
                    original.StateVersion == (long)snapshot.StateVersion.Value &&
                    original.ControlEpoch == _controlEpochs[seat] &&
                    original.DecisionId == _actor.GetPendingDecisionId(seat) &&
                    control.Seats[seat].Kind == SeatControllerKind.Computer)
                {
                    if (_clock.MonotonicMillis < _discardDue) return;
                    _delayedDiscard = null;
                    await SubmitAiChoiceAsync(original, delayed.Action, delayed.ByPolicy, delayed.Inferred, delayed.Failed)
                        .ConfigureAwait(false);
                    return;
                }
                _delayedDiscard = null;
                Observe(original.RoundId, original.Seat, original.Phase, (ulong)original.StateVersion,
                    "ordinary-fallback", string.Empty, "mahjong", "fallback",
                    "ORDINARY_POLICY_STALE", "Delayed discard is no longer current.");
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
                    if (drawRound.Tiles.WallRemaining == 0 &&
                        (drawRound.Phase == RoundPhase.Draw || _aiSeats[seat] || drawRound.Spec.ConfirmsDraw(seat)))
                    {
                        await SubmitDrawSettlementAsync(snapshot, seat).ConfigureAwait(false);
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

                    bool hasActiveOffer = _actor.HasActiveCheatOffer(seat);
                    bool runtimeArming = _actor.CheatLifecycleMode == Mahjong.Domain.Cheat.CheatLifecycleMode.RuntimeArming;
                    if (hasActiveOffer && !runtimeArming)
                    {
                        break;
                    }

                    if (round.IsFinished)
                    {
                        return;
                    }

                    string? pendingId = _actor.GetPendingDecisionId(seat);
                    if (!_aiSeats[seat] && _canOpenHumanDecision != null && !_canOpenHumanDecision(seat)) break;

                    IReadOnlyList<LegalActionOption>? candidates = null;
                    // Local Lite uses runtime arming. Legacy step-by-step hosts retain manual discards.
                    // A restored turn may already have a decision. Use that same ID, and
                    // never skip a sleeve choice, legal win, kan or other genuine choice.
                    if (runtimeArming && control.Seats[seat].Kind == SeatControllerKind.LocalHuman &&
                        !hasActiveOffer && round.IsRiichi(seat) &&
                        round.Tiles.DrawnTile is { } draw && draw.Seat == seat)
                    {
                        candidates = pendingId == null
                            ? LocalCandidateProvider.DeriveTurnCandidates(round, seat, _temporaryFuriten, _riichiFuriten)
                            : _actor.GetPendingDecisionCandidates(seat);
                        if (candidates.Count == 1 && candidates[0].Kind == LegalActionKind.Discard && candidates[0].Tile == draw.Tile)
                        {
                            var eligible = LocalCandidateProvider.DeriveEligibleSeatsForDiscard(
                                round, seat, draw.Tile, _temporaryFuriten, _riichiFuriten);
                            await SubmitAsync(snapshot, seat, RoundCommand.Discard(round.RoundId, seat, draw.Tile, eligible),
                                "AUTO_RIICHI_TSUMOGIRI", pendingId == null ? (DecisionId?)null : new DecisionId(pendingId))
                                .ConfigureAwait(false);
                            break;
                        }
                    }

                    if (pendingId != null)
                    {
                        if (_aiSeats[seat] && !hasActiveOffer)
                        {
                            await CompleteAiDecisionAsync(seat).ConfigureAwait(false);
                        }

                        break;
                    }

                    candidates ??= LocalCandidateProvider.DeriveTurnCandidates(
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
                    if (opened && _aiSeats[seat] && !hasActiveOffer)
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
                        if (window.HasResponded(responseSeat))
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
                await SubmitDrawSettlementAsync(snapshot, seat).ConfigureAwait(false);
            }
        }

        private async Task<bool> ResolveRiichiSleeveAsync(TableSnapshot snapshot, RoundStateMachine round, int seat)
        {
            if (round.Phase != RoundPhase.CheatWindow || !round.Spec.ConfirmsDraw(seat) || !round.IsRiichi(seat))
                return false;

            bool runtimeArming = _actor.CheatLifecycleMode == Mahjong.Domain.Cheat.CheatLifecycleMode.RuntimeArming;
            SleeveBloomOffer? offer = _actor.GetConfirmedSleeveOfferForHost(seat);
            if (offer != null)
            {
                if (runtimeArming)
                {
                    return false;
                }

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
                if (runtimeArming)
                {
                    return false;
                }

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

        private async Task<bool> TryAiCheatAsync(int seat, TableSnapshot snapshot, bool allowTakeoverPaidCheats)
        {
            TableAiCheatCaptureResult captured = await _actor
                .CaptureAiCheatOpportunityAsync(seat, allowTakeoverPaidCheats, _stop.Token)
                .ConfigureAwait(false);
            if (!captured.IsCaptured || captured.Opportunity == null)
            {
                return false;
            }

            AiCheatOpportunity view = captured.Opportunity.View;
            if (view.Options.Count == 0)
            {
                return false;
            }

            string? optionId = _cheatStrategy!.ChooseCheat(view);
            if (optionId == null)
            {
                return false;
            }

            TableAiCheatPlan? plan = captured.Opportunity.PlanFor(optionId);
            if (plan == null)
            {
                Observe(
                    snapshot,
                    seat,
                    "cheat-fallback",
                    plan?.Option.OptionId ?? optionId,
                    plan?.Option.CapabilityId ?? string.Empty,
                    "rejected",
                    "OPTION_NOT_FOUND",
                    "The selected option is not in the captured plan list.");
                return false;
            }

            TableOperationResult result = await _actor
                .SubmitAiCheatAsync(plan, allowTakeoverPaidCheats, _stop.Token)
                .ConfigureAwait(false);
            bool accepted = result.Status == TableOperationStatus.Accepted ||
                            result.Status == TableOperationStatus.Replayed;
            Observe(
                snapshot,
                seat,
                accepted ? "cheat" : "cheat-fallback",
                plan.Option.OptionId,
                plan.Option.CapabilityId,
                accepted ? "accepted" : "rejected",
                result.ReasonCode,
                result.Detail ?? string.Empty);
            return accepted;
        }

        private void Observe(
            TableSnapshot snapshot,
            int seat,
            string kind,
            string optionId,
            string capabilityId,
            string status,
            string reasonCode,
            string detail)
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
                detail);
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
            string detail)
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
                checked((long)stateVersion)));
        }

        private async Task CompleteAiDecisionAsync(int seat)
        {
            long started = _clock.MonotonicMillis;
            TableAiSeatFrameResult? projection = _modelPolicy == null ? null :
                await _actor.CaptureAiSeatFrameAsync(seat, _stop.Token).ConfigureAwait(false);
            SeatFrame? frame = projection?.Frame;
            // A missing history can still have an ordinary observation usable by Basic.
            TableAiObservationResult? captured = frame != null ? null :
                await _actor.CaptureAiObservationAsync(seat, _stop.Token).ConfigureAwait(false);
            var observation = frame?.Observation ?? captured?.Observation;
            if (observation == null || captured?.IsCaptured == false) return;
            LegalActionOption? chosen = null;
            bool selectedByPolicy = false;
            bool policyInferred = false;
            bool policyFailed = false;

            if (_modelPolicy != null || _options.Ai.OrdinaryPolicy != null)
            {
                try
                {
                    var policyTimer = System.Diagnostics.Stopwatch.StartNew();
                    using var policyCancellation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    if (_modelPolicy != null && frame == null) throw new MissingSeatFrameException();
                    Task<LocalOrdinaryPolicyResult> policyTask = _modelPolicy != null
                        ? _modelPolicy.ChooseAsync(frame!, policyCancellation.Token)
                        : _options.Ai.OrdinaryPolicy!.ChooseOptionAsync(observation, captured!.SeatRequest,
                            captured.SeatRequestError, policyCancellation.Token);
                    Task deadline = Task.Delay(_options.Ai.OrdinaryPolicyTimeout, _stop.Token);
                    if (await Task.WhenAny(policyTask, deadline).ConfigureAwait(false) != policyTask)
                    {
                        policyCancellation.Cancel();
                        // Observe late exceptions without accepting a late answer.
                        _ = policyTask.ContinueWith(t => { _ = t.Exception; },
                            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted,
                            TaskScheduler.Default);
                        _stop.Token.ThrowIfCancellationRequested();
                        throw new TimeoutException("Ordinary policy exceeded its time limit.");
                    }

                    LocalOrdinaryPolicyResult policyResult = await policyTask.ConfigureAwait(false);
                    policyTimer.Stop();
                    int optionIndex = policyResult.OptionIndex;
                    if (optionIndex < 0 || optionIndex >= observation.LegalActions.Count)
                        throw new InvalidOrdinaryPolicyResultException();
                    chosen = observation.LegalActions[optionIndex];
                    selectedByPolicy = true;
                    policyInferred = policyResult.Inferred;
                    Observe(observation.RoundId, seat, observation.Phase, (ulong)observation.StateVersion,
                        "ordinary-policy", string.Empty, "mahjong", "selected",
                        policyInferred ? "ORDINARY_MODEL_INFERRED" : "ORDINARY_FORCED_SELECTED",
                        policyTimer.ElapsedMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if (policyInferred)
                        Observe(observation.RoundId, seat, observation.Phase, (ulong)observation.StateVersion,
                            "ordinary-policy", string.Empty, "mahjong", "inferred", "ORDINARY_MODEL_CALLS",
                            policyResult.InferenceCalls.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception exception) when (!_stop.IsCancellationRequested)
                {
                    policyFailed = true;
                    Observe(
                        observation.RoundId,
                        seat,
                        observation.Phase,
                        (ulong)observation.StateVersion,
                        "ordinary-fallback",
                        string.Empty,
                        "mahjong",
                        "fallback",
                        "ORDINARY_POLICY_FALLBACK",
                        exception is InvalidOrdinaryPolicyResultException ? "INVALID_RESULT" :
                        exception is TimeoutException ? "TIMEOUT" :
                        exception is OperationCanceledException ? "CANCELLED" :
                        exception is System.IO.EndOfStreamException ? "WORKER_EOF" :
                        exception is ILocalPolicyError error ? error.Reason :
                        exception is MissingSeatFrameException ? "HISTORY_UNAVAILABLE" :
                        exception is NoCommonActionException ? "NO_COMMON_ACTION" :
                        exception is NotSupportedException ? "UNSUPPORTED_INPUT" :
                        exception is System.IO.InvalidDataException ? "MODEL_CONTRACT" :
                        exception is System.IO.FileNotFoundException ? "MODEL_MISSING" :
                        exception is DllNotFoundException || exception is TypeInitializationException ? "RUNTIME_UNAVAILABLE" :
                        "POLICY_ERROR");
                }
            }

            if (chosen == null && _aiStrategy != null)
            {
                try
                {
                    chosen = _aiStrategy.Decide(observation, _stop.Token).Action;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Observe(
                        observation.RoundId,
                        seat,
                        observation.Phase,
                        (ulong)observation.StateVersion,
                        "ordinary-fallback",
                        string.Empty,
                        "mahjong",
                        "fallback",
                        "BASIC_STRATEGY_FALLBACK",
                        exception.GetType().Name);
                }
            }

            // Legacy heuristic remains the fallback for profiles that do not opt into the
            // Basic strategy and for a defensive fallback if a Basic context is unavailable.
            // Prioritize winning declarations (Ron, Tsumo)
            for (int i = 0; chosen == null && i < observation.LegalActions.Count; i++)
            {
                LegalActionOption option = observation.LegalActions[i];
                if (option.Kind == LegalActionKind.Ron || option.Kind == LegalActionKind.Tsumo)
                {
                    chosen = option;
                    break;
                }
            }

            // Next prioritize AddedKan (加杠)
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

            // Next prioritize Pon (碰) in response windows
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

            // Next prefer discard (prefer tsumogiri discard if available)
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

            // Next prefer Pass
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

            // Fallback to first legal action
            if (chosen == null && observation.LegalActions.Count > 0)
            {
                chosen = observation.LegalActions[0];
            }

            if (chosen == null)
            {
                return;
            }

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
                string.Empty);

            if (!_takeoverSeats[seat] && _options.Ai.DiscardDelay > TimeSpan.Zero &&
                (chosen.Kind == LegalActionKind.Discard || chosen.Kind == LegalActionKind.Riichi))
            {
                // Re-evaluating the same decision after a side action must not restart its timer.
                if (_pacedDecisionId != observation.DecisionId)
                {
                    _pacedDecisionId = observation.DecisionId;
                    _discardDue = started + (long)_options.Ai.DiscardDelay.TotalMilliseconds;
                }
                if (_clock.MonotonicMillis < _discardDue)
                {
                    _delayedDiscard = (observation, chosen, selectedByPolicy, policyInferred, policyFailed);
                    return;
                }
            }

            await SubmitAiChoiceAsync(observation, chosen, selectedByPolicy, policyInferred, policyFailed).ConfigureAwait(false);
        }

        private async Task SubmitAiChoiceAsync(AiObservation observation, LegalActionOption chosen,
            bool selectedByPolicy, bool policyInferred, bool policyFailed)
        {
            int seat = observation.Seat;
            if (BeforeAiSubmitForTest != null)
            {
                await BeforeAiSubmitForTest(seat, observation).ConfigureAwait(false);
            }

            string? pendingId = _actor.GetPendingDecisionId(seat);
            DecisionId? decId = pendingId != null ? new DecisionId(pendingId) : (DecisionId?)null;
            RoundStateMachine round = _actor.GetRoundStateForHost();
            TableSnapshot snapshot = await _actor.GetSnapshotAsync(_stop.Token).ConfigureAwait(false);

            // An injected policy may take longer than a built-in strategy.  Never apply
            // its answer to a later decision, even when the same physical tile remains legal.
            if ((_modelPolicy != null || _options.Ai.OrdinaryPolicy != null || _options.Ai.DiscardDelay > TimeSpan.Zero) &&
                (!string.Equals(snapshot.RoundId, observation.RoundId, StringComparison.Ordinal) ||
                 snapshot.StateVersion.Value != (ulong)observation.StateVersion ||
                 !string.Equals(pendingId, observation.DecisionId, StringComparison.Ordinal)))
            {
                Observe(
                    observation.RoundId, seat, observation.Phase, (ulong)observation.StateVersion,
                    "ordinary-fallback", string.Empty, "mahjong", "fallback",
                    "ORDINARY_POLICY_STALE", "Captured decision is no longer current.");
                return;
            }

            TableOperationStatus? submittedStatus = null;
            if (chosen.Kind == LegalActionKind.Discard && chosen.Tile.HasValue)
            {
                IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForDiscard(
                    round,
                    seat,
                    chosen.Tile.Value,
                    _temporaryFuriten,
                    _riichiFuriten);
                RoundCommand command = RoundCommand.Discard(snapshot.RoundId, seat, chosen.Tile.Value, eligible);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_DISCARD", decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Pass)
            {
                RoundCommand command = RoundCommand.Pass(snapshot.RoundId, seat);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_PASS", decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Riichi && chosen.Tile.HasValue)
            {
                IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForDiscard(
                    round,
                    seat,
                    chosen.Tile.Value,
                    _temporaryFuriten,
                    _riichiFuriten);
                RoundCommand command = RoundCommand.Riichi(
                    snapshot.RoundId,
                    seat,
                    chosen.Tile.Value,
                    eligible);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_RIICHI", decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Chi && chosen.Tiles.Count == 3)
            {
                RoundCommand command = RoundCommand.Chi(
                    snapshot.RoundId,
                    seat,
                    chosen.Tiles[0],
                    chosen.Tiles[1],
                    chosen.Tiles[2]);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_CHI", decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Kan &&
                     chosen.OptionId != null &&
                     chosen.OptionId.StartsWith("closed-kan", StringComparison.Ordinal) &&
                     chosen.Tiles.Count == 4)
            {
                RoundCommand command = RoundCommand.ClosedKan(
                    snapshot.RoundId,
                    seat,
                    chosen.Tiles[0],
                    chosen.Tiles[1],
                    chosen.Tiles[2],
                    chosen.Tiles[3]);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_CLOSED_KAN", decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Kan &&
                     chosen.OptionId != null &&
                     chosen.OptionId.StartsWith("open-kan", StringComparison.Ordinal) &&
                     chosen.Tiles.Count == 4)
            {
                RoundCommand command = RoundCommand.OpenKan(
                    snapshot.RoundId,
                    seat,
                    chosen.Tiles[0],
                    chosen.Tiles[1],
                    chosen.Tiles[2],
                    chosen.Tiles[3]);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_OPEN_KAN", decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Tsumo)
            {
                submittedStatus = (await SubmitSettlementAsync(snapshot, seat, TableSettlementAction.Tsumo, decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Ron)
            {
                submittedStatus = (await SubmitSettlementAsync(snapshot, seat, TableSettlementAction.Ron, decId).ConfigureAwait(false)).Status;
            }
            else if (chosen.Kind == LegalActionKind.Pon)
            {
                RoundResponseWindow? window = round.Window;
                if (window != null && chosen.Tiles.Count == 3 && chosen.Tiles[0] == window.TargetTile)
                {
                    RoundCommand command = RoundCommand.Pon(
                        snapshot.RoundId, seat, chosen.Tiles[0], chosen.Tiles[1], chosen.Tiles[2]);
                    submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_PON", decId).ConfigureAwait(false)).Status;
                }
            }
            else if (chosen.Kind == LegalActionKind.Kan &&
                     chosen.OptionId != null &&
                     chosen.OptionId.StartsWith("added-kan", StringComparison.Ordinal) &&
                     chosen.Tile.HasValue)
            {
                IReadOnlyList<int> eligible = LocalCandidateProvider.DeriveEligibleSeatsForAddedKan(
                    round,
                    seat,
                    chosen.Tile.Value,
                    _temporaryFuriten,
                    _riichiFuriten);
                RoundCommand command = RoundCommand.AddedKan(
                    snapshot.RoundId,
                    seat,
                    chosen.Tile.Value,
                    eligible);
                submittedStatus = (await SubmitAsync(snapshot, seat, command, "AI_ADDED_KAN", decId).ConfigureAwait(false)).Status;
            }
            else
            {
                var intent = new Mahjong.Ai.CommandIntent(observation, chosen, "local-ai", 1);
                var decision = new Mahjong.Ai.AiDecision(observation, intent, 1.0d);
                TableTickResult tick = await _actor.CompleteAiAsync(decision, _stop.Token).ConfigureAwait(false);
                TableTickEntry? entry = tick.Entries.FirstOrDefault(value => value.Kind == TickEntryKind.AiAccepted &&
                    value.Seat == seat && string.Equals(value.DecisionId, observation.DecisionId, StringComparison.Ordinal));
                submittedStatus = entry?.Transition?.Status ?? TableOperationStatus.Rejected;
            }

            if (selectedByPolicy)
            {
                Observe(observation.RoundId, seat, observation.Phase, (ulong)observation.StateVersion,
                    "ordinary-policy", string.Empty, "mahjong",
                    submittedStatus == TableOperationStatus.Accepted ? "applied" : "not-applied",
                    submittedStatus == TableOperationStatus.Accepted
                        ? (policyInferred ? "ORDINARY_MODEL_APPLIED" : "ORDINARY_FORCED_APPLIED")
                        : "ORDINARY_POLICY_NOT_APPLIED",
                    (submittedStatus?.ToString() ?? "NO_SUBMISSION") + ":" + chosen.Kind);
            }
            else if (policyFailed)
            {
                Observe(observation.RoundId, seat, observation.Phase, (ulong)observation.StateVersion,
                    "ordinary-fallback", string.Empty, "mahjong",
                    submittedStatus == TableOperationStatus.Accepted ? "applied" : "not-applied",
                    submittedStatus == TableOperationStatus.Accepted ? "ORDINARY_FALLBACK_APPLIED" : "ORDINARY_FALLBACK_NOT_APPLIED",
                    (submittedStatus?.ToString() ?? "NO_SUBMISSION") + ":" + chosen.Kind);
            }

            _lastDecisionKeys[seat] = string.Empty;
        }

        private sealed class MissingSeatFrameException : Exception { }
        private sealed class InvalidOrdinaryPolicyResultException : Exception { }

        private async Task SubmitDrawSettlementAsync(
            TableSnapshot snapshot, int seat, SettlementAbortiveDrawReason? abortiveReason = null)
        {
            string requestId = "local-ai-settle-" +
                               Interlocked.Increment(ref _requestCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string api = abortiveReason == SettlementAbortiveDrawReason.FourKans
                ? "LOCAL_FOUR_KANS"
                : abortiveReason.HasValue ? "LOCAL_FOUR_WINDS" : "AI_EXHAUSTIVE_DRAW";
            byte[] business = System.Text.Encoding.UTF8.GetBytes(
                api + "|" + requestId + "|" + snapshot.RoundId + "|" + snapshot.StateVersion.Value);
            var intent = new TableSettlementIntent(
                snapshot.RoundId,
                abortiveReason.HasValue ? TableSettlementAction.AbortiveDraw : TableSettlementAction.ExhaustiveDraw,
                seat,
                abortiveReason);
            var request = new TableSettlementRequest(
                intent,
                new RequestId(requestId),
                snapshot.StateVersion,
                _store.LeaseEpoch,
                new ControlEpoch(unchecked((ulong)ControlEpoch(snapshot, seat))),
                null,
                _actor.RecoveryGeneration,
                _scopes[seat],
                api,
                TablePayloadSha256.Compute(business));
            TableOperationResult result = await _actor.SubmitSettlementAsync(request, _stop.Token).ConfigureAwait(false);
            if (result.Status != TableOperationStatus.Accepted && result.Status != TableOperationStatus.Replayed)
            {
                _lastLoopErrorForTest = result.ReasonCode + ":" + result.Detail;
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
